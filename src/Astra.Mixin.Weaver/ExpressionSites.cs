using System.Globalization;
using Astra.Mixin.Patterns;
using Mono.Cecil;
using Mono.Cecil.Cil;
using static Astra.Mixin.Patterns.ExpressionPattern;

namespace Astra.Mixin.Weaver;

internal static partial class Planner
{
    private sealed record BoundSymbol(string Name, int? Input, int? SlotIndex, TypeReference? Owner, string? FieldName,
        string? MethodName, CustomAttributeArgument[]? Signature)
        : Symbol(Name, Input, SlotIndex, Owner != null, FieldName, MethodName, Signature?.Length);

    private static bool ExpressionMarker(CustomAttribute attribute) =>
        Is<ExpressionAttribute>(attribute) || Is<DefinitionAttribute>(attribute);

    private static ExpressionPattern? ReadExpression(MethodDefinition handler, CustomAttribute patch,
        Func<string, string, MixinException> fail)
    {
        bool wrap = Is<WrapOperationAttribute>(patch);
        bool byPattern = (Is<ModifyExpressionValueAttribute>(patch) || wrap) && patch.ConstructorArguments.Count == 1;
        if (!byPattern && !handler.CustomAttributes.Any(ExpressionMarker)) return null;
        var markers = handler.CustomAttributes.Where(Is<ExpressionAttribute>).ToArray();
        if (!byPattern || markers.Length != 1 || markers[0].ConstructorArguments.Count != 1 ||
            patch.Properties.Any(p => ExpressionPattern.ConflictingOption(p.Name)))
            throw fail("AM340", "Pair one Expression with ModifyExpressionValue(method) or WrapOperation(method). " +
                "Do not combine an expression with a member selector, Kind, StringArg or call type filters.");
        IEnumerable<Symbol> Symbols()
        {
            foreach (var d in handler.CustomAttributes.Where(Is<DefinitionAttribute>))
            {
                var type = Option<TypeReference>(d, "Type");
                if (Has(d, "Type") && (type == null || !SafeType(type) || type.MetadataType == MetadataType.Void))
                    throw fail("AM340", "Definition.Type must be a closed by-value type.");
                var signature = ReadTypes(d, "ParameterTypes", (_, message) => fail("AM340", message));
                yield return new BoundSymbol(d.ConstructorArguments.FirstOrDefault().Value as string ?? "",
                    Option<int?>(d, "Argument"), Option<int?>(d, "Local"), type,
                    Has(d, "Field") ? Option<string>(d, "Field") ?? "" : null,
                    Has(d, "Method") ? Option<string>(d, "Method") ?? "" : null, signature);
            }
        }
        if (!ExpressionPattern.TryParse(markers[0].ConstructorArguments[0].Value as string, out var pattern, out string error, Symbols()))
            throw fail("AM340", error);
        if (wrap)
        {
            CheckContinuation(handler, () => fail("AM138", "WrapOperation needs the original operands and a matching final Func or Action."));
            if (!SafeType(handler.ReturnType) || handler.Parameters.Any(p => !SafeType(p.ParameterType)) ||
                pattern.Target.Comparison && handler.ReturnType.MetadataType != MetadataType.Boolean)
                throw fail("AM138", "Use by-value operands with a bool result for comparisons.");
            return pattern;
        }
        if (!handler.HasParameters || !Matches(handler.Parameters[0].ParameterType, handler.ReturnType) ||
            handler.ReturnType.MetadataType == MetadataType.Void || handler.Parameters.Any(p => !SafeType(p.ParameterType)) ||
            pattern.Target.Comparison && handler.ReturnType.MetadataType != MetadataType.Boolean)
            throw fail("AM139", "Use T Handler(T value) optionally followed by all enclosing arguments by value. Comparisons require bool.");
        return pattern;
    }

    // Only built for an expression patch. Values describe original producers, never executable code.
    // Stack facts stop at control-flow joins and unknown operations. Each producer is indexed once.
    internal sealed partial class ExpressionSites
    {
        private sealed record Value(Instruction Site, TypeReference Type, string? Op, Value[] Inputs,
            bool Inverted = false, TypeReference? Tested = null, Instruction? Begin = null)
        {
            public int Start { get; } = Inputs.Length == 0 ? Site.Offset : Inputs[0].Start;
            public bool IsComparison => Op is "==" or "!=" or "<" or "<=" or ">" or ">=";
        }

