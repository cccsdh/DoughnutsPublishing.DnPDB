using System.Data;
using System.Data.Common;
using System.Globalization;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.EntityFrameworkCore.Scaffolding.Metadata;
using Microsoft.Extensions.Logging;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Design;

/// <summary>Reads the tables, views and sequences of a database, for dotnet ef dbcontext scaffold.</summary>
public sealed class DnpDatabaseModelFactory(IDiagnosticsLogger<DbLoggerCategory.Scaffolding> logger, DnpSingletonOptions singleton) : DatabaseModelFactory
{
    public override DatabaseModel Create(string connectionString, DatabaseModelFactoryOptions options)
    {
        // A mistake in the path must not leave an empty file behind
        using var connection = new DnpDbConnection(new DnpDbConnectionStringBuilder(connectionString) { Create = false }.ConnectionString);
        if (!connection.DatabaseExists())
            throw new InvalidOperationException($"There is no database '{connection.Database}'" + (connection.DataSource.Length > 0 ? $" at {connection.DataSource}." :
                ". One in memory belongs to the process that made it, so use File=path, or Server=host with a running DnPDB server."));
        return Create(connection, options);
    }

    public override DatabaseModel Create(DbConnection connection, DatabaseModelFactoryOptions options)
    {
        var opened = connection.State != ConnectionState.Open;
        if (opened) connection.Open();
        try { return Read(connection, options); }
        finally { if (opened) connection.Close(); }
    }

