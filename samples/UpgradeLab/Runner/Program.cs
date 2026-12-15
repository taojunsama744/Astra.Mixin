using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

// This is an offline acceptance test with trusted inputs. A running application
// would obtain the approved plan from its release record, not the candidate.
var root = Path.GetFullPath("../../../..", AppContext.BaseDirectory);
string Output(string folder, string name) => Path.Combine(root, folder, "bin", "Release", "net11.0", name + ".dll");
string plugin = Output("Plugin", "Delivery.Rebate");
WeaveRequest Request(string folder) => new(Output(folder, "Delivery.Core"), [plugin], []);

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

try
{
    if (args.Length > 1) throw new ArgumentException("Expected at most one trusted baseline path.");
    var stable = MixinWeaver.Weave(Request("Stable"));
    var approved = PlanSnapshot.Parse(args.Length == 1 ? File.ReadAllText(args[0]) : stable.Snapshot().ToJson());
    string saved = approved.ToJson();
    using var current = Checkout.Open(stable, approved, out var original);
    Check(current != null && original.Status == AuditStatus.Ready, original.ToJson());
    var live = current!;
    Check(live.Quote(0) == 0 && live.Calls() == 0, "Cancelled quote called the original.");
    int first = live.Quote(4);
    Check(first == 18, $"Unexpected baseline rate. Expected 18 for four boxes, got {first}. Check Plugin/Rebate.cs.");
    Check(live.Calls() == 1, "Expected one original call.");
    Console.WriteLine("PASS Ready   4 boxes = 18, cancelled request = 0 calls");

    var changed = MixinWeaver.Weave(Request("Changed"));
    using var pending = Checkout.Open(changed, approved, out var review);
    Check(pending == null && review.Status == AuditStatus.Review && review.ComparedToBaseline &&
          review.Findings.Any(f => f.Code is "AM165" or "AM166" or "AM167"), review.ToJson());
    Check(live.Quote(4) == 18 && live.Calls() == 2, "Review interrupted the current service.");
    Console.WriteLine($"PASS Review  {string.Join(", ", review.Findings.Select(f => f.Code))} / current rate = 18");

    var blocked = MixinWeaver.Audit(Request("Renamed"), approved);
    Check(blocked.Status == AuditStatus.Blocked && !blocked.ComparedToBaseline &&
          blocked.Findings.Any(f => f.Code == "AM120"), blocked.ToJson());
    Check(live.Quote(4) == 18 && live.Calls() == 3, "Blocked upgrade interrupted the current service.");
    Console.WriteLine("PASS Blocked AM120 / current rate = 18");

    // Exercise the new business rule only in a separate, trusted test session.
    // A review never grants permission to replace the current release.
    using (var trial = new MixinRuntime(changed))
    {
        var quote = Checkout.Bind(trial);
        Check(quote(4) == 22 && quote(0) == 0 && quote(10) == 58, "New tariff failed its business cases.");
    }
    Check(live.Calls() == 3, "Trial leaked state into the running release.");
    var tested = PlanSnapshot.Parse(changed.Snapshot().ToJson());
    using (var next = Checkout.Open(changed, tested, out var verification))
    {
        Check(next != null && next.Calls() == 0 && next.Quote(4) == 22 && next.Calls() == 1, verification.ToJson());
        Check(live.Calls() == 3, "The contexts shared static counters.");
        Console.WriteLine("PASS Isolated trial and new session / new rate = 22");
    }

    // Reuse the original live instance, with its state intact. Retire the new one.
    Check(live.Quote(4) == 18 && live.Calls() == 4 && approved.ToJson() == saved, "Rollback failed.");
    Check(stable.Mods.Single().Sha256 == changed.Mods.Single().Sha256, "Plugin changed between hosts.");
    Console.WriteLine("PASS Rollback 4 boxes = 18 / original calls = 4 / same plugin");
    return 0;
}
catch (Exception error) when (error is MixinException or InvalidOperationException or IOException or ArgumentException)
{
    Console.Error.WriteLine($"FAILED - {error.Message}");
    return 1;
}

// Keep the compare and launch path together. Never reopen disk inputs between
// the baseline check and execution. Dispose the context if binding fails.
sealed class Checkout : IDisposable
{
    private readonly MixinRuntime runtime;
    public Func<int, int> Quote { get; }
    public Func<int> Calls { get; }

    public static Checkout? Open(WeaveResult candidate, PlanSnapshot baseline, out AuditReport report)
    {
        report = candidate.Snapshot().CompareTo(baseline);
        return report.ComparedToBaseline && report.Status == AuditStatus.Ready ? new Checkout(candidate) : null;
    }

    public static Func<int, int> Bind(MixinRuntime runtime) => runtime.Host
        .GetType("Delivery.Rates", throwOnError: true)!.GetMethod("Quote", [typeof(int)])!
        .CreateDelegate<Func<int, int>>();

    private Checkout(WeaveResult candidate)
    {
        runtime = new MixinRuntime(candidate);
        try
        {
            Quote = Bind(runtime);
            Calls = runtime.Host.GetType("Delivery.Rates", throwOnError: true)!
                .GetProperty("Calls")!.GetMethod!.CreateDelegate<Func<int>>();
        }
        catch
        {
            runtime.Dispose();
            throw;
        }
    }

    public void Dispose() => runtime.Dispose();
}
