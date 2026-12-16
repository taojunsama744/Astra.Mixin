# Astra Mixin 兼容性约定

[快速开始](../README.md) · [接口冻结与同包复测](Freeze-v1.0.md) · [当前验收记录](Roadmap.md#验收记录) · [公开签名](PublicAPI.md) · [运行时语义](API.md)

## 1.3 至 1.7 的预览升级

当前版本为 [1.7.0-preview.1](Release-v1.7.0-preview.1.md)，契约程序集为 `1.7.0.0`。1.3 和 1.4 沿用计划格式 19。1.5 和 1.6 写入格式 20。1.7 写入格式 21，允许读取有效的 17 至 20 基线。1.0 冻结基线保持原样。

- 表达式新增 `Definition`、单处 `@(...)` 捕获、通配符、位运算、类型和数组操作。`WrapOperation` 支持强类型表达式包装。`AM188` 默认提示共享表达式修改，可单独启用 `--strict-expressions`。
- `AutoMerge` 默认关闭。1.7 在 `MemberKind` 末尾增加 `NestedType = 9`、`VirtualOverride = 10`、`Intrinsic = 11` 和 `IntrinsicDisplace = 12`。计划和审计的外部读取器须更新枚举。编译器增加 `ASA048` 至 `ASA050`，织入器增加 `AM343` 至 `AM345`。
- 配套升级 CLI、运行时和契约包，使用原始宿主和旧模组执行 `audit --baseline`。确认目标方法、接口、初始化顺序和嵌套类指纹，再以新文件名保存计划。回退时一起恢复原工具、原始游戏、对应的模组和基线。旧加载器遇到更高契约会报 `AM151`。

## 1.2 成员合并预览

`1.2.0-preview.1` 的契约程序集为 `1.2.0.0`。`UniqueAttribute` 扩展到属性和事件。`MemberKind` 在原枚举末尾追加 `UniqueProperty = 7`、`UniqueEvent = 8`。编译诊断增加 `ASA046`、`ASA047`，织入诊断增加 `AM341`、`AM342`。[两模组示例](Members.zh-CN.md)演示如何通过接口共享状态。

1.2 写入计划格式 19，继续读取格式 17 和 18。消费计划的工具应更新枚举列表，并同时核对属性、事件、访问器和后备字段。RC2 Local.4、RC3 和 1.1 的插件可用原二进制试运行。旧版加载器会以 `AM151` 拒绝依赖新契约的模组。回退时请一起恢复对应版本的工具、插件、原始游戏和计划，保留新旧两套输出。不要直接修改计划版本号。

## 1.1 表达式预览

`1.1.0-preview.1` 的契约程序集为 `1.1.0.0`。1.0 的方法、默认值和三参数 `ModifyExpressionValue` 保持原样，新增单参数构造器与 `ExpressionAttribute`。构建诊断增加 `ASA045`，织入诊断增加 `AM340`。请同步升级 CLI、游戏加载器与契约包。

1.1 写入格式 18。新表达式使用 `ModifyExpressionValue`、空 `Operation` 和 `Selections[].PointSpec` 中的 `Expression ` 前缀。旧工具无法消费这种新绑定。保留原版插件、游戏与计划以便整体回退。1.0 冻结文件不改动，校验脚本会逐项核对新增接口，再与 RC3 原始指纹比对。

## RC3 的升级与回退

| 项目 | 旧版输入 | RC3 行为 |
|---|---|---|
| 契约 DLL | RC2 Local.4 为 `1.0.0.2` | RC3 为 `1.0.0.3`。旧插件用新版核对，新编译的插件不要交给旧加载器。旧工具遇到更高契约应以 AM151 停止 |
| 计划 | 格式 17 | 直接读取，重新规划只写 18。发布版 JSON Schema 对应新版输出。旧工具使用旧计划 |
| 计划与审计扩展 | 原字段不改名 | 新增 `WrapWithCondition`、`ModifyReceiver`，可选 `PrimaryHandler`、`Shares`、`LocalSymbol`、捕获 `Symbol/Writable`、赋值 `Through`。外部工具需更新枚举与结构检查 |
| 生成器 | 显式桥接名、仅顶层类映射 | 显式写法保留，可选命名推导、构造工厂与显式成对的嵌套类型映射。开发名不再唯一时要确认签名 |
| 运行环境 | 旧游戏可能指定 .NET 8 或 10 | 契约、SDK 工程和 CLI 使用 .NET 11。原运行环境和目标 DLL 能否在 11 上工作需分开验证，见[实验记录](Research.md) |

1. 备份旧工具、宿主、插件、符号、依赖、配置和已批准计划。保存进行游戏实测时使用的独立存档。
2. 用同包 CLI 和原插件执行 `audit --baseline 原计划.json --json`。`Ready` 后再试运行。遇到 `Review` 先审阅变动，遇到 `Blocked` 先修复冲突。不要修改原 JSON 的版本号。
3. 只有准备使用新声明时再重编 Mod。用新目录保存格式 18 的计划及验证结果。回退时退出新会话，把原工具、插件及计划作为一组恢复，重新检查和启动。

[原包回放](../eng/Commands/CheckPrevious.cs) 逐项比较公开签名及受审查的扩展、诊断关联、七份 JSON 结构和原插件执行结果。[升级实验](../eng/Commands/CheckUpgradeLab.cs) 还验证不重编旧启动器的实际加载、变化复核、拒绝导出与撤销。

## 历史版本说明

**RC2 Local.3** 保留公开签名、契约程序集 1.0.0.2、计划格式 17 和现有 JSON 结构。CLI 审计可能新增 `AM187`。普通模式下它是 `Info`，允许 `Ready` 携带提示。程序应按 `Status`、`Severity` 和退出码判断，不能把 `Findings` 非空等同于失败。`--strict-returns` 将这项检查升级为错误。旧工程不会被改写，使用新版 CLI 即可单独检查。

**RC2 Local.2** 维持 Local.1 的公开签名、契约程序集 1.0.0.2 和计划格式 17。交互向导提供文件加载选择，非交互命令仍须显式指定 `--dynamic`。新工程生成 `Check.cmd`，已有工程不会被重写。图形示例以 Windows x64 便携版 release-20250330 为验证对象。

**RC2 Local.1** 沿用 RC2 的公开 API、程序集版本和计划格式。新增的文件加载模式由 CLI 显式启用。依赖这项功能的工程需要新版 CLI。回退工具时，请保留原始输入与旧版工程。详见[文件加载模式](GameMods.md#游戏按文件名加载玩法-dll)。

**RC2 补充。** 契约库程序集版本为 `1.0.0.2`，Local.4 为 `1.0.0.1`。旧 Mod 可用新版加载器复核。新编译的 Mod 需要配套加载器，旧版本会用 AM151 阻止加载，避免忽略物品 ID 后误改其他调用。计划格式保留 17，字符串条件摘要写入 `PointSpec`。详见[用法与限制](GameMods.md#按物品-id-修改数量)。

以下历史约定适用版本为 `1.0.0-preview.3`，目标为 .NET 11，示例和源码使用 C# 15。这份约定列出预览期实际检查的行为以及进入 RC 前仍需确认的范围。首次稳定版发布前，跨版本使用请保留原输入并复核计划。

## 插件作者可以依赖什么

| 关注点 | 本轮验证的约定 | 升级时怎样检查 |
|---|---|---|
| 插件 API | 特性、回调、参数名、枚举值及默认行为由签名清单和行为测试共同检查 | 使用同一版本的工具与契约包。发布前用目标宿主的实际 DLL 编译并运行插件 |
| 顺序与取消 | 按阶段调度，优先级高者先执行，同优先级按 `Order` 升序。配置参与后续排序。入口回调给返回值赋值会尝试取消，普通出口赋值默认继续 | 检查 `Hooks` 与 `Sites[].Chain`，同时覆盖正常、取消和异常路径 |
| 织入器与运行时 | 按请求规划，原始宿主保持不变。在新加载上下文里运行。`Dispose` 后不再提供宿主程序集 | 释放外部引用再卸载。上下文中的代码具有当前进程权限 |
| 程序集身份 | 版本、区域性和公钥标记参与依赖匹配。工具版本 `1.0.0-preview.3`，契约程序集版本 `1.0.0.0` | 版本太低会触发 `AM151`。不能从相同的程序集版本推断两个预览包完全相同 |
| 自动化 | 使用退出码、错误编号和 JSON 字段作判断。错误说明、表格和 HTML 可改进 | 先执行 `audit --json`，状态为 `Ready` 才自动部署。`run` 会透传宿主退出码 |
| 兼容边界 | 0.19.0、0.20.0、0.20.1、1.0.0-preview.1 和 preview.2 的三个库包均通过 SDK ApiCompat 向后兼容检查。五版各三个原始插件用例回放成功 | 这覆盖了已测版本与场景。仍需复核实际应用的公开和私有成员、泛型约束与部署映射 |

`--version` 只返回工具版本。加 `--json` 可读到 `Version`、`ContractVersion`、`Runtime`、`RuntimeIdentifier`、`Architecture` 和 `PlanSchema`。这里的 `Runtime` 是进程实际加载的 .NET 运行时。可用 `dotnet --version` 单独检查所选 SDK。

## 给编辑器加上配置提示

发行包的 `docs/schemas` 目录包含七份独立的 JSON Schema Draft 2020-12 文件。可直接使用，也可用 `dotnet cli/Astra.Mixin.Cli.dll schema 名称 --out 新文件` 导出。省略输出选项时写入标准输出。命令无需联网、宿主或插件。

| 名称 | 适用文件或输出 | 用途 |
|---|---|---|
| [profile](schemas/profile.schema.json) | `profile.json` | 清单相对路径、启用项与禁用项 |
| [manifest](schemas/manifest.schema.json) | `astra.mod.json` | 插件 ID、稳定三段版本、入口 DLL、Mixin 及依赖范围 |
| [mapping](schemas/mapping.schema.json) | `*.astra-map.json` | 源生成器使用的开发名、部署名和重载过滤条件 |
| [refmap](schemas/refmap.schema.json) | `refmap` 输出和 `--refmap` 输入 | 运行时映射，包含插件名、静态性和完整签名 |
| [plan](schemas/plan.schema.json) | `plan --json`、`astra-plan.json` | 格式 18 的计划、注入点、候选和绑定 |
| [audit](schemas/audit.schema.json) | `audit --json` | 审计状态、冲突归属、变动与处理建议 |
| [resolve](schemas/resolve.schema.json) | `resolve --json` | 加载顺序、插件决策和功能开关 |

例如在完整包根目录生成 `MyFirst`，然后用 VS Code 打开该项目。下面的命令从完整包根目录执行。已创建项目时跳过第一条。

```sh
dotnet cli/Astra.Mixin.Cli.dll new team.first --out MyFirst
dotnet cli/Astra.Mixin.Cli.dll schema profile --out MyFirst/profile.schema.json
dotnet cli/Astra.Mixin.Cli.dll schema manifest --out MyFirst/manifest.schema.json
```

把以下关联加入 `MyFirst/.vscode/settings.json`。如已有设置，请合并 `json.schemas` 数组并保留原有内容。

```json
{
  "json.schemas": [
    { "fileMatch": ["/profile.json"], "url": "./profile.schema.json" },
    { "fileMatch": ["/Plugin/astra.mod.json"], "url": "./manifest.schema.json" }
  ]
}
```

关联放在编辑器设置中。直接在清单或配置中加入额外的 `$schema` 字段会触发严格读取检查。字段补全和结构检查可以提前发现拼错的键名、错误类型及缺少的必需项。跨文件依赖、重复 JSON 键、程序集是否存在、版本关系、实际 IL 命中与执行次序请继续用 `resolve`、`plan` 和 `audit` 核实。

## 自动化与升级

1. 保存已验证的原始宿主、插件、依赖、映射、工具版本和 `plan --json` 文件。不要手工重排数组。
2. 使用新的工具和待部署输入执行 `audit --baseline 上一份计划.json --json`。正常输出的结构与 [audit](schemas/audit.schema.json) 对应。脚本应同时检查进程退出码。
3. 根据下表决定是否继续。若下一步用 `run` 或 `weave`，再次传入同一份 `--baseline`。这两个命令会检查即将执行或导出的实际计划。
4. 复核变化并运行应用测试后，将新的输入和计划作为一组保存。不要用待验证的计划替换上一次批准记录来消除告警。

配置错误可对照 [Market 的三份报告](Release-v1.0.0-preview.3.md)。多项依赖问题会产生多个 `Findings`。若 `ComparedToBaseline` 为假，即使传过基线文件，也不能据此判断兼容。冲突归属与依赖汇总从已有字段推导，未增加 JSON 字段。

可以对照[两个升级案例](PluginLab-v1.0.0-preview.1.md)理解这些判断。同一份计数器插件更换源码生成器后计划仍为 `Ready`。日志接收端升级并保留方法签名，入口指令和局部变量却都有变化，结果为 `Review`。目标方法改名后，旧插件会遇到 `Blocked`。

| `audit` 退出码 | 含义 | 建议 |
|---|---|---|
| 0 | `Ready` | 检查信息性提示，继续应用测试 |
| 1 | 用法或文件错误 | 查看标准错误流。此时可能没有 JSON 输出 |
| 2 | `Blocked` | 按 `Findings[].Code` 排错。计划格式错误可用 `explain AM160` |
| 3 | `Review` | 复核绑定差异、插件 SHA-256 和顺序。例如替换 DLL 可能触发 `AM162` |

当前计划写入 `SchemaVersion = 18`，可读取格式 17 的旧基线。配置和清单使用 `schema = 1`，两种映射使用 `format = 1`。计划读取拒绝未知属性、重复键及组合枚举。输出使用规范枚举名。单个旧名称的大小写和两端空白仍可读取。计划、审计和配置解析结果为不同文档，不能互换。

## 同一份发行包的原生验证

[自动化工作流](../.github/workflows/verify.yml) 分三个阶段运行。首先在 Linux x64、Windows x64 和 macOS arm64 分别构建并检查各自的启动器。随后三个系统都使用 Linux 生成的同一份 ZIP，验收实际交付文件。最后比较三份平台报告。

每个平台都会查验 ZIP 及内部文件的 SHA-256、真实进程架构与版本、Shop 绑定和取消结果、审计、独立导出、离线工具安装与首个插件构建。自 preview.3 起还会检查四插件冲突的阻止与恢复，验证隔离的 NuGet 项目和便携 CLI 所用的核心程序集是否一致。汇总时拒绝缺失或重复平台、不同版本或归档、不完整测试以及绑定差异。比对的绑定摘要覆盖宿主、原始输入哈希、插件、钩子、目标和选择器。校验值用于核对内容，文件来源仍需由使用方确认。

以下示例从源码根目录运行，预先准备同一份可信的 `artifacts/Astra.Mixin-1.0.0-preview.3.zip` 及同名 `.zip.sha256`。在各自系统上只执行与其匹配的一条命令，输出目录须已存在。将三份 JSON 汇集到一个独立目录后再运行最后一条。

```sh
dotnet run --project eng -c Release -- check-portable --rid linux-x64 --report results/linux-x64.json
dotnet run --project eng -c Release -- check-portable --rid win-x64 --report results/win-x64.json
dotnet run --project eng -c Release -- check-portable --rid osx-arm64 --report results/osx-arm64.json
dotnet run --project eng -c Release -- check-portable --merge results --report platforms.json
```

截至 2026-12-14，`1.0.0-preview.3` 的验证进度如下。

| 平台 | 当前记录 | 完整同包报告 |
|---|---|---|
| Linux x64 | 10 项同包检查通过。另有 1,433 项 Release 回归通过 | 已取得 |
| Windows x64 | [10 项同包检查、原生启动器和 1,433 项 Release 回归通过](Native-x64-v1.0.0-preview.3.md)，0 项失败 | 已取得 |
| macOS arm64 | 原生验证暂缓 | 待补充 |

Windows 快速检查使用随包示例验证插件开发流程。完整报告按版本和发行 ZIP 的 SHA-256 记录。旧版八项结果保留在对应版本中。三平台汇总仍需各自的 `check-portable` 报告，且三份报告须对应同一份 ZIP。

此前 Linux x64 和 Windows x64 已在 `1.0.0-preview.1` 同一份 ZIP 上通过全部八项检查，插件绑定摘要一致。Windows 还通过了原生启动器检查和 1,426 项 Release 回归。详见[双平台核验记录](Native-x64-v1.0.0-preview.1.md)。macOS arm64 仅完成交叉发布，尚缺原生报告。三平台合并仍要求三份记录齐全。公开发行前还需复核第三方插件试用结果、自有代码许可和包名归属。