    private DatabaseModel Read(DbConnection connection, DatabaseModelFactoryOptions options)
    {
        var mySql = connection is DnpDbConnection { Dialect: DnpDialect.MySql };
        var oracle = connection is DnpDbConnection { Dialect: DnpDialect.Oracle };
        var duck = connection is DnpDbConnection { Dialect: DnpDialect.DuckDb };
        var firebird = connection is DnpDbConnection { Dialect: DnpDialect.Firebird };
        // Types are looked up afterwards
        singleton.Dialect = mySql ? DnpDialect.MySql : oracle ? DnpDialect.Oracle : duck ? DnpDialect.DuckDb : firebird ? DnpDialect.Firebird : DnpDialect.Iso;
        // Without a schema, EF means that of the connection
        var normal = firebird ? "" : Query(connection, mySql ? "SELECT DATABASE()" : oracle ? "SELECT CURRENT_SCHEMA FROM DUAL" : "VALUES (CURRENT_SCHEMA)").Single().Text(0);
        var model = new DatabaseModel { DatabaseName = connection.Database };
        var tables = new Dictionary<(string Schema, string Name), DatabaseTable>();
        var wanted = new Filter(options);

        foreach (var r in Query(connection, firebird ? FirebirdTables : "SELECT TABLE_SCHEMA, TABLE_NAME, TABLE_TYPE FROM INFORMATION_SCHEMA.TABLES WHERE UPPER(TABLE_SCHEMA) NOT IN ('INFORMATION_SCHEMA', 'PG_CATALOG') ORDER BY 1, 2"))
        {
            var (schema, name) = (r.Text(0), r.Text(1));
            if (name == HistoryRepository.DefaultTableName || !wanted.Has(schema, name)) continue;
            var table = r.Text(2) == "VIEW" ? new DatabaseView { Name = name, Schema = Short(schema, normal), Database = model } : new DatabaseTable { Name = name, Schema = Short(schema, normal), Database = model };
            tables[(schema, name)] = table;
            model.Tables.Add(table);
        }
        foreach (var missing in wanted.Unused()) logger.Logger.LogWarning("There is no {What}, so nothing was made for it.", missing);

        foreach (var r in Query(connection, mySql ? MySqlColumns : duck ? DuckDbColumns : firebird ? FirebirdColumns : """
            SELECT TABLE_SCHEMA, TABLE_NAME, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, COLUMN_DEFAULT, IS_IDENTITY, GENERATION_EXPRESSION
            FROM INFORMATION_SCHEMA.COLUMNS WHERE UPPER(TABLE_SCHEMA) NOT IN ('INFORMATION_SCHEMA', 'PG_CATALOG') ORDER BY 1, 2, ORDINAL_POSITION
            """))
        {
            if (!tables.TryGetValue((r.Text(0), r.Text(1)), out var table)) continue;
            var (type, value, generated) = (r.Text(3), r.Maybe(5), r.Maybe(7));
            // Some dialects show defaults in parentheses
            while (value is ['(', .. var inner, ')'] && !inner.Contains('(') || value is ['(', '(', .., ')', ')']) value = value[1..^1];
            if (value != null && value.Equals("NULL", StringComparison.OrdinalIgnoreCase)) value = null;
            table.Columns.Add(new DatabaseColumn
            {
                Table = table, Name = r.Text(2), StoreType = type, IsNullable = r.Text(4) == "YES",
                DefaultValueSql = value, DefaultValue = value == null ? null : Literal(value, type),
                ComputedColumnSql = generated, IsStored = generated == null ? null : true,
                ValueGenerated = r.Text(6) == "YES" ? ValueGenerated.OnAdd : null
            });
        }

        var constraints = new Dictionary<(string, string, string), string>();
        foreach (var r in Query(connection, firebird ? FirebirdConstraints : "SELECT TABLE_SCHEMA, TABLE_NAME, CONSTRAINT_NAME, CONSTRAINT_TYPE FROM INFORMATION_SCHEMA.TABLE_CONSTRAINTS WHERE CONSTRAINT_TYPE IN ('PRIMARY KEY', 'UNIQUE')"))
            constraints[(r.Text(0), r.Text(1), r.Text(2))] = r.Text(3);

        var indexes = Query(connection, mySql ? MySqlIndexes : duck ? DuckDbIndexes : firebird ? FirebirdIndexes : """
            SELECT i.TABLE_SCHEMA, i.TABLE_NAME, i.INDEX_NAME, i.IS_UNIQUE, i.IS_CONSTRAINT, c.COLUMN_NAME
            FROM INFORMATION_SCHEMA.INDEXES i JOIN INFORMATION_SCHEMA.INDEX_COLUMNS c
              ON c.TABLE_SCHEMA = i.TABLE_SCHEMA AND c.TABLE_NAME = i.TABLE_NAME AND c.INDEX_NAME = i.INDEX_NAME
            ORDER BY 1, 2, 3, c.ORDINAL_POSITION
            """);
        foreach (var group in indexes.GroupBy(r => (Schema: r.Text(0), Table: r.Text(1), Name: r.Text(2))))
        {
            if (!tables.TryGetValue((group.Key.Schema, group.Key.Table), out var table)) continue;
            // One on an expression has no place in a model
            if (group.Any(r => r.Maybe(5) == null)) continue;
            var columns = group.Select(r => Column(table, r.Text(5))).ToList();
            if (group.First().Text(4) == "NO")
            {
                var index = new DatabaseIndex { Table = table, Name = group.Key.Name, IsUnique = group.First().Text(3) == "YES" };
                foreach (var c in columns) index.Columns.Add(c);
                if (firebird)
                {
                    index.Filter = group.First().Maybe(6);
                    if (group.First().Text(7) == "YES") foreach (var _ in columns) index.IsDescending.Add(true);
                }
                table.Indexes.Add(index);
            }
            else if (constraints[group.Key] == "PRIMARY KEY")
            {
                table.PrimaryKey = new DatabasePrimaryKey { Table = table, Name = group.Key.Name };
                foreach (var c in columns) table.PrimaryKey.Columns.Add(c);
            }
            else
            {
                var unique = new DatabaseUniqueConstraint { Table = table, Name = group.Key.Name };
                foreach (var c in columns) unique.Columns.Add(c);
                table.UniqueConstraints.Add(unique);
            }
        }

        var foreign = Query(connection, mySql ? MySqlKeys : duck ? DuckDbKeys : firebird ? FirebirdKeys : """
            SELECT TABLE_SCHEMA, TABLE_NAME, CONSTRAINT_NAME, COLUMN_NAME, REFERENCED_TABLE_SCHEMA, REFERENCED_TABLE_NAME, REFERENCED_COLUMN_NAME, DELETE_RULE
            FROM INFORMATION_SCHEMA.FOREIGN_KEY_COLUMNS ORDER BY 1, 2, 3, ORDINAL_POSITION
            """);
        foreach (var group in foreign.GroupBy(r => (Schema: r.Text(0), Table: r.Text(1), Name: r.Text(2))))
        {
            if (!tables.TryGetValue((group.Key.Schema, group.Key.Table), out var table)) continue;
            var first = group.First();
            if (!tables.TryGetValue((first.Text(4), first.Text(5)), out var target))
            {
                logger.Logger.LogWarning("Foreign key {Name} of {Table} was left out, because {Target} is not among the chosen tables.", group.Key.Name, group.Key.Table, first.Text(5));
                continue;
            }
            var key = new DatabaseForeignKey
            {
                Table = table, PrincipalTable = target, Name = group.Key.Name,
                OnDelete = first.Text(7) switch
                {
                    "CASCADE" => ReferentialAction.Cascade, "SET NULL" => ReferentialAction.SetNull, "SET DEFAULT" => ReferentialAction.SetDefault,
                    "RESTRICT" => ReferentialAction.Restrict, _ => ReferentialAction.NoAction
                }
            };
            var pairs = group.Select(r => (Own: Column(table, r.Text(3)), Target: Column(target, r.Text(6)))).ToList();
            // EF only finds the key that is referred to when the columns are in its order
            var order = Keys(target).FirstOrDefault(k => k.Count == pairs.Count && pairs.All(p => k.Contains(p.Target)));
            foreach (var (own, principal) in order == null ? pairs : [.. pairs.OrderBy(p => order.IndexOf(p.Target))])
            {
                key.Columns.Add(own);
                key.PrincipalColumns.Add(principal);
            }
            table.ForeignKeys.Add(key);
        }

        foreach (var r in mySql ? [] : Query(connection, duck ? DuckDbSequences : firebird ? FirebirdSequences : $"SELECT SEQUENCE_SCHEMA, SEQUENCE_NAME, DATA_TYPE, START_VALUE, MINIMUM_VALUE, MAXIMUM_VALUE, {(oracle ? "\"INCREMENT\"" : "INCREMENT")}, CYCLE_OPTION FROM INFORMATION_SCHEMA.SEQUENCES ORDER BY 1, 2"))
        {
            if (!wanted.HasSchema(r.Text(0))) continue;
            var (type, start, min, max, step) = (oracle ? "NUMBER(19)" : r.Text(2), r.Number(3), r.Number(4), r.Number(5), r.Number(6));
            // What a sequence has without saying so need not be in the model
            var (lowest, highest) = type switch { "SMALLINT" => (short.MinValue, short.MaxValue), "INTEGER" => (int.MinValue, int.MaxValue), _ => (long.MinValue, long.MaxValue) };
            model.Sequences.Add(new DatabaseSequence
            {
                Database = model, Schema = Short(r.Text(0), normal), Name = r.Text(1), StoreType = type, IncrementBy = (int)step, IsCyclic = r.Text(7) == "YES",
                StartValue = start == (step > 0 ? 1 : -1) ? null : start,
                MinValue = min == lowest || step > 0 && min == 1 ? null : min, MaxValue = max == highest || step < 0 && max == -1 ? null : max
            });
        }
        return model;
    }

