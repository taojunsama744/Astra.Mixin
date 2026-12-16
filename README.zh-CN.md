# Astra Mixin

[English](README.md) · **简体中文** · [从源码写第一个 Mod](docs/Tutorial.zh-CN.md) · [English tutorial](docs/Tutorial.md) · [Java Mixin 对照](docs/MixinParity.md)

> [1.7 版本说明](docs/Release-v1.7.0-preview.1.md) · 可以按上下文选择子表达式、包装原操作、隔离私有辅助类。多模组修改同一表达式时，`audit` 会列出参与方。GitHub 提供源码，NuGet 包可在本地生成。

**1.7.0-preview.1 · C# 15 · .NET 11 · 为托管游戏编写 Mixin 模组**

试试[表达式入门](docs/Expressions.zh-CN.md)。选中 `price * units`，只给苹果打折，配送费和梨价保持不变。使用 `targets --expressions` 查看候选，用 `new --expression` 或交互向导第 9 项生成处理器。

接着[给每个摊位加一本账](docs/Members.zh-CN.md)。记账模组用属性和事件保存报价，收据模组通过 C# 接口读取。关掉记账，收据模组仍能让游戏正常结算。

给已经编译好的 .NET 应用添加规则。插件独立编译成 DLL，Astra 在宿主首次加载前检查目标、确定调用顺序，生成可执行的程序集副本。原始宿主文件保持不变。

