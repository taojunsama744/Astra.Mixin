using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

public sealed record LocalSlotInfo(int Index, string Type, bool Supported, int[] Stores)
{
    public LocalName[] Names { get; init; } = [];
}
public sealed record LocalSiteInfo(int Offset, string Instruction, int[] Assigned)
{
    public JumpKind? Jump { get; init; }
    public int? StoredLocal { get; init; }
    public int? LoadedLocal { get; init; }
    public int[] Live { get; init; } = [];
    public int[] LiveAfter { get; init; } = [];
    public string? ArrayType { get; init; }
    public string? Diagnostic { get; init; }
}
public sealed record MethodLocals(string Assembly, string Method, LocalSlotInfo[] Locals, LocalSiteInfo[] Sites);

/// <summary>Read original local slots without executing code, loading plugins or requiring PDBs.</summary>
public static class LocalInspection
{
    public static MethodLocals[] Inspect(string hostPath, string type, string method, params string[] libraries)
    {
        using var graph = new AssemblyGraph();
        var host = graph.Entry(hostPath);
        host.CheckOriginal();
        graph.Discover(host, [], libraries);
        var target = host.Definition.MainModule.GetType(type);
        if (target == null) throw new MixinException("AM112", $"Type '{type}' not found in {host.Name}.");
        var methods = target.Methods.Where(m => m.Name == method && m.HasBody).ToArray();
        if (methods.Length == 0) throw new MixinException("AM120", $"No IL method '{type}::{method}' in {host.Name}.");
        try { return methods.Select(m => Planner.InspectLocals(m, graph.Symbols.Names(m) ?? [])).ToArray(); }
        catch (Exception e) when (e is BadImageFormatException or AssemblyResolutionException or ResolutionException)
        {
            throw new MixinException("AM106", $"Cannot read locals for '{type}::{method}': {e.Message}", e);
        }
    }
}

internal static partial class Planner
{
    internal static MethodLocals InspectLocals(MethodDefinition method, NamedSlot[] names)
    {
        var instructions = method.Body.Instructions;
        var stores = instructions.ToLookup(i => LocalSlot(i, LocalAccess.Store), i => i.Offset);
        var flow = new LocalFlow(method.Body);
        var scopes = names.ToLookup(n => n.Index, n => n.Scope);
        var locals = method.Body.Variables.Select(v => new LocalSlotInfo(v.Index,
            TargetFingerprint.TypeName(v.VariableType), !v.IsPinned && SafeType(v.VariableType),
            stores[v.Index].ToArray()) { Names = scopes[v.Index].ToArray() }).ToArray();
        // Assigned describes the slot only. The selector and call signature are checked at bind time.
        StackSources? arrays = null;
        LocalSiteInfo Describe(Instruction site)
        {
            var row = new LocalSiteInfo(site.Offset, TargetFingerprint.Describe(site),
                locals.Where(v => v.Supported && flow.DefinitelyStored(site, v.Index)).Select(v => v.Index).ToArray());
            row = row with
            {
                Live = row.Assigned.Where(index => flow.Live(site, index, false)).ToArray(),
                LiveAfter = locals.Where(v => v.Supported && flow.DefinitelyStored(site, v.Index, true) &&
                    flow.Live(site, v.Index, true)).Select(v => v.Index).ToArray()
            };
            int load = LocalSlot(site, LocalAccess.Load);
            if (load >= 0) return row with { LoadedLocal = load };
            int slot = LocalSlot(site, LocalAccess.Store);
            if (slot >= 0) return row with { StoredLocal = slot };
            if (JumpFamily(site.OpCode.Code) is { } jump) return row with { Jump = jump };
            if (ArrayOperation(site) == null) return row;
            try
            {
                arrays ??= new(method);
                var type = arrays.ResolveVector(site, static (code, reason) => new MixinException(code, reason));
                return row with { ArrayType = TargetFingerprint.TypeName(type) };
            }
            catch (MixinException e) when (e.Code == "AM223") { return row with { Diagnostic = e.Message }; }
        }
        var sites = instructions.Where(i => i.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj or Code.Ret or
            Code.Ldfld or Code.Ldsfld or Code.Stfld or Code.Stsfld || ArrayOperation(i) != null ||
            IsLiteral(i) || JumpFamily(i.OpCode.Code) != null || LocalSlot(i, LocalAccess.Store) >= 0 || LocalSlot(i, LocalAccess.Load) >= 0).Select(Describe).ToArray();
        return new(method.Module.Assembly.Name.Name, method.FullName, locals, sites);
    }
}
