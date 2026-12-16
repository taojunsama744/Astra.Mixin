# 我的游戏方法能用哪种补丁？

[English](Signatures.md) · [第一个模组](Tutorial.zh-CN.md) · [API 手册](API.md) · [公开 API 清单](PublicAPI.md)

适用于 1.7.0-preview.1。先看**游戏方法本身的声明**，再选补丁，最后检查处理器参数。比如要改 `Buy(int count)` 的数量，入口处理器可以写 `ref int count`。如果游戏声明的是 `Buy(ref int count)`，这个目标就超出了当前支持范围。

## 第一步，核对游戏方法

表中的诊断号来自已选中同名方法、没有其他配置错误的用例。目标缺失、重载不明确或先被选择器过滤时，可能先看到 `AM120`。用 `targets` 核对完整类型和重载。

| 游戏声明或目标类型 | 当前行为 | 模组作者可以怎么做 |
|---|---|---|
| 普通引用类的同步 IL 方法，含静态方法 | 支持普通按值参数和结果 | 按下表选补丁，类型与游戏声明一致 |
| `int Run(Quantity n)`，`Quantity` 是普通 `struct` | 支持按值传递 | 将声明 `Run` 的类设为目标，处理器使用 `Quantity` |
| `[Mixin(typeof(Quantity))]`，目标本身是结构体 | `AM113` | 找到调用它的引用类方法，检查能否在那里改输入或结果 |
| 参数为 `ref int`、`in int`、`out int`，或结果为 `ref int`、`ref readonly int` | `AM121` | 选择外围按值方法。跳过按引用的内部调用，另找合适的修改位置 |
| 参数为 `Span<int>`、`ReadOnlySpan<int>`，或返回 `Span<int>` | `AM121` | 在数据进入仅栈类型之前或转回普通值之后选方法 |
| 只有泛型方法定义，未指定方法类型实参 | `AM121` | 用 `GenericArguments` 选定具体实例。已有同名非泛型重载时，默认选择普通重载 |
| 开放泛型目标类 `Box<>`，或用 `Span<int>` 作泛型实参 | `AM330` | 选 `Box<int>` 等封闭类型。实参数量或约束有误分别检查 `AM331`、`AM332` |
| 标有异步、迭代器状态机特性的方法入口 | `AM121` | 优先选择有稳定签名的同步业务方法 |
| 实例构造器 | 仅支持不可取消的 `Inject` 返回回调 | 用 `Constructors.Instance` 和 `At.Return`。构造器入口或取消请求会报 `AM190` |

## 第二步，按改动目的选补丁

以下是[可执行示例](../tests/Astra.Mixin.Tests/SignatureChecks.cs)的实测结果。宿主同时有 `int Run(Quantity amount)` 和 `int Run<T>(Quantity amount)`。传入数量 3 时原始结果为 15。每行单独启用，只改普通重载或指定的 `Run<int>`，同时检查另一重载和 `Run<string>` 仍返回 15。

| 补丁 | 示例改动 | 普通方法结果 | `Run<int>` 结果 |
|---|---|---:|---:|
| `Inject` | 在 `Head` 用 `ref Quantity` 把按值输入加一 | 16 | 16 |
| `ModifyReturnValue` | 给当前结果加上原数量 | 18 | 18 |
| `ModifyArg` | 给内部调用的第二个显式实参加一 | 16 | 16 |
| `ModifyArgs` | 用两个 `ref int` 分别调整两个实参 | 17 | 17 |
| `ModifyConstant` | 将整数常量 7 改成 8 | 16 | 16 |
| `ModifyVariable` | 只给第一次写入本地槽的值加一 | 16 | 16 |
| `ModifyArray` | 给一维数组读取结果加一 | 16 | 16 |
| `ModifyReceiver` | 改用带一点加成的 `Price` 实例 | 16 | 16 |
| `ModifyExpressionValue` | 给 `Price.Add` 的结果加一 | 16 | 16 |
| `Redirect` | 将加法调用改成减法，保留游戏的下限检查 | 5 | 5 |
| `WrapWithCondition` | 跳过 `void Mark()` | 14 | 14 |
| `WrapOperation` | 调用 `next` 后给内部调用结果加一 | 16 | `AM333` |
| `WrapMethod` | 调用 `next` 后给整个方法结果加一 | 16 | `AM333` |

闭合列针对**外层游戏方法**。包装普通方法中的泛型调用是另一个场景，可用 `WrapOperation` 加 `CallGenericArguments`。选择泛型目标方法则使用 `GenericArguments`，处理器本身保持非泛型。详见[泛型规则](API.md#闭合泛型)和[运行用例](../tests/Astra.Mixin.Tests/GenericChecks.cs)。

## 第三步，检查处理器和命中数

游戏的 `Run` 按值接收 `Quantity`。下面的 `ref` 只写回本次调用的参数槽。`CallbackRef<int>` 是框架提供的栈上回调，作为最后一个参数按值传入。

```csharp
[Inject("Run", At.Head)]
public static void Head(ref Quantity n, CallbackRef<int> cb)
    => n = new Quantity(n.Value + 1);
```

- 普通入口回调选择接收游戏参数时要接收全部参数。`Return` 回调不能用 `ref` 改写这些参数，见 `AM127`。`ModifyArgs` 的 `ref` 作用于内部调用的实参。可写局部捕获还需要 `Writable = true`。
- 示例中小计槽写入两次。先用 `locals` 确认槽号，再写 `[ModifyVariable("Run", 0, LocalAccess.Store, Require = 2, Ordinal = 0)]`。本例默认要求命中一次，仅填 `Ordinal = 0` 会报 `AM131`。更新后要重新核对这两处写入。
- 如果只改最终数值，优先试 `ModifyReturnValue`。处理器先接收当前结果，随后可按值接收全部游戏参数。省略其中一部分或返回类型不匹配会触发 `AM128`。

## 和其他模组一起检查

用 CLI 的 `audit` 查看同一返回点的跨程序集改值顺序。`AM187` 默认是提示，允许 `Ready`。加 `--strict-returns` 后会变成 `Blocked`，退出码为 2。直接调用库的 `MixinWeaver.Audit` 默认不启用这项 CLI 策略。遇到 `AM134` 或 `AM184`，应先解决独占冲突。详见[两个模组的例子](Tutorial.zh-CN.md)。

同一表达式有多个模组参与时查看 `AM188`。用 `--strict-expressions` 单独阻止它们。详见[操作包装与组合顺序](Expressions.zh-CN.md)。

表中数字只代表这组示例。最终能否织入还取决于编译后的指令、切片和实际签名。用 `plan` 保存认可的结果，游戏更新后用 `audit --baseline` 核对。要复现实测，按[工程验证步骤](Engineering.md#如何复测)运行常规测试和 ILVerify。