[从游戏 DLL 创建 Mod](docs/GameMods.md) · [方法签名支持表](docs/Signatures.zh-CN.md) · [1.0 接口冻结](docs/Freeze-v1.0.md) · [路线图与验收](docs/Roadmap.md) · [常见错误](docs/Engineering.md#错误定位) · [Java Mixin 对照](docs/MixinParity.md) · [兼容性约定](docs/Compatibility.md)

## 从 GitHub 源码开始

安装 [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)，首次还原从 NuGet 下载依赖。在空目录中执行下面的命令，生成只改变苹果收获量的 Mod。

```sh
git clone https://github.com/taojunsama744/Astra.Mixin.git
cd Astra.Mixin
dotnet restore Astra.Mixin.slnx
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet pack Astra.Mixin.slnx -c Release --no-build --no-restore -o artifacts/packages
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll new farm.harvest --game samples/Orchard/bin/Release/net11.0/Orchard.dll --target "AppleTree::Harvest()" --at value --out .local/Harvest
```

将 `.local/Harvest/Mixin.cs` 里的 `return current;` 改为 `return current * 2;`，先预检再启动。

```sh
dotnet run --project .local/Harvest/Mod.csproj -c Release --property:AstraCheck=true
dotnet run --project .local/Harvest/Mod.csproj -c Release
```

预期结果为苹果 6、再摘 0、梨 2。继续看[两个 Mod 的顺序与冲突](docs/Tutorial.zh-CN.md)。

下面多数示例使用带 `cli/`、`demo/` 和 `packages/` 的完整包。要从已构建的源码制作它，运行 `dotnet run --project eng -c Release -- bundle`，将 `artifacts/` 下新生成的 ZIP 解压到独立目录。GitHub 的 Download ZIP 是源码快照。

## 用完整包上手

**只改一个数值**，在 `New-Mod.cmd` 里选 **7**，直接拿到当前结果和游戏方法参数。**有条件地跳过一笔操作**，选 **8**，对选中的 `void` 调用返回 `false` 即可。见[两种模板](docs/GameMods.md#直接改值或只跳过一次调用)。同一次调用中的多个处理器可以用 [Share](docs/API.md#同一次调用内共享值) 传递数据。

**试用第二款游戏。** [Oligopoly](samples/Oligopoly/README.md) 的两份独立 Mod 分别修改初始资金和一种商品的价格，验证买入、卖出、反序加载和停用。原始游戏为 .NET 8，实验用 .NET 11 运行。游戏须另备。

**从冲突提示找到 C# 源码。** 保留与 Mod DLL 匹配的 Portable PDB，AM134、AM184 和 AM187 就能显示 `GridFee/Mixin.cs:17` 这样的[文件名和行号](docs/GameMods.md#从冲突提示找到-c-源码)。缺少符号时仍会给出原有诊断。

**两个 Mod 同时改价会怎样？** [OpenRA 多模组实测](samples/OpenRA/README.md#两个-mod-同时修改价格)里，发电厂先半价再加 60 实付 210，先加 60 再半价实付 180。用 `Check.cmd` 看顺序，`Check-Strict.cmd` 可阻止多个 Mod 在同一返回点改值。独占替换冲突在普通模式也会报错，详见[冲突排查](docs/GameMods.md#两个-mod-都在改同一个返回值)。

**用一行 C# 让 OpenRA 发电厂半价。** [单机实战](samples/OpenRA/README.md)会打开真实的图形客户端，部署基地、生产和放置发电厂。修改 `PowerPlant/Mixin.cs` 后再次启动，观察实付和余额。想自己操作就双击 `Play-Solo.cmd`。游戏和基础素材需另备，未随包分发。

**先检查，再启动。** 用向导生成游戏 Mod 后，双击 `Check.cmd` 就能核对命中的方法与注入点。确认后用 `Start.cmd` 运行。命令行可以直接使用唯一的短类名，例如 `--target "ProductionQueue::GetProductionCost"`。如果重名，工具会列出完整签名。

**只让礼箱里的苹果翻倍。** 三种物品都由 `Give(string itemId, int count)` 发放。用 `StringArg = "apple"` 选苹果，参数下标 1 选数量。即使游戏把苹果从第一项移到最后一项，这个 Mod 仍只改苹果。详见[中文向导与示例](docs/GameMods.md#按物品-id-修改数量)。

```csharp
using Astra.Mixin;
using Orchard;

[Mixin(typeof(Rewards))]
public static class AppleRewards
{
    [ModifyArg(nameof(Rewards.OpenCrate), typeof(Rewards), nameof(Rewards.Give), 1,
        StringArg = "apple")]
    public static int MoreApples(int count) => count * 2;
}
```

**背包满了，能在摘下一颗之前停下吗？** [果园巡回示例](docs/GameMods.md#只改第几次调用)用同一个 Mod 选择第一次摘梨和第三次摘苹果。在第三棵树前提前返回，游戏仍会按原逻辑关门。

**先改一次游戏里的收获量。** Windows 安装 .NET 11 SDK，完整解压后双击 `New-Mod.cmd`。连续两次回车选择果园和 Harvest，输入 `1` 选择苹果树，再两次回车采用返回注入和默认 Mod ID。打开 `my.mod/Mixin.cs`，去掉 `// callback.ReturnValue *= 2;` 前的注释，保存后双击同目录的 `Start.cmd`。第一次摘苹果从 3 颗变成 6 颗，第二次依然为 0，梨依然为 2。

**已有游戏 DLL。** 可以将受信的托管 DLL 拖到 `New-Mod.cmd` 上，或运行 `dotnet cli/Astra.Mixin.Cli.dll new --interactive`。搜索方法名、选择重载和注入时机，工程会直接引用游戏。类库可另指定游戏入口。需要能在首次加载前接入 Astra，详见[适用范围](docs/GameMods.md#适用范围)。

**两个 Mod 同时改一条规则。** 把其他可信 Mod 的入口 DLL 放进新工程里的 `Mods` 文件夹，启动即可联调。试试[先翻倍再加一](docs/GameMods.md#和另一个-mod-一起试)，再交换优先级观察收获量的变化。

**Windows x64 首次使用。** 先安装 [.NET 11 SDK](https://builds.dotnet.microsoft.com/dotnet/Sdk/11.0.101/dotnet-sdk-11.0.101-win-x64.exe)，完整解压后双击 `Check-Windows.cmd`。脚本使用随包依赖编译并验证首个插件，不需要 Python。详见[步骤与验证范围](docs/Release-v1.0.0-preview.3.md)。

**升级前验证。** [Windows 与 Linux 同包核验](docs/Native-x64-v1.0.0-preview.3.md)已通过。[RC1 本地演练](docs/RC1-Rehearsal.md)演示旧启动程序与旧插件在新运行时上回放原计划、隔离试算并切回原实例。本地修复包和 RC1 原包的版本与校验值分别记录。

**先试一次。** 解压完整包，在根目录用 .NET 11 运行下面两条命令。第一条运行原版商店，第二条带上折扣和运费插件。四件商品的总价会从 `20.00` 变成 `18.00`。两条命令都无需联网。

```sh
dotnet demo/Shop.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/Shop.dll --mods demo/mods
```

**想动手改规则。** 安装 .NET 11 SDK 后运行 `dotnet cli/Astra.Mixin.Cli.dll new team.first --out MyFirst`，再按 `MyFirst/README.md` 里的三条命令操作。把 `Plugin/Bonus.cs` 里的 `+ 1` 改成 `+ 2`，重新构建后第一笔读数会从 4 变成 5。只有源码时先看[构建步骤](#4-从源码构建与验证)。

**一次处理多个插件冲突。** [配置问题](docs/Audit-v1.0.0-preview.3-MarketGraph.html)中能看到缺失的依赖、冲突的版本和循环的出处。[织入冲突](docs/Audit-v1.0.0-preview.3-MarketConflict.html)中能找到争用同一位置的插件和依赖它们的启用项。用[这套商店示例](#多程序集示例-market)练习只关一个开关、保留其余功能。

**遇到错误。** 用 `dotnet cli/Astra.Mixin.Cli.dll plan --help` 查看具体命令的用法。遇到 `AM134` 可以运行 `dotnet cli/Astra.Mixin.Cli.dll explain AM134`，再对照[冲突报告](docs/Audit-v1.0.0-preview.1-RoasteryConflict.html)查找争用同一指令的插件。

**给配置文件加上编辑器提示。** 这份本地预览包带有[七份离线 JSON Schema](docs/Compatibility.md#给编辑器加上配置提示)。输入 `dotnet cli/Astra.Mixin.Cli.dll schema manifest --out plugin.schema.json` 就能导出插件清单的字段说明，已有文件会保留。`dotnet cli/Astra.Mixin.Cli.dll --version --json` 列出版本、运行时、架构和计划格式。

**准备升级宿主。** [插件迁移与升级实测](docs/PluginLab-v1.0.0-preview.1.md)用 AutoMixins 和 Serilog 演示了哪些变化可以复用旧插件、哪些需要人工复核，以及怎样查明严格导出失败的原因。

下面的插件为商店示例的结算结果打八折。宿主无需引用 Astra。

```csharp
using Astra.Mixin;
using Shop;

[Mixin(typeof(Checkout), Id = "shop.discount", Priority = 100)]
public static class Discount
{
    [Inject(nameof(Checkout.Quote), At.Return)]
    public static void Apply(CallbackInfo<decimal> info) => info.ReturnValue *= 0.80m;
}
```

> **信任边界**　只处理自己有权扩展的程序，只加载受信任的 Mod。插件以当前进程权限运行。可卸载的加载上下文不提供安全隔离。使用新的进程或重新创建上下文来更换 Mod。

## 1. 先运行随包示例

使用完整发行包时，解压后在包含本文件的目录打开终端。只需 .NET 11 运行时，无需先编译，也无需联网。命令适用于 PowerShell、Bash 和常见桌面终端。

```sh
dotnet demo/Shop.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/Shop.dll --mods demo/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/Shop.dll --mods demo/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/Shop.dll --mods demo/mods -- 0
dotnet cli/Astra.Mixin.Cli.dll run demo/Shop.dll --mods demo/mods -- 13
```

| 输入 | 发生的事情 | 输出 |
|---|---|---|
| 原程序默认 4 件 | 每件 5 元 | `quantity=4 total=20.00 calls=1` |
| 4 件，启用两个插件 | 总价乘以 0.8，再加 2 元运费 | `quantity=4 total=18.00 calls=1` |
| 0 件 | 入口直接返回 0，跳过原方法和返回回调 | `quantity=0 total=0.00 calls=0` |
| 13 件 | 入口把数量改成 10，随后折扣和运费照常生效 | `quantity=13 total=42.00 calls=1` |

示例插件分别位于 `samples/Discount` 和 `samples/Shipping`。商店位于 `samples/Shop`，该工程没有引用框架。若只有源码，请从第 4 节开始。

### 先看哪一个重载会被修改

在完整包根目录运行下面的命令。`explain` 不读取宿主或插件。`AM120` 可以来自重载歧义，也可以来自找不到匹配目标。分别查看 `ASA003` 和 `ASA034` 能帮助判断该补参数列表还是检查名称。

```sh
dotnet cli/Astra.Mixin.Cli.dll explain AM120
dotnet demo/workshop/Workshop.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/workshop/Workshop.App.dll --mod demo/workshop/mods/Workshop.Rules.dll
```

加载规则后，`total=15 label=A fee=4` 变为 `total=13 label=A fee=3`。数值重载享受优惠，文本标签保持原样。查看[规则源码](samples/Workshop/Rules/Rules.cs)、[绑定报告](docs/Audit-v1.0.0-preview.1-Workshop.html)和[从错误声明到可运行插件](docs/Release-v0.19.0.md)。

### 只修改一种泛型组合

以下命令在完整包根目录执行。

```sh
dotnet demo/generic/app/Generic.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/generic/app/Generic.App.dll --mod demo/generic/mods/Generic.Rules.dll
dotnet cli/Astra.Mixin.Cli.dll audit demo/generic/broken/Generic.App.dll --mod demo/generic/mods/Generic.Rules.dll
```

原程序输出 `boxes=4,red tags=A,7,A cost=10,10 units=5`。加载插件后输出 `boxes=8,red tags=A!,7,A cost=8,10 units=6`。三张标签中只有第一张匹配指定的类与方法实参。第三条命令故意使用收紧类型约束的宿主，预期返回 2。查看[正常绑定](docs/Audit-v1.0.0-preview.1-Generic.html)与[约束冲突](docs/Audit-v1.0.0-preview.1-GenericBroken.html)。

### 用不同宿主端运行同一份插件

[售票程序](samples/Beacon/App/Program.cs) 有公告屏和自助机。[规则 DLL](samples/Beacon/Rules/Rules.cs) 同时声明客户端折扣与服务端手续费。[规划服务](samples/Beacon/Policy/Policy.cs) 决定客户端哪些终端参与活动、对哪一行票价打折。

```sh
dotnet cli/Astra.Mixin.Cli.dll run demo/beacon/Beacon.App.dll --mods demo/beacon/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/beacon/Beacon.App.dll --mods demo/beacon/mods --side server
dotnet cli/Astra.Mixin.Cli.dll run demo/beacon/Beacon.App.dll --mods demo/beacon/mods --side client --service demo/beacon/policy/Beacon.Policy.dll::Beacon.DisplayService
```

依次输出 `board=30 kiosk=30`、`board=31 kiosk=31` 和 `board=25 kiosk=30`。第三条再加 `--flag kiosk --flag evening`，两台终端都参加晚场优惠，各为 20。可直接查看[正常决策](docs/Audit-v1.0.0-preview.1-Beacon.html)、[切换策略后的复核](docs/Audit-v1.0.0-preview.1-BeaconReview.html)和[整批拒绝](docs/Audit-v1.0.0-preview.1-BeaconBlocked.html)。

`--side` 选择宿主端，`--flag` 传入公开标记，`--environment` 继续用于 Refmap。`--service`、`--config-plugin`、`--point` 会在规划和审计期间运行受信任的本地代码，清单不能自行指定这些扩展。

### 同一份插件管理两家店

[双店插件](samples/Twin/Rules/Rules.cs) 用 `[Mixin(typeof(North), typeof(South))]` 绑定两个类，共用 `IShop` 接口。北店有优惠券，写入折后价时停止后续处理。南店继续支付手续费。

```sh
dotnet demo/twin/app/Twin.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/twin/app/Twin.App.dll --mods demo/twin/mods
dotnet cli/Astra.Mixin.Cli.dll audit demo/twin/broken/Twin.App.dll --mods demo/twin/mods
```

前两条依次输出 `north=12 south=18` 和 `north=10 south=19`。第三条使用南店方法改名的宿主，预期返回 2。对比[两个类都绑定成功](docs/Audit-v1.0.0-preview.1-Twin.html)与[南店缺少目标方法](docs/Audit-v1.0.0-preview.1-TwinBroken.html)，可看到同名注入组分别统计。

### 只标记录音室里的开场与返场

[录音室](samples/Studio/App/Program.cs) 调用六次 `Play`。[标记插件](samples/Studio/Markers/Markers.cs) 用 `opening` 和 `encore` 指定两段范围，两个选择器共用 `Mark`。

```sh
dotnet demo/studio/Studio.App.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/studio/Studio.App.dll --mods demo/studio/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/studio/Studio.App.dll --mods demo/studio/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/studio/Studio.App.dll --mods demo/studio/overlap
```

原始程序输出 `played=6 marked=0`。普通插件只记录第 2、3、5 首，输出 `played=6 marked=235`。重叠版本选择第 2、3 首和第 3、4 首，输出 `played=6 marked=234`。第 3 首只标记一次。两个目录包含同一插件的不同构建，每次选其中一份。

[分段审计](docs/Audit-v1.0.0-preview.1-Studio.html) · [重叠审计](docs/Audit-v1.0.0-preview.1-StudioOverlap.html) · [为什么偏移未变也要复核](docs/Release-v0.16.0.md#边界变了而命中位置没变)

### 用同一个插件运行开发版与改名后的车站

[车票优惠插件](samples/Station/Promo/Promo.cs) 只引用开发版。部署版把类型、运价字段和方法都改了名。[映射表](samples/Station/Promo/ship.astra-map.json) 分别列出整数和字符串两个重载。以下命令都使用同一份 `Station.Promo.dll`。

```sh
dotnet demo/station/ship/Station.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/station/dev/Station.App.dll --mod demo/station/mods/Station.Promo.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/station/ship/Station.App.dll --mod demo/station/mods/Station.Promo.dll --environment ship
dotnet cli/Astra.Mixin.Cli.dll refmap demo/station/mods/Station.Promo.dll --environment ship
```

原价输出 `fare=12 code=102`，两次加载插件均输出 `fare=16 code=102`。整数重载中的单价从 4 调到 6，三程收费减 2。字符串重载仍返回 102。最后一条命令显示编译器补全的签名。

[正常绑定](docs/Audit-v1.0.0-preview.1-Station.html) · [看新版为什么被拦下](docs/Audit-v1.0.0-preview.1-StationStale.html) · [只更新映射并复核](docs/Release-v0.15.0.md#宿主升级后只更新映射)

### 修改咖啡订单的价格与包装费

[宿主](samples/Roastery/App/Program.cs) 计算两袋咖啡的总价，原始商品金额为 8，包装费为 1。[计价插件](samples/Roastery/Rates/Rates.cs) 将单价提高 1，再给第二个 `int` 变量加 2。[礼盒插件](samples/Roastery/Labels/Labels.cs) 在包装费写入后打印两项金额，替换标签，并把写入数组的总额向上取整到 5 的倍数。

```sh
dotnet demo/roastery/Roastery.App.dll
dotnet cli/Astra.Mixin.Cli.dll locals demo/roastery/Roastery.App.dll Roastery.Order::Prepare
dotnet cli/Astra.Mixin.Cli.dll run demo/roastery/Roastery.App.dll --mods demo/roastery/mods
```

原程序输出 `retail total=9`，加载两个插件后输出以下两行。

```text
beans=10 packing=3
retail-gift total=15
```

[观察写入前后哪些变量可用](docs/API.md#按类型选择局部变量) · [查看共同生效的五个处理器](docs/Audit-v1.0.0-preview.1-Roastery.html) · [查看争用同一次写入的两个插件](docs/Audit-v1.0.0-preview.1-RoasteryConflict.html)

### 让两个插件各自计数

[书架](samples/Library/App/Program.cs) 先借出一本书两天，再借出一本一天。[计费插件](samples/Library/Fees/FeeTracker.cs) 调用基类的计费方法，每天收 2 元。[借阅插件](samples/Library/Loans/LoanTracker.cs) 只统计借阅次数。两个插件都写了 `visits` 和 `Count(int)`，也都选择了 `UniqueConflict.Rename`。

```sh
dotnet demo/library/Library.App.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/library/Library.App.dll --mods demo/library/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/library/Library.App.dll --mods demo/library/mods
```

原程序输出 `remaining=1 fees=0 loans=0 doubled=0`。启用两个插件后，程序输出 `remaining=1 fees=6 loans=2 doubled=4`。最后一项由 `ILoans` 的索引器计算。单独启用任一插件时，它可以保留原名。共同启用时，Astra 为双方分配独立的私有名称。

[查看实际绑定](docs/Audit-v1.0.0-preview.1-Library.html) · [比较基类升级前后](docs/Audit-v1.0.0-preview.1-LibraryAlias.html) · [定位严格模式下的冲突](docs/Audit-v1.0.0-preview.1-LibraryConflict.html)

### 在传感器读数写入后取值

[宿主](samples/Signal/App/Program.cs) 把输入乘二，低于阈值 7 时提前返回 0。[插件](samples/Signal/Rules/SignalRules.cs) 记录缩放值，观察判断分支，给最后一个出口的正数结果加一。解压后直接运行。

```sh
dotnet demo/signal/Signal.App.dll
dotnet cli/Astra.Mixin.Cli.dll locals demo/signal/Signal.App.dll Signal.Sensor::Read
dotnet cli/Astra.Mixin.Cli.dll plan demo/signal/Signal.App.dll --mods demo/signal/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/signal/Signal.App.dll --mods demo/signal/mods
```

原始输出是 `low=0 high=10`。加载插件后可以看到两次缩放、两次分支检查和最终结果。两个圆点来自同一个处理器，分别标记调用和阈值加载。

```text
·scaled=4·check
·scaled=10·check
low=0 high=11
```

[打开五处原始 IL 的审计报告](docs/Audit-v1.0.0-preview.1-Signal.html) · [查看注入点与切片规则](docs/API.md#选择返回点和指令)

### 用自定义注入点找到墨水那一行

收银台按顺序为纸、墨水、纸计价，每件 5 元。规则识别 `Line` 调用前的墨水商品名，只把该笔数量从 3 改为 6。另一个处理器在这次调用结束后计数。

```sh
dotnet demo/receipt/Receipt.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/receipt/Receipt.App.dll --mod demo/receipt/mods/Receipt.Rules.dll --point demo/receipt/points/Receipt.Points.dll::Receipt.Points.NamedLine
```

```text
total=45 observed=0
total=60 observed=1
```

[规则类](samples/Receipt/Rules/Ink.cs) 与 [注入点实现](samples/Receipt/Points/NamedLine.cs) 分开编译。普通插件只声明 `Point` 名称。`--point` 显式指定程序集和完整类型名，可重复使用。**指定的扩展会在规划、审计、运行和导出时执行，请只注册可信代码。** 见 [自定义注入点手册](docs/API.md#自定义注入点)。

### 用同一组 DLL 切换插件配置

```sh
dotnet cli/Astra.Mixin.Cli.dll resolve demo/pulse/profile/standard.json
dotnet cli/Astra.Mixin.Cli.dll run demo/pulse/Pulse.App.dll --profile demo/pulse/profile/standard.json
dotnet cli/Astra.Mixin.Cli.dll run demo/pulse/Pulse.App.dll --profile demo/pulse/profile/lite.json
```

[标准配置](samples/Pulse/Profiles/standard.json) 启用四个插件，按单价结算并统计尝试次数。[精简配置](samples/Pulse/Profiles/lite.json) 关闭计费功能、禁用统计，只返回换算后的实际用量。两份配置都禁用了独占替换插件 Fixed。

```text
readings=12,60,-1,90 units=6,30 accepted=3 attempts=4 skipped=1
readings=6,20,-1,30 units=6,30 accepted=3
```

`resolve` 只读取 JSON。需要核对 DLL 时使用 `plan` 或 `audit`。指定 `--profile` 时不要再传 `--mod` 或 `--mods`。见 [清单格式与条件规则](docs/API.md#插件配置与清单)。

### 让四个插件处理两路仪表读数

[Pulse](samples/Pulse/App/Program.cs) 依次收到四笔读数。启用 [Guard](samples/Pulse/Guard/Guard.cs) 后，负数被拒绝，单笔读数上限为 10。[Scale](samples/Pulse/Scale/Scale.cs) 将刻度换算成两倍的用量，[Tariff](samples/Pulse/Tariff/Tariff.cs) 按通道单价计算累计费用，[Stats](samples/Pulse/Stats/Stats.cs) 记录全部尝试次数。

```sh
dotnet demo/pulse/Pulse.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/pulse/Pulse.App.dll --mods demo/pulse/mods
dotnet cli/Astra.Mixin.Cli.dll audit demo/pulse/Pulse.App.dll --mods demo/pulse/mods --mod demo/pulse/conflict/Pulse.Fixed.dll
```

前两条命令依次输出原始用量和启用插件后的累计费用。`-1` 表示该笔被拒绝。

```text
readings=3,12,1,17 units=1,17 accepted=4
readings=12,60,-1,90 units=6,30 accepted=3 attempts=4 skipped=1
```

最后一条命令故意加入独占替换插件，预期返回 2。查看 [冲突报告](docs/Audit-v1.0.0-preview.1-PulseConflict.html) 即可找到五个相互影响的声明。撤下 Fixed 后其余四个插件继续协作。

下面是入口处理器。`CallbackRef<int>` 按值传入，最后一个参数前面不用写 `ref`。它只能在当前同步回调内使用。其他处理器仍可接收 `CallbackInfo<T>`。

```csharp
[Inject(nameof(Meter.Record), At.Head, Cancellable = true)]
public static void Validate(int channel, ref int ticks, CallbackRef<int> callback)
{
    if (ticks < 0) callback.CancelWith(-1);
    else ticks = Math.Min(10, ticks);
}
```

### 同一轮为什么保存 25 分，却显示 55 分

[计分程序](samples/Climb/App/Program.cs) 把宝石数乘以 3，存到排行榜的 1 号位置，再读出来显示。先看原始结果，然后加载 [Bonus](samples/Climb/Bonus/Bonus.cs) 和 [Event](samples/Climb/Event/Event.cs)。

```sh
dotnet demo/climb/Climb.App.dll
dotnet cli/Astra.Mixin.Cli.dll locals demo/climb/Climb.App.dll Climb.ScoreCard::Record
dotnet cli/Astra.Mixin.Cli.dll run demo/climb/Climb.App.dll --mods demo/climb/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/climb/Climb.App.dll --mods demo/climb/mods -- 0
```

| 输入 | 保存值 `saved` | 显示值 `shown` | 计分次数 `rounds` |
|---|---:|---:|---:|
| 5 颗，原程序 | 15 | 15 | 1 |
| 5 颗，两个插件 | 25 | 55 | 1 |
| 0 颗，两个插件 | 0 | 0 | 0 |

Bonus 在 `new Round(gems, 3)` 前将两个实参各加 1，得到 `6 × 4 = 24` 分。Event 写入时加上位置编号 1，读出时再翻倍。Bonus 给显示结果加 5，于是数组里留下 25，界面拿到 55。输入 0 时，最外层的 Event 直接返回，连计分次数都不会增加。

看 [整方法包装](docs/API.md#整方法包装) 和 [数组读写](docs/API.md#数组读写) 了解调用顺序。移除 Event 后，原基线会提示 [需要复核的改动](docs/Audit-v1.0.0-preview.1-ClimbChange.html)。

### 用打印积分同时抵扣份数和单价

[打印店](samples/PrintLab/App/Program.cs) 接到 8 份订单，原单价 6 元。`Quote` 里有一个局部变量 `credits`，每 4 份积 1 分。[优惠插件](samples/PrintLab/Offer/Offer.cs) 在调用 `Charge` 前读到 2 分，减掉 2 份计费数量，再把单价减 1 元。

```csharp
[ModifyArgs(nameof(PrintDesk.Quote), typeof(PrintDesk), "Charge")]
public static void Apply(ref int copies, ref int rate, [LocalCapture(0)] int credits)
{
    copies = Math.Max(0, copies - credits);
    rate = Math.Max(1, rate - 1);
}
```

```sh
dotnet demo/printlab/app/PrintLab.App.dll
dotnet cli/Astra.Mixin.Cli.dll locals demo/printlab/app/PrintLab.App.dll PrintLab.PrintDesk::Quote
dotnet cli/Astra.Mixin.Cli.dll run demo/printlab/app/PrintLab.App.dll --mods demo/printlab/mods
```

原程序显示 `copies=8 rate=6 total=48 calls=1`。启用插件后，返回回调仍能看到原始订单数量，实际收费只有一次。

```text
requested=8 credits=2 due=30
copies=6 rate=5 total=30 calls=1
```

`V_0` 只代表这次编译的第 0 号槽位。请通过 `locals` 核对类型和赋值位置。某条路径绕过赋值时，Astra 会在启动前给出 `AM213`。见 [局部变量捕获](docs/API.md#局部变量捕获) 和 [分支漏赋值示例](docs/Audit-v1.0.0-preview.1-PrintLabPartial.html)。

### 一个插件适配四种计价程序

[Transit.Pass](samples/Transit/Pass/Pass.cs) 需要给每笔车票订单减 1 元。[宿主](samples/Transit/App/Program.cs) 将 `Quote(int)` 改名为 `Fare(int)`，还保留了无关的 `Quote(string)` 重载。指定每个候选的参数类型后，插件就能准确选择整数版本。

```csharp
[Group("price", Min = 1, Max = 1)]
[ModifyReturnValue("Quote", ParameterTypes = new[] { typeof(int) }, Require = 0)]
[AlsoTarget("Fare", ParameterTypes = new[] { typeof(int) })]
public static int Discount(int subtotal) => subtotal - 1;
```

```sh
dotnet cli/Astra.Mixin.Cli.dll run demo/transit/app/Transit.App.dll --mods demo/transit/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/transit/renamed/Transit.App.dll --mods demo/transit/mods
dotnet cli/Astra.Mixin.Cli.dll audit demo/transit/both/Transit.App.dll --mods demo/transit/mods
dotnet cli/Astra.Mixin.Cli.dll audit demo/transit/missing/Transit.App.dll --mods demo/transit/mods
```

原版有两笔订单，启用完整插件后得到 `total=18`。改名版有三笔，得到 `total=22` 并提示 `AM197`。最后两条命令分别模拟两个目标都在和都缺席，均预期返回 2，提示 `AM196`。详见 [注入组与多目标](docs/API.md#注入组与多目标)。

### 给每本笔记保存独立的编辑历史

[原程序](samples/Notebook/App/Program.cs) 只记住最后一次写入的文本。[Journal 插件](samples/Notebook/Journal/Journal.cs) 为每本笔记分配编号和历史列表，并在两个不同的构造器返回时留下记录。

```sh
dotnet demo/notebook/Notebook.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/notebook/Notebook.App.dll --mods demo/notebook/mods
```

启用插件后会打印两行。

```text
Journal ready at 100
A=draft(moon)#101[draft>auto>sky>moon] B=travel(river)#102[travel>river]
```

A 用无参构造器创建，内部先调用带标题的构造器，因此依次记录 `draft`、`auto`。B 直接传入标题。编号连续，A 早先写入的 `sky` 也保留在自己的列表里。详见 [字段初始化与构造回调](docs/API.md#字段初始化与构造回调)。

### 三个插件通过接口协作

[账户程序](samples/Ledger/App/Program.cs) 每次记入 10 分。它没有引用 Astra 或奖励接口。下面三条命令分别运行原程序、启用奖励、启用奖励并更换公式。

```sh
dotnet demo/ledger/Ledger.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/ledger/Ledger.App.dll --mod demo/rewards/mods/Ledger.Rewards.dll --mod demo/rewards/mods/Ledger.Promo.dll --lib demo/rewards/lib
dotnet cli/Astra.Mixin.Cli.dll run demo/ledger/Ledger.App.dll --mods demo/rewards/mods --lib demo/rewards/lib
```

| 启用的规则 | A 的两次余额 | B 的首次余额 |
|---|---|---|
| 原程序 | 10、20 | 10 |
| Rewards 与 Promo | 12、26 | 12 |
| 再加 Rate | 13、29 | 13 |

- [Rewards](samples/Ledger/Rewards/Rewards.cs) 让账户实现 [IRewards](samples/Ledger/Api/IRewards.cs)，提供 `Visits` 属性和 `Claim()` 方法。
- [Promo](samples/Ledger/Promo/Promo.cs) 在入账后检查接口是否可用。奖励次数少于两次时，调用 `Claim()`。没有安装 Rewards 时照常记账。
- [Rate](samples/Ledger/Rate/Rate.cs) 用 `Overwrite` 把私有奖励公式从 `2 × 次数` 改为 `3 × 次数`。

两个合作的 Mod 分别引用 `Ledger.Api.dll`，彼此独立编译。共享接口库放在 `lib` 目录，使用 `--lib` 指定。`--mods` 目录只放插件。详见 [接口扩展](docs/API.md#接口扩展) 和 [完整方法替换](docs/API.md#完整方法替换)。

### 两个插件给同一个账户增加状态

[积分程序](samples/Ledger/App/Program.cs) 给 A 账户连续记两笔 10 分，给 B 账户记一笔 10 分。[连续奖励](samples/Ledger/Bonus/Bonus.cs) 调用宿主的私有计算方法，第 n 次额外奖励 2n 分。[双次奖励](samples/Ledger/Pair/Pair.cs) 在每个偶数次入账前追加 5 分。两个插件都声明了 `visits` 和 `Next()`。

```sh
dotnet demo/ledger/Ledger.App.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/ledger/Ledger.App.dll --mods demo/ledger/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/ledger/Ledger.App.dll --mods demo/ledger/mods
```

| 启用的规则 | A 两次返回 | B 首次返回 | 宿主最终余额 A、B |
|---|---|---|---|
| 原程序 | 10、20 | 10 | 20、10 |
| 连续奖励 | 12、26 | 12 | 26、12 |
| 双次奖励 | 10、25 | 10 | 25、10 |
| 两个插件 | 12、31 | 12 | 31、12 |

A 第二次入账后余额为 `12 + 10 + 5 + 4 = 31`。B 有自己的计数器，第一次入账得到 12 分。要单独试用一条规则，可将 `--mods demo/ledger/mods` 换成 `--mod demo/ledger/mods/Ledger.Bonus.dll` 或 `--mod demo/ledger/mods/Ledger.Pair.dll`。写法和边界见 [成员合并](docs/API.md#成员合并)。

### 两个插件包装同一处调用的示例 Parcel

快递按每公斤 5 元计费。高优先级会员插件先进入，调用下一层，返回时减 3 元。内层首重插件传给原始计费方法的重量少 1 公斤。两层完成后，首重插件还会给非零结果加 2 元服务费，最后把运费上限设为 30 元。

```sh
dotnet demo/parcel/Parcel.Desk.dll 4
dotnet cli/Astra.Mixin.Cli.dll plan demo/parcel/Parcel.Desk.dll --mods demo/parcel/mods --json
dotnet cli/Astra.Mixin.Cli.dll run demo/parcel/Parcel.Desk.dll --mods demo/parcel/mods -- 4
```

4 公斤原价 20 元。两个插件一起启用后，计算过程为 `(4 − 1) × 5 − 3 + 2 = 14`。控制台会依次打印 `member.in`、`allowance.in`、`allowance.out`、`member.out`，最后输出 `kg=4 amount=14 charges=1 quotes=1`。将末尾的 4 换成 0，外层会直接返回免单结果，`charges=0`。改成 10 可以验证封顶。

[宿主](samples/Parcel/Desk/Program.cs) · [会员插件](samples/Parcel/Member/Member.cs) · [首重插件](samples/Parcel/Allowance/Allowance.cs) · [包装调用指南](docs/API.md#包装同一次调用)

### 升级前后怎样检查插件

在已经验证过的版本上保存计划。更换宿主后保留这份基线，使用相同插件运行 `audit`。下面用随包 Parcel 示例演示无变化的情况。`plan --out` 直接保存 UTF-8 文件，已有同名计划会保留。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/parcel/Parcel.Desk.dll --mods demo/parcel/mods --out parcel-baseline.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/parcel/Parcel.Desk.dll --mods demo/parcel/mods --baseline parcel-baseline.json --html parcel-review.html
dotnet cli/Astra.Mixin.Cli.dll run demo/parcel/Parcel.Desk.dll --mods demo/parcel/mods --baseline parcel-baseline.json -- 4
```

`audit` 返回 0 表示预检通过，3 表示需要复核，2 表示计划或基线有错误，1 表示命令或文件错误。`--html` 需要一个新文件名。只检查当前插件组合时可以省略 `--baseline`。`run` 和 `weave` 也接受这项参数，发现需要复核的变化会在启动或导出前停下。

可直接打开三份示例报告，查看 [正常共享](docs/Audit-v1.0.0-preview.2-Shared.html)、[同一槽位的赋值来源变化](docs/Audit-v1.0.0-preview.2-Drift.html) 和 [两个重定向发生冲突](docs/Audit-v1.0.0-preview.2-Conflict.html)。更多用法见 [计划与升级检查](docs/API.md#计划与升级检查)。

### 给 Astra 自己添加统计插件

外层 CLI 将同一个 CLI 文件作为宿主，在它依赖的 Weaver 程序集上织入 [PlanStats](samples/PlanStats/Statistics.cs)。内层 CLI 负责为 Parcel 生成计划。

```sh
dotnet cli/Astra.Mixin.Cli.dll run cli/Astra.Mixin.Cli.dll --mod demo/diagnostics/PlanStats.dll -- plan demo/parcel/Parcel.Desk.dll --mods demo/parcel/mods --json > inner-plan.json
```

终端的标准错误流会输出 `[plan-stats] host=Parcel.Desk mods=2 hooks=4`，标准输出中的 JSON 单独写入 `inner-plan.json`。

### 方法内部注入示例 Bakery

小票先计算普通商品，再计算促销商品。两笔都调用同一个 `PriceBook.Charge` 实例方法。插件只对第二笔生效，给每件减 1 元，满 4 件再免 1 件。面包店本身没有引用 Astra。

```sh
dotnet demo/bakery/Bakery.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/bakery/Bakery.dll --mods demo/bakery/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/bakery/Bakery.dll --mods demo/bakery/mods
```

| 默认小票 | 普通商品 | 促销商品 | 合计 |
|---|---:|---:|---:|
| 原始程序 | 5 | 20 | 25 |
| 加载插件 | 5 | 12 | 17 |

[宿主源码](samples/Bakery/Program.cs) · [插件源码](samples/BakeryPromo/Promotion.cs) · [调用点 API](docs/API.md#方法调用和字段读写)

### 多程序集示例 Market

商店包含三个宿主项目、四个插件和一份辅助库。先只加载一个插件，跨两个程序集计算折扣和运费。这里用 `--lib` 指出插件的辅助库目录。

```sh
dotnet demo/market/Market.App.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/market/Market.App.dll --mods demo/market/mods --lib demo/market/lib --json
dotnet cli/Astra.Mixin.Cli.dll run demo/market/Market.App.dll --mods demo/market/mods --lib demo/market/lib
dotnet cli/Astra.Mixin.Cli.dll weave demo/market/Market.App.dll --mods demo/market/mods --lib demo/market/lib --out market-export
dotnet market-export/Market.App.dll
```

原始输出为 `units=4 total=20`。插件先在 `Market.Pricing.dll` 中打八折，再在 `Market.App.dll` 中加 2 元运费。两种运行方式都应输出 `units=4 total=18`。导出目录必须是新路径。

再换成四插件配置。下列第一和第二条命令有意返回 2。第三条命令用已修好的配置运行，预期 `units=10 total=53`。演示目录中的文件可以直接使用。

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/market/Market.App.dll --lib demo/market/lib --profile demo/market/profiles/graph.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/market/Market.App.dll --lib demo/market/lib --profile demo/market/profiles/conflict.json
dotnet cli/Astra.Mixin.Cli.dll run demo/market/Market.App.dll --lib demo/market/lib --profile demo/market/profiles/ready.json -- 10
```

[完整演练](docs/Release-v1.0.0-preview.3.md)展示如何保留已验证的基线、只在副本中关闭 `flash`、核对折扣并独立导出。[恢复后的报告](docs/Audit-v1.0.0-preview.3-MarketReady.html)保留了所有四个插件。

## 2. 通过本地 NuGet 编写插件

### 从可运行的模板开始

安装 .NET 11 SDK 后，在发行包根目录运行。`MyFirst` 必须是新目录。

```sh
dotnet cli/Astra.Mixin.Cli.dll new team.first --out MyFirst
dotnet build MyFirst/Plugin/Plugin.csproj -c Release --source ./packages
dotnet cli/Astra.Mixin.Cli.dll run MyFirst/Host/bin/Release/net11.0/Pulse.App.dll --profile MyFirst/profile.json
```

模板里的 `Plugin/Bonus.cs` 给正常返回的每笔读数加 1，输出 `readings=4,13,2,18 units=1,17 accepted=4`。把 `MyFirst/profile.json` 中的 `features` 改成 `[]` 再运行，读数恢复为 `3,12,1,17`。修改源码或清单后需重新构建。见 [组合已有插件](docs/Release-v0.10.0.md#让新插件和已有插件一起运行)。

### 在已有项目中引用契约

完整包的 `packages/` 是本地 NuGet 源。安装 SDK 后，可以用它创建插件。以下命令从发行包根目录开始执行。

```sh
dotnet new classlib --framework net11.0 --name MyMod --no-restore
dotnet add MyMod/MyMod.csproj package Astra.Mixin --version 1.7.0-preview.1 --source ./packages
dotnet add MyMod/MyMod.csproj reference samples/Shop/Shop.csproj
```

把上面的八折代码存为 `MyMod/Discount.cs`。若只有宿主 DLL，可在项目文件中用 `Reference` 与 `HintPath` 引用它。不同 DLL 中的同名 `partial` 类型仍然独立。

```sh
dotnet build MyMod/MyMod.csproj -c Release --source ./packages
dotnet cli/Astra.Mixin.Cli.dll run demo/Shop.dll --mod MyMod/bin/Release/net11.0/MyMod.dll
```

预期得到 `total=16.00`。这里只加载了新插件。`--mods` 会读取指定目录顶层的每个 `.dll`，建议只放插件入口 DLL。不要把整个构建输出目录当作 Mod 目录。

| 包 | 用途 |
|---|---|
| `Astra.Mixin` | Mod 作者使用的特性、回调类型、Roslyn 分析器、源生成器及代码修复组件 |
| `Astra.Mixin.Weaver` | 调用 `MixinWeaver.Weave` 在内存中生成新映像和执行计划，依赖 Mono.Cecil 0.11.6 |
| `Astra.Mixin.Runtime` | 宿主开发者使用的可卸载加载上下文，依赖 Weaver |
| `Astra.Mixin.Cli` | 面向用户的 .NET 本地工具，命令名 `astra-mixin` |

所有 Astra 包均为本地交付，未上传 NuGet.org。需要安装工具时可在发行包根目录执行 `dotnet tool install Astra.Mixin.Cli --version 1.7.0-preview.1 --tool-path ./tools --source ./packages`。也可以直接用上面的 `dotnet cli/Astra.Mixin.Cli.dll`。

## 3. 选择扩展方式

| 场景 | API | 执行时间 |
|---|---|---|
| 开发版与部署版名称不同 | [Refmap 和环境选择](docs/API.md#名称映射与-refmap) | 编译时补全签名，织入前核对部署目标并转换插件副本 |
| 选最后一个或指定序号的返回点 | `At.Tail` 或 `At.Return, Ordinal = n` | 仅经过选中 `ret` 时执行，支持切片 |
| 观察比较和字面量 | `At.Jump`、`At.Constant` | 分支判定前，或加载常量的前后 |
| 读取刚写入的调用结果 | `At.InvokeAssign`、`[LocalCapture]` | 默认只看下一条，可设 `AssignmentWindow` 和 `RequireStore` |
| 只改某一次调用 | `AtOrdinal` | 每个选择器在自己的切片内单独从 0 计数 |
| 按物品 ID、配方名或事件名选调用 | `StringArg` 和 `StringArgIndex` | 从原始 IL 核对指定字符串常量，随后再选序号 |
| 调用前或调用后结束外层方法 | `At.Invoke, Cancellable = true` | 回调类型匹配外层返回值 |
| 有扩展类时才应用规则 | `[OptionalMixin]` | 按宿主程序集和运行时类名选择 |
| 多个位置共用一个处理器 | `[Inject]` 和 `[AlsoAt]` | 在原始 IL 中合并去重，再计数与选取 |
| 根据原始指令上下文选出一组操作 | [`InjectionPoint` 和 `At.Custom`](docs/API.md#自定义注入点) | 切片和基础选择之后，命中数量检查之前 |
| 按客户端或服务端选择声明 | `[Mixin(..., Side = MixinSide.Client)]` | [规划环境](docs/API.md#规划环境与配置插件)和配置插件按目标决定是否继续 |
| 注册本次规划的规则与选择器 | `IMixinService`、`IMixinConfigPlugin` | 显式启用，记录每个目标的判断理由 |
| 按功能或关联插件切换整组 Mixin | [插件清单与配置](docs/API.md#插件配置与清单) | 解析配置后、查找注入点前 |
| 为一个处理器指定多个方法或重载 | `[AlsoTarget]` 和独立的 `ParameterTypes` | 逐项解析并验证签名 |
| 允许方法缺席，同时限制同时生效的数量 | `Require = 0` 和 `[Group]` | 原始宿主上统计绑定，越界时整批停止 |
| 约束候选数量并选取其中一处 | `Require`、`Allow`、`Expect`、`Ordinal` | 先计数，再按序号选取 |
| 入口校验、取消、调整参数 | `[Inject(..., At.Head)]`、`ref`、`CancelWith` | 加载前织入，调用入口执行 |
| 观察或修改所有正常返回 | `[Inject(..., At.Return)]` | 原方法正常完成后执行 |
| 高频入口与返回回调 | [`CallbackRef` 或 `CallbackRef<T>`](docs/API.md#高频回调) | 同步使用，可取消或修改结果，框架无需创建堆上的回调对象 |
| 高频简单返回值计算 | `[ModifyReturnValue]` | 首参是当前结果，可追加所有目标形参，无需回调对象 |
| 跳过一次副作用 | `[WrapWithCondition]` | 控制 void 调用或字段写入，多个条件可组合 |
| 改用另一个接收对象 | `[ModifyReceiver]` | 相同类型的实例调用或实例字段读写 |
| 兼容不同游戏签名 | `[Surrogate]` | 主处理器匹配时优先，失配时只允许一个可用的备用重载 |
| 精确选择内部常量、静态或实例调用 | `[ModifyConstant]`、`[ModifyArg]`、`[Redirect]` | 匹配原方法 IL，执行前校验命中数 |
| 替换字段或数组读写 | `[Redirect]` 与 `FieldAccess`、`ArrayAccess` | 每处只允许一个替代实现，原操作数只求值一次 |
| 多插件嵌套包装同一次调用 | `[WrapOperation]` | 通过强类型 `Func` 或 `Action` 调用下一层 |
| 调整调用结果或字段读取值 | `[ModifyExpressionValue]` | 操作得到结果后、后续表达式使用前 |
| 只改计算中的某一步 | `[ModifyExpressionValue]` 配合 `[Expression]` | 按原始 IL 选择算术、比较、字段、属性或调用。多处命中时在向导中确认具体位置 |
| 在调用方修改对象的创建过程 | `At.NewObject`、`Constructors.Instance` | 选择 `newobj`，支持改实参、包装、重定向和变换新对象 |
| 观察或修改数组元素 | `At.ArrayRead`、`At.ArrayWrite`、`[ModifyArray]` | 匹配具体的 `T[]`，可选数组和下标上下文 |
| 包装完整方法 | `[WrapMethod]` | 显式传递实例、参数和下一层委托，可以短路或重复执行 |
| 一次修改多个实参 | `[ModifyArgs]` | 按被调签名传入各实参的 `ref`，兼容 `ModifyArg` 和包装链 |
| 查看、读取及写回局部变量 | `locals`、`[LocalCapture]` | 支持槽号、类型或匹配 PDB 中的名称。Inject 可显式用 `Writable = true` 和 `ref` 写回 |
| 修改局部变量 | `[ModifyVariable]` | 按槽号或类型序号选择，`Load` 之后或 `Store` 之前变换 |
| 观察方法内部的操作 | `At.Invoke`、`At.Field`、`Shift` | 在调用或字段读写的指定一侧执行 |
| 每个选择器限定各自的匹配范围 | [命名切片](docs/API.md#命名切片) | 在原始 IL 中分别选取，再合并去重、计数和选择序号 |
| 通过接口向其他插件提供能力 | `[MixinInterface]` 配合 C# 接口声明，或指定接口和 `Prefix` | 通过接口调用方法、属性和索引器 |
| 完整替换方法体 | `[Overwrite]` | 按签名选择一个方法，禁止同一方法上的并发声明 |
| 绑定已有字段和方法 | `[Shadow]` | 默认匹配直接声明，可按顺序尝试别名、查找基类或限定声明类型 |
| 添加字段、属性、事件和辅助方法 | `[Unique]` | 默认隔离，可选择重名时改名或拒绝织入 |
| 创建对象私有状态或静态状态 | 带初始值的 `[Unique]` 字段，支持 `readonly` | 实例按构造链写入一次，静态按已加载类型写入一次 |
| 观察构造器正常返回 | `[Inject(Constructors.Instance, At.Return)]` 或 `Constructors.Static` | 指定重载正常结束后执行，不允许取消 |
| 复用源代码中的成员 | `[GenerateMixin]` 和 `[AddMixin]` | 同一编译中生成 `partial` 实现 |
| 多个类共用同一份规则 | [多目标类](docs/API.md#多目标类) | 逐类匹配方法、合并成员及验证注入组 |
| 读写字段或调用方法 | `[Accessor]` 和 `[Invoker]` | 按准确签名生成实例和静态成员访问器 |

`plan` 会执行实际的校验和内存织入，不启动宿主或调用注入处理器。显式注册的配置插件、服务和注入点扩展会在规划时运行。`--json` 提供宿主指纹、插件指纹、目标签名、命中数和原始 IL 偏移。`run` 通过新的加载上下文执行，`--` 之后为传递给宿主入口的参数。`weave` 可将简单应用导出到**全新的目录**。

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/Shop.dll --mods demo/mods --json
dotnet cli/Astra.Mixin.Cli.dll weave demo/Shop.dll --mods demo/mods --out my-bundle
dotnet my-bundle/Shop.dll
```

如已安装可信的本地 ILVerify 程序，可在 `weave` 后追加 `--verify-il` 和该程序的路径，验证通过后才发布导出目录。参见 [导出前验证](docs/API.md#导出前验证)。

导出目录包含宿主、选定插件、契约 DLL、计划中的托管依赖、可用的 runtimeconfig 及计划文件。`--lib` 可以重复使用。只有静态引用能找到的普通托管 DLL 会自动加入。按名称动态加载的 DLL、资源、PDB 和原生库仍需另行部署。

## 4. 从源码构建与验证

`global.json` 以 .NET SDK `11.0.101` 为起点。仅构建代码修复组件时使用 `System.Composition.AttributedModel 11.0.0` 编译引用，以兼容 SDK 11.0.100 和 11.0.101 的 `dotnet format`。开发者不需要另装旧 SDK 或提供 DLL 路径。运行时由编辑器提供该程序集。

完整 ZIP 的 `packages` 目录包含这份微软原包以及 `Mono.Cecil 0.11.6`，可离线还原。仅有源码时，可以去掉 `--source ./packages` 以使用常规 NuGet 源。

```sh
dotnet restore Astra.Mixin.slnx --source ./packages
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet test Astra.Mixin.slnx -c Release --no-restore
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --bench
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --stress
dotnet run --project tests/Astra.Mixin.Tests -c Release --no-build -- --scale
dotnet pack Astra.Mixin.slnx -c Release --no-build -o artifacts/packages
dotnet run --project eng -c Release -- check-workshop
dotnet run --project eng -c Release -- check-fixes --format
dotnet run --project eng -c Release -- check-game-mods
dotnet run --project eng -c Release -- check-item-ids
dotnet run --project eng -c Release -- bundle-modkit
dotnet run --project eng -c Release -- check-generic
dotnet run --project eng -c Release -- check-beacon
dotnet run --project eng -c Release -- check-twin
dotnet run --project eng -c Release -- check-studio
dotnet run --project eng -c Release -- check-station
dotnet run --project eng -c Release -- check-roastery
dotnet run --project eng -c Release -- check-advanced
dotnet run --project eng -c Release -- check-points
dotnet run --project eng -c Release -- check-profiles
dotnet run --project eng -c Release -- check-pulse
dotnet run --project eng -c Release -- check-callbacks
dotnet run --project eng -c Release -- check-market
dotnet run --project eng -c Release -- check-conflicts --scale
dotnet run --project eng -c Release -- check-bakery
dotnet run --project eng -c Release -- check-parcel
dotnet run --project eng -c Release -- check-members
dotnet run --project eng -c Release -- check-library
dotnet run --project eng -c Release -- check-extensions
dotnet run --project eng -c Release -- check-lifecycle
dotnet run --project eng -c Release -- check-climb
dotnet run --project eng -c Release -- check-capture
dotnet run --project eng -c Release -- check-selections
dotnet run --project eng -c Release -- check-audit
dotnet run --project eng -c Release -- check-onboarding --prerelease
dotnet run --project eng -c Release -- check-packages
dotnet run --project eng -c Release -- check-public-api
dotnet run --project eng -c Release -- check-upgrade-lab
```

`dotnet test` 通过测试工程的 MSBuild 目标运行独立测试程序，并用进程退出码报告失败。也可以直接使用 `dotnet run --project tests/Astra.Mixin.Tests -c Release`。[工程工具](eng/README.md)与框架共用 .NET 11 SDK。运行 `dotnet run --project eng -c Release -- --help` 查看全部命令。`check-packages` 会用全新的离线缓存安装本地包，重新编译消费项目并检查 CLI。

从源码运行应用示例时，CLI、宿主、两个插件分别在下列路径。使用两次 `--mod` 即可指定入口。

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll run samples/Shop/bin/Release/net11.0/Shop.dll --mod samples/Discount/bin/Release/net11.0/Discount.dll --mod samples/Shipping/bin/Release/net11.0/Shipping.dll
```

## 5. 设计边界

请配套使用同一版本的 CLI 与契约包。新计划使用 `SchemaVersion = 21`，仍可读取格式 17 至 20 的基线。升级前请保留原始输入和已批准的计划，用 `audit --baseline` 检查新部署的变化。只有复核过差异才更新基线。

本版面向 .NET 11 的普通托管 IL，要求能控制首次加载时机。没有针对已运行进程的补丁功能。强名称签名、ReadyToRun、NativeAOT、移动平台、带引用参数的宿主方法、开放泛型目标和异步状态机均不在当前织入范围。运行时使用常规 JIT。不同平台请分别验证。

本项目采用独立实现，参考 SpongePowered Mixin 的声明式注入理念和 Minerals.AutoMixins 的编译期成员组合方式，不加载 Java JAR、Java Mixin 配置或 Harmony 补丁。

- [API 手册与完整调用语义](docs/API.md)
- [设计、诊断与验证](docs/Engineering.md)
- [与 SpongePowered Mixin 的对照和路线](docs/MixinParity.md)
- [1.0.0-preview.3 多插件排错与交付包 API 检查](docs/Release-v1.0.0-preview.3.md)
- [1.0.0-preview.2 保存计划与定位升级影响](docs/Release-v1.0.0-preview.2.md)
- [1.0.0-preview.1 配置提示与原生平台验收](docs/Release-v1.0.0-preview.1.md)
- [0.20.1 首次使用、诊断与候选版评审](docs/Release-v0.20.1.md)
- [0.20.0 兼容性、规模验证与性能](docs/Release-v0.20.0.md)
- [0.19.0 编译期诊断、快速修复与离线查询](docs/Release-v0.19.0.md)
- [0.18.0 闭合泛型与 CLR 类型](docs/Release-v0.18.0.md)
- [0.17.0 规划环境、配置插件与服务](docs/Release-v0.17.0.md)
- [0.16.1 多目标类、字段与方法访问、回调语义](docs/Release-v0.16.1.md)
- [0.16.0 命名切片与多范围选择](docs/Release-v0.16.0.md)
- [0.15.0 名称映射、Refmap 与宿主升级](docs/Release-v0.15.0.md)
- [0.14.0 按类型选择局部变量、常量修改、字段和数组重定向](docs/Release-v0.14.0.md)
- [0.13.0 成员别名、继承、重名处理与接口前缀](docs/Release-v0.13.0.md)
- [0.12.0 四个内置注入点、多点选择与切片](docs/Release-v0.12.0.md)
- [0.11.0 自定义注入点与规则审计](docs/Release-v0.11.0.md)
- [0.10.0 插件清单、配置与项目模板](docs/Release-v0.10.0.md)
- [0.9.1 高频回调、冲突定位与导出验证](docs/Release-v0.9.1.md)
- [公开 API 签名清单](docs/PublicAPI.md)
- [0.9.0 对象创建、数组读写与整方法包装](docs/Release-v0.9.0.md)
- [0.8.0 局部变量捕获与多实参修改](docs/Release-v0.8.0.md)
- [0.7.0 注入组与多目标](docs/Release-v0.7.0.md)
- [0.6.0 字段初始化与构造器](docs/Release-v0.6.0.md)
- [0.5.0 接口扩展与方法替换](docs/Release-v0.5.0.md)
- [0.4.0 成员合并与实例处理器](docs/Release-v0.4.0.md)
- [0.3.1 宿主升级检查与冲突报告](docs/Release-v0.3.1.md)
- [0.3.0 调用包装、表达式与局部变量](docs/Release-v0.3.0.md)
- [0.2.1 多插件压力测试与性能对照](docs/Release-v0.2.1.md)
- [0.2.0 方法内部注入与区间选择](docs/Release-v0.2.0.md)
- [0.1.2 多程序集与依赖兼容性](docs/Release-v0.1.2.md)
- [0.1.0 审计与 0.1.1 验证记录](docs/Audit-v0.1.0.md)
- [第三方许可与参考来源](THIRD-PARTY-NOTICES.md)

本项目的原创代码与文档使用 [MIT 许可证](LICENSE)。第三方依赖沿用各自的许可。外部游戏、素材和存档不随项目分发。