    // ---- What MySQL has in its place

    private const string MySqlColumns = """
        SELECT TABLE_SCHEMA, TABLE_NAME, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE,
            CASE WHEN COLUMN_DEFAULT IS NULL OR EXTRA LIKE '%DEFAULT_GENERATED%' OR COLUMN_DEFAULT LIKE 'b''%' THEN COLUMN_DEFAULT ELSE CONCAT('''', REPLACE(REPLACE(COLUMN_DEFAULT, '\\', '\\\\'), '''', ''''''), '''') END,
            IF(EXTRA LIKE '%auto_increment%', 'YES', 'NO'), NULLIF(GENERATION_EXPRESSION, '')
        FROM INFORMATION_SCHEMA.COLUMNS WHERE UPPER(TABLE_SCHEMA) <> 'INFORMATION_SCHEMA' ORDER BY TABLE_SCHEMA, TABLE_NAME, ORDINAL_POSITION
        """;

    private const string MySqlIndexes = """
        SELECT TABLE_SCHEMA, TABLE_NAME, INDEX_NAME, IF(NON_UNIQUE = 0, 'YES', 'NO'), IF(INDEX_NAME = 'PRIMARY', 'YES', 'NO'), COLUMN_NAME
        FROM INFORMATION_SCHEMA.STATISTICS ORDER BY TABLE_SCHEMA, TABLE_NAME, INDEX_NAME, SEQ_IN_INDEX
        """;

