# Discount the subtotal and keep the delivery fee

[简体中文](Expressions.zh-CN.md) · [First mod](Tutorial.md) · [Signature table](Signatures.md) · [FarmStand source](../samples/FarmStand/Program.cs)

Three apples cost 100 each. Delivery costs 60. A half-price offer on apples should charge **210**. Halving the final 360 would also discount delivery. Select `price * units` and leave the addition to the game.

## Generate the handler

Follow the [Release build and pack instructions](../README.md#try-it-from-a-clone) first. From the repository root, inspect the game and generate a project. In a portable kit use `cli/Astra.Mixin.Cli.dll` and `demo/farmstand/FarmStand.dll` instead.

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll targets samples/FarmStand/bin/Release/net11.0/FarmStand.dll --expressions "Stand::Quote"
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll new farm.half --game samples/FarmStand/bin/Release/net11.0/FarmStand.dll --target "Stand::Quote" --expression "price * units" --out .local/Half
```

The list shows the pattern, result type and original offset in IL order. Option **9** in the interactive wizard uses the same list. Preview reads metadata without running the game. The `--expression` flag requires a unique match. Open `.local/Half/Mixin.cs` and replace `return current;` with the following line.

```csharp
return item == "apple" ? current / 2 : current;
```

```sh
dotnet run --project .local/Half/Mod.csproj -c Release --property:AstraCheck=true
dotnet run --project .local/Half/Mod.csproj -c Release
```

Expect `apple=210 pear=360 affordable=True`. Pears still cost 360. The game's original affordability check sees the new price and accepts the player's 250 coins.

Next, [add a ledger and print receipts](Members.md). Keep this discount DLL and run all three mods together.

## Write a rule by hand

In a `[Mixin]` class take the current value, optionally followed by all enclosing arguments by value. Return the expression's exact result type. Use `bool` for a comparison.

```csharp
[ModifyExpressionValue("Quote")]
[Expression("price * units")]
public static int Discount(int current, string item, int price, int units, int fee)
    => item == "apple" ? current / 2 : current;

[ModifyExpressionValue("CanBuy")]
[Expression("coins >= total")]
public static bool AllowPurchase(bool current, int coins, int total)
    => current || coins + 10L >= total;
```

The operation runs before the handler. Each operand is evaluated once. Division by zero, checked overflow and exception handlers keep their original behavior. Handlers compose in dispatch order. Returning `current` preserves prior edits.

| Select | Example | Limits |
|---|---|---|
| Arithmetic | `price * rate`, `(amount + 4) / 5`, `n % 3`, `-n` | `+ - * / %`, unary minus and parentheses. Preserves checked operations. Supports ordinary numeric IL and recognizable `decimal` operator calls. |
| Comparison | `coins >= total`, `n != 0` | `== != < <= > >=`, both materialized values and common conditional branches. A `[branch]` predicate may be the complement of the source condition. The handler sees the truth value of the requested predicate. |
| Fields, properties and calls | `this.Item.Base`, `this.Item.Rate`, `this.Item.Read(n) * this.Item.Rate` | Use an instance path or static type name. A getter can also be spelled `get_Rate()`. The call runs once. |
| Missing argument names or local slots | `$0 * $1`, `#0 * n` | Both indexes start at zero. The receiver has no argument index. Use single quotes to protect `$` in PowerShell and POSIX shells. Recheck slots after updates. |

Patterns describe original managed IL within a basic block. Astra does not execute C# in the pattern, guess across control-flow joins or recover folded constants. Use deployed names and inspect again after renames. The existing three-argument `ModifyExpressionValue` still selects explicit members and call overloads.

## Flags, types, arrays and strings

| Intent | Example | Value passed to the handler |
|---|---|---|
| Mask or shift | `flags & 0x04`, `~flags`, `n << bits`, `n >> bits`, `n >>> bits` | The original result. `&`, `^` and `\|` follow C# precedence. The compiler can insert a shift-count mask. |
| Test a type | `item is Monster`, `item is not Monster` | A Boolean. Use a fully qualified name or `Definition` to disambiguate types. |
| Cast | `item as Monster`, `(int)price` | The value after the cast. An invalid cast or checked overflow still throws before the handler. |
| Read an array | `items[i]`, `rows[i][j]`, `grid[x, y]`, `items[i].Price` | The selected element or field. Index expressions execute once. |
| Write an array | `items[i] = ?`, `grid[x, y] = n` | The incoming element value after null and bounds checks. CLR store checks still apply. |
| Size or allocation | `a.Length`, `a.LongLength`, `new int[n]`, `new int[n][]`, `new int[n, 2]` | The size or newly created array. |
| Match literal text | `Lookup('apple')`, `item == 'apple'` | The call result or comparison. A quoted literal alone selects a string load. |

Use single or double quotes for a string. Escape inner double quotes in a C# attribute. The preview omits game text. Plans use SHA-256 fingerprints for literal contents. The authored pattern is still in the mod source and DLL. Short-circuit `&&` and `||`, pointer arithmetic and arbitrary C# statements are outside the grammar.

## Choose a product by its use

Suppose the game charges `(price * units + fee) + price * units / 5`. Only the first product should be discounted. The surcharge must still use the full price. Capture the product whose result is added to the fee.

```csharp
[Definition("price", Argument = 0, Type = typeof(int))]
[Definition("units", Argument = 1)]
[ModifyExpressionValue("Quote"), Expression("@(price * units) + fee")]
public static int Half(int subtotal) => subtotal / 2;
```

This example takes `Quote(int price, int units, int fee)`. For FarmStand's extra first argument `item` use indexes 1 and 2. The same mod still charges 270 when the game computes the surcharge first. Only the captured operation is edited. The whole pattern must fit in the slice. Write one capture per handler.

Each `?` matches one operand or member name. It cannot cross unknown stack operations. Define a local by `Local = 0` or a static owner by `Type = typeof(Prices)`. For `this.read(?)` use `[Definition("read", Type = typeof(Shop), Method = nameof(Shop.Lookup), ParameterTypes = new[] { typeof(int) })]`. For a field on the same receiver use `Field = nameof(Shop.Rate)` in place of the method and its signature. Definitions are local to a handler. Duplicate, unused and conflicting definitions fail preflight. With a refmap, the type and exact member names in a definition follow the deployment mapping. Plain names in the pattern use the deployed spelling.

## Wrap the operation

Use `ModifyExpressionValue` to edit the computed value. To change inputs or decide whether to perform the operation, use `WrapOperation` and a typed continuation.

```csharp
[WrapOperation("CanBuy"), Expression("coins >= total")]
public static bool Credit(int coins, int total, Func<int, int, bool> next)
    => next(checked(coins + 100), total);
```

The last parameter is a `Func` for a result or `Action` for a write. Pass the receiver first for instance operations. Field and vector selectors also accept `[WrapOperation("Read", typeof(Shop), nameof(Shop.Rate), FieldAccess.Read)]` and `[WrapOperation("Get", typeof(int[]), ArrayAccess.Read)]`. The first wrapper in the plan runs outermost. Calling `next` twice repeats the inner operation with the supplied inputs. Argument expressions are evaluated once. Use one input for an implicit zero test and two for a binary comparison.

The CLI and `MixinWeaver.Audit` report `AM188` when expression edits from different assemblies share a producer. An alias, wildcard or capture can name the same site. Inspect the operation, offset and chain. `--strict-expressions` or `WeaveRequest.StrictExpressions` blocks it. `--strict-returns` remains independent. Generated projects accept `--property:AstraStrictExpressions=true`. `Check-Strict.cmd` enables both policies.

## Resolve ambiguity

For repeated computations the wizard offers `c` when the surrounding expression uniquely identifies the selected operation. Check that context before relying on an ordinal.

- `AM131` reports counts and original offsets. Refine the expression or enclose the entire computation in a `Slice`. The interactive wizard shows each occurrence. Select a row and confirm with `y` to bind by order. For the second of two it writes `[ModifyExpressionValue("Quote", Require = 2, Ordinal = 1)]`. A changed count will block the patch. Review the order after an update even if the count stays the same. `Require = 2` alone changes both.
- `ASA045` or `AM340` indicates a malformed pattern or declaration. Check the column and pair a single `Expression` with the one-argument `ModifyExpressionValue` or `WrapOperation`. Omit member and string filters.
- For `AM139` check the result type in `targets --expressions`. It can differ from the enclosing return type.
- Keep an approved plan for `audit --baseline` after game updates. Moved matches require review. Missing or repeated matches block by default. Run `dotnet run --project eng -c Release -- check-expressions` to replay these changes.
