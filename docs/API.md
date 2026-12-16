# Astra Mixin 1.7.0-preview.1 · API 手册

[方法签名支持表](Signatures.zh-CN.md) · [English author guide](AuthorGuide.md) · [中文入门](Tutorial.zh-CN.md) · [English tutorial](Tutorial.md)

[返回快速开始](../README.md) · [诊断与测试](Engineering.md) · [公开签名](PublicAPI.md) · [JSON 格式与版本约定](Compatibility.md)

## 按表达式修改值

用 `[ModifyExpressionValue("Quote")]` 和 `[Expression("price * units")]` 选择小计。处理器先接收当前值，可再接收全部外层参数。使用 `targets --expressions` 浏览游戏中可证明的表达式。详见[语法、比较分支与候选消歧](Expressions.zh-CN.md)。

同一方法里有两处相同乘法时，`[Expression("@(price * units) + fee")]` 只修改加上配送费的那一处乘积。`?` 占一个操作数或成员名称。使用 `Definition` 绑定参数、局部槽、类型或指定签名的成员。启用映射时，带 `Type` 的字段和方法定义按映射解析。模式里的普通成员名仍使用部署名称。

需要改输入或选择是否执行原操作时，用 `[WrapOperation("Quote")]` 搭配 `Expression`，最后接收强类型 `Func` 或 `Action`。不同程序集共享表达式修改点时，`AM188` 列出参与方。`--strict-expressions` 和 `WeaveRequest.StrictExpressions` 可以阻止这类组合，与 `--strict-returns` 分开设置。

## 按固定字符串选择调用

