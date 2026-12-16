# Astra Mixin 0.4.0 · 成员合并与实例处理器

[快速开始](../README.md) · [成员合并 API](API.md#成员合并) · [声明与诊断](Engineering.md#错误定位) · [成员映射报告](Audit-v0.4.0-Members.html)

**两个插件可以为同一个宿主对象分别维护状态。** 一个插件通过 `[Shadow]` 使用原始私有字段和方法，通过 `[Unique]` 增加自己的字段和辅助方法。另一个插件可以选用相同的字段名与方法名。织入器会为每份新增声明分配独立的私有名称，并在原始文件之外生成宿主副本。

## 三条命令验证

在完整包根目录使用 .NET 11 运行时执行以下命令。

```sh
dotnet demo/ledger/Ledger.App.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/ledger/Ledger.App.dll --mods demo/ledger/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/ledger/Ledger.App.dll --mods demo/ledger/mods
```

[原始账户](../samples/Ledger/App/Program.cs) 的输出是 `A=10,20 B=10 balances=20,10`。启用插件后得到 `A=12,31 B=12 balances=31,12`。最后两项余额直接来自宿主的 `Balance` 属性。

| 执行位置 | 账户 A 第一次 | 账户 A 第二次 | 账户 B 第一次 |
|---|---:|---:|---:|
| 入账前余额 | 0 | 12 | 0 |
| [双次奖励](../samples/Ledger/Pair/Pair.cs) 通过入口 `ref` 调整本次入账额 | 10 | 15 | 10 |
| 宿主完成原始入账 | 10 | 27 | 10 |
| [连续奖励](../samples/Ledger/Bonus/Bonus.cs) 调用私有 `Bonus` 方法 | +2 | +4 | +2 |
| 处理器写回私有字段与返回值 | 12 | 31 | 12 |

`plan` 列出 2 个处理器和 8 条成员映射。其中 2 条绑定已有成员，其余 6 条分别是 2 个新增字段、2 个辅助方法和 2 个处理器。合并后的方法可以直接用 `this`。独立的静态 Mixin 仍按旧规则运行。

## 升级与失败处理

- 契约程序集版本为 `0.4.0.0`。先升级加载器和工具，再部署引用 0.4 的 Mod。旧加载器遇到更高版本的契约会返回 `AM151`。保留原始宿主文件，更换插件后从原始文件重新生成。
- 已有普通插件可以沿用公开静态处理器。要迁移某个类时，给所有字段、辅助方法明确标记角色，把初始化表达式改为默认值或处理器中的延迟初始化。实例回调去掉 `CaptureInstance` 及显式宿主参数。仍需外部访问的帮助类和程序集应保留在部署中。
- 不含成员合并的计划继续写入架构 1，含成员合并的计划写入架构 2。读取 0.3.0 的无版本计划时沿用保守的升级检查。0.3.1 基线可以直接对照原版输入。
- [CLI 集成测试](../eng/Commands/CheckMembers.cs) 只把私有 `Bonus` 从 `2 * visit` 改成 `3 * visit`，保持 `Earn` 不变。对照之前保存的计划后，`audit` 报告 `AM176`，带基线的 `run` 和 `weave` 均返回 3。宿主没有运行，导出目录没有创建。
- 方法失配、只读字段写入和类型布局错误会阻止织入。可在 [检查结果](Audit-v0.4.0-Members.html) 查看模板声明与实际生成的成员名。其他报告展示 [合法共享](Audit-v0.4.0-Shared.html)、[局部变量来源改变](Audit-v0.4.0-Drift.html) 和 [重定向冲突](Audit-v0.4.0-Conflict.html)。

## 验证范围

在 Linux x64、.NET SDK 11.0.101、运行时 11.0.1 上执行。Debug 与 Release 各 300 项常规测试通过，构建均为零警告、零错误。上版 249 项测试全部保留。以下为独立检查，不重复计入常规测试数量。

| 检查 | 实际覆盖 |
|---|---|
| [成员合并测试](../tests/Astra.Mixin.Tests/MemberChecks.cs) | 100 个 DLL 使用相同的模板类、字段和方法名称。100 条映射读取原始字段，另有 300 个彼此独立的私有成员。32 个对象各重复调用 10 次，逐次核对结果。该用例已计入常规测试。 |
| [原有压力测试](../tests/Astra.Mixin.Tests/StressChecks.cs) | 100 层包装、单方法 600 个处理器、整个宿主 700 个处理器。检查 4 个工作线程共 10,000 次调用、取消、异常恢复、并发规划和卸载。 |
| 导出 | Ledger 验证完整导出。该示例没有引用额外的外部帮助类，另拷贝宿主 DLL、runtimeconfig 和契约 DLL 即可独立运行。其他插件仍可能需要自己的 DLL。 |
| 跨版本 | 使用 0.1.0 到 0.3.1 的历次存档示例。0.3.0 旧 CLI 还作为多程序集宿主运行。不同契约版本会改变输出程序集指纹，同一契约下开启和关闭统计插件的计划文本完全一致。 |
| 平台 | Linux x64 原生启动。Windows x64、macOS ARM64 完成交叉发布和启动文件检查，尚未在对应系统原生运行。 |

### 旧负载回归

[原始测量数据](Stress-v0.4.0.json) 来自 0、1、10、50、100 个插件的相同测试驱动。每种配置运行三个独立进程，轮换执行顺序。下表是 100 个插件时各进程中位数的中位数。基础负载在两个版本中的处理器报告哈希一致。

| 配置 | 织入 | 首次调用 | 混合热调用 | 直接变换热调用的托管分配 |
|---|---:|---:|---:|---:|
| 0.3.1 | 39.72 ms | 39.87 ms | 8.65 μs | 0 B |
| 0.4.0 | 37.89 ms | 41.68 ms | 8.36 μs | 0 B |
| 0.4.0 加 100 层包装 | 44.44 ms | 55.91 ms | 14.53 μs | 0 B |

本组数据用于观察原有注入路径。成员插件的功能和隔离在单独用例中验证。这些时间受 JIT、负载及测量噪声影响，不能推断真实业务提速，也未测量每个宿主实例新增字段的内存成本。

## 复测

源码构建后从项目根目录执行。原始版本 ZIP 可选，去掉 `--previous` 即可只检查当前版本。最后一条基准命令需要原版 0.3.1 发行包。完整压缩包中的两个 CLI 测试脚本还可加 `--bundle` 来使用随包二进制文件。

```sh
dotnet test Astra.Mixin.slnx -c Release --no-restore
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress
python3 eng/check_members.py --previous artifacts/Astra.Mixin-0.3.1.zip
python3 eng/check_audit.py --previous artifacts/Astra.Mixin-0.3.0.zip
python3 eng/compare_stress.py artifacts/Astra.Mixin-0.3.1.zip
```

## 当前限制

只处理有权扩展的普通托管程序和受信任的插件。成员合并要求每个类至少有一个处理器。只复制明确声明的字段与普通方法。没有迁移构造器、初始化逻辑、接口和属性，也没有加入 `Overwrite`。新增字段可能影响依赖私有反射或对象布局的代码。部署前应验证存档、序列化和并发语义。详细边界见 [API 手册](API.md#合并边界)。
