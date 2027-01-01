namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>How Firebird gives types to values, and what its operators do.</summary>
internal sealed partial class Binder
{
    // ---- Names of columns

    /// <summary>The name of a value without an alias: that of its function or operator.</summary>
    private static string NameFb(Expr e, X x) => e switch
    {
        ColumnExpr { Name: "RDB$DB_KEY" } => "DB_KEY",
        ColumnExpr c => c.Name,
        LiteralExpr => "CONSTANT",
        CastExpr => "CAST",
        BinaryExpr b => b.Op switch { BinOp.Add => "ADD", BinOp.Sub => "SUBTRACT", BinOp.Mul => "MULTIPLY", BinOp.Div => "DIVIDE", BinOp.Concat => "CONCATENATION", _ => "" },
        CaseExpr => "CASE",
        ExtractExpr => "EXTRACT",
        SubqueryExpr => x is XMarked m ? (m.Inner as XSubquery)?.Called ?? "" : (x as XSubquery)?.Called ?? "",
        CollateExpr c => NameFb(c.E, x),
        NextValueExpr n => n.Step == null ? "NEXT_VALUE" : "GEN_ID",
        FunctionExpr { Shown: { } shown } => shown,
        FunctionExpr f => f.Name switch { "CONTAINING" or "STARTING" or "SIMILAR" or "SINGULAR" => "", "CURRENT_USER" => "USER", "CURRENT_ROLE" => "ROLE", "NULLIF" or "IIF" => "CASE", "SUBSTRING SIMILAR" => "SUBSTRING", "CHARACTER_LENGTH" => "CHAR_LENGTH", _ => f.Name },
        _ => ""
    };

    /// <summary>The columns of a table made by a query need names.</summary>
    private static void CheckNamesFb(Query q, string what, int position)
    {
        var body = q.Body;
        while (body is SetBody s) body = s.L;
        if (body is not SelectBody b) return;
        var at = b.Items.FindIndex(i => !i.Star && i.Alias == null && i.E is not (ColumnExpr or SubqueryExpr or null));
        if (at >= 0) throw FirebirdErrors.Wrong($"Invalid command: no column name specified for column number {at + 1} in derived table {what}", position);
    }

    // ---- Conversions

    /// <summary>A value as another type. What does not fit is an error, for CAST as for columns.</summary>
    public X ToFb(X x, SqlType to)
    {
        var from = x.Type;
        if (x is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, to);
        if (from == to || to.IsNull) return x;
        if (from.IsNull) return new XCall("", to, [x], (_, v) => v[0]);
        Func<Ctx, SqlValue, SqlValue>? f = null;
        // Without the session, a literal is converted once, and an index can serve it
        var needsSession = false;
        if (to.IsNumber)
        {
            if (from.IsNumber) { if (Alike(from, to)) return x; f = (_, v) => FirebirdText.Fit(v, to); }
            else if (from.IsString) f = (_, v) => FirebirdText.ReadNumber(v.AsString, to);
            else if (from.IsBinary) f = (_, v) => FirebirdText.ReadNumber(FirebirdText.Write(v, from), to);
        }
        else if (to.IsString)
        {
            if (from.IsString && to.Code != SqlTypeCode.Char && (to.Length < 0 || from.Length >= 0 && from.Length <= to.Length)) return from.Code == to.Code || to.Code == SqlTypeCode.VarChar ? x : new XCall("TEXT", to, [x], (_, v) => v[0]);
            f = (_, v) => FittedFb(FirebirdText.Write(v, from), to);
        }
        else if (to.IsBinary)
        {
            if (from.IsBinary && to.Code != SqlTypeCode.Binary && to.Length < 0) return from.Code == SqlTypeCode.Blob || to.Code == SqlTypeCode.VarBinary ? x : new XCall("BLOB", to, [x], (_, v) => v[0]);
            f = (_, v) =>
            {
                var bytes = v.Kind == Kind.Binary ? v.AsBytes : System.Text.Encoding.UTF8.GetBytes(FirebirdText.Write(v, from));
                if (to.Length >= 0 && bytes.Length > to.Length) throw FirebirdText.Truncated(to.Length, bytes.Length);
                if (to.Code == SqlTypeCode.Binary && bytes.Length < to.Length) Array.Resize(ref bytes, to.Length);
                return SqlValue.Bytes(bytes);
            };
        }
        else if (to.IsDateTime)
        {
            if (from.IsString)
            {
                needsSession = to.Code == SqlTypeCode.TimestampTz || x is not XConst c || c.Value.AsString.AsSpan().ContainsAnyExcept("0123456789-./: ");
                f = (c, v) => FirebirdText.ReadMoment(v.AsString, to, c?.Now ?? DateTimeOffset.UtcNow, c?.Zone ?? TimeZoneInfo.Utc);
            }
            else if (from.IsDateTime && !(from.Code == SqlTypeCode.Time && to.Code == SqlTypeCode.Date) && !(from.Code == SqlTypeCode.Date && to.Code == SqlTypeCode.Time))
            {
                if (from.Code == to.Code) return x;
                needsSession = from.Code is SqlTypeCode.TimestampTz or SqlTypeCode.Time || to.Code == SqlTypeCode.TimestampTz;
                f = (c, v) => MomentFb(v, to, c);
            }
        }
        else if (to.Code == SqlTypeCode.Boolean && from.IsString) f = (_, v) => SqlValue.Bool(FirebirdText.ReadBoolean(v.AsString));
        // The rest fails when it runs, with the text of the value
        f ??= (_, v) => throw FirebirdText.NotConverted(from.Code == SqlTypeCode.Boolean ? "BOOLEAN" : FirebirdText.Write(v, from));
        X call = new XCall(FirebirdText.Declared(to), to, [x], (c, v) => f(c, v[0]));
        if (!needsSession) call = Constant(call);
        return to.IsString ? Marked(call) : call;

        static bool Alike(SqlType a, SqlType b) => a.Code == b.Code && (a.Code != SqlTypeCode.Numeric || a.Scale == b.Scale && FirebirdText.Size(a) <= FirebirdText.Size(b) && !(b.Length <= 4 && b.Variant == Variant.None))
            || a.IsInteger && b.IsInteger && a.Code < b.Code || a.Code == SqlTypeCode.Real && b.Code == SqlTypeCode.Double && false;
    }

