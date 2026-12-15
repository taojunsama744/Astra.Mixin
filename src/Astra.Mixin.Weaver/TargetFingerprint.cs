using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

public sealed record SiteFingerprint(int Offset, string Instruction, string Context);
public sealed record LocalStoreFingerprint(int Index, int Offset, string Context);

/// <summary>Original IL and slot layout, once per targeted method. No raw metadata tokens or file paths.</summary>
public sealed record TargetFingerprint(string Assembly, string Method, string BodySha256, string[] Locals,
    SiteFingerprint[] Sites, LocalStoreFingerprint[] CaptureStores)
{
    internal static TargetFingerprint Capture(IGrouping<MethodDefinition, Hook> group) =>
        Capture(group.Key, group.SelectMany(h => h.Sites).ToHashSet(),
            group.SelectMany(h => h.Captures).Select(v => v.Local.Index).ToHashSet()) with
        { Method = group.First().Info.Name };

    internal static TargetFingerprint Capture(MethodDefinition method, HashSet<Instruction> selected,
        HashSet<int>? captured = null)
    {
        var body = method.Body;
        var locals = body.Variables.Select(v => TypeName(v.VariableType)).ToArray();
        var sites = new List<SiteFingerprint>(selected.Count);
        var stores = new List<LocalStoreFingerprint>();
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
        writer.Write(method.HasThis);
        writer.Write(body.InitLocals);
        writer.Write(TypeName(method.ReturnType));
        writer.Write(method.Parameters.Count);
        foreach (var parameter in method.Parameters) writer.Write(TypeName(parameter.ParameterType));
        writer.Write(locals.Length);
        foreach (string type in locals) writer.Write(type);
        writer.Write(body.Instructions.Count);
        foreach (var instruction in body.Instructions)
        {
            string op = Describe(instruction);
            writer.Write(instruction.Offset);
            writer.Write(op);
            if (captured is { Count: > 0 })
            {
                int slot = Planner.LocalSlot(instruction, LocalAccess.Store);
                if (captured.Contains(slot))
                {
                    // Show the short expression leading into each original store. It may
                    // be far from the selected call or shared return.
                    var p = instruction.Previous;
                    string source = string.Join("  →  ", new[] { p?.Previous?.Previous, p?.Previous, p }
                        .Where(i => i != null).Select(i => Describe(i!)).Append($"[{op}]"));
                    stores.Add(new(slot, instruction.Offset, source));
                }
            }
            if (!selected.Contains(instruction)) continue;

            // A call replacing another call can leave the store offset, index and type unchanged.
            // Preserve a short readable window while hashing the entire method below.
            var previous = instruction.Previous;
            var next = instruction.Next;
            string context = string.Join("  →  ", new[] { previous?.Previous, previous, instruction, next, next?.Next }
                .Where(i => i != null).Select(i => i == instruction ? $"[{op}]" : Describe(i!)));
            sites.Add(new(instruction.Offset, op, context));
        }
        writer.Write(body.ExceptionHandlers.Count);
        foreach (var handler in body.ExceptionHandlers)
        {
            writer.Write((int)handler.HandlerType);
            writer.Write(handler.TryStart.Offset);
            writer.Write(handler.TryEnd?.Offset ?? -1);
            writer.Write(handler.HandlerStart.Offset);
            writer.Write(handler.HandlerEnd?.Offset ?? -1);
            writer.Write(handler.FilterStart?.Offset ?? -1);
            writer.Write(handler.CatchType == null ? "" : TypeName(handler.CatchType));
        }
        writer.Flush();
        var hash = SHA256.HashData(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length)));
        return new(method.Module.Assembly.Name.Name, method.FullName, Convert.ToHexString(hash), locals, sites.ToArray(), stores.ToArray());
    }

    private static string Scope(TypeReference type) =>
        type.Scope is ModuleDefinition module ? module.Assembly.Name.Name : type.Scope.Name;

    internal static string TypeName(TypeReference type) => $"[{Scope(type)}]{type.FullName}";

    internal static string LiteralHash(string literal) =>
        Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(literal)));

    internal static string Describe(Instruction instruction)
    {
        string op = instruction.OpCode.Name;
        if (instruction.Operand == null) return op;
        string operand = instruction.Operand switch
        {
            Instruction target => $"IL_{target.Offset:X4}",
            Instruction[] table => string.Join(",", table.Select(t => $"IL_{t.Offset:X4}")),
            VariableDefinition variable => FormattableString.Invariant($"V_{variable.Index}"),
            ParameterDefinition arg => FormattableString.Invariant($"arg{arg.Index}"),
            TypeReference type => TypeName(type),
            MemberReference member => $"[{Scope(member.DeclaringType)}]{member.FullName}",
            // Literal contents can be private. Keep their identity without displaying the text.
            string literal => "sha256=" + LiteralHash(literal),
            float f => $"0x{BitConverter.SingleToInt32Bits(f):X8}",
            double d => $"0x{BitConverter.DoubleToInt64Bits(d):X16}",
            var other => Convert.ToString(other, CultureInfo.InvariantCulture) ?? ""
        };
        return op + " " + operand;
    }
}
