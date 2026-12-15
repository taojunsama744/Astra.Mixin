using System.Text.Json.Nodes;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;
using static Astra.Mixin.Tests.Fixture;

namespace Astra.Mixin.Tests;

internal static class NamedSliceChecks
{
    private const string Extra = """
        public static int Count;
        public static int Cursor;
        public static int Step(int i) { Cursor = i; return i; }
        public static void Open() {}
        public static void Close() {}
        public static void Middle() {}
        public static void Begin() {}
        public static void End() {}
        public static void Play()
        {
            Step(1);
            Open(); Step(2); Step(3); Close();
            Middle(); Step(4);
            Begin(); Step(5); End();
            Step(6);
        }
        public static void Repeat()
        {
            Open(); Step(9); Step(8); Close();
            Begin(); Step(7); End();
        }
        public static void Mixed()
        {
            Open(); Step(1); Middle(); Close();
            Begin(); Step(2); Middle(); End();
        }
        private static void Bump(ref int value) => value++;
        public static int Stores()
        {
            Open();
            int first = Step(2);
            Bump(ref first);
            Close();
            int gap = Step(4);
            Bump(ref gap);
            Begin();
            int last = Step(5);
            Bump(ref last);
            End();
            return first + gap + last;
        }
        public static void Tag(string name) {}
        public static void Private() { Tag("hide this phrase"); Step(8); }
        """;

    private const string Opening = """[Slice(Id="opening", FromOwner=typeof(Model), From="Open", ToOwner=typeof(Model), To="Close")]""";
    private const string Encore = """[Slice(Id="encore", FromOwner=typeof(Model), From="Begin", ToOwner=typeof(Model), To="End")]""";
    private const string Overlap = """[Slice(Id="encore", FromOwner=typeof(Model), From="Step", FromOrdinal=2, ToOwner=typeof(Model), To="Begin")]""";
    private const string Primary = """[Inject("Play", At.Invoke, Slice="opening", Owner=typeof(Model), Member="Step", Shift=Shift.After, Require=3)]""";
    private const string Second = """[AlsoAt(At.Invoke, Slice="encore", Owner=typeof(Model), Member="Step")]""";
    private const string Body = "public static void Mark() => Model.Count = Model.Count*10 + Model.Cursor;";
    private const string Both = Opening + Encore + Primary + Second + Body;
    private const string Ranked = """
        [Inject("Play", At.Invoke, Owner=typeof(Model), Member="Step", AtOrdinal=0, Shift=Shift.After, Require=2)]
        [AlsoAt(At.Invoke, Owner=typeof(Model), Member="Step", AtOrdinal=2)]
        """ + Body;
    private const string FirstOnly = Opening + """[Inject("Play", At.Invoke, Slice="opening", Owner=typeof(Model), Member="Step", Shift=Shift.After, Require=2)]""" + Body;
    private static string Host(Fixture f) => f.Revision(Sources.Host.Replace("public static int Count;", Extra));

    private static string Mod(Fixture f, string host, string methods) =>
        f.Component("slices", "StudioChecks", $$"""
            using Astra.Mixin;
            [Mixin(typeof(Model), Id="record")]
            public static class Patch { {{methods}} }
            """, host);

    internal static WeaveResult ForVerification(Fixture f)
    {
        var host = Host(f);
        return MixinWeaver.Weave(host, Mod(f, host, Both));
    }

    private sealed class Probe(Func<InjectionPointContext, IEnumerable<int>> find) : InjectionPoint("probe.last")
    {
        public int Calls { get; private set; }
        public override IEnumerable<int> Find(InjectionPointContext context)
        {
            Calls++;
            return find(context);
        }
    }

