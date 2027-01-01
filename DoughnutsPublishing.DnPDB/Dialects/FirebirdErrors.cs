namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The states and numbers that Firebird's provider for .NET gives for errors.</summary>
internal static class FirebirdErrors
{
    /// <summary>What an error is there. Where a definition fails, the number says only that.</summary>
    public static DnpDbException Translated(DnpDbException ex, bool defines = false)
    {
        if (ex.IsSettled) return ex;
        var (state, number) = ex.IsNumbered && ex.Number > 335544320 ? (StateOf(ex.Number, ex.SqlState), ex.Number) : ex.SqlState switch
        {
            "42P07" or "42710" or "42701" or "2BP01" or "42830" or "55006" or "42P16" or "42704" or "3F000" or "428C9" => ("42000", defines ? 335544351 : 335544569),
            "42601" or "42P01" or "42703" or "42883" or "42702" or "42803" or "42P10" or "42826" or "42804" or "42611" or "42809" or "42P02" or "42P20" or "42P13" or "42846" or "42000" => ("42000", defines && ex.SqlState is not ("42601" or "42611") ? 335544351 : 335544569),
            "0A000" => ("0A000", 335544569),
            "22012" or "22001" or "22003" or "22015" => ("22000", 335544321),
            "22018" or "22007" => ("22018", 335544334),
            "22008" => ("22008", 335544810),
            "22009" => ("22009", 335545214),
            "22011" => ("22011", 335544853),
            "22025" or "22019" => ("22025", 335544702),
            "23505" => ("23000", 335544665),
            "23502" => ("23000", 335544347),
            "23503" or "23001" => ("23000", 335544466),
            "23513" or "44000" => ("23000", 335544558),
            "23514" => ("23000", 335544347),
            "55000" => ("42000", 335544362),
            "21000" => ("21000", 335544652),
            "3B001" => ("3B000", 335544820),
            "25006" => ("42000", 335544361),
            "40001" => ("40001", 335544336),
            "HYT00" => ("40001", 335544345),
            "54001" => ("54001", 335544663),
            _ => (ex.SqlState, 0)
        };
        if (number == 0) return ex;
        var made = ex.Restated(state, number);
        made.IsSettled = true;
        return made;
    }

    public static string StateOf(int number, string other) => number switch
    {
        335544321 => "22000", 335544779 => "22003", 335544334 => "22018", 335544810 => "22008", 335545214 => "22009", 335544702 => "22025", 335544569 or 335544351 or 335544361 or 335544359 or 335545137 or 335544362 or 335544880 or 335544606 or 335544884 => "42000",
        335544665 or 335544349 or 335544347 or 335544466 or 335544558 => "23000", 335544652 => "21000", 335544820 => "3B000", 335544853 => "22011", 335544439 => "39000", 335544336 or 335544345 => "40001", 335544436 => "00000", _ => other
    };

    /// <summary>A statement that Firebird does not take.</summary>
    public static DnpDbException Wrong(string message, int position = -1) => Err.Make("42000", message, position).As(335544569);
}
