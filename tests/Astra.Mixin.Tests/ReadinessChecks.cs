using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class ReadinessChecks
{
    public static void Register(Fixture f, Action<string, Action> test)
    {
        // These are behavior defaults, not optional constructor parameters in PublicAPI.md.
        static void Check(bool ok, string name)
        {
            if (!ok) throw new Exception($"Unexpected {name}");
        }

        test("Mixin activation and member policies are opt-in", () =>
        {
            Check(new MixinAttribute(typeof(string)) is { Id: null, Priority: 0, Side: MixinSide.Any, Targets.Length: 1 }, "Mixin");
            Check(new UniqueAttribute().Conflict == UniqueConflict.Isolate, "Unique");
            Check(new ShadowAttribute() is { Aliases.Length: 0, Prefix: null, DeclaringType: null, SearchBaseTypes: false }, "Shadow");
            Check(new GroupAttribute("g") is { Min: 1, Max: int.MaxValue }, "Group");
        });
        test("All patch kinds share count, site and overload defaults", () =>
        {
            MethodPatchAttribute[] patches =
            [
                new InjectAttribute("M", At.Head), new ModifyConstantAttribute("M", 1),
                new ModifyArgAttribute("M", typeof(string), "N"), new ModifyArgsAttribute("M", typeof(string), "N"),
                new RedirectAttribute("M", typeof(string), "N"), new WrapOperationAttribute("M", typeof(string), "N"),
                new ModifyExpressionValueAttribute("M", typeof(string), "N"), new ModifyArrayAttribute("M", typeof(int[]), ArrayAccess.Read),
                new ModifyVariableAttribute("M", typeof(int), LocalAccess.Store), new ModifyReturnValueAttribute("M"),
                new WrapWithConditionAttribute("M", typeof(string), "N"), new ModifyReceiverAttribute("M", typeof(string), "N"),
                new WrapMethodAttribute("M")
            ];
            Check(patches.Select(p => p.GetType()).ToHashSet().SetEquals(typeof(MethodPatchAttribute).Assembly
                .GetExportedTypes().Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(MethodPatchAttribute)))), "patch coverage");
            foreach (var patch in patches)
            {
                Check(patch is { Order: 0, Require: 1, Allow: -1, Expect: -1, ParameterTypes: null, GenericArguments: null },
                    patch.GetType().Name);
                if (patch is SiteAttribute site)
                    Check(site is { Slice: "", Point: null, PointArgument: null, Ordinal: -1 }, site.GetType().Name);
                if (patch is CallSiteAttribute call)
                    Check(call is { CallParameterTypes: null, CallGenericArguments: null, StringArg: null, StringArgIndex: -1 },
                        call.GetType().Name);
            }
        });
        test("Observers do not cancel by default and InvokeAssign observes after the store", () =>
        {
            foreach (var at in Enum.GetValues<At>())
            {
                var observer = new InjectAttribute("M", at);
                Check(observer is { Cancellable: false, CancelOnSet: false, CaptureInstance: false, Id: null,
                    Access: FieldAccess.Read, Jump: JumpKind.Any, AssignmentWindow: 1, RequireStore: false,
                    AtOrdinal: -1, StringArg: null, StringArgIndex: -1 } &&
                    observer.Shift == (at == At.InvokeAssign ? Shift.After : Shift.Before), at.ToString());
                Check(new AlsoAtAttribute(at) is { AtOrdinal: -1, StringArg: null, StringArgIndex: -1, Slice: "" },
                    $"AlsoAt {at}");
            }
        });
        test("Slice bounds are inclusive and typed local and argument selectors infer a unique match", () =>
        {
            Check(new SliceAttribute() is { Id: "", FromKind: At.Invoke, ToKind: At.Invoke,
                FromShift: Shift.Before, ToShift: Shift.After, FromOrdinal: -1, ToOrdinal: -1 }, "Slice");
            Check(new ModifyVariableAttribute("M", typeof(int), LocalAccess.Load) is { Index: -1, TypeOrdinal: -1 }, "ModifyVariable");
            Check(new LocalCaptureAttribute(typeof(int)) is { Index: -1, TypeOrdinal: -1 }, "LocalCapture");
            Check(new ModifyArgAttribute("M", typeof(string), "N").Index == -1, "ModifyArg");
        });
        test("1.0 captures default to read-only and sharing is local to one mixin", () =>
        {
            Check(new LocalCaptureAttribute(2) is { Index: 2, Name: null, Writable: false }, "slot capture");
            Check(new LocalCaptureAttribute(typeof(int)) is { Name: null, Writable: false }, "typed capture");
            Check(new LocalCaptureAttribute("price") is { Index: -1, TypeOrdinal: -1, Name: "price", Writable: false },
                "named capture");
            Check(new ModifyVariableAttribute("M", "price", LocalAccess.Store) is { Index: -1, TypeOrdinal: -1, Name: "price" },
                "named variable");
            Check(new ShareAttribute("price") is { Id: "price", Namespace: null }, "Share");
        });
        test("1.0 requests start neutral with no mappings or executable extensions", () =>
        {
            Check(new WeaveRequest(f.Host, [], []) is
            {
                Environment.Side: MixinSide.Any, Environment.Flags.Count: 0, ProfilePath: null, MappingEnvironment: null,
                RefmapPaths.Count: 0, InjectionPoints.Count: 0, ConfigPlugins.Count: 0, Services.Count: 0
            }, "default request");
            Check(new OptionalMixinAttribute("Game", "Shop") is { Side: MixinSide.Any, Priority: 0, Id: null },
                "optional activation");
        });
        test("The plan writer emits 21 and accepts compatible 17 through 20 baselines", () =>
        {
            var current = MixinWeaver.Weave(f.Host, f.Plugin(Sources.Double)).Snapshot();
            Check(current.SchemaVersion == 21 && PlanSnapshot.CurrentSchema == 21, "writer version");
            foreach (int version in new[] { 17, 18, 19, 20 })
            {
                var legacy = PlanSnapshot.Parse((current with { SchemaVersion = version }).ToJson());
                Check(current.CompareTo(legacy).Status == AuditStatus.Ready, "legacy plan");
            }
        });

        string first = f.Plugin(Sources.Double, ", Id = \"aaa\"", "OrderZ");
        string last = f.Plugin(Sources.Plus, ", Id = \"zzz\"", "OrderA");
        var request = new WeaveRequest(f.Host, [first, last], []);
        var plan = MixinWeaver.Weave(request).Snapshot();
        test("Explicit DLL order is ordinal but tied handlers use ID independent of assembly or input order", () =>
        {
            var parsed = PlanSnapshot.Parse(plan.ToJson());
            Check(parsed.Mods.Select(m => m.Name).SequenceEqual(["OrderA", "OrderZ"]), "mod order");
            Check(parsed.Hooks.Select(h => h.Id).SequenceEqual(["aaa", "zzz"]), "hook order");
            Check(MixinWeaver.Audit(request with { ModPaths = [last, first] }, parsed).Status == AuditStatus.Ready, "review");
        });
        foreach (var (kind, changed) in new[]
        {
            ("hook", plan with { Hooks = [.. plan.Hooks.Reverse()] }),
            ("mod", plan with { Mods = [.. plan.Mods.Reverse()] })
        })
        {
            test($"Reordered {kind} list cannot become a saved baseline", () =>
            {
                try { PlanSnapshot.Parse(changed.ToJson()); }
                catch (MixinException e) when (e.Code == "AM160" && e.Message.Contains("order") && e.Message.Contains("plan --json")) { return; }
                throw new Exception($"Accepted reordered {kind} list");
            });
            test($"In-memory audit blocks reordered {kind} list", () =>
            {
                var audit = MixinWeaver.Audit(request, changed);
                Check(audit.Status == AuditStatus.Blocked && audit.Findings.Any(x => x.Code == "AM160"), "audit status");
            });
        }
        test("Priority sorting is safe at both Int32 limits", () =>
        {
            var high = f.Plugin(Sources.Double, ", Id = \"high\", Priority = int.MaxValue");
            var low = f.Plugin(Sources.Plus, ", Id = \"low\", Priority = int.MinValue");
            var snapshot = PlanSnapshot.Parse(MixinWeaver.Weave(f.Host, low, high).Snapshot().ToJson());
            Check(snapshot.Hooks.Select(h => h.Id).SequenceEqual(["high", "low"]), "priority");
        });
    }
}
