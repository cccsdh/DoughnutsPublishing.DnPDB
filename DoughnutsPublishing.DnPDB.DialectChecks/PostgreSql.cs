using System.Globalization;
using Npgsql;
using NpgsqlTypes;

/// <summary>PostgreSQL, asked through its ADO.NET driver.</summary>
internal sealed class PostgreSql(string connection, string database) : IDatabase
{
    private NpgsqlConnection? _db;
    private readonly List<string> _said = [];

    public void Reset()
    {
        _db?.Dispose();
        var text = new NpgsqlConnectionStringBuilder(connection) { Pooling = false, Database = "postgres", ArrayNullabilityMode = ArrayNullabilityMode.PerInstance };
        using (var server = new NpgsqlConnection(text.ConnectionString))
        {
            server.Open();
            foreach (var sql in new[] { $"DROP DATABASE IF EXISTS {database} WITH (FORCE)", $"CREATE DATABASE {database}" })
            {
                using var c = new NpgsqlCommand(sql, server);
                c.ExecuteNonQuery();
            }
        }
        text.Database = database;
        _db = new NpgsqlConnection(text.ConnectionString);
        // What RAISE says
        _db.Notice += (_, e) => { if (e.Notice.Routine == "exec_stmt_raise") _said.Add("! " + e.Notice.MessageText); };
        _db.Open();
    }

    public string Run(string sql)
    {
        var (rows, any) = (new List<string>(), false);
        _said.Clear();
        try
        {
            using var c = new NpgsqlCommand(sql, _db);
            using var r = c.ExecuteReader();
            do
            {
                any |= r.FieldCount > 0;
                while (r.Read()) rows.Add(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => Text(r, i))));
            }
            while (r.NextResult());
            r.Close();
            rows.AddRange(_said);
            any |= _said.Count > 0;
            // The driver reads the types only once
            if (System.Text.RegularExpressions.Regex.IsMatch(sql, @"\b(TYPE|DOMAIN)\b")) _db!.ReloadTypes();
            return any ? rows.Count == 0 ? "rows" : "rows\n" + string.Join("\n", rows) : $"count {r.RecordsAffected}";
        }
        catch (PostgresException ex) { return $"error {ex.SqlState} {ex.MessageText}"; }
    }

    private static string Text(NpgsqlDataReader r, int i)
    {
        if (r.IsDBNull(i)) return "NULL";
        var type = r.GetDataTypeName(i);
        if (type.StartsWith("interval") && !type.EndsWith("]")) { var v = r.GetFieldValue<NpgsqlInterval>(i); return $"{v.Months}m {v.Days}d {new TimeSpan(v.Time * 10).ToString("c")}"; }
        object value;
        try { value = r.GetValue(i); }
        // Types that the driver does not know, such as those of the script
        catch (Exception ex) when (ex is InvalidCastException or NotSupportedException or OverflowException) { return type == "numeric" ? "more digits than a decimal has" : r.GetFieldValue<string>(i); }
        return Text(value);
    }

    // As in SqlScriptTests
    private static string Text(object? value) => value switch
    {
        null or DBNull => "NULL",
        bool b => b ? "TRUE" : "FALSE",
        byte[] b => $"X'{Convert.ToHexString(b)}'",
        Array a => "{" + string.Join(",", a.Cast<object?>().Select(Text)) + "}",
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTime { Kind: DateTimeKind.Utc } d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF+00:00", CultureInfo.InvariantCulture),
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        TimeSpan t => $"0m 0d {t:c}",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        var o => o.ToString()!
    };

    public void Dispose() => _db?.Dispose();
}
