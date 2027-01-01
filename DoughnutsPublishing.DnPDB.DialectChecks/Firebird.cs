using System.Globalization;
using FirebirdSql.Data.FirebirdClient;
using FirebirdSql.Data.Types;

/// <summary>Firebird, asked through its ADO.NET driver. Each database is a file of the server.</summary>
internal sealed class Firebird(string connection, string database) : IDatabase
{
    private FbConnection? _db;
    private FbTransaction? _transaction;

    public void Reset()
    {
        _transaction = null;
        _db?.Dispose();
        var text = new FbConnectionStringBuilder(connection) { Database = $"/var/lib/firebird/data/{database}.fdb", Pooling = false, Charset = "UTF8", Dialect = 3 }.ConnectionString;
        // Indexes on long strings need large pages
        FbConnection.CreateDatabase(text, 32768, false, true);
        _db = new FbConnection(text);
        _db.Open();
    }

    public string Run(string sql)
    {
        try
        {
            // The driver keeps these for itself
            switch (sql.Trim().TrimEnd(';').ToUpperInvariant())
            {
                case "SET TRANSACTION": _transaction = _db!.BeginTransaction(); return "count -1";
                case "COMMIT": _transaction?.Commit(); _transaction = null; return "count -1";
                case "ROLLBACK": _transaction?.Rollback(); _transaction = null; return "count -1";
            }
            using var c = new FbCommand(sql, _db, _transaction);
            using var r = c.ExecuteReader();
            var rows = new List<string>();
            while (r.Read()) rows.Add(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => Text(r, i))));
            var any = r.FieldCount > 0;
            r.Close();
            return any ? rows.Count == 0 ? "rows" : "rows\n" + string.Join("\n", rows) : $"count {r.RecordsAffected}";
        }
        catch (FbException ex) { return $"error {ex.SQLSTATE} {ex.ErrorCode} {ex.Message.ReplaceLineEndings(" ")}"; }
    }

    private static string Text(FbDataReader r, int i)
    {
        if (r.IsDBNull(i)) return "NULL";
        object value;
        try { value = r.GetValue(i); }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException) { return "not for .NET: " + ex.Message; }
        return value switch
        {
            bool b => b ? "TRUE" : "FALSE",
            byte[] b => $"X'{Convert.ToHexString(b)}'",
            DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            TimeSpan t => t.ToString("c"),
            FbZonedDateTime z => $"{Local(z).ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture)}",
            FbDecFloat f => Plain(f),
            FbZonedTime z => $"{z.Time:c} {z.TimeZone}",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            var o => o.ToString()!
        };
    }

    private static DateTimeOffset Local(FbZonedDateTime z)
    {
        var utc = new DateTimeOffset(DateTime.SpecifyKind(z.DateTime, DateTimeKind.Utc));
        return TimeSpan.TryParse(z.TimeZone.TrimStart('+'), CultureInfo.InvariantCulture, out var offset) ? utc.ToOffset(offset) : TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.FindSystemTimeZoneById(z.TimeZone));
    }

    // As the 28 digits of a decimal, without zeros at the end
    private static string Plain(FbDecFloat f)
    {
        var (n, e) = (f.Coefficient, f.Exponent);
        while (n != 0 && n % 10 == 0) { n /= 10; e++; }
        if (!decimal.TryParse($"{n}E{e}", NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return f.ToString();
        return d.ToString("G29", CultureInfo.InvariantCulture) is var s && s.Contains('E') ? d.ToString(CultureInfo.InvariantCulture) : s;
    }

    public void Dispose() => _db?.Dispose();
}
