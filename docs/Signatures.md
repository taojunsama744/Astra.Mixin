# Which patch fits my game method?

[简体中文](Signatures.zh-CN.md) · [First mod](Tutorial.md) · [Author guide](AuthorGuide.md) · [Public API](PublicAPI.md)

For 1.7.0-preview.1, start with the **game method's declaration**. A head handler can take `ref int count` to change the input of `Buy(int count)`. A game method declared as `Buy(ref int count)` is outside the supported set.

## 1. Check the game method

These diagnostics assume the selector has found a unique method and the patch is otherwise valid. A missing method, ambiguous overload or mismatched selector can produce `AM120` first. Use `targets` to check the declaring type and overload.

| Game declaration or target | Behavior | What to try |
|---|---|---|
| Synchronous managed IL method on a class, including a static method | Ordinary by-value arguments and results are supported | Choose a patch below and match the exact game types |
| `int Run(Quantity n)` with an ordinary `struct Quantity` | Supported by value | Target the class declaring `Run` and use `Quantity` in the handler |
| `[Mixin(typeof(Quantity))]` targeting the struct itself | `AM113` | Find a method on a calling class that can change the input or result |
| `ref int`, `in int` or `out int` parameter, or `ref int` or `ref readonly int` result | `AM121` | Look for an enclosing by-value method. Avoid targeting the inner by-reference call |
| `Span<int>` or `ReadOnlySpan<int>` parameter, or `Span<int>` result | `AM121` | Choose a method before the stack-only value is created or after conversion to an ordinary value |
| Only a generic definition exists and no method type arguments are supplied | `AM121` | Supply `GenericArguments`. A non-generic overload takes precedence when no type arguments are specified |
| Open target `Box<>` or `Span<int>` as a generic argument | `AM330` | Select a closed type such as `Box<int>`. Check arity (`AM331`) and constraints (`AM332`) |
| Method marked as an async or iterator state machine entry | `AM121` | Find a synchronous game rule with a stable signature |
| Instance constructor | Non-cancellable `Inject` return callbacks only | Use `Constructors.Instance` with `At.Return`. Entry or cancellation requests give `AM190` |

## 2. Choose a patch

The [executable examples](../tests/Astra.Mixin.Tests/SignatureChecks.cs) exercise both `int Run(Quantity amount)` and `int Run<T>(Quantity amount)`. The unmodified result for a quantity of 3 is 15. Each row runs independently against the ordinary overload or just `Run<int>`. The tests check that the other overload and `Run<string>` still return 15.

| Patch | Change in the example | Ordinary result | `Run<int>` result |
|---|---|---:|---:|
| `Inject` | Increment the by-value input at `Head` via `ref Quantity` | 16 | 16 |
| `ModifyReturnValue` | Add the original quantity to the current result | 18 | 18 |
| `ModifyArg` | Increment the second explicit argument of an inner call | 16 | 16 |
| `ModifyArgs` | Increment both arguments using two `ref int` parameters | 17 | 17 |
| `ModifyConstant` | Change the integer literal 7 to 8 | 16 | 16 |
| `ModifyVariable` | Increment only the first value stored in a local | 16 | 16 |
| `ModifyArray` | Increment the value read from a one-dimensional array | 16 | 16 |
| `ModifyReceiver` | Substitute a `Price` instance with a bonus of one | 16 | 16 |
| `ModifyExpressionValue` | Increment the result of `Price.Add` | 16 | 16 |
| `Redirect` | Replace addition with subtraction and keep the game's lower bound | 5 | 5 |
| `WrapWithCondition` | Skip `void Mark()` | 14 | 14 |
| `WrapOperation` | Increment the result of the inner operation after calling `next` | 16 | `AM333` |
| `WrapMethod` | Increment the result of the whole method after calling `next` | 16 | `AM333` |

The closed column refers to the **enclosing game method**. To wrap a closed generic call inside an ordinary method, use `WrapOperation` with `CallGenericArguments`. Use `GenericArguments` to select a generic target method. The handler itself stays non-generic. See the [generic binding tests](../tests/Astra.Mixin.Tests/GenericChecks.cs).

## 3. Check the handler and match count

The game receives `Quantity` by value. This handler writes to the argument slot for the current invocation. The stack-only `CallbackRef<int>` is the final parameter, passed by value.

```csharp
[Inject("Run", At.Head)]
public static void Head(ref Quantity n, CallbackRef<int> cb)
    => n = new Quantity(n.Value + 1);
```

- When a head callback takes game arguments, supply all of them. A `Return` callback cannot use `ref` to change these arguments (`AM127`). The `ref` parameters of `ModifyArgs` act on an inner call. A writable local capture also needs `Writable = true`.
- The example writes the subtotal twice. Confirm the slot with `locals`, then use `[ModifyVariable("Run", 0, LocalAccess.Store, Require = 2, Ordinal = 0)]`. The default count here is one. Setting `Ordinal = 0` alone gives `AM131`. Recheck both stores after an update.
- For a simple result change, try `ModifyReturnValue`. Take the current result first, optionally followed by all game arguments by value. A partial argument list or a mismatched result type gives `AM128`.

## Check other mods

CLI `audit` shows the order of potential writers from different assemblies sharing a return instruction. `AM187` is informational by default and permits `Ready`. With `--strict-returns` the same combination is `Blocked` with exit code 2. A direct library call to `MixinWeaver.Audit` does not enable this CLI policy by default. Resolve exclusive conflicts such as `AM134` or `AM184` first. Try the [two-mod tutorial](Tutorial.md).

Check `AM188` for multiple mods changing the same expression. Use `--strict-expressions` to block this independently. See [operation wrappers and dispatch order](Expressions.md).

These results cover the examples above. Actual bindings depend on the compiled instructions, slice and signatures. Save an approved `plan`, then use `audit --baseline` after updates. The [engineering checks](Engineering.md#如何复测) include regression and IL verification commands.
