# Astra Mixin 0.17.0 · 规划环境、配置插件与服务

[快速开始](../README.md) · [API 手册](API.md#规划环境与配置插件) · [Java Mixin 对照](MixinParity.md#环境与扩展的语义差异) · [版本路线](MixinParity.md#路线与进度)

同一份插件 DLL 可以分别为客户端和服务端声明规则。宿主可以为一次规划传入公开标记，注册自己的配置插件与注入点。选择哪个目标、谁决定跳过它、决定有何变化，都可以在计划和审计里查到。

## 一份售票插件，四种结果

在解压后的发行包根目录运行下面的命令，只需 .NET 11 运行时。每条命令都是一次独立请求。

```sh
dotnet cli/Astra.Mixin.Cli.dll run demo/beacon/Beacon.App.dll --mods demo/beacon/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/beacon/Beacon.App.dll --mods demo/beacon/mods --side server
dotnet cli/Astra.Mixin.Cli.dll run demo/beacon/Beacon.App.dll --mods demo/beacon/mods --side client --service demo/beacon/policy/Beacon.Policy.dll::Beacon.DisplayService
dotnet cli/Astra.Mixin.Cli.dll run demo/beacon/Beacon.App.dll --mods demo/beacon/mods --side client --service demo/beacon/policy/Beacon.Policy.dll::Beacon.DisplayService --flag kiosk --flag evening
```

[宿主](../samples/Beacon/App/Program.cs) 有公告屏和自助机，两张票分别为 10 元和 20 元。[规则](../samples/Beacon/Rules/Rules.cs) 同时支持客户端和服务端。

| 命令 | 两台终端的输出 | 原因 |
|---|---|---|
| 1 | `board=30 kiosk=30` | 宿主端未指定，本例两组声明均要求明确的宿主端 |
| 2 | `board=31 kiosk=31` | 服务端对合计金额加 1 |
| 3 | `board=25 kiosk=30` | 客户端只给公告屏的第一张票打五折 |
| 4 | `board=20 kiosk=20` | `kiosk` 允许自助机参加，`evening` 将优惠切换到第二张票 |

### 第三条命令是如何得到 25 和 30 的

```csharp
[Mixin(typeof(Board), typeof(Kiosk), Id = "beacon.display", Side = MixinSide.Client)]
public static class Display
{
    [Group("display", Max = 1)]
    [ModifyArg("Total", typeof(Tickets), "Line", 0, Point = "beacon.line")]
    public static int Half(int amount) => amount / 2;
}
```

1. `--service` 显式加载[规划服务](../samples/Beacon/Policy/Policy.cs)。`DisplayService.Configure` 注册 `DisplayRule` 和 `TicketLine`，两者都只依赖契约包。
2. `DisplayRule.ShouldApplyMixin` 放行公告屏。由于未开启 `kiosk`，它跳过自助机，留下原因 `Kiosk rollout is closed`。服务端的两个目标在宿主端检查时已被排除。
3. 只有公告屏进入方法选择和分组计数。`TicketLine.Find` 查看当前环境，选中第一处 `Line`。原价 10 被改成 5，第二张票仍为 20。
4. `OnPlanReady` 复核选中项。随后框架释放本次注册的扩展，改写宿主的内存副本。业务代码没有引用策略程序集，导出后也无需携带它。

[查看完整审计报告](Audit-v0.17.0-Beacon.html)

## 为什么这次计划需要复核

第一条命令保存正常计划。第二条模拟公告屏维护，同时允许自助机参加活动。请在可写目录中执行，首条命令会写入 `beacon-plan.json`。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/beacon/Beacon.App.dll --mods demo/beacon/mods --side client --service demo/beacon/policy/Beacon.Policy.dll::Beacon.DisplayService --json > beacon-plan.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/beacon/Beacon.App.dll --mods demo/beacon/mods --side client --service demo/beacon/policy/Beacon.Policy.dll::Beacon.DisplayService --config-plugin demo/beacon/policy/Beacon.Policy.dll::Beacon.Maintenance --flag kiosk --baseline beacon-plan.json
```

第二条命令预期返回 3。[复核报告](Audit-v0.17.0-BeaconReview.html) 中，`AM326` 显示环境标记和扩展清单改变，`AM327` 显示目标判断的变化。即使两次规划的处理器总数相同，生效的终端也不同。传入同一基线的 `run` 和 `weave` 会在启动或导出之前停下。

## 如何拒绝整批计划

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/beacon/Beacon.App.dll --mods demo/beacon/mods --side client --service demo/beacon/policy/Beacon.Policy.dll::Beacon.DisplayService --flag require-both
```

这条命令预期返回 2。策略要求两台终端同时参与，但自助机未开放。`OnPlanReady` 拒绝整批计划，`AM323` 指明出错的插件和阶段。查看[受阻报告](Audit-v0.17.0-BeaconBlocked.html)。

## 升级说明

- 保持 C# 15 与 .NET 11。同步更新本地包和 CLI，并重新编译插件。计划格式为 `SchemaVersion = 16`，请使用已验证的原始输入重建基线。清单和配置文件仍为格式 1。
- 省略 `Side` 的既有声明可在任意宿主端生效。`--environment` 仍选择 Refmap 名称环境。`--flag` 与清单的 `features` 各自独立。
- 显式配置插件优先于服务提供的插件，按注册顺序判断，首次拒绝即停止当前目标的投票。所有命中仍受原有签名检查和冲突规则约束。配置插件无法重新启用清单禁用项。
- `plan` 和 `audit` 也会执行显式注册的扩展。扩展有当前进程权限，请只加载受信任的代码。标记及理由会被写入计划，不能包含秘密。多个规划请求不共享框架注册表，扩展自己维护的静态变量仍由扩展作者负责。
- 当前开放的是规划接口。没有 Java 的全局启动阶段、可写字节码回调或可替换的类加载器。下一阶段按原路线进入 [0.18.0 泛型及 CLR 类型](MixinParity.md#路线与进度)。

## 复测

[环境专项测试](../tests/Astra.Mixin.Tests/EnvironmentChecks.cs) 覆盖并发复用、跳过目标、清理和计划一致性。[名称映射测试](../tests/Astra.Mixin.Tests/RefmapChecks.cs) 检查配置插件看到的部署名称。在完整发行包中运行 `python3 eng/check_beacon.py --bundle` 可复验上述行为、报告转义、错误诊断和独立导出。
