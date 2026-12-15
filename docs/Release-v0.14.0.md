# Astra Mixin 0.14.0 · 局部变量、强类型常量和操作重定向

[快速开始](../README.md) · [Java Mixin 对照](MixinParity.md) · [公开 API](PublicAPI.md) · [诊断与验证](Engineering.md#错误定位)

一张订单里，商品金额和包装费都是 `int`。如果只想给包装费加 2 元，应当选择哪个变量？这一版可以按类型和序号选择局部变量，列出每处读写前后仍在使用的值。`ModifyConstant` 扩展到五种类型，`Redirect` 增加字段和一维数组元素读写。核心工程仍为六个。

## 先跑咖啡订单

解压完整包，在根目录用 .NET 11 运行时执行以下命令，无需联网。

```sh
dotnet demo/roastery/Roastery.App.dll
dotnet cli/Astra.Mixin.Cli.dll locals demo/roastery/Roastery.App.dll Roastery.Order::Prepare
dotnet cli/Astra.Mixin.Cli.dll plan demo/roastery/Roastery.App.dll --mods demo/roastery/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/roastery/Roastery.App.dll --mods demo/roastery/mods
```

[宿主](../samples/Roastery/App/Program.cs) 一次卖出两袋咖啡，每袋 4 元，包装费 1 元。单独试用插件时，把 `--mods demo/roastery/mods` 换成 `--mod demo/roastery/mods/Roastery.Rates.dll` 或 `--mod demo/roastery/mods/Roastery.Labels.dll`。

| 启用的插件 | 商品金额 | 包装费 | 写入订单的金额 | 最后一行输出 |
|---|---:|---:|---:|---|
| 无 | 8 | 1 | 9 | `retail total=9` |
| 仅 Rates | 10 | 3 | 13 | `retail total=13` |
| 仅 Labels | 8 | 1 | 10 | `retail-gift total=10` |
| 两者 | 10 | 3 | 15 | `retail-gift total=15` |

### 单价和包装费分别在哪里改

[Rates 插件](../samples/Roastery/Rates/Rates.cs) 改变本次字段读取，并在包装费写入局部变量前加 2。字段原值保持为 4。

```csharp
[Redirect(nameof(Order.Prepare), typeof(Order), nameof(Order.UnitPrice), FieldAccess.Read)]
public static int SpecialPrice(Order order) => order.UnitPrice + 1;

[ModifyVariable(nameof(Order.Prepare), typeof(int), LocalAccess.Store, TypeOrdinal = 1)]
public static int GiftWrap(int packing) => packing + 2;
```

`TypeOrdinal = 1` 在切片内参与写入的 `int` 槽位中选第二个。若需要再限定为这个槽位的第二次写入，且一共有两次写入，可附加 `Require = 2, Ordinal = 1`。两个序号都从 0 开始。省略 `TypeOrdinal` 时按类型查找唯一候选，多个候选会报 `AM280`。

### 如何知道读到了修改后的值

[Labels 插件](../samples/Roastery/Labels/Labels.cs) 在 `Packing` 的结果刚写入时观察两项金额。

```csharp
[Inject(nameof(Order.Prepare), At.InvokeAssign, Owner = typeof(Order), Member = "Packing")]
public static void Breakdown([LocalCapture(typeof(int), TypeOrdinal = 0)] int beans,
    [LocalCapture(typeof(int), TypeOrdinal = 1)] int packing) =>
    Console.WriteLine($"beans={beans} packing={packing}");
```

下表来自完整包内的 Release 程序集。在 Debug 构建中，同一个包装费写入点移到了 `IL_0010`，两个插件仍得到相同的结果。

| 原始位置 | 事件 | 可以核对的证据 |
|---|---|---|
| `IL_0008` | 写入商品金额 | `V_0` 保存 10 |
| `IL_000A` | 调用 `Packing` | 返回 1，尚未写入 `V_1` |
| `IL_000F` | 修改并写入包装费 | `live=[V_0]` 变成 `liveAfter=[V_0, V_1]`，观察器输出 `beans=10 packing=3` |
| `IL_0023` | 写入订单数组 | `Labels.RoundUp` 接管写入，将 13 向上取整到 15 |

按类型捕获时，候选必须已确定赋值，而且至少有一条普通控制流路径在下一次覆盖前读取或取址。若同一个处理器在多个命中点选到不同槽位，会报 `AM281`。编译器可能消除或复用变量，分析无法还原源码名称。在返回点读取已知槽位时仍可使用 `[LocalCapture(0)]`。详见 [局部变量选择](API.md#按类型选择局部变量)。

### 如何决定替换后的值

```csharp
[ModifyConstant(nameof(Order.Label), "retail")]
public static string Format(string original) => original + "-gift";

[Redirect(nameof(Order.Prepare), typeof(int[]), ArrayAccess.Write)]
public static void RoundUp(int[] totals, int index, int amount) =>
    totals[index] = (amount + 4) / 5 * 5;
```

- [常量修改](API.md#修改强类型常量) 匹配原始 IL 中的 `int`、`long`、`float`、`double` 和 `string` 直接加载。浮点按位比较，内置计划只记录字符串摘要。`null` 目前只支持观察。
- [读写重定向](API.md#重定向字段和数组读写) 保留实参求值、实例空检查和数组边界检查。**替代写入处理器负责真正执行写入**。只需变换数组值时可用 `ModifyArray`。每个读写位置只允许一个重定向。

## 审计与导出

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/roastery/Roastery.App.dll --mods demo/roastery/mods --json > order.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/roastery/Roastery.App.dll --mods demo/roastery/mods --baseline order.json --html order.html
dotnet cli/Astra.Mixin.Cli.dll weave demo/roastery/Roastery.App.dll --mods demo/roastery/mods --baseline order.json --out order-out
dotnet order-out/Roastery.App.dll
```

[正常审计](Audit-v0.14.0-Roastery.html) 展示五个处理器。`ModifyVariable` 与 `InvokeAssign` 共用一次写入，先修改再捕获。保留实际槽号、只把选择方式从按类型改为显式编号，也会触发 `AM163` 复核。

下面这条命令故意加入 [Exact 插件](../samples/Roastery/Exact/Exact.cs)。它要求把原价写入与礼盒取整相同的位置。预期命令返回 2，[冲突报告](Audit-v0.14.0-RoasteryConflict.html) 中的 `AM134` 列出两个参与者。

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/roastery/Roastery.App.dll --mods demo/roastery/mods --mod demo/roastery/extra/Roastery.Exact.dll --html conflict.html
```

安装 Python 3 后可从解压目录运行 `python3 eng/check_roastery.py --bundle`。脚本检查四种组合、交换插件顺序、原始槽位、基线比较、冲突处理、输入文件完整性和独立导出。

## 从 0.13.0 升级

1. 契约、运行时、织入器和 CLI 统一使用 0.14.0。重新编译插件与自定义注入点提供方。开发基线仍为 C# 15 和 .NET 11。
2. 计划从 `SchemaVersion = 11` 升至 `12`。保留历史记录，用当前工具对已验证的原始输入重新生成基线。旧计划返回 `AM160`。插件清单及配置仍使用格式 1。
3. 已有显式槽号和整数常量写法可以继续使用。读取特性元数据的工具要注意 `ModifyConstantAttribute.Value` 从 `int` 改为 `object`。处理器的参数和返回值仍必须使用对应的具体类型。检查 `ASA027`、`ASA028` 和实际程序集解析阶段的 `AM280` 至 `AM282`。
4. 原生测试环境为 Linux x64。Windows x64 和 macOS ARM64 使用交叉发布检查，未在对应系统上原生运行。
