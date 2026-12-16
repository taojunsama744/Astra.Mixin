using Mono.Cecil;
using Mono.Cecil.Cil;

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
                $"IL_{i.Offset:X4} ({i.OpCode}): {detail} Use a straight-line Unique initializer or a static Unique factory.");
            if (ctor.Body.HasExceptionHandlers || ctor.Body.HasVariables)
                throw Invalid(instructions[0], "Initializer uses exception regions or locals.");

            var fields = new List<InitializerReport>();
            var written = new HashSet<FieldDefinition>();
            string hash = TargetFingerprint.Capture(ctor, []).BodySha256;
            // Depth excludes the protected receiver below the value. Expressions cannot
            // read, duplicate, pass or otherwise expose 'this' before base construction.
            bool start = true;
            int depth = 0;
            foreach (var i in instructions)
            {
                if (start)
                {
                    start = false;
                    if (!ctor.IsStatic)
                    {
                        if (i.OpCode.Code != Code.Ldarg_0) throw Invalid(i, "Expected the field receiver.");
                        continue;
                    }
                }
                if (i.OpCode.Code is Code.Stfld or Code.Stsfld)
                {
                    if (depth != 1 || (i.OpCode.Code == Code.Stsfld) != ctor.IsStatic ||
                        i.Operand is not FieldDefinition field || field.IsStatic != ctor.IsStatic ||
                        !_newFields.Any(entry => entry.Field == field) || !written.Add(field))
                        throw Invalid(i, $"Expected a single store to a matching Unique field, found '{i.Operand}'.");
                    int index = Reports.FindIndex(m => m.Source == field.FullName);
                    Reports[index] = Reports[index] with { HasInitializer = true };
                    fields.Add(new(_source.Module.Assembly.Name.Name, Id, Priority, field.FullName, hash));
                    start = true;
                    depth = 0;
                    continue;
                }

                var (pop, push) = StackEffect(i);
                if (pop < 0 || pop > depth) throw Invalid(i, "Unsupported expression or receiver access.");
                depth = depth - pop + push;
            }
            if (!start) throw Invalid(instructions[^1], "Missing final field store.");
            CheckBody(ctor);
            Initializers.Add(new(this, ctor, instructions, fields.ToArray()));
        }

        // Accept only operations with a known effect on the isolated value expression.
        // Other expression shapes (branches, byrefs, locals, etc.) stay in a factory.
        private static (int Pop, int Push) StackEffect(Instruction i)
        {
            if (i.OpCode.Code is Code.Call or Code.Callvirt or Code.Newobj &&
                i.Operand is MethodReference call && call.CallingConvention != MethodCallingConvention.VarArg)
            {
                if (i.OpCode.Code == Code.Newobj) return (call.Parameters.Count, 1);
                if (call.Name is ".ctor" or ".cctor") return (-1, 0);
                return (call.Parameters.Count + (call.HasThis ? 1 : 0), call.ReturnType.MetadataType == MetadataType.Void ? 0 : 1);
            }
            return i.OpCode.Code switch
            {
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
            foreach (var original in initializer.Code)
            {
                var copy = Instruction.Create(OpCodes.Nop);
                copy.OpCode = original.OpCode;
                copy.Operand = ImportOperand(original.Operand);
                il.InsertBefore(first, copy);
            }
        }
    }
}
