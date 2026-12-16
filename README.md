# Astra Mixin

**English** · [简体中文](README.zh-CN.md) · [First mod](docs/Tutorial.md) · [中文教程](docs/Tutorial.zh-CN.md) · [Coming from Java Mixin](docs/MixinParity.en.md)

Astra Mixin lets you change the rules of a managed C# game with a separate mod DLL. Select a class and a method, write a typed handler, then preview exactly where it will run. Astra weaves a copy of the game assemblies before their first load. The original files stay intact.

**1.7.0-preview.1** · .NET 11 · C# 15 · [MIT](LICENSE)

**[What's new in 1.7](docs/Release-v1.7.0-preview.1.md)** · Capture a subexpression, wrap an operation or merge a private helper. Review shared edits with `audit`.

Try the [expression tutorial](docs/Expressions.md). Select `price * units` to discount apples while leaving delivery and the price of pears unchanged. Inspect the original method with `targets --expressions`, then generate a typed handler with `new --expression`.

Next, [give each shop its own history](docs/Members.md). One mod adds two properties and an event. A second mod prints receipts through a shared C# interface and still runs if you remove the first mod.

## One change, one building

This [OpenRA mod](samples/OpenRA/PowerPlant/Mixin.cs) halves the cost of a regular power plant. The game still computes the price. Returning `price` for every other building preserves any adjustments from mods that ran earlier.

```csharp
using Astra.Mixin;
using OpenRA;
using OpenRA.Mods.Common.Traits;

[Mixin(typeof(ProductionQueue), Id = "lab.power")]
public static class PowerDiscount
{
    [ModifyReturnValue(nameof(ProductionQueue.GetProductionCost))]
    public static int Discount(int price, ActorInfo unit) =>
        unit.Name == "powr" ? price / 2 : price;
}
```

Handler order matters. In the [single-player price tests](samples/OpenRA/README.md), a 300-credit plant cost **210** with the discount followed by a 60-credit fee, and **180** with the fee applied first. The CLI reports both writers and their order with `AM187`. Use `--strict-returns` to block that combination. Competing redirects or an exclusive overwrite already block the plan by default.

## Try it from a clone

Install the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) matching [global.json](global.json). Run the following from a fresh checkout. The first restore uses NuGet. The example game and mods are built from source.

```sh
git clone https://github.com/taojunsama744/Astra.Mixin.git
cd Astra.Mixin
dotnet restore Astra.Mixin.slnx
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet pack Astra.Mixin.slnx -c Release --no-build --no-restore -o artifacts/packages
```

Create your first mod against [Orchard](samples/Orchard/Trees.cs). No external game, account or IDE extension is needed.

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll new farm.harvest --game samples/Orchard/bin/Release/net11.0/Orchard.dll --target "AppleTree::Harvest()" --at value --out .local/Harvest
```

Open `.local/Harvest/Mixin.cs` and change `return current;` to `return current * 2;`. Preview the binding, then run the game.

```sh
dotnet run --project .local/Harvest/Mod.csproj -c Release --property:AstraCheck=true
dotnet run --project .local/Harvest/Mod.csproj -c Release
```

The last line shows **6 apples, 0 on the second pick, and 2 pears**. The tree still empties on the first pick. [Follow the tutorial](docs/Tutorial.md) to verify the original game, add a second mod and inspect a conflict.

The repository contains source. To build a portable kit with `cli/`, `demo/`, `packages/` and the Windows launchers, run `dotnet run --project eng -c Release -- bundle` after packing and extract the resulting ZIP from `artifacts/`. The GitHub source download has the same layout as a clone. Use the local package feed for this candidate.

## Choose a hook

| I want to… | Start with | What to check |
|---|---|---|
| Change a result | `[ModifyReturnValue]` | First parameter is the current result. Optionally take all original method arguments. |
| Change a subtotal or comparison | `[ModifyExpressionValue]` and `[Expression]` | Check the original IL and require a unique match. Comparisons return `bool`. |
| Inspect, cancel or change inputs | `[Inject]` with `At.Head` | Use `ref` for arguments you change and `Cancellable = true` for an early return. |
| Change one item in a repeated call | `[ModifyArg]` with `StringArg` | Match a literal item ID. Argument positions start at zero. |
| Skip a side effect | `[WrapWithCondition]` | A false result skips a void call or field write. The surrounding method continues. |
| Compose around another mod | `[WrapOperation]` or `[WrapMethod]` | Call the typed continuation to let the next handler run. |
| Carry a value from entry to exit | `[Share]` | A fresh slot belongs to one invocation. Recursion and other mods stay isolated by default. |
| Inspect or edit a local | `locals` and `[LocalCapture]` | Check type, assignment and scope. Writing requires `Writable = true` and `ref`. |
| Distinguish two identical calculations | `[Expression("@(price * units) + fee")]` | Match the full context and change only the captured product. |
| Keep an existing implementation | `[Intrinsic]` or `[VirtualOverride]` | Check whether the game declares the method directly or inherits a virtual method. |
| Keep per-instance state | `[Unique]` and `[MixinInterface]` | Store properties or events privately and expose only the shared contract. |
| Support a changed signature | `[Surrogate]` | The primary wins if compatible. Otherwise exactly one alternate must match. |

Check the [supported method signatures](docs/Signatures.md) before choosing a patch. See the [author reference](docs/AuthorGuide.md), [public signatures](docs/PublicAPI.md), [Java comparison](docs/MixinParity.en.md) and [Chinese API manual](docs/API.md). The `Astra.Mixin` package includes English XML documentation, a Roslyn analyzer, source generators and code fixes.

## Before shipping a mod

- Use a trusted managed host whose first load you control. Review any planning extensions before loading them. An isolated load context does not sandbox a mod.
- Use `targets` to resolve overloads and `plan` to inspect hits. Save an approved baseline. After an update, run `audit --baseline` and review any changed target, call order or input hash before launching.
- The supported toolchain targets .NET 11. An older game DLL may run under .NET 11. Its original runtime may still be unable to load the mod. NativeAOT, IL2CPP, ReadyToRun, signed targets and attaching to a running game are outside this release.
- Windows x64 and Linux x64 (Debian under QEMU) passed the same RC3 archive checks. Native Apple Silicon validation remains open. The [freeze record](docs/Freeze-v1.0.md) describes that historical archive, including the initial allocation-test failure and reruns. The current source includes follow-up tests and documentation.

## Build and verify

```sh
dotnet test Astra.Mixin.slnx -c Release --no-restore
dotnet run --project eng -c Release -- check-public-api
dotnet run --project eng -c Release -- check-expressions
dotnet run --project eng -c Release -- check-game-mods
```

The [engineering tools](eng/README.md) use the same .NET 11 SDK. Run `dotnet run --project eng -c Release -- --help` to list the commands. The [verification workflow](.github/workflows/verify.yml) includes IL verification, compatibility, conflict recovery and the cross-platform archive check. See [the development roadmap](docs/Roadmap.md) for the release criteria.

## License and credits

Astra Mixin is an independent C# implementation inspired by [SpongePowered Mixin](https://github.com/SpongePowered/Mixin) and [Minerals.AutoMixins](https://github.com/SzymonHalucha/Minerals.AutoMixins). It uses [Mono.Cecil](https://github.com/jbevain/cecil) to work with CLR assemblies. It does not load Java mods.

Astra's original code and documentation are available under the [MIT License](LICENSE). Dependencies retain their [own licenses](THIRD-PARTY-NOTICES.md). External games and their assets are not included.
