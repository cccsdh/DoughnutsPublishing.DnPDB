using System.Numerics;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Functions of numbers with all 28 digits, where a double has 16. It calculates with whole numbers that stand for 60 decimals.</summary>
internal static class OracleMath
{
    private const int Places = 60;
    private static readonly BigInteger One = BigInteger.Pow(10, Places);
    private static readonly BigInteger HalfPi = 2 * AtanSmall(One / 5) * 4 - 2 * AtanSmall(One / 239);
    private static readonly BigInteger Pi = 2 * HalfPi;
    private static readonly BigInteger Ln2 = 2 * AtanhSmall(One / 3);

    public static DnpDbException OutOfRange(decimal d) => Err.Make("22003", $"Argument {OracleText.Text(d)} is out of range.").As(1428);

    // ---- Between decimal and 60 decimals

    /// <summary>The digits of a number as if it had 28 decimals.</summary>
    public static BigInteger Whole(decimal d)
    {
        Span<int> parts = stackalloc int[4];
        decimal.GetBits(d, parts);
        var n = (new BigInteger((uint)parts[2]) << 64) + (new BigInteger((uint)parts[1]) << 32) + (uint)parts[0];
        n *= BigInteger.Pow(10, 28 - d.Scale);
        return d < 0 ? -n : n;
    }

    private static BigInteger Fixed(decimal d) => Whole(d) * BigInteger.Pow(10, Places - 28);

    private static decimal Number(BigInteger v)
    {
        var minus = v.Sign < 0;
        if (minus) v = -v;
        if (v.IsZero) return 0;
        var digits = (int)BigInteger.Log10(v) + 1;
        if (digits > Places + 28) throw Err.Make("22003", "numeric overflow").As(1426);
        // 28 digits, of which 28 at most are decimals
        var drop = Math.Max(digits - 28, Places - 28);
        var unit = BigInteger.Pow(10, drop);
        var n = (v + unit / 2) / unit;
        if (drop > Places) n *= BigInteger.Pow(10, drop - Places);
        var d = (decimal)n;
        Span<int> parts = stackalloc int[4];
        decimal.GetBits(d, parts);
        return OracleText.Strip(new decimal(parts[0], parts[1], parts[2], minus, (byte)Math.Max(0, Places - drop)));
    }

    /// <summary>One whole number divided by another.</summary>
    public static decimal Ratio(BigInteger a, BigInteger b) => Number(a * One / b);

    /// <summary>The root of one whole number divided by another.</summary>
    public static decimal RootOfRatio(BigInteger a, BigInteger b) => Number(Root(a * One / b * One));

    private static BigInteger Root(BigInteger n)
    {
        if (n.IsZero) return n;
        var x = BigInteger.One << (int)((n.GetBitLength() + 1) / 2);
        while (true)
        {
            var y = (x + n / x) >> 1;
            if (y >= x) return x;
            x = y;
        }
    }

    private static BigInteger Times(BigInteger a, BigInteger b) => a * b / One;

    // ---- Functions

    public static decimal Sqrt(decimal d) => d < 0 ? throw OutOfRange(d) : Number(Root(Fixed(d) * One));

    public static decimal Exp(decimal d) => Number(Exp(Fixed(d)));

    private static BigInteger Exp(BigInteger x)
    {
        if (x > 70 * One) throw Err.Make("22003", "numeric overflow").As(1426);
        if (x < -140 * One) return 0;
        // e^x = 2^n * e^r
        var n = (int)BigInteger.Divide(x, Ln2);
        var r = x - n * Ln2;
        var (sum, term) = (One, One);
        for (var i = 1; !term.IsZero; i++) sum += term = Times(term, r) / i;
        return n >= 0 ? sum << n : sum >> -n;
    }

    public static decimal Ln(decimal d) => d <= 0 ? throw OutOfRange(d) : Number(Ln(Fixed(d)));

    private static BigInteger Ln(BigInteger x)
    {
        var n = (int)(x.GetBitLength() - One.GetBitLength());
        var m = n >= 0 ? x >> n : x << -n;
        return n * Ln2 + 2 * AtanhSmall((m - One) * One / (m + One));
    }

