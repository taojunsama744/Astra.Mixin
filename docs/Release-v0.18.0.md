# Astra Mixin 0.18.0 · 闭合泛型与 CLR 类型

[快速开始](../README.md) · [API 手册](API.md#闭合泛型) · [Java Mixin 对照](MixinParity.md#泛型与-clr-签名) · [版本路线](MixinParity.md#路线与进度)

现在可以只修改 `Box<int>.Tag<string>`。类实参和方法实参同时匹配时，Astra 才执行这一组处理器。`Box<int>.Tag<int>` 和 `Box<string>.Tag<string>` 继续执行原来的逻辑。

## 三张标签中只改第一张

在解压后的 `Astra.Mixin-0.18.0` 根目录运行。直接执行示例需要 .NET 11 运行时。修改源码、运行测试或重新打包需要 .NET 11 SDK。

```sh
dotnet demo/generic/app/Generic.App.dll
dotnet cli/Astra.Mixin.Cli.dll run demo/generic/app/Generic.App.dll --mod demo/generic/mods/Generic.Rules.dll
```

| 输出 | 原程序 | 加载插件后 | 规则 |
|---|---|---|---|
| `boxes` | `4,red` | `8,red` | 在 `Box<int>` 里用 `Shadow` 绑定私有字段与方法，给原读数再加一次字段值。 |
| `tags` | `A,7,A` | `A!,7,A` | 只修改整数盒子上的字符串标签。第二次调用的方法实参不同，第三次调用的类实参不同。 |
| `cost` | `10,10` | `8,10` | `Cost<string>()` 享受优惠。`Cost<int>()` 仍按原价，两个方法的普通参数列表都为空。 |
| `units` | `5` | `6` | `Keep<int>(3)` 的输入增加 1。同一段表达式里 `Keep<string>("ab")` 的输入不变。 |

[宿主源码](../samples/Generic/App/Program.cs) · [插件源码](../samples/Generic/Rules/Rules.cs)

```csharp
[Mixin(typeof(Box<int>), Id = "inventory.tags")]
public static class Tags
{
    [ModifyReturnValue(nameof(Box<int>.Tag), GenericArguments = new[] { typeof(string) })]
    public static string Label(string text) => text + "!";
}
```

`typeof(Box<int>)` 负责选择类，`GenericArguments` 选择方法。要筛选方法体内的一次泛型调用，用 `CallGenericArguments`。还需要区分普通重载时，加上 `ParameterTypes` 或 `CallParameterTypes`，填写类型替换后的形参。省略泛型实参不会自动匹配所有实例化。

## 查看绑定和验证导出

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/generic/app/Generic.App.dll --mod demo/generic/mods/Generic.Rules.dll --json > generic-plan.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/generic/app/Generic.App.dll --mod demo/generic/mods/Generic.Rules.dll --baseline generic-plan.json --html generic.html
dotnet cli/Astra.Mixin.Cli.dll weave demo/generic/app/Generic.App.dll --mod demo/generic/mods/Generic.Rules.dll --baseline generic-plan.json --out generic-output
dotnet generic-output/Generic.App.dll
```

导出目录请使用尚不存在的路径。计划中有 4 个处理器，3 处 `GenericBinding` 记录原始定义、类型实参、方法实参与私有辅助方法。第 4 个处理器修改普通方法 `Packing.Units` 里的调用，可以在 `Members` 中找到 `Keep<System.Int32>(System.Int32)`。对比基线时，闭合绑定变化会产生 `AM335` 复核提示。查看[正常审计](Audit-v0.18.0-Generic.html)。

## 宿主升级后收紧约束

```sh
dotnet cli/Astra.Mixin.Cli.dll audit demo/generic/broken/Generic.App.dll --mod demo/generic/mods/Generic.Rules.dll
```

预期退出码为 2。第二个宿主给 `Cost<T>` 加上 `where T : struct`，原插件要求的 `string` 无法满足新约束。`AM332` 指向 `inventory.packing`。整批织入被拦下，已有宿主与其他输入文件保持不变。查看[受阻审计](Audit-v0.18.0-GenericBroken.html)。

## 适用范围和升级

- 使用 C# 15、.NET 11 和同版的 0.18.0 包及 CLI。重新编译插件，再用已确认的原始宿主和插件生成 `SchemaVersion = 17` 的基线。插件配置和清单仍使用格式 1。
- 支持闭合泛型引用类、普通类上的闭合泛型方法、二者组合、嵌套泛型、向量、可空值、私有影子成员以及闭合调用的参数与结果处理。`ASA033` 会提示无效实参列表和可见目标的部分泛型参数个数错误，约束检查以实际织入结果为准。
- 处理器须为非泛型方法。开放泛型、按引用的目标签名和 `ref struct` 实参暂不支持。闭合目标不提供构造器注入、包装器、字段新增、接口混入和整方法覆盖。完整边界见 [API 手册](API.md#闭合泛型)。
- 同一实例化上的处理器共享辅助方法。每种目标组合都有额外的方法体和入口检查，值类型转换可能发生装箱。性能敏感的调用建议先用自己的负载测量。见[实现与验证](Engineering.md#泛型绑定和方法入口)。

## 复测

在完整包根目录运行 `python3 eng/check_generic.py --bundle`。脚本验证精确匹配、宿主约束变化、快照篡改、原始文件哈希和独立导出。已安装 ILVerify 时可以附加 `--verifier` 和工具路径。源码测试见 [GenericChecks](../tests/Astra.Mixin.Tests/GenericChecks.cs)，包括重载、递归、并发、`try/catch/finally`、多处理器排序和未选中组合的回退。
