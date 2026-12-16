# 果园里的三个 Mod · RC2

Windows x64 安装 .NET 11 SDK 后，解压完整开发包，双击根目录的 **Play.cmd**。第一次启动会编译三个独立 Mod，然后用原版和装好 Mod 的果园各跑一遍。也能直接打开各工程里的 `Start.cmd` 单独体验。

| 玩法 | 原版 | 三个 Mod 一起运行 |
|---|---|---|
| 果园礼箱 | 苹果 3、梨 2、蜂蜜 1 | 苹果 6、梨 2、蜂蜜 1 |
| 小背包 | 容量 2 却摘了 5 颗 | 摘到 2 颗停下，标记第 2 棵树 |
| 大背包 | 跑完五棵树 | 仍摘 5 颗，标记第 2、5 棵树 |
| 节庆奖励 | 1 | 2 |

**改一次礼箱。** 打开 `Apples/Mixin.cs`，把 `count * 2` 改成 `count * 3`。保存后双击 `Apples/Start.cmd`，应当看到 9 颗苹果。再把 `StringArg = "apple"` 改成 `StringArg = "pear"`，现在苹果恢复 3 颗，梨变成 6 颗。游戏 DLL 无需重编译。

**改一次采摘。** 打开 `Basket/Mixin.cs`。把 `self.Picked >= capacity` 改为 `self.Picked >= capacity + 1`。保存后再运行 Play.cmd，小背包就能多装一颗。把苹果的 `AtOrdinal = 2` 改成 `1`，大背包的标记会从 25 变成 23。提前结束采摘也会执行游戏的关门动作。

**试用其他游戏。** 双击 `New-Mod.cmd`，或把受信的托管 DLL 拖到它上面。选好方法后，用 4 或 5 注入调用前后，选 6 修改调用参数。列表从 1 编号，参数下标从 0 开始。详见 [Mod 作者指南](../../docs/GameMods.md)。仅支持可在首次加载时接入 Astra 的普通托管游戏。只运行受信任的游戏和 Mod。

查看 [礼箱](AppleRewards.cs)、[背包](BasketRules.cs) 和 [节庆](FestivalGift.cs) 的规则。完整源码包还包含其他示例。若从源码生成这一套开发包，先完成 Release 构建和打包，再执行 `dotnet run --project eng -c Release -- bundle-modkit`。