    private const string MySqlKeys = """
        SELECT k.TABLE_SCHEMA, k.TABLE_NAME, k.CONSTRAINT_NAME, k.COLUMN_NAME, k.REFERENCED_TABLE_SCHEMA, k.REFERENCED_TABLE_NAME, k.REFERENCED_COLUMN_NAME, r.DELETE_RULE
        FROM INFORMATION_SCHEMA.KEY_COLUMN_USAGE k JOIN INFORMATION_SCHEMA.REFERENTIAL_CONSTRAINTS r
          ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND r.TABLE_NAME = k.TABLE_NAME AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME
        WHERE k.REFERENCED_TABLE_NAME IS NOT NULL ORDER BY k.TABLE_SCHEMA, k.TABLE_NAME, k.CONSTRAINT_NAME, k.ORDINAL_POSITION
        """;

    // ---- And DuckDB

    private const string DuckDbColumns = """
        SELECT table_schema, table_name, column_name, data_type, is_nullable, CASE WHEN is_generated = 'ALWAYS' THEN NULL ELSE column_default END, CASE WHEN is_identity THEN 'YES' ELSE 'NO' END, generation_expression
        FROM information_schema.columns ORDER BY 1, 2, ordinal_position
        """;

    // The columns of an index are texts like ["name", n]
    private const string DuckDbIndexes = """
        SELECT schema_name, table_name, constraint_name, 'YES', 'YES', c, i FROM (SELECT *, unnest(constraint_column_names) AS c, generate_subscripts(constraint_column_names, 1) AS i FROM duckdb_constraints() WHERE constraint_type IN ('PRIMARY KEY', 'UNIQUE'))
        UNION ALL
        SELECT x.schema_name, x.table_name, x.index_name, CASE WHEN x.is_unique THEN 'YES' ELSE 'NO' END, 'NO', k.column_name, x.i
        FROM (SELECT *, unnest(string_split(expressions[2:-2], ', ')) AS c, generate_subscripts(string_split(expressions[2:-2], ', '), 1) AS i FROM duckdb_indexes()) x
          LEFT JOIN duckdb_columns() k ON k.table_oid = x.table_oid AND k.schema_oid = x.schema_oid AND lower(k.column_name) = lower(trim(x.c, '''"'))
        ORDER BY 1, 2, 3, 7
        """;

    private const string DuckDbKeys = """
        SELECT schema_name, table_name, constraint_name, c, schema_name, referenced_table, r, regexp_extract(constraint_text, 'ON DELETE (CASCADE|SET NULL|SET DEFAULT)', 1), i
        FROM (SELECT *, unnest(constraint_column_names) AS c, unnest(referenced_column_names) AS r, generate_subscripts(constraint_column_names, 1) AS i FROM duckdb_constraints() WHERE constraint_type = 'FOREIGN KEY')
        ORDER BY 1, 2, 3, 9
        """;

    private const string DuckDbSequences = "SELECT schema_name, sequence_name, 'BIGINT', start_value, min_value, max_value, increment_by, CASE WHEN cycle THEN 'YES' ELSE 'NO' END FROM duckdb_sequences() ORDER BY 1, 2";

