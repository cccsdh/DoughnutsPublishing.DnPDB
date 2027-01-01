namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The views of the schema sys that scripts and tools read most, and the functions that go with them.</summary>
internal static class SqlServerCatalog
{
    public static Information? Find(string schema, string name)
    {
        if (name.Equals("sysobjects", StringComparison.OrdinalIgnoreCase)) return SysObjects;
        return schema.Equals("sys", StringComparison.OrdinalIgnoreCase) ? Array.Find(All, v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) : null;
    }

    private static SqlValue S(string? s) => Information.S(s);
    private static SqlValue N(long? n) => Information.N(n);
    private static SqlValue B(bool b) => SqlValue.Bool(b);
    private static readonly SqlValue No = SqlValue.False, Yes = SqlValue.True, None = SqlValue.Null;
    // When something was made is not known
    private static readonly SqlValue Made = SqlValue.Timestamp(new DateTime(2000, 1, 1).Ticks);

    // Names ending in # are INT, in % BIGINT, in ? BIT, in @ DATETIME
    private static Information View(string name, string cols, Func<Ctx, IEnumerable<SqlValue[]>> rows) => new(name, [.. cols.Split(' ').Select(c => c[^1] switch
    {
        '#' => new Col(c[..^1], SqlType.Integer), '%' => new Col(c[..^1], SqlType.BigInt), '?' => new Col(c[..^1], SqlServerTypes.Bit), '@' => new Col(c[..^1], SqlServerTypes.DateTime), _ => new Col(c, SqlServerTypes.NVarChar)
    })], rows);

    // ---- Objects and their numbers

    /// <summary>Something with a name of its own: also constraints, whose parent is a table.</summary>
    public sealed record Thing(string Schema, string Name, string Type, TableDef? Table, object Def, int Column = -1)
    {
        public int Id => IdOf(Schema, Name);
        public string Description => Type switch
        {
            "U " => "USER_TABLE", "V " => "VIEW", "PK" => "PRIMARY_KEY_CONSTRAINT", "UQ" => "UNIQUE_CONSTRAINT", "F " => "FOREIGN_KEY_CONSTRAINT", "C " => "CHECK_CONSTRAINT", "D " => "DEFAULT_CONSTRAINT",
            "P " => "SQL_STORED_PROCEDURE", _ => "SEQUENCE_OBJECT"
        };
        public bool IsPart => Type is "PK" or "UQ" or "F " or "C " or "D ";
    }

    // A number that stays the same as long as the name does, and is not in the catalog
    public static int IdOf(string schema, string name)
    {
        var hash = 2166136261u;
        foreach (var ch in $"{schema}.{name}".ToUpperInvariant()) hash = (hash ^ ch) * 16777619;
        return (int)(hash & 0x7FFFFFFF) | 0x1000;
    }

    public static int IdOf(TableDef t) => IdOf(t.Schema, t.Name);

    public static IEnumerable<Thing> Things(Catalog c)
    {
        foreach (var t in c.Tables)
        {
            yield return new Thing(t.Schema, t.Name, "U ", null, t);
            foreach (var i in t.Indexes) if (i.Constraint) yield return new Thing(t.Schema, i.Name, i.Primary ? "PK" : "UQ", t, i);
            foreach (var f in t.Foreign) yield return new Thing(t.Schema, f.Name, "F ", t, f);
            foreach (var k in t.Checks) yield return new Thing(t.Schema, k.Name, "C ", t, k);
            for (var i = 0; i < t.Columns.Length; i++) if (t.Columns[i].Default != null) yield return new Thing(t.Schema, Ddl.DefaultName(t, i), "D ", t, t.Columns[i], i);
        }
        foreach (var v in c.Views) yield return new Thing(v.Schema, v.Name, "V ", null, v);
        foreach (var p in c.Procedures) yield return new Thing(p.Schema, p.Name, "P ", null, p);
        foreach (var s in c.Sequences) yield return new Thing(s.Schema, s.Name, "SO", null, s);
    }

