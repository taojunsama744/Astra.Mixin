# From Java Mixin to Astra Mixin

[简体中文对照](MixinParity.md) · [First mod](Tutorial.md) · [C# author guide](AuthorGuide.md) · [Public signatures](PublicAPI.md)

Astra Mixin is an independent C# implementation. It transforms managed assemblies with Mono.Cecil before the host loads them. A Java developer can reuse the idea of a targeted handler, but must reselect the operation in CLR IL and compile a .NET plugin. Java bytecode, annotation processors and mixin configuration files do not run in Astra.

This comparison covers **Astra 1.7.0-preview.1**. The Java references are [SpongePowered Mixin 0.8.7](https://github.com/SpongePowered/Mixin/tree/0.8.7), [Fabric's 0.17.5+mixin.0.8.7 build](https://maven.fabricmc.net/net/fabricmc/sponge-mixin/) and [MixinExtras 0.5.5](https://github.com/LlamaLad7/MixinExtras/releases/tag/0.5.5). [Fabric Loader 0.20.1's dependency list](https://maven.fabricmc.net/net/fabricmc/fabric-loader/0.20.1/fabric-loader-0.20.1.json) provides a concrete combination. MixinExtras features are labelled separately below.

## Port a price rule

Suppose an instance method `Shop.quote(int count)` returns an integer price. In Java, a cancellable callback can replace the return value.

```java
@Mixin(Shop.class)
abstract class ShopMixin {
    @Inject(method = "quote(I)I", at = @At("RETURN"), cancellable = true)
    private void discount(int count, CallbackInfoReturnable<Integer> result) {
        if (count >= 10) result.setReturnValue(result.getReturnValue() / 2);
    }
}
```

In a C# game with `int Shop.Quote(int count)`, an ordinary price transform can pass the updated value on to other mods.

```csharp
using Astra.Mixin;

[Mixin(typeof(Shop), Id = "market.bulk")]
public static class BulkPricing
{
    [ModifyReturnValue(nameof(Shop.Quote), ParameterTypes = new[] { typeof(int) })]
    public static int Discount(int price, int count) => count >= 10 ? price / 2 : price;
}
```

**Decide whether later mods should run.** Java's [setReturnValue](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/callback/CallbackInfoReturnable.java) requests cancellation. The C# example above deliberately composes. To stop the chain as well, replace the handler and attribute with the following.

```csharp
[Inject(nameof(Shop.Quote), At.Return, Cancellable = true,
        ParameterTypes = new[] { typeof(int) })]
public static void Discount(int count, CallbackInfo<int> result)
{
    if (count >= 10) result.CancelWith(result.ReturnValue / 2);
}
```

In Astra a normal `ReturnValue` assignment at an exit continues by default. `CancelOnSet = true` makes an assignment cancel a cancellable exit. At entry, an assignment requests early return. Cancellation does not jump out of the handler's own C# body.

## Select locations in the original method

The [upstream injection point registry](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/InjectionPoint.java) describes the Java side. Inspect the original CLR method with `targets` and `locals` before porting an ordinal.

| Java point or selector | Astra | Practical difference |
|---|---|---|
| `HEAD` | `At.Head` | A static callback can take the receiver first with `CaptureInstance = true`. Use `ref` to modify an input. |
| `RETURN` / `TAIL` | `At.Return` / `At.Tail` | Normal returns versus the last physical return in the selected range. Early exits can bypass the latter. |
| `INVOKE` | `At.Invoke` | Match `Owner`, `Member` and optionally `CallParameterTypes`. Cancelling an invoke callback exits the outer method. |
| [INVOKE_ASSIGN](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points/AfterInvoke.java) | `At.InvokeAssign` | The default looks one instruction ahead. A larger `AssignmentWindow` can cross known conversions. `RequireStore` refuses the fallback to the call. |
| [INVOKE_STRING](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/points/BeforeStringInvoke.java) | `StringArg` / `StringArgIndex` | A statically provable literal can distinguish a multi-argument call. No evaluation of runtime strings. |
| `FIELD` / `NEW` | `At.Field` / `At.NewObject` | Select a field direction explicitly. A reference object is normally constructed by a single `newobj` instruction. |
| `JUMP` / `CONSTANT` | `At.Jump` / `At.Constant` | Observe branch families and explicit literal loads. Optimized or implicit comparisons do not always produce a matching load. |
| `LOAD` / `STORE` | `ModifyVariable` and `LocalAccess` | CLR arguments and locals occupy separate slots. Choose a local by slot, type or a scoped Portable PDB name. |
| Constructor head | Constructor `At.Return` only | No arbitrary access to an uninitialized receiver. Constructor callbacks cannot cancel. |
| Multiple `@At` / `@Slice` | `AlsoAt` / named `Slice` | Compatible selectors form a union. Duplicate offsets trigger one callback. |
| `ordinal`, shift and descriptors | `AtOrdinal`, `Ordinal`, `Shift` and CLR types | Filter within a selector, then across the union. Use before/after timing. Arbitrary offsets and the full JVM selector grammar are unavailable. |
| Custom point | `InjectionPoint` | A trusted planning extension filters eligible original offsets. See [NamedLine](../samples/Receipt/Points/NamedLine.cs). |

## Core declarations

| SpongePowered Mixin | Astra | Notes |
|---|---|---|
| `@Mixin` / `@Pseudo` | `Mixin` / `OptionalMixin` | Target classes directly, or supply the deployed assembly and metadata name to avoid a hard game reference. `AlsoTarget` adds methods. |
| [@Inject](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Inject.java) | `Inject` with `CallbackInfo` or `CallbackRef` | The generic variant carries the result. A stack-only callback cannot escape its invocation. |
| `@ModifyArg` / `@ModifyArgs` | `ModifyArg` / `ModifyArgs` | Change one evaluated argument, or take all explicit arguments as typed `ref` parameters. The receiver has no argument index. |
| `@ModifyVariable` / local capture | `ModifyVariable` / `LocalCapture` | Slot assignment and liveness are checked in original IL. Named access requires matching symbols. |
| `@ModifyConstant` | `ModifyConstant` | Direct loads of int, long, float, double or string. A null literal can be observed. |
| [@Redirect](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Redirect.java) | `Redirect` | Calls, object creation, field access and vector elements. Only one redirect can own a site. No general JVM instanceof mapping. |
| `@Overwrite` / [`@Intrinsic`](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/Intrinsic.java) | `Overwrite` / `Intrinsic` | A regular interface slot can forward to a host method or supply a fallback. `Displace = true` saves the original privately and claims the host method exclusively. |
| Inherited methods and inner classes | [`VirtualOverride` and `AutoMerge`](Members.md) | Override an accessible inherited virtual with a body. A template can opt in to private members, one level of private helper classes and supported closures. |
| `@Shadow` / `@Unique` | `Shadow` / `Unique` | Alias lists, prefixes and constrained base lookup. [Private properties, events and generic helpers](Members.md) share the same name-conflict checks. |
| `@Implements` | `MixinInterface` | Expose a CLR interface, including closed generic and inherited slots. Both C# accessors and prefixed methods can implement a slot. Two matches give `AM181`. |
| `@Final` / `@Mutable` | CLR field rules | Read-only and visibility rules remain in effect. |
| `@Accessor` / `@Invoker` | `Accessor` / `Invoker` | Static partial bridges generated by Roslyn. Use Get, Set, Is, Call or Invoke where unambiguous. Constructor factories use `Constructors.Instance`. |
| `@Group`, `require`, `expect`, `allow` | `Group`, `Require`, `Expect`, `Allow` | Counts refer to candidate sites before global ordinal selection. Groups count active handler–target pairs. |
| [@Surrogate](https://github.com/SpongePowered/Mixin/blob/0.8.7/src/main/java/org/spongepowered/asm/mixin/injection/Surrogate.java) | `Surrogate` | Prefer the primary overload. Exactly one compatible alternate may take its place. Target selection is still explicit. |
| `@Coerce` | Limited common receiver support | Ordinary arguments still require exact types. No general coercion or implicit boxing rule. |

## MixinExtras

| Extension | Astra 1.7 preview |
|---|---|
| [ModifyReturnValue](https://github.com/LlamaLad7/MixinExtras/wiki/ModifyReturnValue) | Current result followed by all or none of the target arguments. See [the OpenRA example](../samples/OpenRA/PowerPlant/Mixin.cs). |
| [ModifyExpressionValue](https://github.com/LlamaLad7/MixinExtras/wiki/ModifyExpressionValue) | Transform call results, object creation, fields, arithmetic, comparisons, bitwise operations, shifts, type tests, casts and array expressions. |
| [WrapOperation](https://github.com/LlamaLad7/MixinExtras/wiki/WrapOperation) / [WrapMethod](https://github.com/LlamaLad7/MixinExtras/wiki/WrapMethod) | A typed `Func` or `Action` continues the chain around calls, construction, fields, arrays, selected expressions or an entire method. |
| [WrapWithCondition](https://github.com/LlamaLad7/MixinExtras/wiki/WrapWithCondition) | Guard a void call or field write. Evaluated inputs stay evaluated. False skips the operation. |
| [ModifyReceiver](https://github.com/LlamaLad7/MixinExtras/wiki/ModifyReceiver) | Replace a reference receiver on a supported `callvirt` or field read/write. Preserve its static type. |
| [Share](https://github.com/LlamaLad7/MixinExtras/wiki/Share) | An invocation-local `ref T` slot on Inject or ModifyReturnValue. A shared namespace enables deliberate cross-mod cooperation. |
| [Local and LocalRef](https://github.com/LlamaLad7/MixinExtras/wiki/Local) | Read by value. For writes on Inject use `Writable = true` with `ref T`. Additional inputs have a fixed order. |
| [Expressions and definitions](https://github.com/LlamaLad7/MixinExtras/wiki/Expressions) | [Expression patterns](Expressions.md) support `?`, one `@(...)` capture and aliases for inputs, slots, types and exact members in one basic block. `AM188` reports shared expression edits. |

## Loading, mapping and conflicts

Astra needs control before the first game load. The host selects a profile, mixin environment and trusted extensions. The CLI can stage file-loaded modules in a separate process. A fresh session can apply different rules. Live replacement of objects in an already running game is outside the current scope.

Astra's mapping generator reads `*.astra-map.json` at build time. Choose the runtime environment explicitly. Map every overload in a renamed method family, and map enclosing types as well as their nested classes. Use a plan to check deployed names. See the [Station example](../samples/Station/Promo/Station.Promo.csproj).

For two handlers at one location, check the operation stage, then descending priority, ascending order, profile order if applicable, and finally mixin ID and signature. In the [two-mod tutorial](Tutorial.md), changing the bonus order moves the answer between 7 and 8. Two redirects at the same instruction fail with `AM134`. An exclusive overwrite conflict gives `AM184`. Shared return writes give `AM187` and can be blocked with `--strict-returns`.

Astra targets managed .NET assemblies. The [Chinese comparison](MixinParity.md) also records historical implementation milestones and specific test cases. Neither Java project is a runtime dependency.
