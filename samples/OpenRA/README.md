# 在 OpenRA 图形客户端写第一个 Mod

想看实际效果就双击 [Client.cmd](Client.cmd)。它会打开窗口，部署基地，完成一座发电厂，并在第 400 个游戏刻自动退出。测试时请等它自行完成。想自己操作就双击 [Play-Solo.cmd](Play-Solo.cmd)，这会带着折扣 Mod 进入单机地图，由你控制和退出。

## 准备游戏

需要 Windows x64、.NET 11 SDK 和 [OpenRA release-20250330](https://github.com/OpenRA/OpenRA/releases/tag/release-20250330)。若当前目录已包含 `Game/RedAlert.dll` 与 `ClientSupport/Content/ra/v2/allies.mix`，可跳过准备。

1. 把官方 `OpenRA-release-20250330-x64-winportable.zip` 解压到 `Game` 下。若使用其他路径，设置 `OPENRA_DIR` 为包含 `RedAlert.dll` 和 `mods` 的绝对路径，运行新建工程时也保留该变量。
2. 准备 [OpenRA 官方快速安装包](https://www.openra.net/packages/ra-quickinstall-mirrors.txt) 中任一镜像提供的 `ra-quickinstall.zip`，核对 [游戏安装清单](https://github.com/OpenRA/OpenRA/blob/release-20250330/mods/ra-content/installer/downloads.yaml) 的 SHA-1 值 `44241f68e69db9511db82cf83c174737ccda300b`。将包内文件解压到 `ClientSupport/Content/ra/v2`，保留 `expand` 和 `cnc` 子目录。也可以从自己已安装的 OpenRA 复制相同版本的 `Content/ra/v2`。
3. 在此目录运行 `.\Client.cmd --check` 可预览注入计划，无需安装素材。使用其他版本或缺少游戏文件时先按提示检查路径。游戏、素材、个人配置和截图都不包含在 Astra 的发行包里。

## 只修改发电厂价格

打开 [PowerPlant/Mixin.cs](PowerPlant/Mixin.cs)，只需关注一行。

```csharp
return unit.Name == "powr" ? price / 2 : price;
```

这是 `ProductionQueue.GetProductionCost` 的 `ModifyReturnValue` 处理器。`price` 是当前价格，`unit` 是外层方法输入。它只调整普通发电厂的结算价格。把 2 改成 3 后保存，再双击 `Client.cmd`。初始资金 5,000 时，只完成这笔订单，余额应从 4,850 变成 4,900。右侧电力应为 100。

| 想做的事 | 在开发包根目录运行 | 默认实付 / 余额 |
|---|---|---|
| 原价对照或停用折扣 | `.\Client.cmd --original` | 300 / 4,700 |
| 用示例折扣自动建造 | `.\Client.cmd` | 150 / 4,850 |
| 自己玩一局，手动退出 | `.\Play-Solo.cmd` | 由实际操作决定 |
| 生成自己的 Mod | `.\New-Client-Mod.cmd` | 创建 `MyPlant`，保留已有工程 |
| 用自己编译的 Mod 自动建造 | `.\Client.cmd --custom` | 默认不改价格 |

`New-Client-Mod.cmd` 使用 RC3 的 `--at value`，生成 `ModifyReturnValue`。把 `MyPlant/Mixin.cs` 里的 `return current;` 改成 `return unit.Name == "powr" ? current / 3 : current;`，双击 `MyPlant/Check.cmd`。计划中应出现 `ProductionQueue::GetProductionCost`。两个 Return 位置代表不同返回路径，单次调用只经过其中一个。用 `.\Client.cmd --custom` 跑自动场景，预期实付 100。也可用 `MyPlant/Start.cmd` 自己操作。旧版创建的 Return 工程可继续使用 `callback.ReturnValue`，向导不会覆盖它。

图形场景使用游戏的 `RedAlert.dll`、默认 SDL 图形平台和本地单机服务。自动模式额外加载 [ClientTest](ClientTest/Scenario.cs)，通过游戏订单部署和生产，读取已结清的发电厂订单及玩家总账。其他建筑也会计入总支出。日志在 `ClientSupport/client-*.log`，截图在 `ClientSupport/Screenshots`。手动模式不加载测试 Mod。游戏内已静音，未改变系统音量。脚本只适用于本地单机。参与其他对局前请退出并用原版入口启动。

## 两个 Mod 同时修改价格

先双击 [Check-Prices.cmd](Check-Prices.cmd)，查看两个改价处理器的顺序和新生成的 HTML 审计报告。双击 [Play-Stack.cmd](Play-Stack.cmd) 可自己玩半价后加费的版本，游戏不会自动退出。需要重现自动对照时，在此目录打开 PowerShell 运行下表命令。

| 命令 | 发电厂价格变化 | 实付 | 余额 |
|---|---|---:|---:|
| `.\Client.cmd --original` | 保留原价 | 300 | 4,700 |
| `.\Client.cmd` | 300 ÷ 2 | 150 | 4,850 |
| `.\Client.cmd --fee` | 300 + 60 | 360 | 4,640 |
| `.\Client.cmd --stack` | (300 ÷ 2) + 60 | 210 | 4,790 |
| `.\Client.cmd --fee-first` | (300 + 60) ÷ 2 | 180 | 4,820 |
| `.\Client.cmd --original` | 停用两个改价 Mod | 300 | 4,700 |

[PowerPlant](PowerPlant/Mixin.cs) 用默认 `Order = 0`。附加费的两个版本共用 [GridFee/Mixin.cs](GridFee/Mixin.cs)，正常编译时用 `Order = 100`，另一个工程用 `-100`。二者的 Mixin ID 相同，每次只启用一个版本。两种算法相差 30，因为附加费是否参加折扣不同。调换 DLL 参数顺序不会改变结果。

[价格探针](ClientTest/PriceTrace.cs) 只在发电厂生产订单中记录调整前后的值。它读取 `Order` 为 -200、-50、50、200 时的价格，不会修改返回值。一个订单可以多次询价，控制台合并相同的相邻轨迹，日志保留每次查询。`ASTRA_RECEIPT` 记录游戏实际结清的那一刻。自动测试适用于本例的价格和建造时间。大幅加价时请检查第 375 刻前是否已建成。

### 哪些组合会直接报错

- `.\Client.cmd --conflict` 用 [FixedPrice](FixedPrice/Mixin.cs) 的独占 `Overwrite` 与半价回调争用同一方法。默认报 AM184，调高优先级也不能解决。该替换仅供冲突演示，不要单独加载。
- `.\Client.cmd --strict` 对半价与附加费启用 `--strict-returns`，报 AM187。普通预检 `.\Client.cmd --preview` 会列出相同的顺序并允许继续。两个偏移表示两条可选的返回路径，每次调用只经过一条。

这两种错误预演都只生成检查报告，不会打开游戏，预期退出码为 2。想复核自己生成的工程，可把附加费 DLL 放到 `MyPlant/Mods`，在自己的处理器里改写价格，再运行 `MyPlant/Check.cmd` 或 `MyPlant/Check-Strict.cmd`。移出 DLL 即可停用。

## 不开图形窗口也能改仓库

用官方 Windows x64 便携版和 .NET 11 SDK 跑一次固定的离线场景。你能看到游戏实际计算的库存和仓库容量。所有代码都在本地编译，原始游戏 DLL 保持不变。

### 先跑一局对照

1. 如果已有 `Game/OpenRA.Game.dll`，直接进入下一步。否则从 [OpenRA release-20250330](https://github.com/OpenRA/OpenRA/releases/tag/release-20250330) 获取 `OpenRA-release-20250330-x64-winportable.zip`，把内容解压到本目录的 `Game` 下。也可将 `OPENRA_DIR` 设为包含 `OpenRA.Game.dll` 和 `mods` 的绝对路径。游戏文件不随开发包分发。
2. 双击 `Play.cmd`。程序会编译、运行四组场景并显示结果。命令行可用 `Play.cmd --no-pause`。从完整发行包运行时脚本会自动找到上级的 CLI 和离线包源。
3. 打开 [DoubleOre/Mixin.cs](DoubleOre/Mixin.cs)，把 `num * 2` 改成 `num * 3`，保存后再运行。看第一笔入库从 2,000 变为 3,000。只开入库 Mod 时，第二笔已经碰到仓库上限，最终库存不会再变。两项都开时取出后剩 4,000。

| 默认配置 | 容量 | 矿石后 | 宝石后 | 取出 500 后 |
|---|---:|---:|---:|---:|
| 原始经济 | 3,000 | 1,000 | 2,000 | 1,500 |
| DoubleOre | 3,000 | 2,000 | 3,000 | 2,500 |
| Storage | 4,500 | 1,000 | 2,000 | 1,500 |
| 两个一起 | 4,500 | 2,000 | 4,000 | 3,500 |

[DoubleOre](DoubleOre/Mixin.cs) 用 `[Inject]` 和 `ref int num` 修改 `GiveResources` 的正数输入，矿石和宝石都受影响。现金、原有上限和收入记账继续交给游戏处理。[Storage](Storage/Mixin.cs) 用 `[AlsoTarget]` 将新增和移除容量都提高一半，奇数向下取整。四组卸掉仓库后容量和库存均为零。两份示例均作用于所有匹配的玩家。

### 生成自己的入库 Mod

双击 `New-Mod.cmd`，它会调用 `new --dynamic` 生成 `MyMod`，保留默认行为，且不会覆盖已有工程。打开 `MyMod/Mixin.cs`，把 `OnGiveResources` 方法内的示例注释换成下面的一行，双击 `MyMod/Start.cmd`。

```csharp
if (num > 0) num = checked(num * 2);
```

此时仓库容量为 3,000，取出后为 2,500。想试组合，把 `Storage/bin/Release/net11.0/Storage.dll` 复制到 `MyMod/Mods`，再次启动应得到 3,500。移出它即可恢复。保留目录里供离线场景使用的 `Headless.dll`。只加载自己信任的程序。

在独立开发包根目录可用下面的命令找方法。完整发行包下将 `cli` 换为 `../../cli`。如果使用 `OPENRA_DIR`，请将 `Game` 换为实际路径。

```powershell
dotnet cli/Astra.Mixin.Cli.dll targets Game/OpenRA.Mods.Common.dll --find PlayerResources::Give
```

### 用表达式扩容并记录玩家峰值

[Capacity](Capacity/Mixin.cs) 分别选择 `this.ResourceCapacity + capacity` 和 `this.ResourceCapacity - capacity`，在建造和拆除仓库时对称地调整计算结果。它和 `Storage` 是同一需求的两种写法，选用其中一个即可。

[CapacityLog](CapacityLog/Mixin.cs) 给每个 `PlayerResources` 实例加一个峰值属性和一个事件，通过 `[Shadow]` 读取实际容量。日志模组只在一次调用期间订阅，拆掉仓库后仍能显示此前的峰值。单开它不改变容量。打开扩容和双倍矿石后，标准错误输出应依次出现以下两行。

```text
capacity=4500 peak=4500
capacity=0 peak=4500
```

在 Astra 仓库根目录完成 Release 编译和打包后，运行下面的检查。使用完整便携包时再加 `--bundle`。报告应使用新文件名。

```powershell
dotnet run --project eng -c Release -- check-openra --game "D:\Games\OpenRA" --report openra-history.json
```

脚本检查两处表达式、单模组、叠加、反序、停用、基线对比和独立导出。原始仓库容量为 3,000，扩容后为 4,500，拆除后容量和库存均为 0。它也核对原始游戏程序集与地图文件的 SHA-256。无需启动图形客户端。

### 为什么无窗口场景需要专门的入口

[OpenRA 的 ObjectCreator](https://github.com/OpenRA/OpenRA/blob/release-20250330/OpenRA.Game/ObjectCreator.cs) 根据清单加载程序集。本例显式声明 `OpenRA.Mods.Common.dll` 和 `OpenRA.Mods.Cnc.dll`。Astra 将 DLL 写入独立的 .NET 11 临时目录，由游戏按原有方式加载。`--lib` 仅提供查找路径。退出时清理副本，不会覆盖便携版的运行时或写入玩家设置。

[Offline](Offline/Program.cs) 读入 A Path Beyond 地图和 RA 规则，建立本地 World，生成一座 silo，按游戏单价将 40 份矿石和 20 份宝石的价值依次传入 [PlayerResources](https://github.com/OpenRA/OpenRA/blob/release-20250330/OpenRA.Mods.Common/Traits/Player/PlayerResources.cs)，再取出资源并移除仓库。四组都使用相同的 [Headless](Headless/DisplayAdapter.cs) 适配器加载地图并跳过显示功能，声音用空实现代替。该实验验证到第 7 个游戏刻，未测试采矿车寻路、完整图形客户端或联机。请勿将适配器用于正常对局。

游戏及部分依赖的原始 IL 无法完全通过 ILVerify 11.0.1。严格导出会以 AM230 停止。可对同一组原始和织入后的文件运行 `dotnet run --project eng -c Release -- compare-il` 检查差异，不能用差异为零替代严格验证。
