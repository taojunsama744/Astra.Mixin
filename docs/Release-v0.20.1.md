# Astra Mixin 0.20.1 · 候选版前的首次使用与兼容性评审

[快速开始](../README.md) · [公开 API 清单](PublicAPI.md) · [诊断表](Engineering.md#错误定位) · [Java Mixin 对照](MixinParity.md#路线与进度) · [验证记录](Compatibility-v0.20.1.json)

**结论**　0.20.1 适合继续进行本地插件开发和升级演练。首次编写插件、定位错误和比较旧计划的流程已有自动验证。1.0 接口仍在评审中，尚未发布公开候选版。

## 用一个插件验证完整流程

用 .NET 11 SDK 在完整包根目录运行以下命令。`First` 应是尚未创建的目录。

```sh
dotnet cli/Astra.Mixin.Cli.dll new team.first --out First
dotnet build First/Plugin/Plugin.csproj -c Release --source ./packages
dotnet cli/Astra.Mixin.Cli.dll run First/Host/bin/Release/net11.0/Pulse.App.dll --profile First/profile.json
```

1. 第一次运行得到 `readings=4,13,2,18 units=1,17 accepted=4`。进入 `First` 后也可以直接复制生成的 README 中的三条命令。完整包会给出 CLI 和离线包源的相对路径。
2. 把 `First/Plugin/Bonus.cs` 中的 `int channel` 临时改成 `long channel`，再次构建。此时宿主参数和回调的输入类型不一致，构建报告 `ASA004`。运行 `dotnet cli/Astra.Mixin.Cli.dll explain ASA004` 查看建议。
3. 改回 `int channel`，将 `+ 1` 改为 `+ 2`。构建成功后再运行，读数为 `5,14,3,19`。若构建失败，输出目录可能还保留上一次成功生成的 DLL。
4. 把 `First/profile.json` 的 `features` 改为 `[]`，只需重跑最后一条命令，读数恢复为 `3,12,1,17`。

## 从 0.20.0 升级

插件特性和回调写法保持原样。建议配套使用 0.20.1 的四个包。保留原始宿主、插件和上一份已批准计划，在副本上做升级检查。

| 情形 | 0.20.1 的行为 | 建议 |
|---|---|---|
| `weave Host.dll --out --json` | 旧版可能创建名为 `--json` 的目录并返回成功。本版在访问宿主前返回 1 | 用 `weave Host.dll --out Woven` 指定一个新目录。需要 JSON 计划时使用 `plan Host.dll --json` |
| CLI 参数重复、拼错或缺值 | 指出有问题的参数，并向标准错误流输出对应的帮助命令 | 单值选项及 `--json` 传一次。`--mod`、`--lib` 等带 `Repeatable` 标记的选项仍可重复。以短横线开头的相对路径加 `./` |
| 想看命令用法，或者把开关传给宿主 | `plan --help` 和 `help plan` 直接显示示例。`run Host.dll -- --help` 交给宿主处理 | 用 `--version` 确认当前工具版本 |
| `explain AM134` 查找冲突处理建议 | 无编译期关联的 AM 编号可以直接查询。如有旧关联，默认仍返回编译期条目 | 用 `explain AM120 --weaver` 直接查看织入建议。见 [AM134 实例](Audit-v0.20.1-RoasteryConflict.html) |
| 目录中有多个 `astra.mod.json` | 清单 JSON 解析失败时，`AM240` 标出配置中填写的相对路径 | 按路径、字段和 JSON 行号修正对应文件，再运行 `resolve` |
| 已保存的显式 DLL 计划被重新排序 | 旧版可能仍给出 `Ready`。本版用 `AM160` 阻止执行和导出 | 从已验证的旧输入恢复计划。先查明为何重排，避免直接用待升级的宿主覆盖旧基线 |
| 使用带预发布后缀的本地 CLI | 新模板的 `PackageReference` 保留 `-rc.1` 等后缀并去除构建元数据 | 插件自己的清单仍使用稳定三段版本。测试中的预发布包只在临时目录生成 |

### 复核计划的顺序

在旧版本完整包中保存 Shop 的计划，然后在新版本中传入相同的宿主与插件文件及 `--baseline`。下面用当前包演示命令结构。实际升级时把第一条命令生成的文件保存在单独的位置。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/Shop.dll --mods demo/mods --json > shop-plan.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/Shop.dll --mods demo/mods --baseline shop-plan.json --json
```

有效的同输入计划返回 `Ready`。`Mods` 在直接指定 DLL 时按程序集名排序，使用配置时遵守解析出的加载顺序。`Hooks` 则按目标、执行阶段、优先级和后续排序条件排列。直接指定 DLL 时，同优先级、同 `Order` 的不同 Mixin 按 ID 比较，不能套用 DLL 排序。生成计划和检查快照共用 [HookOrder](../src/Astra.Mixin.Weaver/HookOrder.cs)，校验时逐对比较。

请区分结构不成立和两次有效计划之间的变化。前者返回 `AM160`，后者用 `audit` 的变化项做复核。`audit` 返回 0 表示通过，3 表示需要复核，2 表示阻止，1 表示用法或文件错误。`run` 和 `weave` 加上 `--baseline` 也会在复核或受阻时停下。有效的 JSON 不能证明来源，基线应和批准记录一起保存。

## 公开接口评审

[签名清单](PublicAPI.md) 从实际编译的程序集提取。三个程序集共 112 个公开类型、628 行公开或受保护的成员声明。与 0.19.0、0.20.0 对照时排除了文档的版本说明，签名部分逐字相同。

| 范围 | 本轮核对 | 1.0 前的建议 |
|---|---|---|
| `Astra.Mixin` | 54 个类型，219 行成员。核对特性适用范围、枚举值、参数名、可空性和默认值 | 将插件特性和回调语义列为优先稳定的契约。性能调整须验证省略参数的普通写法 |
| `Astra.Mixin.Weaver` | 57 个类型，402 行成员。覆盖请求、扩展、计划、审计和冲突归属 | 公开记录的构造器、属性和序列化字段分别评审。增加必需字段前须给出格式升级方案 |
| `Astra.Mixin.Runtime` | 1 个类型，7 行成员。验证独立加载、入口调用和卸载 | 保留加载上下文生命周期和入口参数传递行为 |
| 诊断与自动化 | 原有 47 条编译期查询数据一致，另有 136 条 AM 说明。计划格式 17，配置和插件清单格式 1 | 自动化读取退出码和 JSON 字段。人类可读提示允许改进 |
| 插件升级 | 分别回放两版原包内的 Workshop、Generic、Twin。核对原始 DLL、旧计划、运行结果及 `AM332`、`AM196` | 对已验证组合记录支持范围。更多第三方插件仍需实际试用 |

[行为回归测试](../tests/Astra.Mixin.Tests/ReadinessChecks.cs) 也覆盖签名清单看不到的细节。例如默认 `Require = 1`，`Allow = -1`、`Expect = -1` 和 `Ordinal = -1` 各自有独立语义，`InvokeAssign` 默认在赋值之后观察，`Unique` 冲突默认隔离，回调默认不可取消。

## 兼容性矩阵

| 环境 | 结果 |
|---|---|
| Linux x64，SDK 11.0.101，运行时 11.0.1 | Debug 和 Release 各 1,413 项通过。实际运行 Roslyn 修复、离线包和大规模测试 |
| Linux x64，SDK 11.0.100，运行时 11.0.0 | 隔离工程中 1,413 项通过，打包插件、离线查询和大规模测试通过。源码仓库仍以 11.0.101 为起点 |
| Windows x64 和 macOS arm64 | 交叉发布并检查启动器格式和运行时目标。尚缺两台对应系统上的原生执行记录 |

上一版的 1,402 个用例全部保留，新增 11 个。另有入门、包消费、升级、示例、IL 和规模检查，未重复计入单元与集成测试总数。规模用例覆盖 8,192 个生成方法、256 个插件、1,024 个钩子、32 组闭合泛型和 256 个取消位置。上版的[性能测量](Release-v0.20.0.md)保留为历史数据，本轮没有给出新的提速结论。

### 如何复测

从[源码构建与打包](../README.md#4-从源码构建与验证)后运行。第一条命令使用临时目录和本地包源，构建一次带预发布后缀和构建元数据的 CLI。后两条历史回放只在持有原始归档时运行，脚本先核对 SHA-256。

```sh
python3 eng/check_onboarding.py --prerelease
python3 eng/check_packages.py
python3 eng/check_previous.py artifacts/Astra.Mixin-0.19.0.zip
python3 eng/check_previous.py artifacts/Astra.Mixin-0.20.0.zip
```

在解压后的完整包里可以直接执行 `python3 eng/check_onboarding.py --bundle`。仅运行示例无需安装 Python。

## 正式候选版前的待办

- 在 Windows x64 和 macOS arm64 上运行[同一套验证](../.github/workflows/verify.yml)，包括包安装、命令转发、代码修复和 IL 校验。
- 明确首个稳定版承诺的程序集、CLI 与 JSON 兼容范围。C# 12 和较旧运行时留待稳定版前单独评估。
- 保留[能力对照](MixinParity.md)中的 CLR 边界，包括开放泛型、异步状态机和部分按引用签名。继续用真实插件需求决定扩展顺序。
- 公开发布前确认 Astra 自有代码的许可和包名归属。本轮只交付本地压缩包和离线 NuGet 包。
