using System.Globalization;

namespace Doorstep.Search;

/// <summary>
/// Evaluates arithmetic typed into search: + - * / ^, parentheses, postfix % and "mod", functions
/// (sqrt, sin, cos, tan, asin, acos, atan, ln, log, abs, round, floor, ceil) and the constants pi
/// and e. × and ÷ work too. Angles are in degrees, as in the Windows calculator's default.
/// </summary>
internal static class Calculator
{
    /// <summary>
    /// Returns the formatted answer, or null if the text isn't an expression. A bare number
    /// isn't treated as one, so typing "2023" still searches.
    /// </summary>
    public static string? TryEvaluate(string text)
    {
        string input = text.Trim();
        if (input.StartsWith('='))
            input = input[1..];
        if (input.Length == 0)
            return null;

        var parser = new Parser(input);
        try
        {
            double value = parser.ParseExpression();
            parser.SkipSpace();
            if (!parser.AtEnd || !parser.SawOperation || double.IsNaN(value) || double.IsInfinity(value))
                return null;
            return Format(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string Format(double value)
    {
        if (Math.Abs(value) < 1e-12)
            value = 0;
        double abs = Math.Abs(value);
        if (abs != 0 && (abs >= 1e15 || abs < 1e-9))
            return value.ToString("G12", CultureInfo.CurrentCulture);
        double rounded = Math.Round(value, 10);
        return rounded == Math.Floor(rounded) && abs < 1e15
            ? rounded.ToString("N0", CultureInfo.CurrentCulture)
            : rounded.ToString("#,0.##########", CultureInfo.CurrentCulture);
    }

    private sealed class Parser(string text)
    {
        private int _pos;

        public bool SawOperation { get; private set; }
        public bool AtEnd => _pos >= text.Length;

        public void SkipSpace()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos]))
                _pos++;
        }

        private bool Accept(string token)
        {
            SkipSpace();
            if (string.CompareOrdinal(text, _pos, token, 0, token.Length) != 0)
                return false;
            _pos += token.Length;
            return true;
        }

        // expression := term (('+' | '-') term)*
        public double ParseExpression()
        {
            double value = ParseTerm();
            for (;;)
            {
                if (Accept("+"))
                    value += ParseTerm();
                else if (Accept("-") || Accept("−"))
                    value -= ParseTerm();
                else
                    return value;
                SawOperation = true;
            }
        }

        // term := power (('*' | '/' | 'mod') power)*
        private double ParseTerm()
        {
            double value = ParsePower();
            for (;;)
            {
                if (Accept("*") || Accept("×"))
                    value *= ParsePower();
                else if (Accept("/") || Accept("÷"))
                    value /= ParsePower();
                else if (Accept("mod"))
                {
                    double divisor = ParsePower();
                    value -= divisor * Math.Floor(value / divisor);
                }
                else
                    return value;
                SawOperation = true;
            }
        }

        // power := unary ('^' power)?   (right associative)
        private double ParsePower()
        {
            double value = ParseUnary();
            if (Accept("^") || Accept("**"))
            {
                SawOperation = true;
                return Math.Pow(value, ParsePower());
            }
            return value;
        }

        private double ParseUnary()
        {
            if (Accept("-") || Accept("−"))
            {
                return -ParseUnary();
            }
            if (Accept("+"))
                return ParseUnary();
            return ParsePostfix();
        }

        private double ParsePostfix()
        {
            double value = ParsePrimary();
            while (Accept("%"))
            {
                value /= 100;
                SawOperation = true;
            }
            return value;
        }

        private double ParsePrimary()
        {
            SkipSpace();
            if (Accept("("))
            {
                double inner = ParseExpression();
                if (!Accept(")"))
                    throw new FormatException();
                return inner;
            }

            if (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] == '.'))
            {
                int start = _pos;
                while (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] == '.'))
                    _pos++;
                if (_pos < text.Length && (text[_pos] == 'e' || text[_pos] == 'E') && _pos + 1 < text.Length &&
                    (char.IsDigit(text[_pos + 1]) || text[_pos + 1] is '-' or '+'))
                {
                    _pos += 2;
                    while (_pos < text.Length && char.IsDigit(text[_pos]))
                        _pos++;
                }
                return double.Parse(text.AsSpan(start, _pos - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            if (_pos < text.Length && char.IsLetter(text[_pos]))
            {
                int start = _pos;
                while (_pos < text.Length && char.IsLetter(text[_pos]))
                    _pos++;
                string name = text[start.._pos].ToLowerInvariant();
                // Constants alone don't count as a calculation, so typing "e" still searches.
                switch (name)
                {
                    case "pi":
                        return Math.PI;
                    case "e":
                        return Math.E;
                }

                if (!Accept("("))
                    throw new FormatException();
                double arg = ParseExpression();
                if (!Accept(")"))
                    throw new FormatException();
                SawOperation = true;
                const double rad = Math.PI / 180;
                return name switch
                {
                    "sqrt" => Math.Sqrt(arg),
                    "sin" => Math.Sin(arg * rad),
                    "cos" => Math.Cos(arg * rad),
                    "tan" => Math.Tan(arg * rad),
                    "asin" => Math.Asin(arg) / rad,
                    "acos" => Math.Acos(arg) / rad,
                    "atan" => Math.Atan(arg) / rad,
                    "ln" => Math.Log(arg),
                    "log" => Math.Log10(arg),
                    "abs" => Math.Abs(arg),
                    "round" => Math.Round(arg),
                    "floor" => Math.Floor(arg),
                    "ceil" => Math.Ceiling(arg),
                    _ => throw new FormatException(),
                };
            }

            throw new FormatException();
        }
    }
}