        private readonly TargetInfo _info;
        private readonly Dictionary<Instruction, Value> _values = [];
        private MethodDefinition Method => _info.Method;
        private TypeSystem Types => Method.Module.TypeSystem;

        public ExpressionSites(TargetInfo info)
        {
            _info = info;
            var entries = new HashSet<Instruction>();
            foreach (var h in Method.Body.ExceptionHandlers)
                foreach (var edge in new[] { h.TryStart, h.TryEnd, h.HandlerStart, h.HandlerEnd, h.FilterStart })
                    if (edge != null) entries.Add(edge);
            foreach (var site in Method.Body.Instructions)
            {
                if (site.Operand is Instruction target) entries.Add(target);
                if (site.Operand is Instruction[] targets) entries.UnionWith(targets);
            }

            var stack = new Stack<Value>();
            foreach (var site in Method.Body.Instructions)
            {
                if (entries.Contains(site)) stack.Clear();
                if (site.OpCode.Code == Code.Nop) continue;
                Value? value = site.Previous?.OpCode.OpCodeType == OpCodeType.Prefix || !info.Flow.IsReachable(site)
                    ? null : Read(site, stack);
                if (value != null) _values.Add(site, value);
                if (value == null || value.Op == "=" || site.OpCode.FlowControl == FlowControl.Cond_Branch)
                    stack.Clear();
                else stack.Push(value);
            }
        }

        public HashSet<Instruction> Select(ExpressionPattern pattern, SliceRange? range, HashSet<Instruction>? inverted = null)
        {
            var result = new HashSet<Instruction>();
            foreach (var value in _values.Values)
            {
                if (range != null && (value.Start < range.StartOffset || value.Site.Offset > range.EndOffset)) continue;
                if (Match(value, pattern.Root, inverted, out var capture))
                    result.Add((capture ?? value).Site);
            }
            return result;
        }

        // Match the entire tree before publishing the captured producer. Never count
        // a partial match, even if it contains a valid inner operation.
        private bool Match(Value value, Term pattern, HashSet<Instruction>? inverted, out Value? capture)
        {
            capture = null;
            if (value.Op == "convert" && pattern.Kind != Form.Cast) return false;
            if (value.Site.Operand is Instruction && value.Tested != null)
            {
                if (pattern.Kind is not (Form.Is or Form.IsNot) || !TypeMatches(pattern, value.Tested) ||
                    !MatchesValue(value.Inputs[0], pattern.Inputs[0], ref capture)) return false;
                if (capture == null && (pattern.Kind == Form.IsNot) != (value.Op == "is not")) inverted?.Add(value.Site);
                return true;
            }
            if (value.Site.Operand is Instruction && value.IsComparison)
            {
                // A compiler may branch to the false arm instead of the true arm.
                string token = ComparisonToken(value, pattern.Token);
                bool opposite = value.Op != token;
                if (pattern.Kind != Form.Binary || !pattern.Comparison || opposite && (Opposite(value.Op!) != token ||
                        Floating(value.Inputs[0].Type) && value.Op is not ("==" or "!=")) ||
                    !MatchesInputs(value.Inputs, 0, pattern.Inputs, ref capture)) return false;
                if (capture == null && opposite != value.Inverted) inverted?.Add(value.Site);
                return true;
            }
            return MatchesValue(value, pattern, ref capture);
        }

        public TypeReference Result(Instruction site) => _values[site].Type;

        private static string ComparisonToken(Value value, string token)
        {
            // Unsigned x > 0 and x != 0 share a lowering. Signed x > 0 must never
            // bind to that same nonzero check for negative values.
            if (token is ">" or "<=" && value.Op is "==" or "!=" &&
                value.Inputs[0].Type.MetadataType is MetadataType.Byte or MetadataType.UInt16 or
                    MetadataType.Char or MetadataType.UInt32 or MetadataType.UInt64 && IsZero(value.Inputs[1]))
                return token == ">" ? "!=" : "==";
            return token;
        }

        private static bool IsZero(Value value)
        {
            while (value.Op == "convert") value = value.Inputs[0];
            return value.Op == "zero" || Integer(value.Site) == 0 ||
                value.Site.OpCode.Code == Code.Ldc_I8 && (long)value.Site.Operand == 0;
        }

