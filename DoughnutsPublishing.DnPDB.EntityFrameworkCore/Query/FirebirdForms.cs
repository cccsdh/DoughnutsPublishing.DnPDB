using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Query;

/// <summary>How Firebird writes what the translators give in ISO SQL. It has no intervals, and a TimeSpan is a time of day there.</summary>
internal static class FirebirdForms
{
    private const string SinceMidnight = "DATEDIFF(MILLISECOND, TIME '00:00:00', {1})";
    private const string Totals = "$CAST(EXTRACT(SECOND FROM CAST({0} AS INTERVAL SECOND(18, 7))) AS DOUBLE PRECISION)";
    private const string Since1970 = "DATEDIFF(MILLISECOND, TIMESTAMP '1970-01-01 00:00:00 +00:00', {0})";

    private static readonly Dictionary<string, string> Forms = new()
    {
        ["RANDOM_UUID"] = "GEN_UUID", ["GREATEST"] = "MAXVALUE", ["LEAST"] = "MINVALUE", ["LTRIM"] = "$TRIM(LEADING FROM {0})", ["RTRIM"] = "$TRIM(TRAILING FROM {0})",
        ["$CAST({0} * CAST(POWER(2, {1}) AS BIGINT) AS BIGINT)"] = "$BIN_SHL({0}, {1})", ["$CAST({0} * CAST(POWER(2, {1}) AS BIGINT) AS INTEGER)"] = "$CAST(BIN_SHL({0}, {1}) AS INTEGER)",
        ["$CAST(FLOOR(CAST({0} AS DECFLOAT) / CAST(POWER(2, {1}) AS BIGINT)) AS BIGINT)"] = "$BIN_SHR({0}, {1})", ["$CAST(FLOOR(CAST({0} AS DECFLOAT) / CAST(POWER(2, {1}) AS BIGINT)) AS INTEGER)"] = "$CAST(BIN_SHR({0}, {1}) AS INTEGER)",

        // Dates and times
        [Form.Utc] = "$({0} AT TIME ZONE 'UTC')", [Form.Extract("DAY_OF_YEAR")] = "$(EXTRACT(YEARDAY FROM {0}) + 1)", [Form.Extract("ISO_DAY_OF_WEEK")] = "$EXTRACT(WEEKDAY FROM {0})",
        ["$CAST(EXTRACT(SECOND FROM {0}) AS INTEGER)"] = "$TRUNC(EXTRACT(SECOND FROM {0}))",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000, 1000) AS INTEGER)"] = "$TRUNC(EXTRACT(MILLISECOND FROM {0}))",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000000, 1000) AS INTEGER)"] = "$CAST(MOD(EXTRACT(MILLISECOND FROM {0}) * 1000, 1000) AS INTEGER)",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000000000, 1000) AS INTEGER)"] = "$CAST(EXTRACT(MILLISECOND FROM {0}) * 0 AS INTEGER)",
        ["$EXTRACT(DAY FROM ({0} - DATE '0001-01-01') DAY(7))"] = "$({0} - DATE '0001-01-01')",
        ["$((CAST({0} AS TIMESTAMP(7)) - CAST(CAST({0} AS DATE) AS TIMESTAMP(7))) DAY(8) TO SECOND(7))"] = "$CAST({0} AS TIME)",
        ["$CAST(TIME '00:00:00' + {0} AS TIME(7))"] = "$({0})", ["$(({0} - TIME '00:00:00') DAY(8) TO SECOND(7))"] = "$({0})",
        ["$(CAST({0} AS TIMESTAMP(7)) + ({1} - TIME '00:00:00') HOUR TO SECOND(7))"] = "$({0} + {1})",
        [Form.Plus] = $"$DATEADD(MILLISECOND, {SinceMidnight}, {{0}})", [Form.Minus] = $"$DATEADD(MILLISECOND, -{SinceMidnight}, {{0}})",
        [Form.TimeBetween] = "$DATEADD(MILLISECOND, DATEDIFF(MILLISECOND, {1}, {0}), TIME '00:00:00')",
        [Totals] = "$CAST(DATEDIFF(MILLISECOND, TIME '00:00:00', {0}) / 1000E0 AS DOUBLE PRECISION)",
        ["$CAST(FLOOR(EXTRACT(SECOND FROM CAST(({0} - TIMESTAMP '1970-01-01 00:00:00+00:00') DAY(8) TO SECOND(7) AS INTERVAL SECOND(18, 7)))) AS BIGINT)"] = $"$FLOOR({Since1970} / 1000)",
        ["$CAST(FLOOR(EXTRACT(SECOND FROM CAST(({0} - TIMESTAMP '1970-01-01 00:00:00+00:00') DAY(8) TO SECOND(7) AS INTERVAL SECOND(18, 7))) * 1000) AS BIGINT)"] = $"$FLOOR({Since1970})",

        [Form.Add("'1' YEAR")] = "$DATEADD(YEAR, {1}, {0})", [Form.Add("'1' MONTH")] = "$DATEADD(MONTH, {1}, {0})",
        [Form.Add("'1' DAY")] = Milliseconds("86400000"), [Form.Add("'1' HOUR")] = Milliseconds("3600000"), [Form.Add("'1' MINUTE")] = Milliseconds("60000"), [Form.Add("'1' SECOND")] = Milliseconds("1000"),
        [Form.Add("'0.001' SECOND")] = Milliseconds("1"), [Form.Add("'0.000001' SECOND")] = Milliseconds("0.001")
    };

    private static string Milliseconds(string each) => $"$DATEADD(MILLISECOND, CAST({{1}} * {each} AS NUMERIC(18,1)), {{0}})";

    private static readonly Dictionary<string, string> Fragments = new()
    {
        ["CAST(CURRENT_TIMESTAMP(7) AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE AS TIMESTAMP(7))"] = "CAST(CURRENT_TIMESTAMP AT TIME ZONE 'UTC' AS TIMESTAMP)", ["(CURRENT_TIMESTAMP(7) AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE)"] = "(CURRENT_TIMESTAMP AT TIME ZONE 'UTC')",
        ["(CURRENT_TIMESTAMP(7) AT LOCAL)"] = "CURRENT_TIMESTAMP", ["LOCALTIMESTAMP(7)"] = "LOCALTIMESTAMP", ["(SELECT 1)"] = "(SELECT 1 FROM RDB$DATABASE)"
    };

    public static string Of(SqlFragmentExpression fragment) => Typed(Fragments.GetValueOrDefault(fragment.Sql, fragment.Sql));

    // Types have no number of decimals there
    private static string Typed(string sql) => sql.Replace("TIMESTAMP(7)", "TIMESTAMP").Replace("TIME(7)", "TIME");

    private static Type Plain(Type t) => Nullable.GetUnderlyingType(t) ?? t;

    public static SqlFunctionExpression Of(SqlFunctionExpression f)
    {
        var first = f.Arguments is [{ } a, ..] ? Plain(a.Type) : null;
        // (a - b).TotalDays needs no TimeSpan
        if (f.Name == Totals && f.Arguments![0] is SqlFunctionExpression { Name: Form.Between } between)
            return Made("$CAST(DATEDIFF(MILLISECOND, {1}, {0}) / 1000E0 AS DOUBLE PRECISION)", between);
        var form = f.Name switch
        {
            Form.Between => throw NoSpans(),
            "BTRIM" => "$TRIM(BOTH {1} FROM {0})", "LTRIM" when f.Arguments!.Count == 2 => "$TRIM(LEADING {1} FROM {0})", "RTRIM" when f.Arguments!.Count == 2 => "$TRIM(TRAILING {1} FROM {0})",
            // ROUND goes away from zero
            "ROUND_HALF_EVEN" when f.Arguments!.Count == 1 => "$CASE WHEN ABS({0} - TRUNC({0})) = 0.5 THEN ROUND({0} / 2) * 2 ELSE ROUND({0}) END", "ROUND_HALF_EVEN" => "ROUND",
            "$EXTRACT(DAY FROM {0})" when first == typeof(TimeSpan) => "$CAST(EXTRACT(HOUR FROM {0}) * 0 AS INTEGER)",
            _ when f.Name == Form.Add("'1' DAY") && first == typeof(DateOnly) => "$DATEADD(DAY, {1}, {0})",
            _ when f.Name.StartsWith("$({0} * INTERVAL ", StringComparison.Ordinal) => throw NoSpans(),
            _ when f.Name.StartsWith("$LISTAGG(", StringComparison.Ordinal) && f.Arguments!.Count == 2 => f.Name.Contains("DISTINCT") ? "$LIST(DISTINCT {0}, {1})" : "$LIST({0}, {1})",
            _ when f.Name.StartsWith("$LISTAGG(", StringComparison.Ordinal) => throw new NotSupportedException("LIST of Firebird has no ORDER BY, so string.Join over rows in an order does not work."),
            _ => Forms.GetValueOrDefault(f.Name, f.Name)
        };
        form = Typed(form);
        return form == f.Name ? f : Made(form, f);

        SqlFunctionExpression Made(string name, SqlFunctionExpression from) => new(name, from.Arguments ?? [], f.IsNullable, from.ArgumentsPropagateNullability ?? [], f.Type, f.TypeMapping);
    }

    private static NotSupportedException NoSpans() => new("Firebird has no type for a span of time, and a TimeSpan is a time of day there. (a - b).TotalDays and the other totals work, and so do a.AddHours(n) and the like.");
}