    private static SqlValue FittedFb(string s, SqlType to)
    {
        if (to.Code != SqlTypeCode.Clob && to.Length >= 0)
        {
            if (s.Length > to.Length) s = s.AsSpan(to.Length).ContainsAnyExcept(' ') ? throw FirebirdText.Truncated(to.Length, s.Length) : s[..to.Length];
            else if (to.Code == SqlTypeCode.Char) s = s.PadRight(to.Length);
        }
        return SqlValue.Str(s);
    }

    private static SqlValue MomentFb(in SqlValue v, SqlType to, Ctx? c)
    {
        var ticks = v.Kind switch
        {
            Kind.Date => v.Bits * TimeSpan.TicksPerDay,
            Kind.Time => TimeZoneInfo.ConvertTime(c!.Now, c.Zone).Date.Ticks + v.Bits,
            Kind.TimestampTz when to.Code != SqlTypeCode.TimestampTz => Convert.ToZone(v, c!.Zone).LocalTicks,
            _ => v.Bits
        };
        return to.Code switch
        {
            SqlTypeCode.Date => SqlValue.Date(DateOnly.FromDateTime(new DateTime(ticks))),
            SqlTypeCode.Time => SqlValue.Time(ticks % TimeSpan.TicksPerDay),
            SqlTypeCode.Timestamp => SqlValue.Timestamp(ticks),
            _ => Convert.FromLocal(ticks, c!.Zone)
        };
    }

    // ---- Domains and collations

    /// <summary>The type that a domain or the column of a table gives.</summary>
    public SqlType KnownFb(SqlType t)
    {
        if (t.Wanted is not { } w) return t;
        if (w.Column is { Length: > 0 } column)
        {
            var cols = Find<TableDef>(w.Name) is { } table ? ColsOf(table) : Find<ViewDef>(w.Name) is { } view ? ColumnsOf(view) : throw NoTable(root.Catalog, w.Name, w.Pos);
            return Array.Find(cols, c => c.Name == column)?.Type ?? throw Err.Make("42703", $"column {column} does not exist in table/view {w.Name}", w.Pos);
        }
        if (root.Catalog.FindType(_dialect.DefaultSchema, w.Name.Name) is not DomainDef d) throw Err.Make("42704", $"Specified domain or source column {w.Name.Name} does not exist", w.Pos);
        return w.Column != null ? d.Type : d.Type with { Domain = $"{d.Schema}.{d.Name}" };
    }

