# 用 C# 写第一个游戏 Mod

[English tutorial](Tutorial.md) · [从 GitHub 源码开始](Tutorial.zh-CN.md) · [中文 API](API.md)

目标很简单，只让苹果树的收获量翻倍。保留原来的采摘动作和清空果实的逻辑，也不碰梨树上同名的 `Harvest`。

## 用果园试一次

安装 .NET 11 SDK，解压完整目录。Windows 双击 `New-Mod.cmd`。其他平台在包目录中运行 `dotnet cli/Astra.Mixin.Cli.dll new --interactive`。

1. 游戏 DLL 路径留空，按回车选择果园。再次回车搜索 `Harvest`。
2. 选择 `Orchard.AppleTree::Harvest()`。在果园示例里它是第 1 项。
3. 按回车选择正常返回，再按回车使用默认 ID `my.mod`。已有同名工程时请换一个 ID，工具不会覆盖它。
4. 在 `my.mod` 中打开 `Mixin.cs`。找到下面这行，去掉开头的 `//` 并保存。

```csharp
callback.ReturnValue *= 2;
```

5. 双击 `my.mod/Start.cmd`，也可以进入 `my.mod` 运行 `dotnet run -c Release`。每次修改后重新启动。只编译用 `dotnet build -c Release`。

| 游戏结果 | 未启用翻倍 | 启用翻倍 |
|---|---:|---:|
| 第一次摘苹果 | 3 | 6 |
| 再摘同一棵树 | 0 | 0 |
| 摘梨 | 2 | 2 |

想试三倍就把 2 改成 3。工程只编译 Mod，原始游戏 DLL 始终保持不变。

## 直接改值或只跳过一次调用

**选 7 改返回值。** 游戏先算，Mod 从 `current` 接着算。以苹果树为例，运行下面的命令，再将生成的 `return current;` 改成 `return current * 2;`。用 `Check.cmd` 查看命中方法，用 `Start.cmd` 运行。第一次收获应为 6，第二次仍为 0。

```sh
dotnet cli/Astra.Mixin.Cli.dll new farm.price --game demo/orchard/Orchard.dll --target "AppleTree::Harvest()" --at value --out Price
```

如果目标方法有参数，向导会在 `current` 后面生成全套原参数。例如 [OpenRA 发电厂](../samples/OpenRA/PowerPlant/Mixin.cs) 用 `unit.Name` 区分建筑，其他建筑传回已有价格，前面 Mod 的改动也会保留。

```csharp
[ModifyReturnValue(nameof(ProductionQueue.GetProductionCost))]
public static int Discount(int price, ActorInfo unit)
    => unit.Name == "powr" ? price / 2 : price;
```

**选 8 控制一次调用。** 选择标有 `void` 的调用，默认 `return true;`。返回 `false` 会跳过它，外层方法从下一步继续。命令行使用 `--at condition --call 2`，可加 `--by-id`。参数在检查之前已求值。使用前确认后续逻辑允许跳过这一步。例如礼箱需要登记每种物品才能显示数量，要减少物品请选 6 改数量，直接跳过登记会让游戏读不到对应的键。

