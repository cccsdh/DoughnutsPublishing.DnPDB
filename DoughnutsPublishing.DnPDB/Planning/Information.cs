namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>INFORMATION_SCHEMA. INDEXES, INDEX_COLUMNS, FOREIGN_KEY_COLUMNS and COLUMNS.COLUMN_TYPE are additions: ISO SQL
/// knows no indexes, and constraint names here are only unique within a table.</summary>
internal sealed record Information(string Name, Col[] Cols, Func<Ctx, IEnumerable<SqlValue[]>> Rows)
{
    public static Information? Find(string name, Dialect dialect) => dialect.Postgres ? PostgreSqlCatalog.InInformation(name) : dialect.MySql ? MySqlCatalog.Find(name) : Array.Find(All, v => dialect.Same(v.Name, name));
    /// <summary>The views but some, with their names in lower case.</summary>
    public static IEnumerable<Information> Lower(string[] without) => All.Where(v => !without.Contains(v.Name)).Select(v => new Information(v.Name.ToLowerInvariant(), Array.ConvertAll(v.Cols, c => c with { Name = c.Name.ToLowerInvariant(), Type = c.Type.IsString ? SqlType.Clob : c.Type }), v.Rows));

    public static SqlValue S(string? s) => s == null ? SqlValue.Null : SqlValue.Str(s);
    public static SqlValue N(long? n) => n is { } v ? SqlValue.Int(v) : SqlValue.Null;
    private static SqlValue YesNo(bool b) => SqlValue.Str(b ? "YES" : "NO");
    private static string Rule(RefAction a) => a switch { RefAction.NoAction => "NO ACTION", RefAction.SetNull => "SET NULL", RefAction.SetDefault => "SET DEFAULT", _ => a.ToString().ToUpperInvariant() };

    // Names ending in # are numbers
    public static Information View(string name, string cols, Func<Ctx, SqlValue, IEnumerable<SqlValue[]>> rows) =>
        new(name, [.. cols.Split(' ').Select(c => c.EndsWith('#') ? new Col(c[..^1], SqlType.BigInt) : new Col(c, SqlType.VarChar))], c => rows(c, S(c.Session.Database.Name)));

