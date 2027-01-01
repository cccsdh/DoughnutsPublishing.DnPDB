using System.Collections;
using System.Globalization;
using DuckDB.NET.Data;

/// <summary>DuckDB, which runs in this process. The databases are in memory, so their names do not matter.</summary>
internal sealed class DuckDb : IDatabase
{
    private DuckDBConnection? _db;

    public void Reset()
    {
        _db?.Dispose();
        _db = new DuckDBConnection("Data Source=:memory:");
        _db.Open();
        // Otherwise, TIMESTAMPTZ is shown in the time zone of the computer
        Run("SET TimeZone = 'UTC'");
    }

    public string Run(string sql)
    {
        var (rows, any) = (new List<string>(), false);
        try
        {
            using var c = _db!.CreateCommand();
            c.CommandText = sql;
            using var r = c.ExecuteReader();
            do
            {
                any |= r.FieldCount > 0;
                while (r.Read()) rows.Add(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "NULL" : Text(Value(r, i)))));
            }
            while (r.NextResult());
            return rows.Count > 0 || any && r.RecordsAffected < 0 ? rows.Count == 0 ? "rows" : "rows\n" + string.Join("\n", rows) : $"count {r.RecordsAffected}";
        }
        // It has no codes, so the text says what kind of error it is
        catch (DuckDBException ex) { return $"error ? {ex.Message}"; }
    }

    private static object Value(DuckDBDataReader r, int i)
    {
        try { return r.GetDataTypeName(i) == "TimestampTz" ? r.GetDateTime(i).ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF+00:00", CultureInfo.InvariantCulture) : r.GetValue(i); }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or InvalidCastException or OverflowException) { return "not for .NET: " + ex.Message; }
    }

    private static string Text(object? value) => value switch
    {
        null or DBNull => "NULL",
        bool b => b ? "TRUE" : "FALSE",
        string s => s,
        byte[] b => $"X'{Convert.ToHexString(b)}'",
        Stream s => Bytes(s),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        IDictionary d => "{" + string.Join(",", d.Keys.Cast<object>().Select(k => $"{Text(k)}={Text(d[k])}")) + "}",
        IEnumerable a => "{" + string.Join(",", a.Cast<object?>().Select(Text)) + "}",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        var o => o.ToString()!
    };

    private static string Bytes(Stream s)
    {
        using var m = new MemoryStream();
        s.CopyTo(m);
        return $"X'{Convert.ToHexString(m.ToArray())}'";
    }

    public void Dispose() => _db?.Dispose();
}