    private static Thing? ById(Catalog c, long id) => Things(c).FirstOrDefault(t => t.Id == id);

    private static readonly string[] Fixed = ["dbo", "guest", "INFORMATION_SCHEMA", "sys"];
    private static IEnumerable<string> Schemas(Catalog c) => Fixed.Concat(c.Schemas.Where(s => !Fixed.Contains(s, StringComparer.OrdinalIgnoreCase)));
    private static int SchemaId(Catalog c, string name) => Schemas(c).ToList().FindIndex(s => c.Dialect.Same(s, name)) + 1;

    // ---- Types

    private static readonly (string Name, int Id, int User)[] Types =
    [
        ("image", 34, 34), ("text", 35, 35), ("uniqueidentifier", 36, 36), ("date", 40, 40), ("time", 41, 41), ("datetime2", 42, 42), ("datetimeoffset", 43, 43), ("tinyint", 48, 48), ("smallint", 52, 52), ("int", 56, 56),
        ("smalldatetime", 58, 58), ("real", 59, 59), ("money", 60, 60), ("datetime", 61, 61), ("float", 62, 62), ("ntext", 99, 99), ("bit", 104, 104), ("decimal", 106, 106), ("numeric", 108, 108), ("smallmoney", 122, 122),
        ("bigint", 127, 127), ("varbinary", 165, 165), ("varchar", 167, 167), ("binary", 173, 173), ("char", 175, 175), ("timestamp", 189, 189), ("nvarchar", 231, 231), ("nchar", 239, 239), ("sysname", 231, 256)
    ];

    /// <summary>What SQL Server says of a type: its name, its size in bytes, and its digits.</summary>
    public static (string Name, int Bytes, int Precision, int Scale) Describe(SqlType t)
    {
        var national = t.Variant is Variant.National or Variant.Json;
        int Size(int one) => t.Length < 0 ? -1 : t.Length * one;
        return t.Code switch
        {
            SqlTypeCode.Boolean => ("bit", 1, 1, 0), SqlTypeCode.TinyInt => ("tinyint", 1, 3, 0), SqlTypeCode.SmallInt => ("smallint", 2, 5, 0), SqlTypeCode.Integer => ("int", 4, 10, 0), SqlTypeCode.BigInt => ("bigint", 8, 19, 0),
            SqlTypeCode.Real => ("real", 4, 24, 0), SqlTypeCode.Double => ("float", 8, 53, 0),
            SqlTypeCode.Numeric or SqlTypeCode.DecFloat => t.Variant switch
            {
                Variant.Money => ("money", 8, 19, 4), Variant.SmallMoney => ("smallmoney", 4, 10, 4),
                _ => t.Length < 0 ? ("decimal", 13, SqlType.MaxPrecision, t.Scale) : ("decimal", t.Length switch { <= 9 => 5, <= 19 => 9, <= 28 => 13, _ => 17 }, t.Length, t.Scale)
            },
            SqlTypeCode.Char => national ? ("nchar", Size(2), 0, 0) : ("char", Size(1), 0, 0),
            SqlTypeCode.VarChar or SqlTypeCode.Clob or SqlTypeCode.Json => national ? ("nvarchar", Size(2), 0, 0) : ("varchar", Size(1), 0, 0),
            SqlTypeCode.Binary => t.Variant == Variant.RowVersion ? ("timestamp", 8, 0, 0) : ("binary", Size(1), 0, 0),
            SqlTypeCode.VarBinary or SqlTypeCode.Blob => t.Variant == Variant.RowVersion ? ("timestamp", 8, 0, 0) : ("varbinary", Size(1), 0, 0),
            SqlTypeCode.Date => ("date", 3, 10, 0), SqlTypeCode.Time => ("time", t.Scale switch { <= 2 => 3, <= 4 => 4, _ => 5 }, t.Scale == 0 ? 8 : 9 + t.Scale, t.Scale),
            SqlTypeCode.Timestamp => t.Variant switch { Variant.DateTime => ("datetime", 8, 23, 3), Variant.SmallDateTime => ("smalldatetime", 4, 16, 0), _ => ("datetime2", t.Scale switch { <= 2 => 6, <= 4 => 7, _ => 8 }, t.Scale == 0 ? 19 : 20 + t.Scale, t.Scale) },
            SqlTypeCode.TimestampTz => ("datetimeoffset", t.Scale switch { <= 2 => 8, <= 4 => 9, _ => 10 }, t.Scale == 0 ? 26 : 27 + t.Scale, t.Scale),
            SqlTypeCode.Uuid => ("uniqueidentifier", 16, 0, 0), _ => (t.ToString().ToLowerInvariant(), 8, 0, 0)
        };
    }