    private static readonly Information[] All =
    [
        View("SCHEMATA", "CATALOG_NAME SCHEMA_NAME SCHEMA_OWNER", (c, db) => c.Root.Catalog.Schemas.Concat(c.Root.Catalog.Dialect.Postgres ? ["information_schema", "pg_catalog"] : [Catalog.Information]).Select(s => new[] { db, S(s), S(c.Root.Catalog.Dialect.Postgres ? "postgres" : "PUBLIC") })),
        View("TABLES", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME TABLE_TYPE IS_INSERTABLE_INTO", (c, db) =>
            c.Root.Catalog.Tables.Select(t => new[] { db, S(t.Schema), S(t.Name), S("BASE TABLE"), S("YES") })
                .Concat(c.Root.Catalog.Views.Select(v => new[] { db, S(v.Schema), S(v.Name), S("VIEW"), S("NO") }))
                .Concat((c.Root.Catalog.Dialect.TSql ? [] : All!).Select(v => new[] { db, S(Catalog.Information), S(v.Name), S("VIEW"), S("NO") }))),
        View("VIEWS", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME VIEW_DEFINITION CHECK_OPTION IS_UPDATABLE", (c, db) =>
            c.Root.Catalog.Views.Select(v => new[] { db, S(v.Schema), S(v.Name), S(v.Sql), S("NONE"), S("NO") })),
        View("COLUMNS", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME COLUMN_NAME ORDINAL_POSITION# COLUMN_DEFAULT IS_NULLABLE DATA_TYPE CHARACTER_MAXIMUM_LENGTH# NUMERIC_PRECISION# NUMERIC_SCALE# DATETIME_PRECISION# INTERVAL_TYPE " +
            "IS_IDENTITY IDENTITY_GENERATION IDENTITY_START# IDENTITY_INCREMENT# IS_GENERATED GENERATION_EXPRESSION COLUMN_TYPE", (c, db) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Columns.Select((x, i) => Column(c, db, t.Schema, t.Name, x, i)))
                .Concat(c.Root.Catalog.Views.SelectMany(v => ColumnsOf(c, v).Select((x, i) =>
                    Column(c, db, v.Schema, v.Name, new ColumnDef(v.Columns?[i] ?? x.Name, x.Type) { Nullable = x.Nullable }, i))))),
        View("TABLE_CONSTRAINTS", "CONSTRAINT_CATALOG CONSTRAINT_SCHEMA CONSTRAINT_NAME TABLE_CATALOG TABLE_SCHEMA TABLE_NAME CONSTRAINT_TYPE IS_DEFERRABLE INITIALLY_DEFERRED ENFORCED NULLS_DISTINCT", (c, db) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.Where(i => i.Constraint).Select(i => (i.Name, Type: i.Primary ? "PRIMARY KEY" : "UNIQUE", Distinct: i.Primary ? null : i.NullsDistinct ? "YES" : "NO"))
                .Concat(t.Checks.Select(k => (k.Name, "CHECK", (string?)null))).Concat(t.Foreign.Select(f => (f.Name, "FOREIGN KEY", (string?)null)))
                .Select(k => new[] { db, S(t.Schema), S(k.Name), db, S(t.Schema), S(t.Name), S(k.Item2), S("NO"), S("NO"), S("YES"), S(k.Item3) }))),
        View("KEY_COLUMN_USAGE", "CONSTRAINT_CATALOG CONSTRAINT_SCHEMA CONSTRAINT_NAME TABLE_CATALOG TABLE_SCHEMA TABLE_NAME COLUMN_NAME ORDINAL_POSITION# POSITION_IN_UNIQUE_CONSTRAINT#", (c, db) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.Where(i => i.Constraint).SelectMany(i => i.Columns.Select((k, n) => (i.Name, Column: k, Position: n + 1, Target: (long?)null)))
                .Concat(t.Foreign.SelectMany(f => f.Columns.Select((k, n) => (f.Name, k, n + 1, (long?)Array.IndexOf(KeyOf(c, f)?.Columns ?? f.TargetColumns, f.TargetColumns[n]) + 1))))
                .Select(k => new[] { db, S(t.Schema), S(k.Name), db, S(t.Schema), S(t.Name), S(t.Columns[k.Item2].Name), N(k.Item3), N(k.Item4) }))),
        View("REFERENTIAL_CONSTRAINTS", "CONSTRAINT_CATALOG CONSTRAINT_SCHEMA CONSTRAINT_NAME UNIQUE_CONSTRAINT_CATALOG UNIQUE_CONSTRAINT_SCHEMA UNIQUE_CONSTRAINT_NAME MATCH_OPTION UPDATE_RULE DELETE_RULE", (c, db) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Foreign.Select(f =>
            {
                var target = c.Root.Catalog.Table(f.Target);
                return new[] { db, S(t.Schema), S(f.Name), db, S(target.Schema), S(KeyOf(c, f)?.Name), S("SIMPLE"), S(Rule(f.OnUpdate)), S(Rule(f.OnDelete)) };
            }))),
        View("CHECK_CONSTRAINTS", "CONSTRAINT_CATALOG CONSTRAINT_SCHEMA CONSTRAINT_NAME CHECK_CLAUSE", (c, db) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Checks.Select(k => new[] { db, S(t.Schema), S(k.Name), S(k.Sql) }))),
        View("SEQUENCES", "SEQUENCE_CATALOG SEQUENCE_SCHEMA SEQUENCE_NAME DATA_TYPE START_VALUE# MINIMUM_VALUE# MAXIMUM_VALUE# INCREMENT# CYCLE_OPTION", (c, db) =>
            c.Root.Catalog.Sequences.Select(s => new[] { db, S(s.Schema), S(s.Name), S(c.Root.Catalog.Dialect.Postgres ? PostgreSqlText.NameOf(s.Type) : s.Type.Name), N(s.Start), N(s.Min), N(s.Max), N(s.Increment), YesNo(s.Cycle) })),
        View("INDEXES", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME INDEX_NAME IS_UNIQUE IS_CONSTRAINT", (c, db) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.Where(i => !Array.Exists(i.Columns, k => t.Columns[k].Hidden)).Select(i => new[] { db, S(t.Schema), S(t.Name), S(i.Name), YesNo(i.Unique), YesNo(i.Constraint) }))),
        View("INDEX_COLUMNS", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME INDEX_NAME COLUMN_NAME ORDINAL_POSITION#", (c, db) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.Where(i => !Array.Exists(i.Columns, k => t.Columns[k].Hidden)).SelectMany(i => i.Columns.Select((k, n) => new[] { db, S(t.Schema), S(t.Name), S(i.Name), S(t.Columns[k].Name), N(n + 1) })))),
        View("FOREIGN_KEY_COLUMNS", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME CONSTRAINT_NAME COLUMN_NAME ORDINAL_POSITION# REFERENCED_TABLE_SCHEMA REFERENCED_TABLE_NAME REFERENCED_COLUMN_NAME UPDATE_RULE DELETE_RULE", (c, db) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Foreign.SelectMany(f => f.Columns.Select((k, n) =>
            {
                var target = c.Root.Catalog.Table(f.Target);
                return new[] { db, S(t.Schema), S(t.Name), S(f.Name), S(t.Columns[k].Name), N(n + 1), S(target.Schema), S(target.Name), S(target.Columns[f.TargetColumns[n]].Name), S(Rule(f.OnUpdate)), S(Rule(f.OnDelete)) };
            }))))
    ];

    public static IndexDef? KeyOf(Ctx c, ForeignDef f) =>
        Array.Find(c.Root.Catalog.Table(f.Target).Indexes, i => i.IsKey && i.Columns.Length == f.TargetColumns.Length && i.Columns.All(f.TargetColumns.Contains));

    /// <summary>The columns of a view; none if what it refers to is gone, which some dialects allow.</summary>
    public static Col[] ColumnsOf(Ctx c, ViewDef v)
    {
        try { return new Binder(c.Root, v.Path ?? v.Schema, [], false).Query(v.Query(c.Root.Catalog.Dialect), null, null).Cols; }
        catch (DnpDbException) when (c.Root.Catalog.Dialect.TSql) { return []; }
    }

    // SQL Server has its own names for types, and shows defaults in parentheses
    private static SqlValue[] AsTSql(SqlValue[] row, SqlType type)
    {
        var (name, _, precision, scale) = SqlServerCatalog.Describe(type);
        row[5] = S(SqlServerCatalog.Definition(row[5].IsNull ? null : row[5].AsString));
        row[7] = S(name);
        var text = name is "char" or "varchar" or "nchar" or "nvarchar" or "binary" or "varbinary";
        if (text && row[8].IsNull) row[8] = N(-1);
        var number = !text && name is "tinyint" or "smallint" or "int" or "bigint" or "decimal" or "money" or "smallmoney" or "float" or "real";
        (row[9], row[10]) = (number ? N(precision) : SqlValue.Null, number && name is not ("float" or "real") ? N(scale) : SqlValue.Null);
        row[11] = name is "date" or "time" or "datetime" or "datetime2" or "datetimeoffset" or "smalldatetime" ? N(scale) : SqlValue.Null;
        return row;
    }

    private static SqlValue[] Column(Ctx c, SqlValue db, string schema, string table, ColumnDef x, int i)
    {
        var t = x.Type;
        long? precision = t.Code switch { SqlTypeCode.TinyInt => 8, SqlTypeCode.SmallInt => 16, SqlTypeCode.Integer => 32, SqlTypeCode.BigInt => 64, SqlTypeCode.Real => 24, SqlTypeCode.Double => 53, _ => t.IsDecimal ? t.Length < 0 ? SqlType.MaxPrecision : t.Length : null };
        SqlValue[] row =
        [
            db, S(schema), S(table), S(x.Name), N(i + 1), S(x.Default), YesNo(x.Nullable), S(t.Name), N((t.IsString || t.IsBinary) && t.Length >= 0 ? t.Length : null), N(precision),
            N(t.IsInteger ? 0 : t.Code == SqlTypeCode.Numeric ? t.Scale : null), N(t.IsDateTime ? t.Scale : null), S(t.IsInterval ? t.ToString()[9..] : null),
            YesNo(x.Identity != null), S(x.Identity == null ? null : x.Identity.Always ? "ALWAYS" : "BY DEFAULT"), N(x.Identity?.Start), N(x.Identity?.Increment), S(x.Generated == null ? "NEVER" : "ALWAYS"), S(x.Generated), S(c.Root.Catalog.Dialect.Oracle ? OracleText.NameOf(t) : t.ToString())
        ];
        return c.Root.Catalog.Dialect.TSql ? AsTSql(row, t) : row;
    }
}
