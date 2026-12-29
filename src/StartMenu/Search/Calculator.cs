using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Doorstep.Search;

/// <summary>
/// Evaluates arithmetic typed into search: + - * / ^, parentheses, postfix % and "mod", functions
/// (sqrt, sin, cos, tan, asin, acos, atan, ln, log, abs, round, floor, ceil) and the constants pi
/// and e. × and ÷ work too. Angles are in degrees, as in the Windows calculator's default. A percentage
/// added or taken off is of what comes before it (200+10% is 220), also as in Windows. Numbers can be
/// written as Windows' regional settings have them ("1.000,5") or with a decimal point.
/// </summary>
internal static partial class Calculator
{
    // Far longer than any sum, and short enough that nested parentheses can't use up the stack.
    private const int MaxLength = 200;

    // 2024-12-28, 2024/12/28, 2024-12, 28/12/2024, 12-28-24: more likely a date than a sum. With
    // spaces or a leading "=" it's a sum.
    [GeneratedRegex(@"^((19|20)\d\d([-/.])\d{1,2}\3\d{1,2}|(19|20)\d\d-(0?[1-9]|1[0-2])|\d{1,2}([-/.])\d{1,2}\6(19|20)\d\d|\d{1,2}-\d{1,2}-\d\d)$")]
    private static partial Regex DatePattern();

    /// <summary>
    /// Returns the answer as shown and as copied (without group separators, which other programs
    /// may not read), or null if the text isn't an expression. A bare number isn't treated as one,
    /// so typing "2023" still searches.
    /// </summary>
    public static (string Shown, string Copied)? TryEvaluate(string text)
    {
        string input = text.Trim();
        if (input.StartsWith('='))
            input = input[1..];
        else if (DatePattern().IsMatch(input))
            return null;
        if (input.Length is 0 or > MaxLength)
            return null;

        var parser = new Parser(input);
        try
        {
            double value = parser.ParseExpression();
            parser.SkipSpace();
            if (!parser.AtEnd || !parser.SawOperation || double.IsNaN(value) || double.IsInfinity(value))
                return null;
            return (Format(value, "#,0.##########"), Format(value, "0.##########"));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string Format(double value, string format)
    {
        if (value == 0)
            return "0"; // Not "-0".
        double abs = Math.Abs(value);
        return abs is >= 1e15 or < 1e-9
            ? value.ToString("G12", CultureInfo.CurrentCulture)
            : Math.Round(value, 10).ToString(format, CultureInfo.CurrentCulture);
    }

    // Rounding errors where the answer is 0: 0.1+0.2-0.3, sin(180).
    private static double Add(double a, double b) => Math.Abs(a + b) < Math.Abs(a) * 1e-14 ? 0 : a + b;
    private static double Trig(double value) => Math.Abs(value) < 1e-15 ? 0 : value;

    private sealed class Parser(string text)
    {
        private int _pos;
        private bool _isPercent; // The term just read is a percentage.
        private readonly NumberFormatInfo _format = CultureInfo.CurrentCulture.NumberFormat;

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
            if (string.Compare(text, _pos, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) != 0)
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
                double sign = Accept("+") ? 1 : Accept("-") || Accept("−") ? -1 : 0;
                if (sign == 0)
                    return value;
                double term = ParseTerm();
                value = Add(value, sign * (_isPercent ? value * term : term));
                SawOperation = true;
            }
        }

        // term := unary (('*' | '/' | 'mod') unary)*
        private double ParseTerm()
        {
            double value = ParseUnary();
            for (;;)
            {
                if (Accept("*") || Accept("×"))
                    value *= ParseUnary();
                else if (Accept("/") || Accept("÷"))
                    value /= ParseUnary();
                else if (Accept("mod"))
                {
                    double divisor = ParseUnary();
                    value -= divisor * Math.Floor(value / divisor);
                }
                else
                    return value;
                SawOperation = true;
                _isPercent = false;
            }
        }

        // unary := ('-' | '+') unary | power   (so -2^2 is -4)
        private double ParseUnary()
        {
            if (Accept("-") || Accept("−"))
                return -ParseUnary();
            if (Accept("+"))
                return ParseUnary();
            return ParsePower();
        }

        // power := postfix ('^' unary)?   (right associative)
        private double ParsePower()
        {
            double value = ParsePostfix();
            if (Accept("^") || Accept("**"))
            {
                SawOperation = true;
                value = Math.Pow(value, ParseUnary());
                _isPercent = false;
            }
            return value;
        }

        private double ParsePostfix()
        {
            double value = ParsePrimary();
            _isPercent = false;
            while (Accept("%"))
            {
                _isPercent = true;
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

            if (ParseNumber() is { } number)
                return number;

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
                    "sin" => Trig(Math.Sin(arg * rad)),
                    "cos" => Trig(Math.Cos(arg * rad)),
                    "tan" => Trig(Math.Sin(arg * rad)) / Trig(Math.Cos(arg * rad)),
                    "asin" => Math.Asin(arg) / rad,
                    "acos" => Math.Acos(arg) / rad,
                    "atan" => Math.Atan(arg) / rad,
                    "ln" => Math.Log(arg),
                    "log" => Math.Log10(arg),
                    "abs" => Math.Abs(arg),
                    "round" => Math.Round(arg, MidpointRounding.AwayFromZero),
                    "floor" => Math.Floor(arg),
                    "ceil" => Math.Ceiling(arg),
                    _ => throw new FormatException(),
                };
            }

            throw new FormatException();
        }

        private bool DigitAt(int index) => index < text.Length && char.IsAsciiDigit(text[index]);

        // Null if there's no number here.
        private double? ParseNumber()
        {
            var number = new StringBuilder(); // As double.Parse takes it.
            void Digits()
            {
                while (DigitAt(_pos))
                    number.Append(text[_pos++]);
            }

            Digits();
            // "1,000": after one to three digits, separators with exactly three digits each. Else
            // it's not a group separator: "1.5" is one and a half in Germany too.
            if (number.Length is >= 1 and <= 3 && number[0] != '0')
                while (IsGroupSeparator(_pos) && DigitAt(_pos + 1) && DigitAt(_pos + 2) && DigitAt(_pos + 3) && !DigitAt(_pos + 4))
                {
                    _pos++;
                    Digits();
                }

            int mark = At(_format.NumberDecimalSeparator) ? _format.NumberDecimalSeparator.Length : At(".") ? 1 : 0;
            if (mark > 0 && (number.Length > 0 || DigitAt(_pos + mark)))
            {
                _pos += mark;
                number.Append('.');
                Digits();
            }
            if (number.Length == 0)
                return null;

            if (At("e") && (DigitAt(_pos + 1) || (_pos + 2 < text.Length && text[_pos + 1] is '-' or '+' && DigitAt(_pos + 2))))
            {
                number.Append(text[_pos++]).Append(text[_pos++]);
                Digits();
            }
            return double.Parse(number.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private bool At(string mark) => string.Compare(text, _pos, mark, 0, mark.Length, StringComparison.OrdinalIgnoreCase) == 0;

        // Windows has special spaces and apostrophes for some languages; people type the plain ones.
        private bool IsGroupSeparator(int index) =>
            index < text.Length && _format.NumberGroupSeparator is [var separator] &&
            (text[index] == separator || (char.IsWhiteSpace(separator) && char.IsWhiteSpace(text[index])) ||
             (separator == '’' && text[index] == '\''));
    }
}
