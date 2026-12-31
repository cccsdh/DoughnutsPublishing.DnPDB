namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The functions that Oracle has and ISO SQL does not, or that do something else there. What is not here is in <see cref="Functions"/>.</summary>
internal static partial class OracleFunctions
{
    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            // ---- NULL and choices. The first value says what the type is.
            case "NVL":
            {
                Need(2);
                var type = a[0].Type.IsNull ? a[1].Type : a[0].Type.IsNumber && !a[0].Type.IsFloat ? SqlType.Number : Free(a[0].Type);
                return new XCoalesce([b.ToOra(a[0], type, false), b.ToOra(a[1], type, false)], type);
            }
            case "NVL2":
            {
                Need(3);
                var type = a[1].Type.IsNull ? a[2].Type : a[1].Type.IsNumber && !a[1].Type.IsFloat ? SqlType.Number : Free(a[1].Type);
                return new XCase([(XUnary.IsNull(a[0], true), b.ToOra(a[1], type, false))], b.ToOra(a[2], type, false), type);
            }
            case "DECODE":
            {
                Need(3, 255);
                var type = a[2].Type.IsNull ? SqlType.VarChar : a[2].Type.IsNumber && !a[2].Type.IsFloat ? SqlType.Number : Free(a[2].Type);
                var branches = new List<(X, X)>();
                for (var i = 1; i + 1 < a.Length; i += 2) branches.Add((b.Same(a[0], a[i], f.Pos), b.ToOra(a[i + 1], type, false)));
                return new XCase([.. branches], a.Length % 2 == 0 ? b.ToOra(a[^1], type, false) : null, type);
            }
            case "GREATEST" or "LEAST":
            {
                Need(1, int.MaxValue);
                var type = a[0].Type.IsNumber && !a[0].Type.IsFloat ? SqlType.Number : Free(a[0].Type);
                var most = f.Name == "GREATEST" ? 1 : -1;
                return new XCall(f.Name, type, Array.ConvertAll(a, x => b.ToOra(x, type, false)), (_, v) => v.Aggregate((x, y) => SqlValue.Compare(y, x) * most > 0 ? y : x));
            }

            // ---- The session
            case "SYSDATE": return new XCall(f.Name, SqlType.OracleDate, [], (c, _) => SqlValue.Timestamp(Seconds(c.Now.UtcTicks)));
            case "CURRENT_DATE": return new XCall(f.Name, SqlType.OracleDate, [], (c, _) => SqlValue.Timestamp(Seconds(Binder.Today(c).Ticks)));
            case "SYSTIMESTAMP": return new XCall(f.Name, new SqlType(SqlTypeCode.TimestampTz, -1, 6), [], (c, _) => SqlValue.TimestampTz(c.Now.UtcTicks / 10 * 10, 0));
            case "SESSIONTIMEZONE": return new XCall(f.Name, SqlType.VarChar, [], (c, _) => SqlValue.Str(Convert.Offset((int)c.Zone.GetUtcOffset(c.Now).TotalMinutes)));
            case "DBTIMEZONE": return new XConst(SqlValue.Str("+00:00"), SqlType.VarChar);
            // The database has one user, with the name of the database
            case "USER": return new XCall(f.Name, SqlType.VarChar, [], (c, _) => SqlValue.Str(c.Root.Catalog.Shown(c.Session.Dialect.DefaultSchema)));
            case "SYS_GUID": return new XCall(f.Name, new SqlType(SqlTypeCode.VarBinary, 16), [], (_, _) => SqlValue.Bytes(Guid.CreateVersion7().ToByteArray(true)), true, true);
            case "UID": return new XConst(SqlValue.Int(100), SqlType.Number);