    // ---- And Firebird, which has no schemas

    private const string FirebirdTables = """
        SELECT '', TRIM(RDB$RELATION_NAME), CASE WHEN RDB$VIEW_BLR IS NULL THEN 'TABLE' ELSE CAST('VIEW' AS VARCHAR(5)) END FROM RDB$RELATIONS WHERE COALESCE(RDB$SYSTEM_FLAG, 0) = 0 ORDER BY 2
        """;

    // The type of a domain stands for the domain
    private const string FirebirdColumns = """
        SELECT '', TRIM(c.RDB$RELATION_NAME), TRIM(c.RDB$FIELD_NAME),
            CASE WHEN f.RDB$FIELD_TYPE IN (7, 8, 16, 26) AND (f.RDB$FIELD_SUB_TYPE IN (1, 2) OR f.RDB$FIELD_SCALE < 0)
                THEN IIF(f.RDB$FIELD_SUB_TYPE = 2, 'DECIMAL(', 'NUMERIC(') || COALESCE(NULLIF(f.RDB$FIELD_PRECISION, 0), DECODE(f.RDB$FIELD_TYPE, 7, 4, 8, 9, 16, 18, 38)) || ',' || -f.RDB$FIELD_SCALE || ')'
            ELSE TRIM(DECODE(f.RDB$FIELD_TYPE, 7, 'SMALLINT', 8, 'INTEGER', 10, 'FLOAT', 12, 'DATE', 13, 'TIME', 16, 'BIGINT', 23, 'BOOLEAN', 24, 'DECFLOAT(16)', 25, 'DECFLOAT(34)', 26, 'INT128', 27, 'DOUBLE PRECISION',
                28, 'TIME WITH TIME ZONE', 29, 'TIMESTAMP WITH TIME ZONE', 35, 'TIMESTAMP', 261, IIF(f.RDB$FIELD_SUB_TYPE = 1, 'BLOB SUB_TYPE TEXT', 'BLOB SUB_TYPE BINARY'),
                14, 'CHAR(' || COALESCE(f.RDB$CHARACTER_LENGTH, f.RDB$FIELD_LENGTH) || ')', 37, 'VARCHAR(' || COALESCE(f.RDB$CHARACTER_LENGTH, f.RDB$FIELD_LENGTH) || ')'))
                || TRIM(TRAILING FROM IIF(f.RDB$FIELD_TYPE IN (14, 37) AND f.RDB$CHARACTER_SET_ID = 1, ' CHARACTER SET OCTETS', '')) END,
            IIF(COALESCE(c.RDB$NULL_FLAG, f.RDB$NULL_FLAG, 0) = 1, 'NO', CAST('YES' AS VARCHAR(3))),
            TRIM(SUBSTRING(COALESCE(c.RDB$DEFAULT_SOURCE, f.RDB$DEFAULT_SOURCE) FROM IIF(COALESCE(c.RDB$DEFAULT_SOURCE, f.RDB$DEFAULT_SOURCE) STARTING WITH '=', 2, 9))),
            IIF(c.RDB$IDENTITY_TYPE IS NULL, 'NO', CAST('YES' AS VARCHAR(3))),
            SUBSTRING(TRIM(f.RDB$COMPUTED_SOURCE) FROM 2 FOR CHAR_LENGTH(TRIM(f.RDB$COMPUTED_SOURCE)) - 2)
        FROM RDB$RELATION_FIELDS c JOIN RDB$FIELDS f ON f.RDB$FIELD_NAME = c.RDB$FIELD_SOURCE
        WHERE COALESCE(c.RDB$SYSTEM_FLAG, 0) = 0 ORDER BY 2, c.RDB$FIELD_POSITION
        """;

    private const string FirebirdConstraints = "SELECT '', TRIM(RDB$RELATION_NAME), TRIM(RDB$CONSTRAINT_NAME), TRIM(RDB$CONSTRAINT_TYPE) FROM RDB$RELATION_CONSTRAINTS WHERE RDB$CONSTRAINT_TYPE IN ('PRIMARY KEY', 'UNIQUE')";

