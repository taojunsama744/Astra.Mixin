using System.Globalization;
using System.Text;

namespace Astra.Build;

internal static partial class Tools
{
    public static void Log(Value message) => Console.WriteLine(message.ToString());
    public static InvalidOperationException Failure(Value message) => new(message.ToString());
    public static void Require(bool condition, Value reason)
    {
        if (!condition) throw Failure(reason);
    }
    public static void Equal(Value a, Value b, Value reason = default) => Require(a == b, $"{a} != {b} {reason}");
    public static void NotEqual(Value a, Value b) => Require(a != b, $"Unexpected match: {a}");
    public static void Throws(string pattern, Action test)
    {
        try { test(); }
        catch (InvalidOperationException ex) when (Regex.IsMatch(ex.Message, pattern)) { return; }
        throw Failure($"Expected failure matching '{pattern}'");
    }
}

internal sealed class Arguments(string description)
{
    private sealed record Option(string Name, bool Required, Value Choices, Value Default, bool Flag, bool Repeat, bool Integer, string Help)
    {
        public string Key => Name.TrimStart('-').Replace('-', '_');
    }
    private readonly List<Option> options = [];
    public void Add(string name, bool required = false, Value choices = default, Value fallback = default,
        bool flag = false, bool repeat = false, bool integer = false, string help = "") =>
        options.Add(new(name, required || (!name.StartsWith('-') && fallback.IsNull), choices, flag ? false : fallback, flag, repeat, integer, help));
    public Value Parse(string[] argv, bool exclusive = false)
    {
        if (argv.Contains("-h") || argv.Contains("--help"))
        {
            Console.WriteLine(description);
            foreach (var opt in options) Console.WriteLine($"  {opt.Name}{(opt.Required ? " (required)" : "")}  {opt.Help}");
            throw new HelpRequested();
        }
        var values = Map();
        var positional = new Queue<Option>(options.Where(x => !x.Name.StartsWith('-')));
        for (int i = 0; i < argv.Length; i++)
        {
            string token = argv[i];
            bool named = token.StartsWith('-');
            var pair = token.Split('=', 2);
            var opt = named ? options.Find(x => x.Name == pair[0]) : positional.TryDequeue(out var p) ? p : null;
            if (opt == null) throw new ArgumentException($"Unexpected argument {token}");
            Value value = true;
            if (!opt.Flag)
            {
                value = !named ? token : pair.Length == 2 ? pair[1] : ++i < argv.Length && !argv[i].StartsWith("--", StringComparison.Ordinal) ? argv[i] :
                    throw new ArgumentException($"Missing value for {token}");
                if (opt.Integer) value = int.TryParse(value.ToString(), out var n) ? n : throw new ArgumentException($"Expected integer for {token}");
                if (opt.Choices.HasValue && !opt.Choices.Has(value)) throw new ArgumentException($"Expected {opt.Choices} for {token}");
            }
            else if (pair.Length > 1) throw new ArgumentException($"Unexpected value for {opt.Name}");
            if (opt.Repeat) values.GetOrAdd(opt.Key, Seq()).Add(value);
            else values.Set(opt.Key, value);
        }
        if (exclusive && values.Has("rid") == values.Has("merge")) throw new ArgumentException("Specify exactly one of --rid or --merge");
        foreach (var option in options)
            if (!values.Has(option.Key))
            {
                if (option.Required) throw new ArgumentException($"Missing {option.Name}");
                values.Set(option.Key, option.Default);
            }
        return values;
    }
}
internal sealed class HelpRequested : Exception;

