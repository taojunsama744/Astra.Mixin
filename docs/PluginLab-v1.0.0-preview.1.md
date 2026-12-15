# Astra Mixin 1.0.0-preview.1 插件迁移与升级实测

**2026-12-14 · Linux x64 · .NET SDK 11.0.101 · 运行时 11.0.1 · ILVerify 11.0.1**

本次用两个独立的小项目验证插件会遇到的升级问题。一个更换源码生成器，一个更换日志接收端。所有输入都来自同一份预览版 ZIP 和六个固定版本的 NuGet 包。宿主与 Astra 插件由项目组编写，使用真实第三方组件。外部插件作者的实用反馈仍待收集。

**结论**　计数器示例换用 Astra 生成器后可以复用原插件。Serilog 升级时旧计划正确要求复核。三种日志组合的功能测试均通过，但整体严格导出均被拦截。预览包及其通过条件保持原样。

## 先看升级结果

| 变动 | 旧计划的结果 | 插件作者该做什么 |
|---|---|---|
| AutoMixins 换成 Astra，仍有相同的 `Station.Next()` | `Ready`，仅 `AM169` 提示宿主变更，退出码 0 | 检查业务输出，保留旧计划用于回退 |
| 只替换 `Serilog.Sinks.InMemory.dll` 1.0 → 2.0 | `Review`，`AM169`、`AM165`、`AM166`，退出码 3 | 核对局部变量和入口指令，单独验证候选计划 |
| 将 `Next()` 改名为 `Advance()` | `Blocked`，`AM120`，退出码 2 | 确认方法语义后修改选择器并重编插件 |
| 2.0 宿主配上 1.0 依赖，或插件目录残留同名旧版本 | `Blocked`，分别为 `AM151` 和 `AM152` | 核对实际依赖版本和加载位置，恢复一致的输入 |

前两行的原始审计见 `evidence/generation-audit.json` 和 `evidence/upgrade-audit.json`。两份报告都通过预览版 `audit` Schema。旧计划要求复核或缺失目标时，`audit`、`run` 和 `weave` 的退出码一致，未得到宿主输出或导出目录。

## 试验一　换掉源码生成器，复用已经编译的插件

`Generation/Host` 先使用 Minerals.AutoMixins 0.2.2。示例把 Minerals.CodeBuilder 0.2.2 作为分析器依赖交给编译器，两者均不进入应用的运行目录。迁移时，宿主只切换包和特性的命名空间，改用 Astra.Mixin 的 `GenerateMixin` 和 `AddMixin`。每次都检查编译器生成的 `partial class Station` 确实包含 `Next()`。

`Generation/Plugin` 只对第一个宿主编译一次。`ModifyReturnValue` 只改变生成方法的返回值。两次加载均使用同一份 `Meter.Units.dll` 和旧计划。

| 检查 | AutoMixins 宿主 | Astra 宿主 |
|---|---|---|
| 原版连续读取 A、A、B | 1、2、1 | 1、2、1 |
| 开启插件后读取 A、A、B | 10、20、10 | 10、20、10 |
| A、B 的内部计数 | 2、1 | 2、1 |
| 源类 `Counter` 首次读取 | 1 | 1 |
| 严格导出并移走原输入 | 3 个程序集通过，独立运行成功 | 3 个程序集通过，独立运行成功 |

改名对照中，宿主直接运行仍得到原版读数。旧插件因目标已不存在而停止。这个例子覆盖普通类、实例字段和简单方法。它无法证明所有生成器特性、继承关系或复杂模板都可直接迁移。

## 试验二　同一条日志发给两个接收端

宿主使用 Serilog 4.4.2 和 Serilog.Formatting.Compact 3.1.0，不引用 Astra。`Serilog/Plugin` 对 `Serilog.Sinks.InMemory` 1.0.0 编译一次。先运行原版，再只换成 2.0.0 的 DLL，最后用 NuGet 2.0.0 重建宿主。三组都使用同一份 `Station.Bands.dll`。事件为合成数据。

| 输入 | 未启用插件 | 开启后的内存接收端 | 同一事件的旁路接收端 |
|---|---|---|---|
| 29 ℃ | 无 | `cool` | 无 |
| 30 ℃ | 无 | `warm` | 无 |
| 33 ℃，已有标签 | `manual` | `manual` | `manual` |
| 没有温度字段 | 无 | 无 | 无 |

插件在 `InMemorySink.Emit(LogEvent)` 入口用 `ref` 替换当前参数，保留原事件供另一端使用。断言核对完整序列化结果、顺序和条数。三次普通导出都能在移走原输入后独立运行，原输入的文件清单与哈希保持不变，原版计划可回退。临时功能对照在试验结束后清除。

