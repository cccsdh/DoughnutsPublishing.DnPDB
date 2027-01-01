namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Calculating with numeric, where PostgreSQL has its own rules for how many decimals a result has.</summary>
internal static class PostgreSqlMath
{
    /// <summary>The cube root. The library of Linux gives 3.0000000000000004 for 27.</summary>
    public static double Cbrt(double v) => Math.Cbrt(v) is var root && Math.Round(root) is var whole && whole * whole * whole == v ? whole : root;

    private static DnpDbException Zero() => Err.Make("22012", "Division by zero.");
    private static DnpDbException TooLarge() => Err.Make("22003", "The result is out of range for numeric.");

    // PostgreSQL keeps four digits together. This gives the place of the first such group, and its value.
    private static (int Weight, int First) Group(decimal d)
    {
        d = Math.Abs(d);
        if (d == 0) return (0, 0);
        var weight = 0;
        while (d >= 10000) { d /= 10000; weight++; }
        while (d < 1) { d *= 10000; weight--; }
        return (weight, (int)d);
    }

    private static decimal Rounded(decimal d, int scale) => Convert.Rescale(d, Math.Clamp(scale, 0, 28));

    // As many decimals as fit
    private static decimal Shown(decimal d, int scale)
    {
        var digits = Math.Abs(decimal.Truncate(d)) is var whole && whole == 0 ? 0 : whole.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        return Rounded(d, Math.Min(scale, 28 - digits));
    }

    public static decimal Divide(decimal a, decimal b)
    {
        if (b == 0) throw Zero();
        var ((w1, f1), (w2, f2)) = (Group(a), Group(b));
        var weight = w1 - w2 - (f1 <= f2 ? 1 : 0);
        return Shown(a / b, Math.Max(Math.Max(16 - weight * 4, 0), Math.Max(a.Scale, b.Scale)));
    }

    public static decimal Remainder(decimal a, decimal b)
    {
        if (b == 0) throw Zero();
        return Rounded(a % b, Math.Max(a.Scale, b.Scale));
    }

    public static decimal Sqrt(decimal d)
    {
        if (d < 0) throw Err.Make("2201F", "The square root of a negative number does not exist.");
        if (d == 0) return Rounded(0, 15);
        var x = (decimal)Math.Sqrt((double)d);
        for (var i = 0; i < 4; i++) x = (x + d / x) / 2;
        var weight = Group(d).Weight;
        // At least 16 digits that count
        return Shown(x, Math.Max(17 - (weight + 1) * 2, d.Scale));
    }

    private const decimal E = 2.7182818284590452353602874714m, Ln10 = 2.3025850929940456840179914547m;

    public static decimal Exp(decimal x)
    {
        if (x > 66.5m) throw TooLarge();
        if (x < -66.5m) return 0;
        var whole = decimal.Truncate(x);
        var part = x - whole;
        decimal sum = 1, term = 1;
        for (var i = 1; i < 60 && term != 0; i++) { term = term * part / i; sum += term; }
        var power = 1m;
        for (var i = 0; i < Math.Abs(whole); i++) power = whole > 0 ? power * E : power / E;
        return sum * power;
    }

    public static decimal Ln(decimal x)
    {
        if (x <= 0) throw Err.Make("2201E", x == 0 ? "There is no logarithm of zero." : "There is no logarithm of a negative number.");
        var tens = 0;
        while (x > 3) { x /= 10; tens++; }
        while (x < 0.3m) { x *= 10; tens--; }
        // ln x = 2 artanh((x - 1) / (x + 1))
        var y = (x - 1) / (x + 1);
        decimal square = y * y, term = y, sum = 0;
        for (var i = 1; i < 400 && term != 0; i += 2) { sum += term / i; term *= square; }
        return 2 * sum + tens * Ln10;
    }

    public static decimal LnShown(decimal x)
    {
        var y = Ln(x);
        return Shown(y, Math.Max(16 - Digits(y), x.Scale));
    }

    public static decimal ExpShown(decimal x) => Exp(x) is var y ? Shown(y, Math.Max(16 - Digits(y), x.Scale)) : 0;

    public static decimal Log(decimal b, decimal x)
    {
        var y = Ln(x) / Ln(b);
        // What is a whole number should be one
        if (Math.Abs(y - decimal.Round(y)) < 1e-24m) y = decimal.Round(y);
        return Shown(y, Math.Max(16 - Digits(y), Math.Max(b.Scale, x.Scale)));
    }

    // How many digits stand before the point, less one
    private static int Digits(decimal d)
    {
        d = Math.Abs(d);
        if (d == 0) return 0;
        var n = 0;
        while (d >= 10) { d /= 10; n++; }
        while (d < 1) { d *= 10; n--; }
        return n;
    }

    public static decimal Power(decimal x, decimal y)
    {
        if (x == 0 && y < 0) throw Err.Make("2201F", "Zero raised to a negative power is undefined.");
        if (x < 0 && y != decimal.Truncate(y)) throw Err.Make("2201F", "A negative number raised to a power that is not whole has a complex result.");
        try
        {
            decimal result;
            if (y == decimal.Truncate(y) && Math.Abs(y) <= 1000)
            {
                result = 1;
                var (n, square) = ((int)Math.Abs(y), x);
                while (n > 0) { if ((n & 1) == 1) result *= square; n >>= 1; if (n > 0) square *= square; }
                if (y < 0) result = 1 / result;
            }
            else result = x == 0 ? 0 : Exp(y * Ln(x));
            return Shown(result, Math.Max(16 - Digits(result), Math.Max(x.Scale, y.Scale)));
        }
        catch (OverflowException) { throw TooLarge(); }
    }

    public static SqlValue Calculate(BinOp op, in SqlValue a, in SqlValue b)
    {
        decimal x = a.AsDecimal, y = b.AsDecimal;
        try
        {
            return SqlValue.Dec(op switch { BinOp.Add => x + y, BinOp.Sub => x - y, BinOp.Mul => x * y, _ => Divide(x, y) });
        }
        catch (OverflowException) { throw TooLarge(); }
    }
}