        private bool MatchesInputs(Value[] inputs, int skip, Term[] terms, ref Value? capture)
        {
            if (inputs.Length != terms.Length + skip) return false;
            for (int i = 0; i < terms.Length; i++)
                if (!MatchesValue(inputs[i + skip], terms[i], ref capture)) return false;
            return true;
        }

        private bool MatchesValue(Value value, Term term, ref Value? capture)
        {
            if (term.Kind == Form.Any) return true;
            if (term.Kind == Form.Number && value.Op == "convert" && value.Type.MetadataType == MetadataType.Int64 &&
                term.Token[^1] is 'l' or 'L')
                return Literal(value.Inputs[0], term.Token[..^1]);
            while (value.Op == "convert" && term.Kind != Form.Cast) value = value.Inputs[0];
            if (term.Captured) capture = value;
            var site = value.Site;
            var symbol = term.Binding as BoundSymbol;
            if (term.Kind == Form.Number) return Literal(value, term.Token);
            if (term.Kind == Form.String) return site.OpCode.Code == Code.Ldstr && (string)site.Operand == term.Token;
            if (term.Kind is Form.Index or Form.Store)
                return value.Op == term.Token && MatchesValue(value.Inputs[0], term.Receiver!, ref capture) &&
                    MatchesInputs(value.Inputs, 1, term.Inputs, ref capture);
            if (term.Kind == Form.NewArray)
                return value.Op == "new" && TypeMatches(term, ((ArrayType)value.Type).ElementType) &&
                    MatchesInputs(value.Inputs, 0, term.Inputs, ref capture);
            if (term.Kind is Form.Is or Form.IsNot or Form.As or Form.Cast)
            {
                bool operation = term.Kind switch
                {
                    Form.Is => value.Op == "is", Form.IsNot => value.Op == "is not",
                    Form.As => value.Op == "as" && !value.Type.IsValueType,
                    _ => value.Op is "cast" or "convert"
                };
                return operation && TypeMatches(term, value.Tested ?? value.Type) &&
                    MatchesValue(value.Inputs[0], term.Inputs[0], ref capture);
            }
            if (value.Op is "Length" or "LongLength")
                return term.Kind == Form.Member && term.Token == value.Op && symbol == null &&
                    MatchesValue(value.Inputs[0], term.Receiver!, ref capture);
            if (term.Kind == Form.Name)
            {
                if (symbol != null && (symbol.TypeOnly || symbol.Owner != null && !Matches(symbol.Owner, value.Type))) return false;
                if (term.Token == "null") return site.OpCode.Code == Code.Ldnull;
                if (term.Token is "false" or "true") return Literal(value, term.Token == "true" ? "1" : "0");
                if (term.Token[0] == '#') return LocalSlot(site, LocalAccess.Load) == Index(term.Token);
                int arg = Argument(site);
                if (term.Token == "this") return arg == -1;
                if (arg < 0) return false;
                return term.Token[0] == '$' ? arg == Index(term.Token) : Method.Parameters[arg].Name == term.Token;
            }
            if (term.Kind == Form.Binary && value.Op is "<<" or ">>" or ">>>")
            {
                bool unsignedRight = term.Token == ">>" && value.Op == ">>>" &&
                    value.Type.MetadataType is MetadataType.UInt32 or MetadataType.UInt64;
                if (term.Token != value.Op && !unsignedRight) return false;
                Value count = term.Inputs[1].Token == "&" ? value.Inputs[1] : ShiftCount(value);
                return MatchesValue(value.Inputs[0], term.Inputs[0], ref capture) &&
                    MatchesValue(count, term.Inputs[1], ref capture);
            }
            if (term.Kind is Form.Unary or Form.Binary)
                return !value.Inverted && value.Op == ComparisonToken(value, term.Token) &&
                    MatchesInputs(value.Inputs, 0, term.Inputs, ref capture);
            if (site.Operand is not (FieldReference or MethodReference) || site.Operand is not MemberReference member ||
                value.Op is "[]" or "=" or "new") return false;
            if (symbol?.Owner != null && !Matches(symbol.Owner, member.DeclaringType)) return false;
            bool instance;
            if (member is FieldReference field)
            {
                if (term.Kind != Form.Member || term.Token != "?" && field.Name != term.Token) return false;
                instance = site.OpCode.Code == Code.Ldfld;
            }
            else if (member is MethodReference call)
            {
                if (term.Kind == Form.Member)
                {
                    if (symbol != null || term.Token != "?" && call.Name != "get_" + term.Token ||
                        call.HasParameters || call.Resolve()?.IsGetter != true)
                        return false;
                }
                else if (term.Token != "?" && call.Name != term.Token) return false;
                if (symbol?.Signature is { } signature &&
                    !signature.Zip(GenericTypes.EffectiveCall(call).Parameters).All(p =>
                        Matches((TypeReference)p.First.Value, p.Second.ParameterType))) return false;
                instance = call.HasThis;
            }
            else return false;
            if (instance)
            {
                if (term.Receiver == null ? Argument(value.Inputs[0].Site) != -1 :
                    !MatchesValue(value.Inputs[0], term.Receiver, ref capture)) return false;
            }
            else if (term.Receiver == null)
            {
                if (symbol == null && !Matches(member.DeclaringType, _info.Receiver)) return false;
            }
            else if (term.Receiver.Binding is BoundSymbol { TypeOnly: true, Owner: { } type })
            {
                if (!Matches(type, member.DeclaringType)) return false;
            }
            else if (term.Receiver.Path is not { } name ||
                     name != member.DeclaringType.Name && name != member.DeclaringType.FullName.Replace('/', '.'))
                return false;
            return MatchesInputs(value.Inputs, instance ? 1 : 0, term.Inputs, ref capture);
        }