internal static class Program
{
    private static readonly Dictionary<string, (Func<string[], int> Run, string Summary)> Commands = new()
    {
        ["bundle"] = (Bundle.Start, Bundle.Description),
        ["bundle-modkit"] = (BundleModkit.Start, BundleModkit.Description),
        ["bundle-openra"] = (BundleOpenra.Start, BundleOpenra.Description),
        ["bundle-upgrade-lab"] = (BundleUpgradeLab.Start, BundleUpgradeLab.Description),
        ["check-advanced"] = (CheckAdvanced.Start, CheckAdvanced.Description),
        ["check-audit"] = (CheckAudit.Start, CheckAudit.Description),
        ["check-bakery"] = (CheckBakery.Start, CheckBakery.Description),
        ["check-beacon"] = (CheckBeacon.Start, CheckBeacon.Description),
        ["check-callbacks"] = (CheckCallbacks.Start, CheckCallbacks.Description),
        ["check-capture"] = (CheckCapture.Start, CheckCapture.Description),
        ["check-climb"] = (CheckClimb.Start, CheckClimb.Description),
        ["check-compatibility"] = (CheckCompatibility.Start, CheckCompatibility.Description),
        ["check-conflicts"] = (CheckConflicts.Start, CheckConflicts.Description),
        ["check-contracts"] = (CheckContracts.Start, CheckContracts.Description),
        ["check-expressions"] = (CheckExpressions.Start, CheckExpressions.Description),
        ["check-extensions"] = (CheckExtensions.Start, CheckExtensions.Description),
        ["check-fixes"] = (CheckFixes.Start, CheckFixes.Description),
        ["check-freeze"] = (CheckFreeze.Start, CheckFreeze.Description),
        ["check-game-mods"] = (CheckGameMods.Start, CheckGameMods.Description),
        ["check-generic"] = (CheckGeneric.Start, CheckGeneric.Description),
        ["check-item-ids"] = (CheckItemIds.Start, CheckItemIds.Description),
        ["check-library"] = (CheckLibrary.Start, CheckLibrary.Description),
        ["check-lifecycle"] = (CheckLifecycle.Start, CheckLifecycle.Description),
        ["check-market"] = (CheckMarket.Start, CheckMarket.Description),
        ["check-members"] = (CheckMembers.Start, CheckMembers.Description),
        ["check-modules"] = (CheckModules.Start, CheckModules.Description),
        ["check-oligopoly"] = (CheckOligopoly.Start, CheckOligopoly.Description),
        ["check-onboarding"] = (CheckOnboarding.Start, CheckOnboarding.Description),
        ["check-openra"] = (CheckOpenra.Start, CheckOpenra.Description),
        ["check-openra-client"] = (CheckOpenraClient.Start, CheckOpenraClient.Description),
        ["check-openra-prices"] = (CheckOpenraPrices.Start, CheckOpenraPrices.Description),
        ["check-packages"] = (CheckPackages.Start, CheckPackages.Description),
        ["check-parcel"] = (CheckParcel.Start, CheckParcel.Description),
        ["check-platforms"] = (CheckPlatforms.Start, CheckPlatforms.Description),
        ["check-points"] = (CheckPoints.Start, CheckPoints.Description),
        ["check-portable"] = (CheckPortable.Start, CheckPortable.Description),
        ["check-previous"] = (CheckPrevious.Start, CheckPrevious.Description),
        ["check-profiles"] = (CheckProfiles.Start, CheckProfiles.Description),
        ["check-public-api"] = (CheckPublicApi.Start, CheckPublicApi.Description),
        ["check-pulse"] = (CheckPulse.Start, CheckPulse.Description),
        ["check-research"] = (CheckResearch.Start, CheckResearch.Description),
        ["check-roastery"] = (CheckRoastery.Start, CheckRoastery.Description),
        ["check-selections"] = (CheckSelections.Start, CheckSelections.Description),
        ["check-station"] = (CheckStation.Start, CheckStation.Description),
        ["check-studio"] = (CheckStudio.Start, CheckStudio.Description),
        ["check-twin"] = (CheckTwin.Start, CheckTwin.Description),
        ["check-upgrade"] = (CheckUpgrade.Start, CheckUpgrade.Description),
        ["check-upgrade-lab"] = (CheckUpgradeLab.Start, CheckUpgradeLab.Description),
        ["check-workshop"] = (CheckWorkshop.Start, CheckWorkshop.Description),
        ["compare-il"] = (CompareIl.Start, CompareIl.Description),
        ["compare-scale"] = (CompareScale.Start, CompareScale.Description),
        ["compare-stress"] = (CompareStress.Start, CompareStress.Description),
        ["test-compare-il"] = (TestCompareIl.Start, TestCompareIl.Description),
        ["test-freeze"] = (TestFreeze.Start, TestFreeze.Description),
        ["test-portable"] = (TestPortable.Start, TestPortable.Description),
        ["verify-rc3"] = (VerifyRc3.Start, VerifyRc3.Description),
    };

    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length > 2 && args[0] == "--root")
        {
            Root = Path.GetFullPath(args[1]);
            args = args[2..];
        }
        if (args.Length == 0 || args[0] is "help" or "-h" or "--help")
        {
            Console.WriteLine("dotnet run --project eng -- <command> [options]");
            foreach (var (key, entry) in Commands) Console.WriteLine($"  {key,-24} {entry.Summary}");
            return 0;
        }
        try
        {
            if (!Commands.TryGetValue(args[0], out var cmd)) throw new ArgumentException($"Unknown command {args[0]}. Use --help.");
            if (args[0].StartsWith("test-", StringComparison.Ordinal) || args[0] == "check-packages")
            {
                if (args.Length == 2 && args[1] is "-h" or "--help")
                {
                    Console.WriteLine(cmd.Summary);
                    return 0;
                }
                if (args.Length > 1) throw new ArgumentException($"{args[0]} takes no arguments.");
            }
            return cmd.Run(args[1..]);
        }
        catch (HelpRequested) { return 0; }
        catch (ArgumentException error) { Console.Error.WriteLine(error.Message); return 2; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
