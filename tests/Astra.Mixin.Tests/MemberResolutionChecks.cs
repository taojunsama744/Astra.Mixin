using System.Reflection;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class MemberResolutionChecks
{
    private const string Base = """
        public class Root
        {
            protected int units = 7;
            protected readonly int rate = 3;
            private int hidden = 2;
            private protected int restricted = 9;
            internal int local = 4;
            protected internal int shared = 8;
            public int open = 5;
            protected static int step = 6;
            protected int Price(int n) => n * rate;
            protected int Price(string n) => n.Length;
            protected virtual int Kind(int value) => value + 10;
            private int Secret(int n) => n;
            internal int Discount(int n) => n + 1;
        }
        public class Middle : Root { protected int unitsHere = 12; }
        """;
    private const string Model = """
        public class Model : Middle
        {
            private int unitsHere = 2;
            private int old = 11;
            private int older = 14;
            public int reserved = 90;
            private int Reserve() => 30;
            public int Read(int n) => n;
            protected override int Kind(int value) => value + 20;
        }
        public interface ILeft { int Read(); int this[int n] { get; set; } }
        public interface IMetric : ILeft { int Total { get; } }
        public interface IRight { int Read(); }
        """;
    private const string Hook = """
        [ModifyReturnValue("Read")] private int Finish(int value) => value;
        """;
    private const string Primary = """
        [Shadow("quantity", Aliases = new[] { "units", "old" }, SearchBaseTypes = true)] private int stock;
        [Shadow(Prefix = "Base_", Aliases = new[] { "Price" }, DeclaringType = typeof(Root))]
        private int Base_Cost(int n) => throw new NotSupportedException();
        [Unique(Conflict = UniqueConflict.Rename)] private int hits = 1;
        [Unique(Conflict = UniqueConflict.Rename)] private int Next() => ++hits;
        [ModifyReturnValue("Read")] private int Add(int n) => Base_Cost(n) + stock + Next();
        """;
    private const string Secondary = """
        [Unique(Conflict = UniqueConflict.Rename)] private int hits = 10;
        [Unique(Conflict = UniqueConflict.Rename)] private int Next() => ++hits;
        [ModifyReturnValue("Read")] private int Add(int n) => n + Next();
        """;
    private const string Soft = """
        [MixinInterface(typeof(IMetric), Prefix = "Left_"), MixinInterface(typeof(IRight), Prefix = "Right_")]
        """;
    private const string Slots = """
        [Shadow("units", SearchBaseTypes = true)] private int amount;
        private int Left_Read() => amount;
        private int Left_get_Total() => amount * 10;
        private int Left_get_Item(int n) => amount + n;
        private void Left_set_Item(int n, int value) => amount = value - n;
        private int Right_Read() => -amount;
        """;

    private sealed class World
    {
        private readonly Fixture fixture;
        private readonly string dir;
        private readonly string[] roots;
        public string Host { get; }
        private int _n;

        public World(Fixture fixture, string dir, bool split = false)
        {
            this.fixture = fixture;
            this.dir = dir;
            roots = split ? [fixture.Component(dir, "OriginalBase", Base)] : [];
            Host = fixture.Component(dir, "MemberHost", (split ? "" : Base) + "\n" + Model, roots);
        }

        public string Plugin(string body, string extra = "", string? name = null, int priority = 0, string suffix = "")
        {
            name ??= "MemberPlugin" + _n++;
            return fixture.Component(dir, name, $$"""
                using System;
                using Astra.Mixin;
                [Mixin(typeof(Model), Id = "{{name}}", Priority = {{priority}})]
                {{extra}}
                public abstract class Patch {{suffix}}
                {
                    {{body}}
                }
                """, [Host, .. roots]);
        }
        public WeaveResult Apply(string body, string extra = "") => MixinWeaver.Weave(Host, Plugin(body, extra));
        public WeaveResult Mixed() => MixinWeaver.Weave(Host, Plugin(Primary, name: "First", priority: 10),
            Plugin(Secondary, name: "Second"), Plugin(Slots, Soft, "Soft"));
    }

    internal static WeaveResult ForVerification(Fixture f) => new World(f, "member-resolution-il", true).Mixed();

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

    private static PlanSnapshot Snapshot(WeaveResult image) => PlanSnapshot.Parse(image.Snapshot().ToJson());
    private static object New(MixinRuntime runtime) => Activator.CreateInstance(runtime.Host.GetType("Model")!)!;
    private static int Read(object obj, int n = 2) => (int)obj.GetType().GetMethod("Read")!.Invoke(obj, [n])!;
    private static int Once(WeaveResult result)
    {
        using var runtime = new MixinRuntime(result);
        return Read(New(runtime));
    }

    internal static void Register(Fixture f, Action<string, Action> test)
    {
        var local = new World(f, "member-resolution");
        var split = new World(f, "member-base", true);
        foreach (var (label, world) in new[] { ("one assembly", local), ("library base", split) })
        {
            test($"Shadow aliases, prefix and inherited exact overload in {label}", () =>
            {
                var image = world.Apply(Primary);
                Equal(15, Once(image));
                var plan = Snapshot(image);
                var field = plan.Members.Single(m => m.Kind == MemberKind.ShadowField);
                Equal("units", field.Name);
                Equal("Root", field.Shadow!.DeclaringType);
                Equal(world == local ? "MemberHost" : "OriginalBase", field.Shadow.DeclaringAssembly);
                Equal(2, field.Shadow.Depth);
                Equal(MemberVisibility.Protected, field.Shadow.Visibility);
                Equal(ShadowSearch.Hierarchy, field.Shadow.Search);
                var method = plan.Members.Single(m => m.Kind == MemberKind.ShadowMethod);
                Equal("Base_", method.Shadow!.Prefix);
                Equal("Cost", method.Shadow.PrimaryName);
                Equal(ShadowSearch.Exact, method.Shadow.Search);
                Equal("System.Int32 Root::Price(System.Int32)", method.TargetMethod);
                Equal(AuditStatus.Ready, plan.CompareTo(Snapshot(image)).Status);
                Equal(false, image.Dependencies.Any(d => d.Woven));
            });
            test($"Mixed dispatch retains isolated state in {label}", () =>
            {
                var image = world.Mixed();
                _ = Snapshot(image);
                using var runtime = new MixinRuntime(image);
                var obj = New(runtime);
                Equal(26, Read(obj));
                Equal(28, Read(obj));
                Equal(26, Read(New(runtime)));
                Equal(4, image.Members.Count(m => m.Unique is { MixinConflict: true }));
            });
        }

        static string Field(string filter) => $$"""
            [Shadow({{filter}})] private int value;
            [ModifyReturnValue("Read")] private int End(int n) => value;
            """;
        foreach (var (filter, value) in new[]
        {
            ("\"old\", Aliases = new[] { \"older\" }", 11),
            ("\"missing\", Aliases = new[] { \"older\", \"old\" }", 14),
            ("\"missing\", Aliases = new[] { \"old\", \"older\" }", 11),
            ("\"unitsHere\", SearchBaseTypes = true", 2),
            ("\"unitsHere\", DeclaringType = typeof(Middle)", 12),
            ("\"restricted\", SearchBaseTypes = true", 9),
            ("\"local\", SearchBaseTypes = true", 4),
            ("\"shared\", SearchBaseTypes = true", 8),
            ("\"open\", SearchBaseTypes = true", 5),
            ("\"old\", DeclaringType = typeof(Model)", 11)
        })
            test($"Shadow selection {filter}", () => Equal(value, Once(local.Apply(Field(filter)))));
        test("Protected internal and public inherited fields work across assemblies", () =>
        {
            Equal(8, Once(split.Apply(Field("\"shared\", SearchBaseTypes = true"))));
            Equal(5, Once(split.Apply(Field("\"open\", SearchBaseTypes = true"))));
        });
        test("Protected static storage in a host dependency is imported once", () =>
        {
            using var r = new MixinRuntime(split.Apply("""
                [Shadow(SearchBaseTypes = true)] private static int step;
                [ModifyReturnValue("Read")] private int Increment(int n) => ++step;
                """));
            Equal(7, Read(New(r)));
            Equal(8, Read(New(r)));
        });
        test("A virtual abstract shadow preserves callvirt dispatch to a host override", () =>
        {
            var image = split.Apply("""
                [Shadow(DeclaringType = typeof(Root))] protected abstract int Kind(int n);
                [ModifyReturnValue("Read")] private int ReadKind(int n) => Kind(n);
                """);
            Equal(22, Once(image));
            Equal(true, Snapshot(image).Members.Single(m => m.Shadow != null).Shadow!.IsVirtual);
        });
        test("A direct method prefix maps to the original, no fallback needed", () =>
            Equal(6, Once(local.Apply("""
                [Shadow(Prefix = "From_", SearchBaseTypes = true)]
                private int From_Price(int n) => throw new NotSupportedException();
                [ModifyReturnValue("Read")] private int Cost(int n) => From_Price(n);
                """))));
        test("A private base method cannot be imported", () => Reject("AM271", () => local.Apply("""
            [Shadow(SearchBaseTypes = true)] private int Secret(int n) => throw new NotSupportedException();
            """ + Hook)));
        test("An internal method across assemblies is inaccessible", () => Reject("AM271", () => split.Apply("""
            [Shadow(DeclaringType = typeof(Root))] private int Discount(int n) => throw new NotSupportedException();
            """ + Hook)));
        test("Inherited readonly targets reject writes", () => Reject("AM172", () =>
            local.Apply(Field("\"rate\", SearchBaseTypes = true").Replace("=> value", "=> ++value"))));
        foreach (var (filter, code) in new[]
        {
            ("\"units\"", "AM171"),
            ("\"hidden\", SearchBaseTypes = true", "AM271"),
            ("\"hidden\", Aliases = new[] { \"old\" }, SearchBaseTypes = true", "AM271"),
            ("\"restricted\", SearchBaseTypes = true", "AM271"),
            ("\"local\", DeclaringType = typeof(Root)", "AM271"),
            ("\"old\", DeclaringType = typeof(string)", "AM270"),
            ("\"units\", DeclaringType = typeof(Root), SearchBaseTypes = true", "AM270"),
            ("\"units\", DeclaringType = null", "AM270"),
            ("\"old\", Aliases = null", "AM270"),
            ("\"old\", Aliases = new string[] { null }", "AM270"),
            ("\"old\", Aliases = new[] { \" \" }", "AM270"),
            ("\"old\", Aliases = new[] { \"old\" }", "AM270"),
            ("\"old\", Aliases = new[] { \"alt\", \"alt\" }", "AM270"),
            ("\"old\", Prefix = \"old\"", "AM270")
        })
            test($"Block invalid Shadow {filter}", () => Reject(code, () => split.Apply(Field(filter))));
        foreach (string prefix in new[] { "Missing_", "Stub", "" })
            test($"Reject bad prefix '{prefix}'", () => Reject("AM270", () =>
                local.Apply($"[Shadow(Prefix = \"{prefix}\")] int Stub() => throw new NotSupportedException();" + Hook)));

        test("A free Unique name is retained privately for both helpers and fields", () =>
        {
            foreach (string policy in new[] { "Rename", "Error" })
            {
                var image = local.Apply(Primary.Replace("UniqueConflict.Rename", "UniqueConflict." + policy));
                using var r = new MixinRuntime(image);
                var item = New(r);
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                Equal(true, item.GetType().GetField("hits", flags)!.IsPrivate);
                Equal(true, item.GetType().GetMethod("Next", flags)!.IsPrivate);
                Equal(15, Read(item));
                Equal(16, Read(item));
                Equal(2, Snapshot(image).Members.Count(m => m.Name == m.Unique?.OriginalName));
            }
        });
        test("Unique Rename never aliases a host field or helper", () =>
        {
            var image = local.Apply(Primary.Replace("hits", "reserved").Replace("Next", "Reserve"));
            Equal(2, Snapshot(image).Members.Count(m => m.Unique is { HostConflict: true } && m.Name.Contains("Astra_")));
            using var r = new MixinRuntime(image);
            var obj = New(r);
            Equal(15, Read(obj));
            Equal(90, obj.GetType().GetField("reserved")!.GetValue(obj));
        });
        test("Rename probes deterministic suffixes if a host already owns the generated name", () =>
        {
            string plugin = local.Plugin(Primary.Replace("hits", "reserved"));
            string original = MixinWeaver.Weave(local.Host, plugin).Members.Single(m => m.Kind == MemberKind.UniqueField).Name;
            using var asm = Mono.Cecil.AssemblyDefinition.ReadAssembly(local.Host);
            var model = asm.MainModule.GetType("Model");
            model.Fields.Single(x => x.Name == "old").Name = original;
            model.Fields.Single(x => x.Name == "older").Name = original + "_1";
            using var bytes = new MemoryStream();
            asm.Write(bytes);
            var path = f.TemporaryFile("member-suffix.dll", bytes.ToArray());
            var rule = f.TemporaryFile("suffix-rule.dll", File.ReadAllBytes(plugin));
            var image = MixinWeaver.Weave(path, rule);
            var field = Snapshot(image).Members.Single(m => m.Kind == MemberKind.UniqueField);
            Equal(2, field.Unique!.Suffix);
            Equal(original + "_2", field.Name);
            Equal(15, Once(image));
        });
        test("Unique Error conflicts include every plugin and the original host", () =>
        {
            string a = local.Plugin(Primary.Replace("hits", "reserved").Replace("UniqueConflict.Rename", "UniqueConflict.Error"));
            string b = local.Plugin(Secondary.Replace("hits", "reserved"));
            Reject("AM273", () => MixinWeaver.Weave(local.Host, a, b));
            var report = MixinWeaver.Audit(new(local.Host, [b, a], []));
            Equal(AuditStatus.Blocked, report.Status);
            Equal(2, report.Findings.Count(x => x.Code == "AM273"));
            Equal(3, report.Findings.Single(x => x.Message.Contains("::reserved")).Participants.Length);
            Equal(13, Once(MixinWeaver.Weave(local.Host, b)));
        });
        test("Optional inactive handlers cannot reserve a Unique name", () =>
        {
            var enabled = local.Plugin(Primary);
            var inactive = local.Plugin(Secondary.Replace("\"Read\"", "\"Gone\", Require = 0"));
            var image = MixinWeaver.Weave(local.Host, inactive, enabled);
            Equal(2, Snapshot(image).Members.Count(m => m.Name == m.Unique?.OriginalName));
            Equal(15, Once(image));
        });
        test("Default Isolate never competes with an explicitly requested name", () =>
        {
            var image = MixinWeaver.Weave(local.Host, local.Plugin(Primary.Replace("Rename", "Error")),
                local.Plugin(Secondary.Replace("Rename", "Isolate")));
            Equal(2, Snapshot(image).Members.Count(m => m.Name == m.Unique?.OriginalName));
            Equal(26, Once(image));
        });
        test("Plugin reversal leaves soft contracts and renamed definitions byte-identical", () =>
        {
            var a = local.Plugin(Primary, priority: 10);
            var b = local.Plugin(Secondary);
            var c = local.Plugin(Slots, Soft);
            var x = MixinWeaver.Weave(local.Host, a, b, c);
            var y = MixinWeaver.Weave(local.Host, c, b, a);
            Equal(x.Host.Sha256, y.Host.Sha256);
            Equal(Snapshot(x).ToJson(), Snapshot(y).ToJson());
        });
        test("Reject an unknown Unique mode", () => Reject("AM272", () =>
            local.Apply("[Unique(Conflict = (UniqueConflict)42)] private int hits;" + Hook)));

        test("Soft interfaces keep same-signature methods separate, including inherited properties and an indexer", () =>
        {
            var image = local.Apply(Slots, Soft);
            var plan = Snapshot(image);
            Equal(3, plan.Interfaces.Length);
            Equal(0, plan.Hooks.Length);
            Equal("Left_", plan.Interfaces.Single(c => c.Contract == "ILeft").Prefix);
            Equal(5, plan.Interfaces.Sum(i => i.Slots.Length));
            Equal(AuditStatus.Ready, plan.CompareTo(Snapshot(image)).Status);
            using var runtime = new MixinRuntime(image);
            object instance = New(runtime);
            var left = runtime.Host.GetType("ILeft")!;
            var metric = runtime.Host.GetType("IMetric")!;
            var right = runtime.Host.GetType("IRight")!;
            Equal(true, metric.IsInstanceOfType(instance));
            Equal(7, left.GetMethod("Read")!.Invoke(instance, null));
            Equal(-7, right.GetMethod("Read")!.Invoke(instance, null));
            Equal(9, left.GetProperty("Item")!.GetValue(instance, [2]));
            left.GetProperty("Item")!.SetValue(instance, 25, [3]);
            Equal(220, metric.GetProperty("Total")!.GetValue(instance));
            Equal(-22, right.GetMethod("Read")!.Invoke(instance, null));
            Equal(3, Read(instance, 3));
            Equal(true, instance.GetType().GetInterfaceMap(left).TargetMethods.All(m => m.IsPrivate && m.IsFinal));
        });
        test("A regular CLR implementation can coexist with another prefixed contract", () =>
        {
            var plugin = local.Plugin("""
                public int Read() => 10;
                public int this[int n] { get => n + 1; set { } }
                private int Right_Read() => 20;
                """, "[MixinInterface, MixinInterface(typeof(IRight), Prefix = \"Right_\")]", suffix: ": ILeft");
            var image = MixinWeaver.Weave(local.Host, plugin);
            Equal(2, Snapshot(image).Interfaces.Length);
            using var r = new MixinRuntime(image);
            var obj = New(r);
            Equal(10, r.Host.GetType("ILeft")!.GetMethod("Read")!.Invoke(obj, null));
            Equal(20, r.Host.GetType("IRight")!.GetMethod("Read")!.Invoke(obj, null));
            Equal(5, r.Host.GetType("ILeft")!.GetProperty("Item")!.GetValue(obj, [4]));
        });
        test("Repeated soft providers remain exclusive across plugins", () =>
        {
            var a = local.Plugin(Slots, Soft);
            var b = local.Plugin(Slots, Soft);
            Reject("AM182", () => MixinWeaver.Weave(local.Host, a, b));
            var audit = MixinWeaver.Audit(new(local.Host, [b, a], []));
            Equal(3, audit.Findings.Count(x => x.Code == "AM182" && x.Participants.Length == 2));
        });
        foreach (var (header, code) in new[]
        {
            ("[MixinInterface(typeof(IRight))]", "AM274"),
            ("[MixinInterface(typeof(IRight), Prefix = \" \")]", "AM274"),
            ("[MixinInterface(typeof(Model), Prefix = \"E_\")]", "AM180"),
            ("[MixinInterface(typeof(IRight), Prefix = \"Missing_\")]", "AM181"),
            ("[MixinInterface(typeof(IRight), Prefix = \"X_\"), MixinInterface(typeof(IRight), Prefix = \"X_\")]", "AM274")
        })
            test($"Invalid prefixed contract {header}", () => Reject(code, () => local.Apply("private int X_Read() => 1;", header)));
        test("An indirect parent contract cannot be rebound under a different prefix", () =>
            Reject("AM274", () => local.Apply(Slots, Soft + "[MixinInterface(typeof(ILeft), Prefix = \"Other_\")]")));
        test("An interface prefixed implementation cannot be static", () =>
            Reject("AM181", () => local.Apply(Slots.Replace("private int Right_Read() => -amount", "private static int Right_Read() => 0"), Soft)));
        test("A wrong indexer signature cannot satisfy a prefixed contract", () =>
            Reject("AM181", () => local.Apply(Slots.Replace("int n, int value", "int n, long value")
                .Replace("amount = value - n", "amount = (int)value - n"), Soft)));

        test("Changing only Shadow aliases remains visible in a saved baseline", () =>
        {
            var image = local.Apply(Primary);
            var baseline = Snapshot(image);
            var saved = Snapshot(image);
            var field = saved.Members.Single(m => m.Kind == MemberKind.ShadowField);
            field.Shadow!.Aliases[1] = "alternate";
            var issue = saved.CompareTo(baseline).Findings.Single(x => x.Code == "AM176");
            Equal(true, issue.Before != issue.After && issue.After!.Contains("alternate"));
        });
        test("A changed prefix is a review even when the interface slots stay identical", () =>
        {
            var image = local.Apply(Slots, Soft);
            var plan = Snapshot(image);
            plan.Interfaces[0] = plan.Interfaces[0] with { Prefix = "New_" };
            var issue = plan.CompareTo(Snapshot(image)).Findings.Single(x => x.Code == "AM185");
            Equal(true, issue.Before != issue.After);
        });
        foreach (var alteration in new[] { "owner", "visibility", "depth", "alias", "policy", "rename", "required", "prefix" })
            test($"Saved member plan rejects fabricated {alteration}", () =>
            {
                var plan = Snapshot(local.Mixed());
                int index = Array.FindIndex(plan.Members, m => m.Kind == MemberKind.ShadowField &&
                    m.Shadow!.Aliases.Length > 0);
                int unique = Array.FindIndex(plan.Members, m => m.Unique != null);
                var row = plan.Members[index];
                var shadow = row.Shadow!;
                switch (alteration)
                {
                    case "owner": plan.Members[index] = row with { Shadow = shadow with { DeclaringAssembly = "Other" } }; break;
                    case "visibility": plan.Members[index] = row with { Shadow = shadow with { Visibility = MemberVisibility.Private } }; break;
                    case "depth": plan.Members[index] = row with { Shadow = shadow with { Depth = 0 } }; break;
                    case "alias": shadow.Aliases[0] = "missing"; break;
                    case "policy": plan.Members[unique] = plan.Members[unique] with { Unique = null }; break;
                    case "rename": plan.Members[unique] = plan.Members[unique] with { Name = "shared" }; break;
                    case "required": plan.Members[index] = row with { Shadow = null }; break;
                    case "prefix": plan.Interfaces[0] = plan.Interfaces[0] with { Prefix = " " }; break;
                }
                Reject("AM160", () => PlanSnapshot.Parse(plan.ToJson()));
            });

        test("Analyzer accepts named and prefixed shadows plus both Unique conflict policies", () =>
            f.Analyzer(null, Primary + "\n[Unique(Conflict = UniqueConflict.Error)] private int free;", true, local.Host));
        foreach (var (role, code) in new[]
        {
            ("Shadow(\"old\", Aliases = new[] { \"old\" })", "ASA024"),
            ("Shadow(Aliases = null)", "ASA024"),
            ("Shadow(Prefix = \"X_\")", "ASA024"),
            ("Shadow(SearchBaseTypes = true, DeclaringType = typeof(Root))", "ASA024"),
            ("Unique(Conflict = (UniqueConflict)42)", "ASA025")
        })
            test($"Analyzer rejects {role}", () =>
                f.Analyzer(code, $"[{role}] private int field;\n" + Hook, true, local.Host));
        string softType = $"using Astra.Mixin; [Mixin(typeof(Model))]{Soft} public class Plug {{ {Slots} }}";
        test("Analyzer accepts soft slots with a parent, properties and indexers", () =>
            f.AnalyzeSource(null, softType, local.Host));
        test("Analyzer accepts ordinary interfaces with an indexer", () =>
            f.AnalyzeSource(null, """
                using Astra.Mixin;
                [Mixin(typeof(Model)), MixinInterface] public class Plug : ILeft
                {
                    public int Read() => 0;
                    public int this[int n] { get => n; set {} }
                }
                """, local.Host));
        foreach (var change in new[] { ("Right_Read", "Wrong_Read"), ("int Right_Read", "static int Right_Read"),
            ("Prefix = \"Left_\"", "Prefix = \"\""), ("int Left_get_Total", "long Left_get_Total") })
            test($"Analyzer rejects bad prefixed interface {change}", () =>
                f.AnalyzeSource("ASA026", softType.Replace(change.Item1, change.Item2), local.Host));
    }
}
