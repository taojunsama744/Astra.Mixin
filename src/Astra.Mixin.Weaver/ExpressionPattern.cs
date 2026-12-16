using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Astra.Mixin.Patterns;

// Shared by Roslyn and the weaver. Parse a closed grammar, never compile or evaluate user text.
internal sealed record ExpressionPattern(string Text, ExpressionPattern.Term Root, ExpressionPattern.Term Target)
{
    internal const string Prefix = "Expression ";
    internal enum Form { Name, Number, Member, Call, Unary, Binary, Any }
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
        public bool Operation => Kind is Form.Unary or Form.Binary or Form.Member or Form.Call;
        public bool Comparison => Kind == Form.Binary && Token is "==" or "!=" or "<" or "<=" or ">" or ">=";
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
        IEnumerable<Symbol>? symbols = null)
    {
        pattern = null;
        error = "Use a single expression of 1 to 512 characters on one line.";
        if (input == null || input.Length > 512 || string.IsNullOrWhiteSpace(input) ||
            input.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))
            return false;
        try
        {
            var parser = new Parser(input.Trim());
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

    private sealed class Parser(string text)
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
                if (description.Length > 512) throw Invalid("Expanded expression is too long");
            }
            return new(description, result, _capture ?? result);
        }

        private Term Compare(int depth)
        {
            if (depth > 16) throw Invalid("Too many nested expressions");
            var lhs = Add(depth);
            Space();
            if (Current is not ('=' or '!' or '<' or '>')) return lhs;
            char first = text[_position++];
            bool equal = Current == '=';
            if (equal) _position++;
            if (!equal && first is '=' or '!') throw Invalid("Use == or !=");
            return new(Form.Binary, first + (equal ? "=" : ""), null, lhs, Add(depth));
        }

        private Term Add(int depth)
        {
            var value = Multiply(depth);
            while (true)
            {
                Space();
                if (Current is not ('+' or '-')) return value;
                value = new(Form.Binary, text[_position++].ToString(), null, value, Multiply(depth));
            }
        }

        private Term Multiply(int depth)
        {
            var value = Atom(depth);
            while (true)
            {
                Space();
                if (Current is not ('*' or '/' or '%')) return value;
                value = new(Form.Binary, text[_position++].ToString(), null, value, Atom(depth));
            }
        }

        private Term Atom(int depth)
        {
            if (++_terms > 64 || depth > 16) throw Invalid("Expression is too complex");
            Term value;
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
                value = Compare(depth + 1);
                if (!Take(')')) throw Invalid("Missing ')'");
            }
            else if (char.IsAsciiDigit(Current) || Current == '.')
                return new(Form.Number, Number(), null);
            else value = Part(null, depth);
            while (Take('.'))
            {
                if (++_terms > 64) throw Invalid("Expression is too complex");
                value = Part(value, depth);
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
