# Astra Mixin 0.3.1 · 升级检查与冲突报告

[快速开始](../README.md) · [库 API](API.md#计划与升级检查) · [诊断编号](Engineering.md#错误定位) · [上版注入能力](Release-v0.3.0.md)

**宿主升级以后，原来选中的指令还在做同一件事吗？** 这次测试把运费示例中的 `Charge(kg)` 换成了 `Estimate(kg)`。两版都把 `int` 写入 `V_0`，写入位置都是 `IL_0007`。只检查类型、槽位、位置和命中数量时，插件仍然能够加载执行。新版对照旧计划后报告 `AM165`，并在启用基线保护时阻止运行和导出。

## 看三份实际报告

| 报告 | 观察结果 | `audit` 退出码 |
|---|---|---:|
| [正常共享](Audit-v0.3.1-Shared.html) | 两个包装器和一个结果变换共同作用于同一调用，按计划进入 | 0 |
| [升级后需要复核](Audit-v0.3.1-Drift.html) | 同一槽位的写入来源从 `Charge` 变为 `Estimate`，报告并排列出前后指令 | 3 |
| [重定向冲突](Audit-v0.3.1-Conflict.html) | 同一位置两个 `Redirect` 争用最终调用，同时列出可组合的相邻处理器 | 2 |

三份 HTML 均由 [CLI 集成测试](../eng/Commands/CheckAudit.cs) 生成。下载后用浏览器打开即可展开各个指令位置，无需联网。JSON 报告适合自动化流程，`Findings` 提供诊断，`Sites` 按物理位置展示处理器链。依赖图构建失败等问题可能使后续位置无法解析，修复阻断项后应再次运行检查。

## 怎样接入升级流程

1. 在已经通过业务验证的宿主和插件组合上执行 `plan --json`，将输出保存为基线。也可以保留上次成功导出的 `astra-plan.json`。
2. 更换宿主或插件后对当前原始文件执行 `audit --baseline`。需要网页报告时使用 `--html`，输出路径必须是新文件。不要把 `audit --json` 的诊断报告用作基线。
3. 检查状态为 `Review` 时先核对新旧指令、插件配置和实际业务结果。状态为 `Blocked` 时修复签名、依赖或冲突。通过验证后另存新计划，保留旧文件供回溯。
4. 在 `run` 或 `weave` 上指定 `--baseline`，使用同一批内存快照完成检查和执行或导出。省略时沿用已有行为。

在完整包根目录可以使用以下命令验证正常共享。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/parcel/Parcel.Desk.dll --mods demo/parcel/mods --json > known-good.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/parcel/Parcel.Desk.dll --mods demo/parcel/mods --baseline known-good.json --html audit.html
dotnet cli/Astra.Mixin.Cli.dll weave demo/parcel/Parcel.Desk.dll --mods demo/parcel/mods --baseline known-good.json --out verified-parcel
dotnet verified-parcel/Parcel.Desk.dll 4
```

预期结果为 `kg=4 amount=14 charges=1 quotes=1`。没有基线时，`audit` 只验证当前组合。`ComparedToBaseline` 说明是否完成了历史对照。命令或文件错误返回 1。`run` 成功启动程序后仍透传宿主的退出码。

## 实际工程兼容性

这次使用 Astra 自己的 CLI 作为多程序集宿主。[PlanStats 插件](../samples/PlanStats/Statistics.cs) 作用于单独的 `Astra.Mixin.Weaver.dll`，统计内层 CLI 计划中的宿主、Mod 与处理器数量。统计信息写到标准错误，标准输出保留完整 JSON。0.3.0 和 0.3.1 的 CLI 均完成了内存运行。新版还验证了独立导出运行，并在对照旧版时识别出被修改的依赖程序集方法。

这个测试发现并修复了 `AM140` 的一次误报。CLI 通过 `System.Runtime` 引用 `System.String[]`，Mono.Cecil 通过 `netstandard` 声明同一返回类型。现在只有平台程序集在元数据中能转发到同一个类型定义时才使用等价判断。两个不同业务程序集里的同名类型仍不能互换。

## 回归与性能

| 检查 | 本次结果 |
|---|---|
| 编译与测试 | Debug、Release 均为 0 警告、0 错误，各 249 项通过，较 0.3.0 新增 27 项 |
| 基线与冲突 | 100 个插件、700 个处理器反序输入后与基线一致。同一调用上的 400 个处理器正确归为共享位置 |
| 并发与恢复 | 12 组乱序计划，4 个工作线程共 10,000 次完整轨迹检查，200 个取消位置，700 个异常位置，12 个上下文释放后弱引用失效 |
| 独立 IL 校验 | 常规与压力测试 930 个方法，四组业务示例及插件 47 个，织入后的 Weaver 与统计插件 760 个，合计 1,737 个 |
| 旧版本 | 0.1.0 的七种宿主升级情形，以及 0.1.1、0.1.2、0.2.0、0.2.1、0.3.0 随包示例。可读取原版 0.3.0 的计划 |
| 平台 | Linux x64 原生执行。Windows x64 和 macOS ARM64 经过交叉发布、启动器格式和运行时标识检查，尚未原生运行 |

同一台 Linux x64 环境，使用 .NET SDK 11.0.101、运行时 11.0.1、Mono.Cecil 0.11.6。100 个插件的基础负载没有额外启用包装器。

| 基础负载 | 0.3.0 | 0.3.1 |
|---|---:|---:|
| 织入阶段中位数 | 40.02 ms | 37.63 ms |
| 织入阶段当前线程托管分配 | 8,311,232 B | 8,354,000 B |
| 预热后的单次混合调用 | 8.43 µs | 8.53 µs |
| 单次混合调用当前线程托管分配 | 4,800 B | 4,800 B |

新增指纹计算后，这一负载下织入阶段多分配 42,768 字节，约 0.51%。计时会随进程调度与 JIT 波动。0、1、10、50、100 个 Mod 的基础负载中，两版生成的宿主字节和处理器报告指纹一致。每组运行三个独立进程，预热两轮，计时九轮，取各进程中位数的中位数。以上基准测量织入和执行，不含基线 JSON 解析或 HTML 渲染。[各进程数据与指纹](Stress-v0.3.1.json)

## 复测与限制

完整包中的集成测试需要 Python 3.9 及以上版本和 .NET 11 SDK，临时构建的升级样本无需额外下载依赖。第二组命令另需原始 0.3.0 压缩包。对照脚本在解压前校验旧包 SHA-256。

```sh
python3 eng/check_audit.py --bundle
python3 eng/check_audit.py --bundle --previous ../Astra.Mixin-0.3.0.zip --reports examples
python3 eng/compare_stress.py ../Astra.Mixin-0.3.0.zip > comparison.json
```

使用 `--verifier ./verify-tools/ilverify` 可对织入后的 Weaver 和统计插件执行额外独立校验。源码构建后运行上述检查可省略 `--bundle`。

本地包版本为 `0.3.1`，程序集版本保持 `0.3.0.0`。旧计划不包含方法体和局部布局指纹，目标程序集变化时会提示 `AM168`。保存的计划不带数字签名，应从可信来源取得。静态检查不能证明业务等价，也不能识别所有来自被调函数、动态依赖、配置和数据的变化。请只使用可信插件，并在实际应用中验证关键行为。
