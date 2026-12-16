using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal sealed record Initializer(MemberPlan Owner, MethodDefinition Constructor, Instruction[] Code,
        InitializerReport[] Fields);

    internal sealed partial class MemberPlan
    {
        public List<Initializer> Initializers { get; } = [];

        private void ReadInitializer(MethodDefinition ctor)
        {
            MixinException Logic() => Error("AM170", ctor,
                "Leave the template constructor empty. Use Unique field initializers or Inject at constructor Return.");
            if (!ctor.HasBody || ctor.HasParameters || ctor.IsStatic && !_source.IsBeforeFieldInit)
                throw Logic();
            var instructions = ctor.Body.Instructions.Where(i => i.OpCode != OpCodes.Nop).ToArray();
            if (ctor.IsStatic)
            {
                if (instructions is not [.., { OpCode.Code: Code.Ret }]) throw Logic();
                instructions = instructions[..^1];
            }
            else
            {
                // Roslyn emits instance field stores before the direct call to object..ctor.
                // Never transplant the base call or a user-written constructor body.
                if (instructions is not [.., { OpCode.Code: Code.Ldarg_0 },
                    { OpCode.Code: Code.Call, Operand: MethodReference { Name: ".ctor", HasParameters: false,
                        DeclaringType.FullName: "System.Object" } }, { OpCode.Code: Code.Ret }]) throw Logic();
                instructions = instructions[..^3];
            }
            if (instructions.Length == 0) return;

            MixinException Invalid(Instruction i, string detail) => Error("AM191", ctor,
                $"IL_{i.Offset:X4} ({i.OpCode}): {detail} Use an isolated Unique initializer or a static Unique factory.");
            if (ctor.Body.HasExceptionHandlers || ctor.Body.Variables.Any(v => !SafeType(v.VariableType)) ||
                ctor.Body.HasVariables && !ctor.Body.InitLocals)
                throw Invalid(instructions[0], "Initializer requires unsupported locals or exception regions.");

            // Include internal nop labels. A branch may never enter another field's
            // assignment, leave this prefix, or access the protected receiver.
            var code = ctor.Body.Instructions.TakeWhile(i => i.Offset <= instructions[^1].Offset).ToArray();
            var positions = code.Select((i, n) => (i, n)).ToDictionary(p => p.i, p => p.n);
            var fields = new List<InitializerReport>();
            var written = new HashSet<FieldDefinition>();
            string hash = TargetFingerprint.Capture(ctor, []).BodySha256;
            int start = 0;
            for (int end = 0; end < code.Length; end++)
            {
                var store = code[end];
                if (store.OpCode.Code is not (Code.Stfld or Code.Stsfld) ||
                    store.Operand is not FieldDefinition field || field.DeclaringType != _source) continue;
                if ((store.OpCode.Code == Code.Stsfld) != ctor.IsStatic || field.IsStatic != ctor.IsStatic ||
                    !_newFields.Any(entry => entry.Field == field) || !written.Add(field))
                    throw Invalid(store, $"Expected a single store to a matching Unique field, found '{field.FullName}'.");
                if (!ctor.IsStatic)
                {
                    while (start < end && code[start].OpCode == OpCodes.Nop) start++;
                    if (code[start++].OpCode.Code != Code.Ldarg_0) throw Invalid(store, "Expected the field receiver.");
                }
                ValidateValue(start, end);
                int index = Reports.FindIndex(m => m.Source == field.FullName);
                Reports[index] = Reports[index] with { HasInitializer = true };
                fields.Add(new(_source.Module.Assembly.Name.Name, Id, Priority, field.FullName, hash));
                start = end + 1;
            }
            if (start != code.Length) throw Invalid(code[^1], "Missing final field store.");
            CheckBody(ctor);
            Initializers.Add(new(this, ctor, code, fields.ToArray()));

            void ValidateValue(int from, int end)
            {
                var depths = new int?[end - from + 1];
                depths[0] = 0;
                for (int n = from; n < end; n++)
                {
                    var i = code[n];
                    if (depths[n - from] is not int depth)
                    {
                        if (i.OpCode == OpCodes.Nop) continue;
                        throw Invalid(i, "Unreachable initializer operation.");
                    }
                    var (pop, push) = StackEffect(i);
                    if (pop < 0 || pop > depth) throw Invalid(i, "Unsupported operation or receiver access.");
                    int next = depth - pop + push;
                    void Join(int destination)
                    {
                        if (destination <= n || destination > end ||
                            depths[destination - from] is int known && known != next)
                            throw Invalid(i, "Initializer branches must join inside one assignment with equal stack depth.");
                        depths[destination - from] = next;
                    }
                    if (i.Operand is Instruction jump) Join(positions.GetValueOrDefault(jump, -1));
                    if (i.Operand is Instruction[] table)
                        foreach (var target in table) Join(positions.GetValueOrDefault(target, -1));
                    if (i.OpCode.FlowControl != FlowControl.Branch) Join(n + 1);
                }
                if (depths[^1] != 1) throw Invalid(code[end], "Expected exactly one value on every path.");
            }
        }

        // Only operations with a known effect on the isolated value expression.
        private (int Pop, int Push) StackEffect(Instruction i)
        {
            if (i.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj &&
                i.Operand is MethodReference call && call.CallingConvention != MethodCallingConvention.VarArg)
            {
                if (i.OpCode.Code == Code.Newobj) return (call.Parameters.Count, 1);
                if (call.Name is ".ctor" or ".cctor") return (-1, 0);
                return (call.Parameters.Count + (call.HasThis ? 1 : 0), call.ReturnType.MetadataType == MetadataType.Void ? 0 : 1);
            }
            if (LocalSlot(i, LocalAccess.Load) >= 0) return (0, 1);
            if (LocalSlot(i, LocalAccess.Store) >= 0) return (1, 0);
            if (ArrayOperation(i) == At.ArrayRead) return (2, 1);
            if (i.OpCode.FlowControl == FlowControl.Cond_Branch)
                return (i.OpCode.StackBehaviourPop == StackBehaviour.Popi ? 1 : 2, 0);
            return i.OpCode.Code switch
            {
                Code.Nop or Code.Br or Code.Br_S => (0, 0),
                Code.Ldloca or Code.Ldloca_S => (0, 1),
                Code.Initobj => (1, 0),
                Code.Ldftn when DelegateTarget(i) => (0, 1),
                Code.Stsfld when i.Operand is FieldDefinition cache && Nested(cache.DeclaringType) &&
                    Generated(cache.DeclaringType) && !cache.IsInitOnly => (1, 0),
                Code.Stfld when i.Operand is FieldReference f && f.Resolve() is { IsPublic: true, IsInitOnly: false } => (2, 0),
                Code.Ldnull or Code.Ldstr or Code.Ldsfld or Code.Ldtoken or
                Code.Ldc_I4_M1 or Code.Ldc_I4_0 or Code.Ldc_I4_1 or Code.Ldc_I4_2 or Code.Ldc_I4_3 or
                Code.Ldc_I4_4 or Code.Ldc_I4_5 or Code.Ldc_I4_6 or Code.Ldc_I4_7 or Code.Ldc_I4_8 or
                Code.Ldc_I4_S or Code.Ldc_I4 or Code.Ldc_I8 or Code.Ldc_R4 or Code.Ldc_R8 => (0, 1),
                Code.Dup => (1, 2),
                Code.Pop => (1, 0),
                Code.Ldfld or Code.Newarr or Code.Ldlen or Code.Box or Code.Unbox_Any or Code.Castclass or
                Code.Isinst or Code.Neg or Code.Not or Code.Conv_I or Code.Conv_U or Code.Conv_I1 or
                Code.Conv_I2 or Code.Conv_I4 or Code.Conv_I8 or Code.Conv_U1 or Code.Conv_U2 or
                Code.Conv_U4 or Code.Conv_U8 or Code.Conv_R4 or Code.Conv_R8 or Code.Conv_R_Un => (1, 1),
                Code.Add or Code.Add_Ovf or Code.Add_Ovf_Un or Code.Sub or Code.Sub_Ovf or Code.Sub_Ovf_Un or
                Code.Mul or Code.Mul_Ovf or Code.Mul_Ovf_Un or Code.Div or Code.Div_Un or Code.Rem or Code.Rem_Un or
                Code.And or Code.Or or Code.Xor or Code.Shl or Code.Shr or Code.Shr_Un or
                Code.Ceq or Code.Cgt or Code.Cgt_Un or Code.Clt or Code.Clt_Un => (2, 1),
                Code.Stelem_I or Code.Stelem_I1 or Code.Stelem_I2 or Code.Stelem_I4 or Code.Stelem_I8 or
                Code.Stelem_R4 or Code.Stelem_R8 or Code.Stelem_Ref or Code.Stelem_Any => (3, 0),
                _ => (-1, 0)
            };
        }

        public void EmitInitializer(Initializer initializer, ILProcessor il, Instruction first)
        {
            var locals = initializer.Constructor.Body.Variables.Select(v => new VariableDefinition(Import(v.VariableType))).ToArray();
            foreach (var local in locals)
            {
                il.Body.Variables.Add(local);
                if (il.Body.InitLocals) continue;
                // Keep the host's existing initialization policy.
                il.InsertBefore(first, il.Create(OpCodes.Ldloca, local));
                il.InsertBefore(first, il.Create(OpCodes.Initobj, local.VariableType));
            }
            var copies = initializer.Code.ToDictionary(i => i, _ => il.Create(OpCodes.Nop));
            bool branches = false;
            foreach (var i in initializer.Code)
            {
                var copy = copies[i];
                int load = LocalSlot(i, LocalAccess.Load), store = LocalSlot(i, LocalAccess.Store);
                copy.OpCode = load >= 0 ? OpCodes.Ldloc : store >= 0 ? OpCodes.Stloc :
                    i.OpCode == OpCodes.Ldloca_S ? OpCodes.Ldloca : i.OpCode;
                copy.Operand = load >= 0 ? locals[load] : store >= 0 ? locals[store] : i.Operand switch
                {
                    Instruction jump => copies[jump],
                    Instruction[] targets => targets.Select(t => copies[t]).ToArray(),
                    VariableDefinition v => locals[v.Index],
                    _ => ImportOperand(i.Operand)
                };
                branches |= i.OpCode.OperandType == OperandType.ShortInlineBrTarget;
                il.InsertBefore(first, copy);
            }
            // Remapping a short local to a high-numbered slot can lengthen a branch.
            if (branches) il.Body.SimplifyMacros();
        }
    }
}