    private X CastFb(X x, SqlType type)
    {
        var to = KnownFb(type);
        var domain = to.Domain;
        x = ToFb(x, to = to with { Domain = null });
        if (x.Type.Code != to.Code && to.IsString) x = x is XConst k ? new XConst(k.Value, to) : new XCall("CAST", to, [x], (_, v) => v[0]);
        if (domain == null) return x;
        var rules = DomainRules.Of(domain, root);
        return new XCall("CAST AS " + domain, to, [x], (c, v) =>
        {
            try { rules.Check(c, v[0]); }
            catch (DnpDbException ex) when (ex.SqlState is "23502" or "23514") { throw ex.As(335544880); }
            return v[0];
        }, strict: false);
    }

    private XMarked CollatedFb(X x, string collation)
    {
        var how = FirebirdCatalog.VariantOf(collation) ?? (root.Catalog.Duck('L', _dialect.DefaultSchema, collation) is { } own ? Enum.Parse<Variant>(own.Sql) : throw Err.Make("42704", $"COLLATION {collation} is not defined"));
        return new XMarked(x, FirebirdText.MarkOf(how), x.Type with { Variant = how });
    }

    private X FoldedFb(X x, short mark) => x.Type.IsNull ? x : Constant(new XCall("FOLD", SqlType.VarChar, [x], (_, v) => SqlValue.Str(FirebirdText.Folded(v[0].AsString, (mark & SqlValue.Accents) == 0))));

    /// <summary>How a string compares.</summary>
    public static short MarkFb(X x) => x is XMarked m ? m.Mark : x.Type.IsString ? FirebirdText.MarkOf(x.Type.Variant) : SqlValue.Padded;

    // ---- Comparing

    private (X, X) MatchFb(X l, X r)
    {
        SqlType a = l.Type, b = r.Type;
        if (a.IsNull || b.IsNull || a.IsNumber && b.IsNumber || a.Code == b.Code && !a.IsString) return (l, r);
        if (a.IsString && b.IsString)
        {
            // A collation on one side counts for both
            short x = MarkFb(l), y = MarkFb(r);
            if (x == y) return (l, r);
            var mark = x == SqlValue.Padded ? y : x;
            return (Marked(l), Marked(r));

            X Marked(X e) => MarkFb(e) == mark ? e : e is XConst c ? new XConst(c.Value.Marked(mark), c.Type) : new XMarked(e, mark);
        }
        if (a.IsBinary && b.IsBinary) return (l, r);
        if (a.IsString || b.IsString)
        {
            var other = a.IsString ? b : a;
            if (other.IsNumber) other = other.IsFloat ? SqlType.Double : SqlType.DecFloat;
            else if (other.IsBinary) other = SqlType.VarBinary;
            return a.IsString ? (ToFb(l, other), r) : (l, ToFb(r, other));
        }
        if (a.IsDateTime && b.IsDateTime)
        {
            // The one that says more; a DATE and a TIME have nothing in common, and fail
            return a.Code > b.Code ? (l, ToFb(r, a)) : (ToFb(l, b), r);
        }
        return a.Code == SqlTypeCode.Boolean || b.IsNumber ? (l, ToFb(r, a)) : (ToFb(l, b), r);
    }

    // ---- Arithmetic

