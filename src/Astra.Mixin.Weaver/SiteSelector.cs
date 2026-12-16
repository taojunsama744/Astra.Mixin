using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    private static bool Has(CustomAttribute attribute, string property) =>
        Property(attribute, property) != null;

    // Match against the original instruction list. Attribute enum values are serialized as Int32.
    private sealed record Selector(At Kind, TypeReference Owner, string Member,
        CustomAttributeArgument[]? Signature, FieldAccess Access, TypeReference[]? Arguments = null)
    {
        public bool Accepts(Instruction instruction, TargetInfo info, Func<string, string, MixinException> fail)
        {
            if (Kind is At.ArrayRead or At.ArrayWrite)
            {
                if (ArrayOperation(instruction) != Kind || !CompatibleOpcode(instruction, ((ArrayType)Owner).ElementType))
                    return false;
                return Matches(Owner, info.Stack.ResolveVector(instruction, fail));
            }
            if (Kind == At.Field)
            {
                if (instruction.Operand is not FieldReference field ||
                    field.Name != Member || !Matches(Owner, field.DeclaringType)) return false;
                return Access == FieldAccess.Read
                    ? instruction.OpCode.Code is Code.Ldfld or Code.Ldsfld
                    : instruction.OpCode.Code is Code.Stfld or Code.Stsfld;
            }
            bool opcode = Kind == At.NewObject ? instruction.OpCode.Code == Code.Newobj :
                instruction.OpCode.Code is Code.Call or Code.Callvirt;
            if (!opcode || instruction.Operand is not MethodReference original || original.Name != Member ||
                !Matches(Owner, original.DeclaringType)) return false;
            if (original is GenericInstanceMethod spec)
            {
                if (Arguments == null || Arguments.Length != spec.GenericArguments.Count ||
                    !Arguments.Zip(spec.GenericArguments).All(p => Matches(p.First, p.Second))) return false;
            }
            else if (Arguments is { Length: > 0 }) return false;
            var call = GenericTypes.EffectiveCall(original);
            return Signature == null || Signature.Length == call.Parameters.Count &&
                Signature.Zip(call.Parameters).All(p => p.First.Value is TypeReference type &&
                    Matches(type, p.Second.ParameterType));
        }
    }

    private static CustomAttributeArgument[]? ReadTypes(CustomAttribute attr, string key,
        Func<string, string, MixinException> fail)
    {
        if (!Has(attr, key)) return null;
        var args = Option<CustomAttributeArgument[]>(attr, key);
        if (args == null || args.Any(a => a.Value is not TypeReference))
            throw fail("AM199", $"{key} must be an array of non-null types.");
        return args;
    }

    private static string GenericSuffix(TypeReference[]? args) => args is { Length: > 0 }
        ? "<" + string.Join(",", args.Select(t => t.FullName)) + ">" : "";

    private static TypeReference[] GenericArguments(CustomAttribute attr, string key,
        Func<string, string, MixinException> fail)
    {
        var args = ReadTypes(attr, key, fail);
        if (args == null) return [];
        if (args.Length == 0) throw fail("AM331", $"{key} cannot be empty. Omit it for an ordinary method.");
        return args.Select(a => (TypeReference)a.Value).ToArray();
    }

    private static TypeReference[] CallArguments(CustomAttribute attr, At kind, Func<string, string, MixinException> fail)
    {
        var args = GenericArguments(attr, "CallGenericArguments", fail);
        if (args.Length > 0 && kind != At.Invoke)
            throw fail("AM334", "CallGenericArguments applies only to method calls.");
        foreach (var arg in args) GenericTypes.Import(arg.Module, arg);
        return args;
    }

    // ".ctor" on a call-site patch refers exclusively to newobj. Base/this
    // initialization uses call and must never leak an uninitialized receiver.
    private static Selector OperationSelector(CustomAttribute patch, Func<string, string, MixinException> fail)
    {
        var args = patch.ConstructorArguments;
        bool condition = Is<WrapWithConditionAttribute>(patch);
        bool receiver = Is<ModifyReceiverAttribute>(patch);
        if ((condition || receiver) && args[2].Value is ".ctor" or ".cctor")
            throw fail(condition ? "AM215" : "AM216", "Object construction has no initialized receiver and cannot be skipped.");
        if ((Is<RedirectAttribute>(patch) || Is<WrapOperationAttribute>(patch)) &&
            (args.Count == 4 || args[2].Type.FullName == typeof(ArrayAccess).FullName) ||
            (condition || receiver) && args.Count == 4)
        {
            if (condition && args[3].Value is not (int)FieldAccess.Write)
                throw fail("AM215", "Only field writes can be conditional.");
            if (Has(patch, "CallParameterTypes") || Has(patch, "CallGenericArguments"))
                throw fail("AM282", "CallParameterTypes and CallGenericArguments are not valid for fields or arrays.");
            if (args.Count == 4 && args[1].Value is TypeReference declaring && declaring is not TypeSpecification or GenericInstanceType &&
                args[2].Value is string field && !string.IsNullOrWhiteSpace(field) && field is not (".ctor" or ".cctor") &&
                args[3].Value is 0 or 1)
                return new(At.Field, declaring, field, null, (FieldAccess)args[3].Value);
            if (args.Count == 3 && args[1].Value is ArrayType array && ValidVector(array) && args[2].Value is 0 or 1)
            {
                var operation = (int)args[2].Value == 0 ? At.ArrayRead : At.ArrayWrite;
                return new(operation, array, operation.ToString(), null, FieldAccess.Read);
            }
            throw fail("AM282", "Specify a declaring type, field name and FieldAccess, or a vector type and ArrayAccess.");
        }
        if (args[1].Value is not TypeReference owner || args[2].Value is not string name || string.IsNullOrWhiteSpace(name))
            throw fail("AM135", "Specify an owner and a non-empty callee.");
        var kind = (At)(Option<int?>(patch, "Kind") ??
            (int)(name == Constructors.Instance ? At.NewObject : At.Invoke));
        if (name == Constructors.Static || (name == Constructors.Instance) != (kind == At.NewObject) ||
            kind is not (At.Invoke or At.Field or At.NewObject) || kind == At.Field && Has(patch, "CallParameterTypes"))
            throw fail("AM135", "Select a call, a field read or a new object with Constructors.Instance.");
        if (kind == At.NewObject)
        {
            CheckCreatedType(owner, fail);
            if (Option<bool>(patch, "CaptureReceiver"))
                throw fail("AM221", "NewObject has no receiver. Omit CaptureReceiver and use the constructor inputs.");
        }
        return new(kind, owner, name, ReadTypes(patch, "CallParameterTypes", fail), FieldAccess.Read, CallArguments(patch, kind, fail));
    }

    private static void CheckCreatedType(TypeReference owner, Func<string, string, MixinException> fail)
    {
        if (owner is TypeSpecification || owner.IsValueType || owner.Resolve() is not { } type ||
            type.IsValueType || type.IsAbstract || type.IsInterface || type.HasGenericParameters ||
            type.BaseType?.FullName == "System.MulticastDelegate")
            throw fail("AM221", $"NewObject requires a concrete non-generic reference class, got {owner.FullName}.");
    }

    private static Selector SelectMember(CustomAttribute attr, At kind, string prefix,
        Func<string, string, MixinException> fail)
    {
        bool boundary = prefix.Length != 0;
        string code = boundary ? "AM137" : "AM135";
        var owner = Option<TypeReference>(attr, prefix + "Owner");
        var member = Option<string>(attr, boundary ? prefix : "Member");
        var signatureKey = boundary ? prefix + "ParameterTypes" : "CallParameterTypes";
        var access = (FieldAccess)Option<int>(attr, prefix + "Access");
        var arguments = boundary ? null : CallArguments(attr, kind, fail);
        if (kind is At.ArrayRead or At.ArrayWrite)
        {
            if (owner is not ArrayType array || !ValidVector(array) || Has(attr, boundary ? prefix : "Member") ||
                Has(attr, signatureKey) || Has(attr, prefix + "Access"))
                throw fail(code, "An array selector needs only the vector owner, for example typeof(int[]).");
            return new(kind, array, kind.ToString(), null, FieldAccess.Read);
        }
        if (kind == At.NewObject)
        {
            if (owner == null || member is not (null or Constructors.Instance))
                throw fail(code, "NewObject requires an owner. Omit the member name.");
            CheckCreatedType(owner, fail);
            member = Constructors.Instance;
        }
        if (owner == null || string.IsNullOrWhiteSpace(member) || kind is not (At.Invoke or At.Field or At.NewObject))
            throw fail(code, $"{(boundary ? prefix : "Site")} selector needs a valid owner and member.");
        if ((kind != At.Field && Has(attr, prefix + "Access")) ||
            (kind == At.Field && (Has(attr, signatureKey) || access is not (FieldAccess.Read or FieldAccess.Write))))
            throw fail(code, "Use parameter types for calls and Read or Write for fields.");
        return new(kind, owner, member, ReadTypes(attr, signatureKey, fail), access, arguments);
    }

    private sealed record Boundary(string Description, Func<Instruction, TargetInfo, bool> Match,
        int Ordinal, Shift Shift);

    private sealed record SliceSpec(string Id, Boundary? From, Boundary? To);

    private static SliceSpec ReadSlice(CustomAttribute slice, string id, Func<string, string, MixinException> fail)
    {
        Boundary? Read(string side, Shift defaultShift)
        {
            if (!slice.Properties.Any(p => p.Name.StartsWith(side, StringComparison.Ordinal))) return null;
            var kind = (At)(Option<int?>(slice, side + "Kind") ?? (int)At.Invoke);
            var ordinal = Option<int?>(slice, side + "Ordinal") ?? -1;
            var shift = (Shift)(Option<int?>(slice, side + "Shift") ?? (int)defaultShift);
            if (shift is not (Shift.Before or Shift.After) || ordinal < -1)
                throw fail("AM137", $"Invalid {side} boundary ordinal or shift.");
            if (Has(slice, side + "Jump") && kind != At.Jump || Has(slice, side + "Constant") && kind != At.Constant ||
                kind is At.Jump or At.Constant && new[] { "", "Owner", "Access", "ParameterTypes" }.Any(key => Has(slice, side + key)))
                throw fail("AM137", $"The {side} boundary selector does not match {kind}.");
            if (kind == At.Jump)
            {
                var filter = (JumpKind)Option<int>(slice, side + "Jump");
                if (!Enum.IsDefined(filter)) throw fail("AM137", $"Invalid {side}Jump.");
                return new($"Jump({filter})", (i, _) => MatchesJump(i.OpCode.Code, filter), ordinal, shift);
            }
            if (kind == At.Constant)
            {
                var (label, match) = LiteralFilter(slice, side + "Constant", fail);
                return new($"Constant({label})", (i, _) => match(i), ordinal, shift);
            }
            var selector = SelectMember(slice, kind, side, fail);
            string signature = kind == At.Field ? $" {selector.Access}" : DescribeSignature(selector.Signature) ?? "(*)";
            return new($"{kind} {TargetFingerprint.TypeName(selector.Owner)}::{selector.Member}{signature}",
                (i, info) => selector.Accepts(i, info, fail), ordinal, shift);
        }
        var spec = new SliceSpec(id, Read("From", Shift.Before), Read("To", Shift.After));
        if (spec.From == null && spec.To == null)
            throw fail("AM137", "A Slice needs at least one explicit boundary.");
        return spec;
    }

    private static SliceRange ResolveRange(TargetInfo info, SliceSpec slice, Func<string, string, MixinException> fail)
    {
        var instructions = info.Method.Body.Instructions;
        int Bound(Boundary? boundary, bool start)
        {
            if (boundary == null) return start ? 0 : instructions.Count - 1;
            var (description, match, ordinal, shift) = boundary;
            string side = start ? "From" : "To";
            var hits = Enumerable.Range(0, instructions.Count).Where(i => match(instructions[i], info)).ToArray();
            if (ordinal >= hits.Length ||
                (ordinal == -1 && hits.Length != 1))
                throw fail("AM137", $"{side} {description} matched {hits.Length} " +
                    $"instruction(s), ordinal {ordinal}, shift {shift}. Use a unique boundary or specify {side}Ordinal.");
            int index = hits[Math.Max(0, ordinal)];
            if (start) return shift == Shift.Before ? index : index + 1;
            return shift == Shift.After ? index : index - 1;
        }

        int first = Bound(slice.From, true), last = Bound(slice.To, false);
        if (first > last) throw fail("AM137", "Slice is reversed or empty after shifting its boundaries.");
        return new(instructions[first].Offset, instructions[last].Offset);
    }
}