        private static int Index(string text) => int.Parse(text.AsSpan(1), CultureInfo.InvariantCulture);

        // -1 is the implicit receiver. -2 is not an argument load.
        private int Argument(Instruction site) => site.OpCode.Code switch
        {
            >= Code.Ldarg_0 and <= Code.Ldarg_3 => site.OpCode.Code - Code.Ldarg_0 - (Method.HasThis ? 1 : 0),
            Code.Ldarg or Code.Ldarg_S => ((ParameterDefinition)site.Operand).Index,
            _ => -2
        };

        private static bool Literal(Value value, string token)
        {
            var text = token.AsSpan();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (!ulong.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong bits)) return false;
                return value.Site.OpCode.Code == Code.Ldc_I8 ? bits == unchecked((ulong)(long)value.Site.Operand) :
                    Integer(value.Site) is int integer && bits == unchecked((uint)integer);
            }
            char suffix = char.ToLowerInvariant(text[^1]);
            if (suffix is 'f' or 'd' or 'l') text = text[..^1];
            var culture = CultureInfo.InvariantCulture;
            var site = value.Site;
            if (site.OpCode.Code == Code.Ldc_R4 && suffix is not ('d' or 'l'))
                return float.TryParse(text, NumberStyles.Float, culture, out float f) && float.IsFinite(f) && f == (float)site.Operand;
            if (site.OpCode.Code == Code.Ldc_R8 && suffix is not ('f' or 'l'))
                return double.TryParse(text, NumberStyles.Float, culture, out double d) && d == (double)site.Operand;
            if (suffix is 'f' or 'd' || !long.TryParse(text, NumberStyles.Integer, culture, out long n)) return false;
            if (site.OpCode.Code == Code.Ldc_I8) return n == (long)site.Operand;
            return suffix != 'l' && (value.Op == "zero" ? n == 0 : n == Integer(site));
        }

        private Value? Read(Instruction s, Stack<Value> stack)
        {
            int arg = Argument(s);
            if (arg >= -1)
            {
                if (arg >= Method.Parameters.Count) return null;
                return new(s, arg < 0 ? _info.Receiver : Method.Parameters[arg].ParameterType, null, []);
            }
            int slot = LocalSlot(s, LocalAccess.Load);
            if (slot >= 0 && slot < Method.Body.Variables.Count)
            {
                var t = Method.Body.Variables[slot].VariableType;
                return SafeType(t) ? new(s, t, null, []) : null;
            }
            if (Integer(s) != null) return new(s, Types.Int32, null, []);
            var code = s.OpCode.Code;
            if (ArrayOperation(s) is At access) return Element(s, stack, access == At.ArrayWrite);
            if (s.Operand is MethodReference { DeclaringType: ArrayType matrix } accessor &&
                code is Code.Call or Code.Callvirt or Code.Newobj)
                return Rectangular(s, accessor, matrix, stack);
            switch (code)
            {
                case Code.Ldc_I8: return new(s, Types.Int64, null, []);
                case Code.Ldc_R4: return new(s, Types.Single, null, []);
                case Code.Ldc_R8: return new(s, Types.Double, null, []);
                case Code.Ldnull: return new(s, Types.Object, null, []);
                case Code.Ldstr: return new(s, Types.String, null, []);
                case Code.Newarr:
                    if (!stack.TryPop(out var length) || !SafeType((TypeReference)s.Operand)) return null;
                    return new(s, new ArrayType((TypeReference)s.Operand), "new", [length]);
                case Code.Ldlen:
                    if (!stack.TryPop(out var vector) || vector.Type is not ArrayType) return null;
                    return new(s, Types.Int32, "Length", [vector]);
                case Code.Isinst: case Code.Castclass: case Code.Unbox_Any:
                    if (!stack.TryPop(out var input) || s.Operand is not TypeReference owner || !SafeType(owner)) return null;
                    return new(s, owner, code == Code.Isinst ? "as" : "cast", [input]);
                case Code.Ldfld:
                case Code.Ldsfld:
                    var field = (FieldReference)s.Operand;
                    var type = GenericTypes.FieldType(field);
                    if (!SafeType(type)) return null;
                    if (code == Code.Ldsfld) return new(s, type, null, []);
                    if (!stack.TryPop(out var receiver) || field.DeclaringType.IsValueType) return null;
                    return new(s, type, null, [receiver]);
                case Code.Call:
                case Code.Callvirt:
                    var call = GenericTypes.EffectiveCall((MethodReference)s.Operand);
                    int count = call.Parameters.Count + (call.HasThis ? 1 : 0);
                    if (stack.Count < count || count > 64 || call.ReturnType.MetadataType == MetadataType.Void ||
                        call.Name is ".ctor" or ".cctor" || call.HasGenericParameters || call.DeclaringType.ContainsGenericParameter ||
                        call.CallingConvention != MethodCallingConvention.Default || call.HasThis && call.DeclaringType.IsValueType ||
                        !SafeType(call.ReturnType) || call.Parameters.Any(p => !SafeType(p.ParameterType))) return null;
                    var inputs = Pop(stack, count);
                    if (call.DeclaringType.MetadataType == MetadataType.String && !call.HasThis &&
                        call.Name is "op_Equality" or "op_Inequality" && count == 2)
                        return new(s, Types.Boolean, call.Name == "op_Equality" ? "==" : "!=", inputs);
                    if (call.Name is "get_Length" or "get_LongLength" && inputs is [{ Type: ArrayType }] &&
                        call.DeclaringType.FullName == "System.Array")
                        return new(s, call.ReturnType, call.Name[4..], inputs);
                    string? op = call.DeclaringType.FullName == "System.Decimal" && AssemblyGraph.IsFramework(Scope(call.DeclaringType))
                        ? DecimalOperator(call.Name) : null;
                    return new(s, call.ReturnType, op, inputs);
                case Code.Not:
                    if (!stack.TryPop(out var bits)) return null;
                    if (EnumType(bits.Type)) return new(s, bits.Type, "~", [bits]);
                    if (Numeric(bits.Type) is not { } integral || Floating(integral)) return null;
                    return new(s, integral, "~", [bits]);
                case Code.Neg:
                    if (!stack.TryPop(out var x) || Numeric(x.Type) is not { } numeric) return null;
                    return new(s, numeric, "-", [x]);
                case Code.Brtrue: case Code.Brtrue_S:
                case Code.Brfalse: case Code.Brfalse_S:
                    if (!stack.TryPop(out var test)) return null;
                    if (test.Op == "as")
                    {
                        _values.Remove(test.Site);
                        return new(s, Types.Boolean, code is Code.Brtrue or Code.Brtrue_S ? "is" : "is not",
                            test.Inputs, Tested: test.Type, Begin: test.Site);
                    }
                    if (test.IsComparison || test.Tested != null || Floating(test.Type) ||
                        Numeric(test.Type) == null && !EnumType(test.Type) && test.Type.MetadataType != MetadataType.Boolean) return null;
                    return new(s, Types.Boolean, code is Code.Brtrue or Code.Brtrue_S ? "!=" : "==",
                        [test, new(s, Types.Int32, "zero", [])]);
            }
            if (Conversion(code) is { } cast)
                return stack.TryPop(out var prior) ? ConvertValue(s, prior, cast) : null;
            if (!stack.TryPop(out var right) || !stack.TryPop(out var left)) return null;
            if (left.Op == "as" && right.Site.OpCode.Code == Code.Ldnull && code is Code.Cgt_Un or Code.Ceq)
            {
                _values.Remove(left.Site);
                return new(s, Types.Boolean, code == Code.Ceq ? "is not" : "is", left.Inputs, Tested: left.Type, Begin: left.Site);
            }
            if (code == Code.Ceq && left.IsComparison && Integer(right.Site) == 0)
            {
                // !(a < b) includes unordered pairs, unlike a >= b. Keep just the
                // original inner comparison when the negation has no exact spelling.
                if (!left.Inverted && left.Op is not ("==" or "!=") && Floating(left.Inputs[0].Type)) return null;
                // e.g. "a >= b" is clt, ldc.i4.0, ceq. Expose the final bool, not both comparisons.
                _values.Remove(left.Site);
                return new(s, Types.Boolean, left.Inverted ? left.Op : Opposite(left.Op!), left.Inputs, Begin: left.Begin ?? left.Site);
            }
            if (code == Code.Cgt_Un && IsZero(right) && !Floating(left.Type) && (Numeric(left.Type) != null || EnumType(left.Type)))
                return new(s, Types.Boolean, "!=", [left, right]);
            var relation = Relation(code);
            if (relation != null)
            {
                bool fp = Floating(left.Type) || Floating(right.Type);
                bool unordered = fp && s.OpCode.Name.Contains(".un", StringComparison.Ordinal) && relation is not ("==" or "!=");
                return new(s, Types.Boolean, unordered ? Opposite(relation) : relation, [left, right], unordered);
            }
            string? math = code switch
            {
                Code.Add or Code.Add_Ovf or Code.Add_Ovf_Un => "+",
                Code.Sub or Code.Sub_Ovf or Code.Sub_Ovf_Un => "-",
                Code.Mul or Code.Mul_Ovf or Code.Mul_Ovf_Un => "*",
                Code.Div or Code.Div_Un => "/",
                Code.Rem or Code.Rem_Un => "%",
                _ => null
            };
            var a = Numeric(left.Type);
            var b = Numeric(right.Type);
            if (math == null) return Bitwise(s, left, right, a, b);
            var result = CommonNumeric(a, b, left, right);
            return result == null ? null : new(s, result, math, [left, right]);
        }

        private TypeReference? Numeric(TypeReference type) => type.MetadataType switch
        {
            MetadataType.SByte or MetadataType.Byte or MetadataType.Char or MetadataType.Int16 or MetadataType.UInt16 => Types.Int32,
            MetadataType.Int32 or MetadataType.UInt32 or MetadataType.Int64 or MetadataType.UInt64 or
                MetadataType.Single or MetadataType.Double => type,
            _ => null
        };

        private static bool Floating(TypeReference t) => t.MetadataType is MetadataType.Single or MetadataType.Double;
        private static string Opposite(string op) => op switch
        {
            "==" => "!=", "!=" => "==", ">" => "<=", ">=" => "<", "<" => ">=", "<=" => ">",
            _ => throw new ArgumentOutOfRangeException(nameof(op))
        };

        private static string? Relation(Code code) => code switch
        {
            Code.Ceq or Code.Beq or Code.Beq_S => "==",
            Code.Bne_Un or Code.Bne_Un_S => "!=",
            Code.Cgt or Code.Cgt_Un or Code.Bgt or Code.Bgt_S or Code.Bgt_Un or Code.Bgt_Un_S => ">",
            Code.Clt or Code.Clt_Un or Code.Blt or Code.Blt_S or Code.Blt_Un or Code.Blt_Un_S => "<",
            Code.Ble or Code.Ble_S or Code.Ble_Un or Code.Ble_Un_S => "<=",
            Code.Bge or Code.Bge_S or Code.Bge_Un or Code.Bge_Un_S => ">=",
            _ => null
        };

        internal static string? DecimalOperator(string name) => name switch
        {
            "op_Addition" => "+", "op_Subtraction" => "-", "op_Multiply" => "*", "op_Division" => "/",
            "op_Modulus" => "%", "op_UnaryNegation" => "-", "op_Equality" => "==", "op_Inequality" => "!=",
            "op_GreaterThan" => ">", "op_LessThan" => "<", "op_GreaterThanOrEqual" => ">=",
            "op_LessThanOrEqual" => "<=", _ => null
        };
    }
}
