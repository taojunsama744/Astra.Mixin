# Astra Mixin 1.0 接口冻结

[公开签名](PublicAPI.md) · [模组作者指南](GameMods.md) · [兼容性](Compatibility.md) · [路线图](Roadmap.md) · [机器基准](../eng/frozen-1.0.json)

冻结于 2026-12-15，参考包为 `Astra.Mixin-1.0.0-rc.3.zip`。从 RC3 到 1.0.0 保持下表的作者接口和行为。冻结与发布是两项独立决定。工作区保留 RC3 的包版本，正式版本号只用于隔离演练。

## 模组作者可以依赖什么

| 使用场景 | 1.0 约定 | 出现差异时的处理 |
|---|---|---|
| 引用 NuGet 契约包 | Mod 使用 `net11.0`。`Astra.Mixin` 的 CLR 版本为 `1.0.0.3`，Weaver 与 Runtime 为 `1.0.0.0`。保留程序集名称、区域性与签名身份 | NuGet 版本可递进。契约过旧应明确报 AM151。用原 Mod 二进制回放确认 |
| 手写特性、回调和宿主集成 | 固定三个库的 119 个公开类型及[清单](PublicAPI.md)记录的签名、枚举值、可空性、参数名和默认值、特性适用范围 | 移除、改名、改变类型、增添可能改变重载解析的入口，均须重新评审 |
| 改价格、物品和游戏规则 | `ModifyReturnValue` 接收前一项结果，可追加全部目标参数。普通返回点赋值继续传递。显式取消按原语义执行 | 对照正常、取消、异常和多 Mod 顺序。相同 DLL 仅交换输入顺序不会改变执行链 |
| 共用返回点 | 普通模式提示 AM187。严格模式阻止。独占重定向和独占覆盖始终分别由 AM134、AM184 阻止。共享槽类型冲突报 AM218 | 先核对方法、签名和偏移，再看参与者与执行顺序。优先级不能消除独占冲突 |
| 局部变量与共享状态 | 局部捕获默认只读，写回要求 `Writable = true` 和 `ref`。共享默认按 Mixin 和单次调用隔离。`InvokeAssign` 默认窗口 1，`RequireStore` 默认关闭 | 名称依赖匹配的 Portable PDB。无法证明已赋值或无法消除歧义时继续阻止 |
| 保存与复核 | 计划写 18，读取 17、18。配置、清单、名称映射维持格式 1。固定七份 [JSON Schema](schemas/plan.schema.json) | 保留原始计划。审核当前 DLL 与基线的差异后再另存。回退时恢复成套工具、DLL、依赖和计划 |
| 自动化 | 固定 11 个命令、调用形式、选项名和参数标记，保留 53 个构建期诊断、143 个织入诊断及关联。`audit` 的退出码 0、1、2、3 分别表示 Ready、用法或文件错误、Blocked、Review | 使用状态、等级和编号判断。Ready 可含提示。`run` 正常启动后透传宿主退出码 |

中文或英文提示、示例、源码路径、HTML 布局、内部实现及性能数字允许改进。编译器合成的记录辅助方法不在手写快照范围内，库包另用 SDK ApiCompat 验证二进制兼容性。不同目录构建会出现模块标识、调试路径和输入哈希差异，重建的 ZIP 不能替代同包复测。

## 冻结如何生效

1. [独立消费测试](../eng/Commands/CheckPublicApi.cs) 在新缓存中安装本地包。它逐字节核对库、CLI 和实际消费方的 DLL，再以 Roslyn 和反射读取[公开签名与程序集身份](../tests/Astra.Mixin.Tests/PublicApi.cs)。
2. [冻结检查](../eng/Commands/CheckFreeze.cs) 将公开签名分成三个库，另从编译出的 CLI 读取命令、版本、诊断和七份结构。逐项与独立的 RC3 指纹比对。只改 API 文档、或同时修改实现和清单，均不能自行批准变化。
3. [默认值回归](../tests/Astra.Mixin.Tests/ReadinessChecks.cs) 保护处理器计数、选择器、取消、捕获、共享、扩展启用和旧计划读取。完整回归另外覆盖实际改值、合并、冲突和回退。
4. 任何基准差异都先确认对既有 Mod 的影响。若确需调整，单独记录原因、迁移与回退办法，重跑真实旧插件及同包验收。冻结检查不自动改写参考指纹。

