# Astra Mixin 0.10.0 · 插件清单、配置与项目模板

[快速开始](../README.md) · [清单字段与启用条件](API.md#插件配置与清单) · [解析过程](Engineering.md#配置解析与调度) · [公开 API](PublicAPI.md)

**这次可以把同一批 DLL 配成两套不同的应用。** 插件作者声明依赖和条件，使用者只改一份配置就能切换。`resolve` 用来查看启用原因和顺序，`plan` 再核对真实程序集，`audit` 可检查这次选择与已验证版本有何不同。

## 先试两套配置

解压完整包后在根目录运行。演示只需 .NET 11 运行时。源码中的 [Pulse 配置](../samples/Pulse/Profiles/standard.json) 在发行包里与各入口 DLL 一起放在 `demo/pulse/profile`。

```sh
dotnet cli/Astra.Mixin.Cli.dll resolve demo/pulse/profile/standard.json
dotnet cli/Astra.Mixin.Cli.dll run demo/pulse/Pulse.App.dll --profile demo/pulse/profile/standard.json
dotnet cli/Astra.Mixin.Cli.dll run demo/pulse/Pulse.App.dll --profile demo/pulse/profile/lite.json
```

| 运行方式 | 四次返回值 | 两路实际用量 | 接受笔数 |
|---|---|---|---|
| 直接运行原始 Pulse.App | `3,12,1,17` | `1,17` | 4 |
| `standard.json` | `12,60,-1,90` | `6,30` | 3 |
| `lite.json` | `6,20,-1,30` | `6,30` | 3 |

标准配置按 `pulse.guard → pulse.scale → pulse.stats → pulse.tariff` 规划。Guard 拒绝负数并给读数设上限，Scale 把刻度换算为用量，Stats 统计全部 4 次尝试，Tariff 将返回值换算为费用。精简配置禁用 Stats，并通过关闭 `billing` 跳过 Tariff。第四笔从 90 变成 30，设备内的累计用量保持 30。

- [Tariff](../samples/Pulse/Profiles/tariff.json) 需要已启用的 Scale，接受从 1.2.0 起、低于 2.0.0 的版本。只关掉 Scale 会在规划前收到 `AM242`。
- [Stats](../samples/Pulse/Profiles/stats.json) 把 Guard 声明为可选依赖，并用 `whenPlugin` 控制联动。关闭 Guard 后，统计也自动关闭。
- 两套配置都保留了 [Fixed](../samples/Pulse/Profiles/fixed.json) 的清单并禁用它。它要求独占 `Record` 方法，同时启用其他处理器会得到 `AM184`。调整优先级无法解决独占冲突。

## 读一份配置变更报告

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/pulse/Pulse.App.dll --profile demo/pulse/profile/standard.json --json > standard-plan.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/pulse/Pulse.App.dll --profile demo/pulse/profile/lite.json --baseline standard-plan.json --html review.html
```

第二条命令预期退出码为 3。`review.html` 须使用新的文件名。升级前先保存经过验证的计划，确认变更符合预期后再生成下一份基线。

| 可直接打开的报告 | 结论 | 重点查看 |
|---|---|---|
| [标准配置](Audit-v0.10.0-Profile.html) | `Ready` | 插件顺序、依赖区间、已启用功能和每个 Mixin 的判定 |
| [从标准改为精简](Audit-v0.10.0-ProfileChange.html) | `Review` | `AM248` 列出配置和清单差异，处理器和入口变化另列诊断 |
| [Guard 与 Scale 互相要求先执行](Audit-v0.10.0-ProfileCycle.html) | `Blocked` | `AM244` 给出闭合路径，检查涉及的 `before`、`after` 和依赖约束 |

JSON 排版、文件位置和列举顺序改变，只要解析出的含义和 DLL 字节相同，计划就保持一致。插件版本、显示名或条件改变，即使 IL 相同也要复核。`run` 和 `weave` 指定 `--baseline` 后会在复核通过前停止。

## 让新插件和已有插件一起运行

以下步骤需要 .NET 11 SDK。`new` 生成 Pulse 宿主源码、独立插件工程、清单、配置和说明。生成目标必须是新目录。构建只需使用随包的本地 NuGet 源。

```sh
dotnet cli/Astra.Mixin.Cli.dll new team.first --out MyFirst
dotnet build MyFirst/Plugin/Plugin.csproj -c Release --source ./packages
dotnet cli/Astra.Mixin.Cli.dll run MyFirst/Host/bin/Release/net11.0/Pulse.App.dll --profile MyFirst/profile.json
```

[模板](../src/Astra.Mixin.Cli/PluginTemplate.cs) 中的 `Bonus.cs` 给正常返回的读数加 1。首次运行会看到 `readings=4,13,2,18 units=1,17 accepted=4`。把 `MyFirst/profile.json` 的 `features` 改为 `[]` 可单独关闭它。

要和现有 Guard 一起使用，将发行包 `demo/pulse/profile` 下的 `guard.json` 和 `Pulse.Guard.dll` 复制到 `MyFirst` 目录，把 `MyFirst/profile.json` 改成下面这样。

```json
{
  "schema": 1,
  "plugins": ["Plugin/bin/Release/net11.0/astra.mod.json", "guard.json"],
  "features": ["bonus"]
}
```

重新执行上面的 `run` 命令，得到 `readings=4,11,-1,16 units=3,15 accepted=3`。Guard 将第二笔 12 限到 10，Bonus 再加 1 得到 11。第三笔被入口取消，返回回调没有执行，所以保留 −1。只改配置无需重编译，修改插件源码或清单后要重新构建。

## 升级与验证

- 工具和四个本地包统一到 0.10.0。目标仍是 C# 15 与 .NET 11。建议使用相同版本的契约重新编译插件。未发布到公共 NuGet 源。
- 配置和清单使用 `schema: 1`。计划升级到 `SchemaVersion = 8`，必需的 `Profile` 字段在传统 DLL 模式下为 `null`。旧计划返回 `AM160`，请用本版对原始宿主和已确认的插件重新生成基线。
- `--mod` 和 `--mods` 仍可搭配使用，两者都不能与 `--profile` 混用。显式优先级和顺序继续生效。加载顺序只负责解决同阶段的平局，无法指定 CLR 静态构造器的触发时机。
- 首版依赖规则只处理本地清单及三段稳定版本。没有自动联网安装、运行中热换或插件沙箱。插件拥有当前进程的权限，请只处理可信的托管程序集。
- [专项测试](../tests/Astra.Mixin.Tests/ProfileChecks.cs) 覆盖配置、版本、条件、依赖、顺序和计划回读。[命令行测试](../eng/Commands/CheckProfiles.cs) 覆盖真实 DLL、失败退出码、无残留导出、HTML 编码与独立启动。[本地包测试](../eng/Commands/CheckPackages.cs) 用独立缓存安装 CLI，生成新项目并接入已有插件。完整验证方法见 [工程手册](Engineering.md)。