    private static SqlValue[] TypeCols(SqlType t)
    {
        var (name, bytes, precision, scale) = Describe(t);
        var id = Array.Find(Types, x => x.Name == name).Id;
        return [N(id), N(id), N(bytes), N(precision), N(scale)];
    }

    /// <summary>An expression as SQL Server shows it, with parentheses around it, and two around a number.</summary>
    public static string? Definition(string? sql)
    {
        if (sql == null) return null;
        sql = sql.Trim();
        while (IsWrapped(sql)) sql = sql[1..^1].Trim();
        return decimal.TryParse(sql, System.Globalization.CultureInfo.InvariantCulture, out _) ? $"(({sql}))" : $"({sql})";
    }

    private static bool IsWrapped(string sql)
    {
        if (sql.Length < 2 || sql[0] != '(' || sql[^1] != ')') return false;
        var (depth, quoted) = (0, false);
        for (var i = 0; i < sql.Length; i++)
        {
            if (sql[i] == '\'') quoted = !quoted;
            if (quoted) continue;
            if (sql[i] == '(') depth++;
            else if (sql[i] == ')' && --depth == 0) return i == sql.Length - 1;
        }
        return false;
    }

    // ---- Views

    private const string ObjectCols = "name object_id# principal_id# schema_id# parent_object_id# type type_desc create_date@ modify_date@ is_ms_shipped? is_published? is_schema_published?";
    private static SqlValue[] Row(Ctx c, Thing t) =>
        [S(t.Name), N(t.Id), None, N(SchemaId(c.Root.Catalog, t.Schema)), N(t.Table == null ? 0 : IdOf(t.Table)), S(t.Type), S(t.Description), Made, Made, No, No, No];

    private static Information Objects(string name, string? type, string more = "", Func<Ctx, Thing, SqlValue[]>? rest = null) => View(name, more.Length == 0 ? ObjectCols : $"{ObjectCols} {more}", c =>
        Things(c.Root.Catalog).Where(t => type == null || t.Type == type || type == "K" && t.Type is "PK" or "UQ" && type == "K").Select(t => rest == null ? Row(c, t) : [.. Row(c, t), .. rest(c, t)]));

    // The columns of tables and views, numbered from 1
    private static IEnumerable<(int Id, ColumnDef Column, int Number, TableDef? Table)> Columns(Ctx c)
    {
        foreach (var t in c.Root.Catalog.Tables)
            for (var i = 0; i < t.Columns.Length; i++) yield return (IdOf(t), t.Columns[i], i + 1, t);
        foreach (var v in c.Root.Catalog.Views)
        {
            var cols = Information.ColumnsOf(c, v);
            for (var i = 0; i < cols.Length; i++) yield return (IdOf(v.Schema, v.Name), new ColumnDef(v.Columns?[i] ?? cols[i].Name, cols[i].Type) { Nullable = cols[i].Nullable }, i + 1, null);
        }
    }

