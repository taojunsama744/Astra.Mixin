# Astra Mixin 0.1.0 审计与 0.1.1 验证记录

[快速开始](../README.md) · [API 手册](API.md) · [错误码与设计边界](Engineering.md)

2026 年 12 月 12 日 · Linux x64 · .NET SDK 11.0.101 · .NET 运行时 11.0.1 · Mono.Cecil 0.11.6

**建议用 0.1.1 作为后续开发基线。** 原版示例和原有 58 项测试都能通过，但在升级宿主和组合不同返回路径时，仍会出现加载后才报错、生成的 IL 校验失败、代码移动后悄悄引用了同名类型等问题。0.1.1 保留公开 API 与 `AssemblyVersion 0.1.0.0`，只更新包版本、文件版本和实现。原版归档单独保留。两个版本均为本地开发版。

## 1. 怎样判断修复有效

在独立目录解压原版，核对 `SHA256SUMS` 后先运行原版测试。再将 0.1.1 的测试源文件复制到另一份原版源码，保留原版全部产品代码，对两个版本运行同一套扩充后的测试。

| 检查 | 0.1.0 | 0.1.1 |
|---|---|---|
| 原有测试 | Release 58 项通过 | 全部保留 |
| 扩充后同一套 88 项 | Release 72 项通过，16 项失败 | Debug、Release 各 88 项通过，0 项失败 |
| Release 构建 | 原包能独立还原、编译 | 0 警告、0 错误 |
| 两个动态编译的测试宿主 | ILVerify 报告 38 处 `InitLocals` 错误 | 23 个方法和 4 个方法全部通过 |
| 导出的 Shop | 6 个方法通过 | 6 个方法通过，加载原版插件后输出 `18.00` |

16 是失败用例数，多个用例可以指向同一处代码。ILVerify 的 38 处报告按指令位置统计。原版的初始化错误修复后，校验器又在一个返回接口的方法上检出了 `StackUnexpected`。最终验证共覆盖三个织入后的宿主、33 个方法。没有忽略任何校验错误。

## 2. 影响与修复

| 优先级 | 可复现的影响 | 0.1.1 的处理及源码位置 |
|---|---|---|
| 高 | 原来没有局部变量的短方法，织入回调或暂存调用参数后能运行，却通不过 IL 校验 | [Emitter](../src/Astra.Mixin.Weaver/Emitter.cs) 在首次新增局部变量时设置初始化标记，保留既有局部变量和 `localloc` 的原始初始化策略 |
| 高 | 方法声明返回 `IComparable`，两个分支分别返回字符串和装箱后的整数。若在求值栈上合流，校验器推断为 `object` | 每条返回路径先存入声明类型的局部变量，再以空栈进入共享回调。保留跳转指向的原指令对象 |
| 高 | 旧插件引用的访问器、方法或字段发生变化，原版 `plan` 仍会成功 | [HostReferences](../src/Astra.Mixin.Weaver/HostReferences.cs) 从处理器追踪插件内的普通辅助方法和类型初始化器，在当前宿主映像中核对成员。缺失或签名变化报 `AM140`，检查出访问受限时报 `AM141` |
| 高 | 在另一个命名空间生成成员后，原应返回 34 的表达式默默返回 5 | [MemberGenerator](../src/Astra.Mixin.Generator/MemberGenerator.cs) 在源代码所在位置解析类型简名，必要时补全限定名。回归测试同时保护 `nameof` 别名与嵌套可空类型 |
| 中 | 条件编译指令跨过类尾部，复制成员后出现孤立的 `#if` | 复制编译器已选中的分支，移除条件、禁用文本和区域指令 |
| 中 | 接受了不能按固定托管签名调用的处理器 | [Planner](../src/Astra.Mixin.Weaver/Planner.cs) 在生成调用之前报告 `AM116`。`Inject` 分析器同步报告 `ASA001`。仅验证声明，不调用这些处理器 |
| 中 | 输入的插件 DLL 损坏时，错误信息指向宿主文件 | [MixinWeaver](../src/Astra.Mixin.Weaver/MixinWeaver.cs) 在读取每个文件时记录其实际路径，损坏输入报告 `AM106` |

[审计回归用例](../tests/Astra.Mixin.Tests/AuditChecks.cs) 涵盖兼容的基类成员、友元程序集、插件快照以及释放后的行为。[IL 用例](../tests/Astra.Mixin.Tests/IlChecks.cs) 同时检查方法头、返回分支、异常筛选、`finally`、回跳和并发生成结果。12 次并发请求使用同一对输入，输出 SHA-256 一致。

## 3. 原版插件能否继续用

[升级脚本](../eng/Commands/CheckUpgrade.cs) 直接取出 0.1.0 归档里的 `Discount.dll` 和 `Shipping.dll`，插件全程不重编。每次只改变 Shop 宿主，用两个版本的 CLI 分别测试。

