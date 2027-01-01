using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Query;

/// <summary>How DuckDB writes what the translators give in ISO SQL. Most of it is understood as it is.</summary>
internal static class DuckDbForms
{
    private static readonly Dictionary<string, string> Forms = new()
    {
        // A time with an offset is a point in time there, which has no offset of its own
        [Form.Utc] = "$({0})", [Form.Extract("DAY_OF_YEAR")] = "$EXTRACT(DOY FROM {0})", [Form.Extract("ISO_DAY_OF_WEEK")] = "$EXTRACT(ISODOW FROM {0})",
        // Seconds are whole there, and the smaller fields bring them along
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000, 1000) AS INTEGER)"] = "$CAST((EXTRACT(MICROSECOND FROM {0}) // 1000) % 1000 AS INTEGER)",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000000, 1000) AS INTEGER)"] = "$CAST(EXTRACT(MICROSECOND FROM {0}) % 1000 AS INTEGER)",
        ["$CAST(MOD(EXTRACT(SECOND FROM {0}) * 1000000000, 1000) AS INTEGER)"] = "$CAST(EXTRACT(MICROSECOND FROM {0}) * 0 AS INTEGER)",
        ["$CAST(EXTRACT(SECOND FROM CAST({0} AS INTERVAL SECOND(18, 7))) AS DOUBLE PRECISION)"] = "$EPOCH({0})",
        ["$CAST(FLOOR(EXTRACT(SECOND FROM CAST(({0} - TIMESTAMP '1970-01-01 00:00:00+00:00') DAY(8) TO SECOND(7) AS INTERVAL SECOND(18, 7)))) AS BIGINT)"] = "$CAST(FLOOR(EPOCH({0})) AS BIGINT)",
        ["$CAST(FLOOR(EXTRACT(SECOND FROM CAST(({0} - TIMESTAMP '1970-01-01 00:00:00+00:00') DAY(8) TO SECOND(7) AS INTERVAL SECOND(18, 7))) * 1000) AS BIGINT)"] = "$CAST(FLOOR(EPOCH_US({0}) / 1000) AS BIGINT)"
    };

    private static readonly Dictionary<string, string> Fragments = new()
    {
        ["CAST(CURRENT_TIMESTAMP(7) AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE AS TIMESTAMP(7))"] = "(CURRENT_TIMESTAMP AT TIME ZONE 'UTC')", ["(CURRENT_TIMESTAMP(7) AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE)"] = "CURRENT_TIMESTAMP",
        ["(CURRENT_TIMESTAMP(7) AT LOCAL)"] = "CURRENT_TIMESTAMP", ["LOCALTIMESTAMP(7)"] = "LOCALTIMESTAMP"
    };

    public static string Of(SqlFragmentExpression fragment) => Fragments.GetValueOrDefault(fragment.Sql, fragment.Sql);

    public static string Of(SqlFunctionExpression f)
    {
        if (f.Name is "LPAD" or "RPAD" && f.Arguments!.Count == 2) return $"${f.Name}({{0}}, {{1}}, ' ')";
        var form = Forms.GetValueOrDefault(f.Name, f.Name);
        if (f.Arguments is not [{ } first, ..] || (Nullable.GetUnderlyingType(first.Type) ?? first.Type) != typeof(DateTimeOffset)) return form;
        // .NET gets these times in UTC, so their hours and days are those of UTC too, whatever the time zone of the session
        const string utc = "({0} AT TIME ZONE 'UTC')";
        if (form.StartsWith("$({0} + {1} * INTERVAL ", StringComparison.Ordinal)) return $"$({form[1..].Replace("{0}", utc)} AT TIME ZONE 'UTC')";
        return form.StartsWith("$EXTRACT(", StringComparison.Ordinal) || form.Contains("(EXTRACT(", StringComparison.Ordinal) || form.Contains("EPOCH", StringComparison.Ordinal) || form.Contains("CAST({0} AS ", StringComparison.Ordinal) ? form.Replace("{0}", utc) : form;
    }
}
