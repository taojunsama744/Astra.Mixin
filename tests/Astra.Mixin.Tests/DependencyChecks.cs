using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using Astra.Mixin.Runtime;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class DependencyChecks
{
    private const string Rates = """
        [assembly: System.Reflection.AssemblyVersion("2.0.0.0")]
        public static class Rates { public static int Read() => 5; public static int Fee() => 2; }
        """;
    private const string Business = "public static class Cart { public static int Sum(int n) => n * Rates.Read(); }";
    private const string App = "public static class Model { public static int Compute(int n) => Cart.Sum(n); }";
    private const string Mod = """
        using Astra.Mixin;
        [Mixin(typeof(Cart), Id = "cart")]
        public static class CartPatch {
            [ModifyReturnValue("Sum")] public static int Discount(int result) => Extras.Apply(result);
        }
        """;
    private const string Second = """
        using Astra.Mixin;
        [Mixin(typeof(Model), Id = "shipping")]
        public static class Shipping {
            [Inject("Compute", At.Return)] public static void Add(CallbackInfo<int> ci) => ci.ReturnValue += 2;
        }
        """;

    private static void Check(bool ok, string error)
    {
        if (!ok) throw new Exception(error);
    }

    private static void Reject(string code, string text, WeaveRequest request)
    {
        try { MixinWeaver.Weave(request); }
        catch (MixinException e) when (e.Code == code && e.Message.Contains(text, StringComparison.Ordinal)) { return; }
        throw new Exception($"Expected {code} containing {text}");
    }

    private static void Execute(WeaveResult plan, int expected)
    {
        using var runtime = new MixinRuntime(plan);
        var result = Fixture.Call(runtime, "Compute", 4);
        Check(Equals(result, expected), $"Expected {expected}, got {result}");
    }

    public static void Register(Fixture f, Action<string, Action> test)
    {
        // A method's type arguments need not appear in either its parameters or its result.
        // This is the shape of OpenRA.ActorInfo.HasTraitInfo<T>() in the Windows release.
        const string traits = """
            public static class Traits {
                public static bool Has<T>() => typeof(T) == typeof(int);
                public static int Count<T>(int n) => n + 1;
            }
            """;
        var api = f.Component("arity-dev", "TraitAPI", traits);
        var consumer = f.Component("arity-game", "TraitUser", """
            public static class Model {
                public static int Compute(int n) => Traits.Has<int>() ? Traits.Count<string>(n) : -1;
            }
            """, api);
        WeaveRequest WithTraits(string library) => new(consumer, [], [Path.GetDirectoryName(library)!]);
        test("Cross-assembly generic calls with concrete signatures bind by arity", () =>
            Execute(MixinWeaver.Weave(WithTraits(api)), 5));
        test("Generic and ordinary overloads with the same inputs stay distinct", () =>
        {
            var both = f.Component("arity-both", "TraitAPI", traits.Replace("public static int Count<T>",
                "public static int Count(int n) => -1; public static int Count<T>"));
            Execute(MixinWeaver.Weave(WithTraits(both)), 5);
        });
        test("A nongeneric replacement cannot satisfy a generic member reference", () =>
        {
            var removed = f.Component("arity-removed", "TraitAPI", traits.Replace("Count<T>", "Count"));
            Reject("AM140", "Count", WithTraits(removed));
        });
        test("A different generic arity cannot satisfy a reference with no generic operands", () =>
        {
            var extra = f.Component("arity-extra", "TraitAPI", traits.Replace("Has<T>", "Has<T,U>"));
            Reject("AM140", "Has", WithTraits(extra));
        });
        test("A generic method with a concrete signature still requires caller access", () =>
        {
            var hidden = f.Component("arity-hidden", "TraitAPI", traits.Replace("public static bool Has", "private static bool Has"));
            Reject("AM141", "Has", WithTraits(hidden));
        });
        test("Shared folders retain both component manifests and the flat DLL fallback", () =>
        {
            const string folder = "resolvers/mods";
            string host = f.Component("resolvers/app", "ResolverHost",
                "public static class Model { public static int Compute(int n) => n; }");
            string Mod(string id) => f.Component(folder, id, $$"""
                using Astra.Mixin;
                [Mixin(typeof(Model), Id="{{id}}")] public static class Rules {
                    [ModifyReturnValue("Compute")] public static int Add(int n) => n + 1;
                }
                """, host);
            string WithManifest(string id, string helper)
            {
                var modPath = Mod(id);
                var rid = RuntimeInformation.RuntimeIdentifier;
                var relative = $"runtimes/{rid}/lib/net11.0";
                f.Component($"{folder}/{relative}", helper, "public class Extra {}");
                // Each assembly is resolvable only via its own RID-specific asset.
                const string target = ".NETCoreApp,Version=v11.0";
                var key = helper + "/1.0.0";
                var assets = new Dictionary<string, object>
                {
                    [$"{relative}/{helper}.dll"] = new { rid, assetType = "runtime" }
                };
                var entries = new Dictionary<string, object> { [key] = new { runtimeTargets = assets } };
                var manifest = new
                {
                    runtimeTarget = new { name = target, signature = "" },
                    targets = new Dictionary<string, object> { [target] = entries },
                    libraries = new Dictionary<string, object>
                    {
                        [key] = new { type = "project", serviceable = false, sha512 = "" }
                    }
                };
                File.WriteAllText(Path.ChangeExtension(modPath, ".deps.json"), JsonSerializer.Serialize(manifest));
                return modPath;
            }
            f.Component(folder, "LooseExtra", "public class Extra {}");
            using var runtime = MixinRuntime.Load(host, Mod("FlatA"), WithManifest("ManifestA", "ExtraA"),
                WithManifest("ManifestB", "ExtraB"), Mod("FlatB"));
            var context = AssemblyLoadContext.GetLoadContext(runtime.Host)!;
            foreach (var name in new[] { "ExtraA", "ExtraB", "LooseExtra" })
            {
                var extra = context.LoadFromAssemblyName(new AssemblyName(name));
                Check(extra.GetType("Extra") != null && AssemblyLoadContext.GetLoadContext(extra) == context,
                    $"Incorrect dynamic resolution for {name}");
            }
            Check(Equals(Fixture.Call(runtime, "Compute", 4), 8), "Resolver test hooks missing");
        });
        string rates = f.Component("separate rates", "Rates", Rates);
        string cart = f.Component("应用 A", "Cart", Business, rates);
        string app = f.Component("应用 A", "App", App, cart);
        string extras = f.Component("rules", "Extras", "public static class Extras { public static int Apply(int n) => n / 2; }");
        string mod = f.Component("折扣 B", "Discount", Mod, cart, extras);
        string shipping = f.Component("delivery", "Shipping", Second, app);
        static string Dir(string path) => Path.GetDirectoryName(path)!;
        var request = new WeaveRequest(app, [mod], [Dir(rates), Dir(extras)]);
        var both = request with { ModPaths = [shipping, mod] };

        test("Only the transitive managed closure is planned without mods", () =>
        {
            File.WriteAllText(Path.Combine(Dir(app), "Unrelated.dll"), "not an assembly");
            var result = MixinWeaver.Weave(request with { ModPaths = [] });
            Check(result.Dependencies.Select(x => x.Image.Name).SequenceEqual(["Cart", "Rates"]), "extra DLL");
            Check(result.Dependencies.All(d => !d.Woven && d.IsHostLibrary && d.Image.Sha256 == d.OriginalSha256),
                "unchanged modules were rewritten");
            Execute(result, 20);
        });
        test("A library-only target leaves the entry bytes intact", () =>
        {
            var result = MixinWeaver.Weave(request);
            Check(result.Host.Bytes.Span.SequenceEqual(File.ReadAllBytes(app)), "host changed");
            Check(result.Dependencies.Count == 3 && result.Dependencies.Single(d => d.Woven).Image.Name == "Cart",
                "wrong library modified");
            Check(result.Dependencies.Single(d => !d.IsHostLibrary).Image.Name == "Extras", "wrong helper");
            Check(result.Hooks.Single().TargetAssembly == "Cart", "wrong target identity");
            Execute(result, 10);
        });
        test("Mixed host and library transforms are deterministic across mod and library order", () =>
        {
            var a = MixinWeaver.Weave(both);
            var b = MixinWeaver.Weave(both with
            {
                ModPaths = [mod, shipping], LibraryDirectories = both.LibraryDirectories.Reverse().ToArray()
            });
            Check(a.Host.Sha256 == b.Host.Sha256 &&
                  a.Dependencies.Select(x => x.Image.Sha256).SequenceEqual(b.Dependencies.Select(x => x.Image.Sha256)),
                "input ordering changed output");
            Check(a.Hooks.Select(h => h.TargetAssembly).SequenceEqual(["App", "Cart"]), "wrong order");
            Execute(a, 12);
            Execute(b, 12);
        });
        test("Missing transitive host library reports the requested name", () =>
            Reject("AM150", "Rates", request with { LibraryDirectories = [Dir(extras)] }));
        test("Missing plugin helper reports the owner", () =>
            Reject("AM150", "Discount", request with { LibraryDirectories = [Dir(rates)] }));
        test("Unknown library directory fails during planning", () =>
            Reject("AM150", "missing-dir", request with { LibraryDirectories = [Path.Combine(Dir(app), "missing-dir")] }));
        test("A private plugin copy cannot supply a missing host library", () =>
        {
            var isolated = f.Component("missing", "App", App, cart);
            var copy = f.Component("reference-copy", "Discount", Mod, cart, extras);
            File.Copy(cart, Path.Combine(Dir(copy), "Cart.dll"));
            Reject("AM150", "Cart", request with { HostPath = isolated, ModPaths = [copy] });
        });
        test("A plugin-only helper is not a valid target", () =>
        {
            var bad = f.Component("target-helper", "Wrong", Mod.Replace("typeof(Cart)", "typeof(Extras)")
                .Replace("\"Sum\"", "\"Apply\""), extras);
            Reject("AM112", "Extras", request with { ModPaths = [bad] });
        });
        test("Identical copies of a dependency yield one snapshot", () =>
        {
            var path = Path.Combine(Dir(shipping), "Rates.dll");
            File.Copy(rates, path);
            var result = MixinWeaver.Weave(request with { LibraryDirectories = [Dir(extras), Dir(rates), Dir(path)] });
            Check(result.Dependencies.Count(d => d.Image.Name == "Rates") == 1, "duplicate dependency");
            Execute(result, 10);
        });
        test("Same name and version but different bytes are rejected", () =>
        {
            var conflict = f.Component("ambiguous", "Rates", Rates.Replace("=> 5", "=> 8"));
            Reject("AM152", "Rates", request with { LibraryDirectories = [Dir(extras), Dir(rates), Dir(conflict)] });
        });
        test("Two plugin folders with different helper builds are rejected", () =>
        {
            var other = f.Component("other-rules", "Extras", "public static class Extras { public static int Apply(int n) => n; }");
            var extraMod = f.Component("other-rules", "ShippingTwo", Second.Replace("+= 2", "+= Extras.Apply(2)"), app, other);
            Reject("AM152", "Extras", request with { ModPaths = [mod, extraMod] });
        });
        test("Older dependency version fails before execution", () =>
        {
            string old = f.Component("downgrade", "Rates", Rates.Replace("2.0.0.0", "1.0.0.0"));
            Reject("AM151", "1.0.0.0", request with { LibraryDirectories = [Dir(old), Dir(extras)] });
        });
        test("Upgraded dependency with unchanged API is used", () =>
        {
            string newer = f.Component("upgrade", "Rates", Rates.Replace("2.0.0.0", "3.0.0.0").Replace("=> 5", "=> 8"));
            Execute(MixinWeaver.Weave(request with { LibraryDirectories = [Dir(newer), Dir(extras)] }), 16);
        });
        test("Metadata name must match requested dependency", () =>
        {
            string bad = f.Component("wrong-name", "WrongName", Rates);
            File.Copy(bad, Path.Combine(Dir(bad), "Rates.dll"));
            Reject("AM153", "WrongName", request with { LibraryDirectories = [Dir(bad), Dir(extras)] });
        });
        test("Host library losing a transitive method is detected", () =>
        {
            string broken = f.Component("broken", "Rates", Rates.Replace("Read()", "Other()"));
            Reject("AM140", "Read", request with { LibraryDirectories = [Dir(broken), Dir(extras)] });
        });
        test("Helper method used by the plugin must still exist", () =>
        {
            string helper = f.Component("renamed", "Extras", "public static class Extras { }");
            Reject("AM140", "cart / Discount / System.Int32 CartPatch::Discount(System.Int32) IL_",
                request with { LibraryDirectories = [Dir(rates), Dir(helper)] });
        });
        test("Follow calls into a plugin helper that uses a changed host API", () =>
        {
            string helper = f.Component("external", "Extras",
                "public static class Extras { public static int Apply(int n) => n + Rates.Fee(); }", rates);
            string gone = f.Component("missing-fee", "Rates", Rates.Replace("Fee()", "Other()"));
            Reject("AM140", "Fee", request with { LibraryDirectories = [Dir(gone), Dir(helper)] });
        });
        test("Previously woven library cannot be silently woven twice", () =>
        {
            var first = MixinWeaver.Weave(request);
            var fresh = f.Component("second", "App", App, cart);
            File.WriteAllBytes(Path.Combine(Dir(fresh), "Cart.dll"), first.Dependencies.Single(d => d.Woven).Image.Bytes.Span);
            Reject("AM105", "Cart", request with { HostPath = fresh });
        });
        test("Changing a host library field from static to instance invalidates its consumer", () =>
        {
            var old = f.Component("field-v1", "Amounts", "public class Rate { public static int Value = 3; }");
            var host = f.Component("field-app", "Consumer", "public class Calc { public int Get() => Rate.Value; }", old);
            var next = f.Component("field-v2", "Amounts", "public class Rate { public int Value = 3; }");
            Reject("AM140", "Rate::Value", new(host, [], [Dir(next)]));
        });
        test("A host library that reduces member visibility fails preflight", () =>
        {
            string hidden = f.Component("hidden", "Rates", Rates.Replace("public static int Read", "internal static int Read"));
            Reject("AM141", "Read", request with { LibraryDirectories = [Dir(hidden), Dir(extras)] });
        });
        test("Cyclic references terminate and reuse the original entry assembly", () =>
        {
            string stub = f.Component("ref-cycle", "Link", "public static class Link { public static int Forward(int n) => 0; }");
            string host = f.Component("cycle", "Circular", """
                public static class Model {
                    public static int Compute(int n) => Link.Forward(n);
                    public static int Finish(int n) => n + 1;
                }
                """, stub);
            f.Component("cycle", "Link", "public static class Link { public static int Forward(int n) => Model.Finish(n)*2; }", host);
            var plan = MixinWeaver.Weave(host);
            Check(plan.Dependencies.Single().Image.Name == "Link", "entry revisited");
            Execute(plan, 10);
        });
        test("Identical type and method names in separate DLLs bind to the right target", () =>
        {
            var lib = f.Component("twins", "Inner", """
                public static class Model { public static int Compute(int n) => n + 1; }
                public static class Proxy { public static int Call(int n) => Model.Compute(n); }
                """);
            var root = f.Component("twins", "Outer",
                "public static class Model { public static int Compute(int n) => Proxy.Call(n) + 3; }", lib);
            var patch = f.Component("twins", "InnerPatch", Second, lib);
            var result = MixinWeaver.Weave(root, patch);
            Check(result.Host.Sha256 == result.OriginalSha256 && result.Hooks.Single().TargetAssembly == "Inner",
                "same-named type in root modified");
            Execute(result, 10);
        });
        test("Separate contexts can hold different versions of one library", () =>
        {
            var alternate = f.Component("isolated", "Rates", Rates.Replace("2.0.0.0", "3.0.0.0").Replace("=> 5", "=> 9"));
            using var first = new MixinRuntime(MixinWeaver.Weave(request));
            using var other = new MixinRuntime(MixinWeaver.Weave(request with
                { LibraryDirectories = [Dir(extras), Dir(alternate)] }));
            Check(Equals(Fixture.Call(first, "Compute", 4), 10) && Equals(Fixture.Call(other, "Compute", 4), 18)
                && Equals(Fixture.Call(first, "Compute", 4), 10), "contexts shared a dependency");
        });
        test("Runtime uses planned bytes even when dependency files change or disappear", () =>
        {
            var result = MixinWeaver.Weave(both);
            File.WriteAllBytes(rates, [0]);
            File.Delete(cart);
            File.Delete(extras);
            Execute(result, 12);
        });
    }
}
