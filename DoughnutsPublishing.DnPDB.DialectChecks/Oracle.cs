using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;

/// <summary>Oracle, asked through its ADO.NET driver. A database is a schema here, which is a user; the connection string is that of one who may create users.</summary>
internal sealed partial class OracleDb(string connection, string schema) : IDatabase
{
    private OracleConnection? _db;

    public void Reset()
    {
        _db?.Dispose();
        using (var admin = Open(connection))
        {
            try { Execute(admin, $"DROP USER {schema} CASCADE"); }
            catch (OracleException ex) when (ex.Number == 1918) { }
            Execute(admin, $"CREATE USER {schema} IDENTIFIED BY {schema} QUOTA UNLIMITED ON USERS");
            Execute(admin, $"GRANT CONNECT, RESOURCE, CREATE VIEW, CREATE SYNONYM, CREATE MATERIALIZED VIEW TO {schema}");
        }
        _db = Open(new OracleConnectionStringBuilder(connection) { UserID = schema, Password = schema }.ConnectionString);
        // The driver takes the settings of Windows, but the scripts expect those of a new server
        Execute(_db, "ALTER SESSION SET NLS_LANGUAGE = 'AMERICAN' NLS_TERRITORY = 'AMERICA' TIME_ZONE = '+00:00'");
        Execute(_db, "BEGIN DBMS_OUTPUT.ENABLE(NULL); END;");
    }

    private static OracleConnection Open(string text)
    {
        var db = new OracleConnection(new OracleConnectionStringBuilder(text) { Pooling = false }.ConnectionString);
        db.Open();
        return db;
    }

    private static void Execute(OracleConnection db, string sql)
    {
        using var c = new OracleCommand(sql, db);
        c.ExecuteNonQuery();
    }

    // Oracle wants no semicolon after a statement, but does after a block or a program
    [GeneratedRegex(@"^\s*(BEGIN|DECLARE|<<|CREATE\s+(OR\s+REPLACE\s+)?((NON)?EDITIONABLE\s+)?(PROCEDURE|FUNCTION|TRIGGER|PACKAGE|TYPE)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex Program { get; }

    public string Run(string sql)
    {
        sql = sql.TrimEnd();
        if (sql.EndsWith("\n/")) sql = sql[..^2].TrimEnd();
        if (!Program.IsMatch(sql)) sql = sql.TrimEnd(';');
        var (rows, any) = (new List<string>(), false);
        try
        {
            using var c = new OracleCommand(sql, _db) { BindByName = true, InitialLONGFetchSize = -1 };
            using var r = c.ExecuteReader();
            do
            {
                any |= r.FieldCount > 0;
                while (r.FieldCount > 0 && r.Read()) rows.Add(string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => Text(r, i))));
            }
            while (r.NextResult());
            r.Close();
            if (Program.IsMatch(sql) || sql.Contains('(')) rows.InsertRange(0, Lines());
            any |= rows.Count > 0;
            return any ? rows.Count == 0 ? "rows" : "rows\n" + string.Join("\n", rows) : $"count {r.RecordsAffected}";
        }
        catch (OracleException ex)
        {
            // What was said before the error is not compared
            Lines();
            return $"error - {ex.Number} {ex.Message}";
        }
    }

    // What DBMS_OUTPUT.PUT_LINE said
    private List<string> Lines()
    {
        using var c = new OracleCommand("BEGIN DBMS_OUTPUT.GET_LINES(:lines, :n); END;", _db) { BindByName = true };
        var lines = c.Parameters.Add("lines", OracleDbType.Varchar2, ParameterDirection.Output);
        lines.CollectionType = OracleCollectionType.PLSQLAssociativeArray;
        lines.Size = 1000;
        lines.ArrayBindSize = [.. Enumerable.Repeat(4000, 1000)];
        var n = c.Parameters.Add("n", OracleDbType.Int32, 1000, ParameterDirection.InputOutput);
        c.ExecuteNonQuery();
        var count = ((OracleDecimal)n.Value).ToInt32();
        return count == 0 ? [] : [.. ((OracleString[])lines.Value).Take(count).Select(l => "! " + (l.IsNull ? "" : l.Value.Replace(schema.ToUpperInvariant(), "MAIN")))];
    }

    private static string Text(OracleDataReader r, int i)
    {
        if (r.IsDBNull(i)) return "NULL";
        return r.GetProviderSpecificValue(i) switch
        {
            // DnPDB has 28 digits
            OracleDecimal d => OracleDecimal.SetPrecision(d, 28).ToString().Replace(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator, "."),
            OracleDate d => d.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            OracleTimeStamp t => t.Value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            OracleTimeStampTZ t => t.Value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture) + t.TimeZone,
            OracleTimeStampLTZ t => t.Value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            OracleBinary b => $"X'{Convert.ToHexString(b.Value)}'",
            OracleBlob b => $"X'{Convert.ToHexString(b.Value)}'",
            OracleClob c => c.Value,
            OracleIntervalDS d => d.Value.ToString("c", CultureInfo.InvariantCulture),
            OracleIntervalYM m => m.Value.ToString(CultureInfo.InvariantCulture),
            OracleBoolean b => b.Value ? "TRUE" : "FALSE",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            var o => o.ToString()!
        };
    }

    public void Dispose() => _db?.Dispose();
}
