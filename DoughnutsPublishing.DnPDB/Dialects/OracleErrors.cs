namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The numbers that Oracle has for errors. It has no states, so the one of ISO SQL stays.</summary>
internal static class OracleErrors
{
    public static DnpDbException Translated(DnpDbException ex)
    {
        if (ex.IsNumbered) return ex;
        var number = ex.SqlState switch
        {
            _ when ex.Message.Contains("is computed, and cannot be set") => 1733,
            "2200H" => 8004,
            "42601" when ex.Message.Contains("a table name") => 903,
            "42601" when ex.Message.Contains("expected a column name") => 3050,
            "42601" => ex.Message.Contains("expected a statement") ? 900 : ex.Message.Contains("the end") ? 936 : 933,
            "42P01" => 942, "42703" => 904, "42883" => 904, "42702" => 918, "42P07" or "42710" => 955, "42701" => 957, "42704" => 902, "3F000" => 1435,
            "23505" => 1, "23502" => 1400, "23503" => ex.Message.StartsWith("Rows of") ? 2292 : 2291, "23513" => 2290,
            "22001" => 12899, "22003" => 1426, "22007" => 1861, "22008" => 1841, "22012" => 1476, "22015" => 1873, "22018" => 1722,
            "42804" when ex.Message.StartsWith("There is no ") && ex.Message.Contains("in a value of type") => 30076,
            "42804" => ex.Message.Contains(" on one side of ") ? 1790 : 932, "42803" => 979, "42809" => 934, "42826" => 1789, "21000" => ex.Message.StartsWith("MERGE") ? 30926 : 1427, "3B001" => 1086, "42P19" => 1731, "42830" => 2270, "2BP01" => 2449, "42P16" => 2260, "42611" => 1727,
            "428C9" => 32795, "42846" => 932, "42P10" => 1785, "07001" => 1008, "25006" => 1456, "40001" => 8177, "HYT00" => 30006, "55000" => 8002, "0A000" => 3001,
            _ => 0
        };
        return number == 0 ? ex : ex.As(number);
    }
}
