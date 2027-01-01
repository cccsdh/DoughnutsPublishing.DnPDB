namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>A value of Oracle: a string without characters is NULL, and every number is a NUMBER without zeros at its end.</summary>
internal sealed class XOwn : X
{
    private readonly X _e;
    public XOwn(X e, SqlType type) => (_e, Type, Slots, Volatile, HasSubquery) = (e, type, e.Slots, e.Volatile, e.HasSubquery);
    public override SqlValue Eval(Ctx c)
    {
        var v = _e.Eval(c);
        return v.Kind switch
        {
            Kind.String when v.AsString.Length == 0 => SqlValue.Null,
            Kind.Decimal => SqlValue.Dec(OracleText.Strip(v.AsDecimal)),
            _ => v
        };
    }
    public override string ToString() => _e.ToString()!;
}

/// <summary>How Oracle gives types to values, and what its operators do.</summary>
internal sealed partial class Binder
{
    /// <summary>What Bind gives.</summary>
    private static X ValueOra(X x)
    {
        var t = x.Type;
        if (x is XConst c)
        {
            if (c.Value.Kind == Kind.String && c.Value.AsString.Length == 0) return new XConst(SqlValue.Null, t);
            return t is { IsNumber: true, IsFloat: false, Variant: not Variant.Number } ? new XConst(c.Value, SqlType.Number) : x;
        }
        if (t is { IsNumber: true, IsFloat: false }) return t.Variant == Variant.Number || x is XParam ? x : new XOwn(x, SqlType.Number);
        return t.IsString && x is XCall or XUnary or XCast && t.IsString ? new XOwn(x, t) : x;
    }

    // ---- Conversions

    /// <summary>A value on its way into a column: what does not fit is an error.</summary>
    private X AssignedOra(X x, SqlType to) => to.IsNull || x.Type.IsNull ? x : ToOra(x, to, false);

    // The same, where an error can name the column
    private X IntoOra(X x, ColumnDef c, TableDef? t)
    {
        X made;
        try { made = AssignedOra(x, c.Type); }
        catch (DnpDbException ex) when (ex.Number == 12899) { throw XInto.Named(ex, c, t); }
        return ReferenceEquals(made, x) || made is XConst || t == null || !c.Type.IsString && !c.Type.IsBinary || c.Type.Length < 0 ? made : new XInto(made, c, t);
    }

    /// <summary>One of several values that have to be alike, as in CASE.</summary>
    private X CoerceOra(X x, SqlType type)
    {
        if (x is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, type);
        if (x.Type.IsNull || type.IsNull || x.Type.Kind == type.Kind && (type.Kind is not (Kind.Timestamp or Kind.Double) || x.Type == type)) return x;
        return ToOra(x, type.IsString ? type with { Length = -1, Code = type.Code == SqlTypeCode.Char ? SqlTypeCode.VarChar : type.Code } : type, false);
    }

    /// <summary>A value as a number: strings are read as one.</summary>
    public X NumberOra(X x) => x.Type.IsNumber || x.Type.IsNull ? x : ToOra(x, SqlType.Number, false);

