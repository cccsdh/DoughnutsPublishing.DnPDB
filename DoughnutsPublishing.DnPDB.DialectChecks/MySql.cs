using System.Globalization;
using MySqlConnector;

/// <summary>MySQL, asked through the ADO.NET driver MySqlConnector.</summary>
internal sealed class MySql(string connection, string database) : IDatabase
{
    private MySqlConnection? _db;

    public void Reset()
    {
        _db?.Dispose();
        var text = new MySqlConnectionStringBuilder(connection) { Pooling = false, AllowUserVariables = true };
        _db = new MySqlConnection(text.ConnectionString);
        _db.Open();
        // Functions that do not say whether they are deterministic are an error otherwise, as long as there is a binary log
        foreach (var sql in new[] { "SET GLOBAL log_bin_trust_function_creators = 1", $"DROP DATABASE IF EXISTS {database}", $"CREATE DATABASE {database}", $"USE {database}" })
        {
            using var c = new MySqlCommand(sql, _db);
            c.ExecuteNonQuery();
        }
    }

    public string Run(string sql)
    {
        var (rows, any) = (new List<string>(), false);
        try
        {
            using var c = new MySqlCommand(sql, _db);
            using var r = c.ExecuteReader();
            do
            {
                any |= r.FieldCount > 0;
                while (r.Read()) rows.Add(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => Text(r, i))));
            }
            while (r.NextResult());
            r.Close();
            return any ? rows.Count == 0 ? "rows" : "rows\n" + string.Join("\n", rows) : $"count {r.RecordsAffected}";
        }
        catch (MySqlException ex) { return $"error {ex.SqlState} {ex.Number} {ex.Message}"; }
    }

    private static string Text(MySqlDataReader r, int i)
    {
        if (r.IsDBNull(i)) return "NULL";
        object value;
        try { value = r.GetValue(i); }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { return "not for .NET: " + ex.Message; }
        return value switch
        {
            bool b => b ? "TRUE" : "FALSE",
            byte[] b => $"X'{Convert.ToHexString(b)}'",
            DateTime d when r.GetDataTypeName(i) == "DATE" => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            var o => o.ToString()!
        };
    }

    public void Dispose() => _db?.Dispose();
}
