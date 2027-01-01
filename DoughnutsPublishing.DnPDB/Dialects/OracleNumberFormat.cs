using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The formats of numbers in TO_CHAR and TO_NUMBER, such as 'FM9,990.00'.</summary>
internal sealed class OracleNumberFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, OracleNumberFormat> Known = new();

    // 9 and 0 are digits, and , and G stand between groups
    private readonly string _whole = "", _decimals = "";
    private readonly bool _short, _point, _national, _exponent, _blank, _lower;
    // How the sign is written: S in front, s behind, MI, PR, or nothing for a minus in front
    private readonly string _sign = "";
    private readonly char _currency;
    private readonly int _shift = -1;
    // RN, TM, TME or X
    private readonly string _special = "";

    private static DnpDbException Bad() => Err.Make("22007", "invalid number format model").As(1481);
    private static DnpDbException NoNumber(string text) => Err.Make("22018", $"unable to convert string value '{text}' to a number.").As(1722);

    public static OracleNumberFormat Of(string format)
    {
        if (Known.TryGetValue(format, out var known)) return known;
        if (Known.Count > 1000) Known.Clear();
        return Known[format] = new OracleNumberFormat(format);
    }

    private OracleNumberFormat(string format)
    {
        var f = format.ToUpperInvariant();
        var i = 0;
        if (f.StartsWith("FM")) { _short = true; i = 2; }
        var rest = f[i..];
        if (rest is "RN" or "TM" or "TM9" or "TME") { (_special, _lower) = (rest == "TM9" ? "TM" : rest, char.IsLower(format[i])); return; }
        if (rest.Length > 0 && rest.Trim('0', 'X').Length == 0 && rest.TrimStart('0').Length > 0 && !rest.TrimStart('0').Contains('0'))
        {
            (_special, _whole, _lower) = ("X", rest, format.Contains('x'));
            return;
        }
        StringBuilder whole = new(), decimals = new();
        var after = false;
        for (; i < f.Length; i++)
        {
            switch (f[i])
            {
                case '9' or '0': (after ? decimals : whole).Append(f[i]); break;
                case ',' or 'G' when !after && whole.Length > 0:
                    whole.Append(',');
                    _national |= f[i] == 'G';
                    break;
                case '.' or 'D' when !after && _shift < 0: (after, _point) = (true, true); _national |= f[i] == 'D'; break;
                case 'V' when !after: (after, _shift) = (true, 0); break;
                case '$' when _currency == 0: _currency = '$'; break;
                case 'L' or 'C' or 'U' when _currency == 0: _currency = f[i]; break;
                case 'B' when !_blank: _blank = true; break;
                case 'S' when _sign == "" && whole.Length == 0 && !after: _sign = "S"; break;
                case 'S' when _sign == "" && i == f.Length - 1: _sign = "s"; break;
                case 'M' when _sign == "" && f[i..] == "MI": _sign = "MI"; i++; break;
                case 'P' when _sign == "" && f[i..] == "PR": _sign = "PR"; i++; break;
                case 'E' when !_exponent && string.CompareOrdinal(f, i, "EEEE", 0, 4) == 0: _exponent = true; i += 3; break;
                default: throw Bad();
            }
        }
        (_whole, _decimals) = (whole.ToString(), decimals.ToString());
        if (_shift == 0) (_shift, _whole, _decimals) = (_decimals.Length, _whole + _decimals, "");
        if (_whole.Length + _decimals.Length == 0) throw Bad();
    }

    /// <summary>The decimal sign and what stands between groups, out of 'NLS_NUMERIC_CHARACTERS = '',.'''.</summary>
    public static (char Point, char Group, string? Currency) Signs(string? nls)
    {
        var (point, group, currency) = ('.', ',', (string?)null);
        if (nls == null) return (point, group, currency);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(nls, @"(\w+)\s*=\s*(?:'([^']*)'|(\S+))"))
        {
            var value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            switch (m.Groups[1].Value.ToUpperInvariant())
            {
                case "NLS_NUMERIC_CHARACTERS" when value.Length == 2: (point, group) = (value[0], value[1]); break;
                case "NLS_CURRENCY" or "NLS_ISO_CURRENCY" or "NLS_DUAL_CURRENCY": currency = value; break;
                default: throw Err.Make("22007", $"The NLS parameter {m.Value} is not known here.").As(12702);
            }
        }
        return (point, group, currency);
    }

    public string Write(decimal d, string? nls)
    {
        var (point, separator, currency) = Signs(nls);
        if (!_national) (point, separator) = ('.', ',');
        switch (_special)
        {
            case "TM": return OracleText.Text(d);
            case "TME": return Exponential(d, -1);
            case "RN":
            {
                var n = OracleText.Round(d, 0);
                var roman = n is < 1 or > 3999 ? new string('#', 15) : Roman((int)n);
                return (_lower ? roman.ToLowerInvariant() : roman).PadLeft(_short ? 0 : 15);
            }
            case "X":
            {
                var n = OracleText.Round(d, 0);
                var hex = n < 0 ? null : new System.Numerics.BigInteger(n).ToString("X", Inv).TrimStart('0') is { Length: > 0 } some ? some : "0";
                if (hex == null || hex.Length > _whole.Length) return new string('#', _whole.Length + 1);
                if (_whole[0] == '0') hex = hex.PadLeft(_whole.Length, '0');
                return (_lower ? hex.ToLowerInvariant() : hex).PadLeft(_short ? 0 : _whole.Length + 1);
            }
        }
        var money = _currency == 0 ? "" : currency ?? (_currency == 'C' ? "USD" : "$");
        var room = _currency switch { '\0' => 0, '$' => 1, 'C' => 7, _ => 10 };
        var width = _whole.Length + (_point ? 1 : 0) + _decimals.Length + (_exponent ? 5 : 0) + room + (_sign == "PR" ? 2 : 1);
        string body;
        if (_exponent) body = Exponential(d, _decimals.Length);
        else
        {
            if (_shift > 0) d *= Convert.Power10(_shift);
            var n = Math.Abs(OracleText.Round(d, _decimals.Length));
            var digits = decimal.Truncate(n).ToString(Inv);
            if (digits == "0") digits = "";
            var places = _whole.Count(c => c != ',');
            if (digits.Length > places) return new string('#', width);
            // From the first 0 on, every place has a digit. Without decimals, the last one always has.
            var sb = new StringBuilder();
            var (at, forced) = (0, false);
            foreach (var c in _whole)
            {
                if (c == ',') { if (sb.Length > 0) sb.Append(separator); continue; }
                forced |= c == '0';
                var left = places - at++;
                if (left <= digits.Length) sb.Append(digits[^left]);
                else if (forced || left == 1 && (_decimals.Length == 0 || _short && n == 0 && _decimals.IndexOf('0') < 0)) sb.Append('0');
            }
            if (_blank && digits.Length == 0) return _short ? "" : new string(' ', width);
            if (_point)
            {
                var part = (n - decimal.Truncate(n)).ToString("F" + _decimals.Length, Inv);
                part = _decimals.Length == 0 ? "" : part[(part.IndexOf('.') + 1)..];
                if (_short)
                {
                    var keep = _decimals.LastIndexOf('0') + 1;
                    part = part[..Math.Max(keep, part.TrimEnd('0').Length)];
                }
                sb.Append(point).Append(part);
            }
            body = sb.ToString();
        }
        var minus = d < 0;
        body = body.TrimStart('-');
        // An amount stands right before the number, and the sign before both
        var text = _sign switch
        {
            "S" => (minus ? "-" : "+") + money + body,
            "s" => money + body + (minus ? "-" : "+"),
            "MI" => money + body + (minus ? "-" : _short ? "" : " "),
            "PR" => minus ? $"<{money}{body}>" : _short ? money + body : $" {money}{body} ",
            _ => (minus ? "-" : _short ? "" : " ") + money + body
        };
        return _short ? text : text.PadLeft(width);
    }

    private static string Exponential(decimal d, int decimals)
    {
        if (d == 0) return (decimals > 0 ? "." + new string('0', decimals) : "0") + "E+00";
        var exponent = 0;
        var m = Math.Abs(d);
        while (m >= 10) { m /= 10; exponent++; }
        while (m < 1) { m *= 10; exponent--; }
        if (decimals >= 0 && (m = OracleText.Round(m, decimals)) >= 10) { m /= 10; exponent++; }
        var text = decimals < 0 ? OracleText.Strip(m).ToString(Inv) : m.ToString("F" + decimals, Inv);
        return $"{(d < 0 ? "-" : "")}{text}E{(exponent < 0 ? '-' : '+')}{Math.Abs(exponent):00}";
    }

    private static string Roman(int n)
    {
        var sb = new StringBuilder();
        foreach (var (value, letters) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") })
            for (; n >= value; n -= value) sb.Append(letters);
        return sb.ToString();
    }

    public decimal Read(string text, string? nls)
    {
        var (point, separator, currency) = Signs(nls);
        if (!_national) (point, separator) = ('.', ',');
        var s = text.TrimStart(' ');
        if (_special == "X")
            return s.Length <= _whole.Length && System.Numerics.BigInteger.TryParse("0" + s, NumberStyles.AllowHexSpecifier, Inv, out var n) ? (decimal)n : throw NoNumber(text);
        if (_special == "RN") throw NoNumber(text);
        if (_special != "" || _exponent) return OracleText.TryNumber(s) ?? throw NoNumber(text);
        var minus = false;
        switch (_sign)
        {
            case "MI" when s.EndsWith(' '): s = s[..^1]; break;
            case "MI" or "s": (minus, s) = s.EndsWith('-') || s.EndsWith('+') ? (s[^1] == '-', s[..^1]) : throw NoNumber(text); break;
            case "S": (minus, s) = s.StartsWith('-') || s.StartsWith('+') ? (s[0] == '-', s[1..]) : throw NoNumber(text); break;
            case "PR": if (s.StartsWith('<') && s.EndsWith('>')) (minus, s) = (true, s[1..^1]); else s = s.TrimEnd(' '); break;
            default: if (s.StartsWith('-')) (minus, s) = (true, s[1..]); else if (s.StartsWith('+')) s = s[1..]; break;
        }
        if (_currency != 0 && (currency ?? (_currency == 'C' ? "USD" : "$")) is var money) s = s.StartsWith(money) ? s[money.Length..] : throw NoNumber(text);
        var at = s.IndexOf(point);
        var whole = at < 0 ? s : s[..at];
        // Groups have to be where the format has them, if it has any
        if (_whole.Contains(','))
            for (var i = 1; i <= whole.Length; i++) if (i > _whole.Length || _whole[^i] == ',' != (whole[^i] == separator)) throw NoNumber(text);
        whole = whole.Replace(separator.ToString(), "");
        var decimals = at < 0 ? "" : s[(at + 1)..];
        if (whole.Length + decimals.Length == 0 || !(whole + decimals).All(char.IsAsciiDigit) || whole.TrimStart('0').Length > _whole.Count(c => c != ',') || decimals.Length > _decimals.Length || at >= 0 && !_point)
            throw NoNumber(text);
        var d = decimal.Parse($"0{whole}.{decimals}0", Inv);
        if (_shift > 0) d /= Convert.Power10(_shift);
        return OracleText.Strip(minus ? -d : d);
    }
}
