# Your first two C# game mods

[English home](../README.md) · [简体中文](Tutorial.zh-CN.md) · [Author guide](AuthorGuide.md) · [Java Mixin comparison](MixinParity.en.md)

Change a harvest from **3 to 6 apples**, then add a second mod that makes it 7. Check that picking the empty tree still yields zero, and that a pear tree with the same method name is unaffected.

## 1. Build a game and a local mod SDK

Start with a fresh checkout of [Astra.Mixin](https://github.com/taojunsama744/Astra.Mixin) and the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0). Run every command from the repository root. The code blocks work in PowerShell and POSIX shells. Windows users can also open the generated `Check.cmd` and `Start.cmd` files.

```sh
dotnet restore Astra.Mixin.slnx
dotnet build Astra.Mixin.slnx -c Release --no-restore
dotnet pack Astra.Mixin.slnx -c Release --no-build --no-restore -o artifacts/packages
```

The first restore needs a NuGet source. Packing puts the local dependencies for the tutorial in `artifacts/packages`. The CLI locates this directory when you create a mod. This tutorial uses the **source tree**. If you already built a portable kit, its equivalent paths start at `cli/` and `demo/orchard/`.

## 2. Find the right method

```sh
dotnet samples/Orchard/bin/Release/net11.0/Orchard.dll
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll targets samples/Orchard/bin/Release/net11.0/Orchard.dll --find Harvest
```

Look at the last line of the game output. The Chinese labels mean apples, another pick from the same tree, and pears. You should see `3, 0, 2`. The second command reads assembly metadata without starting the game.

Both `Orchard.AppleTree` and `Orchard.PearTree` have a `Harvest()` method. The [original code](../samples/Orchard/Trees.cs) empties the tree before it returns the number picked. A return transform preserves that state change.

## 3. Double the result

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll new farm.harvest --game samples/Orchard/bin/Release/net11.0/Orchard.dll --target "AppleTree::Harvest()" --at value --out .local/Harvest
```

Open `.local/Harvest/Mixin.cs`. The template is a no-op. Replace just `return current;` with the following statement.

```csharp
return current * 2;
```

`current` already includes earlier edits at this return point. Let the game decide how much fruit is available, then scale that result.

```sh
dotnet run --project .local/Harvest/Mod.csproj -c Release --property:AstraCheck=true
dotnet run --project .local/Harvest/Mod.csproj -c Release
```

Check that the plan names `Orchard.AppleTree::Harvest`. The second command should print a line like this.

```text
苹果 +6    再摘同一棵树 +0    梨 +2
```

## 4. Add a bonus without restoring fruit to an empty tree

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll new farm.bonus --game samples/Orchard/bin/Release/net11.0/Orchard.dll --target "AppleTree::Harvest()" --at value --out .local/Bonus
```

Replace the contents of `.local/Bonus/Mixin.cs` with this independent mod.

```csharp
using Astra.Mixin;
using GameType = Orchard.AppleTree;

[Mixin(typeof(GameType), Id = "farm.bonus")]
public static class GameMixin
{
    [ModifyReturnValue(nameof(GameType.Harvest), Order = 10)]
    public static int AddOne(int current) => current > 0 ? current + 1 : current;
}
```

```sh
dotnet build .local/Bonus/Mod.csproj -c Release
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll run samples/Orchard/bin/Release/net11.0/Orchard.dll --mod .local/Harvest/bin/Release/net11.0/AstraPlugin.farm.harvest.dll --mod .local/Bonus/bin/Release/net11.0/AstraPlugin.farm.bonus.dll
```

The first mod uses the default order of 0. At equal priority, the bonus runs later because its order is 10. The result is **7, 0, 2**. To try the reverse, change the bonus to `Order = -10` and rerun the last two commands. You should get **8, 0, 2**. Reordering DLL arguments alone leaves this order unchanged.

## 5. Read a conflict report

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll audit samples/Orchard/bin/Release/net11.0/Orchard.dll --mod .local/Harvest/bin/Release/net11.0/AstraPlugin.farm.harvest.dll --mod .local/Bonus/bin/Release/net11.0/AstraPlugin.farm.bonus.dll --strict-returns --html .local/strict.html
```

An exit code of **2** is expected here. Open `.local/strict.html` and look for `AM187`, `farm.harvest` and `farm.bonus`. Both mods can write to the same result. Without `--strict-returns` this is informational and the combination can run. A conflicting redirect or exclusive replacement blocks in either mode.

To test mods from another author, place their trusted entry DLLs in the generated project's `Mods/` directory. Keep a matching Portable PDB beside each DLL to get source locations. Do not add the project's own DLL a second time.

## 6. Save a known-good plan and disable the mods

Keep the doubling mod alone. Save its plan, then compare the same inputs as a sanity check.

```sh
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll plan samples/Orchard/bin/Release/net11.0/Orchard.dll --mod .local/Harvest/bin/Release/net11.0/AstraPlugin.farm.harvest.dll --out .local/harvest-plan.json
dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll audit samples/Orchard/bin/Release/net11.0/Orchard.dll --mod .local/Harvest/bin/Release/net11.0/AstraPlugin.farm.harvest.dll --baseline .local/harvest-plan.json --json
```

Expect `Status = Ready` with `ComparedToBaseline = true`. After a game update repeat only the audit command against the updated inputs. Review changes before approving a new plan. The old plan is preserved if you accidentally reuse its filename.

```sh
dotnet run --project .local/Harvest/Mod.csproj -c Release
dotnet samples/Orchard/bin/Release/net11.0/Orchard.dll
```

The generated project runs just the doubling mod and returns **6, 0, 2** if its Mods directory is empty. Launching Orchard directly restores **3, 0, 2**. No original game DLL needs to be replaced.

## When something goes wrong

| Symptom | Next step |
|---|---|
| Missing Astra.Mixin package | Run the pack command first. Create the project from the repository root or point its NuGet source at `artifacts/packages`. |
| Project directory already exists | Reuse its `Mixin.cs`, or choose a new ID and output path. Generation never overwrites your work. |
| AM120 or ASA003 | Copy the exact method with its parameter types from `targets`. |
| Changed game or mod | Read the saved plan and run `audit`. Exit 3 asks for review. Exit 2 blocks the combination. |
| Need the error in English | Run `dotnet src/Astra.Mixin.Cli/bin/Release/net11.0/Astra.Mixin.Cli.dll explain AM187 --weaver`. Some interactive prompts and sample output are in Chinese. |

For a real game, inspect the managed gameplay DLL before loading it. Use `--entry` if it is a library, and `--dynamic` for a module the host opens by filename. See the [OpenRA sample](../samples/OpenRA/README.md) and [author guide](AuthorGuide.md) for the distinction. Only load code you trust.