            // ---- Conversions
            case "TO_CHAR" or "TO_NCHAR":
            {
                Need(1, 3);
                if (a.Length == 1) return b.ToText(a[0]);
                var from = a[0].Type;
                if (from.IsString || from.IsNumber)
                    return new XCall(f.Name, SqlType.VarChar, [b.ToOra(a[0], SqlType.Number, false), .. a.Skip(1).Select(b.ToText)], (_, v) =>
                        SqlValue.Str(OracleNumberFormat.Of(v[1].AsString).Write(v[0].AsDecimal, v.Length > 2 ? v[2].AsString : null)));
                if (!from.IsDateTime && !from.IsNull) throw Err.Make("42883", "invalid number or types of arguments", f.Pos).As(6553);
                return new XCall(f.Name, SqlType.VarChar, [a[0], b.ToText(a[1])], (c, v) => SqlValue.Str(OracleFormat.Write(v[1].AsString, v[0], from, c.Zone)));
            }
            case "TO_DATE" or "TO_TIMESTAMP" or "TO_TIMESTAMP_TZ":
            {
                Need(1, 3);
                var to = f.Name switch { "TO_DATE" => SqlType.OracleDate, "TO_TIMESTAMP" => new SqlType(SqlTypeCode.Timestamp, -1, 9), _ => new SqlType(SqlTypeCode.TimestampTz, -1, 9) };
                var text = b.ToText(a[0]);
                if (a.Length == 1) return b.ToOra(text, to, false);
                return new XCall(f.Name, to, [text, b.ToText(a[1])], (c, v) =>
                {
                    var (ticks, offset) = OracleFormat.Read(v[0].AsString, v[1].AsString, Binder.Today(c), OracleText.IsDate(to));
                    if (to.Code != SqlTypeCode.TimestampTz) return SqlValue.Timestamp(ticks);
                    return offset is { } o ? SqlValue.TimestampTz(ticks - o * TimeSpan.TicksPerMinute, o) : Convert.FromLocal(ticks, c.Zone);
                });
            }
            case "TO_NUMBER":
                Need(1, 3);
                if (a.Length == 1 || a[0].Type.IsNumber) return b.NumberOra(a[0]);
                return new XCall(f.Name, SqlType.Number, [.. a.Select(b.ToText)], (_, v) => SqlValue.Dec(OracleNumberFormat.Of(v[1].AsString).Read(v[0].AsString, v.Length > 2 ? v[2].AsString : null)));
            case "TO_BINARY_DOUBLE": Need(1); return b.ToOra(a[0], SqlType.Double, false);
            case "TO_BINARY_FLOAT": Need(1); return b.ToOra(a[0], SqlType.Real, false);
            case "TO_CLOB": Need(1); return b.ToOra(a[0], SqlType.Clob, false);
            case "HEXTORAW": Need(1); return b.ToOra(b.ToText(a[0]), SqlType.VarBinary, false);
            case "RAWTOHEX": Need(1); return b.ToOra(b.ToOra(a[0], SqlType.VarBinary, false), SqlType.VarChar, false);

            // ---- Strings
            case "UPPER" or "LOWER" or "CHAR_LENGTH": Need(1); for (var i = 0; i < a.Length; i++) a[i] = b.ToText(a[i]); return null;
            case "LENGTH":
                Need(1);
                return new XCall(f.Name, SqlType.Number, [b.ToText(a[0])], (_, v) => SqlValue.Int(v[0].AsString.Length));
            case "SUBSTR":
            {
                Need(2, 3);
                return new XCall(f.Name, SqlType.VarChar, [b.ToText(a[0]), .. a.Skip(1).Select(b.NumberOra)], (_, v) =>
                {
                    // Counted from the end if it is negative, and 0 is like 1
                    var s = v[0].AsString;
                    var from = decimal.Truncate(v[1].AsDecimal);
                    var start = from > 0 ? from - 1 : from == 0 ? 0 : s.Length + from;
                    var count = v.Length > 2 ? decimal.Truncate(v[2].AsDecimal) : s.Length;
                    if (start < 0 || start >= s.Length || count < 1) return SqlValue.Null;
                    return SqlValue.Str(s.Substring((int)start, (int)Math.Min(count, s.Length - start)));
                });
            }

            // ---- Numbers
            case "MOD":
            {
                Need(2);
                return new XCall(f.Name, SqlType.Number, [b.NumberOra(a[0]), b.NumberOra(a[1])], (_, v) => v[1].AsDecimal == 0 ? v[0] : SqlValue.Dec(OracleText.Strip(v[0].AsDecimal % v[1].AsDecimal)));
            }
            case "ROUND" or "TRUNC" when a.Length is 1 or 2 && (a[0].Type is { IsNumber: true, IsFloat: false } || a[0].Type.IsString):
            {
                var round = f.Name == "ROUND";
                return new XCall(f.Name, SqlType.Number, Array.ConvertAll(a, b.NumberOra), (_, v) =>
                {
                    var (d, digits) = (v[0].AsDecimal, v.Length > 1 ? (int)Math.Clamp(decimal.Truncate(v[1].AsDecimal), -40, 40) : 0);
                    if (round) return SqlValue.Dec(OracleText.Strip(OracleText.Round(d, digits)));
                    if (digits >= SqlType.MaxPrecision) return v[0];
                    if (digits >= 0) return SqlValue.Dec(OracleText.Strip(decimal.Round(d, digits, MidpointRounding.ToZero)));
                    return digits < -SqlType.MaxPrecision ? SqlValue.Int(0) : SqlValue.Dec(decimal.Truncate(d / Convert.Power10(-digits)) * Convert.Power10(-digits));
                });
            }
        }
        return Values(b, f, a) ?? OracleJson.Bind(b, f, a);

        void Need(int least, int most = -1) => Count(f, a.Length, least, most);

        // Without a length, since the other values may be longer
        static SqlType Free(SqlType t) => t.IsString ? new SqlType(t.Code == SqlTypeCode.Clob ? SqlTypeCode.Clob : SqlTypeCode.VarChar) { Variant = t.Variant == Variant.National ? t.Variant : Variant.None } : t.IsBinary ? SqlType.VarBinary : t;
        static long Seconds(long ticks) => ticks - ticks % TimeSpan.TicksPerSecond;
    }
}