    private const string ColumnCols = "object_id# name column_id# system_type_id# user_type_id# max_length# precision# scale# collation_name is_nullable? is_ansi_padded? is_rowguidcol? is_identity? is_computed? is_sparse? default_object_id#";
    private static SqlValue[] Row((int Id, ColumnDef Column, int Number, TableDef? Table) x) =>
    [
        N(x.Id), S(x.Column.Name), N(x.Number), .. TypeCols(x.Column.Type), S(x.Column.Type.IsString ? Collation : null), B(x.Column.Nullable), Yes, No, B(x.Column.Identity != null), B(x.Column.Generated != null), No,
        N(x.Column.Default == null ? 0 : IdOf(x.Table!.Schema, Ddl.DefaultName(x.Table, x.Number - 1)))
    ];

    private const string Collation = "SQL_Latin1_General_CP1_CI_AS";

    /// <summary>The indexes with their numbers: 1 is the primary key, and 0 a table without one.</summary>
    private static IEnumerable<(TableDef Table, IndexDef? Index, int Number)> Indexes(Ctx c)
    {
        foreach (var t in c.Root.Catalog.Tables)
        {
            yield return (t, t.PrimaryKey, t.PrimaryKey == null ? 0 : 1);
            var n = 2;
            foreach (var i in t.Indexes) if (!i.Primary) yield return (t, i, n++);
        }
    }

    private static (int, string) Action(RefAction a) => a switch { RefAction.Cascade => (1, "CASCADE"), RefAction.SetNull => (2, "SET_NULL"), RefAction.SetDefault => (3, "SET_DEFAULT"), _ => (0, "NO_ACTION") };
    private static bool Same(Ctx c, string? a, string? b) => c.Root.Catalog.Dialect.Same(a, b);
    private static SqlValue IsSystemNamed(Thing t) => B(t.Def is ColumnDef { DefaultName: null });
    private static readonly Information SysObjects = View("sysobjects", "name id# xtype uid# parent_obj# crdate@ type", c => Things(c.Root.Catalog).Select(t =>
        new[] { S(t.Name), N(t.Id), S(t.Type), N(SchemaId(c.Root.Catalog, t.Schema)), N(t.Table == null ? 0 : IdOf(t.Table)), Made, S(t.Type) }));