    /// <summary>A value as another type. CAST cuts strings that are too long.</summary>
    public X ToOra(X x, SqlType to, bool cast)
    {
        var from = x.Type;
        if (x is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, to);
        if (from == to || to.IsNull) return x;
        if (from.IsNull) return new XOwn(x, to);
        Func<Ctx, SqlValue, SqlValue>? f = null;
        // Without the session, a literal is converted once, and an index can serve it
        var needsSession = false;
        if (to.IsNumber && (from.IsNumber || from.IsString || from.Code == SqlTypeCode.Boolean)) f = Number(from, to);
        else if (to.IsString && !(from.IsBinary && from.Code == SqlTypeCode.Blob && !cast))
        {
            needsSession = from.IsDateTime;
            if (from.IsString && to.Length < 0) return x.Type.Code == SqlTypeCode.Clob == (to.Code == SqlTypeCode.Clob) ? x : new XOwn(x, to);
            f = (c, v) => Fitted(OracleText.Text(v, from, needsSession ? c.Session.Nls : OracleNls.Usual, needsSession ? c.Zone : TimeZoneInfo.Utc), from, to, cast);
        }
        else if (to.IsBinary && (from.IsString || from.IsBinary))
            f = (_, v) =>
            {
                var bytes = v.Kind == Kind.Binary ? v.AsBytes : OracleText.Bytes(v.AsString);
                return to.Length >= 0 && bytes.Length > to.Length ? cast ? SqlValue.Bytes(bytes[..to.Length]) : throw TooLong(bytes.Length, to) : SqlValue.Bytes(bytes);
            };
        else if (to.IsDateTime && (from.IsString || from.IsDateTime))
        {
            if (from.IsDateTime && from.Kind == to.Kind && !OracleText.IsDate(to) && to.Scale >= Math.Min(from.Scale, 7)) return new XOwn(x, to);
            needsSession = from.IsString || from.Kind != to.Kind;
            f = (c, v) => ToMoment(v, from, to, needsSession ? c : null);
        }
        else if (to.IsInterval && from.IsString)
            f = (_, v) => Convert.Interval(v.AsString.Trim(), to) ?? throw Err.Make("22007", $"'{v.AsString}' is not a valid {OracleText.NameOf(to)}.").As(1867);
        else if (to.IsInterval && from.Code == to.Code) f = (_, v) => Convert.Cast(v, to);
        else if (to.Code == SqlTypeCode.Boolean && (from.IsString || from.IsNumber)) f = (_, v) => v.Kind == Kind.String ? OracleText.Boolean(v.AsString) : SqlValue.Bool(v.AsDecimal != 0);
        else if (to.Code == SqlTypeCode.Json && from.IsString) f = (_, v) => OracleJson.Read(v.AsString);
        if (from.Code == SqlTypeCode.Json && to.Code != SqlTypeCode.Json) f = (_, v) => OracleJson.Plain(v, to);
        if (f == null) throw Err.Make("42804", $"expression is of data type {OracleText.NameOf(from)}, which is incompatible with expected data type {OracleText.NameOf(to)}").As(932);
        var call = new XCall($"{to}", to, [x], (c, v) => f(c, v[0]));
        return needsSession ? call : Constant(call);

        static Func<Ctx, SqlValue, SqlValue> Number(SqlType from, SqlType to) => to.Code switch
        {
            SqlTypeCode.Real => (_, v) => SqlValue.Dbl((float)Double(v)),
            SqlTypeCode.Double => (_, v) => SqlValue.Dbl(Double(v)),
            _ => (_, v) => OracleText.Fit(v.Kind switch { Kind.String => OracleText.Number(v.AsString).AsDecimal, Kind.Boolean => v.IsTrue ? 1 : 0, _ => v.AsDecimal }, to)
        };
        static double Double(in SqlValue v) => v.Kind == Kind.String
            ? double.TryParse(v.AsString, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : throw Err.Make("22018", $"unable to convert string value '{v.AsString}' to a number.").As(1722)
            : v.Kind == Kind.Boolean ? v.IsTrue ? 1 : 0 : v.AsDouble;
    }

    private static DnpDbException TooLong(int length, SqlType to) => Err.Make("22001", $"value too large (actual: {length}, maximum: {to.Length})").As(12899);

    /// <summary>A string as a column or CAST of the type holds it.</summary>
    private static SqlValue Fitted(string s, SqlType from, SqlType to, bool cast)
    {
        if (to.Length >= 0 && to.Code != SqlTypeCode.Clob)
        {
            var length = OracleText.LengthOf(s, to);
            if (length > to.Length)
            {
                if (!cast) throw TooLong(length, to);
                if (!from.IsString) throw Err.Make("22001", $"The value does not fit in {OracleText.NameOf(to)}.").As(from.IsDateTime ? 1801 : 25137);
                while (s.Length > to.Length || OracleText.LengthOf(s, to) > to.Length) s = s[..^1];
            }
            else if (to.Code == SqlTypeCode.Char && s.Length > 0) s = s.PadRight(s.Length + to.Length - length);
        }
        return s.Length == 0 ? SqlValue.Null : SqlValue.Str(s);
    }

    /// <summary>A DATE or TIMESTAMP out of another or a string, which has the format of the session.</summary>
    private static SqlValue ToMoment(in SqlValue v, SqlType from, SqlType to, Ctx? c)
    {
        long ticks;
        int? offset = null;
        if (v.Kind == Kind.String)
        {
            var nls = c!.Session.Nls;
            (ticks, offset) = OracleFormat.Read(v.AsString, OracleText.IsDate(to) ? nls.Date : to.Code == SqlTypeCode.TimestampTz && to.Variant != Variant.LocalZone ? nls.TimestampTz : nls.Timestamp, Today(c), OracleText.IsDate(to));
        }
        else if (v.Kind == Kind.TimestampTz)
        {
            var local = from.Variant == Variant.LocalZone && c != null ? Convert.ToZone(v, c.Zone) : v;
            (ticks, offset) = (local.LocalTicks, local.OffsetMinutes);
        }
        else ticks = v.Kind == Kind.Date ? v.Bits * TimeSpan.TicksPerDay : v.Bits;
        // A DATE loses its fraction, and a TIMESTAMP is rounded
        ticks = OracleText.IsDate(to) ? ticks - ticks % TimeSpan.TicksPerSecond : RoundTicks(ticks, to.Scale);
        if (to.Code != SqlTypeCode.TimestampTz) return SqlValue.Timestamp(ticks);
        if (offset is not { } o) return Convert.FromLocal(ticks, c!.Zone);
        return SqlValue.TimestampTz(ticks - o * TimeSpan.TicksPerMinute, o);
    }

    private static long RoundTicks(long ticks, int digits)
    {
        if (digits >= 7) return ticks;
        var unit = (long)Convert.Power10(7 - digits);
        return (ticks + unit / 2) / unit * unit;
    }

    /// <summary>What gives a date the parts that a format does not have.</summary>
    public static DateTime Today(Ctx c) => TimeZoneInfo.ConvertTime(c.Now, c.Zone).DateTime;

    // ---- Comparing

    /// <summary>Two values that can be compared: a string becomes what the other side is.</summary>
    private (X, X) MatchOra(X l, X r, int position)
    {
        SqlType a = l.Type, b = r.Type;
        if (a.IsNull || b.IsNull) return (l, r);
        if (a.IsNumber && b.IsNumber) return (l, r);
        if (a.Code == SqlTypeCode.Json && b.Code != SqlTypeCode.Json) return (ToOra(l, Loose(b), false), r);
        if (b.Code == SqlTypeCode.Json && a.Code != SqlTypeCode.Json) return (l, ToOra(r, Loose(a), false));
        if (a.IsString && b.IsString)
        {
            // Only if both are CHAR, blanks at the end do not count. Literals are.
            if (a.Code != SqlTypeCode.Char || b.Code != SqlTypeCode.Char || l is XConst { Value.IsNull: true } || r is XConst { Value.IsNull: true }) return (l, r);
            if (l is XConst && r is XConst) return (Filled(l, 0), Filled(r, 0));
            if (l is XConst) return (Filled(l, b.Length), r);
            if (r is XConst) return (l, Filled(r, a.Length));
            return a.Length == b.Length ? (l, r) : a.Length < b.Length ? (Filled(l, b.Length), r) : (l, Filled(r, a.Length));
        }
        if (a.IsString || b.IsString)
        {
            var other = a.IsString ? b : a;
            // Bytes become hexadecimal digits instead
            if (other.IsBinary) return a.IsString ? (l, ToOra(r, SqlType.VarChar, true)) : (ToOra(l, SqlType.VarChar, true), r);
            if (other.IsNumber || other.IsDateTime || other.IsInterval || other.Code == SqlTypeCode.Boolean)
            {
                if (other.IsNumber && !other.IsFloat) other = SqlType.Number;
                else if (other.Code == SqlTypeCode.Timestamp && !OracleText.IsDate(other)) other = other with { Scale = 9 };
                return a.IsString ? (ToOra(l, other, false), r) : (l, ToOra(r, other, false));
            }
        }
        if (a.IsDateTime && b.IsDateTime)
        {
            if (a.Kind == b.Kind) return (l, r);
            return a.Code == SqlTypeCode.TimestampTz ? (l, ToOra(r, a with { Scale = 9 }, false)) : (ToOra(l, b with { Scale = 9 }, false), r);
        }
        if (a.Code == SqlTypeCode.Json && b.Code == SqlTypeCode.Json) throw Err.Make("42804", "JSON values cannot be compared here. Use JSON_VALUE.", position).As(932);
        if (a.Kind == b.Kind) return (l, r);
        throw Err.Make("42804", $"expression is of data type {OracleText.NameOf(b)}, which is incompatible with expected data type {OracleText.NameOf(a)}", position).As(932);

        static SqlType Loose(SqlType t) => t.IsString ? SqlType.VarChar : t.IsNumber && !t.IsFloat ? SqlType.Number : t;

        // Without the blanks at its end, and then with as many as the other has
        static X Filled(X x, int length) => x is XConst c
            ? new XConst(SqlValue.Str(c.Value.AsString.TrimEnd(' ').PadRight(length)), x.Type)
            : new XCall("PAD", x.Type, [x], (_, v) => SqlValue.Str(v[0].AsString.PadRight(length)));
    }

    // ---- Arithmetic

    /// <summary>What Oracle's operators do. Without a result, the values are as the other dialects take them.</summary>
    private X? ArithmeticOra(BinOp op, ref X l, ref X r, int position)
    {
        SqlType a = l.Type, b = r.Type;
        if (op == BinOp.Concat)
        {
            var clob = a.Code == SqlTypeCode.Clob || b.Code == SqlTypeCode.Clob;
            var length = clob || !a.IsString || !b.IsString || a.Length < 0 || b.Length < 0 ? -1 : a.Length + b.Length;
            var national = a.Variant == Variant.National || b.Variant == Variant.National ? Variant.National : Variant.None;
            // CHAR || CHAR is CHAR
            var code = clob ? SqlTypeCode.Clob : a.Code == SqlTypeCode.Char && b.Code == SqlTypeCode.Char ? SqlTypeCode.Char : SqlTypeCode.VarChar;
            // NULL is like a string without characters
            return new XCall("||", new SqlType(code, length) { Variant = national }, [ToText(l), ToText(r)], (_, v) =>
                v[0].IsNull ? v[1] : v[1].IsNull ? v[0] : SqlValue.Str(v[0].AsString + v[1].AsString), strict: false);
        }
        if (a.IsNull && b.IsNull) return new XConst(SqlValue.Null, SqlType.Number);
        if (a.IsDateTime || b.IsDateTime)
        {
            if (op == BinOp.Add && a.IsDateTime && b.IsDateTime) throw Err.Make("42804", "Two dates cannot be added.", position).As(OracleText.IsDate(a) && OracleText.IsDate(b) ? 975 : 30087);
            if (op == BinOp.Sub && a.IsDateTime && b.IsDateTime) return Between(l, r);
            if (op == BinOp.Add && b.IsDateTime) (l, r, a, b) = (r, l, b, a);
            if (op is BinOp.Add or BinOp.Sub && a.IsDateTime)
            {
                var minus = op == BinOp.Sub;
                if (b.IsInterval) return new XCall(minus ? "-" : "+", OracleText.IsDate(a) ? a : a with { Scale = 9 }, [l, r], (_, v) => Moved(v[0], v[1], minus, OracleText.IsDate(a)));
                // A number is days, and the result a DATE
                return new XCall(minus ? "-" : "+", SqlType.OracleDate, [ToOra(l, SqlType.OracleDate, false), NumberOra(r)], (_, v) =>
                {
                    try
                    {
                        var seconds = decimal.Round(v[1].AsDecimal * 86400, 0, MidpointRounding.AwayFromZero);
                        return SqlValue.Timestamp(new DateTime(v[0].Bits).AddTicks((long)(minus ? -seconds : seconds) * TimeSpan.TicksPerSecond).Ticks);
                    }
                    catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException) { throw Err.Make("22008", "(full) year must be between -4713 and +9999, and not be 0").As(1841); }
                });
            }
            throw Err.Make("42804", $"expression is of data type {OracleText.NameOf(a.IsDateTime ? a : b)}, which is incompatible with expected data type NUMBER", position).As(932);
        }
        if (a.IsInterval || b.IsInterval)
        {
            if (a.IsString || b.IsString) (l, r) = (a.IsString ? NumberOra(l) : l, b.IsString ? NumberOra(r) : r);
            return null;
        }
        (l, r) = (NumberOra(l), NumberOra(r));
        (a, b) = (l.Type, r.Type);
        return new XArith(op, l, r, a.Code == SqlTypeCode.Double || b.Code == SqlTypeCode.Double ? SqlType.Double : a.IsFloat || b.IsFloat ? SqlType.Real : SqlType.Number);
    }