    // The index of a foreign key is part of that
    private const string FirebirdIndexes = """
        SELECT '', TRIM(i.RDB$RELATION_NAME), TRIM(COALESCE(k.RDB$CONSTRAINT_NAME, i.RDB$INDEX_NAME)), IIF(i.RDB$UNIQUE_FLAG = 1, 'YES', CAST('NO' AS VARCHAR(3))), IIF(k.RDB$CONSTRAINT_NAME IS NULL, 'NO', CAST('YES' AS VARCHAR(3))),
            TRIM(s.RDB$FIELD_NAME), TRIM(SUBSTRING(i.RDB$CONDITION_SOURCE FROM 6)), IIF(i.RDB$INDEX_TYPE = 1, 'YES', CAST('NO' AS VARCHAR(3)))
        FROM RDB$INDICES i LEFT JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = i.RDB$INDEX_NAME LEFT JOIN RDB$RELATION_CONSTRAINTS k ON k.RDB$INDEX_NAME = i.RDB$INDEX_NAME
        WHERE COALESCE(i.RDB$SYSTEM_FLAG, 0) = 0 AND (k.RDB$CONSTRAINT_TYPE IS NULL OR k.RDB$CONSTRAINT_TYPE <> 'FOREIGN KEY') ORDER BY 2, 3, s.RDB$FIELD_POSITION
        """;

    private const string FirebirdKeys = """
        SELECT '', TRIM(k.RDB$RELATION_NAME), TRIM(k.RDB$CONSTRAINT_NAME), TRIM(s.RDB$FIELD_NAME), '', TRIM(p.RDB$RELATION_NAME), TRIM(t.RDB$FIELD_NAME), TRIM(r.RDB$DELETE_RULE)
        FROM RDB$RELATION_CONSTRAINTS k JOIN RDB$REF_CONSTRAINTS r ON r.RDB$CONSTRAINT_NAME = k.RDB$CONSTRAINT_NAME JOIN RDB$RELATION_CONSTRAINTS p ON p.RDB$CONSTRAINT_NAME = r.RDB$CONST_NAME_UQ
            JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = k.RDB$INDEX_NAME JOIN RDB$INDEX_SEGMENTS t ON t.RDB$INDEX_NAME = p.RDB$INDEX_NAME AND t.RDB$FIELD_POSITION = s.RDB$FIELD_POSITION
        WHERE k.RDB$CONSTRAINT_TYPE = 'FOREIGN KEY' ORDER BY 2, 3, s.RDB$FIELD_POSITION
        """;

    private const string FirebirdSequences = """
        SELECT '', TRIM(RDB$GENERATOR_NAME), 'BIGINT', COALESCE(RDB$INITIAL_VALUE, 1), CAST(-9223372036854775808 AS BIGINT), 9223372036854775807, RDB$GENERATOR_INCREMENT, 'NO' FROM RDB$GENERATORS
        WHERE COALESCE(RDB$SYSTEM_FLAG, 0) = 0 ORDER BY 2
        """;

    private static string? Short(string schema, string normal) => schema == normal ? null : schema;
    private static IEnumerable<IList<DatabaseColumn>> Keys(DatabaseTable t) =>
        (t.PrimaryKey is { } primary ? new[] { primary.Columns } : []).Concat(t.UniqueConstraints.Select(u => u.Columns)).Concat(t.Indexes.Where(i => i.IsUnique).Select(i => i.Columns));

    private static DatabaseColumn Column(DatabaseTable table, string name) => table.Columns.First(c => c.Name == name);

    // ---- Defaults