    private static void Equal(object? expected, object? actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}.");
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MixinException e) when (e.Code == code) { return; }
        throw new Exception($"Expected {code}.");
    }

    internal static void Register(Fixture f, Action<string, Action> test)
    {
        string host = Host(f);
        WeaveResult Apply(string body, params InjectionPoint[] points) =>
            MixinWeaver.Weave(new WeaveRequest(host, [Mod(f, host, body)], []) { InjectionPoints = points });
        static PlanSnapshot Read(WeaveResult image) => PlanSnapshot.Parse(image.Snapshot().ToJson());
        static int Run(WeaveResult image, string method = "Play")
        {
            using var runtime = new MixinRuntime(image);
            Call(runtime, method);
            return (int)Call(runtime, "GetCount")!;
        }
        static string Scope(string id) => $"Slice=\"{id}\"";
        void Valid(string body) => f.Analyzer(null, body, hostPath: host);

        test("Named slices choose two disjoint spans and preserve original IL order", () =>
        {
            Valid(Both);
            var image = Apply(Both);
            var plan = Read(image);
            var hook = plan.Hooks.Single();
            var row = plan.Selections.Single();
            Equal(HookKind.Multi, hook.Point);
            Equal(null, hook.Slice);
            Equal(3, row.Candidates);
            Equal(3, row.Selected);
            Equal("encore,opening", string.Join(",", row.Slices.Select(s => s.Id)));
            Equal(2, row.Slices[1].CandidateOffsets.Length);
            Equal(hook.Offsets[2], row.Slices[0].CandidateOffsets.Single());
            Equal(true, row.Slices[1].Range!.EndOffset < row.Slices[0].Range!.StartOffset);
            Equal(235, Run(image));
            Equal(AuditStatus.Ready, plan.CompareTo(Read(image)).Status);
        });
        test("Reordering slice declarations leaves selection and dispatch unchanged", () =>
        {
            var normal = Apply(Both);
            var reordered = Apply(Encore + Opening + Primary + Second + Body);
            Equal(Read(normal).Selections.Single().SliceSha256, Read(reordered).Selections.Single().SliceSha256);
            Equal(235, Run(reordered));
        });
        test("Each selector runs only inside its own span", () =>
        {
            var code = Both.Replace("\"Play\"", "\"Mixed\"").Replace("Require=3", "Require=2")
                .Replace(Second, Second.Replace("Step", "Middle"));
            var image = Apply(code);
            Equal(12, Run(image, "Mixed"));
            Equal(true, Read(image).Selections.Single().Slices.All(s => s.CandidateOffsets.Length == 1));
        });
        test("Overlapping slices count the same site once and execute it once", () =>
        {
            var image = Apply(Both.Replace(Encore, Overlap));
            var s = Read(image).Selections.Single();
            Equal(4, s.Slices.Sum(b => b.CandidateOffsets.Length));
            Equal(3, s.Candidates);
            Equal(234, Run(image));
        });
        test("Count checks apply to the union before a single global Ordinal", () =>
        {
            var image = Apply(Both.Replace("Require=3", "Require=3, Ordinal=1, Expect=4"));
            var row = Read(image).Selections.Single();
            Equal(true, row.ExpectationMissed);
            Equal(3, row.Candidates);
            Equal(1, row.Selected);
            Equal(3, Run(image));
        });
        test("Global ordinal follows IL, not alphabetic slice order", () =>
            Equal(5, Run(Apply(Both.Replace("Require=3", "Require=3, Ordinal=2")))));
        test("Each AtOrdinal counts its own original matches even when the first selector matched", () =>
        {
            Valid(Ranked);
            var image = Apply(Ranked);
            var row = Read(image).Selections.Single();
            Equal(2, row.Candidates);
            Equal(-1, row.Ordinal);
            Equal(true, row.PointSpec!.Contains("AtOrdinal=2"));
            Equal(13, Run(image));
            Equal(13, Run(Apply(Ranked.Replace("AtOrdinal=2", "AtOrdinal=0").Replace("AtOrdinal=0, Shift", "AtOrdinal=2, Shift"))));
        });
        test("Per-selector ranking precedes overlap deduplication and global Ordinal", () =>
        {
            var same = Ranked.Replace("AtOrdinal=2", "AtOrdinal=0").Replace("Require=2", "Require=1");
            Equal(1, Run(Apply(same)));
            var image = Apply(Ranked.Replace("Require=2", "Require=2, Ordinal=1"));
            Equal(3, Run(image));
            Equal(2, Read(image).Selections.Single().Candidates);
        });
        test("Ranks reset for every target and slice before custom points inspect candidates", () =>
        {
            string code = Both.Replace("Require=3", "Require=2, AtOrdinal=1, Point=\"probe.last\"")
                .Replace(Second, Second.Replace("At.Invoke", "At.Invoke, AtOrdinal=0"));
            var point = new Probe(c => { Equal(2, c.Candidates.Count); return c.Candidates.Select(i => i.Offset); });
            var image = Apply("[AlsoTarget(\"Repeat\")]" + code, point);
            Equal(2, point.Calls);
            Equal(35, Run(image));
            Equal(87, Run(image, "Repeat"));
            Equal(true, Read(image).Selections.All(s => s.Slices.All(b =>
                b.CandidateOffsets.Length == 1 && b.Selector.Contains("AtOrdinal="))));
        });
        test("An out-of-range AtOrdinal contributes no hit without falling back to all sites", () =>
        {
            var code = Ranked.Replace("AtOrdinal=2", "AtOrdinal=99");
            Reject("AM131", () => Apply(code));
            Equal(1, Run(Apply(code.Replace("Require=2", "Require=1"))));
            var miss = Apply(code.Replace("Require=2", "Require=0").Replace("AtOrdinal=0", "AtOrdinal=97"));
            Equal(0, Read(miss).Selections.Single().Selected);
            Equal(0, Run(miss));
        });
        test("Single local rank is audited even if one candidate remains", () =>
        {
            var code = FirstOnly.Replace("Require=2", "AtOrdinal=1");
            var image = Apply(code);
            Equal(3, Run(image));
            var plan = Read(image);
            Equal(1, plan.Selections.Single().Candidates);
            var changed = Read(Apply(code.Replace("AtOrdinal=1", "AtOrdinal=0")));
            Equal(true, changed.CompareTo(plan).Findings.Any(f => f.Code == "AM198"));
        });
        test("InvokeAssign ranks calls before advancing to their stores", () =>
        {
            var code = Ranked.Replace("Play", "Stores").Replace("At.Invoke", "At.InvokeAssign");
            var image = Apply(code);
            Equal(25, Run(image, "Stores"));
            Equal(2, Read(image).Hooks.Single().Assignments.Length);
        });
        foreach (var (reason, broken) in new[] { ("primary", Ranked.Replace("AtOrdinal=0", "AtOrdinal=-2")),
            ("additional", Ranked.Replace("AtOrdinal=2", "AtOrdinal=-3")),
            ("return", "[Inject(\"Play\", At.Return, AtOrdinal=0)] public static void Bad(CallbackInfo ci) {}") })
            test("Invalid AtOrdinal rejected in compiler and planner: " + reason, () =>
            {
                f.Analyzer("ASA005", broken, hostPath: host);
                Reject("AM260", () => Apply(broken));
            });
        test("Three ranges keep distinct selectors in order despite interleaved declarations", () =>
        {
            var code = """
                [Slice(Id="middle", FromOwner=typeof(Model), From="Middle", ToOwner=typeof(Model), To="Begin")]
                [AlsoAt(At.Invoke, Owner=typeof(Model), Member="Step", Slice="middle")]
                """ + Both.Replace("Require=3", "Require=4");
            Valid(code);
            var result = Apply(code);
            Equal(3, Read(result).Selections[0].Slices.Length);
            Equal(2345, Run(result));
        });
        test("Boundaries are inclusive even when they identify one instruction", () =>
        {
            var code = """
                [Slice(Id="solo", FromOwner=typeof(Model), From="Step", FromOrdinal=4,
                    ToOwner=typeof(Model), To="Step", ToOrdinal=4)]
                [Inject("Play", At.Invoke, Slice="solo", Owner=typeof(Model), Member="Step", Shift=Shift.After)]
                """ + Body;
            var result = Apply(code);
            var range = Read(result).Hooks.Single().Slice!;
            Equal(range.StartOffset, range.EndOffset);
            Equal(5, Run(result));
        });
        test("A shared slice permits repeated identical predicates", () =>
        {
            var code = FirstOnly.Replace(Body, Second.Replace("encore", "opening") + Body);
            var image = Apply(code);
            Equal(23, Run(image));
            var plan = Read(image);
            Equal(plan.Selections[0].Slices[0].Range, plan.Hooks.Single().Slice);
        });
        test("Multiple targets each resolve their own ranges and group count", () =>
        {
            var image = Apply("[AlsoTarget(\"Repeat\"), Group(\"takes\",Min=2,Max=2)]" + Both);
            var plan = Read(image);
            Equal(2, plan.Groups.Single().Matched);
            Equal(2, plan.Selections.Length);
            Equal(false, plan.Selections[0].SliceSha256 == plan.Selections[1].SliceSha256);
            Equal(235, Run(image));
            Equal(987, Run(image, "Repeat"));
        });
        test("Unqualified alternative uses the explicit default, independently of the primary", () =>
        {
            var code = Both.Replace("Id=\"encore\", ", "").Replace("Slice=\"encore\", ", "");
            Valid(code);
            var image = Apply(code);
            Equal(235, Run(image));
            Equal("", Read(image).Selections[0].Slices[0].Id);
        });
        test("Unqualified selector without a default sees the whole method", () =>
        {
            var code = Both.Replace(Encore, "").Replace("Slice=\"encore\", ", "").Replace("Require=3", "Require=6");
            var image = Apply(code);
            Equal(123456, Run(image));
            var full = Read(image).Selections[0].Slices.Single(s => s.Id == "");
            Equal(null, full.From);
            Equal(null, full.To);
            Equal(0, full.Range!.StartOffset);
        });
        test("Explicit empty default and named range coexist", () =>
            Equal(235, Run(Apply(Both.Replace("\"opening\"", "\"\"")))));
        test("Case-sensitive IDs distinguish otherwise identical names", () =>
            Equal(235, Run(Apply(Both.Replace("encore", "Opening")))));
        test("Unicode slice labels round-trip and dispatch correctly", () =>
            Equal(235, Run(Apply(Both.Replace("encore", "返场 🎶")))));
        test("Optional absent target records declared slices without resolved offsets", () =>
        {
            var image = Apply(Both.Replace("\"Play\"", "\"Absent\"").Replace("Require=3", "Require=0,Allow=3"));
            var row = Read(image).Selections.Single();
            Equal(null, row.Target);
            Equal(2, row.Slices.Length);
            Equal(true, row.Slices.All(s => s.Range == null && s.CandidateOffsets.Length == 0));
        });
        test("Optional zero hits preserve the actual resolved scope", () =>
        {
            var image = Apply(FirstOnly.Replace("Step", "Begin").Replace("Require=2", "Require=0"));
            var row = Read(image).Selections.Single();
            Equal(0, row.Candidates);
            Equal(true, row.Slices[0].Range != null);
        });
        test("Tail uses last return inside a named range", () =>
        {
            string code = """
                [Slice(Id="early", ToKind=At.Constant, ToConstant=42, ToShift=Shift.Before)]
                [Inject("Many", At.Tail, Slice="early")]
                public static void Adjust(CallbackInfo<int> result) => result.ReturnValue+=20;
                """;
            Valid(code);
            var image = Apply(code);
            Equal(1, Read(image).Selections[0].Slices[0].CandidateOffsets.Length);
            using var r = new MixinRuntime(image);
            Equal(-1, Call(r, "Many", -1));
            Equal(23, Call(r, "Many", 0));
            Equal(42, Call(r, "Many", 1));
        });
        test("Return selects ordinal within a named scope", () =>
        {
            var image = Apply("""
                [Slice(Id="early", ToKind=At.Constant, ToConstant=42)]
                [Inject("Many", At.Return, Slice="early", Ordinal=0, Require=2)]
                public static void Adjust(CallbackInfo<int> result) => result.ReturnValue+=20;
                """);
            Equal(2, Read(image).Selections[0].Candidates);
            using var r = new MixinRuntime(image);
            Equal(19, Call(r, "Many", -1));
            Equal(3, Call(r, "Many", 0));
        });
        test("ModifyArg supports a named scope and an ordinal", () =>
        {
            var image = Apply(Opening + """
                [ModifyArg("Play", typeof(Model), "Step", 0, Slice="opening", Require=2, Ordinal=1)]
                public static int Edit(int n) { Model.Count=n; return n; }
                """);
            Equal(3, Run(image));
            Equal("opening", Read(image).Selections[0].Slices.Single().Id);
        });
        test("Named boundaries keep literal operands redacted", () =>
        {
            var image = Apply("""
                [Slice(Id="label", FromKind=At.Constant, FromConstant="hide this phrase")]
                [ModifyConstant("Private", 8, Slice="label")]
                public static int Edit(int n) { Model.Count=n; return n; }
                """);
            Equal(8, Run(image, "Private"));
            Equal(false, Read(image).ToJson().Contains("hide this phrase"));
        });

        test("One custom point sees the ordered union with no gap instructions", () =>
        {
            var probe = new Probe(ctx =>
            {
                Equal(2, ctx.Slices.Count);
                Equal(3, ctx.Candidates.Count);
                Equal(false, ctx.Instructions.Any(i => i.Member == "Middle"));
                Equal(true, ctx.Instructions.All(i => ctx.Slices.Any(s => s.StartOffset <= i.Offset && i.Offset <= s.EndOffset)));
                Equal(ctx.Instructions.Count, ctx.Instructions.Select(i => i.Offset).Distinct().Count());
                Equal(true, ctx.Instructions.Select(i => i.Offset).SequenceEqual(ctx.Instructions.Select(i => i.Offset).Order()));
                return [ctx.Candidates[^1].Offset, ctx.Candidates[0].Offset];
            });
            var image = Apply(Both.Replace("Require=3", "Require=2, Point=\"probe.last\""), probe);
            Equal(1, probe.Calls);
            Equal(25, Run(image));
            Equal(true, Read(image).Selections.Single().Slices.All(s => s.CandidateOffsets.Length == 1));
        });
        test("Custom point cannot select a gap outside the candidate union", () =>
            Reject("AM253", () => Apply(Both.Replace("Require=3", "Require=1, Point=\"probe.last\""),
                new Probe(c => [c.Slices.Single(s => s.Id == "opening").EndOffset + 1]))));
        test("Filters run after overlapping scopes deduplicate", () =>
        {
            var image = Apply(Both.Replace(Encore, Overlap).Replace("Require=3", "Require=1, Point=\"probe.last\""),
                new Probe(c =>
                {
                    Equal(3, c.Candidates.Count);
                    return [c.Candidates[1].Offset];
                }));
            Equal(3, Run(image));
            Equal(2, Read(image).Selections.Single().Slices.Sum(s => s.CandidateOffsets.Length));
        });
        string stores = Both.Replace("\"Play\"", "\"Stores\"").Replace("At.Invoke", "At.InvokeAssign")
            .Replace("Require=3", "Require=2");
        test("InvokeAssign keeps original call offsets separate from store offsets", () =>
        {
            var image = Apply(stores);
            var plan = Read(image);
            var hook = plan.Hooks.Single();
            var calls = plan.Selections.Single().Slices.SelectMany(s => s.CandidateOffsets).Order();
            Equal(true, calls.SequenceEqual(hook.Assignments.Select(a => a.CallOffset)));
            Equal(true, hook.Assignments.All(a => a.LocalIndex.HasValue));
            Equal(25, Run(image, "Stores"));
        });
        string clipped = Opening.Replace("To=\"Close\"", "To=\"Step\", ToOrdinal=0");
        string wider = Opening.Replace("opening", "encore").Replace("To=\"Close\"", "To=\"Begin\"");
        test("A wider second range cannot conceal an escaped store", () =>
            Reject("AM261", () => Apply(stores.Replace(Opening, clipped).Replace(Encore, wider))));
        test("A non-contributing overlapping range cannot reject another selector's store", () =>
        {
            var image = Apply(stores.Replace(Opening, clipped).Replace(Encore, wider)
                .Replace("Slice=\"opening\", Owner=typeof(Model), Member=\"Step\"",
                    "Slice=\"opening\", Owner=typeof(Model), Member=\"Zero\""));
            Equal(2, Read(image).Hooks.Single().Assignments.Length);
            Equal(24, Run(image, "Stores"));
        });
        test("Upgrading only a boundary ordinal triggers review without moving offsets", () =>
        {
            var old = Read(Apply(Both));
            var revised = Read(Apply(Both.Replace("From=\"Open\"", "From=\"Open\", FromOrdinal=0")));
            Equal(true, old.Hooks.Single().Offsets.SequenceEqual(revised.Hooks.Single().Offsets));
            var audit = revised.CompareTo(old);
            Equal(AuditStatus.Review, audit.Status);
            Equal(true, audit.Findings.Any(f => f.Code == "AM303" && f.After!.Contains("opening")));
        });
        test("A scope-only rename requests review", () =>
        {
            var old = Read(Apply(Both));
            var revised = Read(Apply(Both.Replace("opening", "start")));
            Equal(true, revised.CompareTo(old).Findings.Any(f => f.Code == "AM303"));
        });
        test("Identical inferred bounds and slices round-trip with no audit drift", () =>
        {
            var image = Apply(Both);
            Equal(0, Read(image).CompareTo(Read(image)).Findings.Length);
        });

        void Invalid(string name, string code, string body, string? analyzer = null)
        {
            test(name, () => Reject(code, () => Apply(body)));
            if (analyzer != null) test("Analyzer: " + name, () => f.Analyzer(analyzer, body, hostPath: host));
        }
        Invalid("Duplicate named slice", "AM300", Opening + Both, "ASA029");
        Invalid("Duplicate unnamed slice", "AM300", (Opening + Both).Replace("Id=\"opening\", ", "")
            .Replace("Slice=\"opening\", ", ""), "ASA029");
        Invalid("Whitespace slice identifier", "AM300", Both.Replace("opening", " "), "ASA029");
        Invalid("Padded selector reference", "AM300", Both.Replace(Scope("opening"), Scope("opening ")), "ASA029");
        Invalid("Null slice identifier", "AM300", Both.Replace("Id=\"opening\"", "Id=null"), "ASA029");
        Invalid("Null selector reference", "AM300", Both.Replace(Scope("opening"), "Slice=null"), "ASA029");
        Invalid("Unknown primary slice", "AM301", Both.Replace(Scope("opening"), Scope("early")), "ASA029");
        Invalid("Unknown alternative slice", "AM301", Both.Replace(Encore, ""), "ASA029");
        Invalid("Unknown slice without any declaration", "AM301", FirstOnly.Replace(Opening, ""), "ASA029");
        Invalid("Unused named slice", "AM302", Encore + FirstOnly, "ASA029");
        Invalid("Unused default slice", "AM302", Encore.Replace("Id=\"encore\", ", "") + FirstOnly, "ASA029");
        Invalid("Unused slice on absent method", "AM302", (Encore + FirstOnly).Replace("\"Play\"", "\"Gone\"")
            .Replace("Require=2", "Require=0"), "ASA029");
        Invalid("Absent target still validates references", "AM301", FirstOnly.Replace(Opening, "")
            .Replace("\"Play\"", "\"Gone\"").Replace("Require=2", "Require=0"), "ASA029");
        Invalid("Missing boundary for named range", "AM137", Both.Replace(Opening, "[Slice(Id=\"opening\")]"), "ASA029");
        Invalid("Reversed range", "AM137", Both.Replace("From=\"Open\"", "From=\"End\""));
        Invalid("Ambiguous bound", "AM137", Both.Replace("From=\"Open\"", "From=\"Step\""));
        Invalid("Out of range boundary ordinal", "AM137", Both.Replace("From=\"Open\"", "From=\"Open\", FromOrdinal=3"));
        Invalid("Negative boundary ordinal", "AM137", Both.Replace("From=\"Open\"", "From=\"Open\", FromOrdinal=-2"), "ASA005");
        Invalid("Missing boundary owner", "AM137", Both.Replace("FromOwner=typeof(Model), ", ""), "ASA005");
        Invalid("Require zero cannot hide a reversed range", "AM137", Both.Replace("From=\"Open\"", "From=\"End\"")
            .Replace("Require=3", "Require=0,Allow=3"));
        Invalid("Head cannot be sliced", "AM137", Opening + """[Inject("Play",At.Head,Slice="opening")] public static void H(CallbackInfo i){}""", "ASA005");
        Invalid("Overlapping ranges do not inflate Require", "AM131", Both.Replace(Encore, Overlap).Replace("Require=3", "Require=4"));
        Invalid("Allow limits union, not each separate range", "AM131", Both.Replace("Require=3", "Require=1, Allow=2"));
        Invalid("Global ordinal past the union", "AM131", Both.Replace("Require=3", "Require=0,Allow=5,Ordinal=3"));

        void Tamper(string description, Action<JsonObject> edit) =>
            test("Snapshot rejects " + description, () =>
            {
                var data = JsonNode.Parse(Apply(Both).Snapshot().ToJson())!.AsObject();
                edit(data);
                Reject("AM160", () => PlanSnapshot.Parse(data.ToJsonString()));
            });
        static JsonNode Selection(JsonObject data) => data["Selections"]![0]!;
        static JsonNode Entry(JsonObject data) => Selection(data)["Slices"]![0]!;
        Tamper("missing slice data", d => Selection(d).AsObject().Remove("Slices"));
        Tamper("removed scope", d => Selection(d)["Slices"]!.AsArray().RemoveAt(1));
        Tamper("unresolved range on a bound selector", d => Entry(d)["Range"] = null);
        Tamper("missing candidate offsets", d => Entry(d)["CandidateOffsets"] = null);
        Tamper("negative candidate offset", d => Entry(d)["CandidateOffsets"]![0] = -1);
        Tamper("edited boundary", d => Entry(d)["To"] = "changed");
        Tamper("changed slice label", d => Entry(d)["Id"] = "another");
        Tamper("invalid hash", d => Selection(d)["SliceSha256"] = "xyz");
        Tamper("enclosing range fabricated across a gap", d => d["Hooks"]![0]!["Slice"] = new JsonObject
        { ["StartOffset"] = 0, ["EndOffset"] = 999 });
        Tamper("missing slice digest", d => Selection(d).AsObject().Remove("SliceSha256"));
    }
}
