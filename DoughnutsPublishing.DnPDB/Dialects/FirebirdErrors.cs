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
        made.Thrown = ex.Thrown;
        made.Traces.AddRange(ex.Traces);
        made.TracedTo = ex.TracedTo;
        return made;
    }

    public static string StateOf(int number, string other) => number switch
    {
        336397265 or 336397260 or 335545018 or 335545009 or 335544351 => "42000", 335544995 or 335544996 => "2F000", 335544321 => "22000", 335544779 => "22003", 335544334 => "22018", 335544810 => "22008", 335545214 => "22009", 335544702 => "22025", 335544569 or 335544361 or 335544359 or 335545137 or 335544362 or 335544880 or 335544606 or 335544884 => "42000",
        335544665 or 335544349 or 335544347 or 335544466 or 335544558 => "23000", 335544652 => "21000", 335544820 => "3B000", 335544853 => "22011", 335544439 => "39000", 335544336 or 335544345 => "40001", 335544436 => "00000", _ => other
    };

    /// <summary>The names that WHEN GDSCODE can have, of the errors that there are here. Others are taken, and never come.</summary>
    public static readonly Dictionary<string, int> Codes = new()
    {
        ["arith_except"] = 335544321, ["convert_error"] = 335544334, ["deadlock"] = 335544336, ["lock_conflict"] = 335544345, ["not_valid"] = 335544347, ["no_dup"] = 335544349, ["no_meta_update"] = 335544351,
        ["no_priv"] = 335544352, ["obj_in_use"] = 335544453, ["read_only_field"] = 335544359, ["read_only_trans"] = 335544361, ["read_only_view"] = 335544362, ["sqlerr"] = 335544436, ["udf_exception"] = 335544439,
        ["foreign_key"] = 335544466, ["except"] = 335544517, ["check_constraint"] = 335544558, ["dsql_error"] = 335544569, ["dsql_cursor_open_err"] = 335544834, ["expression_eval_err"] = 335544606, ["sing_select_err"] = 335544652,
        ["req_max_clones_exceeded"] = 335544663, ["unique_key_violation"] = 335544665, ["escape_invalid"] = 335544702, ["exception_integer_overflow"] = 335544779, ["date_range_exceeded"] = 335544810,
        ["invalid_savepoint"] = 335544820, ["bad_substring_length"] = 335544853, ["not_valid_for_var"] = 335544879, ["not_valid_for_cast"] = 335544880, ["eds_expl_tran_ctrl"] = 335544986
    };

    /// <summary>GDSCODE, SQLCODE and SQLSTATE, which say more about some errors than the provider for .NET does.</summary>
    public static (int Code, int Sql, string State) InPsql(DnpDbException ex)
    {
        if (ex.Thrown != null) return (335544517, -836, "HY000");
        var was = (ex.InnerException as DnpDbException)?.SqlState ?? ex.SqlState;
        return ex.Number switch
        {
            335544321 => (ex.Number, -802, was is "22012" or "22001" ? was : "22003"),
            335544569 => was switch { "42P01" => (ex.Number, -204, "42S02"), "42703" => (ex.Number, -206, "42S22"), _ => (ex.Number, -104, "42000") },
            335544351 => (ex.Number, -607, was switch { "42P01" or "42704" => "42S02", "42P07" or "42710" => "42S01", _ => "42000" }),
            335544334 => (ex.Number, -413, ex.SqlState), 335544665 or 335544349 => (ex.Number, -803, ex.SqlState), 335544347 or 335544879 or 335544880 => (ex.Number, -625, ex.SqlState),
            335544558 => (ex.Number, -297, ex.SqlState), 335544466 => (ex.Number, -530, ex.SqlState), 335544652 => (ex.Number, -811, ex.SqlState), 335544606 => (ex.Number, -833, ex.SqlState),
            335544702 => (ex.Number, -105, ex.SqlState), 335544336 => (ex.Number, -913, ex.SqlState), 335544834 => (ex.Number, -501, ex.SqlState), 335544359 or 335544362 => (ex.Number, -150, ex.SqlState),
            335544361 => (ex.Number, -817, ex.SqlState), _ => (ex.Number, -901, ex.SqlState)
        };
    }

    /// <summary>The text with the places that it came through.</summary>
    public static string WithPlaces(DnpDbException ex) => ex.Traces.Count == 0 ? ex.Message : $"{ex.Message}\n{string.Join('\n', ex.Traces.Select(t => t.Program))}";

    /// <summary>What a client gets to see.</summary>
    public static DnpDbException Shown(DnpDbException ex) => ex.Traces.Count == 0 ? ex : ex.With(WithPlaces(ex));

    /// <summary>A statement that Firebird does not take.</summary>
    public static DnpDbException Wrong(string message, int position = -1) => Err.Make("42000", message, position).As(335544569);
}
