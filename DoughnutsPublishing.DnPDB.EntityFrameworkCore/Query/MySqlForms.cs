using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Query;

/// <summary>
/// How MySQL writes what the translators give in ISO SQL. The functions that begin with DNPDB_ are those that only DnPDB has: MySQL has none
/// that would give what .NET does.
/// </summary>
internal static partial class MySqlForms
{
    private const string Seconds = "TIME_TO_SEC({0})", Micros = "MICROSECOND({0})";
    private const string ShiftLeft = "$CAST({0} << {1} AS SIGNED)";
    // The operator knows no sign
    private const string ShiftRight = "$(CASE WHEN {0} >= 0 THEN CAST({0} >> {1} AS SIGNED) ELSE -1 - CAST((-1 - {0}) >> {1} AS SIGNED) END)";

    private static readonly Dictionary<string, string> Forms = new()
    {
        // The same there
        [Form.Position] = Form.Position, [Form.From] = Form.From, [Form.FromFor] = Form.FromFor, ["$LOG(2, {0})"] = "$LOG2({0})", [Form.Cast("DATE")] = Form.Cast("DATE"),

        [Form.Between] = "$DNPDB_DIFFERENCE({0}, {1})", [Form.TimeBetween] = "$DNPDB_CLOCK(DNPDB_DIFFERENCE({0}, {1}))", [Form.Utc] = "${0}", [Form.Cast("TIME(7)")] = Form.Cast("TIME(6)"), [Form.Cast("TIMESTAMP(7)")] = Form.Cast("DATETIME(6)"),
        ["$({0} * 0.017453292519943295E0)"] = "$RADIANS({0})", ["$({0} * 57.29577951308232E0)"] = "$DEGREES({0})",
        ["$CAST({0} * 0.017453292519943295E0 AS REAL)"] = "$CAST(RADIANS({0}) AS FLOAT)", ["$CAST({0} * 57.29577951308232E0 AS REAL)"] = "$CAST(DEGREES({0}) AS FLOAT)",
        ["SINH"] = "$((EXP({0}) - EXP(-{0})) / 2)", ["COSH"] = "$((EXP({0}) + EXP(-{0})) / 2)", ["TANH"] = "$(1 - 2 / (EXP(2 * {0}) + 1))",
        ["TRUNC"] = "$TRUNCATE({0}, 0)", ["ROUND_HALF_EVEN"] = "DNPDB_ROUND", ["RANDOM_UUID"] = "UUID",
        ["$({0} LIKE_REGEX {1})"] = "$REGEXP_LIKE({0}, {1}, 'c')", ["$({0} LIKE_REGEX {1} FLAG '')"] = "$REGEXP_LIKE({0}, {1}, 'c')", ["$({0} LIKE_REGEX {1} FLAG 'i')"] = "$REGEXP_LIKE({0}, {1}, 'i')",

        ["$CAST({0} * CAST(POWER(2, {1}) AS BIGINT) AS BIGINT)"] = ShiftLeft, ["$CAST({0} * CAST(POWER(2, {1}) AS BIGINT) AS INTEGER)"] = ShiftLeft,
        ["$CAST(FLOOR(CAST({0} AS DECFLOAT) / CAST(POWER(2, {1}) AS BIGINT)) AS BIGINT)"] = ShiftRight, ["$CAST(FLOOR(CAST({0} AS DECFLOAT) / CAST(POWER(2, {1}) AS BIGINT)) AS INTEGER)"] = ShiftRight,

        // Dates and times
        ["$CAST(TIME '00:00:00' + {0} AS TIME(7))"] = "$DNPDB_CLOCK({0})", ["$(({0} - TIME '00:00:00') DAY(8) TO SECOND(7))"] = "$DNPDB_SPAN(DNPDB_SECONDS({0}))",
        ["$CAST(FLOOR(EXTRACT(SECOND FROM CAST(({0} - TIMESTAMP '1970-01-01 00:00:00+00:00') DAY(8) TO SECOND(7) AS INTERVAL SECOND(18, 7)))) AS BIGINT)"] = "$FLOOR(TIMESTAMPDIFF(MICROSECOND, '1970-01-01', {0}) / 1000000)",
        ["$CAST(FLOOR(EXTRACT(SECOND FROM CAST(({0} - TIMESTAMP '1970-01-01 00:00:00+00:00') DAY(8) TO SECOND(7) AS INTERVAL SECOND(18, 7))) * 1000) AS BIGINT)"] = "$FLOOR(TIMESTAMPDIFF(MICROSECOND, '1970-01-01', {0}) / 1000)",
        ["$(CAST({0} AS TIMESTAMP(7)) + ({1} - TIME '00:00:00') HOUR TO SECOND(7))"] = "$ADDTIME(CAST({0} AS DATETIME(6)), {1})",
        ["$CAST(CAST({0} AS DATE) AS TIMESTAMP(7))"] = "$CAST(CAST({0} AS DATE) AS DATETIME(6))",
        ["$((CAST({0} AS TIMESTAMP(7)) - CAST(CAST({0} AS DATE) AS TIMESTAMP(7))) DAY(8) TO SECOND(7))"] = "$DNPDB_DIFFERENCE({0}, CAST(CAST({0} AS DATE) AS DATETIME(6)))",
        ["$EXTRACT(DAY FROM ({0} - DATE '0001-01-01') DAY(7))"] = "$(TO_DAYS({0}) - 366)",
        [Form.Extract("DAY_OF_YEAR")] = "DAYOFYEAR", [Form.Extract("ISO_DAY_OF_WEEK")] = "$(WEEKDAY({0}) + 1)", ["$CAST(EXTRACT(SECOND FROM {0}) AS INTEGER)"] = "$SECOND({0})",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000, 1000) AS INTEGER)"] = $"$({Micros} DIV 1000)", ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000000, 1000) AS INTEGER)"] = $"$({Micros} MOD 1000)",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000000000, 1000) AS INTEGER)"] = $"$(0 * {Micros})",
        ["$CAST(EXTRACT(SECOND FROM CAST({0} AS INTERVAL SECOND(18, 7))) AS DOUBLE PRECISION)"] = "$DNPDB_SECONDS({0})"
    };

    // Those of a TimeSpan have its sign, and hours that end at 24
    private static readonly Dictionary<string, string> OfSpan = new()
    {
        [Form.Extract("DAY")] = $"$({Seconds} DIV 86400)", [Form.Extract("HOUR")] = $"$(({Seconds} MOD 86400) DIV 3600)", [Form.Extract("MINUTE")] = $"$(({Seconds} MOD 3600) DIV 60)",
        ["$CAST(EXTRACT(SECOND FROM {0}) AS INTEGER)"] = $"$({Seconds} MOD 60)",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000, 1000) AS INTEGER)"] = $"$(SIGN(DNPDB_SECONDS({{0}})) * ({Micros} DIV 1000))",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000000, 1000) AS INTEGER)"] = $"$(SIGN(DNPDB_SECONDS({{0}})) * ({Micros} MOD 1000))"
    };

    private static readonly Dictionary<string, string> Fragments = new()
    {
        ["CAST(CURRENT_TIMESTAMP(7) AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE AS TIMESTAMP(7))"] = "UTC_TIMESTAMP(6)", ["(CURRENT_TIMESTAMP(7) AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE)"] = "UTC_TIMESTAMP(6)",
        ["LOCALTIMESTAMP(7)"] = "NOW(6)", ["(CURRENT_TIMESTAMP(7) AT LOCAL)"] = "UTC_TIMESTAMP(6)", ["CAST(CURRENT_DATE AS TIMESTAMP(7))"] = "CAST(CURDATE() AS DATETIME(6))"
    };

    private static readonly Dictionary<string, decimal> UnitSeconds = new() { ["'1' DAY"] = 86400, ["'1' HOUR"] = 3600, ["'1' MINUTE"] = 60, ["'1' SECOND"] = 1, ["'0.001' SECOND"] = 0.001m, ["'0.000001' SECOND"] = 0.000001m };

    [GeneratedRegex(@"^\$\((\{0\} \+ )?\{\d\} \* INTERVAL ('[\d.]+' \w+)\)$")]
    private static partial Regex Interval { get; }
    [GeneratedRegex(@"^\$LISTAGG\((DISTINCT )?\{0\}, \{1\}\) WITHIN GROUP \((.+)\)$")]
    private static partial Regex List { get; }

    private static Type Plain(Type t) => Nullable.GetUnderlyingType(t) ?? t;

    public static string Of(SqlFragmentExpression e) => Fragments.GetValueOrDefault(e.Sql, e.Sql);

    /// <summary>The name or form for a function.</summary>
    public static string Of(SqlFunctionExpression f)
    {
        var first = f.Arguments is [{ } a, ..] ? Plain(a.Type) : null;
        if (first == typeof(TimeSpan) && OfSpan.TryGetValue(f.Name, out var form) || Forms.TryGetValue(f.Name, out form)) return form;
        if (f.Name is "LPAD" or "RPAD" && f.Arguments!.Count == 2) return $"${f.Name}({{0}}, {{1}}, ' ')";
        if (f.Name is "BTRIM" or "LTRIM" or "RTRIM" && f.Arguments!.Count == 2)
        {
            // TRIM takes away a string, not any of its characters
            var where = f.Name switch { "BTRIM" => "BOTH", "LTRIM" => "LEADING", _ => "TRAILING" };
            if (f.Arguments[1] is SqlConstantExpression { Value: string { Length: > 1 } all })
            {
                var any = "[" + string.Concat(all.Select(c => char.IsLetterOrDigit(c) ? c.ToString() : "\\\\" + c)) + "]+";
                return $"$REGEXP_REPLACE({{0}}, '{(where == "BOTH" ? $"^{any}|{any}$" : where == "LEADING" ? "^" + any : any + "$")}', '')".Replace("\\'", "\\''");
            }
            return $"$TRIM({where} {{1}} FROM {{0}})";
        }
        if (!f.Name.StartsWith(Form.Mark)) return f.Name;
        if (f.Name is Form.Plus or Form.Minus)
            return first == typeof(TimeOnly) ? f.Name == Form.Plus ? "$DNPDB_CLOCK(ADDTIME({0}, {1}))" : "$DNPDB_CLOCK(SUBTIME({0}, {1}))"
                : first == typeof(TimeSpan) ? $"$DNPDB_SPAN(DNPDB_SECONDS({{0}}) {(f.Name == Form.Plus ? '+' : '-')} DNPDB_SECONDS({{1}}))" : f.Name == Form.Plus ? "$ADDTIME({0}, {1})" : "$SUBTIME({0}, {1})";
        if (Interval.Match(f.Name) is { Success: true } i)
        {
            var unit = i.Groups[2].Value;
            if (unit is "'1' YEAR" or "'1' MONTH") return $"$DATE_ADD({{0}}, INTERVAL {{1}} {unit[4..]})";
            var seconds = FormattableString.Invariant($"{UnitSeconds[unit]}");
            if (!i.Groups[1].Success) return $"$DNPDB_SPAN({{0}} * {seconds})";
            // INTERVAL 1.5 DAY would be two days
            return first == typeof(TimeOnly) ? $"$DNPDB_CLOCK(ADDTIME({{0}}, DNPDB_SPAN({{1}} * {seconds})))" : first == typeof(DateOnly) ? "$DATE_ADD({0}, INTERVAL {1} DAY)" : $"$ADDTIME({{0}}, DNPDB_SPAN({{1}} * {seconds}))";
        }
        if (List.Match(f.Name) is { Success: true } l)
        {
            if (f.Arguments![1] is not SqlConstantExpression) throw new NotSupportedException("In MySQL, string.Join over a group needs a separator that is a constant.");
            return $"$GROUP_CONCAT({l.Groups[1].Value}{{0}} {l.Groups[2].Value} SEPARATOR {{1}})";
        }
        // YEAR, MONTH and so on
        return f.Name.StartsWith("$EXTRACT(") || f.Name.StartsWith("$CASE") ? f.Name : throw new NotSupportedException($"This has no translation for MySQL: {f.Name[1..]}");
    }
}
