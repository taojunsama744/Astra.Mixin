# Astra Mixin 0.2.0 · 方法内部注入

[快速开始](../README.md) · [API 手册](API.md) · [诊断手册](Engineering.md) · [上版记录](Release-v0.1.2.md)

2026 年 12 月 12 日 · 本地开发版 · C# 15 · .NET 11

**这版可以在方法内部选择一次调用、一次字段读写，或两个边界之间的一段指令。** 同一个方法中出现多次相同的调用时，插件可以只改动其中一次。所有匹配都发生在写入补丁之前。

## 用一张小票验证

[面包店程序](../samples/Bakery/Program.cs) 两次调用同一个实例方法 `PriceBook.Charge`。第一笔是普通商品，第二笔是促销商品。[促销插件](../samples/BakeryPromo/Promotion.cs) 用五个处理器选中两条指令。普通商品的计算保持原样。

| 顺序 | 执行位置 | 行为 |
|---|---|---|
| 1 | 第二次计价前 | `At.Invoke` 和 `Shift.Before` 输出 `before-offer` |
| 2 | 第二次计价的数量参数 | 从普通商品金额的写入处开始限定范围，`ModifyArg` 将满 4 件的数量减 1 |
| 3 | 同一次计价 | `Redirect` 收到原始价格表和新数量，单价减 1 元 |
| 4 | 计价正常完成后 | `Shift.After` 输出 `after-offer` |
| 5 | 促销金额写入小票后 | `At.Field` 和 `FieldAccess.Write` 读取更新后的金额，输出 `posted=12` |

在完整包根目录执行以下命令。

```sh
dotnet demo/bakery/Bakery.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/bakery/Bakery.dll --mods demo/bakery/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/bakery/Bakery.dll --mods demo/bakery/mods
dotnet cli/Astra.Mixin.Cli.dll weave demo/bakery/Bakery.dll --mods demo/bakery/mods --out bakery-export
dotnet bakery-export/Bakery.dll 7
```

| 促销商品件数 | 原程序总价 | 插件启用后 | 普通商品金额 |
|---:|---:|---:|---:|
| 2 | 15 | 13 | 5 |
| 4，默认值 | 25 | 17 | 5 |
| 7 | 40 | 29 | 5 |

## 选择器语义

- 方法内部的观察回调可以接收外层实例和外层方法的全部参数，也可以无参。它们不接收 `CallbackInfo`，不支持中途取消。`Before` 运行时，操作所需的表达式已经求值。操作抛出异常时跳过 `After`。
- `Slice` 支持用调用或字段访问指定起点和终点，允许只指定一端。边界可以用签名、读写方向和序号区分。默认包含两个边界。先选区间，再核对候选总数 `Require`，最后应用从 0 开始的 `Ordinal`。
- `ModifyArg` 可以显式指定索引，也可以根据返回类型推断唯一匹配的参数。处理器可以接收当前实参或全部实参。`CaptureReceiver` 额外传入被调用对象。后续处理器可见先前的修改。
- 实例 `Redirect` 的首参是所选调用的声明类型，接口调用按接口类型匹配。虚调用的空接收者检查仍然有效。原始接收者及实参表达式只求值一次。同一位置只允许一个重定向。
- `plan --json` 新增 `Members`、`Shift`、`Access`、`Slice` 和 `CaptureReceiver`。`ArgumentIndex` 包括实际推断出的索引。范围与位置都使用原始 IL 的字节偏移。源码行号与指令偏移没有固定关系。

详见 [完整语法与示例](API.md#方法调用和字段读写)。编译期诊断新增 `ASA005`、`ASA006`，加载前新增 `AM135–AM137`。匹配计数错误 `AM131` 会列出所选成员、范围和最多八个候选位置。

## 升级与兼容性

本版 NuGet 包版本为 `0.2.0`，程序集版本升至 `0.2.0.0`。建议先升级 CLI 或宿主使用的 Runtime，再编译使用新注入点的插件。已用存档中的 0.1.0、0.1.1 和 0.1.2 插件验证原有示例。反向验证时，0.1.2 的 CLI 对 0.2.0 插件报告 `AM151`，避免旧实现静默忽略新选择器。其他旧插件仍需根据具体宿主复测。

## 本次验证

Linux x64 · .NET SDK 11.0.101 · 运行时 11.0.1 · Mono.Cecil 0.11.6

| 项目 | 结果 |
|---|---|
| 核心测试 | 旧版 112 项，加上 [新增 52 项](../tests/Astra.Mixin.Tests/AdvancedSiteChecks.cs)，Debug 与 Release 各 164 项通过，0 警告、0 错误 |
| 独立 IL 验证 | 三个测试宿主 59 个方法，面包店及其插件 12 个，Market 五个程序集 8 个，Shop 宿主 6 个，共 85 个方法 |
| 业务示例 | 面包店 2、4、7 件均验证内存运行与导出结果一致，输入哈希保持不变。多程序集 Market 与旧插件的 7 种宿主升级场景通过 |
| NuGet | 在空缓存中安装 CLI，编译契约包消费者和面包店插件，运行 Runtime 与 Weaver 示例。错误声明触发 `ASA006` |
| 平台 | Linux x64 原生运行。Windows x64 和 macOS ARM64 通过交叉发布、启动器格式及运行时标识检查，尚未在对应系统原生运行 |

一次基类调用在功能测试中得出了正确结果，独立校验仍报告 `ThisMismatch`。原因是原始 `this` 被暂存在普通局部变量中，丢失了校验器要求的来源信息。修复后，原始接收者留在求值栈上，只在处理器需要时复制一份。该基类调用已加入常规测试和 IL 校验样本。

完整包可以直接运行 `python3 eng/check_bakery.py --bundle` 和 `python3 eng/check_market.py --bundle`。源码复测见 [构建说明](../README.md#4-从源码构建与验证)。另装 `dotnet-ilverify 11.0.1` 后，可运行 `dotnet tests/Astra.Mixin.Tests/bin/Release/net11.0/Astra.Mixin.Tests.dll --verify-il ./verify-tools/ilverify` 校验三个临时测试宿主。

## 已知限制

本版处理可信的普通托管程序集。暂不处理值类型接收者、构造器、带前缀的操作、泛型调用、按引用的被调用参数、字段地址操作与任意局部变量捕获。`Slice` 依据原始指令的线性顺序，不能证明某个分支一定执行。编译优化或宿主升级后，应重新查看计划并复测业务结果。