要理解触发顺序，见[条件与接收者](API.md#条件执行与接收者)。若处理器需要把一个值从入口传到返回位置，参见 [Share](API.md#同一次调用内共享值)。要在新版游戏中复用旧插件，可给同名方法添加[备用签名](API.md#为游戏升级准备备用签名)。

## 按物品 ID 修改数量

果园礼箱送苹果 3 颗、梨 2 颗和蜂蜜 1 份。三次都调用同一个 `Give`，苹果的 ID 是 `"apple"`。打开 `New-Mod.cmd`，按下面的顺序生成一个只改苹果的 Mod。

1. 回车选果园，输入 `OpenCrate`，选 `Orchard.Rewards::OpenCrate()`。
2. 输入 **6** 修改调用参数。列表会显示能从编译结果确认的固定字符串。选 `"apple"` 所在的那行，原版是 1。
3. 选参数下标 **1**，即 `int` 数量。下标 0 是字符串 ID。填入 Mod ID `farm.apples`。
4. 把 `farm.apples/Mixin.cs` 方法里的 `return value;` 改成 `return value * 2;`。双击同目录的 `Start.cmd`，看第一行“果园礼箱”，预期苹果 +6、梨 +2、蜂蜜 +1。下面的摘树结果互不影响。

用命令行时，在完整包根目录运行下面的命令。前两条用于查看和创建，保存修改后再运行第三条。

```sh
dotnet cli/Astra.Mixin.Cli.dll targets demo/orchard/Orchard.dll --calls "Orchard.Rewards::OpenCrate()" --show-strings
dotnet cli/Astra.Mixin.Cli.dll new farm.apples --game demo/orchard/Orchard.dll --target "Orchard.Rewards::OpenCrate()" --call 1 --by-id --modify-arg 1 --out AppleMod
dotnet run --project AppleMod/Mod.csproj -c Release -- rewards
```

**调用编号从 1 开始，参数下标从 0 开始。** `--by-id` 把所选行的固定字符串写进代码，脱离当前的行号。它要求该重载只有一个字符串参数，且同一 ID 只出现一次。重复或无法判断时，命令会拒绝创建。交互向导会先征求确认，再按位置生成。命令行省略 `--by-id` 时按同一重载的次序选择，并检查调用总数。

手写时可以直接指定要匹配的字符串参数。例如 `Give("garden", "apple", 3)` 有两个字符串，写 `StringArg = "apple", StringArgIndex = 1`，再用 `ModifyArg` 的下标 2 修改数量。若同一 ID 出现两次，要明确选择第二处，可用 `Require = 2, Ordinal = 1`。

该功能只适用于原始 IL 中能证明为同一字面量的参数，比较区分大小写。运行时拼出的名字、从存档读取的物品 ID 或不同分支传来的不同值都不会命中。若数量和 ID 都由游戏运行时决定，请在实际发放方法上用 `At.Head` 检查参数。示例中的 `Give` 可以这样写。

```csharp
[Inject(nameof(Rewards.Give), At.Head)]
public static void BeforeGive(string itemId, ref int count, CallbackInfo callback)
{
    if (itemId == "apple") count *= 2;
}
```

这个写法会影响所有调用 `Give` 的地方。只希望改礼箱时，优先选 `OpenCrate` 内部的调用。计划和审计保存字符串的摘要，显式请求显示字符串或使用向导的第 6 项时能看到本地原文，生成代码也会包含所选 ID。

## 和另一个 Mod 一起试

再运行一次向导，选择同一个苹果树方法和正常返回，把 ID 设为 `orchard.extra`。在新工程的回调方法里写下一行。

```csharp
if (callback.ReturnValue > 0) callback.ReturnValue++;
```

双击新工程的 `Start.cmd`，苹果应该是 4 颗。把 `orchard.extra/bin/Release/net11.0/AstraPlugin.orchard.extra.dll` 复制到第一个工程的 `my.mod/Mods` 目录。运行第一个工程，原有翻倍和额外加一都生效，结果为 7。把额外 DLL 移出后再运行，恢复为 6。第一次采摘后果树会清空，任何组合下第二次都是 0。

这里两个 Mod 的默认优先级相同，Astra 会按 ID 排序，`my.mod` 先执行。想固定顺序，给翻倍的类指定更高的 `Priority`，例如 `[Mixin(typeof(GameType), Id = "my.mod", Priority = 100)]`。改成 `-1` 时先加一再翻倍，结果为 8。普通返回注入写入 `ReturnValue` 后，后续 Mod 还能继续修改。

联调目录只放自己信任的其他 Mod 入口 DLL。不要重复放入当前 Mod。游戏启动的工作目录为入口 DLL 所在目录，方便读取游戏资源。

## 换成自己的游戏

把有权修改的托管游戏 DLL 拖到 `New-Mod.cmd` 上，或在命令行按方法名搜索。下面的命令使用随包游戏，可以直接在包目录里执行。

```sh
dotnet cli/Astra.Mixin.Cli.dll targets demo/orchard/Orchard.dll --find Harvest
dotnet cli/Astra.Mixin.Cli.dll new farm.double --game demo/orchard/Orchard.dll --target "Orchard.AppleTree::Harvest()" --out DoubleHarvest
dotnet run --project DoubleHarvest/Mod.csproj -c Release
```

搜索时忽略大小写，创建时请复制完整的目标名称。若有多个重载，带上参数列表，例如 `Farm.Craft::Yield(int)`。命令会拒绝不明确的选择，并列出候选签名。`targets --json` 提供同样的签名和不可生成原因。检查元数据和创建工程时均不启动游戏。

在 IDE 中打开 `Mod.csproj`。模板会填写游戏引用、方法参数和回调类型。实例方法里的 `self` 就是正在执行该方法的游戏对象。静态方法没有 `self`。私有方法使用字符串名称，公开普通方法使用 `nameof`。

| 想修改的内容 | 创建时选择 | 在 Mixin.cs 中怎么写 |
|---|---|---|
| 正常返回的数量 | 默认 `--at return` | 修改 `callback.ReturnValue`，结果继续传给后续 Mod |
| 根据原参数计算新价格 | `--at value` | 返回基于 `current` 的新结果，不能取消外层方法 |
| 跳过某个副作用 | `--at condition --call 编号` | 对一个 `void` 调用返回 `false`，其他逻辑继续 |
| 方法收到的实参 | `--at head` | 修改模板生成的 `ref` 形参 |
| 条件成立时跳过原方法 | `--at head` | 有返回值用 `callback.CancelWith(value)`，无返回值用 `callback.Cancel()` |
| 最后一条返回指令 | `--at tail` | 只有经过这条指令的路径会触发，提前返回可能绕过它 |

例如给返回 `int` 的消耗计算方法生成 Head 模板后，可以用下面的处理器主体实现免费制作。这里假设目标方法有一个名为 `units` 的整数参数。

```csharp
if (units == 1)
{
    callback.CancelWith(0);
    return;
}
```

## 两个 Mod 都在改同一个返回值

把另一个可信的 Mod 入口 DLL 放进工程的 `Mods` 目录，再运行 `Check.cmd`。先看诊断号，再核对目标方法、完整参数和原始 IL 偏移。两个方法同名，或同一方法有两个独立的返回分支，都不足以判定冲突。

| 诊断 | 为什么出现 | 怎么处理 |
|---|---|---|
| AM184 | `Overwrite` 试图独占同时有其他处理器的方法 | 只保留一个独占替换。只改价格时优先改用 `Return` 或 `ModifyReturnValue`。需要完整包裹时用 `WrapMethod` 并调用下一层。改优先级不能绕过独占。 |
| AM134 | 多个 `Redirect` 要替换同一条指令 | 留一个替换。其他调用改用 `WrapOperation`，字段或数组按提示选对应的值变换。 |
| AM187 | 多个 Mod 可能在同一返回点写值 | 看编号顺序，检查是否基于前一个值计算。若有一项写死常量，前面计算的折扣可能丢失。用 `Check-Strict.cmd` 可直接拦截。 |
| AM218 | 同一次调用中的共享槽类型有冲突 | 核对双方的 `Share` 和类型。没有合作意图就使用默认隔离，或选用不同 ID。 |

返回点上先按 `Priority` 从大到小，再按 `Order` 从小到大。仍相同时，配置文件模式先看已解析的插件顺序，随后按 Mixin ID 和处理器签名排序。直接提供 DLL 时没有配置文件顺序。交换传参顺序不能改变价格。可取消回调若执行取消，后续回调就不会执行。

AM187 比较不同 Mod 程序集的 `Return`、`Tail` 和 `ModifyReturnValue`，按同一个目标及同一条非 void 返回指令分组。没有使用回调或只直接读取回调属性的观察器不会列作改值方。把回调传给其他方法、存入别名或按运行时条件改值时，静态检查会保守提示。它不能证明两个 Mod 一定会改到同一件物品，也不会模拟运行时价格。`Sites[].Chain` 保留完整处理器链，`Findings[].Participants` 只列此次检查相关的处理器。

新工程可用下面的命令分别预检、严格预检、严格启动。前两条不会运行游戏。普通启动仍允许已确认的组合。

```powershell
dotnet run -c Release --property:AstraCheck=true
dotnet run -c Release --property:AstraCheck=true --property:AstraStrictReturns=true
dotnet run -c Release --property:AstraStrictReturns=true
```

直接调用 CLI 时，`plan`、`audit`、`run`、`weave` 均可加 `--strict-returns`。普通 `plan --json` 仍输出原始计划，结构化提醒请用 `audit --json`。普通共享返回值可为 `Ready / Info`，错误为 `Blocked / Error`，退出码 2。已有基线出现待复核变化时仍可能返回 `Review` 和退出码 3。

### 从冲突提示找到 C# 源码

看到 `GridFee/Mixin.cs:17  [lab.grid-fee] GridFee::AddConnectionFee` 时，打开附加费工程的 `Mixin.cs` 第 17 行。这里是 Mod 处理器的源码位置。`IL_000B` 等偏移仍指向游戏原方法。一个处理器命中两个返回位置时，两处可能显示同一个 C# 行号。

AM134、AM184 和 AM187 会按方法的元数据标记匹配调试符号。优先显示回调第一次写入返回值或取消的位置，其他情况取首个可定位的有效语句。静态预检不能判断运行时一定走过了该行。位置出现在终端、HTML 及 `audit --json` 的 `Findings[].Message`，原处理器签名和计划格式不变。

把另一个 Mod 放入 `Mods` 时，如果有同一次构建的同名 `.pdb`，可一并放入。也可用 `dotnet build -c Release -p:DebugType=embedded` 把 Portable PDB 嵌入 DLL。只查同目录的同名文件和嵌入符号，不会按编译机路径寻找文件，也不读取源码。输出保留文件名，父目录与程序集名或声明类型名相符时可保留这一层。无匹配符号、符号损坏或目标语句隐藏时会省略对应位置，原有冲突仍然生效。修改源码后请重新编译，旧 DLL 的行号对应旧版本。

## 玩法代码和游戏入口分开时

生成的工程提供两种运行方式。双击 `Check.cmd` 或执行 `dotnet run -c Release --property:AstraCheck=true`，可以只编译 Mod 并查看织入计划。它也会检查 `Mods` 目录中的其他 Mod，不会启动游戏。双击 `Start.cmd` 则按工程中保存的入口运行。仅选择了类库时，两者都会显示计划。

`--target` 和 `targets --calls` 支持省略唯一类名的命名空间，例如 `ProductionQueue::GetProductionCost`。有多个同名类声明该方法时请复制包含命名空间的完整选择器。一个类有多个重载时请带参数类型。

用 `--game` 指定声明目标方法的类库。已知启动 DLL 时，加上 `--entry`。有独立依赖目录时，可以重复传入 `--lib`。下例采用完整包里的多程序集示例。

```sh
dotnet cli/Astra.Mixin.Cli.dll new farm.price --game demo/market/Market.Pricing.dll --entry demo/market/Market.App.dll --target "Market.Pricing::Subtotal(int)" --out PriceMod
dotnet run --project PriceMod/Mod.csproj -c Release -- 7
```

默认要求入口静态依赖中有内容相同的目标 DLL。如果只提供类库，启动脚本会展示织入计划，便于确认处理器命中位置。

### 游戏按文件名加载玩法 DLL

交互向导会在选方法前检查入口。检测不到静态引用时，先核对游戏的加载方式。确认游戏确实按文件名加载这个目标时，输入 1，再逐个输入其他动态模块的路径。按回车结束。选 2 可改用其他入口，直接回车则保留为只看计划的工程。Astra 不会根据文件夹里有什么 DLL 自动把它们全载入。

有些游戏从配置文件读取要加载的程序集。确认加载方式后，用 `new --game Rules.dll --entry App.dll --dynamic` 生成工程。仍需填写 Mod ID 和 `--target`。另有同类文件时重复传入 `--module Other.dll`。`--game` 指定的目标已包含在内。用 `targets Rules.dll --find PlayerResources::Give` 可按完整类名或短类名和方法名前缀检索，省略 `::` 时按子串搜索。

直接调用 `plan`、`audit`、`run` 或 `weave` 时，使用 `App.dll --module Rules.dll --mod MyMod.dll`。`--lib` 只增加依赖查找目录。显式模块必须是文件名与程序集名相符的托管类库，不要重复列出入口已静态引用的依赖。

带 `--module` 的 `run` 在临时目录生成托管程序集和 .NET 11 启动配置，以子进程运行。游戏仍须自行加载这些模块。进程退出后会清理临时目录。资源、原生库和存档路径需按游戏配置。要保留副本可用 `weave --out 新目录`。未指定模块时，仍沿用原有的内存加载流程。完整例子见 [OpenRA 离线实验](../samples/OpenRA/README.md)。

生成的文件加载工程可通过 MSBuild 的 `AstraGameArguments` 属性提供默认游戏参数，例如在工程目录的 `Directory.Build.props` 中设置地图和独立存档路径。只在实际启动时传给游戏，`Check.cmd` 不带入这些参数。通用向导只负责托管程序集，OpenRA 的专用脚本还配置了平台模块、素材路径和单机选项。

在完整发行包根目录可运行 `dotnet run --project eng -c Release -- check-openra --bundle --game "D:/OpenRA" --report economy.json`。把路径换成本机可信的便携版目录。脚本会检查六种加载组合、原件哈希、基线审计和独立运行。输出文件必须取新名字。没有游戏文件时可用 `dotnet run --project eng -c Release -- check-modules --bundle` 检查通用的文件加载流程。

Windows 图形回归可用 `dotnet run --project eng -c Release -- check-openra-client --kit "D:/Astra-OpenRA-Lab" --report client.json`。指定自己信任且已配齐 `Game` 和 `ClientSupport` 的开发包。会依次打开原价、折扣和恢复原价三局单机窗口。若已生成 `MyPlant` 并改为三分价，可加 `--custom-price 100`。运行时让每局自行结束。脚本读取首笔结清后的资金、订单实付和落地后的建筑状态，另外记录后续支出和截图哈希。

发布给同一个游戏加载器时，Mod DLL 在 `bin/Release/net11.0/AstraPlugin.<你的ID>.dll`。不要把游戏 DLL 和整个编译目录一起复制到 Mods 目录。

## 只改第几次调用

打开果园向导，搜索 `Collect`，选 `Orchard.Basket::Collect(int)`。游戏按苹果、梨、苹果、梨、苹果的顺序访问五棵树。我们只想标出第一棵梨树和第三棵苹果树。

1. 选择 **5 调用后**，输入 `2,5`。两个编号是当前列表里的行号。用 `farm.mark` 作为 Mod ID。
2. 在生成的 `Mixin.cs` 的处理器中加入 `self.MarkLast();`。
3. 在 `farm.mark` 目录执行 `dotnet run -c Release -- round`。两趟的标记都应为 `25`。不传 `round` 时启动原来的单棵果树示例。

也可以在完整包目录直接生成工程。

```sh
dotnet cli/Astra.Mixin.Cli.dll targets demo/orchard/Orchard.dll --calls "Orchard.Basket::Collect(int)"
dotnet cli/Astra.Mixin.Cli.dll new farm.mark --game demo/orchard/Orchard.dll --target "Orchard.Basket::Collect(int)" --at after --call 2 --call 5 --out MarkTrees
```

手写等价规则时，选择器按各自的匹配次序从 0 开始。下面的版本只观察，不需要回调上下文。

```csharp
using Astra.Mixin;
using Orchard;

[Mixin(typeof(Basket), Id = "farm.mark")]
public static class MarkTrees
{
    [Inject(nameof(Basket.Collect), At.Invoke, Owner = typeof(Basket), Member = nameof(Basket.PickPear),
        AtOrdinal = 0, Shift = Shift.After, CaptureInstance = true, Require = 2)]
    [AlsoAt(At.Invoke, Owner = typeof(Basket), Member = nameof(Basket.PickApple), AtOrdinal = 2)]
    public static void Mark(Basket self) => self.MarkLast();
}
```

`AtOrdinal` 先在每个选择器自己的切片内计数。相同位置命中多次只执行一次。合并后依次应用自定义 Point、数量限制、原有全局 `Ordinal`。如再加 `Ordinal = 1`，只会标记第五棵树。这里的次数指原方法中写出的调用位置，循环里同一行执行十遍仍是一个位置。

给独立选择器写错序号会让它贡献零个位置。需要两处都命中时，像上例一样写 `Require = 2`。单独插入其他方法的调用不改变已有的匹配序号，但在前面插入同签名调用可能改变实际目标，更新游戏后请重新查看并试跑。

## 背包满了就提前返回

新建第二个工程，同样选择 `Collect`，选择 **4 调用前**，输入 `3`。这是第二次调用 `PickApple`，对应 `AtOrdinal = 1`。把下面这行放入处理器。

```csharp
if (self.Picked >= capacity) callback.CancelWith(self.Picked);
```

用 `dotnet run -c Release -- round` 验证。容量 2 的背包会在第三棵树前停止，顺序为 `12`，容量 6 的背包仍走完 `12345`。两趟最后都要关门。此例专门拦截第三棵树，只演示容量 2 与 6 的玩法。

**调用点取消影响整个外层方法。** 选择器均须为 `At.Invoke`，并显式指定 `Cancellable = true`。回调在实例、外层参数和可选的局部捕获之后。外层返回 `int` 时用 `CallbackInfo<int>` 或 `CallbackRef<int>`，即使被调用的方法返回 `void`。外层为 `void` 时使用非泛型回调和 `Cancel()`。

- 调用前执行时，调用实参已经求值。调用后执行时，原调用的副作用已生效。
- 回调的 `ReturnValue` 初始为外层返回类型的默认值。赋值或 `CancelWith` 会让外层方法提前结束。当前处理器内剩余的 C# 语句仍会运行。若只想修改内层调用的结果，用 `ModifyExpressionValue`。
- 取消会跳过后续普通处理器及正常返回回调，保留沿途的 `finally` 清理。禁止在 `finally`、`fault` 和异常过滤条件内发起取消。非取消观察器的签名保持原样。
- 向导只列出可生成模板的普通调用，跳过不支持的签名、泛型调用、构造器及无法提前返回的位置。

## 同一个 Mod 兼容有无节庆的版本

在完整包目录运行下面的命令。将 `Gift/Mixin.cs` 里的奖励乘二，再从该目录运行 `dotnet run -c Release -- round`。

```sh
dotnet cli/Astra.Mixin.Cli.dll new farm.gift --game demo/orchard/Orchard.dll --target "Orchard.Festival::Reward" --optional --out Gift
```

也可以完全不引用游戏 DLL，直接按游戏实际的程序集简单名和完整类型名写规则。

```csharp
using Astra.Mixin;

[OptionalMixin("Orchard", "Orchard.Festival", Id = "farm.gift")]
public static class FestivalGift
{
    [ModifyReturnValue("Reward")]
    public static int Double(int value) => value * 2;
}
```

普通版没有该类时，计划里显示 `$optional` 跳过。节庆版有该类时才绑定，奖励从 1 变成 2。类存在但必需的方法已改名仍会报 `AM120`。只在宿主和宿主已引用的托管依赖中查找，不扫描目录、不把其他 Mod 当作宿主。使用部署后的准确名称，嵌套类以 `+` 分隔。直接在代码中引用缺席程序集的类型仍会产生硬依赖。若想按另一个 Mod 的启用状态开关规则，使用清单里的 `whenPlugin`。

## 适用范围

面向可控制首次加载的 .NET 11 普通托管 IL 游戏。模板支持在公开非泛型类上声明的普通同步方法，签名类型须能从独立 C# 项目访问。开放泛型、异步状态机、按引用的目标签名、指针和部分复杂类型需要另行评估。构造器和闭合泛型混入仍可按原有 API 手写。

原生 EXE、IL2CPP、NativeAOT、ReadyToRun、强名称签名目标和已加载的游戏进程不适用于此入口。只运行受信任的游戏和 Mod。生成项目使用相对路径引用同盘的游戏和工具，移动时应保留三者的相对位置。