    /// <summary>The value of a default that is a plain literal; null when it is anything else, or not surely the same in .NET.</summary>
    private static object? Literal(string sql, string type)
    {
        var c = CultureInfo.InvariantCulture;
        // MySQL shows any plain value as a text
        if (type.Length > 0 && char.IsLower(type[0]) && sql is ['\'', .. var plain, '\''] && !type.Contains("char") && !type.Contains("text")) sql = plain;
        if (type == "tinyint(1)") return sql switch { "1" => true, "0" => false, _ => null };
        switch (type.Split('(')[0].ToUpperInvariant())
        {
            case "BOOLEAN": return sql.ToUpperInvariant() switch { "TRUE" => true, "FALSE" => false, _ => null };
            case "TINYINT": return sbyte.TryParse(sql, NumberStyles.AllowLeadingSign, c, out var i8) ? i8 : null;
            case "SMALLINT": return short.TryParse(sql, NumberStyles.AllowLeadingSign, c, out var i16) ? i16 : null;
            case "INTEGER" or "INT": return int.TryParse(sql, NumberStyles.AllowLeadingSign, c, out var i32) ? i32 : null;
            case "BIGINT": return long.TryParse(sql, NumberStyles.AllowLeadingSign, c, out var i64) ? i64 : null;
            case "NUMBER" when type is "NUMBER(1)": return sql.Trim() switch { "1" => true, "0" => false, _ => null };
            case "NUMBER" when type.EndsWith(')') && !type.Contains(',') && int.TryParse(type.AsSpan(7, type.Length - 8), out var digits) && digits <= 19:
                if (!long.TryParse(sql, NumberStyles.AllowLeadingSign, c, out var whole)) return null;
                return digits <= 4 ? whole is >= 0 and <= 255 ? (byte)whole : null : digits == 5 ? whole is >= short.MinValue and <= short.MaxValue ? (short)whole : null : digits <= 10 ? whole is >= int.MinValue and <= int.MaxValue ? (int)whole : null : whole;
            case "NUMBER" or "NUMERIC" or "DECIMAL": return decimal.TryParse(sql, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, c, out var d) ? d : null;
            case "VARCHAR" or "CLOB" or "VARCHAR2" or "NVARCHAR2":
                if (sql.Length < 2 || sql[0] != '\'' || sql[^1] != '\'') return null;
                var text = sql[1..^1];
                // A lone quote means that it is more than one literal
                return text.Replace("''", "").Contains('\'') ? null : char.IsLower(type[0]) ? text.Replace("''", "'").Replace(@"\\", @"\") : text.Replace("''", "'");
            default: return null;
        }
    }

    // ---- Which tables

    private sealed class Filter(DatabaseModelFactoryOptions options)
    {
        private readonly HashSet<string> _found = [];
        private readonly bool _all = !options.Tables.Any() && !options.Schemas.Any();

        public bool HasSchema(string schema)
        {
            if (_all) return true;
            var hit = options.Schemas.FirstOrDefault(s => s.Equals(schema, StringComparison.OrdinalIgnoreCase));
            if (hit != null) _found.Add("schema " + hit);
            return hit != null;
        }

        public bool Has(string schema, string name)
        {
            var inSchema = HasSchema(schema);
            var hits = options.Tables.Where(t =>
            {
                var plain = t.Replace("\"", "");
                return plain.Equals(name, StringComparison.OrdinalIgnoreCase) || plain.Equals($"{schema}.{name}", StringComparison.OrdinalIgnoreCase);
            }).ToList();
            foreach (var t in hits) _found.Add("table " + t);
            return inSchema || hits.Count > 0;
        }

        public IEnumerable<string> Unused() => options.Schemas.Select(s => "schema " + s).Concat(options.Tables.Select(t => "table " + t)).Where(t => !_found.Contains(t));
    }

    // ---- Queries

    private readonly struct Row(object[] values)
    {
        public string Text(int i) => (string)values[i];
        public string? Maybe(int i) => values[i] as string;
        // Oracle's numbers can go beyond those of .NET
        public long Number(int i) => values[i] is long n ? n : (long)Math.Clamp(Convert.ToDecimal(values[i], CultureInfo.InvariantCulture), long.MinValue, long.MaxValue);
    }

    private static List<Row> Query(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<Row>();
        while (reader.Read())
        {
            var values = new object[reader.FieldCount];
            reader.GetValues(values);
            rows.Add(new Row(values));
        }
        return rows;
    }
}