    private X ArithmeticFb(BinOp op, X l, X r, int position)
    {
        SqlType a = l.Type, b = r.Type;
        if (op == BinOp.Concat)
        {
            if (a.IsBinary || b.IsBinary)
            {
                var large = a.Code == SqlTypeCode.Blob || b.Code == SqlTypeCode.Blob;
                var text = a.Code == SqlTypeCode.Clob || b.Code == SqlTypeCode.Clob;
                if (!text) return new XCall("||", large ? SqlType.Blob : new SqlType(SqlTypeCode.VarBinary, Sum()), [ToFb(l, SqlType.VarBinary), ToFb(r, SqlType.VarBinary)], (_, v) => SqlValue.Bytes([.. v[0].AsBytes, .. v[1].AsBytes]));
            }
            var type = a.Code == SqlTypeCode.Clob || b.Code == SqlTypeCode.Clob ? SqlType.Clob : new SqlType(SqlTypeCode.VarChar, Sum());
            var mark = MarkFb(l) is var m && m != SqlValue.Padded ? m : MarkFb(r);
            return new XMarked(new XCall("||", type, [ToFb(l, SqlType.VarChar), ToFb(r, SqlType.VarChar)], (_, v) => SqlValue.Str(v[0].AsString + v[1].AsString)), mark);
        }
        // What comes from .NET becomes what the other side is
        if (l is XParam && a.IsString) (l, a) = Given(l, b);
        if (r is XParam && b.IsString) (r, b) = Given(r, a);
        if (a.IsString || b.IsString) throw FirebirdErrors.Wrong($"expression evaluation not supported: Strings cannot be {(op switch { BinOp.Mul => "multiplied", BinOp.Div => "divided", _ => "added or subtracted" })} in dialect 3", position);
        if (a.IsDateTime || b.IsDateTime) return MovedFb(op, l, r, position);
        if (!(a.IsNumber || a.IsNull) || !(b.IsNumber || b.IsNull)) throw FirebirdErrors.Wrong($"expression evaluation not supported: Invalid data type for {(op switch { BinOp.Mul => "multiplication", BinOp.Div => "division", _ => "addition or subtraction" })} in dialect 3", position);
        var result = FirebirdText.Result(op, a, b);
        return result.Code is SqlTypeCode.Numeric or SqlTypeCode.BigInt ? new XExact(op, l, r, result) : new XArith(op, l, r, result);

        int Sum() => a.Length < 0 && (a.IsString || a.IsBinary) || b.Length < 0 && (b.IsString || b.IsBinary) ? -1 : Math.Min(FirebirdText.LengthOf(a) + FirebirdText.LengthOf(b), 32765);
        (X, SqlType) Given(X x, SqlType other)
        {
            var type = other.IsNumber ? other.IsFloat ? SqlType.Double : SqlType.DecFloat : other.IsDateTime ? op == BinOp.Sub ? other : SqlType.DecFloat : SqlType.DecFloat;
            return (ToFb(x, type), type);
        }
    }

    // Dates and times: numbers are days, and seconds for a TIME
    private X MovedFb(BinOp op, X l, X r, int position)
    {
        SqlType a = l.Type, b = r.Type;
        DnpDbException No() => FirebirdErrors.Wrong("expression evaluation not supported: Invalid data type in DATE/TIME/TIMESTAMP addition or subtraction", position).As(335544606);
        if (op is not (BinOp.Add or BinOp.Sub)) throw No();
        if (a.IsNull) return new XConst(SqlValue.Null, b);
        if (b.IsNull) return new XConst(SqlValue.Null, a);
        if (a.IsDateTime && b.IsDateTime)
        {
            if (op == BinOp.Add)
            {
                if (a.Code == SqlTypeCode.Time && b.Code == SqlTypeCode.Date) (l, r, a, b) = (r, l, b, a);
                if (a.Code != SqlTypeCode.Date || b.Code != SqlTypeCode.Time) throw No();
                return new XCall("+", FirebirdText.Timestamp, [l, r], (_, v) => SqlValue.Timestamp(v[0].Bits * TimeSpan.TicksPerDay + v[1].Bits));
            }
            if (a.Code == SqlTypeCode.Date && b.Code == SqlTypeCode.Date) return new XCall("-", SqlType.Integer, [l, r], (_, v) => SqlValue.Int(v[0].Bits - v[1].Bits));
            if (a.Code == SqlTypeCode.Time && b.Code == SqlTypeCode.Time)
                return new XCall("-", new SqlType(SqlTypeCode.Numeric, 9, 4), [l, r], (_, v) => SqlValue.Dec(new decimal(v[0].Bits - v[1].Bits) / TimeSpan.TicksPerSecond));
            if (a.Code is SqlTypeCode.Time or SqlTypeCode.Date || b.Code is SqlTypeCode.Time or SqlTypeCode.Date) throw No();
            (l, r) = MatchFb(l, r);
            return new XCall("-", new SqlType(SqlTypeCode.Numeric, 18, 9), [l, r], (_, v) => SqlValue.Dec(decimal.Round(new decimal(v[0].Bits - v[1].Bits) / TimeSpan.TicksPerDay, 9, MidpointRounding.AwayFromZero)));
        }
        if (b.IsDateTime) { if (op == BinOp.Sub) throw No(); (l, r, a, b) = (r, l, b, a); }
        if (!b.IsNumber) throw No();
        var minus = op == BinOp.Sub;
        return new XCall(minus ? "-" : "+", a, [l, r], (_, v) =>
        {
            var by = minus ? -v[1].AsDecimal : v[1].AsDecimal;
            try
            {
                switch (v[0].Kind)
                {
                    case Kind.Date: return SqlValue.Date(v[0].AsDate.AddDays((int)decimal.Round(by, 0, MidpointRounding.AwayFromZero)));
                    case Kind.Time:
                        var time = (v[0].Bits + (long)(decimal.Round(by * 10000, 0, MidpointRounding.AwayFromZero) * FirebirdText.Tick)) % TimeSpan.TicksPerDay;
                        return SqlValue.Time(time < 0 ? time + TimeSpan.TicksPerDay : time);
                    default:
                        var ticks = new DateTime(v[0].Bits).AddTicks((long)decimal.Round(by * 864_000_000, 0, MidpointRounding.AwayFromZero) * FirebirdText.Tick).Ticks;
                        return v[0].Kind == Kind.Timestamp ? SqlValue.Timestamp(ticks) : SqlValue.TimestampTz(ticks, v[0].OffsetMinutes);
                }
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException) { throw Err.Make("22008", "value exceeds the range for valid dates"); }
        });
    }