    private static readonly Information[] All =
    [
        View("schemas", "name schema_id# principal_id#", c => Schemas(c.Root.Catalog).Select((s, i) => new[] { S(s), N(i + 1), N(i + 1 > 4 ? 1 : i + 1) })),
        View("databases", "name database_id# create_date@ compatibility_level# collation_name state# state_desc recovery_model_desc", c =>
            new[] { "master", "tempdb", "model", "msdb", c.Session.Database.Name }.Select((d, i) => new[] { S(d), N(i + 1), Made, N(160), S(Collation), N(0), S("ONLINE"), S("SIMPLE") })),
        Objects("objects", null), Objects("all_objects", null), Objects("tables", "U ", "temporal_type# is_memory_optimized? is_filetable? is_external?", (_, _) => [N(0), No, No, No]), Objects("views", "V "), Objects("procedures", "P "),
        Objects("sequences", "SO", "start_value% increment% minimum_value% maximum_value% is_cycling? is_cached? system_type_id# user_type_id# precision# scale# current_value% is_exhausted?", (_, t) =>
        {
            var s = (SequenceDef)t.Def;
            var type = TypeCols(s.Type);
            return [N(s.Start), N(s.Increment), N(s.Min), N(s.Max), B(s.Cycle), Yes, type[0], type[1], type[3], type[4], N(s.State.Next == s.Start ? s.Start : s.State.Next - s.Increment), B(s.State.Exhausted)];
        }),
        Objects("key_constraints", "K", "unique_index_id# is_system_named?", (c, t) => [N(Indexes(c).First(i => i.Table == t.Table && ReferenceEquals(i.Index, t.Def)).Number), No]),
        Objects("check_constraints", "C ", "is_disabled? is_not_for_replication? is_not_trusted? parent_column_id# definition is_system_named?", (_, t) =>
            [B(((CheckDef)t.Def).Disabled), No, B(((CheckDef)t.Def).Disabled), N(0), S(Definition(((CheckDef)t.Def).Sql)), No]),
        Objects("default_constraints", "D ", "parent_column_id# definition is_system_named?", (_, t) => [N(t.Column + 1), S(Definition(((ColumnDef)t.Def).Default)), IsSystemNamed(t)]),
        Objects("foreign_keys", "F ", "referenced_object_id# key_index_id# is_disabled? is_not_for_replication? is_not_trusted? delete_referential_action# delete_referential_action_desc update_referential_action# update_referential_action_desc is_system_named?", (c, t) =>
        {
            var f = (ForeignDef)t.Def;
            var target = c.Root.Catalog.Table(f.Target);
            var key = Information.KeyOf(c, f);
            var ((d, delete), (u, update)) = (Action(f.OnDelete), Action(f.OnUpdate));
            return [N(IdOf(target)), N(Indexes(c).First(i => i.Table == target && i.Index == key).Number), B(f.Disabled), No, B(f.Disabled), N(d), S(delete), N(u), S(update), No];
        }),
        View("foreign_key_columns", "constraint_object_id# constraint_column_id# parent_object_id# parent_column_id# referenced_object_id# referenced_column_id#", c => c.Root.Catalog.Tables.SelectMany(t => t.Foreign.SelectMany(f =>
            f.Columns.Select((k, i) => new[] { N(IdOf(t.Schema, f.Name)), N(i + 1), N(IdOf(t)), N(k + 1), N(IdOf(c.Root.Catalog.Table(f.Target))), N(f.TargetColumns[i] + 1) })))),
        View("columns", ColumnCols, c => Columns(c).Select(Row)), View("all_columns", ColumnCols, c => Columns(c).Select(Row)),
        View("identity_columns", ColumnCols + " seed_value% increment_value% last_value% is_not_for_replication?", c => Columns(c).Where(x => x.Column.Identity != null).Select(x => (SqlValue[])
            [.. Row(x), N(x.Column.Identity!.Start), N(x.Column.Identity.Increment), N(Last(c, x.Table!)), No])),
        View("computed_columns", ColumnCols + " definition is_persisted?", c => Columns(c).Where(x => x.Column.Generated != null).Select(x => (SqlValue[])[.. Row(x), S(Definition(x.Column.Generated)), No])),
        View("types", "name system_type_id# user_type_id# schema_id# max_length# precision# scale# is_nullable? is_user_defined? is_table_type?", _ => Types.Select(t => new[] { S(t.Name), N(t.Id), N(t.User), N(4), N(0), N(0), N(0), B(t.Name != "timestamp"), No, No })),
        View("indexes", "object_id# name index_id# type# type_desc is_unique? data_space_id# ignore_dup_key? is_primary_key? is_unique_constraint? fill_factor# is_padded? is_disabled? is_hypothetical? has_filter? filter_definition", c => Indexes(c).Select(x => new[]
        {
            N(IdOf(x.Table)), S(x.Index?.Name), N(x.Number), N(Math.Min(x.Number, 2)), S(x.Number switch { 0 => "HEAP", 1 => "CLUSTERED", _ => "NONCLUSTERED" }), B(x.Index?.Unique == true), N(1), No, B(x.Index?.Primary == true),
            B(x.Index is { Constraint: true, Primary: false }), N(0), No, No, No, B(FilterOf(x.Table, x.Index) != null), S(Definition(FilterOf(x.Table, x.Index)))
        })),
        View("index_columns", "object_id# index_id# index_column_id# column_id# key_ordinal# partition_ordinal# is_descending_key? is_included_column?", c => Indexes(c).Where(x => x.Index != null).SelectMany(x =>
            x.Index!.Columns.Select((k, i) => new[] { N(IdOf(x.Table)), N(x.Number), N(i + 1), N(k + 1), N(i + 1), N(0), No, No }))),
        View("partitions", "partition_id% object_id# index_id# partition_number# rows%", c => Indexes(c).Select(x => new[] { N(IdOf(x.Table) * 1000L + x.Number), N(IdOf(x.Table)), N(x.Number), N(1), N(c.Root.Table(x.Table.Id).Rows.Count) })),
        View("sql_modules", "object_id# definition uses_ansi_nulls? uses_quoted_identifier? is_schema_bound?", c => Things(c.Root.Catalog).Where(t => SourceOf(t) != null).Select(t => new[] { N(t.Id), S(SourceOf(t)), Yes, Yes, No })),
        View("parameters", "object_id# name parameter_id# system_type_id# user_type_id# max_length# precision# scale# is_output? has_default_value? is_readonly?", c => c.Root.Catalog.Procedures.SelectMany(p => p.Parsed.Parameters.Select((x, i) => (SqlValue[])
            [N(IdOf(p.Schema, p.Name)), S("@" + x.Name), N(i + 1), .. TypeCols(x.Type), B(x.Output), No, No]))),
        View("extended_properties", "class# class_desc major_id# minor_id# name value", _ => []),
        View("triggers", "name object_id# parent_class# parent_id# type type_desc is_disabled? is_instead_of_trigger?", _ => [])
    ];