已完成 Release 构建和打包后，在源码根目录运行以下命令。

```sh
dotnet run --project eng -c Release -- check-freeze
dotnet run --project eng -c Release -- check-public-api
dotnet run --project eng -c Release -- test-freeze
dotnet run --project eng -c Release -- test-portable
dotnet test Astra.Mixin.slnx -c Release --no-restore
```

对下一个包进行升级演练时，使用 `dotnet run --project eng -c Release -- check-previous 原始RC3.zip --packages` 和 `dotnet run --project eng -c Release -- check-upgrade-lab --previous 原始RC3.zip --verifier ILVerify路径`。第一项实际运行三个原插件，第二项更换库并恢复旧启动器字节，检查 Ready、Review、Blocked 和撤销。

## 同包验收

| 核验项 | 固定值 |
|---|---|
| RC3 ZIP 的 SHA-256 | `2e215f8e145519dff98c2b29c2aec553338b2d1611e2b7253acf953656544960` |
| Shop 绑定摘要 | `6de90421cc7e862375a67a21d2293c1d16d6ab07e31874195f46c5bc601dc10f` |
| 平台 | `win-x64`、`linux-x64`、`osx-arm64` |

十项同包检查覆盖清单、进程身份、计划、审计、回调、导出、本地工具、首次开发、冲突恢复和公开 API。[复测入口](../eng/Commands/VerifyRc3.cs) 还验证启动器、原包的 1,594 项测试、IL、规模和模组向导。工作区另有 3 项新冻结回归，因此源码测试数为 1,597。Windows 和 Linux 分别在 SDK 11.0.100 / CLR 11.0.0 和 SDK 11.0.101 / CLR 11.0.1 上通过了这套冻结版回归。

Windows 和 Debian x64 已使用同一份 ZIP，十项结果和绑定摘要一致。Debian 运行于 QEMU 软件模拟的独立 Linux 环境。Linux 启动器发布首次超过 300 秒，复测仅延长发布等待时间，实际启动、诊断和入口检查通过。macOS ARM64 需要真实的 Apple Silicon 环境。交叉发布只确认 Mach-O、目标架构和入口，不能替代现场运行。

### Linux 分配断言复核

Linux 原包首轮 1,593 项通过、1 项失败。`Share` 的结果正确，在一次 10,000 次调用的区间里测得 24,624 字节。原始断言单独复测五次通过，完整重放以及全新解压、Linux 本地编译后的第二次完整回归均为 1,594 项通过。两种运行设置合计 384 个独立计量窗口全部为零。首次异常的具体来源尚未确定，保留为后续观察项。

[工作区测试](../tests/Astra.Mixin.Tests/ShareChecks.cs) 使用相同的独立循环预热和计量，连续三组各 10,000 次，要求每组校验和正确、当前线程分配为零。只分配一个对象的对照也能检测到 24 字节。保留零字节要求和首轮记录，不取最好一组，不改动原包或运行时代码。

解压 `Astra.Mixin-1.0.0-rc.3-Mac-arm64-Retest.zip`，在原生 Apple Silicon 终端、Python 3 和 .NET 11 SDK 环境中执行以下命令。包内含未修改的 RC3、两份既有同包报告及本地 ILVerify 工具包。

```sh
shasum -a 256 -c SHA256SUMS
sh Verify-Mac.command
```

成功后 `Mac-Results/osx-arm64.json` 是原始同包结果，`verification.json` 是扩展结果。只有三份平台报告齐全且一致才会写出 `platforms.json`。保留完整目录以便复核。缺少平台时不得宣称三平台全部通过。