    private X NegatedFb(X x, int position)
    {
        if (x.Type.IsNull) return x;
        if (!x.Type.IsNumber) throw FirebirdErrors.Wrong("expression evaluation not supported: Strings cannot be negated (applied the minus operator) in dialect 3", position);
        var type = x.Type;
        return new XUnary("-", type, x, v => v.Kind switch
        {
            Kind.Null => v, Kind.Double => SqlValue.Dbl(-v.AsDouble), Kind.Decimal => SqlValue.Dec(-v.AsDecimal),
            _ => v.Bits == long.MinValue || type.Code == SqlTypeCode.Integer && v.Bits == int.MinValue ? throw FirebirdText.Overflow() : SqlValue.Int(-v.Bits)
        });
    }

    // ---- Parts of dates

    private X ExtractFb(ExtractExpr e, Scope scope)
    {
        var x = Bind(e.E, scope);
        var (t, field) = (x.Type, e.Field);
        var (type, needs) = field switch
        {
            "YEAR" or "MONTH" or "DAY" or "WEEKDAY" or "YEARDAY" or "WEEK" or "QUARTER" => (SqlType.SmallInt, SqlTypeCode.Date),
            "HOUR" or "MINUTE" => (SqlType.SmallInt, SqlTypeCode.Time),
            "SECOND" => (FirebirdText.Exact(1, 4), SqlTypeCode.Time),
            "MILLISECOND" => (FirebirdText.Exact(1, 1), SqlTypeCode.Time),
            "TIMEZONE_HOUR" or "TIMEZONE_MINUTE" => (SqlType.SmallInt, SqlTypeCode.TimestampTz),
            "TIMEZONE_NAME" => (new SqlType(SqlTypeCode.VarChar, 63), SqlTypeCode.TimestampTz),
            _ => throw Err.Syntax($"Token unknown: {field}", e.Pos)
        };
        if (!t.IsNull && !(t.Code is SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz && needs != SqlTypeCode.TimestampTz || t.Code == needs))
            throw FirebirdErrors.Wrong("expression evaluation not supported: Specified EXTRACT part does not exist in input datatype", e.Pos);
        return new XUnary($"EXTRACT {field}", type, x, v =>
        {
            if (v.IsNull) return v;
            if (field == "TIMEZONE_HOUR") return SqlValue.Int(v.OffsetMinutes / 60);
            if (field == "TIMEZONE_NAME") return SqlValue.Str(FirebirdText.Offset(v.OffsetMinutes));
            if (field == "TIMEZONE_MINUTE") return SqlValue.Int(v.OffsetMinutes % 60);
            var d = new DateTime(v.Kind switch { Kind.Date => v.Bits * TimeSpan.TicksPerDay, Kind.TimestampTz => v.LocalTicks, _ => v.Bits });
            return field switch
            {
                "YEAR" => SqlValue.Int(d.Year), "MONTH" => SqlValue.Int(d.Month), "DAY" => SqlValue.Int(d.Day), "HOUR" => SqlValue.Int(d.Hour), "MINUTE" => SqlValue.Int(d.Minute),
                // Sunday is 0, and so is the first of January
                "WEEKDAY" => SqlValue.Int((int)d.DayOfWeek), "YEARDAY" => SqlValue.Int(d.DayOfYear - 1), "WEEK" => SqlValue.Int(System.Globalization.ISOWeek.GetWeekOfYear(d)), "QUARTER" => SqlValue.Int((d.Month + 2) / 3),
                "SECOND" => SqlValue.Dec(FirebirdText.Scaled(new decimal(d.Ticks % TimeSpan.TicksPerMinute / FirebirdText.Tick) / 10000, 4)),
                _ => SqlValue.Dec(FirebirdText.Scaled(new decimal(d.Ticks % TimeSpan.TicksPerSecond / FirebirdText.Tick) / 10, 1))
            };
        });
    }

