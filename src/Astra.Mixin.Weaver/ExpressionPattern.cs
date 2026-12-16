using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Astra.Mixin.Patterns;

// Shared by Roslyn and the weaver. Parse a closed grammar, never compile or evaluate user text.
internal sealed record ExpressionPattern(string Text, ExpressionPattern.Term Root, ExpressionPattern.Term Target)
{
    internal const string Prefix = "Expression ";
    internal enum Form { Name, Number, Member, Call, Unary, Binary, Any, String, Cast, Is, IsNot, As, Index, Store, NewArray }
    internal record Symbol(string Id, int? Argument, int? Local, bool HasType, string? Field, string? Method, int? Arity)
    {
        public bool Slot => Argument != null || Local != null;
        public bool TypeOnly => !Slot && Field == null && Method == null;
        public bool Valid => Identifier(Id) && Id is not ("this" or "true" or "false" or "null") &&
            Argument is not (< 0 or > ushort.MaxValue) && Local is not (< 0 or > ushort.MaxValue) &&
            (Argument == null || Local == null) && (Slot || HasType) &&
            (Field == null || !Slot && Method == null && Identifier(Field)) &&
            (Method == null || !Slot && Identifier(Method)) && (Arity == null || Method != null && Arity >= 0);
    }

    internal static bool Identifier(string name) => name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') &&
        name.All(c => char.IsLetterOrDigit(c) || c == '_');

    internal sealed record Term(Form Kind, string Token, Term? Receiver, params Term[] Inputs)
    {
        public Symbol? Binding { get; init; }
        public bool Captured { get; init; }
        public bool Operation => Kind is not (Form.Name or Form.Number or Form.Any);
        public bool Comparison => Kind is Form.Is or Form.IsNot || Kind == Form.Binary && Token is "==" or "!=" or "<" or "<=" or ">" or ">=";
        public string? Path => Kind switch
        {
            Form.Name => Token,
            Form.Member when Receiver?.Path is string owner => owner + "." + Token,
            _ => null
        };
    }

    public static bool ConflictingOption(string name) =>
        name is "Kind" or "StringArg" or "StringArgIndex" or "CallParameterTypes" or "CallGenericArguments";

