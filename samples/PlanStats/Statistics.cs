using Astra.Mixin;
using Astra.Mixin.Weaver;

// Loaded into the inner CLI's context. Keep the CLI's JSON on stdout intact.
[Mixin(typeof(MixinWeaver), Id = "astra.plan-stats")]
public static class Statistics
{
    [Inject(nameof(MixinWeaver.Weave), At.Return, ParameterTypes = new[] { typeof(WeaveRequest) })]
    public static void OnPlanned(CallbackInfo<WeaveResult> callback)
    {
        var plan = callback.ReturnValue;
        Console.Error.WriteLine($"[plan-stats] host={plan.Host.Name} mods={plan.Mods.Count} hooks={plan.Hooks.Count}");
    }
}