    // Two DATEs are a number of days apart, and everything else an interval
    private X Between(X l, X r)
    {
        if (OracleText.IsDate(l.Type) && OracleText.IsDate(r.Type))
            return new XCall("-", SqlType.Number, [l, r], (_, v) => SqlValue.Dec(OracleText.Strip((decimal)((v[0].Bits - v[1].Bits) / TimeSpan.TicksPerSecond) / 86400)));
        (l, r) = MatchOra(l, r, -1);
        return new XCall("-", new SqlType(SqlTypeCode.IntervalDT, 9, 9, IntervalField.Day, IntervalField.Second), [l, r], (_, v) => DateMath.Between(v[0], v[1]));
    }

    private static SqlValue Moved(in SqlValue v, in SqlValue by, bool minus, bool isDate)
    {
        if (by.Kind == Kind.IntervalYM)
        {
            // Here a month without the day is an error
            var day = new DateTime(v.Kind == Kind.TimestampTz ? v.LocalTicks : v.Bits).Day;
            var moved = DateMath.Shift(v, by, minus);
            return new DateTime(moved.Kind == Kind.TimestampTz ? moved.LocalTicks : moved.Bits).Day == day ? moved : throw Err.Make("22008", "date not valid for month specified").As(1839);
        }
        var result = DateMath.Shift(v, by, minus);
        return isDate ? SqlValue.Timestamp(result.Bits - result.Bits % TimeSpan.TicksPerSecond) : result;
    }
}

/// <summary>A value on its way into a column, which an error names.</summary>
internal sealed class XInto : X
{
    private readonly X _e;
    private readonly ColumnDef _column;
    private readonly TableDef _table;
    public XInto(X e, ColumnDef column, TableDef table) => (_e, _column, _table, Type, Slots, Volatile, HasSubquery) = (e, column, table, e.Type, e.Slots, e.Volatile, e.HasSubquery);

    public override SqlValue Eval(Ctx c)
    {
        try { return _e.Eval(c); }
        catch (DnpDbException ex) when (ex is { Number: 12899, About: null }) { throw Named(ex, _column, _table); }
    }

    public static DnpDbException Named(DnpDbException ex, ColumnDef c, TableDef? t) => t == null ? ex
        : Err.Make(ex.SqlState, ex.Message.Replace("value too large", $"value too large for column \"{t.Schema}\".\"{t.Name}\".\"{c.Name}\""), ex.Position).As(12899).For(t, null, c.Name);

    public override string ToString() => _e.ToString()!;
}