    public static bool TryParse(string? input, [NotNullWhen(true)] out ExpressionPattern? pattern, out string error,
        IEnumerable<Symbol>? symbols = null, bool report = false)
    {
        pattern = null;
        error = "Use a single expression of 1 to 512 characters on one line.";
        if (input == null || input.Length > (report ? 6144 : 512) || string.IsNullOrWhiteSpace(input) ||
            input.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))
            return false;
        try
        {
            var parser = new Parser(input.Trim(), report);
            if (symbols != null)
                foreach (var symbol in symbols) parser.Define(symbol);
            pattern = parser.Read();
            error = "";
            return true;
        }
        catch (FormatException e)
        {
            error = e.Message;
            return false;
        }
    }

    private sealed class Parser(string text, bool report)
    {
        private int _position;
        private int _terms;
        private Term? _capture;
        private Dictionary<string, Symbol>? _symbols;
        private HashSet<string>? _used;
        private List<(int Start, int Length, string Name)>? _edits;

        public void Define(Symbol symbol)
        {
            _symbols ??= new(StringComparer.Ordinal);
            if (!symbol.Valid || !_symbols.TryAdd(symbol.Id, symbol))
                throw new FormatException($"Invalid or repeated Definition '{symbol.Id}'. Specify one argument, local, type or member with its declaring type.");
        }
        private char Current => _position == text.Length ? '\0' : text[_position];
        private FormatException Invalid(string reason) => new($"{reason} (column {_position + 1}).");
        private void Space() { while (char.IsWhiteSpace(Current)) _position++; }
        private bool Take(char c)
        {
            Space();
            if (Current != c) return false;
            _position++;
            return true;
        }

        public ExpressionPattern Read()
        {
            var result = Compare(0);
            if (Take('='))
            {
                if (result.Kind != Form.Index || result.Captured)
                    throw Invalid("Only an array element can be a write target");
                result = new(Form.Store, "=", result.Receiver, [.. result.Inputs, Compare(0)]);
            }
            Space();
            if (_position != text.Length) throw Invalid("Unexpected token");
            if (!result.Operation)
                throw Invalid("Select an operation, field or call instead of a bare name or constant");
            if (_symbols != null)
                foreach (var id in _symbols.Keys)
                    if (_used?.Contains(id) != true) throw Invalid($"Unused Definition '{id}'");
            // Store deployed member names and numeric slots in the portable selector.
            var description = text;
            if (_edits != null)
            {
                var rewritten = new System.Text.StringBuilder(text);
                for (int i = _edits.Count - 1; i >= 0; i--)
                {
                    var edit = _edits[i];
                    rewritten.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Name);
                }
                description = rewritten.ToString();
                if (description.Length > 6144) throw Invalid("Expanded expression is too long");
            }
            return new(description, result, _capture ?? result);
        }

        // Precedence climbing keeps shifts, comparisons and bitwise operators in
        // C# order. Short-circuit operators are control flow, never bitwise matches.
        private Term Compare(int depth, int min = 1)
        {
            if (depth > 16) throw Invalid("Too many nested expressions");
            var value = Atom(depth);
            while (true)
            {
                Space();
                ReadOnlySpan<char> tail = text.AsSpan(_position);
                string op = tail switch
                {
                    ['&', '&', ..] or ['|', '|', ..] => throw Invalid("Short-circuit expressions cross branches"),
                    ['>', '>', '>', ..] => ">>>",
                    ['>', '>', ..] => ">>", ['<', '<', ..] => "<<",
                    ['<', '=', ..] => "<=", ['>', '=', ..] => ">=",
                    ['=', '=', ..] => "==", ['!', '=', ..] => "!=",
                    _ when Word("is") => "is", _ when Word("as") => "as",
                    _ => Current.ToString()
                };
                int precedence = op switch
                {
                    "|" => 1, "^" => 2, "&" => 3, "==" or "!=" => 4,
                    "<" or "<=" or ">" or ">=" or "is" or "as" => 5,
                    "<<" or ">>" or ">>>" => 6, "+" or "-" => 7, "*" or "/" or "%" => 8, _ => 0
                };
                if (precedence < min) return value;
                _position += op.Length;
                if (op is "is" or "as")
                {
                    Space();
                    bool negate = op == "is" && Word("not");
                    if (negate) _position += 3;
                    var type = TypeName();
                    value = Typed(op == "as" ? Form.As : negate ? Form.IsNot : Form.Is, type, value);
                }
                else value = new(Form.Binary, op, null, value, Compare(depth, precedence + 1));
            }
        }

        private bool Word(string word) => text.AsSpan(_position).StartsWith(word, StringComparison.Ordinal) &&
            (_position + word.Length == text.Length ||
                text[_position + word.Length] != '_' && !char.IsLetterOrDigit(text[_position + word.Length]));

        private string TypeName()
        {
            Space();
            int start = _position;
            while (true)
            {
                if (Current != '_' && !char.IsLetter(Current)) throw Invalid("Expected a type name");
                while (Current == '_' || char.IsLetterOrDigit(Current)) _position++;
                if (Current != '.') break;
                _position++;
            }
            while (text.AsSpan(_position).StartsWith("[]", StringComparison.Ordinal)) _position += 2;
            return text[start.._position];
        }

        private Term Typed(Form kind, string type, params Term[] inputs)
        {
            var symbol = _symbols?.GetValueOrDefault(type);
            if (symbol != null)
            {
                if (!symbol.TypeOnly) throw Invalid($"Definition '{type}' must name a type");
                (_used ??= []).Add(type);
            }
            return new(kind, type, null, inputs) { Binding = symbol };
        }

        private bool Cast(out string type)
        {
            Space();
            int save = _position;
            type = "";
            if (Current != '_' && !char.IsLetter(Current)) return false;
            try { type = TypeName(); }
            catch (FormatException) { _position = save; return false; }
            if (Take(')'))
            {
                Space();
                if (Current is '(' or '@' or '_' or '$' or '#' or '?' or '~' or '"' or '\'' || char.IsLetterOrDigit(Current))
                    return true;
            }
            _position = save;
            return false;
        }

        private Term[] Indices(int depth)
        {
            var args = new List<Term>();
            do { args.Add(Compare(depth + 1)); } while (Take(','));
            if (!Take(']')) throw Invalid("Missing ']' after array index");
            return args.ToArray();
        }

        private Term StringLiteral()
        {
            int start = _position;
            char quote = text[_position++];
            var value = new System.Text.StringBuilder();
            while (Current != quote)
            {
                if (Current == '\0') throw Invalid("Unterminated string literal");
                char c = text[_position++];
                if (c == '\\')
                {
                    if (Current == '\0') throw Invalid("Missing escape sequence");
                    c = text[_position++] switch
                    {
                        '\\' => '\\', '"' => '"', '\'' => '\'', 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0',
                        _ => throw Invalid("Unsupported escape sequence")
                    };
                }
                value.Append(c);
            }
            _position++;
            var literal = value.ToString();
            if (report)
            {
                if (literal.Length != 71 || !literal.StartsWith("sha256:", StringComparison.Ordinal) ||
                    literal.AsSpan(7).IndexOfAnyExcept("0123456789ABCDEF") >= 0) throw Invalid("Expected a masked literal");
            }
            else
            {
                var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.Unicode.GetBytes(literal));
                (_edits ??= []).Add((start, _position - start, "'sha256:" + Convert.ToHexString(digest) + "'"));
            }
            return new(Form.String, literal, null);
        }

        private Term Atom(int depth)
        {
            if (++_terms > 64 || depth > 16) throw Invalid("Expression is too complex");
            Term value;
            if (Take('~')) return new(Form.Unary, "~", null, Atom(depth + 1));
            if (Take('-'))
            {
                var operand = Atom(depth + 1);
                return operand.Kind == Form.Number && !operand.Token.StartsWith('-')
                    ? operand with { Token = "-" + operand.Token } : new(Form.Unary, "-", null, operand);
            }
            if (Take('@'))
            {
                if (!Take('(')) throw Invalid("Expected @(operation)");
                value = Compare(depth + 1);
                if (!Take(')')) throw Invalid("Missing ')' after capture");
                if (_capture != null || !value.Operation)
                    throw Invalid("Capture one operation with @(...). Use separate handlers for other values");
                _capture = value = value with { Captured = true };
            }
            else if (Take('('))
            {
                if (Cast(out var type)) return Typed(Form.Cast, type, Atom(depth + 1));
                value = Compare(depth + 1);
                if (!Take(')')) throw Invalid("Missing ')'");
            }
            else if (Current is '\'' or '"') value = StringLiteral();
            else if (Word("new"))
            {
                _position += 3;
                string type = TypeName();
                if (!Take('[')) throw Invalid("Expected an array length");
                var dimensions = Indices(depth);
                Space();
                while (text.AsSpan(_position).StartsWith("[]", StringComparison.Ordinal))
                {
                    type += "[]";
                    _position += 2;
                }
                value = Typed(Form.NewArray, type, dimensions);
            }
            else if (char.IsAsciiDigit(Current) || Current == '.')
                return new(Form.Number, Number(), null);
            else value = Part(null, depth);
            while (true)
            {
                if (Take('.')) value = Part(value, depth);
                else if (Take('[')) value = new(Form.Index, "[]", value, Indices(depth));
                else break;
                if (++_terms > 64) throw Invalid("Expression is too complex");
            }
            return value;
        }

        private Term Part(Term? receiver, int depth)
        {
            Space();
            int start = _position;
            if (receiver == null && Current is '$' or '#')
            {
                _position++;
                while (char.IsAsciiDigit(Current)) _position++;
                if (!ushort.TryParse(text.AsSpan(start + 1, _position - start - 1),
                    NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    throw Invalid("Expected a zero-based argument ($0) or local (#0) index");
                return new(Form.Name, text[start.._position], null);
            }
            if (Current == '?') _position++;
            else
            {
                if (Current != '_' && !char.IsLetter(Current)) throw Invalid("Expected a name, wildcard or number");
                while (Current == '_' || char.IsLetterOrDigit(Current)) _position++;
            }
            string name = text[start.._position];
            bool call = Take('(');
            var kind = call ? Form.Call : receiver != null ? Form.Member : name == "?" ? Form.Any : Form.Name;
            var binding = _symbols?.GetValueOrDefault(name);
            if (binding != null)
            {
                var expected = binding.Method != null ? Form.Call : binding.Field != null ? Form.Member : Form.Name;
                if (kind != expected || binding.TypeOnly && Current != '.')
                    throw Invalid($"Definition '{name}' cannot be used here");
                (_used ??= []).Add(name);
                string replacement = binding.Argument is int arg ? FormattableString.Invariant($"${arg}") :
                    binding.Local is int slot ? FormattableString.Invariant($"#{slot}") :
                    binding.Field ?? binding.Method ?? name;
                if (replacement != name) (_edits ??= []).Add((start, name.Length, replacement));
                name = replacement;
            }
            if (!call) return new(kind, name, receiver) { Binding = binding };
            var args = new List<Term>();
            if (!Take(')'))
            {
                do { args.Add(Compare(depth + 1)); } while (Take(','));
                if (!Take(')')) throw Invalid("Missing ')' after the call arguments");
            }
            if (binding?.Arity is int count && count != args.Count)
                throw Invalid($"Definition '{binding.Id}' expects {count} arguments");
            return new(Form.Call, name, receiver, args.ToArray()) { Binding = binding };
        }

        private string Number()
        {
            int start = _position;
            if (Current == '0' && _position + 1 < text.Length && text[_position + 1] is 'x' or 'X')
            {
                _position += 2;
                while (char.IsAsciiHexDigit(Current)) _position++;
                if (!ulong.TryParse(text.AsSpan(start + 2, _position - start - 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                    throw Invalid("Invalid hexadecimal literal");
                return text[start.._position];
            }
            while (char.IsAsciiDigit(Current)) _position++;
            if (Current == '.')
            {
                _position++;
                while (char.IsAsciiDigit(Current)) _position++;
            }
            if (Current is 'E' or 'e')
            {
                _position++;
                if (Current is '-' or '+') _position++;
                while (char.IsAsciiDigit(Current)) _position++;
            }
            var digits = text.AsSpan(start, _position - start);
            if (!double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n))
                throw Invalid("Invalid numeric literal");
            if (Current is 'l' or 'L' && !long.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                throw Invalid("An L suffix requires a 64-bit integer");
            if (Current is 'f' or 'F' or 'd' or 'D' or 'l' or 'L') _position++;
            return text[start.._position];
        }
    }
}