    public static decimal Log(decimal b, decimal d) =>
        b <= 0 || b == 1 ? throw OutOfRange(b) : d <= 0 ? throw OutOfRange(d) : Number(Ln(Fixed(d)) * One / Ln(Fixed(b)));

    public static decimal Power(decimal x, decimal y)
    {
        if (y == 0) return 1;
        if (x == 0) return y > 0 ? 0 : throw OutOfRange(y);
        var whole = decimal.Truncate(y) == y;
        if (x < 0 && !whole) throw OutOfRange(x);
        var result = Number(Exp(Times(Fixed(y), Ln(Fixed(Math.Abs(x))))));
        return x < 0 && y % 2 != 0 ? -result : result;
    }

    public static decimal Sin(decimal d) => Number(Sin(Fixed(d)));
    public static decimal Cos(decimal d) => Number(Sin(Fixed(d) + HalfPi));
    public static decimal Tan(decimal d) => Number(Sin(Fixed(d)) * One / Sin(Fixed(d) + HalfPi));

    private static BigInteger Sin(BigInteger x)
    {
        x = BigInteger.Remainder(x, 2 * Pi);
        if (x > Pi) x -= 2 * Pi;
        else if (x < -Pi) x += 2 * Pi;
        if (x > HalfPi) x = Pi - x;
        else if (x < -HalfPi) x = -Pi - x;
        var (sum, term, square) = (x, x, Times(x, x));
        for (var i = 2; !term.IsZero; i += 2) sum += term = -Times(term, square) / (i * (i + 1));
        return sum;
    }

    public static decimal Atan(decimal d) => Number(Atan(Fixed(d)));

    public static decimal Atan2(decimal y, decimal x)
    {
        if (x == 0 && y == 0) throw Err.Make("22003", "numeric overflow").As(1426);
        if (x == 0) return Number(y > 0 ? HalfPi : -HalfPi);
        var a = Atan(Fixed(y) * One / Fixed(x));
        return Number(x > 0 ? a : y < 0 ? a - Pi : a + Pi);
    }

    public static decimal Asin(decimal d) => Math.Abs(d) > 1 ? throw OutOfRange(d) : Number(Asin(Fixed(d)));
    public static decimal Acos(decimal d) => Math.Abs(d) > 1 ? throw OutOfRange(d) : Number(HalfPi - Asin(Fixed(d)));

    private static BigInteger Asin(BigInteger x)
    {
        var rest = One - Times(x, x);
        return rest.IsZero ? x.Sign * HalfPi : Atan(x * One / Root(rest * One));
    }

    private static BigInteger Atan(BigInteger x)
    {
        // Twice the arc of half the angle, until the series is short
        var twice = 0;
        while (BigInteger.Abs(x) > One / 10) { x = x * One / (One + Root(One * One + x * x)); twice++; }
        return AtanSmall(x) << twice;
    }

    private static BigInteger AtanSmall(BigInteger x)
    {
        var (sum, power, square) = (x, x, Times(x, x));
        for (var i = 3; !power.IsZero; i += 2) { power = -Times(power, square); sum += power / i; }
        return sum;
    }

    private static BigInteger AtanhSmall(BigInteger x)
    {
        var (sum, power, square) = (x, x, Times(x, x));
        for (var i = 3; !power.IsZero; i += 2) { power = Times(power, square); sum += power / i; }
        return sum;
    }

    public static decimal Sinh(decimal d) => Number((Exp(Fixed(d)) - Exp(-Fixed(d))) / 2);
    public static decimal Cosh(decimal d) => Number((Exp(Fixed(d)) + Exp(-Fixed(d))) / 2);
    public static decimal Tanh(decimal d)
    {
        if (Math.Abs(d) > 69) return Math.Sign(d);
        BigInteger a = Exp(Fixed(d)), b = Exp(-Fixed(d));
        return Number((a - b) * One / (a + b));
    }
}