    private X AtZoneFb(AtZoneExpr z, Scope scope)
    {
        var x = ToFb(Bind(z.E, scope), FirebirdText.TimestampTz);
        if (z.Zone == null) return new XCall("AT LOCAL", x.Type, [x], (c, v) => Convert.ToZone(v[0], c.Zone));
        return new XCall("AT TIME ZONE", x.Type, [x, ToFb(Bind(z.Zone, scope), SqlType.VarChar)], (_, v) => Convert.ToZone(v[0], FirebirdText.Zone(v[1].AsString)));
    }

    /// <summary>The type of a sum or average: whole numbers and decimals stay so, with more room.</summary>
    private SqlType TotalFb(SqlType t, int position)
    {
        if (t.IsNull) return SqlType.BigInt;
        if (!t.IsNumber) throw FirebirdErrors.Wrong("expression evaluation not supported: Argument for a total must be numeric", position);
        return t.Code == SqlTypeCode.DecFloat ? SqlType.DecFloat : t.IsFloat ? SqlType.Double : FirebirdText.Result(BinOp.Mul, t, SqlType.Integer);
    }
}

/// <summary>Arithmetic of whole numbers and decimals that do not fit in BIGINT, or have decimals. What does not fit in the bytes of the result is an error.</summary>
internal sealed class XExact : X
{
    private readonly BinOp _op;
    private readonly X _l, _r;

    public XExact(BinOp op, X l, X r, SqlType type)
    {
        (_op, _l, _r, Type) = (op, l, r, type);
        Slots = l.Slots | r.Slots;
        Volatile = l.Volatile || r.Volatile;
        HasSubquery = l.HasSubquery || r.HasSubquery;
    }

    public override SqlValue Eval(Ctx c)
    {
        var a = _l.Eval(c);
        if (a.IsNull) return a;
        var b = _r.Eval(c);
        if (b.IsNull) return b;
        if (Type.Code == SqlTypeCode.BigInt && a.Kind == Kind.Integer && b.Kind == Kind.Integer)
        {
            long l = a.Bits, r = b.Bits;
            if (_op == BinOp.Div && r == 0) throw Zero();
            try { return SqlValue.Int(_op switch { BinOp.Add => checked(l + r), BinOp.Sub => checked(l - r), BinOp.Mul => checked(l * r), _ => checked(l / r) }); }
            catch (OverflowException) { throw Overflow(); }
        }
        decimal x = a.AsDecimal, y = b.AsDecimal, n;
        if (_op == BinOp.Div && y == 0) throw Zero();
        try
        {
            n = _op switch
            {
                BinOp.Add => x + y, BinOp.Sub => x - y, BinOp.Mul => x * y,
                // What is behind the last decimal is cut off
                _ => decimal.Round(x / y, Type.Scale, MidpointRounding.ToZero)
            };
        }
        catch (OverflowException) { throw Overflow(); }
        return FirebirdText.Holds(n, Type) ? SqlValue.Dec(FirebirdText.Scaled(n, Type.Scale)) : throw Overflow();
    }

    private static DnpDbException Zero() => Err.Make("22012", "Integer divide by zero. The code attempted to divide an integer value by an integer divisor of zero.");
    private DnpDbException Overflow() => FirebirdText.Size(Type) == 3 ? FirebirdText.OutOfRange() : FirebirdText.Overflow();
    public override string ToString() => $"({_l} {XArith.Symbol(_op)} {_r})";
}
