# 从源码写出两个能一起玩的 C# Mod

[中文首页](../README.zh-CN.md) · [English](Tutorial.md) · [完整作者指南](GameMods.md) · [和 Java Mixin 对照](MixinParity.md)

让苹果树的第一次收获从 **3 变成 6**，再加一个奖励 Mod 变成 7。第二次摘同一棵树应该仍为 0，梨树的同名方法也不受影响。

## 1. 从仓库构建游戏和开发工具

下载或克隆 [Astra.Mixin](https://github.com/taojunsama744/Astra.Mixin)，安装 [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)。全篇命令都在源码根目录执行，可以使用 PowerShell 或常见的 Unix 终端。Windows 生成的项目也提供 `Check.cmd` 和 `Start.cmd`。

```sh
dotnet restore Astra.Mixin.slnx
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet pack Astra.Mixin.slnx -c Release --no-build --no-restore -o artifacts/packages
```

首次还原需要可用的 NuGet 源。打包后，`artifacts/packages` 就是这次要用的本地包源。下面的命令按**源码目录**编写。如果你已经制作了完整便携包，包内的相应路径以 `cli/` 和 `demo/orchard/` 开头，详见[便携包教程](GameMods.md)。

## 2. 找到要改的方法

```sh
dotnet samples/Orchard/bin/Release/net11.0/Orchard.dll
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll targets samples/Orchard/bin/Release/net11.0/Orchard.dll --find Harvest
```

第一条运行原版，最后一行应为苹果 3、再摘 0、梨 2。第二条只读程序集元数据，不运行游戏。

搜索结果里 `Orchard.AppleTree` 和 `Orchard.PearTree` 都有 `Harvest()`。查看[游戏源码](../samples/Orchard/Trees.cs)可以发现，树上的水果会先清空，再返回收获数量。选择修改返回值，就能保留清空水果的逻辑。

## 3. 让苹果翻倍

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll new farm.harvest --game samples/Orchard/bin/Release/net11.0/Orchard.dll --target "AppleTree::Harvest()" --at value --out .local/Harvest
```

打开 `.local/Harvest/Mixin.cs`，模板默认不改变游戏行为。把 `return current;` 换成下面这行。

```csharp
return current * 2;
```

`current` 是前面处理器传下来的结果。游戏决定摘到多少苹果，Mod 只计算最后发给玩家的数量。

```sh
dotnet run --project .local/Harvest/Mod.csproj -c Release --property:AstraCheck=true
dotnet run --project .local/Harvest/Mod.csproj -c Release
```

第一条应命中 `Orchard.AppleTree::Harvest`。第二条启动后，你会看到下面的结果。

```text
苹果 +6    再摘同一棵树 +0    梨 +2
```

## 4. 加一个有果实才生效的奖励

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll new farm.bonus --game samples/Orchard/bin/Release/net11.0/Orchard.dll --target "AppleTree::Harvest()" --at value --out .local/Bonus
```

把 `.local/Bonus/Mixin.cs` 的内容完整替换为下面的代码。

```csharp
using Astra.Mixin;
using GameType = Orchard.AppleTree;

[Mixin(typeof(GameType), Id = "farm.bonus")]
public static class GameMixin
{
    [ModifyReturnValue(nameof(GameType.Harvest), Order = 10)]
    public static int AddOne(int current) => current > 0 ? current + 1 : current;
}
```

```sh
dotnet build .local/Bonus/Mod.csproj -c Release
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll run samples/Orchard/bin/Release/net11.0/Orchard.dll --mod .local/Harvest/bin/Release/net11.0/AstraPlugin.farm.harvest.dll --mod .local/Bonus/bin/Release/net11.0/AstraPlugin.farm.bonus.dll
```

第一个 Mod 的 `Order` 默认为 0。在优先级相同时，奖励 Mod 的 10 让它在翻倍之后执行。你应该看到 **7、0、2**。可以把奖励改为 `Order = -10`，重新执行刚才的构建和运行命令。这次先奖励再翻倍，结果为 **8、0、2**。只交换命令里的两个 DLL 路径不会改变既定的处理顺序。

## 5. 看懂冲突提示

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll audit samples/Orchard/bin/Release/net11.0/Orchard.dll --mod .local/Harvest/bin/Release/net11.0/AstraPlugin.farm.harvest.dll --mod .local/Bonus/bin/Release/net11.0/AstraPlugin.farm.bonus.dll --strict-returns --html .local/strict.html
```

这里预期退出码是 **2**。打开 `.local/strict.html`，找到 `AM187`、`farm.harvest` 和 `farm.bonus`。两个 Mod 都有可能写入同一个结果。省略 `--strict-returns` 时，Astra 会提示执行顺序并允许组合。独占覆盖和争用同一条指令的重定向在两种模式下都会被拦截。

联调其他作者的 Mod 时，可以把可信的入口 DLL 放在生成项目的 `Mods/` 目录。带上同一次编译的同名 Portable PDB 后，冲突提示还可以指向源码行。不要再把当前项目自己的 DLL 放进去。

## 6. 保存基线并停用 Mod

只保留翻倍 Mod，保存一份已验证的计划，再对同一组输入检查一次。

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll plan samples/Orchard/bin/Release/net11.0/Orchard.dll --mod .local/Harvest/bin/Release/net11.0/AstraPlugin.farm.harvest.dll --out .local/harvest-plan.json
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll audit samples/Orchard/bin/Release/net11.0/Orchard.dll --mod .local/Harvest/bin/Release/net11.0/AstraPlugin.farm.harvest.dll --baseline .local/harvest-plan.json --json
```

预期结果为 `Status = Ready` 且 `ComparedToBaseline = true`。游戏升级后，先对新输入重复执行第二条审计命令。确认业务行为符合预期后再另存新计划，旧基线不会被覆盖。

```sh
dotnet run --project .local/Harvest/Mod.csproj -c Release
dotnet samples/Orchard/bin/Release/net11.0/Orchard.dll
```

当 `Mods/` 目录里没有其他插件时，第一条命令只加载翻倍 Mod，输出 **6、0、2**。第二条直接运行原版，恢复为 **3、0、2**。整个过程都不用替换原始游戏 DLL。

## 常见问题

| 现象 | 处理方法 |
|---|---|
| 找不到 Astra.Mixin 包 | 先完成打包。从仓库根目录创建工程，或把工程的 NuGet 源指向 `artifacts/packages`。 |
| 提示输出目录已存在 | 继续编辑现有 `Mixin.cs`，或选新的 ID 与目录。 |
| AM120 或 ASA003 | 重新用 `targets` 查找，复制完整的类名、方法名和重载参数列表。 |
| 宿主或插件升级 | 用旧计划执行 `audit`，退出码 3 表示需要复核，2 表示已阻止。 |
| 不理解诊断编号 | 例如可执行 `dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll explain AM187 --weaver`。 |

接入真实游戏时，先确认能控制玩法 DLL 的首次加载。如果目标是类库，用 `--entry` 指向入口。如果游戏按文件名加载模块，还要指定 `--dynamic`。可以继续看 [OpenRA 实战](../samples/OpenRA/README.md)和[游戏接入指南](GameMods.md)。只运行可信的代码。
