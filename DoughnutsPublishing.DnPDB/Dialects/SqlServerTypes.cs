namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Which types of SQL Server go together, and what comes out.</summary>
internal static class SqlServerTypes
{
    public const int Digits = 38;

    public static readonly SqlType
        Money = new(SqlTypeCode.Numeric, 19, 4) { Variant = Variant.Money }, DateTime = new(SqlTypeCode.Timestamp, -1, 3) { Variant = Variant.DateTime },
        Bit = new(SqlTypeCode.Boolean) { Variant = Variant.Bit }, NVarChar = SqlType.VarChar with { Variant = Variant.National }, Json = SqlType.VarChar with { Variant = Variant.Json };

    public static bool IsMoney(SqlType t) => t.Variant is Variant.Money or Variant.SmallMoney;
    public static bool IsDateTime(SqlType t) => t.Variant is Variant.DateTime or Variant.SmallDateTime;
    private static bool IsBit(SqlType t) => t.Code == SqlTypeCode.Boolean;
    private static bool IsUnicode(SqlType t) => t.IsString && t.Variant is Variant.National or Variant.Json && t.IsString;

    // The type with the higher rank wins
    private static int Rank(SqlType t) => t.Code switch
    {
        SqlTypeCode.TimestampTz => 90, SqlTypeCode.Timestamp => t.Variant switch { Variant.DateTime => 88, Variant.SmallDateTime => 87, _ => 89 }, SqlTypeCode.Date => 86, SqlTypeCode.Time => 85,
        SqlTypeCode.Double => 80, SqlTypeCode.Real => 79, SqlTypeCode.DecFloat => 78, SqlTypeCode.Numeric => t.Variant switch { Variant.Money => 76, Variant.SmallMoney => 75, _ => 77 },
        SqlTypeCode.BigInt => 74, SqlTypeCode.Integer => 73, SqlTypeCode.SmallInt => 72, SqlTypeCode.TinyInt => 71, SqlTypeCode.Boolean => 70,
        SqlTypeCode.Uuid => 60, SqlTypeCode.Clob or SqlTypeCode.VarChar or SqlTypeCode.Char => 50, SqlTypeCode.Blob or SqlTypeCode.VarBinary or SqlTypeCode.Binary => 40, _ => 0
    };

    /// <summary>The type that holds values of both; null when there is none.</summary>
    public static SqlType? Common(SqlType a, SqlType b)
    {
        if (a == b || b.IsNull) return a;
        if (a.IsNull) return b;
        if (Rank(a) == 0 || Rank(b) == 0) return SqlType.Common(a, b);
        if (Rank(a) < Rank(b)) (a, b) = (b, a);
        if (!Implicit(b, a)) return null;
        if (a.IsString && b.IsString)
        {
            var type = SqlType.Common(a, b)!;
            return IsUnicode(a) || IsUnicode(b) ? type with { Variant = Variant.National } : type;
        }
        if (a.IsBinary && b.IsBinary) return SqlType.Common(a, b);
        // How long the text of another type can be is not worth knowing
        if (a.IsString) return a with { Code = SqlTypeCode.VarChar, Length = -1 };
        if (a.IsDecimal && a.Variant == Variant.None && (b.IsNumber || IsBit(b)))
        {
            var (x, y) = (Exact(a), Exact(b));
            if (x.Length < 0 || y.Length < 0) return SqlType.Numeric;
            var scale = Math.Max(x.Scale, y.Scale);
            return new SqlType(SqlTypeCode.Numeric, Math.Min(Digits, Math.Max(x.Length - x.Scale, y.Length - y.Scale) + scale), scale);
        }
        return a.IsDateTime && b.IsDateTime && a.Variant == Variant.None ? a with { Scale = Math.Max(a.Scale, b.Scale) } : a;
    }

    /// <summary>A number as a decimal with its digits; those of a whole number that is written in the statement are counted.</summary>
    public static SqlType Exact(SqlType t, X? x = null) => t.Code switch
    {
        SqlTypeCode.Integer when x is XConst { Value.Kind: Kind.Integer } c => new(SqlTypeCode.Numeric, Math.Max(1, Math.Abs(c.Value.Bits).ToString().Length)),
        SqlTypeCode.BigInt => new(SqlTypeCode.Numeric, 19), SqlTypeCode.Integer => new(SqlTypeCode.Numeric, 10), SqlTypeCode.SmallInt => new(SqlTypeCode.Numeric, 5),
        SqlTypeCode.TinyInt => new(SqlTypeCode.Numeric, 3), SqlTypeCode.Boolean => new(SqlTypeCode.Numeric, 1), SqlTypeCode.DecFloat => SqlType.Numeric, _ => t
    };