| 宿主变更 | 0.1.0 | 0.1.1 |
|---|---|---|
| 原始实现 | 总价 18.00 | 总价 18.00 |
| 单价从 5 改为 6 | 总价 21.20 | 总价 21.20 |
| 仅程序集版本升至 2.0.0.0 | 总价 18.00 | 总价 18.00 |
| `Quote` 新增重载，旧插件未指定签名 | `AM120` | `AM120` |
| `Quote` 改名 | `AM120` | `AM120` |
| `Calls` 属性改为同名字段 | 计划成功，执行时报 `MissingMethodException` | 计划时报告 `AM140` 和 `get_Calls` |
| `Calls` 属性改为 `internal` | 计划成功，执行时报 `MethodAccessException` | 计划时报告 `AM141` 和 `get_Calls` |

脚本逐项核对宿主原始字节。后两项还验证失败的 `weave` 没有创建输出目录。插件作者应为有重载风险的方法写明 `ParameterTypes`，并在每次宿主更新后检查计划和关键业务结果。指令命中数不变时，业务含义仍可能改变。

## 4. 加载内存与卸载

[Runtime](../src/Astra.Mixin.Runtime/MixinRuntime.cs) 现在把计划中的数组切片直接交给只读内存流。只有无法取得底层数组时才复制数据。两个分支均有回归用例。

[基准](../tests/Astra.Mixin.Tests/Bench.cs) 在测试宿主中加入一个大字符串常量，使文件达到 526,336 字节。预先完成编译和计划，预热两轮，再对九次 `new MixinRuntime(plan)` 的当前线程托管分配量取中位数。

| 0.1.0 | 0.1.1 | 每次构造少分配 |
|---:|---:|---:|
| 1,055,416 B | 2,696 B | 1,052,720 B |

该数字只度量这份样本在加载阶段的托管分配，未计入原生内存、文件读取、计划生成或进程峰值。另一个测试创建并使用 16 个独立加载上下文。释放调用方强引用、调用 `Dispose` 并在测试中触发垃圾回收后，16 个弱引用都已失效。插件持有线程、事件订阅或外部静态引用时仍可能阻碍卸载。

## 5. 复现方式

以下命令从 0.1.1 完整包的解压目录执行。只使用源码时，将本地 NuGet 源换成可用的依赖源。

```sh
dotnet restore Astra.Mixin.slnx --source ./packages
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet test Astra.Mixin.slnx -c Release --no-restore
dotnet test Astra.Mixin.slnx -c Debug --no-restore
dotnet tests/Astra.Mixin.Tests/bin/Release/net11.0/Astra.Mixin.Tests.dll --bench
dotnet pack Astra.Mixin.slnx -c Release --no-build --no-restore -o artifacts/packages
python3 eng/check_packages.py
```

要比较升级行为，将原版 ZIP 放在当前目录的上一级，执行 `python3 eng/check_upgrade.py ../Astra.Mixin-0.1.0.zip`。脚本核对原始归档的 SHA-256，再解压到临时目录。

```text
dae22caccf6d600aab49a4ed5e7477b51ede31b1ab73787ac9d9bc3c5b8724f7  Astra.Mixin-0.1.0.zip
```

独立 IL 校验使用可选的微软 `dotnet-ilverify 11.0.1`。此工具未打入压缩包，首次安装需要可用的包源。以下额外命令适用于设置了 `DOTNET_ROOT` 的 Linux 环境，运行时目录按实际版本调整。最后一个命令校验单独导出的 Shop。

```sh
dotnet tool install dotnet-ilverify --version 11.0.1 --tool-path ./verify-tools
dotnet tests/Astra.Mixin.Tests/bin/Release/net11.0/Astra.Mixin.Tests.dll --verify-il ./verify-tools/ilverify
dotnet cli/Astra.Mixin.Cli.dll weave demo/Shop.dll --mods demo/mods --out verified-shop
./verify-tools/ilverify -s System.Private.CoreLib -r "$DOTNET_ROOT/shared/Microsoft.NETCore.App/11.0.1/*.dll" -r "verified-shop/*.dll" verified-shop/Shop.dll -c --statistics
```

## 6. 使用边界与下一步

- 本次验证限于 Linux x64 上自有的普通托管宿主与可信插件。Windows、macOS、ARM64、NativeAOT、完整游戏和长期运行负载尚未验证。可卸载上下文不提供安全隔离。
- 静态成员检查覆盖直接可见的普通引用。它可能拒绝仅在未执行分支出现的失效引用，也可能漏掉反射、跨程序集辅助方法、泛型实例、复杂继承和动态分派。友元检查仅按程序集简单名判断。`plan` 成功后仍需执行真实场景。
- 后续先在 Windows x64 上复跑构建、离线安装、路径与卸载测试，再引入一个多项目宿主，验证真实依赖版本变化和插件互相影响。已有的 88 项测试、升级样例和 IL 校验可作为 0.2 开发时的回归基线。
