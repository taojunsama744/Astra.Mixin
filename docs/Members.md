# Give every shop its own quote history

[简体中文](Members.zh-CN.md) · [Discount a subtotal](Expressions.md) · [Author guide](AuthorGuide.md) · [Sample projects](../samples/FarmStandMods)

Suppose two mods want to work together. **Ledger** counts the units quoted by each shop. **Receipt** prints the quote and the highest price seen so far. Neither needs the other mod's implementation. Both reference the original game and a tiny [shared interface](../samples/FarmStandMods/Contracts/IQuoteHistory.cs).

## Run the example

From a [Release build](../README.md#try-it-from-a-clone), run this command at the repository root.

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll run samples/FarmStand/bin/Release/net11.0/FarmStand.dll --mod samples/FarmStandMods/Ledger/bin/Release/net11.0/FarmStand.Ledger.dll --mod samples/FarmStandMods/Receipt/bin/Release/net11.0/FarmStand.Receipt.dll
```

In the portable kit the same two mods are already in one folder. Keep `FarmStand.Contracts.dll` beside the game.

```sh
dotnet cli/Astra.Mixin.Cli.dll run demo/farmstand/FarmStand.dll --mods demo/farmstand/mods
```

Each quote is **360**. If you built the [apple discount](Expressions.md), append `--mod .local/Half/bin/Release/net11.0/AstraPlugin.farm.half.dll` to either command.

```text
apple=210
units=3 highest=210
pear=360
units=6 highest=360
apple=210 pear=360 affordable=True
```

Leave out Ledger and keep the shared interface. Receipt will call the original method without printing a receipt. Leave out Receipt and Ledger will still track each shop independently.

## Publish only the contract

[Ledger.cs](../samples/FarmStandMods/Ledger/Ledger.cs) implements `IQuoteHistory` on the template. `[MixinInterface]` maps the interface slots onto the game class at first load. The original public surface stays intact. Backing fields and the extra private setters belong to the individual shop.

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

[Receipt.cs](../samples/FarmStandMods/Receipt/Receipt.cs) uses `(object)shop is IQuoteHistory`. The cast through `object` lets C# compile against the original sealed class. Subscribe before calling `next` and unsubscribe in `finally`. Otherwise a failed call could leave duplicate listeners or keep a plugin alive.

## Opt into private member merging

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

Each stand tracks visits independently. `AutoMerge` defaults to false on both `Mixin` and `OptionalMixin`. It treats eligible private members like isolated `[Unique]` declarations, including generic helpers. Public members still need an explicit role or interface slot. Explicit roles always win. A missing optional hook does not by itself activate storage.

For two consumers of different types you can implement `IHistory<int>` and `IHistory<string>` separately. Inherited members use the substituted type arguments. Explicit implementations and prefixed contracts work with fully closed public interfaces. A second provider of the same closed interface still gives `AM182`.

## Pick the smallest declaration

| Need | Declaration and limits |
|---|---|
| Private state | `[Unique] private int Visits { get; set; } = 1;` works without a dummy hook. Fields, ordinary getters, private setters, get-only properties and static state are supported. A template with only shadows has no effect and is rejected. |
| Initialization | Use checked arithmetic, conditional expressions, null coalescing or a static factory. Instance stores run once per constructor chain. Static stores run once for the loaded type. A branch must stay inside a single assignment. Loops and custom constructors are rejected. |
| Events | Use a visible delegate with a compiler-generated field or a matching `add` and `remove` pair. Mark a private event `[Unique]`. Only mark a manually declared backing field separately. |
| An existing interface | Implement it directly, explicitly, or use `[MixinInterface(typeof(IHistory), Prefix = "Farm_")]`. A property `Farm_Total` and a method `Farm_get_Total()` both match the getter of `Total`. Choose one. Extra accessors must be private. |
| Generic helper | An ordinary host may receive a synchronous, non-virtual `[Unique]` method with its own type parameters, constraints such as `IComparable<T>`, vectors and `List<T>`. Closed generic hosts still require non-generic helpers. |

The template must derive directly from `object`. Instance storage requires an auto-layout class. Keep closures, delegate creation and complex logic in a separate regular class. Avoid `required` and `init`, stand-alone indexers, by-reference or ref-like signatures, `unmanaged` constraints and open interfaces. Existing interface indexers with hand-written accessors keep their method bindings.

## Check the plan before upgrading

Use the same arguments with `plan` instead of `run` and append `--out approved.json`. After an update, switch to `audit` and append `--baseline approved.json`. Inspect `Members`, `Interfaces` and `Constructors`. The metadata rows `UniqueProperty` and `UniqueEvent` have separate storage and accessor entries. Initializers are recorded on fields.

| Symptom | Action |
|---|---|
| `AM181` or `ASA026` | Compare the matching accessor names and signatures. Keep exactly one implementation per slot. |
| `AM273` | Inspect the host and mod IDs in `audit`. With `UniqueConflict.Error` an occupied name blocks the batch. Use the default `Isolate` for private state, or `Rename` to keep a free name. Neither setting makes a member public. |
| `ASA046` / `AM341` | Check the property or event shape. Avoid assigning a second role to the compiler-generated backing field or accessor. |
| `ASA047` / `AM342` | Use by-value helper parameters and an ordinary host. Move unsupported generic code to a public utility class. |
| `AM176` / `AM193` | Review changed bindings or initialization order before accepting a new baseline. |

The current writer uses schema 20 and reads schemas 17 through 19. Keep the old tool, mod binaries, original game and approved plan as one rollback set. Older loaders reject the new contract with `AM151`. Run `dotnet run --project eng -c Release -- check-expressions` after packing, or add `--bundle` in the portable kit. The check rebuilds the author code from the local NuGet package, swaps the mod order and tests a standalone export.

For a real game, compare [OpenRA's capacity expressions](../samples/OpenRA/Capacity/Mixin.cs) and [the per-player peak tracker](../samples/OpenRA/CapacityLog/Mixin.cs). Game files are supplied separately.