`Inject`、`AlsoAt` 的 Invoke 和 InvokeAssign，以及 `ModifyArg`、`ModifyArgs`、`ModifyExpressionValue`、`WrapOperation`、`Redirect` 的普通方法调用都支持 `StringArg`。参见[礼箱示例](GameMods.md#按物品-id-修改数量)。

省略 `StringArg` 时保持原行为。空字符串是合法值，显式 null 无效。未指定 `StringArgIndex` 或其值为 −1 时只匹配含一个 string 形参的重载。显式下标从 0 开始，不含实例。对每条调用先匹配签名，再从调用的求值栈按参数位置回溯，所有路径都必须提供相同的 `ldstr`。不执行游戏，不推测局部变量、字段或其他方法在运行时的返回值。

字符串条件作用于各自切片内的原始调用，在 `AtOrdinal`、去重、自定义 Point、计数和全局 `Ordinal` 之前生效。其他 Mod 在运行时改写实参不会重新选择注入位置。条件摘要写入 `Selections[].PointSpec`，更改条件后要复核保存的计划。

## 离线契约查询

用 `dotnet cli/Astra.Mixin.Cli.dll --version --json` 查询工具版本、契约程序集版本、运行时、RID、进程架构和计划格式。原有的 `--version` 只返回包版本。下面的 `schema` 命令无需加载宿主、插件或联网。省略 `--out` 时写到标准输出，指定路径时只创建新文件。

```sh
dotnet cli/Astra.Mixin.Cli.dll schema profile --out profile.schema.json
dotnet cli/Astra.Mixin.Cli.dll schema manifest --out manifest.schema.json
dotnet cli/Astra.Mixin.Cli.dll schema plan
```

另有 `mapping`、`refmap`、`resolve` 和 `audit`。见[各文件用途与编辑器配置](Compatibility.md#给编辑器加上配置提示)。使用 `PlanSnapshot.Parse` 读取计划时，`Point`、`Shift`、`Side` 等枚举值只能填写一个名称。结构错误通过 `AM160` 报告。

## 一次调用如何经过插件

```text
进入目标方法 → WrapMethod 从外到内
  ├─ 直接返回 → 结果交给上一层
  └─ 逐层调用 next → Head 回调按序运行，可用 ref 修改形参
       ├─ 取消 → 将指定值交给包装器
       └─ 继续 → 记录传递给 Return 和 Tail 回调的参数快照
            └─ 执行原方法及内部操作，含对象创建、数组和字段读写
                 ├─ 未处理的异常 → 沿包装链向外传播
                 └─ 正常返回 → 执行该出口的 Return、Tail 回调和结果变换
                      └─ 最终值 → WrapMethod 从内到外 → 调用者
```

每个 Mod DLL 至少包含一个带 `[Mixin(typeof(Target))]` 或 `[OptionalMixin("Assembly", "Namespace.Target")]` 的公开顶层非泛型类。普通处理器使用公开静态方法。[成员合并](#成员合并)模式还允许部分实例处理器。处理器都须是非泛型同步方法，支持普通托管调用和固定参数列表。每个处理器只放一个补丁特性。每个插件可以有多个 Mixin 类，一次调用处理一个入口程序集和它静态引用的本地托管库。插件可以同时指向这些库中的多个类型。

### 定位、排序与取消

- `Id` 唯一标识一个 Mixin 类，默认是程序集名和类型全名。相同 ID 将阻止整批加载。
- `Priority` 大的先执行，随后 `Order` 小的先执行。两项均相同时，配置模式再比较插件加载顺序。最后依次比较 Mixin ID 与处理器完整签名，采用序号比较。默认优先级和顺序均为 0。入口与返回各自排序，返回次序不会反转。
- 目标按宿主中的声明类型和方法名查找，不自动遍历基类。`ParameterTypes` 省略时要求同名且泛型参数个数匹配的候选唯一，显式空数组选择零参数重载。`nameof` 只提供名称。
- `Inject` 的入口和返回处理器以回调参数结尾。无返回值时使用 `CallbackInfo` 或 `CallbackRef`，有返回值时使用 `CallbackInfo<T>` 或 `CallbackRef<T>`，其中 `T` 必须精确匹配。前面可按声明顺序带上全部目标参数，也可全部省略。普通返回回调还可在目标参数和回调信息之间放入 [局部变量捕获](#局部变量捕获)。启用 `CaptureInstance = true` 后，单目标的第一项必须是实例所属类型。[多目标类](#多目标类)还可共用普通基类或接口。静态目标不适用。
- 普通目标参数按值传递。入口回调可选择性使用 `ref` 修改副本所在的形参槽。后续入口回调可见新值。返回回调读到入口链结束时的浅快照。引用对象本身不会深拷贝。
- 回调对象只属于当前调用中的当前处理器。没有声明 `Cancellable = true` 时，`Cancel()` 或 `CancelWith(value)` 会抛出 `InvalidOperationException`。入口给 `ReturnValue` 赋值等同取消并设置结果。非空返回方法在入口只调用 `Cancel()` 会得到 `default(T)`，建议总是用 `CancelWith` 明确结果。
- 回调的 `Id` 默认取实际绑定的方法名，包含 `AlsoTarget` 选择的方法。可用 `[Inject("Quote", At.Tail, Id = "checkout")]` 指定稳定标识。显式值不可为 `null`、全空白或含控制字符。`Point` 表示 `At.Head`、`At.Return` 或 `At.Tail`。这些信息只存在于回调处理器中。
- 正常返回阶段写入 `ReturnValue` 默认把值传给下一个处理器。`Cancel()` 保留当前值并中止余下处理器，`CancelWith(value)` 同时替换结果。处理器自身抛出的异常会向调用方传播。
- 在带返回值的 `At.Return` 或 `At.Tail` 回调上同时启用 `Cancellable = true, CancelOnSet = true`，给 `ReturnValue` 赋值就会取消后续处理。只读不写会继续执行。当前处理器里的后续 C# 语句仍会运行。`CallbackInfo<T>` 和 `CallbackRef<T>` 行为一致。`Head` 保留原本的赋值取消规则。可取消的 `At.Invoke` 可声明 `Id`，给返回值赋值即取消，不再指定 `CancelOnSet`。其他指令观察器不接收这两项。
- `Hooks[].CallbackId` 和 `CancelOnSet` 也会出现在审计结果的 `Sites[].Chain` 中。`ModifyReturnValue` 直接变换值，无回调身份。

```csharp
[Mixin(typeof(Checkout), Id = "shop.validation", Priority = 200)]
public static class Validation
{
    [Inject(nameof(Checkout.Quote), At.Head, Cancellable = true,
        ParameterTypes = new[] { typeof(int) })]
    public static void Before(ref int quantity, CallbackInfo<decimal> info)
    {
        if (quantity < 1) info.CancelWith(0m);
        else quantity = Math.Min(quantity, 10);
    }

    [Inject(nameof(Checkout.Quote), At.Return, CaptureInstance = true, Order = 10)]
    public static void After(Checkout self, int quantity, CallbackInfo<decimal> info)
    {
        if (quantity >= 5 && self.Calls == 1) info.ReturnValue -= 1m;
    }

    [ModifyReturnValue(nameof(Checkout.Quote), Order = 20)]
    public static decimal Cap(decimal amount) => Math.Min(amount, 99m);
}
```

`ModifyReturnValue` 的第一个参数是当前结果。可以保留 `T F(T current)`，或在它后面按声明顺序传入全部目标参数，类型必须精确匹配，均按值传递。后者读取 Head 链结束后的参数浅快照，宿主方法体重新赋值不会覆盖它。仅适用于非 void 的正常返回，和 `At.Return` 使用同一顺序，没有回调对象和取消语义。合并进宿主的实例处理器可以使用隐式的 `this`。

例如 [OpenRA 半价示例](../samples/OpenRA/PowerPlant/Mixin.cs) 使用 `int Discount(int price, ActorInfo unit)`，只在 `unit.Name == "powr"` 时减半。第一个参数包含之前的 Mod 对价格的修改。

### 同一次调用内共享值

下面在进方法时记住基价，返回时在已有结果上设置下限。每次调用都会得到独立且已清零的局部槽。递归、并发和异常退出不需要字典或手动清理。

```csharp
[Inject("Quote", At.Head)]
public static void Enter(int price, [Share("floor")] ref int floor, CallbackRef<int> callback)
    => floor = price / 2;

[ModifyReturnValue("Quote")]
public static int Limit(int current, [Share("floor")] ref int floor)
    => Math.Max(current, floor);
```

- `Share` 适用于普通方法的 `Inject` 和 `ModifyReturnValue`。参数顺序为普通输入、局部捕获、一组连续的 `[Share("id")] ref T`、可选的末尾回调。不要标成 `in` 或 `out`。
- 默认键是目标方法、Mixin ID 和槽名。两个 Mod 如果明确要合作，可约定同一 `Namespace`，例如 `[Share("floor", Namespace = "market.rules")]`。显式命名空间与默认空间分开，值类型必须完全相同。标识首尾不能有空格。
- 某路径没有执行写入处理器时，初始值为 `default(T)`。不要依赖一定会执行返回回调。`AM217` 检查声明，`AM218` 列出同一共享槽的类型冲突和参与者。计划与审计中的 `Shares` 只记录声明。

## 高频回调

在 `Inject` 的 `At.Head`、`At.Return` 和 `At.Tail` 上可以用 `CallbackRef` 系列。它提供和 `CallbackInfo` 相同的取消与返回值操作，生命周期限制在当前同步处理器内。处理器可以把它传给同步辅助函数。

| 需求 | 推荐签名或特性 |
|---|---|
| 只做正常返回值的 `T → T` 计算 | `ModifyReturnValue` |
| 同步读写结果、查看参数、按条件取消 | `CallbackRef<T>`，无返回值时使用 `CallbackRef` |
| 需要将回调对象传给接受 `CallbackInfo<T>` 的现有代码，或留存这次回调对象 | `CallbackInfo<T>` 或 `CallbackInfo` |

下面两个处理器选中 [Pulse 仪表](../samples/Pulse/App/Program.cs) 的 `Record(int channel, int ticks)`。第一个处理器过滤异常读数，第二个按通道对累计值计价。

```csharp
using System;
using Astra.Mixin;
using Pulse;

[Mixin(typeof(Meter), Id = "example.meter")]
public static class Rules
{
    [Inject(nameof(Meter.Record), At.Head, Cancellable = true)]
    public static void Validate(int channel, ref int ticks, CallbackRef<int> callback)
    {
        if (ticks < 0) callback.CancelWith(-1);
        else ticks = Math.Min(10, ticks);
    }

    [Inject(nameof(Meter.Record), At.Return)]
    public static void Quote(int channel, int ticks, CallbackRef<int> callback)
        => callback.ReturnValue = checked(callback.ReturnValue * (channel == 0 ? 2 : 3));
}
```

- 回调参数放在最后，按值传入。不要给它加 `ref`、`in` 或 `out`。目标形参只有在入口改写时才用 `ref`，共享值与可写槽位另计。给错误的回调类型会收到 `ASA002` 或 `AM125`。
- `CallbackRef<T>` 是 `readonly ref struct`。复制后的值仍引用当前调用中的结果槽与取消标志。可以在同步函数内复制，不能装箱、存入普通对象字段、捕获到闭包中或跨 `await` 保存。请使用框架传入的实例。
- `Cancellable` 表示能否取消，`IsCancelled` 表示当前处理器是否已经取消。入口的 `ReturnValue` 初始为 `default(T)`，赋值同时取消。返回阶段赋值默认只更新结果，启用 `CancelOnSet` 时同时取消。两阶段均可在启用取消后调用 `Cancel()` 或 `CancelWith(value)`。无权限时调用会抛出 `InvalidOperationException`。
- 同一方法允许混用两种回调和 `ModifyReturnValue`。`CallbackRef` 仍支持实例、形参快照与普通方法返回时的 `LocalCapture`。取消不会跳过已经进入的 `WrapMethod` 外层。
- 只有回调载体避免了堆分配。处理器内创建字符串、数组或其他对象仍按普通 C# 规则分配。见 [测量方法和原始数据](Release-v0.9.1.md#性能实测)。

## 规划环境与配置插件

Astra 在加载宿主前确定要织入的目标。每次 `Weave` 或 `Audit` 都创建独立的规划会话。下面四个输入有不同用途。

| 需求 | CLI | C# 或配置入口 | 生效范围 |
|---|---|---|---|
| 区分客户端与服务端 | `--side client`、`--side server` | `MixinEnvironment.Side` 与 `MixinAttribute.Side` | 过滤 Mixin 的每个目标 |
| 游戏按文件名加载类库 | `--module Rules.dll`，生成工程用 `new --dynamic --entry App.dll --game Rules.dll` | [CLI 用法](GameMods.md#游戏按文件名加载玩法-dll) | 显式扩展宿主依赖图，`run` 在 .NET 11 子进程使用临时副本 |
| 为策略打开可选行为 | 重复 `--flag kiosk` 等 | `MixinEnvironment.Flags`、`HasFlag` | 配置插件、服务和自定义注入点可读取 |
| 指定插件、依赖与功能 | `--profile profile.json` | `WeaveRequest.ProfilePath`、`MixinContext.ProfileFeatures` | 先按[清单](#插件配置与清单)解析可用插件及 Mixin |
| 使用部署名称 | `--environment ship`、`--refmap FILE` | `MappingEnvironment`、`RefmapPaths` | 使用[名称映射](#名称映射与-refmap)解析实际成员 |

### 宿主端的匹配规则

| `[Mixin]` 声明 | 未指定宿主端或 `--side any` | `--side client` | `--side server` |
|---|---|---|---|
| 省略 `Side` 或 `MixinSide.Any` | 选中 | 选中 | 选中 |
| `MixinSide.Client` | 跳过 | 选中 | 跳过 |
| `MixinSide.Server` | 跳过 | 跳过 | 选中 |

此表只描述宿主端筛选。清单禁用的声明不会提交给配置插件。即使所有目标都被跳过，计划仍会保留已解析的 Mod 输入及跳过理由。筛选不等于移除 DLL 或阻止其他代码直接调用该 DLL。依赖解析、清单一致性、名称映射和声明身份检查仍会执行，不能用宿主端选择绕过这些检查。

### 在自己的引导程序中注册

以下示例使用 `Astra.Mixin.Weaver` 和[售票策略程序集](../samples/Beacon/Policy/Policy.cs)。通过 NuGet 引用契约包即可独立编写策略和服务，无需引用宿主或 Mono.Cecil。

```csharp
using Astra.Mixin;
using Astra.Mixin.Weaver;
using Beacon;

var request = new WeaveRequest("Beacon.App.dll", ["Beacon.Rules.dll"], [])
{
    Environment = new MixinEnvironment(MixinSide.Client, ["kiosk", "evening"]),
    ConfigPlugins = [static () => new Maintenance()],
    Services = [static () => new DisplayService()]
};

var result = MixinWeaver.Weave(request);
Console.WriteLine(result.Snapshot().ToJson());
```

`Environment` 默认是中性环境。标记使用[插件 ID 规则](#配置文件)，区分大小写，不能重复。构造时复制并按序号排序。不读取系统环境变量。标记不能改写清单的 `features`。它们会写入公开计划和报告，不要传入密钥。

`ConfigPlugins` 与 `Services` 都接收工厂。每次调用都应返回新对象。同一个请求可以并发复用，调用方须保证传入的集合及工厂捕获的数据在使用期间稳定。配置、注入点与宿主执行共用同一份选择结果。需要在运行前检查基线时，可先用 `result.Snapshot().CompareTo(baseline)`，通过后把同一个 `result` 交给 `new MixinRuntime(result)`，避免再次执行规划代码。也可以用 `MixinRuntime.Load(request)` 一次性规划并加载。`runtime.Environment` 暴露已选宿主端和标记的只读副本。

### 服务与配置插件的生命周期

1. 框架读取输入与清单，解析实际部署名称。`MixinContext` 提供环境、宿主名称、版本、原始 SHA-256、有效映射环境、按顺序排列的 Mod 程序集名和已启用的清单功能。上下文不包含可写的 Cecil 对象。
2. 框架按顺序构造显式配置插件，然后逐个构造服务并调用 `IMixinService.Configure`。服务使用 `registry.Add(plugin)` 和 `registry.Add(point)` 注册本次请求的对象。注册表仅限本次同步调用所在的线程使用，不能保存到以后再写入。
3. 注册完成后，配置插件依次收到 `OnLoad(context)`。先执行显式插件，再按服务和注册顺序执行服务提供的插件。`--config-plugin` 与 `--service` 在命令行中交错出现也遵守这一顺序。
4. 对每个通过宿主端检查的候选，框架调用 `ShouldApplyMixin(context, candidate)`。`candidate` 包含 Mod 程序集名、Mixin ID、模板类型名、目标程序集和映射后的目标类名。返回 `MixinVote.Allow("原因")` 或 `MixinVote.Skip("原因")`。原因必须是非空、无控制字符的单行公开文本。第一次跳过即停止处理该候选，其他目标继续独立判断。
5. 仅选中项进入实际方法匹配、组计数、成员合并与冲突检查。全部校验通过后，`OnPlanReady(context, selected)` 收到按顺序排列的选中候选，只读列表也可能为空。这里的选中表示进入规划，允许缺席的方法仍可能命中零次。抛出异常会拒绝整批输出。
6. 框架按登记的逆序释放实现 `IDisposable` 的工厂产物与服务注册对象。释放在改写 IL 前完成。直接传入 `WeaveRequest.InjectionPoints` 的实例由调用方管理，复用时自行保证线程安全。

```csharp
public sealed class KioskPolicy : IMixinConfigPlugin
{
    public string Id => "display.kiosk";
    public string Revision => "1";

    public MixinVote ShouldApplyMixin(MixinContext context, MixinCandidate candidate) =>
        candidate.Id == "beacon.display" && candidate.TargetType == "Beacon.Kiosk"
            && !context.Environment.HasFlag("kiosk")
            ? MixinVote.Skip("Kiosk rollout is closed")
            : MixinVote.Allow("Enabled for this display");
}

public sealed class KioskService : IMixinService
{
    public string Id => "display.service";

    public void Configure(MixinContext context, IMixinRegistry registry)
    {
        registry.Add(new KioskPolicy());
        registry.Add(new Beacon.TicketLine());
    }
}
```

`OnLoad` 与 `OnPlanReady` 为可选回调。服务、配置插件、注入点分别使用自己的 ID 空间，每类内部不允许重复。`Revision` 默认是 `"1"`，依赖的外部配置改变时请显式更新。`InjectionPointContext.Environment` 可读取当前宿主端和标记。

### 环境审计与扩展的信任边界

`plan`、`audit`、`run`、`weave` 均支持 `--service DLL::完整类型名` 和 `--config-plugin DLL::完整类型名`。两者可重复，CLI 要求公开、非抽象、非泛型且具有公开无参构造器的实现。`resolve` 只解析静态清单，不运行这些扩展。

**显式注册的扩展会在规划和审计时执行，拥有当前进程的权限。** 只使用受信任的本地 DLL，不要把机密写到标记、投票理由、版本或错误消息中。避免写标准输出以免破坏 JSON。请求隔离涵盖框架管理的环境与注册表，无法阻止扩展自行使用全局可变状态、网络或文件。扩展没有被业务代码引用时，导出的宿主不需要加载它。

`Environment` 记录 `Side`、`Flags`、`Services`、`ConfigPlugins`、`ServicePoints` 和 `Decisions`。每个扩展都有来源类型、模块 MVID 和版本。`Decisions[].Votes` 按实际执行顺序记录投票。宿主端不匹配时 `Apply=false` 且没有投票。清单层跳过的原因在 `Profile` 中。原有 `MixinTargets` 只列选中项。单独更改标记或扩展身份会触发 `AM326`，更改目标判断、理由或投票顺序会触发 `AM327`。两者均需复核。

详见[售票示例与命令](Release-v0.17.0.md)、[接口对照](MixinParity.md#环境与扩展的语义差异)和[专项测试](../tests/Astra.Mixin.Tests/EnvironmentChecks.cs)。

## 注入组与多目标

### 为游戏升级准备备用签名

当游戏升级改变了方法签名，同时只存在一个 `Quote` 时，两个版本可以共用一份插件。

```csharp
[ModifyReturnValue("Quote")]
public static int Discount(int price, int count) => count >= 10 ? price / 2 : price;

[Surrogate]
public static long Discount(long price, string product) => product == "apple" ? price / 2 : price;
```

`Surrogate` 标在同类的同名重载上，静态性相同。每个名字只能有一个主声明。仅支持普通方法的 `Inject` 入口、正常返回、尾返回以及 `ModifyReturnValue`。切片、组、目标与执行顺序都写在主声明上。对每个目标独立选择，优先使用主签名。参数、结果或显式槽布局不匹配时，恰好一个兼容备用签名才能生效。一个都没有或存在歧义会得到 `AM219`。

这不会替你选择游戏方法的重载。有多个同名目标仍需指定 `ParameterTypes`。缺失符号、未确定赋值、切片越界与命中数错误仍会阻止绑定。若使用了备选，`Selections[].PrimaryHandler` 指向声明，`Handler` 指向实际处理器。基线会记录切换。适用于方法名也变了的情形则用不同的可选处理器和注入组。

### 编译期诊断与快速修复

NuGet 契约包包含分析器、生成器与 Roslyn 代码修复组件。引用 `Astra.Mixin` 即可获得这三项工具。使用源码工程引用时请参考 [Workshop.Rules.csproj](../samples/Workshop/Rules/Workshop.Rules.csproj)。宿主和插件运行时无须部署这些编译组件。

| 情况 | 编译时行为 | 织入时复核 |
|---|---|---|
| 没有找到必需方法，或 `ParameterTypes` 过滤后没有候选 | `ASA034` 会指向相应选择器。主动声明 `Require = 0` 的缺失目标允许跳过 | `AM120` |
| 多个匹配方法 | `ASA003` 列出候选签名。能从单一处理器确定唯一兼容重载时，可填入 `ParameterTypes` | `AM120` |
| 回调参数写错或遗漏 | `ASA002` 提示实际目标所需类型。支持保留 `CallbackInfo` 或 `CallbackRef` 家族，补参数时会避开同名标识符 | `AM125` |
| 类型实参与方法约束冲突 | `ASA035` 检查 `class`、`struct`、`new()`、基类与接口。闭合目标使用不支持的成员操作时报告 `ASA036` | `AM332`、`AM333` |
| `ModifyArg` 或普通调用 `Redirect` 形状不符 | `ASA037`、`ASA038` 核对接收者、实参、参数索引和结果。候选有多个时，只要有可行签名就留待实际 IL 选择 | `AM130`、`AM131`、`AM133` |
| 不支持的目标签名、直接声明的成员不匹配 | `ASA039` 检查方法体与形参，`ASA040` 检查直接声明的 `Shadow` 和 `Overwrite` | `AM121`、`AM171`、`AM183` |
| 条件、接收者与共享槽 | `ASA041`、`ASA042` 检查操作签名。`ASA043` 检查共享参数。显式共享和可写捕获遗漏 `ref` 时可用编辑器修复 | `AM215`–`AM218` |
| 主签名与备选不匹配 | `ASA044` 检查同名声明和可见的签名。局部布局由实际游戏 IL 决定 | `AM219` |
| 桥接目标不匹配 | `ASG006` 检查字段，`ASG007` 检查方法和构造器，`ASG008` 检查推导歧义 | `AM313` |
| 契约包和 Mod 框架不兼容 | `ASB001` 提示把 Mod 工程目标设为 `net11.0`，用 .NET 11 SDK 编译 | 在编译前停止 |

只有编辑器支持并加载 Roslyn 代码修复提供程序时，才会显示快速操作。`dotnet build` 只报告错误。自动修复限于能确定修改内容的简单签名。多个可行重载、共享处理器、引用参数或包含预处理指令等情况可能只给出诊断。请核对修改后的源码，再用 `plan` 或 `audit` 复核部署程序集。

工程引用可能只带引用程序集，其中缺少的私有成员不能作为“宿主没有这个方法”的证据。编译期对这类缺失推迟判断。插件配置、名称映射、跨基类查找、实际调用指令、局部槽位、命中数、插件间冲突均以最终织入检查为准。

```sh
dotnet cli/Astra.Mixin.Cli.dll explain ASA002
dotnet cli/Astra.Mixin.Cli.dll explain AM120 --json
dotnet cli/Astra.Mixin.Cli.dll explain --json
dotnet cli/Astra.Mixin.Cli.dll explain AM134
dotnet cli/Astra.Mixin.Cli.dll explain AM120 --weaver
dotnet cli/Astra.Mixin.Cli.dll explain --weaver --json
```

诊断编号不区分大小写。默认的 `explain --json` 列出 59 个构建期条目，其中分析器 50 个、生成器 8 个、MSBuild 1 个。`explain AM120` 反查关联的 `ASA003` 和 `ASA034`。像 `AM134` 这样没有编译期关联的编号会直接显示织入建议。要稳定地按 AM 编号取值，请加 `--weaver`，省略编号可列出全部 150 个 AM 条目。未知编号返回 1。

JSON 始终为数组，每项包含 `Code`、`WeaverCodes`、`Advice` 和可空的 `EditorFix`。直接查询 AM 条目时，`WeaverCodes` 为空数组，`EditorFix` 为 `null`。查询完全离线，实际结果仍需用目标程序集验证。

CLI 支持 `--version`、`help 命令名` 和 `命令名 --help`。请把宿主参数放在 `run Host.dll --` 后面。选项值以短横线开头的相对路径请加 `./`，例如 `--out ./--demo`。单值选项和 `--json` 只传一次。帮助中标为 `Repeatable` 的选项可以重复使用。用法错误返回 1，说明写到标准错误流。

[Workshop 修复示例](Release-v0.19.0.md) · [全部诊断](Engineering.md#错误定位)

### 闭合泛型

类、方法和方法内部的调用各有自己的类型实参。规则按 CLR 类型精确匹配。传参时，`string` 值可以赋给 `object` 形参，`Tag<object>` 和 `Tag<string>` 依然是不同的选择。

| 选择什么 | 写法 | 缺省行为 |
|---|---|---|
| 泛型类 | `[Mixin(typeof(Box<int>))]` | 每个目标都须显式提供，拒绝 `typeof(Box<>)` |
| 目标方法 | `GenericArguments = new[] { typeof(string) }` | 选择普通方法，只有泛型定义可选时报告 `AM121` |
| 目标重载 | `ParameterTypes = new[] { typeof(string) }` | 在同一泛型参数个数下要求唯一 |
| 被调用方法 | `CallGenericArguments = new[] { typeof(int) }` | 内置的具名调用选择器只选普通方法 |
| 被调用重载 | `CallParameterTypes = new[] { typeof(int) }` | 在匹配的声明类型和方法实参上按命中数筛选 |

`GenericArguments` 与 `CallGenericArguments` 必须是非空类型数组。`ParameterTypes` 和 `CallParameterTypes` 填入类型替换后的普通形参类型，允许空数组。`AlsoTarget` 独立指定目标方法实参，`AlsoAt` 独立指定方法内的被调实参。切片边界目前只提供普通方法选择器。

```csharp
using Astra.Mixin;
using Inventory;

[Mixin(typeof(Box<int>))]
public static class Labels
{
    [ModifyReturnValue(nameof(Box<int>.Tag),
        GenericArguments = new[] { typeof(string) },
        ParameterTypes = new[] { typeof(string) })]
    public static string Mark(string text) => text + "!";
}

[Mixin(typeof(Packing))]
public static class Packaging
{
    [ModifyArg(nameof(Packing.Units), typeof(Packing), "Keep", 0,
        CallGenericArguments = new[] { typeof(int) },
        CallParameterTypes = new[] { typeof(int) })]
    public static int AddOne(int count) => count + 1;
}
```

- 处理器仍是非泛型方法。`CaptureInstance` 使用闭合后的接收者。类型替换涵盖类参数、方法参数、嵌套泛型、向量和可空值。目标类型须是引用类。类型参数允许普通值类型。
- 方法体内支持对闭合调用使用 `Inject` 的 `At.Invoke` 与 `At.InvokeAssign`、`ModifyArg`、`ModifyArgs`、`ModifyExpressionValue` 和 `Redirect`。普通目标上还可以用 `WrapOperation` 包装闭合调用。读取字段时按闭合后的字段类型检查处理器，字段访问仍受原有只读与前缀限制。
- 在闭合目标类内，`Shadow` 可以绑定当前声明的字段及普通方法，按替换后的类型精确匹配。允许私有 `Unique` 辅助方法。暂不为特定实参添加字段、混入接口、覆盖方法、跨基类寻找影子或织入构造器。泛型方法本身不能声明为影子。`Accessor`、`Invoker` 与 Refmap 沿用各自的适用范围。
- 闭合目标不支持 `WrapMethod` 和 `WrapOperation`。带引用的目标形参或返回值、指针、函数指针、`ref struct` 实参、`allows ref struct`、开放泛型、异步及迭代器状态机入口仍在范围外。`Inject` 入口可继续用 `ref` 修改按值传入的形参。
- 约束检查覆盖 CLR 的引用类型、非可空值类型、公开无参构造函数、基类与精确接口。复杂变体转换、数组到泛型接口的隐式转换及编译器专有约束没有完整建模。无法确认的约束可能返回 `AM332`。
- 选中的组合共用一个私有辅助方法，原方法入口依次比较实际类型。每次执行会多出类型判断，部分值类型转换涉及装箱与拆箱。热点方法应单独测量。未选中实例化保留原方法体的行为。
- `plan --json` 在 `Hooks[].GenericBinding` 中列出原定义、类实参、方法实参与辅助方法名。仅对普通宿主里的泛型调用做变换时，该项为 `null`，可在 `Members` 里查看闭合后的调用签名。`audit` 在对应位置的处理器链中列出绑定。基线有变化时请复核 `AM335`。

[装箱示例](Release-v0.18.0.md) · [完整规则](../samples/Generic/Rules/Rules.cs) · [专项测试](../tests/Astra.Mixin.Tests/GenericChecks.cs)

### 多目标类

```csharp
[Mixin(typeof(North), typeof(South), Id = "twin.offer")]
public static class Offer
{
    [Group("quote", Min = 1, Max = 1)]
    [Inject("Quote", At.Return, Id = "voucher", Require = 0,
        CaptureInstance = true, Cancellable = true, CancelOnSet = true)]
    public static void Apply(IShop shop, CallbackRef<int> result)
    {
        if (shop.HasVoucher) result.ReturnValue -= 2;
    }
}
```

- 一个 `[Mixin]` 至少声明一个目标。`Target` 是首项，`Targets` 按声明顺序列出所有类型。规划时按程序集名和类型全名排序。同一类不能重复，目标必须是宿主或其静态依赖中的普通类或闭合泛型类。`Require = 0` 允许缺少方法，不能跳过缺失的目标类。
- 一个 Mixin ID 控制整份声明。配置清单只列一次。每个目标都独立解析补丁、`AlsoTarget`、`Shadow`、`Unique`、接口和覆盖方法。Refmap 可以为同一开发名提供不同的运行时成员名。
- 静态 `Inject` 处理器捕获实例时，多个目标可以使用共同的非泛型接口、基类或 `object`。仍要逐类检查可赋值性。目标参数与回调结果须精确匹配。实例合并处理器直接使用各自的 `this`。`WrapMethod` 仍要求精确的声明类型。
- `Group` 限制逐类检查。例中的北店和南店都必须恰好命中一次。任意一方失效都会阻止整批导出。详见 [Twin 示例](Release-v0.16.1.md)。
- `MixinTargets` 列出每个目标的 `Mod`、`Id`、`MixinType`、`TargetAssembly` 和 `TargetType`。`Groups` 也带有目标程序集和类名。与基线对照时，同一 Mixin 的目标集合发生变化产生 `AM312`。

### 在两个候选中要求恰好一个生效

假设宿主将无参 `Tick()` 改名为 `Update()`，两个版本要执行不同逻辑。将两个独立的处理器放进同一组，每个方法都允许缺席。宿主保留任何一个方法都能启动。若两个方法同时存在或全部缺席，则返回 `AM196`。

```csharp
using System;
using Astra.Mixin;

[Mixin(typeof(Scheduler), Id = "jobs.observer")]
public static class SchedulerHooks
{
    [Group("update", Min = 1, Max = 1)]
    [Inject("Tick", At.Head, ParameterTypes = new Type[0], Require = 0)]
    public static void TickStarted(CallbackInfo ci) => Console.WriteLine("Tick");

    [Group("update", Min = 1, Max = 1)]
    [Inject("Update", At.Head, ParameterTypes = new Type[0], Require = 0)]
    public static void UpdateStarted(CallbackInfo ci) => Console.WriteLine("Update");
}
```

- `Group` 在一个 Mixin 类内声明，每个目标类独立计数，按名称区分大小写。其他 Mixin 可以使用同名组。`Min` 默认 1，`Max` 默认 `int.MaxValue`。同组每次声明须使用相同上下限，且满足 `0 ≤ Min ≤ Max`。
- 每个成功绑定的**处理器与目标方法组合**计一次。一个方法内命中多条调用指令或多个 `ret`，对组只贡献一次。两个处理器命中同一方法则计两次。计数与程序运行时调用多少次无关。
- 处理器本身的条件优先检查。只有显式 `Require = 0` 才允许跳过。组检查不会自动降低成员的最低要求，也不会按优先级自动选出一个赢家。

### 多个目标复用一个处理器

每个处理器仍只写一个补丁特性。可重复使用 `[AlsoTarget]` 为它增加同一宿主类型上的目标。所有候选都会参与匹配。希望只生效一个时加上 `[Group]` 约束。

```csharp
[Group("price", Min = 1, Max = 1)]
[ModifyReturnValue("Quote", ParameterTypes = new[] { typeof(int) }, Require = 0)]
[AlsoTarget("Fare", ParameterTypes = new[] { typeof(int) })]
public static int Discount(int subtotal) => subtotal - 1;
```

主目标和每个附加目标各自声明 `ParameterTypes`，省略时要求该名称没有歧义，空数组表示只选无参重载。可以多次填写同一方法名来选中不同重载。重复声明同一选择器、或两个选择器实际指向同一方法，都会报 `AM199`。所有目标共享注入点、回调、优先级、`Order`、指令选择器、切片和数量约束。每个目标独立核对方法体和处理器签名。

`Require = 0` 允许缺少指定名称、没有该精确重载、正常返回点为零或选区内没有匹配指令。它不跳过缺少宿主类型、重载歧义、已匹配方法签名不符、无效局部槽、切片边界缺失、指令冲突等错误。静态构造器沿用自动创建规则。合并模板所有回调都跳过且没有接口或覆盖操作时，不写入该模板的字段、方法和初始化器。其他成员仍需通过声明检查。

### 约束原始候选数量

| 设置 | 规则 |
|---|---|
| `Require` | 每个目标的最低候选数，默认 1。设为 0 允许不命中。 |
| `Allow` | 最高候选数，包含上限。默认 −1 表示自动上限。指令级补丁默认为 `max(1, Require)`，入口与返回回调默认无上限。显式设置时需大于等于 `Require`。可用 `int.MaxValue` 放开上限。 |
| `Expect` | 希望见到的候选数，默认 −1 表示不提示。实际数量不同且硬性条件满足时，`audit` 产生 `Info / AM197`，`run` 和 `weave` 在标准错误流提示并继续。 |
| `AtOrdinal` | `Inject` 和 `AlsoAt` 分别从 0 选择自己范围内的第几次匹配。缺省或 −1 表示全部。适用于 Invoke、InvokeAssign、Field、NewObject、Constant 和 Jump。找不到该次时，这个选择器贡献 0 处，合并后的总数仍受 Require 和 Allow 限制。 |
| `Ordinal` | 用于指令级补丁和 `Inject` 的 `At.Return`。默认 −1 表示选中全部候选，非负整数从 0 开始。无候选且 `Require = 0` 时跳过。若已有候选但指定序号不存在，则报 `AM131`。 |

`At.Head` 计 1 处入口。`At.Return` 和 `ModifyReturnValue` 统计原方法中的正常 `ret` 指令。指令级补丁在切片内统计原始候选，检查上下限后才应用 `Ordinal`。匹配数量与实际注入数量可分别查看 `Candidates` 和 `Selected`。

```csharp
[ModifyArg(nameof(TicketDesk.Batch), typeof(TicketDesk), "Order", 0,
    Require = 2, Expect = 2, Allow = 3, Ordinal = 1)]
public static int OneFreeRide(int riders) => riders - 1;
```

这条规则要求有 2 到 3 处调用，仅修改第二处。出现第三处时，`Expect` 提醒作者复核。只有一处或出现第四处时，整批停止。若提供基线，新旧选择或方法体变化仍会触发升级复核。完整源码见 [Transit.Pass](../samples/Transit/Pass/Pass.cs)。

## 选择返回点和指令

### 返回点按原始 IL 编号

`At.Return` 选取范围内所有正常返回。设置 `Ordinal = 0` 只选第一条 `ret`。`At.Tail` 只选范围内最后一条 `ret`，不接受 `Ordinal`。如果方法只有抛出路径，可将 `Require` 设为 0。`Tail` 的候选数始终是 0 或 1。

```csharp
[Inject("Read", At.Return, Ordinal = 0)]
public static void First(CallbackInfo<int> info) => Console.WriteLine(info.ReturnValue);

[Inject("Read", At.Tail)]
public static void Last(CallbackRef<int> result)
{
    if (result.ReturnValue > 0) result.ReturnValue++;
}
```

这里两个处理器都能读写结果。若编译器只生成一条 `ret`，二者会在同一处按优先级和顺序执行。多个物理出口时，每条路径只经过适用于自己的处理器。`ModifyReturnValue` 仍然处理全部正常返回。入口取消和未捕获异常跳过所有正常返回处理器。构造器仍只支持不可取消的 `At.Return`。

普通方法上的 `Inject` 可以对 `Return`、`Tail` 使用 `[Slice]`，先选范围，再按范围内的 `ret` 编号。下面仅观察阈值 42 之前的最后一个正常出口。使用 `locals` 确认目标确实有独立的 `ret` 和字面量加载。

```csharp
[Slice(ToKind = At.Constant, ToConstant = 42, ToShift = Shift.Before)]
[Inject("Many", At.Tail)]
public static void Early(CallbackInfo<int> info) => Console.WriteLine(info.ReturnValue);
```

### 跳转与常量

指令观察器使用公开静态 `void` 方法。可接收宿主实例、全部或零个目标方法形参，以及按值捕获的局部变量。普通观察器不接收回调上下文。仅由 `At.Invoke` 组成的选择器可以显式声明 `Cancellable = true`，详见[果园巡回](GameMods.md#背包满了就提前返回)。

| 选择器 | 匹配和执行规则 |
|---|---|
| `At.Jump` | 短、长编码的条件或无条件分支。只支持 `Shift.Before`，无论是否跳转都会在判断前触发。排除 `switch`、`leave` 和异常转移。 |
| `Jump = JumpKind.Conditional` | 匹配所有条件跳转。`Unconditional` 只匹配 `br` 和 `br.s`。默认 `Any` 合并两者。 |
| 其他 `JumpKind` | `True`、`False`、`Equal`、`NotEqual`、`GreaterThan`、`GreaterThanOrEqual`、`LessThan`、`LessThanOrEqual`。同一比较家族包括 `.un` 变体，名称按 IL 操作码解释。 |
| `At.Constant` | 支持 `int`、`long`、`float`、`double`、`string` 和 `null` 的显式 IL 加载。省略 `Constant` 选全部支持的加载。`Constant = null` 只选 `ldnull`。 |
| `Shift.Before` 和 `Shift.After` | 常量加载前，或加载并完成 `ModifyConstant` 变换后。观察器不接收求值栈上的值。`ModifyConstant` 目前只变换 `int`。 |

```csharp
[Inject("Read", At.Jump, Jump = JumpKind.Conditional)]
public static void Check() => Console.WriteLine("check");

[Inject("Read", At.Constant, Constant = 7, Shift = Shift.After)]
public static void Threshold() => Console.WriteLine("threshold loaded");
```

编译器可以反转条件、折叠常量、将 `long` 小值编成先加载 `int` 再转换。匹配只看实际指令。整数兼容短编码，浮点按位匹配，可以区分正负零。字符串按序号比较，内置筛选条件和目标指纹只显示 SHA-256 摘要。显式传给自定义注入点的 `PointArgument` 仍会公开。

### 调用结果写入后观察

```csharp
[Inject(nameof(Sensor.Read), At.InvokeAssign, Owner = typeof(Sensor),
    Member = nameof(Sensor.Scale), CallParameterTypes = new[] { typeof(int) })]
public static void Record([LocalCapture(0)] int level) => Console.WriteLine(level);
```

1. 在原始切片内匹配返回类型非 `void` 的 `call` 或 `callvirt`，可按声明类型、方法名和参数类型筛选。自定义 `Point`、命中数和 `Ordinal` 都针对调用。
2. 默认只看紧邻的一条指令。如果是 `stloc` 或其短编码，在写入后触发。捕获同一槽位能读到 `ModifyVariable(Store)` 处理后的值。
3. 可用 `AssignmentWindow = 2, RequireStore = true` 选择 `call → conv.i8 → stloc`。窗口从调用后第一条指令起计，包含写入本身，最小为 1。只跟踪 `nop`、白名单中的数值转换、`castclass`、`isinst`、`box`、`unbox.any`。不穿过算术、分支、其他函数、异常边界或切片边缘。出现其他控制流入口或越过边界会报 `AM261`。
4. 未找到可证明的写入时，默认在调用完成后触发，包括结果继续参与表达式或被 `pop` 丢弃的情况。`RequireStore = true` 会改为报 `AM261`。所有捕获仍须证明已赋值。

`InvokeAssign` 固定在操作后执行，省略 `Shift` 即可。普通 `At.Invoke, Shift = Shift.After` 发生在紧邻的写入之前。`Hooks[].Offsets` 列出实际锚点，`Assignments` 按同序列出 `CallOffset`、可空 `LocalIndex` 及有中间步骤时的 `Through`。无局部写入时，调用偏移和锚点相同。

### 一个处理器选择多个位置

```csharp
[Inject(nameof(Sensor.Read), At.Invoke, Owner = typeof(Sensor),
    Member = nameof(Sensor.Scale), Require = 2)]
[AlsoAt(At.Constant, Constant = 7)]
public static void Trace() => Console.Write("·");
```

`[AlsoAt]` 在同一方法中增加选择器，`[AlsoTarget]` 增加目标方法。两者可同时使用。每个方法依次执行[各自的切片过滤](#命名切片)、按选择器应用 `AtOrdinal`、各条件取并集、按原始 IL 偏移去重、自定义 `Point` 过滤、数量检查、`Ordinal` 选择。相同位置只执行一次。组内仍按处理器和目标方法的绑定计数。

- `Invoke`、`Field`、`NewObject`、`Jump`、`Constant` 可以组合。所有位置共用主属性的 `Shift`，组合包含 `Jump` 时只能在操作前触发。
- 多个 `InvokeAssign` 可互相组合。返回回调、入口、数组和 `At.Custom` 不参与 `[AlsoAt]`。需要自定义过滤时，在主属性上写 `Point`。
- 组合规则沿用指令级补丁的数量上限。要命中两处，显式设置 `Require = 2`，或按需要指定 `Allow`。`Selections[].PointSpec` 记录这些选择条件，声明变化但命中位置相同时也会触发 `AM198`。

见 [Signal 源码](../samples/Signal/Rules/SignalRules.cs) 和 [完整审计报告](Audit-v1.0.0-preview.1-Signal.html)。

## 指定方法内部的某条指令

下面使用独立的算术宿主展示调用点变换。原程序中 `Cost(2)` 返回 11。

```csharp
public static class Model
{
    public static int Scale(int value, int factor) => value * factor;
    public static int Cost(int n) => 1 + Scale(n, 5);
}
```

插件引用这个宿主程序集以及 `Astra.Mixin`。

```csharp
using Astra.Mixin;

[Mixin(typeof(Model), Id = "example.price")]
public static class PriceRules
{
    [ModifyConstant(nameof(Model.Cost), 5)]
    public static int ChangeFive(int value) => value + 1;

    [ModifyArg(nameof(Model.Cost), typeof(Model), nameof(Model.Scale), 1)]
    public static int DoubleFactor(int factor) => factor * 2;

    [Redirect(nameof(Model.Cost), typeof(Model), nameof(Model.Scale))]
    public static int Sum(int n, int factor) => n + factor;
}
```

启用后，5 变为 6，第二个实参变为 12，调用变为加法，最终 `1 + (2 + 12) = 15`。测试还会在此基础上加一个返回回调，结果为 18。

| 特性 | 匹配规则 | 处理器 |
|---|---|---|
| `ModifyConstant` | 精确匹配 `int`、`long`、`float`、`double` 或 `string` 的直接加载 | 类型与字面量相同的 `T F(T)` |
| `ModifyArg` | 匹配 `call`、`callvirt` 或创建对象的 `newobj`。实参索引从 0 开始 | 传入选定实参或全部实参，返回被替换实参的类型 |
| `ModifyArgs` | 普通调用或创建对象的全部显式实参，至少一项 | `void` 方法，按顺序传入每个实参的 `ref`，可追加局部变量 |
| `Redirect` | 替换调用、创建、字段或一维数组元素读写 | 保持输入顺序与结果类型。实例接收者放在最前面，写入处理器返回 `void` |
| `WrapOperation` | 包装调用、创建、字段、数组或选中的表达式操作，可嵌套 | 接收原操作的输入，最后一个参数为强类型 `Func` 或 `Action` |
| `WrapWithCondition` | 条件执行 `void` 调用或字段写入 | `bool` 返回值，按顺序接收实例接收者和完整输入。静态操作没有接收者 |
| `ModifyReceiver` | 替换 `callvirt` 或实例字段读写的接收者 | `T F(T receiver)`，也可在其后接收全部输入 |
| `ModifyExpressionValue` | 变换调用、对象创建的结果或字段读取值 | 显式成员选择器使用 `T F(T value)` |
| `ModifyExpressionValue` 配合 `Expression` | 修改原始算术、比较、字段、属性和调用组合的结果 | `T F(T value)`，可追加全部外层实参，比较结果用 `bool` |
| `ModifyArray` | 精确选择 `T[]` 的读取或写入 | `T F(T value)` 或 `T F(T[] array, int index, T value)`，可追加局部变量 |
| `ModifyVariable` | 按原始槽位、PDB 名称、类型及同类型序号选择读取或写入 | 精确的 `T F(T value)` |

`ParameterTypes` 选择外部方法的重载，`CallParameterTypes` 选择内部被调用方法的重载。二者均可指定空数组。支持普通静态、类实例、接口调用和[对象创建](#对象创建)。泛型调用的选择方法见[闭合泛型](#闭合泛型)。直接调用基类或同类构造器、值类型接收者、带前缀的指令和按引用传递的被调参数不在支持范围。

所有指令选择器先在原始代码中匹配，再统一写入。默认精确命中 1 处。要选择两处中的第二处，可设置 `Require = 2, Ordinal = 1`。只写正数 `Require` 且未放宽 `Allow` 时，候选数量发生改变将停止。允许浮动和可选匹配时见 [注入组与多目标](#注入组与多目标)。

在同一调用点，正常执行顺序为 `Before → ModifyReceiver → ModifyArg 与 ModifyArgs → WrapWithCondition → WrapOperation 外层到内层 → 原调用或唯一的 Redirect → WrapOperation 内层到外层 → ModifyExpressionValue → After`。两个重定向都要占用同一处时，无论优先级如何都会报告 `AM134`。不同指令的执行顺序服从目标方法本身的控制流。

### 修改强类型常量

每个处理器只接收一个按值参数并返回同类型的结果。调用使用具体的 CLR 类型，不需要装箱。多条规则可以顺序变换同一位置的值，命中条件始终针对原始指令。

```csharp
[ModifyConstant("Limit", 1234567890123L)]
public static long Raise(long value) => value + 1;

[ModifyConstant("Rate", 0.5f)]
public static float Tune(float value) => value * 0.8f;

[ModifyConstant("Ratio", 3.25d)]
public static double Scale(double value) => value * 2;

[ModifyConstant(nameof(Order.Label), "retail")]
public static string Format(string original) => original + "-gift";
```

| 声明类型 | 实际匹配的原始指令 |
|---|---|
| `int` | `ldc.i4` 及短编码、`ldc.i4.m1`、`ldc.i4.0` 至 `ldc.i4.8` |
| `long` | `ldc.i8` |
| `float` / `double` | `ldc.r4` / `ldc.r8`，按位比较，包括正负零和 NaN 的位模式 |
| `string` | `ldstr`，区分大小写，按序号精确比较。`PointSpec` 与指令指纹只显示摘要 |

以实际 IL 为准。源码里的 `1L` 可能编译成 `ldc.i4.1` 加 `conv.i8`，此时没有 `long` 常量加载指令。编译器折叠后消失的表达式也不会命中。`ldnull` 缺少具体的引用类型，当前可用 `At.Constant` 观察，不能用 `ModifyConstant` 修改。声明或处理器类型有误时检查 `ASA027`、`AM130`。若条件有效却找不到位置，查看 `locals`、`Slice` 及 `Require`。

## 自定义注入点

当多处调用签名完全相同时，`Ordinal` 可以按位置区分它们。如果业务要选择的是带有特定常量或前置操作的一处调用，可以用 `InjectionPoint` 在原始 IL 上编写规则。下面的扩展只需引用 `Astra.Mixin` 契约包。

### 编写规则

```csharp
using System.Collections.Generic;
using System.Linq;
using Astra.Mixin;

namespace MyPoints;

public sealed class NamedProduct : InjectionPoint
{
    public NamedProduct() : base("receipt.named", revision: "1") { }

    public override IEnumerable<int> Find(InjectionPointContext context)
    {
        var eligible = context.Candidates.Select(i => i.Offset).ToHashSet();
        var body = context.Instructions;
        for (int i = 1; i < body.Count; i++)
        {
            var call = body[i];
            if (eligible.Contains(call.Offset) &&
                call.OpCode == "call" && call.OwnerAssembly == "Receipt.App" &&
                call.Owner == "Receipt.Till" && call.Member == "Line" &&
                call.Signature == "System.Int32 Receipt.Till::Line(System.Int32,System.String)" &&
                body[i - 1].OpCode == "ldstr" && body[i - 1].StringValue == context.Argument)
                yield return call.Offset;
        }
    }
}
```

这个例子仅识别紧邻调用的字符串字面量。若商品名来自变量、计算结果或其他控制流路径，需要另外分析。观察相邻指令不能证明所有路径上的实参值。使用 `Require` 约束期望数量，并对宿主业务结果做测试。

| 输入 | 含义 |
|---|---|
| `TargetAssembly`、`Target` | 原始目标程序集简单名和方法完整签名。每个已匹配的方法单独调用 `Find` |
| `Argument` | 声明中的 `PointArgument`，省略时为 `null`。它会写入计划和报告，不要放密钥 |
| `Instructions` | 所有选中范围内的原始指令，按偏移排序并去重。未声明切片时为完整方法 |
| `Slices` | 每个参与范围的 `Id`、`StartOffset`、`EndOffset`，均为原始指令字节偏移，两端包含。没有切片声明时为空 |
| `Candidates` | 基础选择器允许的指令子集。返回的位置必须属于该集合 |
| `Offset`、`OpCode` | 方法体内原始字节偏移和操作码名。切片不会将偏移重新从零编号 |
| `OwnerAssembly`、`Owner`、`Member`、`Signature` | 成员引用的程序集、声明类型、成员名称与完整签名。没有对应信息时可能为 `null` |
| `Int32Value`、`StringValue`、`LocalIndex` | 归一化的整数常量、`ldstr` 原文、局部变量加载或存储槽号。其他指令对应字段为空 |

`Find` 返回候选中唯一的字节偏移。允许倒序返回，框架会恢复原始 IL 顺序。空集合表示没有命中。返回重复值、候选之外的位置或切片外的偏移会使整次规划失败。扩展不能通过这个接口改写指令。返回的迭代器在规划期间枚举，抛错、返回 `null` 等问题不会降级为可选缺席。

### 使用同一条规则

```csharp
using Astra.Mixin;
using Receipt;

[Mixin(typeof(Till), Id = "receipt.ink")]
public static class Ink
{
    [Inject(nameof(Till.Total), At.Custom, Point = "receipt.named",
        PointArgument = "ink", Shift = Shift.After)]
    public static void Count() => Till.Observed++;

    [ModifyArg(nameof(Till.Total), typeof(Till), nameof(Till.Line), 0,
        Point = "receipt.named", PointArgument = "ink")]
    public static int Double(int units) => checked(units * 2);
}
```

- `At.Custom` 表示由扩展决定要观察的操作。可选候选为 `call`、`callvirt`、`newobj`、`ldfld`、`ldsfld`、`stfld`、`stsfld`。不再声明 `Owner`、`Member`、`Access` 或 `CallParameterTypes`。支持 `Shift.Before` 和 `Shift.After`，沿用内部观察回调的 `public static void`、可选实例、形参和 `LocalCapture` 规则，不可取消。
- 也可以在已有指令选择器上指定 `Point`。包括 `Inject` 的调用、字段、创建、数组、跳转、常量、调用赋值及多点观察，以及 `ModifyConstant`、`ModifyVariable`、`ModifyArray`、`ModifyArg`、`ModifyArgs`、`Redirect`、`WrapOperation`、`ModifyExpressionValue`。例如 `ModifyArg` 只将匹配声明类型、方法名及重载条件的候选交给扩展。它无法选择另一个重载。
- `Point` 不适用于 `Head`、`Return`、`Tail`、构造回调或整方法包装。它不能把分支、跳转目标、返回指令等变成任意插入位置。`Slice` 的边界仍使用内置选择器。
- 先取 `Slice` 和基础候选，再运行 `Find`。按原始顺序排列返回位置后，`Require`、`Allow` 和 `Expect` 检查筛选后的候选数，随后 `Ordinal` 选择其中一项。最终还要检查前缀、签名、局部变量、冲突和组约束。计划中 `Selections[].Candidates` 表示扩展筛选后的数量。
- `Require = 0` 允许没有匹配的方法或位置。缺少注册、规则执行错误与无效偏移依然报错。若配置直接关闭了整个 Mixin，框架跳过其规则绑定。对缺席方法不会运行 `Find`，仍会验证注册。已匹配的方法即使候选为空也会调用 `Find`。

### 注册与信任边界

```csharp
using Astra.Mixin.Weaver;
using MyPoints;

var request = new WeaveRequest("demo/receipt/Receipt.App.dll",
    ["demo/receipt/mods/Receipt.Rules.dll"], [])
{
    InjectionPoints = [new NamedProduct()]
};
var result = MixinWeaver.Weave(request);
Console.WriteLine(result.Snapshot().ToJson());
```

在引用 `Astra.Mixin.Weaver` 的程序中按请求传入实例。ID 遵循[插件 ID 规则](#配置文件)，使用序号比较。单次请求中 ID 不可重复。多次调用或不同线程间不共享注册表。若主动复用同一扩展对象，作者负责线程安全。请实现确定性的查找逻辑，外部配置改变时更新 `Revision`，缺省为 `"1"`。

使用 CLI 时通过 `--point 程序集路径::完整类型名` 注册公开、具体、有公开无参构造器的类型。可重复使用。`plan`、`audit`、`run`、`weave` 都支持该参数，可搭配 `--profile` 或显式插件。`resolve` 只查配置，`locals` 只查原始方法。清单不会指定可执行扩展的路径，框架也不扫描 Mod 目录来自动注册扩展。

**注册意味着允许运行扩展代码。** 指定的类型会在 CLI 构造请求时实例化，即使没有规则用到它。扩展可以读取字符串字面量，并拥有当前进程的权限。只注册受信任的实现，避免向标准输出写日志而破坏 `--json`。计划和审计不启动宿主，也不调用注入处理器。扩展会在规划阶段运行，导出的应用通常不需要它。若业务代码另有静态引用，仍要部署该依赖。

`Hooks`、`Selections` 和审计的 `Sites[].Chain` 包含 `CustomPoint`。普通选择器的值为 `null`。自定义规则记录 ID、程序集及类型、模块版本标识 `ModuleVersionId`、`Revision` 和参数。变更这些信息会触发 `AM254` 复核。模块标识用于追踪构建，不能证明代码来源，也不覆盖动态依赖或外部数据。实际位置变化仍由 `AM164` 提示。

## 条件执行与接收者

假设 `Checkout` 调用 `Basket.Add(string id, int amount)` 发放商品，方法返回 `void`。下面两条规则可以独立使用。

```csharp
[ModifyReceiver("Checkout", typeof(Basket), nameof(Basket.Add))]
public static Basket Choose(Basket basket, string id, int amount)
    => id == "gift" ? Basket.Gifts : basket;

[WrapWithCondition("Checkout", typeof(Basket), nameof(Basket.Add))]
public static bool Allow(Basket basket, string id, int amount) => amount > 0;
```

多个条件按顺序短路。首个 `false` 跳过剩余条件、包装器、重定向和这次操作，外层方法继续，正常的 `After` 仍执行。所有实参此前已经求值一次。原 `callvirt` 或字段的空接收者仍会抛出异常，替换结果也不能为 `null`。

写入实例字段时使用 `[WrapWithCondition("Checkout", typeof(Basket), "Total", FieldAccess.Write)]` 和 `bool Allow(Basket basket, int total)`。静态字段写入只传值。`ModifyReceiver` 可指定 `FieldAccess.Read` 或 `Write`，首参和返回值都必须精确匹配声明类。静态成员、值类型接收者、直接基类调用、构造器和需要保留派生类身份的受保护访问均不支持接收者替换。条件不能丢弃一个实际的返回值。参见[组合与异常用例](../tests/Astra.Mixin.Tests/OperationGuards.cs)。

## 方法调用和字段读写

`[Inject]` 的第一个参数始终选择外层方法。`At.Invoke` 选取方法内部的调用指令，`At.Field` 选取字段读写。`Owner` 和 `Member` 必须与原始 IL 所引用的声明类型和成员名称一致。属性访问一般编译为 `get_Name` 或 `set_Name` 方法调用，可以用 `At.Invoke` 选择。

```csharp
using System;
using Astra.Mixin;
using Bakery;

[Mixin(typeof(Receipt), Id = "example.receipt")]
public static class WatchReceipt
{
    [Inject(nameof(Receipt.Checkout), At.Invoke,
        Owner = typeof(PriceBook), Member = nameof(PriceBook.Charge),
        CallParameterTypes = new[] { typeof(int) },
        Require = 2, Ordinal = 1, Shift = Shift.Before)]
    public static void Before(PriceBook book, int units) =>
        Console.WriteLine($"price={book.UnitPrice} units={units}");

    [Inject(nameof(Receipt.Checkout), At.Field,
        Owner = typeof(Receipt), Member = nameof(Receipt.Offer),
        Access = FieldAccess.Write, Shift = Shift.After, CaptureInstance = true)]
    public static void Posted(Receipt receipt) =>
        Console.WriteLine($"posted={receipt.Offer}");
}
```

- `Shift.Before` 为默认值。执行到它时，原调用的接收者和实参或字段写入值都已完成求值。`Shift.After` 只在这一条操作正常完成后执行。如果调用抛出异常，后续的 `After` 不执行。
- `FieldAccess.Read` 为默认值，对应 `ldfld` 和 `ldsfld`。`Write` 对应 `stfld` 和 `stsfld`。读后回调即使改变字段，已经读出的值仍保留在原表达式中。取字段地址、带 `volatile.` 等前缀的操作不支持。
- 内部观察回调必须是 `public static void`。可以无参，也可以按值传入外层方法的全部参数，取当前位置的值。设置 `CaptureInstance = true` 后须在最前面加外层实例。上例的 `Receipt` 就是外层实例。随后可以依次追加 `LocalCapture` 和 `Share` 参数。
- 普通观察器不接收回调上下文。可取消的 `At.Invoke` 在捕获值后接收匹配外层方法的 `CallbackInfo` 或 `CallbackRef`，参数仍按值传递。若要在执行主体前返回，使用 `At.Head`。若要改写调用结果的来源，使用 `Redirect`。

## 对象创建

在 [Climb 的计分程序](../samples/Climb/App/Program.cs) 中，`ScoreCard.Record` 用 `new Round(gems, 3)` 创建一轮成绩。下面的方法都放在 `[Mixin(typeof(ScoreCard))]` 类中。第一个方法观察创建操作的正常结束，第二个方法修改传给构造器的两个数。

```csharp
[Inject(nameof(ScoreCard.Record), At.NewObject, Owner = typeof(Round),
    CallParameterTypes = new[] { typeof(int), typeof(int) }, Shift = Shift.After)]
public static void Created() => Console.WriteLine("Round created");

[ModifyArgs(nameof(ScoreCard.Record), typeof(Round), Constructors.Instance)]
public static void Boost(ref int gems, ref int factor)
{
    gems++;
    factor++;
}
```

`At.NewObject` 匹配调用方 IL 中的 `newobj`。`Owner` 是创建的具体类，可省略 `Member`。`CallParameterTypes` 选择构造器重载。观察回调可接收外层实例、全部或零个外层参数及捕获的局部变量，`After` 只在这条操作正常结束后执行。若要直接使用创建结果，请选用下表的结果变换。

| 选用的特性 | 创建 `Round(int, int)` 时的处理器签名 |
|---|---|
| `ModifyArg`，索引 0 | `int F(int gems)` 或 `int F(int gems, int factor)` |
| `ModifyArgs` | `void F(ref int gems, ref int factor)` |
| `WrapOperation` | `Round F(int gems, int factor, Func<int, int, Round> next)` |
| `Redirect` | `Round F(int gems, int factor)` |
| `ModifyExpressionValue` | `Round F(Round value)` |

上表的特性都以 `typeof(Round), Constructors.Instance` 选择创建操作。`ModifyExpressionValue` 也可显式写 `Kind = At.NewObject`。顺序同普通调用，每个创建点至多一个 `Redirect`。输入已求值且尚无对象实例，不能设置 `CaptureReceiver = true`。包装器可以不创建对象，直接返回其他同类型的结果。

只支持非泛型的普通具体引用类。委托、接口、抽象类、值类型和按引用构造参数不在范围内。`newobj` 不匹配 `this(...)`、`base(...)` 的构造链调用。若要在构造器本身加入回调，仍须使用[构造回调](#构造回调)的规则。

## 数组读写

按数组的静态类型和读写方向定位一维、从 0 开始的 `T[]`。以下示例位于 [Event 插件](../samples/Climb/Event/Event.cs)。第一处改变即将写入的值，第二处改变本次读出的值。

```csharp
[ModifyArray(nameof(ScoreCard.Record), typeof(int[]), ArrayAccess.Write)]
public static int LaneBonus(int[] board, int lane, int value) => value + lane;

[ModifyArray(nameof(ScoreCard.Record), typeof(int[]), ArrayAccess.Read)]
public static int Display(int value) => value * 2;
```

- 两个方向都可用 `T F(T value)` 或 `T F(T[] array, int index, T value)`。可在最后追加 `[LocalCapture]` 参数。数组是原引用，处理器主动修改其中的元素会产生正常的副作用。
- 仅观察时使用 `[Inject("Record", At.ArrayRead, Owner = typeof(int[]))]` 或 `At.ArrayWrite`。由注入点指定方向，不填 `Member`、`Access` 和 `CallParameterTypes`。参数规则同内部调用观察回调。
- 没有重定向时，读操作依次执行 `Before → 读取一次 → ModifyArray → After`。返回值传给原表达式，框架不把结果写回数组。
- 没有重定向时，写操作依次执行 `Before → 检查 null 和下标 → ModifyArray → 写入一次 → After`。数组、下标和右侧表达式均只求值一次。原来的写指令仍会检查引用数组的协变约束。访问或处理器抛出异常时，跳过后面的操作和 `After`。
- 同一位置的变换按优先级顺序接收上一步的结果。每个位置独立匹配。`ldelema` 取地址、多维数组的 `Get/Set`、`newarr` 分配和 `Span<T>` 索引不属于这两个注入点。

`ldelem.ref` 可能作用于 `string[]` 或 `object[]`。Astra 沿原始 IL 追踪数组参数、局部变量、字段、调用返回值等来源。多个分支必须能确定同一个数组类型，单独的 `null` 无法证明类型。潜在匹配无法确定时报告 `AM223`，即使目标是可选的也会阻止执行。先用 `locals` 查看位置，再用 `Slice` 缩小范围，或在宿主中明确声明数组类型。

### 重定向字段和数组读写

`Redirect` 替代选中的读写指令。对调用、构造器的原有重载保持不变。字段按声明类型、字段名和方向选择，数组按精确向量类型和方向选择。两者均可用 `ParameterTypes` 指定外层方法重载，不使用 `CallParameterTypes`。

```csharp
[Redirect(nameof(Order.Prepare), typeof(Order), nameof(Order.UnitPrice), FieldAccess.Read)]
public static int SpecialPrice(Order order) => order.UnitPrice + 1;

[Redirect(nameof(Order.Prepare), typeof(int[]), ArrayAccess.Write)]
public static void RoundUp(int[] totals, int index, int amount) =>
    totals[index] = (amount + 4) / 5 * 5;
```

假设 `C` 是声明字段的类，`T` 是字段类型或元素类型。

| 被替代的操作 | 读取签名 | 写入签名 |
|---|---|---|
| 实例字段 | `T Read(C instance)` | `void Write(C instance, T value)` |
| 静态字段 | `T Read()` | `void Write(T value)` |
| 一维数组元素 | `T Read(T[] array, int index)` | `void Write(T[] array, int index, T value)` |

- 接收者、数组、下标和右侧表达式只求值一次。实例为空时抛出 `NullReferenceException`。静态字段所属类型的静态构造器仍会触发。数组先用本机宽度的下标检查空引用和边界，再传递有效的 `int` 下标。检查失败时不会调用替代处理器。
- **写入处理器负责完成实际写入。** 若只记录日志然后返回，原写入就被跳过。引用数组的协变检查在处理器实际写入元素时发生。只想修改写入值并保留原始 `stelem` 时使用 `ModifyArray`。
- 字段读取经 `Redirect` 得到结果后交给 `ModifyExpressionValue`。数组写入先运行 `ModifyArray`，再将最终值交给 `Redirect`。数组读取先调用 `Redirect`，再运行 `ModifyArray`。两侧均支持 `Before`、`After` 观察器，异常会跳过余下步骤。
- 每处最多一个 `Redirect`。遇到 `AM134` 请检查 [冲突参与者](Audit-v1.0.0-preview.1-RoasteryConflict.html)。字段取地址、带前缀的指令、只读字段写入、值类型实例字段和多维数组不在支持范围。签名和选择器错误见 `ASA028`、`AM282`。

## 整方法包装

`WrapMethod` 包住整个目标方法，包括入口、内部操作和返回处理器。`WrapOperation` 只包住一个内部调用或创建位置。下面的 [Bonus](../samples/Climb/Bonus/Bonus.cs) 给内层返回值加 5。

```csharp
[WrapMethod(nameof(ScoreCard.Record))]
public static int Finish(ScoreCard self, int[] board, int lane, int gems,
    Func<ScoreCard, int[], int, int, int> next)
    => next(self, board, lane, gems) + 5;
```

- 处理器是公开静态同步方法。实例目标先传入声明类型的实例，随后依次传入全部形参。静态目标直接从形参开始。最后一个参数是接收同一组输入的 `Func` 或 `Action`。处理器和 `next` 的返回类型均须与目标一致。输入至多 16 个，包含实例。静态无参 `void` 方法可用 `void Around(Action next)`。
- 优先级高的在外层，同优先级依次按 `Order` 升序、配置中的插件顺序、Mixin ID 和完整签名排序。外层可更改传给 `next` 的参数。每次调用 `next` 都重新执行下一层，最终到达 `Head` 与原主体。调用两次可能产生两次副作用。直接返回将跳过余下的层。
- `Head` 取消会跳过原主体和返回回调，取消结果仍回到已经进入的包装器。异常按普通 C# 规则逐层传播，需保证清理时请使用 `try/finally`。宿主递归调用原方法时从最外层重新进入。包装器要继续当前调用时应调用 `next`，直接调用目标方法会重新进入自己。
- 用 `ParameterTypes` 选择重载，也可配合 `AlsoTarget`、`Group` 和 `Require`。整方法包装不接受 `Slice`、`Ordinal` 或局部变量捕获。构造器、同步锁定方法（`MethodImplOptions.Synchronized`）、泛型、按引用目标和异步状态机不在支持范围内。与 `Overwrite` 选择同一方法会报 `AM184`。

## 限定指令范围

`[Slice]` 是单个处理器的附加特性，可与普通方法的 `At.Return`、`At.Tail`、`At.Invoke`、`At.Field`、`At.NewObject`、`At.ArrayRead`、`At.ArrayWrite`、`At.Jump`、`At.Constant`、`At.InvokeAssign`、`At.Custom`、`ModifyArray`、`ModifyConstant`、`ModifyArg`、`ModifyArgs`、`Redirect`、`WrapOperation`、`ModifyExpressionValue`、`ModifyVariable` 组合。它按原始 IL 的线性顺序限定候选位置。循环中的一个指令位置仍可在运行时执行多次。

```csharp
[Slice(FromOwner = typeof(Receipt), From = nameof(Receipt.Regular),
       FromKind = At.Field, FromAccess = FieldAccess.Write,
       ToOwner = typeof(Receipt), To = nameof(Receipt.Offer),
       ToKind = At.Field, ToAccess = FieldAccess.Write)]
[ModifyArg(nameof(Receipt.Checkout), typeof(PriceBook), nameof(PriceBook.Charge))]
public static int FreeUnit(int units) => units >= 4 ? units - 1 : units;
```

这段代码放在 `[Mixin(typeof(Receipt))]` 类里。两次 `Charge` 都出现在外层方法中，只有第二次位于两次字段写入之间。因此范围内的 `Require` 保持默认 1。

| 起点选项 | 终点选项 | 含义 |
|---|---|---|
| `FromOwner`、`From` | `ToOwner`、`To` | 所在类型和成员名。省略一端时延伸到方法的开头或末尾 |
| `FromKind` | `ToKind` | 默认 `At.Invoke`，可选 `At.Field`、`At.NewObject`、`At.ArrayRead`、`At.ArrayWrite`、`At.Jump`、`At.Constant` |
| `FromJump` | `ToJump` | 在跳转边界按 `JumpKind` 过滤，默认 `Any` |
| `FromConstant` | `ToConstant` | 在常量边界按类型和值过滤，省略时匹配全部支持的显式加载 |
| `FromParameterTypes` | `ToParameterTypes` | 调用或对象创建边界的精确参数类型 |
| `FromAccess` | `ToAccess` | 字段边界的读写方向，默认读 |
| `FromOrdinal` | `ToOrdinal` | 在完整的原始方法中从 0 选择边界。默认要求唯一 |
| `FromShift` | `ToShift` | 起点默认 `Before`，终点默认 `After`，即包含两端。反过来可排除对应边界 |

以创建对象为界时可写 `FromKind = At.NewObject, FromOwner = typeof(Round), FromOrdinal = 0, FromShift = Shift.After`，表示从第一次创建 `Round` 之后开始。以数组写入为界时可写 `ToKind = At.ArrayWrite, ToOwner = typeof(int[])`。这两种写法均可省略成员名，数组边界不接受成员名、字段方向及调用参数类型。

每段切片至少声明一端。边界找不到、不唯一、逆序或移位后为空时报 `AM137`。单个匿名切片的写法继续有效。

### 命名切片

在同一个方法里重复调用 `Play`，只有开场和返场需要标记。先写出这两个范围，再将它们分别交给主选择器和附加选择器。

```csharp
[Slice(Id = "opening", FromOwner = typeof(Session), From = nameof(Session.Start),
       ToOwner = typeof(Session), To = nameof(Session.Pause))]
[Slice(Id = "encore", FromOwner = typeof(Session), From = nameof(Session.Resume),
       ToOwner = typeof(Session), To = nameof(Session.Stop))]
[Inject(nameof(Session.Record), At.Invoke, Owner = typeof(Session), Member = nameof(Session.Play),
        Slice = "opening", Shift = Shift.After, CaptureInstance = true, Require = 3)]
[AlsoAt(At.Invoke, Owner = typeof(Session), Member = nameof(Session.Play), Slice = "encore")]
public static void Mark(Session session) => session.Marked = session.Marked * 10 + session.Last;
```

见 [录音室宿主](../samples/Studio/App/Program.cs)、[四种构建](../samples/Studio/Markers/Markers.cs) 和 [可直接运行的命令](Release-v0.16.0.md)。

| 声明或引用 | 匹配范围 |
|---|---|
| `[Slice(Id = "a", …)]` | 在当前处理器上定义一段名为 `a` 的范围。每个 ID 只能声明一次 |
| `Slice = "a"` | 使用该处理器上的 `a`。主选择器和每个 `AlsoAt` 各自决定使用哪一段，可以多次引用同一个 ID |
| `[Slice(…)]` 或 `Id = ""` | 用作默认切片。允许和命名切片共存 |
| 选择器省略 `Slice` 或填 `""` | 有默认切片时用默认切片，否则覆盖完整方法。附加选择器不会继承主选择器的命名范围 |

名称区分大小写，允许中文，禁止 `null`、首尾空白和控制字符。声明和引用必须在同一个处理器上，不能跨方法借用。每个已声明的切片都要有引用。未知名称、重复声明或未使用的声明会被编译期分析器 `ASA029` 和规划器 `AM300` 至 `AM302` 拒绝。即使指定 `Require = 0` 或目标方法缺席，仍会检查可独立判断的声明错误。

**处理顺序**

1. 以完整的原始方法体解析每个范围的 `From` 和 `To`。`FromOrdinal`、`ToOrdinal` 只选择边界。使用 `AlsoTarget` 时，对每个实际方法分别解析。
2. 每个选择器只匹配自己范围内的指令。其他范围里即使存在同名调用，也必须有对应的选择器才能入选。
3. 按 IL 偏移取并集、去重并恢复原始顺序。已注册的自定义 `Point` 对这个并集调用一次 `Find`。它看到的 `Instructions` 可能有间隔，检查相邻指令时请先确认两条指令属于同一个连续范围。
4. `Require`、`Expect`、`Allow` 使用过滤并去重后的候选数。`Ordinal` 对该结果选取一次。两个范围分别选中 2、3 和 3、4 时，总数为 3，`Ordinal = 1` 选中第 3 首。`Group` 按实际绑定的处理器和目标方法对计数。
5. 对 `InvokeAssign`，上述位置指原始调用。若紧邻的局部写入会越过任一匹配该调用的切片末端，报告 `AM261`。无关选择器的范围不限制这次写入。

单个 `SiteAttribute` 派生的指令处理器也可用 `Slice`，如 `ModifyArg`、`ModifyVariable`、`ModifyConstant`、`Redirect` 和 `WrapOperation`。`Return` 和 `Tail` 的 `Inject` 可以选择一个命名范围。`Head`、构造器回调、`ModifyReturnValue` 和 `WrapMethod` 不接受切片。多个选择器共用回调仍受 `AlsoAt` 的组合规则约束。

**查看选择结果**

- `Selections[].Slices` 每个选择器一行，按 `Id`、`Selector` 稳定排序。`From`、`To` 描述声明的边界，`Range` 是解析出的闭区间，`CandidateOffsets` 记录自定义过滤后、全局序号前的原始偏移。重叠位置可以出现在多行。`Selections[].Candidates` 才是去重后的数量。
- 没有切片声明时 `Slices` 为空。存在命名切片同时还有不限定范围的选择器时，后者以空 ID、空边界和完整方法范围记录。目标缺席时保留声明，`Range` 为 `null`，候选为空。
- `Hooks[].Slice` 仅在所有选择器使用同一个切片时记录这一范围。不同 ID 组合时为 `null`。`Hooks[].Offsets` 始终记录实际执行位置，`InvokeAssign` 的源调用位于 `Assignments[].CallOffset`。
- `SliceSha256` 覆盖名称、选择条件、边界、范围和每行候选。对照旧基线时，`AM303` 展示前后变化。即使命中位置不变，修改边界的取法也要复核。见 [边界变化报告](Audit-v1.0.0-preview.1-StudioReview.html)。

## 实例重定向与实参修改

下例中 `book` 是被调用的 `PriceBook` 实例。重定向的首参类型必须与指令声明的接收者类型一致。接口调用应写接口类型。静态调用沿用原签名。替代方法接收所有实参变换结束时的值。

```csharp
[Redirect(nameof(Receipt.Checkout), typeof(PriceBook), nameof(PriceBook.Charge),
    Require = 2, Ordinal = 1)]
public static int MemberPrice(PriceBook book, int units) =>
    checked((book.UnitPrice - 1) * units);
```

`ModifyArg` 可以只接收被选中的值，也可以按原顺序接收全部调用参数。设置 `CaptureReceiver = true` 后，在首位加被调用对象。索引始终从第一个显式参数开始，接收者不参与编号。假设 `Tariff.Bill(int units, int factor)` 是实例方法，下例只更新第二个参数，处理器可读取新旧实参和费率对象。

```csharp
[ModifyArg("Total", typeof(Tariff), nameof(Tariff.Bill), 1, CaptureReceiver = true)]
public static int Factor(Tariff tariff, int units, int factor) =>
    units >= 10 ? tariff.BulkFactor : factor;
```

省略索引时，处理器返回类型必须唯一匹配一个参数。若多个位置匹配，或多个命中点推导出的索引不一致，报 `AM133`。同一位置的后续处理器能看到先前的参数修改。调用接收者和每个参数表达式只求值一次，原来的 `callvirt` 在接收者为 `null` 时仍抛出 `NullReferenceException`。只改参数时保留原始调用方式，包括基类直接调用和虚调用分派。

## 一次修改多个实参

`ModifyArgs` 适合在一个处理器里协调多个输入。下面的 [完整插件](../samples/PrintLab/Offer/Offer.cs) 读取宿主计算好的积分，让两项调整使用同一份订单数据。

```csharp
[ModifyArgs(nameof(PrintDesk.Quote), typeof(PrintDesk), "Charge")]
public static void Apply(ref int copies, ref int rate, [LocalCapture(0)] int credits)
{
    copies = Math.Max(0, copies - credits);
    rate = Math.Max(1, rate - 1);
}
```

- 签名为 `public static void`，至少需要一个显式实参。依次写出被调方法的**全部**实参，每项使用精确类型的 `ref T`。不接受 `in`、`out`、`ref readonly`、按值混用或可变参数签名。原始调用仍要求普通按值参数，`ref` 指向本次调用的临时副本。
- 实例调用可用 `CaptureReceiver = true`，此时在首位按值接收原指令声明的实例类型。它与观察回调的 `CaptureInstance` 不同，后者表示外层宿主对象。静态调用没有接收者。
- 实参之后可选任意多个 [局部变量捕获](#局部变量捕获)。`CallParameterTypes` 填被调方法原始的按值参数类型，不含接收者或捕获项。`ParameterTypes` 仍只筛选外层方法。
- `ModifyArg`、`ModifyArgs` 在同一阶段按 `Priority` 降序、`Order` 升序、配置中的插件顺序、Mixin ID 和完整处理器签名排序。每一步都能看到前面步骤的修改。原始接收者和实参表达式只求值一次。若 `callvirt` 的接收者为空，实参求值后、修改器执行前抛出异常。
- 后续包装器、重定向或原调用收到整组新值。不会将临时副本写回产生这些值的宿主局部变量和形参。引用类型仍指向同一对象，修改对象成员的副作用照常发生。处理器抛错时遵循原注入位置的异常边界。

## 包装同一次调用

`WrapOperation` 选择方法内的一条普通托管调用。处理器必须是公开、静态、非泛型的同步方法，返回类型与被调用方法相同。实例调用先传被调用对象，再传全部显式实参。最后一项是下一层的强类型委托，输入与前面的参数完全一致。下面的会员折扣来自 [Parcel](../samples/Parcel/Member/Member.cs) 示例。

```csharp
using System;
using Astra.Mixin;
using Parcel;

[Mixin(typeof(Desk), Id = "example.member", Priority = 100)]
public static class Discount
{
    [WrapOperation(nameof(Desk.Quote), typeof(Carrier), nameof(Carrier.Charge))]
    public static int Apply(Carrier carrier, int kg, Func<Carrier, int, int> next)
    {
        if (kg == 0) return 0;
        return Math.Max(0, next(carrier, kg) - 3);
    }
}
```

| 原始操作 | 包装器的参数 | 如何继续 |
|---|---|---|
| 静态 `int Double(int n)` | `int n, Func<int, int> next` | `next(n)` |
| 实例 `int Charge(int kg)` | `Carrier c, int kg, Func<Carrier, int, int> next` | `next(c, kg)` |
| 实例 `void Save(int n)` | `Rate r, int n, Action<Rate, int> next` | `next(r, n)` |
| 静态 `void Flush()` | `Action next` | `next()` |

- 同一位置按优先级从高到低、`Order` 从小到大、配置中的插件顺序、ID 和签名排序。排第一的处理器最先进入，在正常调用一次 `next` 时最后返回。每个位置可以有多个包装器、至多一个 `Redirect`。存在重定向时最内层调用该替代方法。
- `next` 是开放的静态委托，不保存本次调用的接收者或参数。可以传入新的参数或兼容的接收者。不调用它会跳过内层，调用两次会重复内层的副作用。外层调用点的参数表达式只求值一次，`ModifyArg` 和 `ModifyArgs` 不会随 `next` 重复运行。
- 正常返回的短路结果也进入 `ModifyExpressionValue` 和 `After`。异常若由包装器处理并返回，外层可照常继续。异常若传播出包装链，则跳过结果变换和 `After`，交给宿主原有的异常处理逻辑。原始 `callvirt` 的空接收者检查位于包装器入口之前。
- 仅接受标准 `System.Func` 或 `System.Action`，输入最多 16 个，接收者计入。拒绝自定义委托、值类型接收者、按引用参数、直接基类虚调用及无法安全移动到生成方法中的受保护调用。只想调整参数时可优先选择 `ModifyArg`。
- 委托按加载上下文和调用点初始化并复用。不要把它永久保存在外部静态字段中，以免阻止该上下文卸载。包装层数和重复调用会增加执行和调用栈成本。

## 变换表达式结果

普通方法默认 `Kind = At.Invoke`，`Constructors.Instance` 默认使用 `At.NewObject`。选择 `At.Field` 时，只匹配 `ldfld`、`ldsfld`，不能指定 `CallParameterTypes`。下面的两个方法可放在目标为 `Receipt` 的插件类内。

```csharp
[ModifyExpressionValue(nameof(Receipt.Checkout), typeof(PriceBook), nameof(PriceBook.Charge),
    Require = 2, Ordinal = 1)]
public static int RoundDown(int price) => price / 5 * 5;

[ModifyExpressionValue(nameof(Receipt.Checkout), typeof(Receipt), nameof(Receipt.Offer),
    Kind = At.Field)]
public static int ReadOffer(int price) => Math.Max(0, price);
```

对调用结果，处理器收到整条包装链最终返回的值。对字段读取，只改变本次读到的值，字段内容保持原样。多个处理器依次传递结果。`void` 调用、字段写入和字段地址不提供可供变换的值。以上为显式成员选择器。算术、比较、位运算、数组和类型测试可使用[带上下文的表达式](Expressions.zh-CN.md)。

## 局部变量捕获

用原版 DLL 查出指定方法的槽位和写入情况。下面的命令不需要 PDB 或插件，也不执行宿主。

```sh
dotnet cli/Astra.Mixin.Cli.dll locals demo/printlab/app/PrintLab.App.dll PrintLab.PrintDesk::Quote
dotnet cli/Astra.Mixin.Cli.dll locals demo/printlab/app/PrintLab.App.dll PrintLab.PrintDesk::Quote --json
```

`locals` 中的 `Jump` 表示分支家族，`StoredLocal`、`LoadedLocal` 指出当前指令将写入或读取的槽号。`Assigned` 描述执行该指令前已经确定赋值的槽位。`At.InvokeAssign` 命中写入时，会额外允许捕获刚写好的槽位。

`locals` 接受完整的 `命名空间.类型::方法`，按元数据名称列出所有有方法体的同名重载。查看类库时直接传该库的 DLL，可重复提供 `--lib`。库接口为 `LocalInspection.Inspect(hostPath, type, method, libraries)`。每个重载的 `Locals` 包含索引、带程序集名的类型、能否按值读取和显式存储位置。`Sites` 给出原始调用、对象创建、字段访问、数组读写、局部读写、分支、常量及返回指令。数组位置通过 `ArrayType` 显示推断出的类型，类型不明时 `Diagnostic` 给出 `AM223`，其余位置仍可查看。`Assigned` 列出在当前位置之前能证明已写入的可用槽位，调用签名和注入方式还需在规划时检查。

在本次构建中，`Charge` 旁的 `assigned=[V_0]` 表示所有可达路径均已写入第 0 号槽位。该槽位为 `System.Int32`。打印店的回执同时读取订单原始数量、当前积分和最终金额。

```csharp
[Inject(nameof(PrintDesk.Quote), At.Return)]
public static void Receipt(int requested, [LocalCapture(0)] int credits, CallbackInfo<int> info)
    => Console.WriteLine($"requested={requested} credits={credits} due={info.ReturnValue}");
```

| 使用位置 | 处理器参数顺序 |
|---|---|
| `Inject` 在 `At.Invoke`、`At.Field`、`At.NewObject`、`At.ArrayRead` 或 `At.ArrayWrite` | 可选宿主实例、全部或零个外层形参、局部变量。支持 `Before` 和 `After` |
| `Inject` 在 `At.Jump`、`At.Constant`、`At.InvokeAssign` 或多点组合 | 相同的指令观察器签名，遵守各自的执行时机 |
| `Inject` 在普通方法 `At.Return` 或 `At.Tail` | 可选宿主实例、全部或零个形参快照、局部变量、与返回类型对应的 `CallbackInfo` 或 `CallbackRef` 系列参数。支持合并后的实例处理器 |
| `ModifyArgs` | 可选调用接收者、全部 `ref` 实参、局部变量 |
| `ModifyArray` | 可选的数组和下标、元素值、局部变量 |

- 可从 0 开始显式编号、按类型选择或按匹配符号中的名称选择。类型需精确匹配。多个捕获参数放在一起，顺序由声明决定，不能选到重复槽位。默认读出值或引用的副本。固定、按引用、指针或仅栈类型不支持捕获。入口与构造器自身的返回回调不可使用。
- 读取发生在本次处理器执行时。循环每次都重新读。返回回调在正常离开 `finally` 后读取。入口直接取消或未正常返回时不会进入返回回调。原槽位的 `ModifyVariable` 写入变换会影响之后的捕获，单次读取变换不会更改槽中内容。
- 每个实际命中的目标和位置都要通过赋值检查。返回回调要求所有选中的正常出口满足条件。`Require = 0` 允许没有可选位置，但已选中的任一位置缺少赋值都报 `AM213`。分析只把 `stloc` 及短编码算作可证明的赋值。只靠默认初始化、取地址后赋值或 `out` 调用，可能需要改选位置。异常处理入口单独检查。
- 编译器会复用、重排或消除槽位。编号与源代码变量名没有固定关系。调整编译配置或升级宿主后，请重新查看 `locals`，结合基线和业务测试复核。已有写入也不能证明该槽始终代表同一业务变量。

### 按类型选择局部变量

[订单宿主](../samples/Roastery/App/Program.cs) 用两个 `int` 槽位分别保存商品金额与包装费。`Packing` 返回后，第二个变量刚刚写入。此时可以同时捕获这两项金额。

```csharp
[Inject(nameof(Order.Prepare), At.InvokeAssign, Owner = typeof(Order), Member = "Packing")]
public static void Breakdown([LocalCapture(typeof(int), TypeOrdinal = 0)] int beans,
    [LocalCapture(typeof(int), TypeOrdinal = 1)] int packing) =>
    Console.WriteLine($"beans={beans} packing={packing}");
```

执行 `locals` 时，`Assigned` 是当前指令之前可证明已赋值的槽位。`Live` 进一步要求从当前位置沿至少一条普通控制流路径，在下一次覆盖前能读到该值或对该槽取地址。`LiveAfter` 显示指令执行之后的集合。`InvokeAssign` 命中 `stloc` 时使用写入后的状态，能看到 `ModifyVariable(Store)` 修改后的结果。

1. `[LocalCapture(typeof(T))]` 要求选中的位置恰好有一个满足条件的 `T` 槽位。多个候选按原始槽号升序排列，用 `TypeOrdinal = 0` 选第一个。候选为空、存在歧义或序号越界时报告 `AM280`。
2. 同一处理器在同一个方法的各个选中位置必须命中同一槽位，发生变化时报告 `AM281`。可限定切片或拆分处理器。多个捕获参数最终不能指向同一槽位。
3. 已经完成最后一次读取的变量通常不会出现在 `Live`。例如 `ret` 直接消费求值栈上的结果，按类型捕获通常没有候选。需要读取已知且确定赋值的旧槽位时，使用 `[LocalCapture(0)]` 等显式写法。显式槽号和 `TypeOrdinal` 不能混用。
4. 按类型和槽号分析不依赖 PDB，不跟踪托管引用的后续别名。局部槽位可能被编译器复用，请在宿主升级时复核结果。

### 按名称选择和显式写回

```csharp
[Inject("Quote", At.InvokeAssign, Owner = typeof(Store), Member = "Price", RequireStore = true)]
public static void Limit([LocalCapture("price", Writable = true)] ref int price)
    => price = Math.Min(price, 100);

[ModifyVariable("Checkout", "units", LocalAccess.Store)]
public static int NonNegative(int units) => Math.Max(0, units);
```

名称查找只读目标 DLL 对应的同名 Portable PDB 或嵌入式 Portable PDB，匹配名称、词法范围和槽号。将匹配的游戏符号留在游戏旁，执行 `locals --json` 查看 `Names`。作用域为 `[StartOffset, EndOffset)`。符号丢失、过期、名称被优化掉或无法唯一定位会得到 `AM283`。名称、类型序号与显式槽号不能混写。缩小切片后仍不唯一时，可用实际槽号。

只在 `Inject` 允许捕获的地方使用 `Writable = true` 和 `ref T`。显式槽号或按类型选择同样适用。写入影响后续读取和处理器。若值已在求值栈上，例如在返回回调里修改了生成结果的旧局部变量，它不会自动改变当前结果。要改本次结果请用 `ModifyReturnValue` 或 `callback.ReturnValue`。`ModifyArray` 和 `ModifyArgs` 附带的局部捕获仍按值传入。

## 变换局部变量

`ModifyVariable` 以原始方法体中从 0 开始的局部变量槽位为准。在 [Parcel 宿主](../samples/Parcel/Desk/Program.cs) 的这次构建中，`V_0` 对应 `amount`。以下代码放在目标为 `Desk` 的插件类中。

```csharp
[ModifyVariable(nameof(Desk.Quote), 0, LocalAccess.Store)]
public static int Cap(int amount) => Math.Min(amount, 30);
```

`Store` 在写入 `stloc` 之前变换，后续读取能看到修改。`Load` 在 `ldloc` 之后变换，只改变本次使用。两者都识别短指令形式，处理器必须使用槽位的精确类型。`Require` 统计同一槽位、同一读写方向且在切片内的指令数量，`Ordinal` 再从中选择。按引用、固定、指针、仅栈类型及 `ldloca` 取地址均不支持。

可以用类型代替显式槽号。在下面的例子中，`TypeOrdinal = 1` 表示第二个符合条件的 `int` 槽位。

```csharp
[ModifyVariable(nameof(Order.Prepare), typeof(int), LocalAccess.Store, TypeOrdinal = 1)]
public static int GiftWrap(int packing) => packing + 2;
```

先在 `Slice` 范围内收集指定方向的可达读写，按准确的 CLR 类型过滤，去重后按原始槽号升序排列。省略 `TypeOrdinal` 时要求唯一候选。选定槽位之后才应用自定义注入点、数量限制和 `Ordinal`。例如 `Require = 2, Ordinal = 1` 选中该槽位两次写入中的第二次。`Require = 0` 可以跳过不存在的候选，仍拒绝歧义。按类型选择的读取还须通过确定赋值检查。

`plan --json` 会列出 `LocalIndex`、`LocalAccess` 和原始 `Offsets`。`LocalTypeOrdinal` 与 `CapturedLocals[].TypeOrdinal` 的非负值是指定的同类型序号，`-1` 表示要求唯一候选，空值或省略表示显式指定槽号。文本计划显示 `Store V_0` 等信息。编译器可能优化掉变量、重用槽位或调整编号。即使类型和命中次数相同，逻辑含义仍可能变化。升级宿主或改变编译配置后，请核对 IL 和业务结果。

## 成员合并

从[摊位记账与收据](Members.zh-CN.md)开始，或直接查看[记账模组](../samples/FarmStandMods/Ledger/Ledger.cs)。启用 `AutoMerge = true` 可以为未标记的私有字段、普通辅助方法、属性和事件自动分配隔离名称，参见[示例与边界](Members.zh-CN.md)。默认仍要求显式标记。1.2 起允许只合并 `[Unique]` 成员，不需要虚设处理器。仅声明 `[Shadow]` 仍报 `AM110`。

当一个 `[Mixin]` 类标注 `[MixinInterface]`，或包含 `[Shadow]`、`[Unique]`、`[Overwrite]` 之一时，该类进入成员合并模式。同一个 DLL 可以另写普通的静态 Mixin 类。下面的规则可以独立编译，项目引用 [Ledger.App](../samples/Ledger/App/Ledger.App.csproj) 和契约包 `Astra.Mixin`。

```csharp
using System;
using Astra.Mixin;
using Ledger;

[Mixin(typeof(Account), Id = "ledger.bonus")]
public sealed class BonusRule
{
    [Shadow("_points")] private int balance;
    [Shadow] private int Bonus(int visit) => throw new NotSupportedException();

    [Unique] private int visits;
    [Unique] private int Next() => Bonus(++visits);

    [Inject(nameof(Account.Earn), At.Return)]
    private void Award(CallbackInfo<int> info)
    {
        balance += Next();
        info.ReturnValue = balance;
    }
}
```

`Award` 在实际的 `Account` 对象上运行。`balance` 绑定到已有的 `_points`，`Bonus` 绑定到原方法。`visits` 是新增的宿主私有字段。`Next` 和 `Award` 也会以私有方法写入宿主副本。本例的新增字段从零开始，无需改动构造器。每次调用无需构造 `BonusRule`。

### 绑定规则

| 声明 | 处理方式 |
|---|---|
| `[Shadow]`、`[Shadow("实际名称")]` | 默认取声明名，只查目标类直接声明的原始成员，包括私有成员。可显式扩大范围。字段匹配类型和静态性。方法还要按顺序匹配全部参数和返回类型，名称相同的重载靠签名区分。 |
| Shadow 方法 | 使用抽象类中的抽象方法，或仅抛出无参 `NotSupportedException`、`NotImplementedException` 的占位方法。不得用占位方法保存业务逻辑。调用指令保留原有的 `call` 或 `callvirt` 形式。 |
| Shadow 字段 | 支持实例和静态字段。目标或声明标为只读时，只允许直接读取，禁止写入和取地址。编译器可能把某些结构体操作编译为取地址。只读占位字段若触发 CS0649，可仅对该声明局部抑制警告。 |
| `[Unique]` 字段 | 未声明初始值时使用 CLR 默认值。可写初始化表达式，支持 `readonly`。实例状态跟随宿主对象。静态状态在同一份已加载的宿主类型中共享。引用类型可在处理器内用 `??=` 延迟初始化。并发访问同一状态时由规则作者负责同步。 |
| `[Unique]` 方法 | 合并有方法体的普通非虚辅助方法，支持重载、相互调用和递归。字段、辅助方法和处理器均以稳定的私有名称写入。默认策略下，生成名碰撞会阻止本批织入。 |
| 处理器 | 每个合并类至少提供一个处理器、接口或覆盖方法。`Inject` 的 `Head`、`Return`、`Tail` 以及 `ModifyReturnValue` 可使用实例方法，包括私有方法。实例方法只适用于实例目标，不再声明 `CaptureInstance`。`Head` 仍支持 `ref`。指令级处理器沿用公开静态签名。 |

### Shadow 别名与继承

[计费插件](../samples/Library/Fees/FeeTracker.cs) 要读库存并调用计费方法。两者在另一个程序集的 [Inventory 基类](../samples/Library/Core/Inventory.cs) 里，都是 `protected` 成员。下面两条声明可以同时适配两代成员名。

```csharp
[Shadow("Available", Aliases = new[] { "Copies" }, SearchBaseTypes = true)]
#pragma warning disable CS0649
private int stock;
#pragma warning restore CS0649

[Shadow(DeclaringType = typeof(Inventory), Prefix = "Base_", Aliases = new[] { "Charge" })]
private int Base_Fee(int days) => throw new NotSupportedException();
```

1. 先确定主名。可以直接指定名称，也可在方法上用 `Prefix` 去掉占位方法名开头的一段。上例从 `Base_Fee` 得到 `Fee`。前缀必须匹配且保留非空名称，不能同时指定主名。字段只接受名称与别名。`Aliases` 按顺序尝试，名称区分大小写，不能留空、重复或与主名相同。
2. 默认只查目标类。`SearchBaseTypes = true` 会从目标类向上查找，在框架基类前停止，支持非泛型普通类。`DeclaringType` 只查指定的目标类或其基类，不能与向上查找同时使用。选项或层次无效报 `AM270`。
3. **名称顺序优先于继承深度。** 先在整个选定范围内找签名匹配的 `Available`，再试 `Copies`。每个名称都选距离最近的兼容声明。如果某层有歧义，或全部名称都不匹配，报 `AM171`。找到但不可访问的声明会直接报 `AM271`，不会绕过它去找下一个别名。
4. 以织入后的宿主类型检查权限。宿主自己的私有成员可用，基类私有成员不可用。跨程序集需要公开的基类，成员限 `public`、`protected` 或 `protected internal`。`internal` 和 `private protected` 只在同一程序集内允许，不推断友元关系。原调用指令决定是否虚分派，指定声明类型不会强制改成基类直调。

`plan --json` 中 `Members[].Name` 是最终选中的名称。`TargetAssembly` 与 `TargetType` 指宿主，`Shadow` 记录主名、别名、前缀、查找方式、实际声明程序集与类型、深度、可见性及虚方法标记。目标类深度为 0。核对 [升级报告](Audit-v1.0.0-preview.1-LibraryAlias.html) 中的 `AM176`，即使插件仍能运行，也要确认新绑定的语义。这个选项只影响 `Shadow`，普通注入与 `Overwrite` 仍要求目标类型直接声明对应方法。

### Unique 名称冲突

```csharp
[Unique] private int isolated;
[Unique(Conflict = UniqueConflict.Rename)] private int visits;
[Unique(Conflict = UniqueConflict.Error)] private void Count(int amount) => visits += amount;
```

| `UniqueConflict` | 原名空闲时 | 原名被占用时 |
|---|---|---|
| `Isolate`（默认） | 直接分配稳定私有名 | 同样分配私有名，不参与原名竞争。生成名已占用则报 `AM174` |
| `Rename` | 保留原名 | 改用稳定私有名，必要时依次试 `_1`、`_2` 等后缀 |
| `Error` | 保留原名 | 报 `AM273`，整批停止。`audit` 会列出参与冲突的声明 |

所有新增成员仍是私有成员。Astra 在同一个目标类上检查其直接声明的字段、方法、属性、事件以及本批预留的名称。选择保留原名的活跃声明按名称一起判定，重载也算重名。两个 `Rename` 同时申请 `visits` 时双方都改名，优先级与文件顺序不会让某一方独占。任一申请使用 `Error` 时，冲突会阻止输出。未知枚举值报 `AM272`。

`Members[].Unique` 记录 `OriginalName`、`Conflict`、`HostConflict`、`MixinConflict` 和 `Suffix`。`Isolate` 不申请原名，所以两个冲突标志均为假。以 `Name` 查看最终名称。见 [共存计划](Audit-v1.0.0-preview.1-Library.html) 和 [严格冲突](Audit-v1.0.0-preview.1-LibraryConflict.html)。

### 继承方法与原实现

- `[VirtualOverride("Price")]` 在目标上增加真正的 CLR 覆盖，要求基类已有可访问、未密封、签名一致的虚方法体。可在覆盖方法中直接调用同一槽的 `[Shadow("Price", SearchBaseTypes = true)]` 存根执行基类实现。同一目标上一个槽只能有一个提供方。
- `[Intrinsic]` 绑定 `MixinInterface` 普通方法。按接口方法名或显式名称查找宿主直接声明的实例方法。匹配时优先使用原实现，不存在时使用模组提供的非递归回退逻辑。
- `[Intrinsic(Displace = true)]` 保留原入口和虚分派。模组实现内部直接调用自身或对应 `Shadow` 时进入保存的原方法体。不得经共享辅助方法绕回入口。和同址替换或钩子互斥，详见[示例与失败条件](Members.zh-CN.md)。

### 合并边界

- 字段、辅助方法和处理器应分别声明角色。漏标、混用或引入未标记的编译器生成成员可能导致拒绝。插件中的其他代码应调用宿主公开接口，避免直接实例化或调用模板。
- 使用直接继承 `object` 的普通类。合并类不支持参数化构造器、自定义构造逻辑、显式静态构造器和异步或迭代器状态机。`AutoMerge = true` 允许普通宿主接收单层私有辅助类和受支持的同步闭包。增加实例字段要求非静态、自动布局的宿主类。显式布局、顺序布局与互操作结构不可追加实例字段。
- `[Unique]` 可以直接标记属性和事件。普通自动属性的后备字段、事件存储和访问器会独立隔离。不要同时给属性和后备字段标记角色。属性可以只读或带私有写入器。独立属性不接受索引器、`required`、`init`、按引用结果或可重写访问器。事件需要可见的委托类型和成对的 `add`、`remove`。
- 普通目标类上的 `[Unique]` 辅助方法可声明泛型参数、值参数、常见类型约束和一维数组。对泛型类型的闭合目标，仍只允许非泛型辅助方法。不支持 `allows ref struct`、`unmanaged` 和按引用签名。
- 对于外部引用，采用可公开访问的类型和成员。插件可以把复杂逻辑留在独立的公开帮助类中。保留被引用的 Mod 和依赖 DLL。合并方法中禁止把模板类型用于字段、形参、返回值、类型令牌或局部变量。例外是编译器为闭包生成的 `this` 存储。仅允许直接构造指向同一模板或其嵌套辅助类中匹配方法的委托，禁止裸函数指针。辅助方法不使用 `ref`、`out` 或指针签名。
- 合并会改变宿主的私有成员集合，可能影响依赖反射布局的序列化和存档工具。使用真实数据验证兼容性。对已织入的宿主不要重复织入。`Shadow` 调用同一个被注入的方法时仍会触发它的回调，需避免意外递归。

## 字段初始化与构造回调

下面的模板为 [Note](../samples/Notebook/App/Program.cs) 增加编辑历史。若使用无参构造器，`Note()` 会先调用 `Note(string)`。历史列表只创建一次。内层构造器返回时写入标题，外层返回时再写入 `auto`。

```csharp
using System;
using System.Collections.Generic;
using Astra.Mixin;
using Notebook;

[Mixin(typeof(Note), Id = "notebook.history")]
public class History
{
    [Unique] private readonly List<string> history = new();

    [Inject(Constructors.Instance, At.Return, ParameterTypes = new[] { typeof(string) })]
    private void Open(string title, CallbackInfo ci) => history.Add(title);

    [Inject(Constructors.Instance, At.Return, ParameterTypes = new Type[0])]
    private void MarkDefault(CallbackInfo ci) => history.Add("auto");

    [ModifyReturnValue(nameof(Note.Read))]
    private string Show(string value) => value + " " + string.Join(" > ", history);
}
```

### 写入顺序

1. `[Unique]` 实例字段的初始值写在直接调用基类的宿主构造器开头，先于宿主自己的字段初始值和 `base(...)`。因此基类构造器通过虚方法访问插件代码时，新增字段已就绪。委托给同类另一个重载的 `this(...)` 构造器跳过字段写入。多个直接调用基类的重载各有一份初始化代码。
2. 同一宿主的多个模板按 `Priority` 从大到小排列，同值时先比较配置中的插件顺序，再按 `Id` 做序号升序比较。模板内部按编译器生成的写入顺序执行。`Order` 仅影响处理器。`readonly` 会保留为 CLR 的 `initonly` 字段，引用所指对象仍可修改。
3. 静态字段在宿主原静态初始化逻辑之前写入。使用静态字段初始化代码或静态构造回调时，Astra 复用现有 `.cctor`，缺失时为该类型创建一个。它会清除该类型的 `BeforeFieldInit`，使首次实例化、调用静态方法或访问静态字段时能确保类型初始化。此举可能改变宿主原有的初始化时机。只使用实例初始化器不会主动改动这个标志。
4. 类型初始化由 CLR 协调，每个已加载的类型执行一次。独立的加载上下文拥有各自的静态状态。避免在静态初始化中等待其他线程或引入循环依赖。若初始化失败，后续使用该类型通常继续抛出 `TypeInitializationException`。对正常构造流程之外的对象复制或跳过构造器的反序列化，框架不会补跑初始化。

### 构造回调

| 目标 | 允许的写法 |
|---|---|
| `Constructors.Instance`，等价于 `".ctor"` | `[Inject(Constructors.Instance, At.Return)]`。有重载时用 `ParameterTypes` 精确选择。支持合并模板的实例回调，也可用公开静态回调配合 `CaptureInstance = true`。 |
| `Constructors.Static`，等价于 `".cctor"` | `[Inject(Constructors.Static, At.Return)] public static void Ready(CallbackInfo ci)`。不接收实例或目标参数。 |

两个目标都只开放不可取消的 `At.Return`，回调返回 `void`，最后一个参数为 `CallbackInfo` 或 `CallbackRef`。实例构造参数按入口值做浅快照，可全部接收或全部省略。回调跟随精确选定的构造器，每次正常返回执行一次，顺序沿用一般回调规则。构造器抛出异常时跳过该层回调。内层返回后外层仍可能失败，已经执行的回调不会回滚。只希望为对象创建状态时，优先使用字段初始化表达式。

### 表达式支持范围

可直接使用常量、字符串、`new()`、普通集合初始化、简单算术、静态工厂调用等。支持条件表达式、空值回退和普通局部临时值。每条路径必须在同一处写入该字段，不能向后跳转或进入另一个字段的赋值。`Shadow` 不允许赋初值。模板需要无参空构造器或编译器生成的构造器。显式静态构造器、任意构造方法体不会随模板转移。

遇到 `AM191` 时，可将条件、循环或异常处理放进普通的 `[Unique] static` 工厂。下例只在字段处保留一次静态调用。

```csharp
[Unique] private readonly List<string> history = CreateHistory();

[Unique]
private static List<string> CreateHistory()
{
    int capacity = Environment.ProcessorCount > 4 ? 16 : 4;
    return new List<string>(capacity);
}
```

[完整插件](../samples/Notebook/Journal/Journal.cs) 还用静态计数器分配连续编号。[实际报告](Audit-v0.6.0-Notebook.html) 展示每个重载及其写入顺序。

## 接口扩展

一个 Mod 能把公开接口添加到宿主类上。另一个 Mod 通过正常的 C# 接口调用使用该功能。示例使用原有的 [Ledger.Account](../samples/Ledger/App/Program.cs)。分成下面三个独立项目，宿主项目无需改动。

### 共享契约

把契约放进 [Ledger.Api](../samples/Ledger/Api/Ledger.Api.csproj)。这个独立类库不依赖宿主和框架。

```csharp
namespace Ledger.Api;

public interface IRewards
{
    int Visits { get; }
    int Claim();
}
```

### 提供接口的插件

```csharp
using Astra.Mixin;
using Ledger;
using Ledger.Api;

[Mixin(typeof(Account), Id = "ledger.rewards"), MixinInterface]
public sealed class Rewards : IRewards
{
    [Shadow("_points")] private int balance;
    [Shadow] private int Bonus(int visit) => throw new NotSupportedException();
    [Unique] private int visits;

    public int Visits => visits;
    public int Claim() => balance += Bonus(++visits);
}
```

`[MixinInterface]` 写在 Mixin 类上。冒号后列出要实现的接口。C# 编译器检查接口是否实现完整。织入器再用实际参与加载的接口 DLL 检查方法签名。`Claim` 与 `Visits` 的访问器已经是接口实现，无需 `[Unique]`。`balance` 仍然对应原有字段，`visits` 是每个账户自己的状态。整个提供方无需注入回调。

### 使用接口的插件

```csharp
using Astra.Mixin;
using Ledger;
using Ledger.Api;

[Mixin(typeof(Account), Id = "ledger.promo")]
public static class Promo
{
    [Inject(nameof(Account.Earn), At.Return, CaptureInstance = true)]
    public static void Apply(Account account, CallbackInfo<int> info)
    {
        if ((object)account is IRewards { Visits: < 2 } rewards)
            info.ReturnValue = rewards.Claim();
    }
}
```

`Account` 在编译时是密封类，还没有声明 `IRewards`。先将引用视为 `object`，运行时再做接口模式匹配。在当前加载上下文里匹配成功后，`rewards` 和 `account` 指向同一个对象。若提供方缺席，普通入账逻辑照常运行。消费方自己仍然引用 `Ledger.Api.dll`，需要一并部署。不要把已经在另一加载上下文创建的同名接口类型拿来强制转换。

### 按前缀实现接口

也可以在特性中指定接口与前缀，模板本身无需在 C# 类声明中实现接口。[借阅插件](../samples/Library/Loans/LoanTracker.cs) 使用下面的映射。

```csharp
[Mixin(typeof(Shelf), Id = "library.loans")]
[MixinInterface(typeof(ILoans), Prefix = "Loans_")]
public sealed class LoanTracker
{
    [Unique(Conflict = UniqueConflict.Rename)] private int visits;

    [Inject(nameof(Shelf.Loan), At.Return)]
    private void OnLoan(CallbackRef<bool> result)
    {
        if (result.ReturnValue) visits++;
    }

    private int Loans_Read() => visits;
    private int Loans_get_Item(int multiplier) => visits * multiplier;
}
```

`Loans_Read` 对应 `ILoans.Read()`。属性和索引器按 CLR 访问器名匹配，例如 `Loans_get_Item` 对应 `this[int]` 的读取，写入则用 `Loans_set_Item(int index, int value)`。方法必须是有方法体的非虚实例方法，可为私有。参数和返回值必须与契约完全一致。宿主经 `ILoans` 访问新增实现，原有同名方法保持原状。

对 `int Total { get; }` 也可直接写 `private int Loans_Total { get; set; }`，对事件可以写 `private event Action Loans_Changed`。多出的访问器必须为私有。不要同时写 `Loans_get_Total()` 与 `Loans_Total` 的 getter。二者同时命中会报 `ASA026` 或 `AM181`，织入诊断会列出候选。

每个指定的接口使用一条带非空前缀的特性。可以并用一条无参 `[MixinInterface]` 为 C# 类声明中的接口提供常规实现。父接口沿用子接口的前缀，同一个父接口不能同时使用两种前缀或两种实现方式。重复指定接口或前缀配置有误报 `AM274`，缺少契约方法或签名错误报 `AM181`。`Interfaces[].Prefix` 在常规实现中为 `null`。

### 接口约束

- 仅在非静态普通宿主类上添加公开的顶层普通接口或闭合泛型接口。不同类型实参分别绑定。支持多个接口、继承、空标记接口、方法重载、自动属性、手写属性、事件和手写索引器访问器。接口成员应是抽象的实例方法，参数和结果按值传递。
- 可用普通的公开实现，或显式写成 `int IRewards.Claim()`。多个接口可以共用一个实现。即使宿主已有同名公开方法，接口调用也指向独立生成的私有实现。调用者应通过接口访问属性，宿主的公开属性列表不会自动增加同名项。
- 不使用默认接口方法、静态成员、字段、`init`、泛型方法、可重写实现或 `ref` 签名。实现方法不能再充当注入处理器、`Shadow`、`Unique` 或 `Overwrite`。需要共享代码时抽取一个 `[Unique]` 辅助方法。
- 若原宿主、基类或其他 Mod 已提供同一个接口，规划会失败。同名接口的程序集身份也参与匹配。两个子接口共同继承的父接口应由同一个模板提供，避免重复注册。
- `plan --json` 的 `Interfaces` 数组列出接口所在程序集及每个方法到实际私有实现的映射。[示例报告](Audit-v0.5.0-Rewards.html) 可直接查看。

## 完整方法替换

下面的第三个 Mod 把宿主原有的 `Bonus(int)` 计算方法换成三倍奖励。上面的 `Shadow` 调用会使用替换后的方法。

```csharp
using Astra.Mixin;
using Ledger;

[Mixin(typeof(Account), Id = "ledger.rate")]
public sealed class Rate
{
    [Overwrite("Bonus")]
    private int Triple(int visit) => 3 * visit;
}
```

1. 默认按声明名选择方法。也可用 `[Overwrite("实际名称")]` 起别名。宿主须直接声明这个普通同步方法，静态性、参数顺序、参数类型及返回类型都须一致。重载按完整签名区分。
2. 宿主保留原有方法声明、可见性和虚方法分派。只替换方法体，原先的逻辑和异常处理区域随之移除。可使用 `Shadow` 和 `Unique` 来读取状态或调用辅助逻辑。即使没有其他处理器，替换也能单独生效。
3. 同一个目标方法最多允许一次 `Overwrite`，并独占该方法。若其他插件或同一模板还在该方法中声明了整方法包装、入口、返回或指令级注入，会以 `AM184` 阻止执行。优先级无法消除冲突。不同重载、其他方法中的调用点和正常的 `Shadow` 绑定可以共存。
4. `Shadow` 指向最终方法，没有保存旧方法体。直接通过另一个别名调回正在替换的方法会触发 `AM186`。有意递归可使用替换方法自身的名称。间接递归依然需要作者检查。如果希望保留原始行为，可以在方法上用 `Inject`、`ModifyReturnValue`，或在调用方用 `WrapOperation`。
5. 不替换构造器、属性访问器、同步锁定方法、泛型方法、异步状态机、按引用签名或原生实现。升级宿主后，即使该方法被完整替换，原始方法体的变化也会提示复核。

## 同一次编译内复用成员

```csharp
using Astra.Mixin;

[GenerateMixin]
public class HasCounter
{
    private int _count;
    public int Increment() => ++_count;
}

[AddMixin(typeof(HasCounter))]
public partial class First {}

[AddMixin(typeof(HasCounter))]
public partial class Second {}
```

每个目标实例都有自己的字段。源类型必须只声明一次、带有 `GenerateMixin`，目标必须是 `partial`。两者都是当前编译中的顶层普通非泛型、非静态类。支持字段、普通属性和方法。可以传入多个源类型，也可以重复使用 `AddMixin`。

生成器按完整限定名构造稳定文件标识。目标中已有同名成员、两个源贡献同名成员或源中使用同名重载时，当前版本保守地报 `ASG002`。复制成员时，生成器沿用源文件里生效的条件分支，并对能解析的普通类型简名补上限定名，以减少目标命名空间里的同名类型干扰。成员按源语法移入目标类，不会自动重绑定构造器、私有外部依赖、基类语义或泛型约束。含上下文相关语义的代码应抽成普通函数并显式调用。跨 DLL 的同名类型不会合并。

## 访问实例与静态成员

```csharp
using Astra.Mixin;

public sealed class Box
{
    private int _count = 10;
    private static int _rate = 2;
    private int Scale(int n) => _count * _rate + n;
    private static int Multiply(int n) => n * _rate;
}

public static partial class BoxAccess
{
    [Accessor("_count")] public static partial int Count(Box self);
    [Accessor("_count")] public static partial void SetCount(Box self, int n);
    [Invoker("Scale")] public static partial int Scale(Box self, int n);

    [Accessor(typeof(Box), "_rate")] public static partial int Rate();
    [Accessor(typeof(Box), "_rate")] public static partial void SetRate(int n);
    [Invoker(typeof(Box), "Multiply")] public static partial int Multiply(int n);
}
```

新对象的 `Count` 为 10。调用 `SetCount(box, 15)` 后，`Scale(box, 4)` 得到 34。`SetRate(3)` 修改的是全类型共享的值，随后 `Multiply(4)` 得到 12。多线程读写共享字段时应由应用提供同步。

| 声明 | 实例成员 | 静态成员 |
|---|---|---|
| `Accessor` 读取 | `T Get(Box self)` | `T Get()` |
| `Accessor` 写入 | `void Set(Box self, T value)` | `void Set(T value)` |
| `Invoker` 调用 | `R Call(Box self, …)` | `R Call(…)` |

- 生成器使用 CLR 的 `UnsafeAccessor`。桥接类须为顶层 `static partial class`，桥接方法须为 `public static partial`，参数按值传递。声明类须是普通非泛型引用类。静态成员用 `typeof(Box)` 指定声明类，CLR 桥接仍需要这个类型的形参，因此不接受 C# 的 `static class` 作为声明类。
- 显式成员名称优先，签名精确匹配声明类上的字段或方法。只读字段仅支持读取。常量、`volatile` 字段、引用返回和泛型方法不在支持范围内。
- `ASG003` 检查声明形状，`ASG006` 检查编译期可见的字段，`ASG007` 校验完整元数据中 `Invoker` 对应的方法名、静态模式、输入和结果。引用程序集可能省略私有成员。使用织入器时，会在映射后对处理器静态可达的宿主桥接检查实际成员。升级后字段变成只读或方法签名失效时会收到 `AM313`。
- 生成代码也能独立使用。独立调用不会经过织入检查，缺失成员可能导致 `MissingFieldException` 或 `MissingMethodException`。请优先使用公开契约，仅访问有权扩展的程序。见 [Twin 的静态桥接](../samples/Twin/Rules/Rules.cs)。

### 名称推导和构造器工厂

```csharp
public static partial class InventoryAccess
{
    [Accessor] public static partial int GetCapacity(Inventory inventory);
    [Accessor] public static partial void SetCapacity(Inventory inventory, int value);
    [Accessor] public static partial bool IsOpen(Inventory inventory);
    [Invoker] public static partial void CallRefresh(Inventory inventory);
    [Invoker(typeof(Inventory))] public static partial int InvokeDefaultSize();
    [Invoker(Constructors.Instance)] public static partial Inventory Create(int capacity);
}
```

去掉读取前缀 `Get`、布尔读取前缀 `Is`、写入前缀 `Set` 或调用前缀 `Call`、`Invoke` 后，后缀必须大写开头。候选包含原后缀、首字母小写形式，字段还包括 `_camelCase`。布尔读取另检查 `IsOpen`、`isOpen`、`_isOpen` 形式。只有一个签名匹配才生成。无法唯一确定时用显式成员名，例如 `[Accessor("_capacity")]`。部署映射使用生成器选定的成员，不会根据发布版重新猜名。

实例构造器必须显式指定 `Constructors.Instance`，返回具体类，参数与构造器逐项一致，没有接收者。也可显式指定 `[Invoker(typeof(Inventory), Constructors.Instance)]`。通过正常构造器完成初始化。见[生成器测试](../tests/Astra.Mixin.Tests/MultiTargetChecks.cs)和[部署名验证](../tests/Astra.Mixin.Tests/RefmapChecks.cs)。

## 名称映射与 Refmap

如果只使用开发时的名称，保持原有配置即可。若宿主的同一个类型在发布版里改了名字，可给插件增加一份名称表。完整流程见 [Station](Release-v0.15.0.md)。

### 编译插件

插件引用开发程序集，并通过本地 `Astra.Mixin` 契约包获得源生成器。在项目中声明额外文件，文件后缀为 `.astra-map.json`。

```xml
<ItemGroup>
  <AdditionalFiles Include="*.astra-map.json" />
</ItemGroup>
```

契约包随附 [MSBuild 目标](../src/Astra.Mixin/build/Astra.Mixin.targets)，正常构建时会在 `obj` 下记录显式映射文件名和 SHA-256。删除最后一张表或复制时间戳较旧的表也会触发重新编译。使用源码工程引用时，参照 [车站插件工程](../samples/Station/Promo/Station.Promo.csproj) 同时引用生成器并导入此目标。

下面是 [车站插件的名称表](../samples/Station/Promo/ship.astra-map.json)。每个文件声明一个环境。文件名可自选，环境取自 JSON。

```json
{
  "format": 1,
  "environment": "ship",
  "types": [{
    "assembly": "Station.App",
    "source": "Station.TicketDesk",
    "target": "Shipping.K",
    "fields": [{ "source": "Rate", "target": "a" }],
    "methods": [
      { "source": "Quote", "parameters": ["System.Int32"], "target": "b" },
      { "source": "Quote", "parameters": ["System.String"], "target": "c" },
      { "source": "Discount", "target": "d" }
    ]
  }]
}
```

- `environment` 区分大小写，长度为 1 至 80。首字符为 ASCII 字母或数字，其余可再使用 `.`、`-`、`_`。同一插件每个环境只能声明一次。
- `assembly` 是开发和部署双方共用的程序集简单名。类型名含命名空间，成员名不带限定。只改成员名时可让类型的 `source` 和 `target` 相同。可省略空的 `fields` 和 `methods`。
- 开发程序集必须实际提供被查询成员的元数据。只包含公开 API 的引用程序集可能缺少私有字段。需要映射私有字段时，请引用能看到该字段的实现程序集。
- `parameters` 在方法名唯一时可省略，空数组表示无参数。对选中的重载名，要列出全部重载，包括保持原名的重载。方法按参数列表分开，静态性、返回值和字段类型从开发端读取。重复目标签名会引发诊断。
- 普通框架类型写成 `System.Int32`、`System.String[]`，其他类型带程序集简单名，如 `[Station.App]Station.TicketDesk`。请使用开发端的名称。转换时连同签名中的类型一起查表。
- 生成器输出的完整表包含 `mod`、字段的 `type` 和 `static`，以及方法的 `parameters`、`returns` 和 `static`。用 `refmap` 命令导出后即可作为外部映射输入。上方精简的编译输入缺少这些信息，直接交给 `--refmap` 会得到 `AM290`。

### 选择环境

| 操作 | 行为 |
|---|---|
| 默认 | 使用原插件字节和开发名称，不读取内嵌映射 |
| `--environment ship` | 对有内嵌表的活动插件选择 `ship`。没有任何内嵌表的插件保持原样。已有其他表却缺少指定环境，或整批没有一张可用表时，返回 `AM291` |
| `--refmap 文件` | 按 `mod` 指定活动插件程序集简单名，优先使用外部完整表。省略环境时从表中推断，同批其他插件按这个环境查找内嵌表。可重复提供不同插件的文件。环境冲突或同一插件出现两次会失败 |
| `refmap 插件.dll [--environment ship] [--out 新文件]` | 只读取并导出内嵌表。仅有一张时可省略环境，默认写到标准输出。文件已经存在时拒绝覆盖 |

`plan`、`audit`、`run`、`weave` 均可搭配 `--profile` 或显式插件使用。使用 `locals` 时直接给出当前宿主的真实类型和方法名。`resolve` 只解析配置。

```csharp
using Astra.Mixin.Weaver;

string json = Refmaps.Extract("Station.Promo.dll", "ship");
var request = new WeaveRequest("Station.App.dll", ["Station.Promo.dll"], [])
{
    MappingEnvironment = "ship"
};
var image = MixinWeaver.Weave(request);
foreach (var row in image.Refmaps.Single().Entries)
    Console.WriteLine($"{row.Source} -> {row.Target}");

// 将已复核的完整外部表用于同一环境。
var upgraded = request with { RefmapPaths = ["upgrade.refmap.json"] };
```

### 查找和改写范围

- 在插件副本上转换 `typeof`、普通字段及方法引用、处理器参数和返回类型、目标选择器、`AlsoTarget`、`AlsoAt`、切片边界、`Shadow` 的别名与前缀、`Overwrite` 以及生成的访问器和调用器。显式指定基类的 `Shadow` 请为 `DeclaringType` 提供对应映射。
- `nameof` 编译后只剩名字。多个重载共享一个名字时，为宿主目标设置 `ParameterTypes`，为被调用方法设置 `CallParameterTypes`，切片边界使用 `FromParameterTypes` 和 `ToParameterTypes`。无法唯一选择时返回 `AM294`。`Require = 0` 不会放宽已声明映射的有效性检查。
- 只转换声明的名称，未列出的成员保留原名。普通字符串、反射查询、配置内容、自定义注入点内部逻辑、独立辅助库不随插件改写。宿主与插件原文件均保持不变。导出目录包含适合目标环境的插件副本，切换环境时请从原插件重新开始。
- 当前支持同程序集简单名下的非泛型类、普通字段和非泛型普通方法。嵌套类型在映射里使用 CLR 的 `+`。例如 `Dev.Meter+Cart → Ship.Z+C` 要求同时显式列出 `Dev.Meter → Ship.Z`，不能把成员移到别的外层类型。签名使用简单 CLR 类型或一维向量，不支持泛型签名、指针、按引用参数、构造器改名或程序集改名。映射不会放宽私有访问、只读写入或签名规则。

## 插件配置与清单

应用使用一份配置选择插件。每个插件有一份清单，描述一个入口 DLL 和其中的所有 Mixin 类。命令行、Weaver 和审计共用相同的解析规则。传入 `--profile` 时只处理清单选中的入口，仍可重复使用 `--lib` 添加托管依赖搜索目录。仅需显式指定 DLL 时可以继续使用 `--mod` 和 `--mods`。这两种模式互斥。

### 配置文件

```json
{
  "schema": 1,
  "plugins": ["scale/astra.mod.json", "tariff/astra.mod.json"],
  "features": ["billing"],
  "disabled": []
}
```

- `schema` 和 `plugins` 必填。`plugins` 中每项为相对配置文件所在目录的 JSON 路径。用 `/` 分隔目录，禁止绝对路径、空段、`.`、`..` 和反斜杠。配置文件可从任意工作目录传入。只引用可信的本地文件。
- `features` 列出开启的功能，`disabled` 列出整个禁用的插件 ID。二者默认为空数组，名称不得重复或拼错。所有清单中出现的 `feature` 构成功能名集合，同名开关由不同插件共享。
- 两类输入均采用 JSON，字段名区分大小写，不接收未知字段、重复属性、注释和尾逗号。插件 ID 与功能名允许一个或多个用点分开的片段，每段以小写 ASCII 字母开头，其余字符可为小写 ASCII 字母、数字和连字符。可以用 `PluginProfile.IsValidId` 预检。
- 禁用的插件仍须有可读、格式正确的清单。只有存在生效规则的插件才需要入口 DLL。`plugins` 允许空数组。

### 插件清单

下面是一个有条件的计费插件，依赖 `pulse.scale`。前一个示例中另一份清单可参考 [scale.json](../samples/Pulse/Profiles/scale.json)。

```json
{
  "schema": 1,
  "id": "pulse.tariff",
  "name": "分路计费",
  "version": "1.0.0",
  "assembly": "Pulse.Tariff.dll",
  "requires": { "pulse.scale": { "min": "1.2.0", "maxExclusive": "2.0.0" } },
  "mixins": [{ "id": "pulse.tariff", "feature": "billing" }]
}
```

| 字段 | 规则 |
|---|---|
| `schema`、`id` | 必填。格式版本为整数 1。每个插件 ID 在配置内唯一 |
| `version` | 必填。清单声明的插件版本供依赖检查使用，独立于程序集版本与契约版本 |
| `name` | 可选显示名，缺省取插件 ID |
| `assembly` | 必填。与清单同目录的单个 DLL 文件名。文件名去掉扩展名后须与程序集简单名精确相同。入口简单名忽略大小写后不能重复 |
| `requires` | 必需依赖。当前插件生效时，每个依赖都必须生效且符合版本约束 |
| `optional` | 可选依赖。对方未生效时跳过，对方生效时检查版本并参与排序。同一 ID 只能声明一种依赖 |
| `before`、`after` | 插件 ID 数组。仅在两端都生效时添加先后约束。允许缺席的目标，不自动启用插件 |
| `mixins` | 必填非空数组。入口 DLL 中每个 `[Mixin]` 类各一条，包含条件未满足的类。类 ID 使用 `[Mixin(..., Id = "...")]`，缺省为 `程序集简单名/类型全名`。同一清单内不可重复。跨插件只检查实际生效的类是否冲突 |

版本采用无前导零的三个非负整数 `major.minor.patch`，每段最大值为 `2147483647`。按数字逐段比较，例如 `1.10.0` 高于 `1.9.0`。`min` 含下界，`maxExclusive` 不含上界。可省略任一边界，`{}` 表示接受任意受支持版本。暂不支持预发布后缀、通配符或同一插件的多版本选择。

### 启用条件

每条规则的 `id` 必填。可增设 `feature`、`whenPlugin`，同时出现时必须都满足。`whenPlugin` 引用的插件要在本清单的 `optional` 或 `requires` 中声明。例如 [Stats](../samples/Pulse/Profiles/stats.json) 用 `optional` 声明 Guard，再用 `whenPlugin` 控制统计规则。禁用 Guard 后 Stats 自动跳过。

| `MixinDecision.Status` | 对应原因，按表中顺序判定 |
|---|---|
| `Disabled` | 整个插件在 `disabled` 中 |
| `FeatureOff` | 这条规则所需的功能未开启 |
| `PluginAbsent` | `whenPlugin` 指向的插件没有生效 |
| `Active` | 当前规则会进入织入规划。具体目标还要经过签名、命中数与冲突检查 |

只要一个 Mixin 生效，插件就生效。先启用不等待其他插件且满足功能条件的规则，再沿 `whenPlugin` 传播。只有相互等待的规则无法自我启用。之后检查生效插件的所有依赖。希望在缺少依赖时阻止启动，应在无 `whenPlugin` 的规则所属插件上用 `requires`。仅希望关闭联动时可用 `optional` 和 `whenPlugin`。

依赖提供方先于使用方。与 `before`、`after` 合并排序，多个可选的下一项按插件 ID 的序号升序选取。`Plugins` 按插件 ID 排列以便对比，`LoadOrder` 才是实际规划顺序。它影响同阶段同优先级、同 `Order` 的处理器，以及同优先级的字段初始化。CLR 仍按自身规则加载程序集并运行静态构造器。不会跨阶段搬动处理器，也不会用加载顺序解除互斥冲突。

### 从代码读取配置

```csharp
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

var file = "demo/pulse/profile/standard.json";
var preview = PluginProfile.Resolve(file);
Console.WriteLine(string.Join(" -> ", preview.LoadOrder));

var request = new WeaveRequest("demo/pulse/Pulse.App.dll", [], []) { ProfilePath = file };
var result = MixinWeaver.Weave(request);
Console.WriteLine(result.Profile!.ToJson());
using var runtime = new MixinRuntime(result);
return await runtime.RunAsync();
```

`PluginProfile.Resolve` 和 `resolve profile.json [--json]` 只读取 JSON，无法确认 DLL 是否存在、内部版本或处理器能否织入。`MixinWeaver.Weave` 与 `MixinWeaver.Audit` 各自重新读取配置，核对实际入口和每个 Mixin ID。要执行和基线对照过的同一份映像，请对 `result.Snapshot()` 调用 `CompareTo` 并在通过后复用 `result`。`ProfilePath` 非空时 `ModPaths` 必须为空。

当所有清单都通过结构校验后，`MixinWeaver.Audit` 和 `audit --profile` 会在同一次检查中列出未激活的必需依赖（`AM242`）、生效依赖的版本不匹配（`AM243`）和排序环（`AM244`）。读取失败、重复标识、非法版本等会先行终止。`resolve`、`plan`、`run`、`weave` 仍在发现首个阻塞错误时停止。

依赖检查失败时，`Status` 为 `Blocked`，`Profile` 为空，`HookCount` 为零，`ComparedToBaseline` 为假。`Findings` 中的 `Mod` 指向提出依赖要求的程序集，循环涉及多个插件时没有单独的 `Mod`。可在 `Message` 中查看清单相对路径。自动化请按 `Code` 与结构化字段判断，提示文案可随版本调整。

检查进入织入阶段后，`Findings[].Participants` 只包含互斥声明。用 `Assembly` 和 `Id` 分别关联 `Profile.Plugins[].Assembly` 与 `Mixins[].Id`。只需观察调用链时读取 `Sites[].Chain`。文本和 HTML 会将冲突归属到配置中的插件，汇总当前直接或间接需要它的其他启用项，最多列出八个并标记剩余数量。可选依赖与排序关系不计入此数。依赖者可能也会随开关变化，必须在修改后复查。参见[商店演练](Release-v1.0.0-preview.3.md)。

同一个入口内的条件只控制 Mixin 参与规划，实际载入的是完整程序集。若剩余代码仍直接引用被关闭的插件程序集，静态依赖检查将以 `AM246` 停止。需要真正可移除的集成时，将依赖对方类型的逻辑放进单独的入口 DLL。条件开关不提供代码隔离。

## 计划与升级检查

在已验证的原始宿主上使用 `plan` 的 `--out baseline.json` 选项，或保留 `weave` 导出的 `astra-plan.json`。两者都能用作基线。`--out` 写入全新的 UTF-8 文件，若目标已存在则返回 1。只传 `--json` 输出到标准输出，同时指定 `--out` 时只写文件。`audit --json` 输出的是检查结果，不能直接充当基线。当前输出 `SchemaVersion = 21`，仍可直接读取 17 至 20。其他格式、数据不一致或将新版语义伪装成旧格式时返回 `AM160`。请保留旧计划，核对新结果后再单独批准新基线。

下面的代码在应用内保存并检查计划。实际项目中将保存和复核分别放在两个版本上执行。保存前应确认该版本的业务测试已经通过。

```csharp
using Astra.Mixin.Weaver;

var request = new WeaveRequest("Example.dll", ["Discount.dll"], []);
var knownGood = MixinWeaver.Weave(request);
File.WriteAllText("known-good.json", knownGood.Snapshot().ToJson());
```

升级时用 `MixinWeaver.Audit` 汇总可独立定位的错误。检查过程不启动宿主或调用注入处理器，不导出程序集。检查时会执行显式注册的服务、配置插件与注入点扩展。缺少依赖等基础错误可能使后续处理器无法解析。此时 `Blocked` 报告中的清单可能不完整，修复后要重新检查。

```csharp
var baseline = PlanSnapshot.Parse(File.ReadAllText("known-good.json"));
var report = MixinWeaver.Audit(request, baseline);
Console.WriteLine(report.ToJson());
```

在准备执行的引导程序里，最好对同一次织入的结果完成检查和加载，避免检查之后再次从磁盘读取已经变化的宿主或 Mod。

```csharp
var candidate = MixinWeaver.Weave(request);
var check = candidate.Snapshot().CompareTo(baseline);
if (check.Status != AuditStatus.Ready)
    throw new InvalidOperationException(check.ToJson());
using var session = new Astra.Mixin.Runtime.MixinRuntime(candidate);
await session.RunAsync();
```

| 检查字段 | 含义 |
|---|---|
| `Environment` | 宿主端、公开标记、显式服务和配置插件、服务提供的注入点、逐目标判断及原因。复核 `AM326` 和 `AM327` |
| `Refmaps` | 每个已转换插件的 `Mod`、`Environment`、转换前后的 `OriginalSha256` 和 `OutputSha256`、规范化映射摘要 `MappingSha256`、展开后的 `Entries`。计划中的 `Mods[].Sha256` 指向实际运行的插件副本。比较时，原插件变化由 `AM162` 标记，环境或映射变化由 `AM296` 标记 |
| `Profile` | 配置、插件版本、依赖、条件判定及加载顺序。显式 DLL 模式为 `null`。清单、功能或顺序变化以 `AM248` 提示复核，即使 DLL 字节相同 |
| `ComparedToBaseline` | 是否实际对照了保存的计划。单独检查当前组合、或在比较前就失败时为 `false` |
| `Status` | `Ready` 可通过，`Review` 需要复核，`Blocked` 有硬错误 |
| `Findings` | 诊断编号、严重程度、消息与已知的程序集、目标、插件、处理器或位置。可比较时包括 `Before` 与 `After` |
| `Findings[].Participants`、`Resolution` | 互斥冲突列出参与方和处理建议。现有宿主占用接口时该条 `Role` 为 `Host`，`Id` 为空。其他诊断的参与方列表为空 |
| `Sites` | 按目标程序集、方法、原始 IL 偏移分组，`Chain` 按调度顺序列出参与者。`Conflict` 标识同一位置多个 `Redirect` |
| `Selections` | 每个主目标和附加目标一行，含独立的 `Signature`、解析后的 `Target`、候选数、选中数、数量约束和所属组。`Target` 为空表示方法缺席，有值但 `Selected` 为零表示没有选中位置 |
| `Groups` | 每组的作用域、名称、上下限、已绑定数 `Matched` 和候选目标总数 `Total`。组或绑定变化触发 `AM198` 复核 |
| `Operation`、`ArrayType`、`ArrayContext` | `Hooks` 和审计的 `Sites[].Chain` 区分内部调用、字段、创建、数组读写。数组位置额外记录带程序集的数组类型，以及变换是否接收数组和下标。整方法包装使用 `Point = WrapMethod` |
| `CapturedLocals` 与 `ModifiedArguments` | 在 `Hooks` 和审计的 `Sites[].Chain` 中列出捕获槽位及类型、`ModifyArgs` 的有序实参类型。单实参变换仍使用 `ArgumentIndex` |
| 计划中的 `Targets[].CaptureStores` | 每个被捕获槽位的原始写入偏移与附近表达式。与基线相比发生变化时提示 `AM165` |
| 计划中的 `Targets` | 每个目标方法的原始方法体指纹、局部变量类型列表和选中位置的指令上下文 |
| 顶层 `Members` | 每条成员声明的来源、类别、目标程序集、类型、最终名称、静态性、只读性及被映射方法的原始 IL 指纹。`Hooks[].Members` 仍表示指令级命中的成员 |
| 顶层 `Interfaces` | 接口所属程序集、完整名称、目标类、实现者和 `Slots` 分派映射。空标记接口也会单独记录 |

所有计划均包含 `Refmaps`、`Hooks`、`Targets`、`Members`、`Interfaces`、`Constructors`、`Selections` 和 `Groups`。没有对应操作时使用空数组。`Hooks` 只包含实际生效的处理器与目标方法组合，同一处理器可能有多行。`Hooks[].Merged` 为 `true` 表示该回调合并进宿主，缺省表示外部调用。`AM176` 要求复核成员映射、只读性或映射与覆盖的原始方法体变化。`AM185` 表示接口或其分派关系变化。指纹只覆盖被检查的方法本身。

`Members[].Kind` 的 `UniqueProperty` 和 `UniqueEvent` 描述元数据行。`UniqueField` 表示实际存储，访问器各自以 `InterfaceMethod` 或 `UniqueMethod` 出现。`IsStatic`、访问器签名与声明需要一致。

`Members[].HasInitializer` 表示编译器生成了需要迁移的字段赋值。`Constructors` 按目标类型列出相关的实例构造链或静态构造器。`Kind` 区分直接调用基类的 `Root`、同类委托 `Delegating` 和 `Static`。`Calls` 给出实际的委托或基类签名。`Synthesized` 标记新建的静态构造器，`BeforeFieldInit` 标记要清除的原始类型标志。`Initializers` 按写入顺序列出插件与源字段，同一模板的同类字段共享原始初始化方法体的哈希。构造器、链路、顺序或初始化方法体变化会产生 `AM193`。见 [更改委托关系后的报告](Audit-v0.6.0-ConstructorChange.html)。

仅对比相同名称的宿主。程序集中无关方法变化通常只会产生提示。目标方法体、局部变量布局、处理器声明、插件二进制或依赖集合的变化需要复核。加载器无法证明相同 IL 仍有相同的业务含义，例如被调用方法、配置或外部数据可能单独改变。请保护好基线文件，业务测试通过后再另存新基线。

### 如何读冲突报告

`AM165`、`AM166`、`AM167` 会在 `Resolution` 中给出复核建议。有偏移时按程序集、完整方法签名和偏移定位当前绑定。没有偏移时按方法定位，并按插件、Mixin ID 和处理器签名去重。恰有一个处理器时，`Mod`、`Id`、`Handler` 标出它的身份。多个处理器共享时这三个字段留空，建议中最多展示五项。完整列表请用相同条件关联 `Sites[].Chain`，不要解析提示文本。这些变化不会产生冲突参与方。见[实际接收端升级报告](Audit-v1.0.0-preview.2-Serilog.html)。

`AM111` 的重复 ID、`AM134` 的多个重定向、`AM182` 的接口所有权和 `AM184` 的整方法独占冲突会附带参与方。每条记录包括程序集 `Assembly`、Mixin ID、角色 `Role`、成员或类型 `Member`，以及适用的 `Priority` 与 `Order`。`Resolution` 给出处理建议，框架不会按优先级自动禁用插件。

以 [Parcel 的两个重定向](Audit-v1.0.0-preview.1-Conflict.html) 为例，`Sites[].Chain` 列出该位置的五个处理器，`Findings[].Participants` 只列出两个争用同一位置的 `Redirect`。接口或整方法冲突可能没有单个 IL 偏移。自动化检查应读取 `Status` 和 `Findings`，只统计 `Sites[].Conflict` 会遗漏上述问题。

## 导出前验证

`weave` 可选用本地安装的可信 ILVerify 可执行文件。示例使用 .NET 11 工具，若要通过 NuGet 安装需要可用的包源。常规运行和普通导出无需安装此工具。

```sh
dotnet tool install dotnet-ilverify --version 11.0.1 --tool-path .verify
dotnet cli/Astra.Mixin.Cli.dll weave demo/pulse/Pulse.App.dll --mods demo/pulse/mods --verify-il .verify/ilverify --out verified-pulse
dotnet verified-pulse/Pulse.App.dll
```

Windows 上把工具路径改成 `.verify/ilverify.exe`。可以同时传 `--baseline pulse.json`。优先检查输入和基线，检查通过后写临时目录，调用验证器检查全部导出 DLL，包括宿主、插件、契约和复制的依赖。成功后整体移动到新的输出路径。原有输出目录不会被覆盖。

| 结果 | 命令退出码 | 表现 |
|---|---:|---|
| 通过 | 0 | 发布完整目录 |
| 路径错误、工具不存在或无法启动 | 1 | 提示文件或进程错误 |
| 基线需要复核 | 3 | 在调用验证器之前停止 |
| 验证器返回非零 | 2 | 保留工具输出并提示 `AM230`，清理临时目录 |

验证器独立运行，只传入本地可信程序的路径。`ILVerify` 会拒绝一部分运行时允许但无法静态验证的操作，例如某些 `stackalloc`。出现 `AM230` 时请先定位报告中具体的程序集和方法，检查原始版本上是否也能复现。通过静态验证无法保证插件行为或业务结果正确。

## 作为库嵌入

引导程序引用 `Astra.Mixin.Runtime`。把宿主和 Mod 保持为独立 DLL，只在新加载上下文中取回宿主类型，避免直接将它转换成默认上下文中的同名类型。

```csharp
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

var result = MixinWeaver.Weave("demo/Shop.dll", "demo/mods/Discount.dll");
foreach (var hook in result.Hooks)
    Console.WriteLine($"{hook.Id} -> {hook.Target} ({hook.Point})");

using var runtime = new MixinRuntime(result);
return await runtime.RunAsync("4");
```

有其他依赖目录时，使用 `WeaveRequest` 重载。以下代码从完整包根目录执行。

```csharp
using System;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

var request = new WeaveRequest(
    "demo/market/Market.App.dll",
    ["demo/market/mods/Market.Promo.dll"],
    ["demo/market/lib"]);
var plan = MixinWeaver.Weave(request);
foreach (var hook in plan.Hooks)
    Console.WriteLine($"{hook.TargetAssembly} / {hook.Target}");
foreach (var dep in plan.Dependencies)
    Console.WriteLine($"{dep.Image.Name} {dep.Version} woven={dep.Woven}");

using var runtime = new MixinRuntime(plan);
return await runtime.RunAsync("4");
```

- `Host` 保留入口程序集。只修改业务库时，入口映像和原始文件逐字节相同。`Mods` 包含显式指定或配置选中且生效的入口插件。
- `Dependencies` 包含用户程序静态引用的其他托管程序集，按简单名稳定排序。`IsHostLibrary` 表示从入口可达，`Woven` 表示本次改写。`Image.Sha256` 对应输出字节，`OriginalSha256` 对应原始字节。运行时共享的 .NET 基础库和 Astra 契约由框架提供。
- 各目标按所引用的程序集与完整类型名定位。仅插件使用的辅助库随计划加载，不能作为宿主注入目标。`Id` 在整批插件内唯一。
- 原来的 `Weave(string, params string[])` 和 `MixinRuntime.Load` 仍可用。相邻目录和可解析的依赖清单参与查找。`LibraryDirectories` 与 CLI 的 `--lib` 等价。

只需运行时可使用 `MixinRuntime.Load(hostPath, modPath1, modPath2)`。对类库通过 `runtime.Host` 取得 Assembly，查询公开类型。`Dispose` 发起卸载，回收还取决于外部对类型、对象、委托、后台线程和事件的引用。插件要自行清理这些引用。此版本没有同一加载上下文内的热替换。

每次创建运行时时，Astra 为同一目录中没有 `.deps.json` 的组件共用一个依赖解析器。有清单的组件各自保留解析器，按原顺序查找。已纳入计划的托管依赖优先使用内存快照。需要动态加载的文件仍需自行部署。该优化不提供同一上下文中同名依赖的多版本隔离。
