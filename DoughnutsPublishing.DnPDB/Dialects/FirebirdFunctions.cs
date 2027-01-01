namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The functions of Firebird.</summary>
internal static class FirebirdFunctions
{
    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            // ---- The session
            case "CURRENT_DATE": return new XCall(f.Name, SqlType.Date, [], (c, _) => SqlValue.Date(DateOnly.FromDateTime(Binder.Today(c))));
            case "LOCALTIMESTAMP": return new XCall(f.Name, FirebirdText.Timestamp, a, (c, v) => SqlValue.Timestamp(Cut(Binder.Today(c).Ticks, v[0].Bits)));
            case "CURRENT_TIME" or "LOCALTIME": return new XCall(f.Name, FirebirdText.Time, a, (c, v) => SqlValue.Time(Cut(Binder.Today(c).TimeOfDay.Ticks, v[0].Bits)));
            case "CURRENT_TIMESTAMP": return new XCall(f.Name, FirebirdText.TimestampTz, a, (c, v) => SqlValue.TimestampTz(Cut(c.Now.UtcTicks, v[0].Bits), (int)c.Zone.GetUtcOffset(c.Now).TotalMinutes));
            case "CURRENT_USER" or "USER": return new XConst(b.Dialect.String("SYSDBA"), new SqlType(SqlTypeCode.VarChar, 63));
            case "CURRENT_ROLE": return new XConst(b.Dialect.String("NONE"), new SqlType(SqlTypeCode.VarChar, 63));
            case "CURRENT_CONNECTION" or "CURRENT_TRANSACTION": return new XCall(f.Name, SqlType.BigInt, [], (c, _) => SqlValue.Int(f.Name == "CURRENT_CONNECTION" ? 1 : c.Now.UtcTicks / TimeSpan.TicksPerMillisecond % 1_000_000_000), true, true);

            // ---- Conditions
            case "CONTAINING" or "STARTING":
            {
                var (s, p) = (Text(a[0]), Text(a[1]));
                var inside = f.Name == "CONTAINING";
                // Without regard to case, and with a collation that says so also to accents
                var how = s is XMarked m ? m.Mark : SqlValue.Padded;
                return new XCall(f.Name, SqlType.Boolean, [s, p], (_, v) => SqlValue.Bool(inside ? v[0].AsString.Contains(v[1].AsString, StringComparison.InvariantCultureIgnoreCase)
                    : how == SqlValue.Padded ? v[0].AsString.StartsWith(v[1].AsString, StringComparison.Ordinal) : System.Globalization.CultureInfo.InvariantCulture.CompareInfo.IsPrefix(v[0].AsString, v[1].AsString, SqlValue.Options(how))));
            }
            case "SIMILAR":
            {
                var escape = a.Length > 2 ? Text(a[2]) : new XConst(SqlValue.Str(""), SqlType.VarChar);
                return new XCall(f.Name, SqlType.Boolean, [Text(a[0]), Text(a[1]), escape], (_, v) => SqlValue.Bool(FirebirdPattern.Of(v[1].AsString, v[2].AsString).IsMatch(v[0].AsString)));
            }

            // ---- Numbers
            case "MOD":
            {
                Need(2);
                var type = a[0].Type.Code is SqlTypeCode.SmallInt or SqlTypeCode.Integer ? SqlType.Integer : FirebirdText.IsExact(a[0].Type) && FirebirdText.Size(a[0].Type) == 3 ? FirebirdText.Int128 : SqlType.BigInt;
                return new XCall(f.Name, type, [Whole(a[0]), Whole(a[1])], (_, v) =>
                {
                    if (v[1].AsDecimal == 0) throw Err.Make("22012", "Integer divide by zero. The code attempted to divide an integer value by an integer divisor of zero.");
                    var n = v[0].AsDecimal % v[1].AsDecimal;
                    return type.IsInteger ? SqlValue.Int((long)n) : SqlValue.Dec(n);
                });
            }

            case "RDB$GET_CONTEXT":
                Need(2);
                return new XCall(f.Name, new SqlType(SqlTypeCode.VarChar, 255), [Text(a[0]), Text(a[1])], (c, v) => Context(c, v[0].AsString, v[1].AsString), true, true);
            case "IIF":
            {
                if (a.Length != 3) throw Err.Make("42883", "IIF takes 3 arguments.", f.Pos);
                var values = b.Unify([a[1], a[2]], f.Pos, out var type);
                return new XCase([(a[0], values[0])], values[1], type);
            }
        }
        return null;

        void Need(int n) { if (a.Length != n) throw FirebirdErrors.Wrong($"Dynamic SQL Error: function {f.Name} takes {n} argument(s)", f.Pos); }
        X Whole(X x) => FirebirdText.IsExact(x.Type) && x.Type.Scale == 0 || x.Type.IsInteger ? x : b.ToFb(x, FirebirdText.Int128);
        X Text(X x) => b.ToFb(x, SqlType.VarChar);
        static long Cut(long ticks, long digits) => ticks - ticks % (TimeSpan.TicksPerSecond / (long)Math.Pow(10, digits));
    }

    private static SqlValue Context(Ctx c, string space, string name) => (space, name) switch
    {
        ("SYSTEM", "SESSION_TIMEZONE") => SqlValue.Str(FirebirdText.NameOf(c.Zone)),
        ("SYSTEM", "ENGINE_VERSION") => SqlValue.Str("5.0.4"),
        ("SYSTEM", "CURRENT_USER" or "EFFECTIVE_USER") => SqlValue.Str("SYSDBA"),
        ("SYSTEM", "CURRENT_ROLE") => SqlValue.Str("NONE"),
        ("SYSTEM", _) => throw FirebirdErrors.Wrong($"Context variable '{name}' is not found in namespace 'SYSTEM'").As(335544842),
        ("USER_SESSION" or "USER_TRANSACTION" or "DDL_TRIGGER", _) => SqlValue.Null,
        _ => throw FirebirdErrors.Wrong($"Invalid namespace name '{space}' passed to RDB$GET_CONTEXT").As(335544841)
    };
}
