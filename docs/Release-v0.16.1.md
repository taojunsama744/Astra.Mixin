# Astra Mixin 0.16.1 · 多目标类、成员访问与回调

[快速开始](../README.md) · [Java Mixin 对照与路线](MixinParity.md#路线与进度) · [API 手册](API.md) · [诊断表](Engineering.md) · [公开签名](PublicAPI.md)

这一版补上原路线里分散在成员混入和回调两部分的功能。一个 Mixin 可以同时作用于多个宿主类。每个类分别解析成员和注入位置，并独立决定是否通过检查。已有的命名切片、名称映射和插件清单都能继续使用。

## 运行双店示例

解压发行包，进入含有 `cli` 和 `demo` 的目录。已安装 .NET 11 运行时即可运行。

```sh
dotnet demo/twin/app/Twin.App.dll
dotnet cli/Astra.Mixin.Cli.dll plan demo/twin/app/Twin.App.dll --mods demo/twin/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/twin/app/Twin.App.dll --mods demo/twin/mods
```

[原始应用](../samples/Twin/App/Program.cs) 中，两家店分别按单价 4 和 6 卖出三份商品。启用[同一份插件](../samples/Twin/Rules/Rules.cs)后，输出从 `north=12 south=18` 变为 `north=10 south=19`。

| 目标 | 原价 | 优惠回调 | 下一个处理器 | 结果 |
|---|---:|---|---|---:|
| `Twin.North` | 12 | 有券，写入 10 | 赋值时已取消 | 10 |
| `Twin.South` | 18 | 无券，保留原价 | 另收手续费 1 | 19 |

```csharp
[Mixin(typeof(North), typeof(South), Id = "twin.offer")]
public static class Rules
{
    [Group("quote", Min = 1, Max = 1)]
    [Inject("Quote", At.Return, Id = "voucher", CaptureInstance = true,
        Cancellable = true, CancelOnSet = true, Require = 0)]
    public static void Apply(IShop shop, CallbackRef<int> result)
    {
        if (result.Id != "voucher" || result.Point != At.Return || !shop.HasVoucher) return;
        PricingAccess.SetDiscount(2);
        result.ReturnValue = PricingAccess.Apply(result.ReturnValue);
    }

    [ModifyReturnValue("Quote", Order = 10, Require = 0)]
    public static int AddFee(int amount) => amount + 1;
}
```

`twin.offer` 是插件清单中使用的 Mixin ID，`voucher` 属于本次注入回调。未指定回调 ID 时，取实际绑定的方法名。`Point` 可区分入口、各正常出口和最后一个正常出口。

`CancelOnSet` 默认关闭，因此原来的返回值处理链仍会逐个运行。只有非空返回值的 `Return` 或 `Tail` 回调允许启用它，还须声明 `Cancellable = true`。设置返回值时取消后续处理，不会从当前 C# 处理器自动返回。`Head` 上给返回值赋值继续要求取消权限。方法内部的指令观察器仍不允许取消。

## 字段写入与静态调用

```csharp
public static partial class PricingAccess
{
    [Accessor(typeof(Pricing), "_discount")]
    public static partial void SetDiscount(int amount);

    [Invoker(typeof(Pricing), "Apply")]
    public static partial int Apply(int amount);
}
```

源生成器创建对私有静态字段和方法的强类型调用。实例写入使用 `[Accessor("_count")] public static partial void Set(Box self, int value)`。可读取只读字段，不允许写入。声明类须为普通非泛型引用类，C# 静态类不能作为 CLR 桥接所需的首参数。具体签名见[访问实例与静态成员](API.md#访问实例与静态成员)。

## 只有一个类改名时

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/twin/broken/Twin.App.dll --mods demo/twin/mods
```

这条命令预期返回 2。南店把 `Quote` 改名为 `RevisedQuote`。虽然 `Require = 0` 允许某个方法缺席，`Group` 仍要求每家店至少有一个有效绑定。北店命中 1 次，南店命中 0 次，`AM196` 会指出 `Twin.South`。这时整批导出被阻止。

[正常报告](Audit-v0.16.1-Twin.html) · [改名后的报告](Audit-v0.16.1-TwinBroken.html) · [自动检查脚本](../eng/Commands/CheckTwin.cs)

## 升级与验证

- 工具链保持 C# 15、.NET 11。同步更新本地工具和契约包，重新编译插件。计划格式为 `SchemaVersion = 15`。请用已确认的原始输入重新运行 `plan --json`。旧计划将返回 `AM160`。
- 计划新增 `MixinTargets`，组记录新增 `TargetAssembly` 和 `TargetType`。`AM312` 提示相同 Mixin ID 的目标集合发生变化。回调标识或赋值取消策略的变化由 `AM163` 报告。
- 多目标类可以来自入口程序集及其静态引用的宿主库。各目标须可解析。不同类使用不同运行时名称时，经 Refmap 分别解析。配置文件中的一条 Mixin 声明控制全部目标。
- [专项测试](../tests/Astra.Mixin.Tests/MultiTargetChecks.cs) 和 [映射测试](../tests/Astra.Mixin.Tests/RefmapChecks.cs) 覆盖共享接口、私有状态、重写、注入计数、目标改名与字段升级。运行 `python3 eng/check_twin.py --bundle` 可以复测解压后的示例。
- [下一阶段](MixinParity.md#路线与进度) 进入 `MixinEnvironment`、配置插件和服务扩展。当前插件清单和映射环境继续保留各自的用途。
