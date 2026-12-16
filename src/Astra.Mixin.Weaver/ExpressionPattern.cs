using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Astra.Mixin.Patterns;

// Shared by Roslyn and the weaver. Parse a closed grammar, never compile or evaluate user text.
internal sealed record ExpressionPattern(string Text, ExpressionPattern.Term Root)
{
    internal const string Prefix = "Expression ";
    internal enum Form { Name, Number, Member, Call, Unary, Binary }
    internal sealed record Term(Form Kind, string Token, Term? Receiver, params Term[] Inputs)
    {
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

    public static bool TryParse(string? input, [NotNullWhen(true)] out ExpressionPattern? pattern, out string error)
    {
        pattern = null;
        error = "Use a single expression of 1 to 512 characters on one line.";
        if (input == null || input.Length > 512 || string.IsNullOrWhiteSpace(input) ||
            input.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))
            return false;
        try
        {
            var parser = new Parser(input);
            pattern = new(input.Trim(), parser.Read());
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

        public Term Read()
        {
            var result = Compare(0);
            Space();
            if (_position != text.Length) throw Invalid("Unexpected token");
            if (result.Kind is Form.Name or Form.Number)
                throw Invalid("Select an operation, field or call instead of a bare name or constant");
            return result;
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
            if (Take('('))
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
            if (Current != '_' && !char.IsLetter(Current)) throw Invalid("Expected a name or number");
            while (Current == '_' || char.IsLetterOrDigit(Current)) _position++;
            string name = text[start.._position];
            if (!Take('(')) return new(receiver == null ? Form.Name : Form.Member, name, receiver);
            var args = new List<Term>();
            if (!Take(')'))
            {
                do { args.Add(Compare(depth + 1)); } while (Take(','));
                if (!Take(')')) throw Invalid("Missing ')' after the call arguments");
            }
            return new(Form.Call, name, receiver, args.ToArray());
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
