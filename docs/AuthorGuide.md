# Astra Mixin author guide

[First mod](Tutorial.md) · [Supported method signatures](Signatures.md) · [Java Mixin comparison](MixinParity.en.md) · [中文 API 手册](API.md) · [Exact C# signatures](PublicAPI.md)

The examples below use the included Orchard game. Start with the [build commands](../README.md#try-it-from-a-clone). The CLI reads the original IL, validates selectors, emits a copy of each affected assembly and loads the result in a new session. You can preview the plan before executing game code.

## Select a subexpression

Use `targets --expressions` and `new --expression` to modify a calculation inside a method. [Discount a subtotal](Expressions.md) without changing delivery, inspect a comparison and learn how to handle multiple matches. Use `@(price * units) + fee` to select the product only when it feeds the addition. Use `WrapOperation` if you need the original inputs and a typed continuation.

## Add state to the game

[Keep a quote history](Members.md) with a property initializer, a private setter, a generic helper and a C# event. Use `[Unique]` for private state or expose a shared interface with `[MixinInterface]`. Subscribe for one operation and remove the listener in `finally`. `AutoMerge = true` isolates private helpers, state and supported closures. Select `VirtualOverride` for an inherited virtual method or `Intrinsic` for an existing interface implementation.

## Choose a target

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll targets samples/Orchard/bin/Release/net11.0/Orchard.dll --find OpenCrate
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll targets samples/Orchard/bin/Release/net11.0/Orchard.dll --calls "Rewards::OpenCrate()" --show-strings
```

Use the full selector when a short type name is ambiguous. The call list shows matching occurrences in this build. `--show-strings` reveals literal arguments, which can include private text in other applications. Inspect them locally before sharing a report.

The [apple reward mod](../samples/OrchardMods/AppleRewards.cs) chooses the amount in `Give("apple", 3)`. It keeps working if the game reorders the rewards.

```csharp
using Astra.Mixin;
using Orchard;

[Mixin(typeof(Rewards), Id = "farm.apples")]
public static class AppleRewards
{
    [ModifyArg(nameof(Rewards.OpenCrate), typeof(Rewards), nameof(Rewards.Give),
        1, StringArg = "apple")]
    public static int MoreApples(int count) => count * 2;
}
```

- `ParameterTypes` resolves the **outer** method. `CallParameterTypes` resolves the **inner** operation.
- Index 1 selects the second explicit argument, even for an instance method. With multiple string arguments, set `StringArgIndex` to the one that carries the ID.
- A literal filter cannot identify a value computed at runtime. In that case, consider an entry hook on `Give` and inspect its actual arguments.
- For an overloaded target with no parameters use `ParameterTypes = new System.Type[0]`. The IDE can offer a fix when only one overload fits your signature.

## Generate the handler you need

Use `new my.mod --game Game.dll --target "Namespace.Type::Method" --out MyMod` with the appropriate options. The examples use the CLI DLL, but locally installing its tool package also provides the `astra-mixin` command.

| Option | Generated behavior | Typical use |
|---|---|---|
| `--at value` | `ModifyReturnValue` with the current result and target inputs | Scale a price without losing previous changes |
| `--at return` | Normal-exit callback, the default | Observe results or use the receiver |
| `--at tail` | Last physical return in the selected range | Observe only paths reaching that instruction |
| `--at head` | Entry callback with writable parameters | Change input or skip the original body |
| `--call 2 --at before` or `after` | Observe an inner call | Stop the enclosing method under a condition |
| `--call 2 --modify-arg 1` | Change a single evaluated argument | Double the amount of one reward |
| `--call 2 --at condition` | Guard a void call | Suppress just one side effect |

Add `--by-id` when the selected call has one unique literal string parameter. The call number is a one-based choice in the listing. Argument indices and attribute ordinals are zero-based.

**Check what happens after skipping an operation.** Orchard stores every reward in a dictionary and reads all keys when printing. Skipping the apple registration entirely would leave a missing key. A quantity of zero is safer in that particular game.

## How callbacks compose

For static handlers, pass the optional receiver first when `CaptureInstance = true`, then either all target parameters or none, followed by captures, shared values and finally the callback when required. A method returning `T` takes `CallbackInfo<T>` or `CallbackRef<T>`. Use the non-generic variants for void methods. Pass the callback itself by value.

- **Head.** Only entry callbacks may change target parameters by `ref`. Declare `Cancellable = true` before calling `Cancel()` or `CancelWith(value)`. A cancelled entry skips the body and normal returns.
- **Return.** Changing `ReturnValue` normally feeds the next handler. Use `CancelWith` or opt into `CancelOnSet` on a cancellable return when later handlers must stop. Return handlers see the argument snapshot taken after the entry chain.
- **Value.** `ModifyReturnValue` takes the result first. A by-value copy of every target argument may follow. The handler returns the new result directly.
- **Stack lifetime.** `CallbackRef<T>` shares the current invocation's result and cancellation slots. It cannot be boxed, captured by a lambda or retained across an await.
- **Inner calls.** A cancellable `At.Invoke` callback controls the outer method. `WrapWithCondition` controls just one void operation or field write. Its arguments have already been evaluated.

For the same instruction, the normal sequence is before observers, receiver changes, argument changes, guards, wrappers, the original operation or its single redirect, result changes and after observers. Several guards can veto a call. A false guard skips later guards and the operation. Normal after-observers still run. Wrappers control whether and how often their continuation runs.

Within a stage, higher `Priority` runs first, then lower `Order`. Ties use profile order when present, then mixin ID and signature. See [the order and cancellation tests](../tests/Astra.Mixin.Tests/ReadinessChecks.cs).

## Keep state local to an invocation

For a target `int Quote(int amount)`, remember a minimum price without a global dictionary.

```csharp
[Inject("Quote", At.Head)]
public static void Remember(int amount, [Share("floor")] ref int floor, CallbackRef<int> callback)
    => floor = amount / 2;

[ModifyReturnValue("Quote")]
public static int ApplyFloor(int current, [Share("floor")] ref int floor)
    => Math.Max(current, floor);
```

Each call gets a new zero-initialized slot. The default key includes the mixin identity. Different mods can explicitly agree on a namespace, key and exact type. A mismatched type blocks planning with `AM218`. If a call path bypasses a writer, a reader sees the default value.

Use `locals Game.dll Namespace.Type::Method --json` on the exact game build before capturing locals. Slots can be reused. A matching Portable PDB enables a scoped name such as `[LocalCapture("price")]`. An explicit slot or an unambiguous type can work without symbols. The planner still checks definite assignment.

On `Inject`, write back with `[LocalCapture("price", Writable = true)] ref int price`. Changing a local after its value has already been loaded onto the stack does not rewrite the pending return value. Use a result transform for that. For a non-void call followed by a conversion and a store, try `At.InvokeAssign` with `AssignmentWindow = 2, RequireStore = true`. See [assignment tests](../tests/Astra.Mixin.Tests/AdvancedPointChecks.cs).

## Handle updates and conflicts

Save a known-good plan with `plan --out approved.json`, then pass `--baseline approved.json` to `audit`, `run` or `weave` with the same inputs. Inspect the actual target, original offsets, order and input hashes. Keep the previous game, plugins, tools and plan together so you can roll back. The current writer emits schema 21 and reads compatible plans from schemas 17 through 20.

| Finding | How to respond |
|---|---|
| `AM120` / `ASA003` | Inspect overloads. Specify an exact outer parameter list. |
| `AM131` | Check actual candidates before setting `Require`, `Allow` or `Ordinal`. A missing required location deserves investigation. |
| `AM134` / `AM184` | Only one redirect may own an instruction. An overwrite owns the whole method. Prefer composable wrappers or result transforms. |
| `AM187` | Review the order of possible return writers. Keep a matching Portable PDB next to each mod to locate source lines. |
| `AM188` | Inspect shared expression edits. Use `--strict-expressions` to block them independently of return writers. |
| `AM219` | Use one same-named `Surrogate` overload for each otherwise unsupported signature. The primary wins when it matches. |
| `AM230` | The verifier rejected the staged output. Compare existing game diagnostics and keep the original files. |
| `AM283` | Check local names, symbol identity and scope. Select by slot if the game shipped without symbols. |
| `ASB001` | Build the mod for net11.0 with the .NET 11 SDK. Test an older game DLL under the intended runtime separately. |

For `audit`, exit 0 means Ready, 1 indicates a usage or file problem, 2 means Blocked and 3 means Review. A Ready report can contain advice. The `run` command propagates the game's own exit code if the game runs.

## Load a real game

Use the managed DLL containing the rule as `--game`. For a referenced class library, pass the executable assembly as `--entry`. When the game loads that library by filename, also specify `--dynamic` and any other file-loaded DLLs with `--module`. A module launch uses a temporary binary directory and a new process. Configure assets and a separate save directory yourself. See the [OpenRA project](../samples/OpenRA/README.md).

Build only against trusted inputs. A planner extension runs during inspection. Mods execute with the host process's permissions. Astra does not attach to a live game or manage save migration. Do not redistribute game binaries or assets with your mod.

For more examples, see [private access with generated bridges](../samples/Workshop/Rules/Rules.cs), [refmaps](../samples/Station/Promo/Station.Promo.csproj), [multi-mod profiles](../samples/Pulse/Profiles/standard.json) and [the exact API listing](PublicAPI.md).
