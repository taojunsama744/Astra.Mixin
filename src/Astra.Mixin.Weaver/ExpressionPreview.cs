using System.Globalization;
using Astra.Mixin.Patterns;
using static Astra.Mixin.Patterns.ExpressionPattern;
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
                if (!_values.TryGetValue(site, out var value) || value.Op == "zero" || value.Op == "as" && value.Type.IsValueType) continue;
                if (Describe(value, 0) is not { } text ||
                    !ExpressionPattern.TryParse(text, out var pattern, out _) ||
                    !Match(value, pattern.Root, null, out _)) continue;
                yield return (site, text);
            }
        }

        // Offer a context only when the suggested selector proves the same single
        // site. An ordinal is still available when there is no distinguishing use.
        public string? Context(Instruction site)
        {
            if (!_values.TryGetValue(site, out var selected)) return null;
            var parent = selected;
            for (int depth = 0; depth < 4; depth++)
            {
                parent = _values.Values.FirstOrDefault(v => v.Inputs.Any(i => ReferenceEquals(i, parent)));
                if (parent == null) break;
                if (parent.Op != "convert" && Describe(parent, 0, selected) is { } text &&
                    ExpressionPattern.TryParse(text, out var pattern, out _) &&
                    Select(pattern, null) is { Count: 1 } hits && hits.Contains(site)) return text;
            }
            return null;
        }

        private string? Describe(Value value, int depth, Value? selected = null)
        {
            if (depth > 16) return null;
            if (ReferenceEquals(value, selected) && Describe(value, 0) is { } inner) return $"@({inner})";
            var i = value.Site;
            if (value.Op == "zero") return "0";
            string? Child(Value v) => Describe(v, depth + 1, selected);
            if (value.Op is "[]" or "=" or "new")
            {
                var parts = value.Inputs.Select(Child).ToArray();
                if (parts.Contains(null)) return null;
                string suffix = "";
                var ownerName = parts[0];
                if (value.Op == "new")
                {
                    var element = ((ArrayType)value.Type).ElementType;
                    while (element is ArrayType { IsVector: true } nested)
                    {
                        suffix += "[]";
                        element = nested.ElementType;
                    }
                    ownerName = "new " + TypeLabel(element);
                }
                var indices = parts.Skip(value.Op == "new" ? 0 : 1).SkipLast(value.Op == "=" ? 1 : 0);
                return $"{ownerName}[{string.Join(", ", indices)}]{suffix}" + (value.Op == "=" ? " = " + parts[^1] : "");
            }
            if (value.Op != null)
            {
                if (Child(value.Inputs[0]) is not { } lhs) return null;
                if (value.Op is "Length" or "LongLength") return $"{lhs}.{value.Op}";
                if (value.Op is "convert" or "cast") return $"({TypeLabel(value.Type)})({lhs})";
                if (value.Op is "is" or "is not" or "as")
                {
                    string typed = $"{lhs} {value.Op} {TypeLabel(value.Tested ?? value.Type)}";
                    return depth == 0 ? typed : $"({typed})";
                }
                if (value.Inputs.Length == 1) return $"{value.Op}({lhs})";
                if (Child(value.Op is "<<" or ">>" or ">>>" ? ShiftCount(value) : value.Inputs[1]) is not { } rhs) return null;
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
            var owner = instance ? Describe(value.Inputs[0], depth + 1, selected) : member.DeclaringType.FullName.Replace('/', '.');
            if (owner == null || !Identifier(member.Name)) return null;
            if (member is FieldReference) return owner + "." + member.Name;
            var inputs = value.Inputs.Skip(instance ? 1 : 0).Select(Child).ToArray();
            return inputs.Contains(null) ? null : $"{owner}.{member.Name}({string.Join(", ", inputs)})";
        }

    }
}
