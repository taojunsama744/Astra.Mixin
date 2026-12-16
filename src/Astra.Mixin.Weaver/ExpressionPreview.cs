using System.Globalization;
using Astra.Mixin.Patterns;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    internal sealed partial class ExpressionSites
    {
        // Suggest only round-trippable patterns. A branch describes the decision to jump,
        // which may be the complement of the condition in the original C# source.
        public IEnumerable<(Instruction Site, string Pattern)> Preview()
        {
            foreach (var site in Method.Body.Instructions)
            {
                if (!_values.TryGetValue(site, out var value) || value.Op is "convert" or "zero") continue;
                if (Describe(value, 0) is not { } text ||
                    !ExpressionPattern.TryParse(text, out var pattern, out _) ||
                    !Match(site, pattern.Root, null)) continue;
                yield return (site, text);
            }
        }

        private string? Describe(Value value, int depth)
        {
            if (depth > 16) return null;
            var i = value.Site;
            if (value.Op == "zero") return "0";
            if (value.Op == "convert") return Describe(value.Inputs[0], depth + 1);
            if (value.Op != null)
            {
                if (Describe(value.Inputs[0], depth + 1) is not { } lhs) return null;
                if (value.Inputs.Length == 1) return $"-({lhs})";
                if (Describe(value.Inputs[1], depth + 1) is not { } rhs) return null;
                var expr = $"{lhs} {value.Op} {rhs}";
                return depth == 0 ? expr : $"({expr})";
            }
            int n = Argument(i);
            if (n == -1) return "this";
            if (n >= 0)
            {
                var name = Method.Parameters[n].Name;
                return Identifier(name) && name is not ("this" or "true" or "false" or "null") &&
                    Method.Parameters.Count(p => p.Name == name) == 1 ? name : "$" + n.ToString(CultureInfo.InvariantCulture);
            }
            int slot = LocalSlot(i, LocalAccess.Load);
            if (slot >= 0) return FormattableString.Invariant($"#{slot}");
            if (Integer(i) is int integer) return integer.ToString(CultureInfo.InvariantCulture);
            if (i.OpCode.Code == Code.Ldc_I8) return FormattableString.Invariant($"{i.Operand}L");
            if (i.OpCode.Code == Code.Ldc_R4) return FormattableString.Invariant($"{i.Operand:R}f");
            if (i.OpCode.Code == Code.Ldc_R8) return FormattableString.Invariant($"{i.Operand:R}d");
            if (i.OpCode.Code == Code.Ldnull) return "null";
            if (i.Operand is not MemberReference member) return null; // Never display string literals.
            bool instance = member is MethodReference { HasThis: true } || i.OpCode.Code == Code.Ldfld;
            var owner = instance ? Describe(value.Inputs[0], depth + 1) : member.DeclaringType.FullName.Replace('/', '.');
            if (owner == null || !Identifier(member.Name)) return null;
            if (member is FieldReference) return owner + "." + member.Name;
            var inputs = value.Inputs.Skip(instance ? 1 : 0).Select(v => Describe(v, depth + 1)).ToArray();
            return inputs.Contains(null) ? null : $"{owner}.{member.Name}({string.Join(", ", inputs)})";
        }

        private static bool Identifier(string name) => name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') &&
            name.All(c => char.IsLetterOrDigit(c) || c == '_');
    }
}
