using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Query;

/// <summary>How Oracle writes what the translators give in ISO SQL. A time of day is an interval since midnight there.</summary>
internal static class OracleForms
{
    private const string Since1970 = "(SYS_EXTRACT_UTC({0}) - TIMESTAMP '1970-01-01 00:00:00')";
    private const string TimeOfDay = "$(CAST({0} AS TIMESTAMP(7)) - TRUNC({0}))";

    private static string Seconds(string interval) => $"(EXTRACT(DAY FROM {interval}) * 86400 + EXTRACT(HOUR FROM {interval}) * 3600 + EXTRACT(MINUTE FROM {interval}) * 60 + EXTRACT(SECOND FROM {interval}))";

    // Goes around midnight
    private static string Clock(string interval) =>
        $"$(CASE WHEN {interval} < INTERVAL '0' DAY THEN INTERVAL '1' DAY ELSE INTERVAL '0' DAY END + {interval} - EXTRACT(DAY FROM {interval}) * INTERVAL '1' DAY)";

    private static readonly Dictionary<string, string> Forms = new()
    {
        [Form.Position] = "$INSTR({1}, {0})", [Form.From] = "$SUBSTR({0}, {1})", [Form.FromFor] = "$SUBSTR({0}, {1}, {2})", ["CHAR_LENGTH"] = "LENGTH", ["CEILING"] = "CEIL", ["RANDOM_UUID"] = "SYS_GUID",
        ["LOG10"] = "$LOG(10, {0})", ["ROUND_HALF_EVEN"] = "ROUND_TIES_TO_EVEN",
        ["$({0} LIKE_REGEX {1})"] = "$REGEXP_LIKE({0}, {1})", ["$({0} LIKE_REGEX {1} FLAG '')"] = "$REGEXP_LIKE({0}, {1})", ["$({0} LIKE_REGEX {1} FLAG 'i')"] = "$REGEXP_LIKE({0}, {1}, 'i')",
        ["$CAST({0} * 0.017453292519943295E0 AS REAL)"] = "$CAST({0} * 0.017453292519943295D AS BINARY_FLOAT)", ["$CAST({0} * 57.29577951308232E0 AS REAL)"] = "$CAST({0} * 57.29577951308232D AS BINARY_FLOAT)",
        ["$({0} * 0.017453292519943295E0)"] = "$({0} * 0.017453292519943295D)", ["$({0} * 57.29577951308232E0)"] = "$({0} * 57.29577951308232D)",

        ["$CAST({0} * CAST(POWER(2, {1}) AS BIGINT) AS BIGINT)"] = "$({0} * POWER(2, {1}))", ["$CAST({0} * CAST(POWER(2, {1}) AS BIGINT) AS INTEGER)"] = "$({0} * POWER(2, {1}))",
        ["$CAST(FLOOR(CAST({0} AS DECFLOAT) / CAST(POWER(2, {1}) AS BIGINT)) AS BIGINT)"] = "$FLOOR({0} / POWER(2, {1}))",
        ["$CAST(FLOOR(CAST({0} AS DECFLOAT) / CAST(POWER(2, {1}) AS BIGINT)) AS INTEGER)"] = "$FLOOR({0} / POWER(2, {1}))",

        // Dates and times. A DATE has a time of day there
        [Form.Cast("DATE")] = "$TRUNC({0})", [Form.Cast("TIME(7)")] = TimeOfDay, [Form.Utc] = "$({0} AT TIME ZONE 'UTC')",
        [Form.TimeBetween] = "$(CASE WHEN {0} >= {1} THEN {0} - {1} ELSE {0} - {1} + INTERVAL '1' DAY END)",
        ["$CAST(CAST({0} AS DATE) AS TIMESTAMP(7))"] = "$CAST(TRUNC({0}) AS TIMESTAMP(7))",
        ["$((CAST({0} AS TIMESTAMP(7)) - CAST(CAST({0} AS DATE) AS TIMESTAMP(7))) DAY(8) TO SECOND(7))"] = TimeOfDay,
        ["$CAST(TIME '00:00:00' + {0} AS TIME(7))"] = Clock("{0}"), ["$(({0} - TIME '00:00:00') DAY(8) TO SECOND(7))"] = "$({0})",
        ["$(CAST({0} AS TIMESTAMP(7)) + ({1} - TIME '00:00:00') HOUR TO SECOND(7))"] = "$(CAST({0} AS TIMESTAMP(7)) + {1})",
        ["$CAST(FLOOR(EXTRACT(SECOND FROM CAST(({0} - TIMESTAMP '1970-01-01 00:00:00+00:00') DAY(8) TO SECOND(7) AS INTERVAL SECOND(18, 7)))) AS BIGINT)"] = $"$FLOOR({Seconds(Since1970)})",
        ["$CAST(FLOOR(EXTRACT(SECOND FROM CAST(({0} - TIMESTAMP '1970-01-01 00:00:00+00:00') DAY(8) TO SECOND(7) AS INTERVAL SECOND(18, 7))) * 1000) AS BIGINT)"] = $"$FLOOR({Seconds(Since1970)} * 1000)",
        ["$CAST(EXTRACT(SECOND FROM CAST({0} AS INTERVAL SECOND(18, 7))) AS DOUBLE PRECISION)"] = $"$CAST({Seconds("{0}")} AS BINARY_DOUBLE)",
        // Before 1582 Oracle counts days in another calendar
        ["$EXTRACT(DAY FROM ({0} - DATE '0001-01-01') DAY(7))"] = "$({0} - DATE '2000-01-01' + 730119)",
        [Form.Extract("DAY_OF_YEAR")] = "$TO_NUMBER(TO_CHAR({0}, 'DDD'))", [Form.Extract("ISO_DAY_OF_WEEK")] = "$(TRUNC({0}) - TRUNC({0}, 'IW') + 1)",
        ["$CAST(EXTRACT(SECOND FROM {0}) AS INTEGER)"] = "$TRUNC(EXTRACT(SECOND FROM {0}))",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000, 1000) AS INTEGER)"] = "$TRUNC(MOD(EXTRACT(SECOND FROM {0}) * 1000, 1000))",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000000, 1000) AS INTEGER)"] = "$TRUNC(MOD(EXTRACT(SECOND FROM {0}) * 1000000, 1000))",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000000000, 1000) AS INTEGER)"] = "$TRUNC(MOD(EXTRACT(SECOND FROM {0}) * 1000000000, 1000))"
    };

    private static readonly Dictionary<string, string> Fragments = new()
    {
        ["CAST(CURRENT_TIMESTAMP(7) AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE AS TIMESTAMP(7))"] = "SYS_EXTRACT_UTC(SYSTIMESTAMP)", ["(CURRENT_TIMESTAMP(7) AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE)"] = "(SYSTIMESTAMP AT TIME ZONE 'UTC')",
        ["(CURRENT_TIMESTAMP(7) AT LOCAL)"] = "CURRENT_TIMESTAMP(7)", ["CAST(CURRENT_DATE AS TIMESTAMP(7))"] = "CAST(TRUNC(CURRENT_DATE) AS TIMESTAMP(7))"
    };

    private static Type Plain(Type t) => Nullable.GetUnderlyingType(t) ?? t;

    public static string Of(SqlFragmentExpression fragment) => Fragments.GetValueOrDefault(fragment.Sql, fragment.Sql);

    /// <summary>The name or form for a function.</summary>
    public static string Of(SqlFunctionExpression f)
    {
        var first = f.Arguments is [{ } a, ..] ? Plain(a.Type) : null;
        if (f.Name == Form.Position && Plain(f.Arguments![1].Type) == typeof(byte[])) return "$DBMS_LOB.INSTR({1}, {0})";
        if (f.Name == "BTRIM" && f.Arguments!.Count == 2) return "$LTRIM(RTRIM({0}, {1}), {1})";
        if (Forms.TryGetValue(f.Name, out var form)) return form;
        if (first == typeof(TimeOnly) && f.Name is Form.Plus or Form.Minus) return Clock(f.Name[1..]);
        if (!f.Name.StartsWith("$({0} + {1} * INTERVAL ", StringComparison.Ordinal)) return f.Name;
        if (first == typeof(TimeOnly)) return Clock(f.Name[1..]);
        // The day must exist in that month: INTERVAL fails, and ADD_MONTHS makes the last day of one the last of the other
        var months = f.Name.EndsWith("YEAR)", StringComparison.Ordinal) ? "{1} * 12" : f.Name.EndsWith("MONTH)", StringComparison.Ordinal) ? "{1}" : null;
        if (months == null) return f.Name;
        // With an offset, by how much its local time moves
        if (first == typeof(DateTimeOffset)) return $"$({{0}} + ({Moved("CAST({0} AS TIMESTAMP(7))")} - CAST({{0}} AS TIMESTAMP(7))))";
        if (first != typeof(DateOnly)) return "$" + Moved("{0}");
        var start = $"ADD_MONTHS(TRUNC({{0}}, 'MM'), {months})";
        var date = $"{start} + LEAST(EXTRACT(DAY FROM {{0}}), EXTRACT(DAY FROM LAST_DAY({start}))) - 1";
        return $"$({date})";

        string Moved(string value)
        {
            var first = $"ADD_MONTHS(TRUNC({value}, 'MM'), {months})";
            return $"(CAST({first} + LEAST(EXTRACT(DAY FROM {value}), EXTRACT(DAY FROM LAST_DAY({first}))) - 1 AS TIMESTAMP(7)) + (CAST({value} AS TIMESTAMP(7)) - TRUNC({value})))";
        }
    }
}
