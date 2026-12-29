namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The views of SYSCAT that tools and tests read most, with the columns that mean something here.</summary>
internal static class Db2Catalog
{
    public static Information? Find(string schema, string name) => schema switch
    {
        "SYSIBM" when name == "SYSDUMMY1" => Dummy,
        "SYSCAT" => Array.Find(All, v => v.Name == name),
        _ => null
    };

    private static readonly Information Dummy = Information.View("SYSDUMMY1", "IBMREQD", (_, _) => [[S("Y")]]);

    private static SqlValue S(string? s) => Information.S(s);
    private static SqlValue N(long? n) => Information.N(n);
    private static SqlValue YN(bool b) => S(b ? "Y" : "N");
    private static string Names(TableDef t, int[] columns) => string.Concat(columns.Select(c => "+" + t.Columns[c].Name));
    // Each name takes 20 characters
    private static string Wide(TableDef t, int[] columns) => string.Concat(columns.Select(c => (" " + t.Columns[c].Name).PadRight(20)));
    private static string Rule(RefAction a) => a switch { RefAction.Cascade => "C", RefAction.SetNull => "N", RefAction.Restrict => "R", _ => "A" };

    private static readonly Information[] All =
    [
        Information.View("SCHEMATA", "SCHEMANAME OWNER DEFINER", (c, _) => c.Root.Catalog.Schemas.Select(s => new[] { S(s), S("PUBLIC"), S("PUBLIC") })),
        Information.View("TABLES", "TABSCHEMA TABNAME OWNER TYPE STATUS COLCOUNT# CARD# TABLEID# PARENTS# CHILDREN# REMARKS KEYCOLUMNS# KEYUNIQUE#", (c, _) =>
            c.Root.Catalog.Tables.Select(t => new[]
            {
                S(t.Schema), S(t.Name), S("PUBLIC"), S("T"), S("N"), N(t.Columns.Length), N(c.Root.Table(t.Id).Rows.Count), N(t.Id), N(t.Foreign.Length), N(c.Root.Catalog.ReferencesTo(t.Id).Count()), SqlValue.Null, N(t.PrimaryKey?.Columns.Length ?? 0), N(t.Indexes.Count(i => i.Constraint && !i.Primary))
            }).Concat(c.Root.Catalog.Views.Select(v => new[]
            {
                S(v.Schema), S(v.Name), S("PUBLIC"), S("V"), S("N"), N(Columns(c, v).Length), N(-1), N(-1), N(0), N(0), SqlValue.Null, N(0), N(0)
            }))),
        Information.View("COLUMNS", "TABSCHEMA TABNAME COLNAME COLNO# TYPESCHEMA TYPENAME LENGTH# SCALE# DEFAULT NULLS KEYSEQ# IDENTITY GENERATED TEXT REMARKS", (c, _) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Columns.Select((x, i) => Column(t.Schema, t.Name, x, i, t.PrimaryKey is { } key && Array.IndexOf(key.Columns, i) is var at and >= 0 ? at + 1 : null)))
                .Concat(c.Root.Catalog.Views.SelectMany(v => Columns(c, v).Select((x, i) => Column(v.Schema, v.Name, new ColumnDef(v.Columns?[i] ?? x.Name, x.Type) { Nullable = x.Nullable }, i, null))))),
        Information.View("INDEXES", "INDSCHEMA INDNAME TABSCHEMA TABNAME COLNAMES UNIQUERULE COLCOUNT# INDEXTYPE", (c, _) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.Select(i => new[] { S(t.Schema), S(i.Name), S(t.Schema), S(t.Name), S(Names(t, i.Columns)), S(i.Primary ? "P" : i.Unique ? "U" : "D"), N(i.Columns.Length), S("REG ") }))),
        Information.View("INDEXCOLUSE", "INDSCHEMA INDNAME COLNAME COLSEQ# COLORDER", (c, _) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.SelectMany(i => i.Columns.Select((k, n) => new[] { S(t.Schema), S(i.Name), S(t.Columns[k].Name), N(n + 1), S("A") })))),
        Information.View("TABCONST", "CONSTNAME TABSCHEMA TABNAME TYPE ENFORCED", (c, _) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.Where(i => i.Constraint).Select(i => (i.Name, Type: i.Primary ? "P" : "U")).Concat(t.Checks.Select(k => (k.Name, "K"))).Concat(t.Foreign.Select(f => (f.Name, "F")))
                .Select(k => new[] { S(k.Item1), S(t.Schema), S(t.Name), S(k.Item2), S("Y") }))),
        Information.View("KEYCOLUSE", "CONSTNAME TABSCHEMA TABNAME COLNAME COLSEQ#", (c, _) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.Where(i => i.Constraint).Select(i => (i.Name, i.Columns)).Concat(t.Foreign.Select(f => (f.Name, f.Columns)))
                .SelectMany(k => k.Item2.Select((x, n) => new[] { S(k.Item1), S(t.Schema), S(t.Name), S(t.Columns[x].Name), N(n + 1) })))),
        Information.View("REFERENCES", "CONSTNAME TABSCHEMA TABNAME REFKEYNAME REFTABSCHEMA REFTABNAME COLCOUNT# DELETERULE UPDATERULE FK_COLNAMES PK_COLNAMES", (c, _) =>
            c.Root.Catalog.Tables.SelectMany(t => t.Foreign.Select(f =>
            {
                var target = c.Root.Catalog.Table(f.Target);
                return new[] { S(f.Name), S(t.Schema), S(t.Name), S(Information.KeyOf(c, f)?.Name), S(target.Schema), S(target.Name), N(f.Columns.Length), S(Rule(f.OnDelete)), S(Rule(f.OnUpdate)), S(Wide(t, f.Columns)), S(Wide(target, f.TargetColumns)) };
            }))),
        Information.View("CHECKS", "CONSTNAME TABSCHEMA TABNAME TYPE TEXT", (c, _) => c.Root.Catalog.Tables.SelectMany(t => t.Checks.Select(k => new[] { S(k.Name), S(t.Schema), S(t.Name), S("C"), S(k.Sql) }))),
        Information.View("SEQUENCES", "SEQSCHEMA SEQNAME SEQTYPE START# INCREMENT# MINVALUE# MAXVALUE# CYCLE", (c, _) =>
            c.Root.Catalog.Sequences.Select(s => new[] { S(s.Schema), S(s.Name), S("S"), N(s.Start), N(s.Increment), N(s.Min), N(s.Max), YN(s.Cycle) })),
        Information.View("VIEWS", "VIEWSCHEMA VIEWNAME OWNER VALID TEXT", (c, _) => c.Root.Catalog.Views.Select(v => new[] { S(v.Schema), S(v.Name), S("PUBLIC"), S("Y"), S($"CREATE VIEW {v.Name} AS {v.Sql}") }))
    ];

    private static Col[] Columns(Ctx c, ViewDef v) => new Binder(c.Root, v.Schema, [], false).Query(v.Query(c.Root.Catalog.Dialect), null, null).Cols;

    private static SqlValue[] Column(string schema, string table, ColumnDef x, int i, int? key)
    {
        var t = x.Type;
        var (name, length, scale) = t.Code switch
        {
            SqlTypeCode.TinyInt or SqlTypeCode.SmallInt => ("SMALLINT", 2, 0),
            SqlTypeCode.Integer => ("INTEGER", 4, 0),
            SqlTypeCode.BigInt => ("BIGINT", 8, 0),
            SqlTypeCode.Numeric => ("DECIMAL", t.Length < 0 ? SqlType.MaxPrecision : t.Length, t.Scale),
            SqlTypeCode.DecFloat => ("DECFLOAT", 16, 0),
            SqlTypeCode.Real => ("REAL", 4, 0),
            SqlTypeCode.Double => ("DOUBLE", 8, 0),
            SqlTypeCode.Date => ("DATE", 4, 0),
            SqlTypeCode.Time => ("TIME", 3, 0),
            SqlTypeCode.Timestamp => ("TIMESTAMP", 7 + (t.Scale + 1) / 2, t.Scale),
            SqlTypeCode.VarChar => ("VARCHAR", t.Length, 0),
            SqlTypeCode.Boolean => ("BOOLEAN", 1, 0),
            // CHAR and VARCHAR with FOR BIT DATA
            SqlTypeCode.Binary => ("CHARACTER", t.Length, 0),
            SqlTypeCode.VarBinary => ("VARCHAR", t.Length, 0),
            _ => (t.ToString().Split('(')[0] is "CHAR" ? "CHARACTER" : t.ToString().Split('(')[0], t.Length, 0)
        };
        return
        [
            S(schema), S(table), S(x.Name), N(i), S("SYSIBM"), S(name), N(length), N(scale), S(x.Default), YN(x.Nullable), N(key), YN(x.Identity != null),
            S(x.Generated != null ? "A" : x.Identity == null ? " " : x.Identity.Always ? "A" : "D"), S(x.Generated), SqlValue.Null
        ];
    }
}
