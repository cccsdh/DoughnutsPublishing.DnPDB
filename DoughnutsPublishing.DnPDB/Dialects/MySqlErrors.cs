namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The states and numbers that MySQL has for errors, which applications and handlers test.</summary>
internal static class MySqlErrors
{
    /// <summary>The same error with MySQL's state and number, if it does not have a number yet.</summary>
    public static DnpDbException Translated(DnpDbException ex)
    {
        if (ex.IsNumbered) return ex;
        var (state, number) = ex.SqlState switch
        {
            "42601" or "42611" or "42704" => ("42000", 1064),
            "42P01" => ("42S02", 1146), "42703" => ("42S22", 1054), "42702" => ("23000", 1052), "42712" => ("42000", 1066), "42P07" => ("42S01", 1050), "42701" => ("42S21", 1060), "42710" => ("42000", 1061),
            "23505" => ("23000", 1062), "23502" => ("23000", 1048), "23503" => ("23000", ex.Message.StartsWith("Rows of") ? 1451 : 1452), "23513" => ("HY000", 3819),
            "22001" => ("22001", 1406), "22003" => ("22003", 1264), "22007" => ("22007", 1292), "22012" => ("22012", 1365), "22018" => ("HY000", 1366),
            "42883" => ("42000", 1305), "0A000" => ("42000", 1235), "40001" => ("40001", 1213), "HYT00" => ("HY000", 1205), "3F000" => ("42000", 1049), "3B001" => ("42000", 1305), "21000" => ("21000", 1242),
            "42803" => ("42000", 1055), "42826" => ("21000", 1222), "42811" => ("HY000", 1353), "428C9" => ("HY000", 3105), "42P19" => ("HY000", 1462), "42830" => ("HY000", 1822), "2BP01" => ("HY000", 3730),
            "42P10" => ex.Message.StartsWith("ORDER BY") ? ("42S22", 1054) : ex.Message.StartsWith("The subquery") ? ("21000", 1241) : ("HY000", 3065),
            "07001" => ("HY000", 1210), "25006" => ("25006", 1792), "57014" or "08004" or "08001" or "08003" or "08006" => (null, 0),
            _ => ("HY000", 1105)
        };
        return state == null ? ex : ex.Restated(state, number);
    }
}
