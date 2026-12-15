using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    private sealed record StringFilter(string Value, int Index)
    {
        // Keep the literal out of stored plans, error text and upgrade reports.
        public string Description { get; } = "StringArg[" +
            (Index < 0 ? "*" : Index.ToString(CultureInfo.InvariantCulture)) + "]=" + TargetFingerprint.LiteralHash(Value);

        private int Slot(int count, Func<int, bool> isString)
        {
            if (Index >= 0) return Index < count && isString(Index) ? Index : -1;
            int found = -1;
            for (int i = 0; i < count; i++)
            {
                if (!isString(i)) continue;
                if (found >= 0) return -1;
                found = i;
            }
            return found;
        }

        public bool Matches(Instruction instruction, TargetInfo info)
        {
            var call = GenericTypes.EffectiveCall((MethodReference)instruction.Operand);
            int slot = Slot(call.Parameters.Count, i => call.Parameters[i].ParameterType.MetadataType == MetadataType.String);
            return slot >= 0 && info.Stack.StringArgument(instruction, slot) == Value;
        }

        public static StringFilter? Read(CustomAttribute attr, At kind, Func<string, string, MixinException> fail)
        {
            if (!Has(attr, "StringArg") && !Has(attr, "StringArgIndex")) return null;
            if (kind is not (At.Invoke or At.InvokeAssign) || Option<string>(attr, "StringArg") is not { } value)
                throw fail("AM260", "StringArg requires a non-null string and an ordinary method call.");
            int index = Option<int?>(attr, "StringArgIndex") ?? -1;
            if (index < -1) throw fail("AM260", "Use a zero-based StringArgIndex or omit it to infer one string parameter.");
            var filter = new StringFilter(value, index);
            if (ReadTypes(attr, "CallParameterTypes", fail) is { } types &&
                filter.Slot(types.Length, i => ((TypeReference)types[i].Value).MetadataType == MetadataType.String) < 0)
                throw fail("AM260", "StringArg needs exactly one string parameter or a StringArgIndex pointing to a string.");
            return filter;
        }
    }
}
