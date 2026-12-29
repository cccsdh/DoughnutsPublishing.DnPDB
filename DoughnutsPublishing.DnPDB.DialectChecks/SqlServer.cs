using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

/// <summary>Microsoft SQL Server, asked through its ADO.NET driver.</summary>
internal sealed partial class SqlServer(string connection, string database) : IDatabase
{
    private SqlConnection? _db;

    [GeneratedRegex(@"^\s*GO\s*;?\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Go { get; }

    public void Reset()
    {
        _db?.Dispose();
        var text = new SqlConnectionStringBuilder(connection) { Pooling = false, TrustServerCertificate = true, InitialCatalog = "master" };
        using (var master = new SqlConnection(text.ConnectionString))
        {
            master.Open();
            using var c = new SqlCommand($"IF DB_ID('{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}] END; CREATE DATABASE [{database}]", master);
            c.ExecuteNonQuery();
        }
        text.InitialCatalog = database;
        _db = new SqlConnection(text.ConnectionString);
        _db.Open();
    }

    public string Run(string sql)
    {
        var (rows, any, count) = (new List<string>(), false, -1);
        try
        {
            foreach (var batch in Go.Split(sql))
            {
                if (string.IsNullOrWhiteSpace(batch)) continue;
                using var c = new SqlCommand(batch, _db);
                using var r = c.ExecuteReader();
                do
                {
                    any |= r.FieldCount > 0;
                    while (r.Read()) rows.Add(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => Text(r, i))));
                }
                while (r.NextResult());
                count = r.RecordsAffected;
            }
            return any ? rows.Count == 0 ? "rows" : "rows\n" + string.Join("\n", rows) : $"count {count}";
        }
        catch (SqlException ex) { return $"error {State(ex)} {ex.Number} {ex.Message}"; }
    }

    // The SQLSTATE that DnPDB has for the same mistake
    private static string State(SqlException ex) => ex.Number switch
    {
        2627 or 2601 => "23505",
        547 => ex.Message.Contains("CHECK constraint") ? "23513" : "23503",
        515 => "23502",
        8134 => "22012",
        208 => "42P01",
        2714 => "42P07",
        207 => "42703",
        245 or 8114 or 235 => "22018",
        241 or 295 or 242 => "22007",
        8115 or 220 or 248 or 232 or 8170 => "22003",
        536 => "22011",
        289 => "22008",
        2628 or 8152 => "22001",
        8169 => "22018",
        206 or 8117 => "42804",
        156 or 102 or 213 or 1038 or 13605 => "42601",
        265 or 8156 => "42701",
        271 or 273 or 544 or 545 or 8102 => "428C9",
        4403 or 4405 => "42809",
        13608 => "22035",
        8672 => "21000",
        _ => "?????"
    };

    private static string Text(SqlDataReader r, int i)
    {
        if (r.IsDBNull(i)) return "NULL";
        // Up to 38 digits
        if (r.GetDataTypeName(i) is "decimal" or "numeric") return r.GetSqlDecimal(i).ToString();
        return r.GetValue(i) switch
        {
            bool b => b ? "TRUE" : "FALSE",
            byte[] b => $"X'{Convert.ToHexString(b)}'",
            DateTime d when r.GetDataTypeName(i) == "date" => d.ToString("yyyy-MM-dd"),
            DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF"),
            DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz"),
            TimeSpan t => new TimeOnly(t.Ticks).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            var o => o.ToString()!
        };
    }

    public void Dispose() => _db?.Dispose();
}
