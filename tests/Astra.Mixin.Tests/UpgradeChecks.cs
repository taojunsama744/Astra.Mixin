using System.Text.Json.Nodes;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class UpgradeChecks
{
    private const string Source = """
        public static class Model {
            public static int Posted;
            public static int Net(int n) => n * 5;
            public static int Tax(int n) => n + 3;
            public static int Other() => 0;
            public static int Quote(int n) {
                int bill;
                try { bill = Net(n); }
                finally { Posted++; }
                return bill;
            }
            public static int Pair(int n) => Net(n) + Net(n + 1);
            public static int Message(int n) {
                Posted = n + 3;
                if(n == 0) throw new System.Exception("private business text");
                return Net(n);
            }
        }
        """;
    private const string Cap = """
        [ModifyVariable("Quote", 0, LocalAccess.Store)]
        public static int Limit(int n) => System.Math.Min(30, n);
        """;
    private const string Pair = """
        [ModifyExpressionValue("Pair", typeof(Model), "Net", Require=2)]
        public static int Fee(int n) => n + 2;
        """;
    private const string Redirect = """
        [Redirect("Pair", typeof(Model), "Net", Require=2)]
        public static int Price(int n) => n + 3;
        """;
    private const string Wrapper = """
        [WrapOperation("Pair", typeof(Model), "Net", Require=2)]
        public static int Wrap(int n, System.Func<int,int> next) => next(n + 1);
        """;

    public static void Register(Fixture f, Action<string, Action> test)
    {
        int next = 0;
        string Host(string source, string name = "Invoices") => f.Component($"upgrade/app-{next++}", name, source);
        string original = Host(Source);
        string Mod(string name, string body, string? id = null, int priority = 0) =>
            f.Component($"upgrade/mod-{next++}", name, $$"""
                using Astra.Mixin;
                [Mixin(typeof(Model), Id="{{id ?? name}}", Priority={{priority}})]
                public static class Extension { {{body}} }
                """, original);

        string cap = Mod("Cap", Cap), fee = Mod("Fee", Pair);
        string a = Mod("East", Redirect), b = Mod("West", Redirect);
        string outer = Mod("Member", Wrapper, priority: 100), inner = Mod("Weight", Wrapper, priority: 50);
        var snapshot = MixinWeaver.Weave(original, cap, fee).Snapshot();
        AuditReport Upgrade(string source) => MixinWeaver.Audit(new(Host(source), [fee, cap], []), snapshot);
        static void Assert(bool ok, string reason)
        {
            if (!ok) throw new Exception(reason);
        }
        static void Expect(AuditReport report, AuditStatus status, string? code = null)
        {
            if (report.Status != status || (code != null && !report.Findings.Any(f => f.Code == code)))
                throw new Exception($"Expected {status} {code}. {report.ToJson()}");
        }
        static void Invalid(string json)
        {
            try { PlanSnapshot.Parse(json); }
            catch (MixinException e) when (e.Code == "AM160") { return; }
            throw new Exception("Accepted an incomplete or invalid baseline");
        }

        test("Plan JSON round-trips without input paths and original slot metadata is captured", () =>
        {
            string json = snapshot.ToJson();
            Assert(!json.Contains(original) && PlanSnapshot.Parse(json).ToJson() == json, "Plan did not round-trip");
            var quote = snapshot.Targets.Single(t => t.Method.Contains("::Quote("));
            Assert(quote.Locals[0].EndsWith("System.Int32") && quote.Sites.Single().Context.Contains("::Net("),
                "Missing slot layout or producer");
        });
        test("Reordered mods and byte-identical inputs at different paths are ready", () =>
        {
            var result = MixinWeaver.Weave(Host(Source), fee, cap);
            var check = result.Snapshot().CompareTo(PlanSnapshot.Parse(snapshot.ToJson()));
            Expect(check, AuditStatus.Ready);
            Assert(check.Findings.Length == 0, "Identical input was reported as drift");
        });
        test("A change outside selected methods is informational", () =>
            Expect(Upgrade(Source.Replace("Other() => 0", "Other() => 9")), AuditStatus.Ready, "AM169"));
        test("Re-numbered metadata tokens do not move the underlying operation", () =>
        {
            var revised = Host(Source.Replace("public static int Net", "public static int NewMethod() => 0; public static int Net"));
            var next = MixinWeaver.Weave(revised, fee, cap).Snapshot();
            Assert(snapshot.OriginalSha256 != next.OriginalSha256 &&
                snapshot.Targets.Select(t => t.BodySha256).SequenceEqual(next.Targets.Select(t => t.BodySha256)),
                "Token changes leaked into the fingerprint");
            Expect(next.CompareTo(snapshot), AuditStatus.Ready, "AM169");
        });
        test("Same-named application types are not unified as platform forwarders", () =>
        {
            const string money = "public class Money {}";
            var first = f.Component("upgrade/one", "MoneyA", money);
            var second = f.Component("upgrade/two", "MoneyB", money);
            var host = f.Component("upgrade/one", "InvoicesApp",
                "public static class Model { public static Money Read() => new Money(); }", first);
            var wrong = f.Component("upgrade/two", "MoneyChanger", """
                using Astra.Mixin;
                [Mixin(typeof(Model))] public static class Currency {
                    [ModifyReturnValue("Read")] public static Money Replace(Money old) => old;
                }
                """, host, second);
            Expect(MixinWeaver.Audit(new(host, [wrong], [])), AuditStatus.Blocked, "AM128");
        });
        test("Same slot and offset with a new producer requires review", () =>
        {
            var changed = Host(Source.Replace("bill = Net", "bill = Tax"));
            var plan = MixinWeaver.Weave(changed, cap, fee);
            using var runtime = new MixinRuntime(plan);
            Assert(Equals(13, Fixture.Call(runtime, "Quote", 10)), "Unrestricted upgrade did not reproduce silent change");
            var review = plan.Snapshot().CompareTo(snapshot);
            Expect(review, AuditStatus.Review, "AM165");
            var issue = review.Findings.Single(f => f.Code == "AM165");
            Assert(issue.Before!.Contains("::Net(") && issue.After!.Contains("::Tax(") &&
                issue.Offset == snapshot.Hooks.Single(h => h.Id == "Cap").Offsets.Single(), "Missing before/after evidence");
        });
        test("Moving selected calls changes offsets even at the same match count", () =>
            Expect(Upgrade(Source.Replace("=> Net(n) + Net", "=> 7 + Net(n) + Net")), AuditStatus.Review, "AM164"));
        test("Local drift points to the current handler without inventing conflict participants", () =>
        {
            var finding = Upgrade(Source.Replace("bill = Net", "bill = Tax")).Findings.Single(x => x.Code == "AM165");
            Assert(finding is { Mod: "Cap", Id: "Cap", Participants.Length: 0 } &&
                finding.Handler!.Contains("::Limit(") && finding.Resolution!.Contains("locals"), "Wrong local binding");
        });
        test("Distant edits point to the whole method and its bound handler", () =>
        {
            var issue = Upgrade(Source.Replace("Posted++;", "Posted += 5;")).Findings.Single(x => x.Code == "AM167");
            Assert(issue is { Mod: "Cap", Offset: null } && issue.Resolution!.Contains("branches"), "Wrong method scope");
        });
        test("Multi-site handlers count once when the method changes", () =>
        {
            var prior = PlanSnapshot.Parse(snapshot.ToJson());
            var target = prior.Targets.Single(t => t.Method.Contains("::Pair("));
            var changed = target with { BodySha256 = new string('A', 64) };
            prior.Targets[Array.IndexOf(prior.Targets, target)] = changed;
            var issue = snapshot.CompareTo(prior).Findings.Single(x => x.Code == "AM167");
            Assert(issue is { Mod: "Fee", Id: "Fee", Offset: null } && issue.Handler!.Contains("::Fee("), "Duplicate handler");
        });
        test("Shared instruction changes list the bindings in dispatch order without blaming one plugin", () =>
        {
            var initial = MixinWeaver.Weave(original, inner, outer, cap).Snapshot();
            var updated = Host(Source.Replace("Net(n + 1)", "Net(n + 2)"));
            var report = MixinWeaver.Audit(new(updated, [cap, outer, inner], []), initial);
            Expect(report, AuditStatus.Review, "AM166");
            foreach (var finding in report.Findings.Where(x => x.Code == "AM166"))
            {
                var advice = finding.Resolution!;
                Assert(finding is { Mod: null, Id: null, Handler: null, Offset: not null, Participants.Length: 0 } &&
                    advice.Contains("Member / Member") && advice.Contains("Weight / Weight") && !advice.Contains("Cap / Cap") &&
                    advice.IndexOf("Member / Member", StringComparison.Ordinal) < advice.IndexOf("Weight / Weight", StringComparison.Ordinal),
                    report.ToJson());
            }
        });
        test("Same offsets with changed arithmetic flag the original instruction window", () =>
            Expect(Upgrade(Source.Replace("Net(n + 1)", "Net(n + 2)")), AuditStatus.Review, "AM166"));
        test("Changes distant from the selected slot are still visible", () =>
            Expect(Upgrade(Source.Replace("Posted++;", "Posted += 5;")), AuditStatus.Review, "AM167"));
        test("Changing the local layout is separate from changing its access", () =>
        {
            var prior = PlanSnapshot.Parse(snapshot.ToJson());
            prior.Targets.Single(t => t.Method.Contains("::Quote(")).Locals[0] = "System.Int64";
            Expect(snapshot.CompareTo(prior), AuditStatus.Review, "AM165");
        });
        test("Slot optimized away is blocked instead of silently comparing the other hooks", () =>
            Expect(Upgrade(Source.Replace("int bill;", "").Replace("try { bill = Net(n); }", "return Net(n);")
                .Replace("finally { Posted++; }", "").Replace("return bill;", "")), AuditStatus.Blocked, "AM139"));
        test("Missing call is a failed selector, not a compatible upgrade", () =>
            Expect(Upgrade(Source.Replace("Net(n + 1)", "Tax(n + 1)")), AuditStatus.Blocked, "AM131"));
        test("A plan missing the schema cannot be treated as a verified baseline", () =>
        {
            var json = JsonNode.Parse(snapshot.ToJson())!.AsObject();
            json.Remove("SchemaVersion");
            Invalid(json.ToJsonString());
        });
        test("Missing interface bindings cannot be treated as an empty interface list", () =>
        {
            var json = JsonNode.Parse(snapshot.ToJson())!.AsObject();
            json.Remove("Interfaces");
            Invalid(json.ToJsonString());
        });
        test("A baseline for a foreign host blocks comparison", () =>
            Expect(MixinWeaver.Weave(Host(Source, "Foreign")).Snapshot().CompareTo(snapshot), AuditStatus.Blocked, "AM161"));
        test("Plugin binary drift matters even with identical hook declarations", () =>
        {
            var changed = Mod("Cap", Cap.Replace("30", "31"));
            Expect(MixinWeaver.Weave(original, fee, changed).Snapshot().CompareTo(snapshot), AuditStatus.Review, "AM162");
        });
        test("Removing a mod reports missing handlers", () =>
            Expect(MixinWeaver.Audit(new(original, [fee], []), snapshot), AuditStatus.Review, "AM163"));
        test("Ordering changes with stable IDs require review", () =>
        {
            var changed = Mod("Fee", Pair, priority: 1);
            Expect(MixinWeaver.Audit(new(original, [changed, cap], []), snapshot), AuditStatus.Review, "AM163");
        });
        test("An audit lists every redirect conflict with both participants", () =>
        {
            var audit = MixinWeaver.Audit(new(original, [a, b, outer], []));
            Expect(audit, AuditStatus.Blocked, "AM134");
            Assert(audit.Findings.Count(x => x.Code == "AM134") == 2 && audit.Sites.Length == 2 &&
                audit.Sites.All(s => s.Conflict && s.Chain.Select(c => c.Id).SequenceEqual(["Member","East","West"])),
                "Incomplete conflict report");
            Assert(audit.ToJson() == MixinWeaver.Audit(new(original, [outer, b, a], [])).ToJson(),
                "Input order changed the conflict report");
        });
        test("Shared sites preserve dispatch order without claiming conflict", () =>
        {
            var audit = MixinWeaver.Audit(new(original, [inner, fee, a, outer], []));
            Expect(audit, AuditStatus.Ready);
            Assert(!audit.ComparedToBaseline, "Standalone audit claimed a baseline comparison");
            Assert(audit.Sites.Length == 2 && audit.Sites.All(s => !s.Conflict &&
                s.Chain.Select(x => x.Id).SequenceEqual(["Member", "Weight", "East", "Fee"])), "Incorrect chain order");
        });
        test("Unknown fields and duplicated JSON keys do not bypass the baseline schema", () =>
        {
            Invalid(snapshot.ToJson().Insert(1, "\"Host\":\"Invoices\","));
            Invalid(snapshot.ToJson().Insert(1, "\"Unexpected\":false,"));
        });
        test("Independent errors and conflicts are aggregated only by audit", () =>
        {
            string broken = Mod("Broken", Cap.Replace("Quote", "Gone") + "\n" + Pair.Replace("Require=2", "Require=3"));
            string duplicate = Mod("Twin", Pair, "Member");
            var report = MixinWeaver.Audit(new(original, [a, broken, b, outer, duplicate], []));
            var codes = report.Findings.Select(i => i.Code).ToHashSet();
            Assert(codes.SetEquals(["AM120", "AM131", "AM111", "AM134"]), report.ToJson());
            try { MixinWeaver.Weave(original, a, broken, b); }
            catch (MixinException e) when (e.Code == "AM120") { return; }
            throw new Exception("Normal weave must still fail fast");
        });
        test("Duplicate ID audit groups every colliding class and isolates compatible neighbours", () =>
        {
            var second = Mod("Second", Pair, "Member");
            var third = Mod("Third", Pair, "Member");
            var current = MixinWeaver.Audit(new(original, [outer, second, fee, third], []));
            var duplicate = current.Findings.Single(x => x.Code == "AM111");
            Assert(duplicate.Participants.Length == 3 && duplicate.Participants.All(p => p.Id == "Member" &&
                p.Role == "Mixin") && duplicate.Participants.Select(p => p.Assembly).Distinct().Count() == 3 &&
                duplicate.Resolution!.Contains("Mixin.Id"), "duplicate participants");
            Assert(current.ToJson() == MixinWeaver.Audit(new(original, [third, fee, second, outer], [])).ToJson(),
                "unstable duplicate order");
        });
        test("Only Redirect owners are listed as exclusive claims", () =>
        {
            var conflict = MixinWeaver.Audit(new(original, [outer, b, a, fee], []));
            var failures = conflict.Findings.Where(f => f.Code == "AM134").ToArray();
            Assert(failures.Length == 2 && failures.All(i => i.Offset != null && i.Participants.Length == 2 &&
                i.Participants.All(p => p.Role == "Redirect" && p.Member.Contains("::Price(")) &&
                i.Resolution!.Contains("WrapOperation")), "incorrect conflict claims");
            Assert(conflict.Sites.Where(s => s.Conflict).All(s => s.Chain.Length == 4), "compatible chain lost");
        });
        test("Plan fingerprints do not expose string constants", () =>
        {
            string mod = Mod("Message", Pair.Replace("Pair", "Message").Replace("Require=2", "Require=1"));
            var plan = MixinWeaver.Weave(original, mod).Snapshot();
            Assert(!plan.ToJson().Contains("private business text"), "Literal leaked");
            var revision = Host(Source.Replace("private business text", "other business text"));
            Expect(MixinWeaver.Audit(new(revision, [mod], []), plan), AuditStatus.Review);
        });
        test("Malformed or truncated plans fail closed", () =>
        {
            foreach (var invalid in new[] { "null", "[]", "{}", "{", snapshot.ToJson()[..100] }) Invalid(invalid);
        });
        test("Unknown schema and missing target metadata cannot downgrade validation", () =>
        {
            var json = JsonNode.Parse(snapshot.ToJson())!;
            json["SchemaVersion"] = 42;
            Invalid(json.ToJsonString());
            json["SchemaVersion"] = PlanSnapshot.CurrentSchema;
            json["Targets"] = null;
            Invalid(json.ToJsonString());
        });
        test("Duplicate or absent hook identities are rejected", () =>
        {
            var json = JsonNode.Parse(snapshot.ToJson())!;
            json["Hooks"]!.AsArray().Add(json["Hooks"]![0]!.DeepClone());
            Invalid(json.ToJsonString());
            json["Hooks"] = null;
            Invalid(json.ToJsonString());
        });
        test("Partial fingerprints and null array elements are rejected", () =>
        {
            var json = JsonNode.Parse(snapshot.ToJson())!;
            json["Targets"]![0]!["Sites"] = new JsonArray();
            Invalid(json.ToJsonString());
            json["Mods"]![0] = null;
            Invalid(json.ToJsonString());
        });
    }
}
