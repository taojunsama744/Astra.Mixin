using Mono.Cecil;
using Mono.Cecil.Cil;
using static Astra.Mixin.Patterns.ExpressionPattern;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal sealed partial class ExpressionSites
    {
        private static string TypeLabel(TypeReference type) => type.MetadataType switch
        {
            MetadataType.Boolean => "bool", MetadataType.Char => "char",
            MetadataType.Byte => "byte", MetadataType.SByte => "sbyte",
            MetadataType.Int16 => "short", MetadataType.UInt16 => "ushort",
            MetadataType.Int32 => "int", MetadataType.UInt32 => "uint",
            MetadataType.Int64 => "long", MetadataType.UInt64 => "ulong",
            MetadataType.Single => "float", MetadataType.Double => "double",
            MetadataType.Object => "object", MetadataType.String => "string",
            MetadataType.Array when type is ArrayType { IsVector: true } a => TypeLabel(a.ElementType) + "[]",
            _ => type.FullName.Replace('/', '.')
        };

        private static bool TypeMatches(Term term, TypeReference type) =>
            term.Binding is BoundSymbol { Owner: { } owner } ? Matches(owner, type) :
            term.Token == TypeLabel(type) || term.Token == type.Name || term.Token == type.FullName.Replace('/', '.');

        public ArrayType Vector(Instruction site) => (ArrayType)_values[site].Inputs[0].Type;

        private static Value[] Pop(Stack<Value> stack, int count)
        {
            var inputs = new Value[count];
            for (int i = count - 1; i >= 0; i--) inputs[i] = stack.Pop();
            return inputs;
        }

        private static Value? Element(Instruction site, Stack<Value> stack, bool write)
        {
            int count = write ? 3 : 2;
            if (stack.Count < count) return null;
            var inputs = Pop(stack, count);
            if (inputs[0].Type is not ArrayType array || !ValidVector(array) ||
                !CompatibleOpcode(site, array.ElementType)) return null;
            return new(site, array.ElementType, write ? "=" : "[]", inputs);
        }

        // Rectangular arrays use CLR-supplied Get/Set and .ctor methods. Only
        // accept canonical signatures. A user method named Get is not an indexer.
        private static Value? Rectangular(Instruction site, MethodReference call, ArrayType array, Stack<Value> stack)
        {
            bool create = site.OpCode.Code == Code.Newobj;
            bool write = call.Name == "Set" && !create;
            int count = array.Rank + (write ? 1 : 0);
            if (array.IsVector || !SafeType(array.ElementType) || !call.HasThis ||
                call.Name != (create ? ".ctor" : write ? "Set" : "Get") || call.Parameters.Count != count ||
                call.Parameters.Take(array.Rank).Any(p => p.ParameterType.MetadataType != MetadataType.Int32) ||
                (write && !Matches(array.ElementType, call.Parameters[^1].ParameterType)) ||
                (create || write ? call.ReturnType.MetadataType != MetadataType.Void : !Matches(call.ReturnType, array.ElementType)))
                return null;
            if (!create) count++;
            if (stack.Count < count) return null;
            var inputs = Pop(stack, count);
            if (!create && !Matches(array, inputs[0].Type)) return null;
            return new(site, create ? array : array.ElementType, create ? "new" : write ? "=" : "[]", inputs);
        }

        private TypeReference? Conversion(Code code) => code switch
        {
            Code.Conv_I1 or Code.Conv_Ovf_I1 or Code.Conv_Ovf_I1_Un => Types.SByte,
            Code.Conv_U1 or Code.Conv_Ovf_U1 or Code.Conv_Ovf_U1_Un => Types.Byte,
            Code.Conv_I2 or Code.Conv_Ovf_I2 or Code.Conv_Ovf_I2_Un => Types.Int16,
            Code.Conv_U2 or Code.Conv_Ovf_U2 or Code.Conv_Ovf_U2_Un => Types.UInt16,
            Code.Conv_I4 or Code.Conv_Ovf_I4 or Code.Conv_Ovf_I4_Un => Types.Int32,
            Code.Conv_U4 or Code.Conv_Ovf_U4 or Code.Conv_Ovf_U4_Un => Types.UInt32,
            Code.Conv_I8 or Code.Conv_Ovf_I8 or Code.Conv_Ovf_I8_Un => Types.Int64,
            Code.Conv_U8 or Code.Conv_Ovf_U8 or Code.Conv_Ovf_U8_Un => Types.UInt64,
            Code.Conv_R4 => Types.Single, Code.Conv_R8 or Code.Conv_R_Un => Types.Double,
            _ => null
        };

        private Value? ConvertValue(Instruction site, Value input, TypeReference to)
        {
            if (input.Site.OpCode.Code == Code.Ldlen && to.MetadataType is MetadataType.Int32 or MetadataType.Int64)
            {
                _values.Remove(input.Site);
                return new(site, to, to.MetadataType == MetadataType.Int64 ? "LongLength" : "Length", input.Inputs, Begin: input.Site);
            }
            if (Numeric(input.Type) is not { } from) return null;
            // A narrowing conversion is a real operation, never an implicit match
            // for the unconverted operand. Checked instructions retain their opcode.
            bool simple = site.OpCode.Code is Code.Conv_I4 or Code.Conv_U4 or Code.Conv_I8 or Code.Conv_U8 or
                Code.Conv_R4 or Code.Conv_R8 or Code.Conv_R_Un;
            bool narrowing = Floating(from) && (!Floating(to) || from.MetadataType == MetadataType.Double &&
                    to.MetadataType == MetadataType.Single) ||
                from.MetadataType is MetadataType.Int64 or MetadataType.UInt64 &&
                    to.MetadataType is MetadataType.Int32 or MetadataType.UInt32;
            return new(site, to, simple && !narrowing ? "convert" : "cast", [input]);
        }

        private static bool EnumType(TypeReference type) => type.MetadataType == MetadataType.ValueType &&
            type.Resolve()?.IsEnum == true;

        private static Value? Bitwise(Instruction site, Value left, Value right, TypeReference? a, TypeReference? b)
        {
            var code = site.OpCode.Code;
            if (code is Code.Shl or Code.Shr or Code.Shr_Un)
            {
                if (a == null || Floating(a) || b?.MetadataType != MetadataType.Int32) return null;
                string shift = code == Code.Shl ? "<<" : code == Code.Shr ? ">>" : ">>>";
                return new(site, a, shift, [left, right]);
            }
            if (code is not (Code.And or Code.Or or Code.Xor)) return null;
            var type = left.Type.MetadataType == MetadataType.Boolean && right.Type.MetadataType == MetadataType.Boolean
                ? left.Type : EnumType(left.Type) && (Matches(left.Type, right.Type) || IsLiteral(right.Site))
                ? left.Type : EnumType(right.Type) && IsLiteral(left.Site) ? right.Type : CommonNumeric(a, b, left, right);
            if (type == null || Floating(type)) return null;
            return new(site, type, code == Code.And ? "&" : code == Code.Or ? "|" : "^", [left, right]);
        }

        private static TypeReference? CommonNumeric(TypeReference? a, TypeReference? b, Value left, Value right)
        {
            if (a == null || b == null) return null;
            if (a.MetadataType == b.MetadataType) return a;
            static bool Constant(Value value) => Integer(value.Site) != null || value.Site.OpCode.Code == Code.Ldc_I8;
            return (a.MetadataType, b.MetadataType) switch
            {
                (MetadataType.Int32, MetadataType.UInt32) or (MetadataType.Int64, MetadataType.UInt64) when Constant(left) => b,
                (MetadataType.UInt32, MetadataType.Int32) or (MetadataType.UInt64, MetadataType.Int64) when Constant(right) => a,
                _ => null
            };
        }

        // The C# compiler masks a variable shift count to five or six bits.
        private static Value ShiftCount(Value value)
        {
            var count = value.Inputs[1];
            int mask = value.Type.MetadataType is MetadataType.Int64 or MetadataType.UInt64 ? 63 : 31;
            return count.Op == "&" && Integer(count.Inputs[1].Site) == mask ? count.Inputs[0] : count;
        }
    }
}
