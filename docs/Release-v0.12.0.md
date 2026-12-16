# Astra Mixin 0.12.0 · 在同一个方法里选对位置

[快速开始](../README.md) · [与 Java Mixin 的对照](MixinParity.md) · [API 语义](API.md#选择返回点和指令) · [Signal 审计报告](Audit-v0.12.0-Signal.html)

**在调用结束后，怎样读到它刚写入的局部变量？** 这版通过 `At.InvokeAssign` 识别调用与紧邻的写入，还增加了 `At.Tail`、`At.Jump`、`At.Constant` 和多位置选择器 `[AlsoAt]`。六个核心工程的职责保持不变。插件只需引用 `Astra.Mixin` 契约。

## 先跑一次传感器示例

解压完整包，在根目录用 .NET 11 运行时执行以下命令。

```sh
dotnet demo/signal/Signal.App.dll
dotnet cli/Astra.Mixin.Cli.dll locals demo/signal/Signal.App.dll Signal.Sensor::Read
dotnet cli/Astra.Mixin.Cli.dll plan demo/signal/Signal.App.dll --mods demo/signal/mods
dotnet cli/Astra.Mixin.Cli.dll run demo/signal/Signal.App.dll --mods demo/signal/mods
```

[传感器](../samples/Signal/App/Program.cs) 先放大输入，再限制范围。小于 7 的读数直接返回 0。原程序得到 `low=0 high=10`。[四个处理器](../samples/Signal/Rules/SignalRules.cs) 分别负责跟踪计算、读取放大值、观察条件分支和校准最后的正数结果。

```text
·scaled=4·check
·scaled=10·check
low=0 high=11
```

### 为什么四个处理器对应五处指令

以下偏移来自包内 Release 版 `Signal.App.dll`。`IL_0013` 的早退路径可在 `locals` 中看到，未被 `Tail` 选中。

| 原始位置 | 宿主操作 | 处理器实际行为 |
|---|---|---|
| `IL_0001` | 调用 `Scale` | `Trace` 输出第一个圆点 |
| `IL_0006` | `stloc.0` 写入 `V_0` | `Record` 在写入后读取 4 或 10 |
| `IL_000F` | `ldc.i4.7` 加载阈值 | 同一个 `Trace` 通过 `[AlsoAt]` 输出第二个圆点 |
| `IL_0010` | `bge.s` 检查是否跳转 | `Check` 在分支决定前输出 `check` |
| `IL_0015` | 最后一条 `ret` | `Calibrate` 将正数结果加一 |

```csharp
[Inject(nameof(Sensor.Read), At.InvokeAssign, Owner = typeof(Sensor), Member = nameof(Sensor.Scale))]
public static void Record([LocalCapture(0)] int level) => Console.Write($"scaled={level}");
```

`locals` 在 `stloc.0` 旁显示 `assigned=[]` 和 `stores=V_0`，分别表示写入前已赋值的槽位和即将写入的槽位。普通 `Invoke + After` 此时还无法证明新值已经写入。`InvokeAssign` 把执行位置放到写入后。如果调用结果直接参与下一个表达式，则在非 `void` 调用完成时观察。框架不会猜测更远的赋值。

### 多个返回点的区别

| 意图 | 写法 |
|---|---|
| 所有正常返回都要处理 | `[Inject("Read", At.Return)]` |
| 只选 IL 中第一条返回指令 | `[Inject("Read", At.Return, Ordinal = 0)]` |
| 只选 IL 中最后一条返回指令 | `[Inject("Read", At.Tail)]` |
| 只选一段代码中最后的返回指令 | 用 `[Slice]` 限定前后边界，再指定 `At.Tail` |

编译器可能把几个源码出口合并成一条 `ret`。Debug 与 Release 的真实指令可以不同。示例额外检查返回值大于零，让两种构建都保留低读数的零值。插件作者应在目标构建上查看 `locals` 与 `plan`。

## 核对计划和导出

```sh
dotnet cli/Astra.Mixin.Cli.dll plan demo/signal/Signal.App.dll --mods demo/signal/mods --json > signal.json
dotnet cli/Astra.Mixin.Cli.dll audit demo/signal/Signal.App.dll --mods demo/signal/mods --baseline signal.json --html signal.html
dotnet cli/Astra.Mixin.Cli.dll weave demo/signal/Signal.App.dll --mods demo/signal/mods --baseline signal.json --out signal-out
dotnet signal-out/Signal.App.dll
```

- `Selections[].PointSpec` 记录新增注入点和多点组合的选择条件。只更改跳转过滤条件，即使仍命中同一偏移，基线也会给出 `AM198`。
- `InvokeAssign` 的 `Assignments` 将来源调用与 `Offsets` 中的实际执行锚点逐一对应。`LocalIndex = null` 表示调用之后没有紧邻的局部写入。`AM261` 表示写入有其他入口或超出切片。
- `Jump` 只允许分支前观察。`Constant` 可按 `int`、`long`、`float`、`double`、`string` 和 `null` 过滤。修改常量值仍用现有的 `ModifyConstant(int)`。
- `[AlsoAt]` 将兼容选择器的候选取并集。先去重，再过滤、计数和应用 `Ordinal`。原始操作在循环中执行多次时，每次经过都会调用相应处理器。

## 从 0.11.0 升级

1. 使用同一套 0.12.0 的契约、织入器、运行时和 CLI，重新编译插件与自定义注入点扩展。仍使用 C# 15 和 .NET 11。
2. 计划从格式 9 升至 10，旧计划会触发 `AM160`。在已验证的原始输入上重新生成，不要直接修改 JSON 的版本号。配置与清单仍是格式 1。
3. 先核对 `plan` 的范围和数量，再通过业务测试确认行为。`locals` 现在还会列出分支、常量和局部写入，消费 JSON 时按偏移和指令识别位置。

[行为测试](../tests/Astra.Mixin.Tests/AdvancedPointChecks.cs) · [命令行及导出检查](../eng/Commands/CheckAdvanced.cs) · [离线包验证](../eng/Commands/CheckPackages.cs) · [完整公开接口](PublicAPI.md)