    /// <summary>The type of a sum, product and so on.</summary>
    public static SqlType Result(string op, X l, X r)
    {
        SqlType a = l.Type.IsNull ? r.Type : l.Type, b = r.Type.IsNull ? l.Type : r.Type;
        if (a.IsNull) return SqlType.Integer;
        var high = Rank(a) >= Rank(b) ? a : b;
        if (IsBit(high)) return SqlType.Integer;
        if (high.IsFloat || high.IsInteger || IsMoney(high)) return high with { Length = high.IsInteger ? -1 : high.Length };
        SqlType x = Exact(a, l), y = Exact(b, r);
        if (x.Length < 0 || y.Length < 0) return SqlType.Numeric;
        int p1 = x.Length, s1 = x.Scale, p2 = y.Length, s2 = y.Scale;
        var (p, s) = op switch
        {
            "*" => (p1 + p2 + 1, s1 + s2),
            "/" => (p1 - s1 + s2 + Math.Max(6, s1 + p2 + 1), Math.Max(6, s1 + p2 + 1)),
            "%" => (Math.Min(p1 - s1, p2 - s2) + Math.Max(s1, s2), Math.Max(s1, s2)),
            _ => (Math.Max(p1 - s1, p2 - s2) + Math.Max(s1, s2) + 1, Math.Max(s1, s2))
        };
        // Too many digits: decimals make room for the whole part, down to 6
        if (p > Digits) (p, s) = (Digits, Math.Min(s, Math.Max(Digits - (p - s), Math.Min(s, 6))));
        return new SqlType(SqlTypeCode.Numeric, Math.Max(p, 1), s);
    }

    /// <summary>Whether a value becomes one of another type without being asked.</summary>
    public static bool Implicit(SqlType from, SqlType to)
    {
        if (from.IsNull || to.IsNull || from.Code == to.Code) return true;
        if (from.IsString) return !to.IsBinary && !to.IsInterval;
        if (from.IsNumber || IsBit(from)) return to.IsNumber || IsBit(to) || to.IsString || IsDateTime(to) || to.IsBinary && !from.IsFloat;
        if (from.IsDateTime) return to.IsString || to.IsDateTime && (from.Code, to.Code) is not ((SqlTypeCode.Date, SqlTypeCode.Time) or (SqlTypeCode.Time, SqlTypeCode.Date));
        if (from.IsBinary) return to.IsBinary || to.IsString || to.IsInteger || IsBit(to) || to.IsDecimal || to.Code == SqlTypeCode.Uuid;
        return from.Code == SqlTypeCode.Uuid ? to.IsString || to.IsBinary : from.Code == SqlTypeCode.Json && to.IsString;
    }

    /// <summary>Whether CAST and CONVERT can.</summary>
    public static bool Explicit(SqlType from, SqlType to) =>
        Implicit(from, to) || from.IsString && to.IsBinary || IsDateTime(from) && (to.IsNumber || IsBit(to)) || from.IsBinary && IsDateTime(to) || from.IsDateTime && to.IsBinary || Convert.CanCast(from, to) && (from.IsInterval || to.IsInterval);

    /// <summary>Whether a conversion can change a value.</summary>
    public static bool Changes(SqlType from, SqlType to)
    {
        if (from.IsNull || to.IsNull) return false;
        if (from.Kind != to.Kind) return true;
        if (to.IsString || to.IsBinary) return to.Code is SqlTypeCode.Char or SqlTypeCode.Binary ? from != to : to.Length >= 0 && (from.Length < 0 || from.Length > to.Length);
        if (to.Code == SqlTypeCode.Numeric) return to.Length >= 0 && (from.Length < 0 || from.Scale != to.Scale || from.Length > to.Length || from.Code != to.Code);
        if (to.IsDateTime) return to.Variant != from.Variant || to.Scale < from.Scale;
        return to.IsInteger ? to.Code < from.Code : to.Code == SqlTypeCode.Real && from.Code != to.Code || to.IsInterval;
    }
}