值得复核的具体差异是 `Emit` 的签名没变，但原先入口读 `_logEvents`，新版本先读 `_snapShotLock`，并增加 `Object` 和 `Boolean` 两个局部变量。脚本对新版本另建实验计划，旧文件保留。正式升级前需要根据实际业务确认这些变化。

## 20 条 ILVerify 报错来自哪里

对每组日志试验，分别将原始的六个 DLL 与待导出的六个 DLL 交给同一验证器。`Serilog.dll` 未被改写，导出前后的 SHA-256 相同。20 条错误全部来自这个文件，按程序集、规则、方法、位置、详情及重复次数逐条匹配。包括 17 条 `Unverifiable`、2 条 `InitOnly` 和 1 条 `ReturnPtrToStack`。经过织入的 `Serilog.Sinks.InMemory.dll` 以及其余四个程序集均为零条。

**严格导出依然失败。** 三次 `weave --verify-il` 均返回 `AM230`、退出码 2，未留下目标或暂存目录。同一验证器下，两个计数器宿主和随包 Shop 示例能严格导出。错误在原件中可以复现，只能说明本例未观测到新增诊断。静态校验结果也不能代替业务测试。

## 复查与复测

下面的命令从独立试验包根目录运行。`artifacts` 内的 `Astra.Mixin-1.0.0-preview.1.zip` 是原始发行包。试验脚本、日志和简报在它外面。`SHA256SUMS` 供校对文件完整性。来源仍需自行确认。

**只看结果**　打开附带的简报或 `evidence/results.json` 即可。若有 Python 3.10 或以上版本，可离线复核记录，无需 .NET 或网络。

```sh
python3 integration/PluginLab/review.py evidence
python3 eng/test_compare_il.py
python3 eng/compare_il.py evidence/swap-original.log evidence/swap-staged.log
```

前两条成功返回 0。第三条显示原有 20 条、匹配 20 条、新增 0 条、移除 0 条，同时返回 **2**。对照工具在待导出日志无错误时返回 0，在日志无法比较时返回 1，有错误时返回 2。追加 `--json` 可查看完整明细。请提供同一套可信 ILVerify 11.0.1 使用 `-c --statistics` 验证同名程序集集合的完整英文日志。路径前缀可以不同，工具不会放行任何导出，也无法根据日志判断输入来源。

**重新运行**　另需 .NET 11 SDK 和本机可信的 ILVerify 11.0.1。替换示例中的验证器路径，选择不存在的输出目录。Windows 可把 `python3` 换成 `py -3`，验证器路径指向 `ilverify.exe`。下列接入试验本轮只在 Linux x64 执行过。

```sh
python3 integration/PluginLab/pilot.py --download --verifier /path/to/ilverify --out rerun
python3 integration/PluginLab/review.py rerun
```

`--download` 从 NuGet.org 按固定版本下载六个包，逐个核对 SHA-256。离线环境可换为 `--packages 本地目录`，提供 `results.json` 的 `packages` 所列原始小写文件，如 `minerals.automixins.0.2.2.nupkg`。脚本使用隔离的临时目录及包源，执行受信任的生成器、插件、宿主和验证器。临时目录不构成安全沙箱。

省略 `--verifier` 时严格检查记为 `not-run`，离线复核会拒收这套不完整记录。完整回放脚本返回 0 表示所有断言成立，其中包括预期拒绝的场景。请以每组 `strictExport` 的状态判断具体导出结果。严格拒绝后不要自动改走普通导出。

## 本轮发布复核

- 在原始 ZIP 上重跑了 0.19.0、0.20.0、0.20.1 的三个库包 API 对照，共 9 组，另回放了 9 组旧插件。同步复核公开签名、编译诊断、七份 Schema、十个子命令、17 种错误输入及模板修复流程。日志见 `evidence/history-*.log`、`check_contracts.log` 和 `check_onboarding.log`。
- Linux x64 和 Windows x64 之前通过同包检查。此次拿两份报告尝试合并，按预期提示缺少 `osx-arm64`。macOS 原生验证暂缓。没有重新统计 Windows 测试数，也没有更改三平台合并条件。
- 检查了四个 Astra 包的实际元数据。均含第三方声明，尚无自有代码许可证和有效仓库地址。当天 NuGet 公开版本目录未返回可见版本，不能据此推断包名所有权或可注册性。明细见 `evidence/release-review.json`。本轮没有对外发布。