    // What EF Core says with a condition is kept as a kind of index
    private static string? FilterOf(TableDef t, IndexDef? i) =>
        i == null ? null : i.Filter ?? (i is { Unique: true, Constraint: false, NullsDistinct: true } ? string.Join(" AND ", i.Columns.Select(k => $"[{t.Columns[k].Name}] IS NOT NULL")) : null);

    private static string? SourceOf(Thing t) => t.Def switch { ViewDef v => $"CREATE VIEW [{v.Schema}].[{v.Name}] AS {v.Sql}", ProcedureDef p => p.Sql, _ => null };

    private static long? Last(Ctx c, TableDef t)
    {
        var (state, identity) = (c.Root.Table(t.Id).Identity!, t.Columns[t.IdentityColumn].Identity!);
        return state.Exhausted ? state.Next : state.Next == identity.Start ? null : state.Next - identity.Increment;
    }

    // ---- Functions

    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            case "OBJECT_ID":
                Text(1, 2);
                return Call(SqlType.Integer, (c, v) => v[0].IsNull ? SqlValue.Null : N(Object(c, v[0].AsString, v.Length > 1 && !v[1].IsNull ? v[1].AsString.Trim() : null)?.Id));
            case "OBJECT_NAME": Count(1, 2); return Call(SqlServerTypes.NVarChar, (c, v) => S(ById(c.Root.Catalog, Id(v[0]))?.Name));
            case "OBJECT_SCHEMA_NAME": Count(1, 2); return Call(SqlServerTypes.NVarChar, (c, v) => S(ById(c.Root.Catalog, Id(v[0]))?.Schema));
            case "OBJECT_DEFINITION": Count(1, 1); return Call(SqlServerTypes.NVarChar, (c, v) => S(ById(c.Root.Catalog, Id(v[0])) is { } t ? SourceOf(t) ?? Definition(t.Def switch { CheckDef k => k.Sql, ColumnDef d => d.Default, _ => null }) : null));
            case "SCHEMA_ID": Text(0, 1); return Call(SqlType.Integer, (c, v) => SchemaId(c.Root.Catalog, v.Length == 0 ? c.Session.Schema : v[0].AsString) is var n and > 0 ? N(n) : None);
            case "SCHEMA_NAME": Count(0, 1); return Call(SqlServerTypes.NVarChar, (c, v) => S(v.Length == 0 ? c.Session.Schema : Schemas(c.Root.Catalog).ElementAtOrDefault((int)Id(v[0]) - 1)));
            case "COL_LENGTH": Text(2, 2); return Call(SqlType.SmallInt, (c, v) => Object(c, v[0].AsString, null) is { } t && Columns(c).FirstOrDefault(x => x.Id == t.Id && Same(c, x.Column.Name, v[1].AsString)) is { Column: { } column } ? N(Describe(column.Type).Bytes) : None);
            case "COL_NAME": Count(2, 2); return Call(SqlServerTypes.NVarChar, (c, v) => S(Columns(c).FirstOrDefault(x => x.Id == Id(v[0]) && x.Number == Id(v[1])).Column?.Name));
            case "TYPE_ID": Text(1, 1); return Call(SqlType.Integer, (c, v) => Array.Find(Types, t => Same(c, t.Name, v[0].AsString)) is { User: > 0 } t ? N(t.User) : None);
            case "TYPE_NAME": Count(1, 1); return Call(SqlServerTypes.NVarChar, (_, v) => S(Array.Find(Types, t => t.User == Id(v[0])).Name));
            case "DB_NAME": Count(0, 1); return Call(SqlServerTypes.NVarChar, (c, _) => S(c.Session.Database.Name));
            case "DB_ID": Count(0, 1); return Call(SqlType.SmallInt, (c, v) => v.Length == 0 || Same(c, v[0].ToString(), c.Session.Database.Name) ? N(5) : None);
            case "OBJECTPROPERTY" or "OBJECTPROPERTYEX": Count(2, 2); return Call(SqlType.Integer, (c, v) => ById(c.Root.Catalog, Id(v[0])) is { } t ? Property(c, t, v[1].AsString.ToUpperInvariant()) : None);
            case "COLUMNPROPERTY":
                Count(3, 3);
                return Call(SqlType.Integer, (c, v) => Columns(c).FirstOrDefault(x => x.Id == Id(v[0]) && Same(c, x.Column.Name, v[1].AsString)) is { Column: { } x } found ? v[2].AsString.ToUpperInvariant() switch
                {
                    "ISIDENTITY" => Flag(x.Identity != null), "ISCOMPUTED" => Flag(x.Generated != null), "ALLOWSNULL" => Flag(x.Nullable), "COLUMNID" => N(found.Number), "PRECISION" => N(Describe(x.Type).Precision), "SCALE" => N(Describe(x.Type).Scale), _ => None
                } : None);
            case "IDENT_CURRENT" or "IDENT_SEED" or "IDENT_INCR":
                Text(1, 1);
                return Call(new SqlType(SqlTypeCode.Numeric, 38), (c, v) =>
                {
                    if (Object(c, v[0].AsString, "U") is not { Def: TableDef { IdentityColumn: >= 0 } t }) return None;
                    var identity = t.Columns[t.IdentityColumn].Identity!;
                    return SqlValue.Dec(f.Name switch { "IDENT_SEED" => identity.Start, "IDENT_INCR" => identity.Increment, _ => Last(c, t) ?? identity.Start });
                });
            case "SERVERPROPERTY":
                Text(1, 1);
                return Call(SqlServerTypes.NVarChar, (_, v) => v[0].AsString.ToUpperInvariant() switch { "PRODUCTVERSION" => S("16.0.1000.6"), "PRODUCTMAJORVERSION" => S("16"), "EDITION" => S("Developer Edition (64-bit)"), "ENGINEEDITION" => S("3"), "COLLATION" => S(Collation), "SERVERNAME" or "MACHINENAME" => S(Environment.MachineName), _ => None });
            case "DATABASEPROPERTYEX": Text(2, 2); return Call(SqlServerTypes.NVarChar, (_, v) => v[1].AsString.ToUpperInvariant() switch { "COLLATION" => S(Collation), "STATUS" => S("ONLINE"), "UPDATEABILITY" => S("READ_WRITE"), "RECOVERY" => S("SIMPLE"), _ => None });
            case "SUSER_SNAME" or "SUSER_NAME" or "ORIGINAL_LOGIN" or "SYSTEM_USER": Count(0, 1); return Call(SqlServerTypes.NVarChar, (_, _) => S("sa"));
            case "USER_NAME" or "CURRENT_USER" or "SESSION_USER": Count(0, 1); return Call(SqlServerTypes.NVarChar, (_, _) => S("dbo"));
            case "HOST_NAME" or "@@SERVERNAME": Count(0, 0); return Call(SqlServerTypes.NVarChar, (_, _) => S(Environment.MachineName));
            case "APP_NAME": Count(0, 0); return Call(SqlServerTypes.NVarChar, (_, _) => S("DnPDB"));
            case "@@SPID": return new XConst(N(51), SqlType.SmallInt);
            case "@@DATEFIRST": return new XConst(N(7), SqlServerTypes.Exact(SqlType.Integer) with { Code = SqlTypeCode.Integer, Length = -1 });
            case "@@LANGUAGE": return new XConst(S("us_english"), SqlServerTypes.NVarChar);
            case "@@MAX_PRECISION": return new XConst(N(38), SqlType.Integer);
        }
        return null;

        X Call(SqlType type, Func<Ctx, SqlValue[], SqlValue> run) => new XCall(f.Name, type, a, run, false, true);
        void Count(int min, int max)
        {
            if (a.Length < min || a.Length > max) throw Err.Make("42883", $"{f.Name} takes {(min == max ? min : $"{min} to {max}")} argument(s), not {a.Length}.", f.Pos);
        }
        void Text(int min, int max)
        {
            Count(min, max);
            for (var i = 0; i < a.Length; i++) a[i] = b.Assigned(a[i], SqlType.VarChar);
        }
    }

    private static long Id(in SqlValue v) => Convert.Cast(v, SqlType.BigInt).Bits;
    private static SqlValue Flag(bool on) => N(on ? 1 : 0);

    /// <summary>Finds something by a name such as '[dbo].[T]'.</summary>
    public static Thing? Object(Ctx c, string text, string? type)
    {
        var catalog = c.Root.Catalog;
        if (Parser.TryName(text, catalog.Dialect) is not { } name) return null;
        if (Parser.IsTemporary(name.Name)) return c.Root.Temporary?.Catalog.Find("dbo", name.Name) is TableDef own && type is null or "U" ? new Thing("tempdb", name.Name, "U ", null, own) : null;
        return Things(catalog).FirstOrDefault(t => Same(c, t.Name, name.Name) && (type == null || t.Type.TrimEnd().Equals(type, StringComparison.OrdinalIgnoreCase)) && (name.Schema == null ? Same(c, t.Schema, c.Session.Schema) || Same(c, t.Schema, "dbo") : Same(c, t.Schema, name.Schema)));
    }

    private static SqlValue Property(Ctx c, Thing t, string name) => name switch
    {
        "ISUSERTABLE" or "ISTABLE" => Flag(t.Type == "U "), "ISVIEW" => Flag(t.Type == "V "), "ISPROCEDURE" => Flag(t.Type == "P "), "ISPRIMARYKEY" => Flag(t.Type == "PK"), "ISFOREIGNKEY" => Flag(t.Type == "F "),
        "ISCHECKCNST" => Flag(t.Type == "C "), "ISDEFAULTCNST" or "ISDEFAULT" => Flag(t.Type == "D "), "ISUNIQUECNST" => Flag(t.Type == "UQ"), "ISCONSTRAINT" => Flag(t.IsPart), "ISMSSHIPPED" => Flag(false),
        "TABLEHASIDENTITY" => t.Def is TableDef d ? Flag(d.IdentityColumn >= 0) : None, "TABLEHASPRIMARYKEY" => t.Def is TableDef p ? Flag(p.PrimaryKey != null) : None, "SCHEMAID" => N(SchemaId(c.Root.Catalog, t.Schema)), _ => None
    };
}
