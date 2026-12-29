namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The numbers that SQL Server has for errors, because scripts and applications test them, and what an error does to a batch.</summary>
internal static class SqlServerErrors
{
    public static int NumberOf(DnpDbException ex) => ex.SqlState switch
    {
        "23505" => ex.Message.Contains("unique index") ? 2601 : 2627,
        "23503" or "23513" => 547, "23502" => 515, "22012" => 8134, "22003" => ex.Message.Contains("TINYINT") || ex.Message.Contains("SMALLINT") ? 220 : 8115, "22001" => 2628, "22018" => 245, "22007" or "22008" => 241, "21000" => 512, "22011" => 537,
        "42P01" => 208, "42703" => 207, "42702" => 209, "42701" => 2705, "42P07" => 2714, "42710" => 2714, "42601" => 102, "42883" => 195, "42803" => 8120, "42804" => 206, "42846" => 529, "428C9" => 544,
        "42704" => 3728, "2BP01" => 3726, "3F000" => 2760, "42P02" => 137, "42P13" => 134, "07001" => 201, "54001" => 217, "25P01" => 3902, "3B001" => 6401, "25P02" => 3930, "25000" => 266,
        "40001" => 3960, "HYT00" => 1222, "57014" => -2, _ => 50000
    };

    /// <summary>Whether the batch goes on with its next statement.</summary>
    public static bool Continues(DnpDbException ex) =>
        ex.SqlState is ['2', '3', ..] or "22012" or "22003" or "22001" or "22011" or "22008" or "21000" or "428C9" or "42P07" or "42704" or "2BP01" or "25P01" or "25000" or "07001" or "42710" || ex.IsRaised;

    /// <summary>Whether the transaction is lost with it.</summary>
    public static bool Aborts(DnpDbException ex) => ex.SqlState is "22018" or "22007" or "40001";

    /// <summary>Whether it is found when a statement is compiled, so that TRY in the same procedure does not catch it.</summary>
    public static bool IsCompiling(DnpDbException ex) => ex.SqlState is "42P01" or "42703" or "42601" or "42702";

    /// <summary>What RAISERROR and FORMATMESSAGE make of %s, %d and the like.</summary>
    public static string Format(string text, IReadOnlyList<SqlValue> values)
    {
        var result = new System.Text.StringBuilder();
        var next = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '%' || i + 1 == text.Length) { result.Append(text[i]); continue; }
            var j = i + 1;
            if (text[j] == '%') { result.Append('%'); i = j; continue; }
            while (j < text.Length && text[j] is '-' or '+' or '0' or '#' or ' ' or '*' or '.' || j < text.Length && char.IsDigit(text[j])) j++;
            var flags = text[(i + 1)..j];
            while (j < text.Length && text[j] is 'l' or 'h' or 'I' or '6' or '4') j++;
            if (j == text.Length || text[j] is not ('d' or 'i' or 'u' or 's' or 'x' or 'X' or 'o')) { result.Append('%'); continue; }
            var v = next < values.Count ? values[next++] : SqlValue.Null;
            var shown = v.IsNull ? "(null)" : text[j] switch { 's' => v.Kind == Kind.String ? v.AsString : v.ToString(), 'x' => v.Bits.ToString("x"), 'X' => v.Bits.ToString("X"), 'o' => System.Convert.ToString(v.Bits, 8), _ => v.ToString() };
            var parts = flags.TrimStart('-', '+', '0', '#', ' ').Split('.');
            if (parts.Length > 1 && int.TryParse(parts[1], out var most) && text[j] == 's' && shown.Length > most) shown = shown[..most];
            if (int.TryParse(parts[0], out var width)) shown = flags.StartsWith('-') ? shown.PadRight(width) : shown.PadLeft(width, flags.StartsWith('0') ? '0' : ' ');
            result.Append(shown);
            i = j;
        }
        return result.ToString();
    }

    // ---- What functions tell about the session

    public static X? Bind(FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            case "@@ROWCOUNT": return Ask(SqlType.Integer, s => SqlValue.Int(s.RowCount));
            case "ROWCOUNT_BIG": return Ask(SqlType.BigInt, s => SqlValue.Int(s.RowCount));
            case "@@ERROR": return Ask(SqlType.Integer, s => SqlValue.Int(s.LastError));
            case "@@TRANCOUNT": return Ask(SqlType.Integer, s => SqlValue.Int(s.TransactionCount));
            case "XACT_STATE": return Ask(SqlType.SmallInt, s => SqlValue.Int(!s.InTransaction ? 0 : s.Doomed ? -1 : 1));
            case "@@NESTLEVEL": return Ask(SqlType.Integer, s => SqlValue.Int(s.Level));
            case "@@PROCID": return Ask(SqlType.Integer, s => SqlValue.Int(s.Procedure is { } p ? SqlServerCatalog.IdOf(p.Schema, p.Name) : 0));
            case "ERROR_NUMBER": return Ask(SqlType.Integer, s => s.Handled is { } e ? SqlValue.Int(e.Error.Number) : SqlValue.Null);
            case "ERROR_MESSAGE": return Ask(SqlServerTypes.NVarChar with { Length = 4000 }, s => s.Handled is { } e ? SqlValue.Str(e.Error.Message) : SqlValue.Null);
            case "ERROR_SEVERITY": return Ask(SqlType.Integer, s => s.Handled is { } e ? SqlValue.Int(e.Error.Severity) : SqlValue.Null);
            case "ERROR_STATE": return Ask(SqlType.Integer, s => s.Handled is { } e ? SqlValue.Int(e.Error.Condition) : SqlValue.Null);
            case "ERROR_LINE": return Ask(SqlType.Integer, s => s.Handled is { } e ? SqlValue.Int(e.Line) : SqlValue.Null);
            case "ERROR_PROCEDURE": return Ask(SqlServerTypes.NVarChar with { Length = 128 }, s => s.Handled?.Procedure is { } p ? SqlValue.Str(p) : SqlValue.Null);
            case "FORMATMESSAGE" when a.Length > 0: return new XCall(f.Name, SqlServerTypes.NVarChar, a, (_, v) => v[0].IsNull ? SqlValue.Null : SqlValue.Str(Format(v[0].AsString, v[1..])), strict: false);
        }
        return null;

        X Ask(SqlType type, Func<Session, SqlValue> ask) => a.Length > 0 ? throw Err.Make("42883", $"{f.Name} takes no arguments.", f.Pos) : new XCall(f.Name, type, a, (c, _) => ask(c.Session), true, true);
    }
}

/// <summary>An error that a CATCH block is about.</summary>
internal sealed record HandledError(DnpDbException Error, int Line, string? Procedure);
