using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    private sealed record Observer(At? Operation, FieldAccess? Access, Shift Phase, string Description,
        Func<Instruction, TargetInfo, bool> Match, string? Spec = null, Observer[]? Parts = null);

    // Construct the predicates even for an optional target that is missing. Walk the original
    // window once. Keep individual predicates for scoped unions in SliceWindows.
    private static Observer? ReadObserver(MethodDefinition handler, CustomAttribute patch, At? point,
        Func<string, string, MixinException> fail)
    {
        var extra = handler.CustomAttributes.Where(Is<AlsoAtAttribute>).ToArray();
        int window = Option<int?>(patch, "AssignmentWindow") ?? 1;
        bool requireStore = Option<bool>(patch, "RequireStore");
        if (window < 1 || point != At.InvokeAssign && (Has(patch, "AssignmentWindow") || Has(patch, "RequireStore")))
            throw fail("AM261", "Use AssignmentWindow >= 1 and RequireStore only on InvokeAssign.");
        if (point is null or At.Head or At.Return or At.Tail)
        {
            if (extra.Length != 0) throw fail("AM260", "AlsoAt requires an instruction-level Inject observer.");
            if (Has(patch, "AtOrdinal"))
                throw fail("AM260", "AtOrdinal selects an instruction. For a return callback use Ordinal.");
            if (point != null && (Has(patch, "StringArg") || Has(patch, "StringArgIndex")))
                throw fail("AM260", "StringArg selects a call inside the method, not a method callback.");
            return null;
        }
        bool assignment = point == At.InvokeAssign;
        var phase = (Shift)(Option<int?>(patch, "Shift") ?? (int)(assignment ? Shift.After : Shift.Before));
        if (phase is not (Shift.Before or Shift.After) || assignment && phase != Shift.After)
            throw fail("AM135", "Shift must be Before or After. InvokeAssign always runs After.");

        Observer Predicate(CustomAttribute attr, At at)
        {
            if (extra.Length > 0 && (assignment ? at != At.InvokeAssign :
                at is not (At.Invoke or At.Field or At.NewObject or At.Jump or At.Constant)))
                throw fail("AM260", "Combine Invoke, Field, NewObject, Jump and Constant, or combine only InvokeAssign selectors.");
            if (Has(attr, "Jump") && at != At.Jump || Has(attr, "Constant") && at != At.Constant ||
                at is At.Jump or At.Constant && attr.Properties.Any(p => p.Name is "Owner" or "Member" or "Access" or "CallParameterTypes" or "CallGenericArguments"))
                throw fail("AM260", "Jump and Constant filters apply only to their own point and take no member selector.");

            if (at == At.Jump)
            {
                var filter = (JumpKind)Option<int>(attr, "Jump");
                if (!Enum.IsDefined(filter) || phase != Shift.Before)
                    throw fail("AM260", "Use a defined JumpKind with Shift.Before, before either successor is taken.");
                return new(at, null, phase, $"Jump({filter})", (i, _) => MatchesJump(i.OpCode.Code, filter));
            }
            if (at == At.Constant)
            {
                var (label, match) = LiteralFilter(attr, "Constant", fail);
                return new(at, null, phase, $"Constant({label})", (i, _) => match(i));
            }
            if (at == At.Custom)
                return new(at, null, phase, "call, creation or field access", (i, _) => CustomAnchor(i));

            var member = SelectMember(attr, at == At.InvokeAssign ? At.Invoke : at, "", fail);
            string signature = at == At.Field ? $" {member.Access}" : DescribeSignature(member.Signature) ?? "(*)";
            string labelText = $"{at} {TargetFingerprint.TypeName(member.Owner)}::{member.Member}{GenericSuffix(member.Arguments)}{signature}";
            if (assignment && (window != 1 || requireStore))
                labelText = FormattableString.Invariant($"Window={window} RequireStore={requireStore} {labelText}");
            return new(at, at == At.Field ? member.Access : null, phase, labelText,
                (i, info) => member.Accepts(i, info, fail) &&
                    (at != At.InvokeAssign || ((MethodReference)i.Operand).ReturnType.MetadataType != MetadataType.Void));
        }

        // ReadObserver runs separately for every target. The window enumerates the original
        // IL once, and SliceWindows checks the individual range before invoking this predicate.
        Observer Read(CustomAttribute attr, At at)
        {
            var raw = Predicate(attr, at);
            if (StringFilter.Read(attr, at, fail) is { } filter)
            {
                var match = raw.Match;
                string description = $"{raw.Description} {filter.Description}";
                raw = raw with
                {
                    Description = description,
                    Spec = description,
                    Match = (i, info) => match(i, info) && filter.Matches(i, info)
                };
            }
            if (!Has(attr, "AtOrdinal")) return raw;
            int ordinal = Option<int?>(attr, "AtOrdinal") ?? -2;
            if (ordinal < -1 || at is not (At.Invoke or At.Field or At.NewObject or At.Jump or At.Constant or At.InvokeAssign))
                throw fail("AM260", "Use AtOrdinal >= -1 on Invoke, Field, NewObject, Jump, Constant or InvokeAssign.");
            if (ordinal == -1) return raw;
            int seen = 0;
            string label = FormattableString.Invariant($"AtOrdinal={ordinal} {raw.Description}");
            return raw with
            {
                Description = label,
                Spec = label,
                Match = (i, info) => raw.Match(i, info) && seen++ == ordinal
            };
        }

        var first = Read(patch, point.Value);
        if (extra.Length == 0)
            return point is At.Jump or At.Constant or At.InvokeAssign ? first with { Spec = first.Description } : first;
        var all = extra.Select(a => Read(a, (At)(int)a.ConstructorArguments[0].Value)).Prepend(first).ToArray();
        string spec = string.Join(" | ", all.Select(o => o.Description).Order(StringComparer.Ordinal));
        bool ranked = all.Any(o => o.Spec != null);
        bool Union(Instruction i, TargetInfo info)
        {
            if (!ranked) return all.Any(o => o.Match(i, info));
            // Overlapping selectors each count the instruction, but emit only one callback.
            bool hit = false;
            foreach (var selector in all) hit |= selector.Match(i, info);
            return hit;
        }
        return new(assignment ? At.InvokeAssign : null, null, phase, spec, Union, spec, all);
    }

    private static JumpKind? JumpFamily(Code code) => code switch
    {
        Code.Br or Code.Br_S => JumpKind.Unconditional,
        Code.Brtrue or Code.Brtrue_S => JumpKind.True,
        Code.Brfalse or Code.Brfalse_S => JumpKind.False,
        Code.Beq or Code.Beq_S => JumpKind.Equal,
        Code.Bne_Un or Code.Bne_Un_S => JumpKind.NotEqual,
        Code.Bgt or Code.Bgt_S or Code.Bgt_Un or Code.Bgt_Un_S => JumpKind.GreaterThan,
        Code.Bge or Code.Bge_S or Code.Bge_Un or Code.Bge_Un_S => JumpKind.GreaterThanOrEqual,
        Code.Blt or Code.Blt_S or Code.Blt_Un or Code.Blt_Un_S => JumpKind.LessThan,
        Code.Ble or Code.Ble_S or Code.Ble_Un or Code.Ble_Un_S => JumpKind.LessThanOrEqual,
        _ => null
    };

    private static bool MatchesJump(Code code, JumpKind filter)
    {
        var kind = JumpFamily(code);
        return kind != null && (filter == JumpKind.Any || filter == kind ||
            filter == JumpKind.Conditional && kind != JumpKind.Unconditional);
    }

    internal static bool IsLiteral(Instruction i) => Integer(i).HasValue ||
        i.OpCode.Code is Code.Ldc_I8 or Code.Ldc_R4 or Code.Ldc_R8 or Code.Ldstr or Code.Ldnull;

    private static (string Label, Func<Instruction, bool> Match) LiteralFilter(CustomAttribute attribute, string key,
        Func<string, string, MixinException> fail)
    {
        if (Property(attribute, key) is not { } property) return ("*", IsLiteral);
        return LiteralFilter(property.Argument, key, fail);
    }

    private static (string Label, Func<Instruction, bool> Match) TransformLiteral(CustomAttribute patch, MethodDefinition handler,
        Func<string, string, MixinException> fail)
    {
        var arg = patch.ConstructorArguments[1];
        if (arg.Value is not (int or long or float or double or string) ||
            handler.Parameters.Count != 1 || !Matches(handler.Parameters[0].ParameterType, arg.Type) ||
            !Matches(handler.ReturnType, arg.Type))
            throw fail("AM130", "ModifyConstant requires T Handler(T value) for the exact non-null int, long, float, double or string literal.");
        return LiteralFilter(arg, "Constant", fail);
    }

    private static (string Label, Func<Instruction, bool> Match) LiteralFilter(CustomAttributeArgument arg, string key,
        Func<string, string, MixinException> fail)
    {
        if (arg.Value is CustomAttributeArgument boxed) arg = boxed;
        if (arg.Value is null) return ("null", i => i.OpCode.Code == Code.Ldnull);
        // Use the same redacted description as target fingerprints. Compare actual values,
        // including signed zero and the exact NaN payload, without relying on a string hash.
        switch (arg.Type.MetadataType)
        {
            case MetadataType.Int32 when arg.Value is int n:
                return (FormattableString.Invariant($"int {n}"), i => Integer(i) == n);
            case MetadataType.Int64 when arg.Value is long l:
                return (FormattableString.Invariant($"long {l}"), i => i.OpCode.Code == Code.Ldc_I8 && (long)i.Operand == l);
            case MetadataType.Single when arg.Value is float f:
                return (TargetFingerprint.Describe(Instruction.Create(OpCodes.Ldc_R4, f)), i =>
                    i.OpCode.Code == Code.Ldc_R4 && BitConverter.SingleToInt32Bits((float)i.Operand) == BitConverter.SingleToInt32Bits(f));
            case MetadataType.Double when arg.Value is double d:
                return (TargetFingerprint.Describe(Instruction.Create(OpCodes.Ldc_R8, d)), i =>
                    i.OpCode.Code == Code.Ldc_R8 && BitConverter.DoubleToInt64Bits((double)i.Operand) == BitConverter.DoubleToInt64Bits(d));
            case MetadataType.String when arg.Value is string s:
                return (TargetFingerprint.Describe(Instruction.Create(OpCodes.Ldstr, s)), i =>
                    i.OpCode.Code == Code.Ldstr && (string)i.Operand == s);
            default:
                throw fail(key == "Constant" ? "AM260" : "AM137", $"{key} expects int, long, float, double, string or explicit null.");
        }
    }

    // These are the only accepted 1-in/1-out conversions. The widths also
    // validate the recorded gap in saved plans without trusting a byte count.
    internal static int AssignmentStepSize(string name) => name switch
    {
        "nop" or "conv.i" or "conv.u" or "conv.r.un" or "conv.r4" or "conv.r8" or
        "conv.i1" or "conv.i2" or "conv.i4" or "conv.i8" or "conv.u1" or "conv.u2" or "conv.u4" or "conv.u8" or
        "conv.ovf.i" or "conv.ovf.u" or "conv.ovf.i.un" or "conv.ovf.u.un" or
        "conv.ovf.i1" or "conv.ovf.i2" or "conv.ovf.i4" or "conv.ovf.i8" or
        "conv.ovf.u1" or "conv.ovf.u2" or "conv.ovf.u4" or "conv.ovf.u8" or
        "conv.ovf.i1.un" or "conv.ovf.i2.un" or "conv.ovf.i4.un" or "conv.ovf.i8.un" or
        "conv.ovf.u1.un" or "conv.ovf.u2.un" or "conv.ovf.u4.un" or "conv.ovf.u8.un" => 1,
        "castclass" or "isinst" or "box" or "unbox.any" => 5,
        _ => 0
    };

    internal static AssignmentReport DescribeAssignment(Instruction call, Instruction site)
    {
        if (site == call) return new(call.Offset, null);
        var result = new AssignmentReport(call.Offset, LocalSlot(site, LocalAccess.Store));
        if (call.Next == site) return result;
        var path = new List<string>();
        for (var i = call.Next; i != site; i = i.Next) path.Add(i.OpCode.Name);
        return result with { Through = string.Join(" ", path) };
    }

    private static Instruction[] AssignmentAnchors(TargetInfo info, Instruction[] calls, SliceWindows slices,
        int window, bool requireStore,
        Func<string, string, MixinException> fail)
    {
        // No entry from a path which skipped the producing call is allowed.
        var targets = new HashSet<Instruction>();
        var body = info.Method.Body;
        foreach (var i in body.Instructions)
        {
            if (i.Operand is Instruction branch) targets.Add(branch);
            if (i.Operand is Instruction[] table) targets.UnionWith(table);
        }
        foreach (var region in body.ExceptionHandlers)
        {
            targets.Add(region.HandlerStart);
            targets.Add(region.TryStart);
            if (region.TryEnd != null) targets.Add(region.TryEnd);
            if (region.HandlerEnd != null) targets.Add(region.HandlerEnd);
            if (region.FilterStart != null) targets.Add(region.FilterStart);
        }
        return calls.Select(call =>
        {
            var next = call.Next;
            bool boundary = false;
            for (int i = 0; i < window && next != null; i++, next = next.Next)
            {
                boundary |= targets.Contains(next);
                if (LocalSlot(next, LocalAccess.Store) >= 0)
                {
                    if (boundary || !slices.AllowsStore(call, next))
                        throw fail("AM261", $"InvokeAssign from IL_{call.Offset:X4} crosses a branch, exception boundary or slice before IL_{next.Offset:X4}.");
                    return next;
                }
                if (AssignmentStepSize(next.OpCode.Name) == 0) break;
            }
            if (requireStore)
                throw fail("AM261", $"No proven assignment after IL_{call.Offset:X4} in {window} instructions. Inspect locals or the assignment window.");
            return call;
        }).ToArray();
    }
}
