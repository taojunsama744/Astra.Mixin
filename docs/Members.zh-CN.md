# 给每个摊位加一本账

[English](Members.md) · [只改苹果小计](Expressions.zh-CN.md) · [API 手册](API.md#成员合并) · [示例工程](../samples/FarmStandMods)

一个摊位今天报了多少件商品，最高一单多少钱？让 **Ledger** 给每个摊位记账，让 **Receipt** 在报价时打印收据。两个模组分别编译，共同引用原版游戏和一份很小的 [C# 接口](../samples/FarmStandMods/Contracts/IQuoteHistory.cs)。

## 跑一次

按[源码构建步骤](../README.md#try-it-from-a-clone)完成 Release 编译，在仓库根目录运行。

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll run samples/FarmStand/bin/Release/net11.0/FarmStand.dll --mod samples/FarmStandMods/Ledger/bin/Release/net11.0/FarmStand.Ledger.dll --mod samples/FarmStandMods/Receipt/bin/Release/net11.0/FarmStand.Receipt.dll
```

使用便携包时，两个模组已经放在同一个文件夹里。保留游戏旁边的 `FarmStand.Contracts.dll`，运行下面这一条即可。

```sh
dotnet cli/Astra.Mixin.Cli.dll run demo/farmstand/FarmStand.dll --mods demo/farmstand/mods
```

原价两单都是 **360**。如果已经完成[苹果半价](Expressions.zh-CN.md)，在所用命令末尾加上 `--mod .local/Half/bin/Release/net11.0/AstraPlugin.farm.half.dll`。现在苹果只收 210，第二次报价时，累计件数和最高价都会更新。

```text
apple=210
units=3 highest=210
pear=360
units=6 highest=360
apple=210 pear=360 affordable=True
```

试着去掉记账模组，保留共享接口。收据模组会直接调用原方法，跳过打印。若只去掉收据模组，记账逻辑照常执行。

## 只公开需要共享的接口

[Ledger.cs](../samples/FarmStandMods/Ledger/Ledger.cs) 在模板上实现 `IQuoteHistory`。首次加载时，`[MixinInterface]` 把接口成员绑定到游戏里的 `Stand`。每个实例有自己的存储，其他模组能读到统计值，不能通过接口修改它们。

```csharp
[Mixin(typeof(Stand), Id = "farm.ledger"), MixinInterface]
public sealed class Ledger : IQuoteHistory
{
    public int Units { get; private set; }
    public int Highest { get; private set; } = -1;
    public event Action<string, int>? Quoted;

    [Unique]
    private static T Max<T>(T a, T b) where T : IComparable<T>
        => a.CompareTo(b) >= 0 ? a : b;

    [Inject(nameof(Stand.Quote), At.Return)]
    private void Record(string item, int price, int units, int fee, CallbackRef<int> result)
    {
        Units += units;
        Highest = Max(Highest, result.ReturnValue);
        Quoted?.Invoke(item, result.ReturnValue);
    }
}
```

[Receipt.cs](../samples/FarmStandMods/Receipt/Receipt.cs) 用 `(object)shop is IQuoteHistory` 检查接口。这里先转成 `object`，是因为编译时引用的原版 `Stand` 是密封类，还没有这个接口。调用 `next` 前订阅，在 `finally` 中取消订阅。这样即使报价抛出异常，也不会留下监听器，导致下次重复打印或阻碍卸载。

## 让框架自动合并私有成员

```csharp
[Mixin(typeof(Stand), AutoMerge = true, Id = "farm.bonus")]
public sealed class Bonus
{
    private int visits;
    private int BonusFor(int n) => n % 5 == 0 ? 10 : 0;

    [ModifyReturnValue(nameof(Stand.Quote))]
    private int Apply(int current) => current - BonusFor(++visits);
}
```

每个摊位独立计数，每第五次报价优惠 10。`Mixin` 和 `OptionalMixin` 默认关闭 `AutoMerge`。开启后，符合条件的私有成员采用 `[Unique]` 默认隔离策略，包括私有泛型辅助方法。公开成员仍然需要明确角色或接口槽位。显式声明优先。仅有可选处理器且全部缺席时不会单独激活存储。

可以分别实现 `IHistory<int>` 和 `IHistory<string>`。继承方法按实际类型实参绑定，支持显式实现及带前缀的闭合接口。两个提供方申请同一闭合接口仍会报 `AM182`。

## 按需求选择声明

| 需求 | 写法和边界 |
|---|---|
| 私有状态 | `[Unique] private int Visits { get; set; } = 1;` 可以独立使用，无需虚设处理器。支持字段、计算属性、只读属性、私有写入器和静态状态。仅有 `[Shadow]` 的模板会被拒绝。 |
| 初始值 | 简单的字段和属性赋值可以用 `checked` 算术或静态工厂。实例赋值在构造链上执行一次，静态赋值对已加载的类型执行一次。允许条件表达式和空值回退。分支必须在一个赋值内汇合。循环等逻辑可移入静态工厂。 |
| 事件 | 使用可见委托，支持编译器生成的事件存储或成对的 `add`、`remove`。私有事件直接标记 `[Unique]`。只有自己手写的存储字段才需要另行标记。 |
| 对接现有接口 | 可直接实现、显式实现，或写 `[MixinInterface(typeof(IHistory), Prefix = "Farm_")]`。属性 `Farm_Total` 和方法 `Farm_get_Total()` 都能实现 `Total` 的读取，请二选一。接口外多出的访问器必须为私有。 |
| 泛型辅助方法 | 普通宿主类可合并同步、非虚的 `[Unique]` 泛型方法，支持 `IComparable<T>` 等约束、一维数组和 `List<T>`。闭合泛型宿主仍要求非泛型辅助方法。 |

模板直接继承 `object`。新增实例字段需要自动布局的类。当前不支持 `required`、`init`、独立索引器、按引用或 `ref struct` 签名、`unmanaged` 约束和开放泛型接口。已有的手写接口索引器沿用原方法绑定。

## 随模组一起合并小型辅助类

假设游戏有实例方法 `int Model.Sell(int n)`。下面的模组按访问次数增加奖励。示例需要引入 `System` 和 `Astra.Mixin`。闭包捕获本次访问次数和当前摊位。高频路径如果不需要保存委托，直接计算即可。

```csharp
[Mixin(typeof(Model), AutoMerge = true)]
public sealed class Bonus
{
    private sealed class Counter { public int Visits { get; set; } }
    private readonly Counter count = new();
    private int bonus = 3;

    [ModifyReturnValue("Sell")]
    private int Reward(int current)
    {
        int visit = ++count.Visits;
        Func<int, int> apply = price => price + bonus + visit;
        return apply(current);
    }
}
```

普通宿主启用 `AutoMerge = true` 后，可以合并一层私有辅助类，以及编译器生成的闭包和委托缓存。每个模组保留自己的副本。辅助类须直接继承 `object`，不带泛型参数和额外接口，方法限同步、非虚实现。状态机、裸函数指针不在范围内。委托必须直接绑定到模板或其辅助类中签名一致的方法。

## 覆盖从游戏基类继承的方法

假设 `Parent` 有 `public virtual int Price(int n) => n * 2;`，`Model` 从它继承该方法且没有自己的实现。应用下面的模组后，即使用 `Parent` 引用调用 `Model` 的方法，传入 5 也会得到 14。`Parent` 的其他子类保持原有行为。

```csharp
[Mixin(typeof(Model))]
public abstract class PriceRule
{
    [Shadow("Price", SearchBaseTypes = true)]
    protected abstract int Original(int n);

    [VirtualOverride("Price")]
    private int Adjust(int n) => Original(n) + 4;
}
```

此处 `Original(n)` 直接执行基类方法体。若方法已密封、不可访问、没有具体实现、`Model` 自己已经声明该方法，或两个模组同时覆盖该虚方法，会收到 `AM344`。

## 接入接口并保留游戏原实现

假设 `IQuote` 声明 `int Quote(int n)`。游戏的 `Model` 已有签名一致的公开方法，但没有实现接口。默认的 `[Intrinsic]` 将新增的接口入口转发给宿主方法。若宿主没有对应声明，则使用模组的实现，回退逻辑必须能独立执行。

```csharp
[Mixin(typeof(Model)), MixinInterface(typeof(IQuote), Prefix = "Shop_")]
public sealed class Quotes
{
    [Intrinsic(Displace = true)]
    private int Shop_Quote(int n) => Shop_Quote(n) + 5;
}
```

这里的 `Displace = true` 保留游戏原来的方法入口，将逻辑换成模组的实现。在该实现中直接调用 `Shop_Quote` 会进入保存的私有原方法副本。也可以直接调用绑定到原方法的 `Shadow`。假如游戏原来返回 `n * 3`，从 `Model` 或接口传入 5 都得到 20。这段看似递归的写法依赖原方法，游戏更新后如果原方法消失，计划会报 `AM345`。部署名称不同时可写 `[Intrinsic("GetQuote", Displace = true)]`。

这种替换独占方法，与同一方法上的其他替换或钩子冲突时会报 `AM184`。多个模组希望互相配合时优先选 `WrapMethod`。[可执行用例](../tests/Astra.Mixin.Tests/AdvancedMemberChecks.cs)覆盖子类分派、抛异常和模组隔离。

## 更新游戏后怎么排查

把运行命令中的 `run` 换成 `plan`，末尾加 `--out approved.json` 保存确认过的计划。升级后改用 `audit` 并加上 `--baseline approved.json`。重点对照 `Members`、`Interfaces`、`Constructors`。属性和事件有独立的 `UniqueProperty`、`UniqueEvent` 记录。访问器和后备字段单独列出，初始值记录在字段上。

| 看到的提示 | 先查哪里 |
|---|---|
| `AM181` 或 `ASA026` | 对照访问器名称和完整签名。每个接口槽只留一个匹配实现。 |
| `AM273` | 查看 `audit` 列出的原版成员和模组 ID。`UniqueConflict.Error` 要求保留原名，有冲突就整批停止。普通私有状态保留默认 `Isolate` 即可。想在名称空闲时沿用原名可以选 `Rename`。这两种方式都保持私有。 |
| `ASA046` / `AM341` | 核对属性或事件声明。别再给自动生成的后备字段或访问器加第二个角色。 |
| `ASA047` / `AM342` | 在普通类上使用按值传参的泛型辅助方法。超出范围的工具方法可以放到独立公开类里。 |
| `ASA048` / `AM343` | 检查私有辅助类是否只有一层，是否声明了接口、基类或类型参数。 |
| `ASA049` / `AM344` | 用宿主的继承关系核对方法签名和其他覆盖者。 |
| `ASA050` / `AM345` | 核对接口槽、原方法的名称，以及回退路径是否会再次调用自己。 |
| `AM176` / `AM193` | 先核对成员绑定或初始化顺序的变化，再决定是否接受新基线。 |

当前写计划格式 21，可读取格式 17 至 20。把旧版工具、原插件、原始游戏、已批准的计划一并保存，方便整体回退。旧加载器遇到新契约会报 `AM151`。打包后可运行 `dotnet run --project eng -c Release -- check-expressions`，便携包中加 `--bundle`。脚本从本地 NuGet 包重新编译示例，交换加载顺序并验证独立导出。

想试真实游戏，可对照 OpenRA 的[仓库扩容](../samples/OpenRA/Capacity/Mixin.cs)和[每位玩家的仓库峰值](../samples/OpenRA/CapacityLog/Mixin.cs)。游戏文件需要自行准备。
