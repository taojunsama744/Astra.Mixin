using System.Text.Json.Nodes;
using Astra.Mixin.Weaver;

namespace Astra.Mixin.Tests;

internal static class ContractChecks
{
    internal static void Register(Fixture f, Action<string, Action> test)
    {
        static void Check(bool ok, string issue)
        {
            if (!ok) throw new Exception(issue);
        }

        // Both types are public. Test the explicit constructor as well as the
        // shorter overload used by the emitter for a Head callback.
        foreach (var (point, cancelOnSet, cancels) in new[]
        {
            (At.Head, false, true), (At.Return, false, false), (At.Tail, true, true)
        })
            test($"Explicit and stack callback assignments agree at {point}", () =>
            {
                var info = new CallbackInfo<int>(7, true, "id", point, cancelOnSet);
                bool flag = false;
                int result = 7;
                var stack = new CallbackRef<int>(true, ref flag, ref result, "id", point, cancelOnSet);
                stack.ReturnValue = info.ReturnValue = 9;
                Check(info.IsCancelled == cancels && flag == cancels && info.ReturnValue == result && result == 9, "callback drift");
            });

        test("Non-cancellable Head rejects a result without changing the original", () =>
        {
            var callback = new CallbackInfo<int>(7, false, "id", At.Head, false);
            try { callback.ReturnValue = 10; }
            catch (InvalidOperationException)
            {
                Check(!callback.IsCancelled && callback.ReturnValue == 7, "partial write");
                return;
            }
            throw new Exception("Head assigned despite cancellation being disabled.");
        });

        var snapshot = MixinWeaver.Weave(f.Host, f.Plugin(Sources.Plus)).Snapshot();
        var original = snapshot.ToJson();
        string Edit(string property, JsonNode? value)
        {
            var json = JsonNode.Parse(original)!;
            json["Hooks"]![0]![property] = value;
            return json.ToJsonString();
        }
        static void Invalid(string json, string path)
        {
            try { PlanSnapshot.Parse(json); }
            catch (MixinException e) when (e.Code == "AM160" && e.Message.Contains(path, StringComparison.Ordinal)) { return; }
            throw new Exception($"Expected AM160 at {path}");
        }
        test("A single case-insensitive enum still round-trips to its canonical name", () =>
        {
            var parsed = PlanSnapshot.Parse(Edit("Point", " return "));
            Check(parsed.ToJson() == original, "canonical name changed");
        });
        test("Plan rejects multiple points even if their bitwise value is the real point", () =>
            Invalid(Edit("Point", "Head, Return"), "$.Hooks[0].Point"));
        test("Plan rejects a repeated point name", () => Invalid(Edit("Point", "Return, Return"), "$.Hooks[0].Point"));
        test("Plan rejects an empty point after a comma", () => Invalid(Edit("Point", "Return,"), "$.Hooks[0].Point"));
        test("Numeric JSON cannot substitute for a named hook kind", () =>
            Invalid(Edit("Point", (int)HookKind.Return), "$.Hooks[0].Point"));
        test("Plan rejects null for a required point", () => Invalid(Edit("Point", null), "$.Hooks[0].Point"));
        test("Invalid nullable phase reports the exact path", () =>
            Invalid(Edit("Shift", "Before, After"), "$.Hooks[0].Shift"));
        test("Environment side also requires a single symbolic value", () =>
        {
            var json = JsonNode.Parse(original)!;
            json["Environment"]!["Side"] = "Any, Any";
            Invalid(json.ToJsonString(), "$.Environment.Side");
        });
        test("A later valid plan still parses and compares after input failures", () =>
        {
            var parsed = PlanSnapshot.Parse(original);
            Check(parsed.CompareTo(snapshot).Status == AuditStatus.Ready && parsed.ToJson() == original, "valid plan changed");
        });
    }
}
