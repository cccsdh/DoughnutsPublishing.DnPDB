using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// What DuckDB tells about itself: the functions duckdb_tables() and its like, and over them the views of information_schema and pg_catalog.
/// </summary>
internal static class DuckDbCatalog
{
    private static readonly Dialect Duck = Dialect.DuckDbServer;
    private static readonly SqlType Tags = Parser.ParseType("MAP(VARCHAR, VARCHAR)", Duck), Strings = SqlType.ArrayOf(SqlType.VarChar), Numbers = SqlType.ArrayOf(SqlType.BigInt);
    private static readonly SqlValue Empty = SqlValue.Array([]), Null = SqlValue.Null;

    private static SqlValue S(string? s) => s == null ? Null : SqlValue.Str(s);
    private static SqlValue N(long? n) => n is { } v ? SqlValue.Int(v) : Null;
    private static SqlValue B(bool b) => b ? SqlValue.True : SqlValue.False;
    private static SqlValue L(IEnumerable<string?> items) => SqlValue.Array([.. items.Select(S)]);
    private static SqlValue L(IEnumerable<int> items) => SqlValue.Array([.. items.Select(i => N(i))]);

    // ---- Functions. Behind a name, # is BIGINT, % INTEGER, ? BOOLEAN, * a list of strings, + a list of numbers, and ~ the tags

    private sealed record Shown(Col[] Cols, Func<Ctx, IEnumerable<SqlValue[]>> Rows);
    private static readonly Dictionary<string, Shown> Functions = [];
    private const string Place = "database_name database_oid# schema_name schema_oid# ";

    private static void Add(string name, string cols, Func<Ctx, IEnumerable<SqlValue[]>> rows) => Functions[name] = new([.. cols.Split(' ').Select(c => c[^1] switch
    {
        '#' => new Col(c[..^1], SqlType.BigInt), '%' => new Col(c[..^1], SqlType.Integer), '?' => new Col(c[..^1], SqlType.Boolean), '*' => new Col(c[..^1], Strings), '+' => new Col(c[..^1], Numbers), '~' => new Col(c[..^1], Tags),
        _ => new Col(c, SqlType.VarChar)
    })], rows);

    public static (Col[] Cols, Func<Ctx, IEnumerable<SqlValue[]>> Rows)? Function(string name) => Functions.TryGetValue(name, out var f) ? (f.Cols, f.Rows) : null;

    static DuckDbCatalog()
    {
        Add("duckdb_tables", Place + "table_name table_oid# comment tags~ internal? temporary? has_primary_key? estimated_size# column_count# index_count# check_constraint_count# sql", c => Tables(c).Select(x =>
        {
            var (w, t, note) = x;
            return (SqlValue[])[.. w.Of(t.Schema), S(t.Name), N(w.Oid(note)), S(note?.Comment), Empty, B(false), B(w.Temp), B(t.PrimaryKey != null), N(w.Root.Table(t.Id).Rows.Count), N(t.Columns.Count(k => !k.Hidden)),
                N(t.Indexes.Length + t.Foreign.Length), N(t.Checks.Length), S(Sql(w, t))];
        }));
        Add("duckdb_views", Place + "view_name view_oid# comment tags~ internal? temporary? column_count# sql is_bound?", c => Views(c).Select(x =>
            (SqlValue[])[.. x.In.Of(x.View.Schema), S(x.View.Name), N(x.In.Oid(x.Note)), S(x.Note?.Comment), Empty, B(false), B(x.In.Temp), N(ColumnsOf(x.View, x.Note).Length), S(Sql(x.In, x.View, x.Note)), B(true)])
            .Concat(Own.Values.OrderBy(v => v.Def.Schema).ThenBy(v => v.Def.Name).Select(v => (SqlValue[])[.. System(v.Def.Schema), S(v.Def.Name), N(v.Oid), Null, Empty, B(true), B(false), N(v.Cols.Length), S($"CREATE TEMP VIEW {(v.Def.Schema == "main" ? "" : v.Def.Schema + ".")}{v.Def.Name} AS {v.Def.Sql};"), B(true)])));
        Add("duckdb_columns", Place + "table_name table_oid# column_name column_index% comment internal? column_default is_nullable? data_type data_type_id# character_maximum_length% numeric_precision% numeric_precision_radix% numeric_scale% tags~ is_generated? generation_expression", Columns);
        Add("duckdb_indexes", Place + "index_name index_oid# table_name table_oid# comment tags~ is_unique? is_primary? expressions sql", c => Tables(c).SelectMany(x => x.Table.Indexes.Where(i => !i.Constraint).Select(i => (x.In, x.Table, x.Note, Index: i)))
            .OrderBy(x => x.Index.Name, StringComparer.OrdinalIgnoreCase).Select(x =>
            {
                var (w, t, note, i) = x;
                var mine = w.Root.Catalog.Duck('I', t.Schema, i.Name);
                var keys = Array.ConvertAll(i.Columns, k => t.Columns[k]);
                return (SqlValue[])[.. w.Of(t.Schema), S(i.Name), N(w.Oid(mine)), S(t.Name), N(w.Oid(note)), S(mine?.Comment), Empty, B(i.Unique), B(false),
                    S($"[{string.Join(", ", keys.Select(k => k.Hidden ? $"'({Written(k.Generated!)})'" : DuckDbWriter.Name(k.Name)))}]"),
                    S($"CREATE {(i.Unique ? "UNIQUE " : "")}INDEX {DuckDbWriter.Name(i.Name)} ON {Qualified(t.Schema, t.Name)}({string.Join(", ", keys.Select(k => k.Hidden ? $"({Written(k.Generated!)})" : DuckDbWriter.Name(k.Name)))});")];
            }));
        Add("duckdb_constraints", Place + "table_name table_oid# constraint_index# constraint_type constraint_text expression constraint_column_indexes+ constraint_column_names* constraint_name referenced_table referenced_column_names*", c =>
            Tables(c).SelectMany(x => Constraints(x.In, x.Table).Select(k => (x, k))).Select((p, n) =>
                (SqlValue[])[.. p.x.In.Of(p.x.Table.Schema), S(p.x.Table.Name), N(p.x.In.Oid(p.x.Note)), N(n), S(p.k.Type), S(p.k.Text), S(p.k.Expression), L(p.k.Columns), L(p.k.Columns.Select(i => p.x.Table.Columns[i].Name)), S(p.k.Name),
                    S(p.k.Target?.Name), p.k.Target is { } target ? L(p.k.Targets!.Select(i => target.Columns[i].Name)) : Empty]));
        Add("duckdb_schemas", "oid# database_name database_oid# schema_name comment tags~ internal? sql parent_schema parent_schema_oid#", c =>
            Worlds(c).Where(w => !w.Temp).SelectMany(w => w.Root.Catalog.Schemas.Where(w.Has).Select(s => (Name: s, Note: w.Root.Catalog.Duck('N', s, s))).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(s => new[] { w.Of(s.Name)[3], S(w.Name), N(w.Id), S(DuckNames.Shown(s.Name)), S(s.Note?.Comment), Empty, B(s.Note == null), Null, Null, Null }))
                .Concat(new[] { "information_schema", "main", "pg_catalog" }.Select(s => new[] { System(s)[3], S("system"), N(0), S(s), Null, Empty, B(true), Null, Null, Null }))
                .Append([N(22531), S("temp"), N(22530), S("main"), Null, Empty, B(true), Null, Null, Null]));
        Add("duckdb_databases", "database_name database_oid# path comment tags~ internal? type readonly? encrypted? cipher options~", c =>
            new (string Name, int Oid, string? Path, bool Internal)[] { (c.Session.MainName, 20746, c.Session.Database.InFile ? c.Session.Database.Name : null, false), ("system", 0, null, true), ("temp", 22530, null, true) }
                .Select(d => new[] { S(d.Name), N(d.Oid), S(d.Path), Null, Empty, B(d.Internal), S("duckdb"), B(false), B(false), Null, Empty })
                .Concat(c.Session.Attached.Select((d, i) => new[] { S(d.Name), N(30000 + 1000 * i), S(d.Path), Null, Empty, B(false), S("duckdb"), B(d.ReadOnly), B(false), Null, Empty })));
        Add("duckdb_sequences", Place + "sequence_name sequence_oid# comment tags~ temporary? start_value# min_value# max_value# increment_by# cycle? last_value# sql", c =>
            Worlds(c).SelectMany(w => w.Root.Catalog.Sequences.Where(q => w.Has(q.Schema)).OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase).Select(q =>
            {
                var note = w.Root.Catalog.Duck('S', q.Schema, q.Name);
                return (SqlValue[])[.. w.Of(q.Schema), S(q.Name), N(w.Oid(note)), S(note?.Comment), Empty, B(w.Temp), N(q.Start), N(q.Min), N(q.Max), N(q.Increment), B(q.Cycle), N(Last(q)),
                    S($"CREATE SEQUENCE {DuckDbWriter.Name(q.Name)} INCREMENT BY {q.Increment} MINVALUE {q.Min} MAXVALUE {q.Max} START {(q.Cycle && (q.State.Next > q.Max || q.State.Next < q.Min) ? q.Increment > 0 ? q.Min : q.Max : q.State.Next)} {(q.Cycle ? "" : "NO ")}CYCLE;")];
            })));
        Add("duckdb_types", Place + "type_oid# type_name type_size# logical_type type_category comment tags~ internal? extension_name labels* parameters* parameter_types* varargs", c =>
            Worlds(c).SelectMany(w => w.Root.Catalog.Ducks('Y').Where(d => w.Has(d.Schema)).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(d =>
                (SqlValue[])[.. w.Of(d.Schema), N(w.Oid(d)), S(d.Name), N(Size(d.Type)), S(Base(d.Type)), S(Category(d.Type)), S(d.Comment), Empty, B(false), Null, d.Type.Enum is { } e ? L(e.Values.Select(l => l.Label)) : Null, Empty, Empty, Null]))
                .Concat(Known.Select(k => (Name: k, Type: k is "enum" or "list" or "struct" or "map" or "union" or "array" or "row" or "null" ? null : Parser.ParseType(k, Duck))).Select(k =>
                    (SqlValue[])[.. System("main"), N(k.Type == null ? 100 : Id(k.Type)), S(k.Name), N(k.Name is "decimal" or "dec" or "numeric" ? null : k.Type == null ? k.Name is "list" or "map" ? 16 : 0 : Size(k.Type)), S(k.Type == null ? k.Name == "row" ? "STRUCT" : k.Name.ToUpperInvariant() : Base(k.Type)),
                        S(k.Type == null ? k.Name is "null" or "enum" ? null : "COMPOSITE" : Category(k.Type)), Null, Empty, B(true), Null, Null, Empty, Empty, Null])));
        Add("duckdb_functions", "database_name database_oid schema_name function_name alias_of function_type description comment tags~ return_type parameters* parameter_types* varargs macro_definition has_side_effects? internal? extension_name function_oid# examples* stability categories*", c =>
            Worlds(c).SelectMany(w => w.Root.Catalog.Ducks('M').Concat(w.Root.Catalog.Ducks('F')).Where(d => w.Has(d.Schema)).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).SelectMany(d => d.Forms.Select(f =>
                new[] { S(w.Name), S(w.Id.ToString()), S(DuckNames.Shown(d.Schema)), S(d.Name), Null, S(d.Kind == 'M' ? "macro" : "table_macro"), Null, S(d.Comment), Empty, Null, L(f.Params.Select(p => p.Name)), L(f.Params.Select(p => p.Type == null ? null : DuckDbText.NameOf(p.Type))), Null,
                    S(d.Kind == 'M' ? Written(f.Body) : DuckDbWriter.Write(Parser.ParseQuery(f.Body, Duck))), Null, B(false), Null, N(w.Oid(d)), Empty, Null, Empty })))
                .Concat(DuckDbFunctions.Listed.Select((f, i) => new[] { S("system"), S("0"), S("main"), S(f.Name), Null, S(f.Type), Null, Null, Empty, Null, Empty, Empty, Null, Null, Null, B(true), Null, N(20100 + i), Empty, S(f.Type == "scalar" ? "CONSISTENT" : null), Empty })));
        Add("duckdb_settings", "name value description input_type scope aliases* typed_value", c => Session.SettingsOfDuck.Select(n =>
            new[] { S(n == "timezone" ? "TimeZone" : n == "calendar" ? "Calendar" : n), S(c.Session.SettingDuck(n)), S(""), S(DuckDbText.NameOf(Session.TypeOfSetting(n)!)), S("GLOBAL"), Empty, S(c.Session.SettingDuck(n)) }));
        Add("duckdb_extensions", "extension_name loaded? installed? install_path description aliases* extension_version install_mode installed_from signature_key_fingerprint", _ => new[] { "core_functions", "icu", "json" }.Select(n =>
            new[] { S(n), B(true), B(true), S("(BUILT-IN)"), S(""), Empty, S(""), S("STATICALLY_LINKED"), S(""), S("") }));
        Add("duckdb_keywords", "keyword_name keyword_category", _ => DuckDbWriter.AllKeywords.Select(k => new[] { S(k.Name), S(k.Category) }));
        Add("duckdb_dependencies", "classid# objid# objsubid% refclassid# refobjid# refobjsubid% deptype", c => Tables(c).SelectMany(x => x.Table.Indexes.Where(i => !i.Constraint).Select(i =>
            new[] { N(0), N(x.In.Oid(x.Note)), N(0), N(0), N(x.In.Oid(x.In.Root.Catalog.Duck('I', x.Table.Schema, i.Name))), N(0), S("a") })));
        Add("duckdb_variables", "name value type", c => c.Session.Variables.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => new[] { S(v.Key), S(v.Value.Value.IsNull ? null : DuckDbText.Write(v.Value.Value, v.Value.Type, c.Zone)), S(DuckDbText.NameOf(v.Value.Type)) }));
        Add("duckdb_prepared_statements", "name statement parameter_types* result_types*", c => c.Session.Prepared.Select(p => new[] { S(p.Key), S(p.Value.Text), L(p.Value.Parameters.Select(_ => "UNKNOWN")), Null }));
        Add("duckdb_logs", "context_id# scope connection_id# transaction_id# query_id# thread_id# timestamp type log_level message", _ => []);
        Add("duckdb_secrets", "name type provider persistent? storage scope* secret_string", _ => []);
        Add("duckdb_triggers", Place + "trigger_name trigger_oid# table_name action_timing event_manipulation columns* for_each comment tags~ temporary? sql", c => Tables(c).SelectMany(x => x.Table.Triggers.Select(g => (x.In, x.Table, Trigger: g)))
            .OrderBy(x => x.Trigger.Name, StringComparer.OrdinalIgnoreCase).Select(x =>
            {
                var (w, t, g) = x;
                return (SqlValue[])[.. w.Of(t.Schema), S(g.Name), N(w.Oid(w.Root.Catalog.Duck('G', t.Schema, t.Name + "\0" + g.Name))), S(t.Name), S(g.Time.ToString().ToUpperInvariant()), S(g.Events.ToString().ToUpperInvariant()), L(g.Columns),
                    S(g.Row ? "ROW" : "STATEMENT"), Null, Empty, B(w.Temp), S(Sql(t, g))];
            }));
        Define();
    }

    /// <summary>What makes the database again, in an order that works, and its tables with those first that others refer to.</summary>
    public static (List<string> First, List<string> Last, List<TableDef> Tables) Exported(Ctx c)
    {
        var w = Worlds(c).First();
        var catalog = w.Root.Catalog;
        List<string> all = [.. catalog.Schemas.Where(s => catalog.Duck('N', s, s) != null).Order(StringComparer.OrdinalIgnoreCase).Select(s => $"CREATE SCHEMA {DuckDbWriter.Name(s)};")];
        IEnumerable<string> Of(string function) => Functions[function] is var f && Array.FindIndex(f.Cols, x => x.Name == "sql") is var at ? f.Rows(c).Where(r => r[0].AsString == w.Name && !r[at].IsNull).Select(r => r[at].AsString) : [];
        all.AddRange(Of("duckdb_sequences").Zip(catalog.Sequences.OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase), (sql, q) => sql.Replace($"CREATE SEQUENCE {DuckDbWriter.Name(q.Name)} ", $"CREATE SEQUENCE {Qualified(q.Schema, q.Name)} ")));
        all.AddRange(catalog.Ducks('Y').OrderBy(d => d.Made).Select(d => $"CREATE TYPE {Qualified(d.Schema, d.Name)} AS {(d.Type.Enum is { } e ? $"ENUM ( {string.Join(", ", e.Values.Select(l => DuckDbWriter.Text(l.Label)))} )" : DuckDbText.NameOf(d.Type))};"));
        var tables = Tables(c).Where(x => !x.In.Temp).OrderBy(x => x.Note?.Made ?? 0).ToList();
        all.AddRange(tables.Select(x => Sql(x.In, x.Table)));
        all.AddRange(catalog.Ducks('M').Concat(catalog.Ducks('F')).OrderBy(d => d.Made).Select(d => $"CREATE MACRO {Qualified(d.Schema, d.Name)} {Macro(d)};"));
        all.AddRange(Views(c).Where(x => !x.In.Temp).OrderBy(x => x.Note?.Made ?? 0).Select(x => Sql(x.In, x.View, x.Note)));
        return (all, [.. Of("duckdb_indexes"), .. Of("duckdb_triggers")], tables.ConvertAll(x => x.Table));
    }

    // (x, y := 2) AS ((x + y))
    private static string Macro(DuckDef d) => string.Join(", ", d.Forms.Select(f => $"({string.Join(", ", f.Params.Select(p => DuckDbWriter.Name(p.Name) + (p.Type == null ? "" : " " + DuckDbText.NameOf(p.Type)) + (p.Default == null ? "" : $" := {Written(p.Default)}")))}) AS " +
        (d.Kind == 'M' ? $"({Written(f.Body)})" : $"TABLE ({DuckDbWriter.Write(Parser.ParseQuery(f.Body, Duck))})")));

    // ---- Where things are: the database, and the temporary catalog of the session

    private sealed record World(Root Root, string Name, int Id, bool Temp, bool Attached = false)
    {
        public bool Has(string schema) => DuckNames.Split(schema).Database is { } database ? Attached && Duck.Same(database, Name) : !Attached;
        public long? Oid(DuckDef? d) => d == null ? null : (Temp ? 1_000_000 : Attached ? Id * 100L : 22600) + d.Made;
        public SqlValue[] Of(string schema) => [S(Name), N(Id), S(DuckNames.Shown(schema)), N(Temp ? 22531 : Oid(Root.Catalog.Duck('N', schema, schema)) ?? 20744)];
    }

    private static SqlValue[] System(string schema) => [S("system"), N(0), S(schema), N(schema switch { "information_schema" => 22552, "pg_catalog" => 22554, _ => 20000 })];

    private static IEnumerable<World> Worlds(Ctx c)
    {
        yield return new(c.Root, c.Session.MainName, 20746, false);
        if (c.Root.Temporary is not { } own) yield break;
        yield return new(own, "temp", 22530, true);
        foreach (var (d, i) in c.Session.Attached.Select((d, i) => (d, i))) yield return new(own, d.Name, 30000 + 1000 * i, false, true);
    }

    private static IEnumerable<(World In, TableDef Table, DuckDef? Note)> Tables(Ctx c) => Worlds(c).SelectMany(w => w.Root.Catalog.Tables.Where(t => w.Has(t.Schema)).OrderBy(t => t.Schema, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
        .Select(t => (w, t, w.Root.Catalog.Duck('T', t.Schema, t.Name))));
    private static IEnumerable<(World In, ViewDef View, DuckDef? Note)> Views(Ctx c) => Worlds(c).SelectMany(w => w.Root.Catalog.Views.Where(v => w.Has(v.Schema)).OrderBy(t => t.Schema, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
        .Select(v => (w, v, w.Root.Catalog.Duck('V', v.Schema, v.Name))));

    /// <summary>The number that a sequence gave last.</summary>
    public static long? Last(SequenceDef q) => q.State.Exhausted ? q.State.Next : q.State.Next == q.Start ? null : q.State.Next - q.Increment;

    // ---- Columns

    /// <summary>The columns that a view had when it was made, which stand behind the names given to it.</summary>
    private static (string Name, string Type, string? Comment)[] ColumnsOf(ViewDef v, DuckDef? note) => [.. (note?.Sql ?? "").Split('\n').Skip(1).Select(c => c.Split('\u0001')).Select(c => (c[0], c[1], c.ElementAtOrDefault(2)?.Replace('\u0002', '\n')))];

    private static IEnumerable<SqlValue[]> Columns(Ctx c)
    {
        foreach (var (w, t, note) in Tables(c))
        {
            var n = 0;
            foreach (var x in t.Columns)
                if (!x.Hidden) yield return [.. w.Of(t.Schema), S(t.Name), N(w.Oid(note)), .. Column(x.Name, ++n, x.Comment, false, x.Default, x.Nullable, x.Type, x.Generated, x.Identity)];
        }
        foreach (var (w, v, note) in Views(c))
        {
            var n = 0;
            foreach (var x in ColumnsOf(v, note)) yield return [.. w.Of(v.Schema), S(v.Name), N(w.Oid(note)), .. Column(x.Name, ++n, x.Comment, false, null, true, Parser.ParseType(x.Type, Duck), null)];
        }
        foreach (var v in Own.Values)
            for (var i = 0; i < v.Cols.Length; i++) yield return [.. System(v.Def.Schema), S(v.Def.Name), N(v.Oid), .. Column(v.Cols[i].Name, i + 1, null, true, null, true, v.Cols[i].Type, null)];
    }

    private static SqlValue[] Column(string name, int at, string? comment, bool isOwn, string? normal, bool nullable, SqlType type, string? generated, IdentityDef? identity = null)
    {
        var (precision, radix, scale) = DuckDbText.IsDecimal(type) ? (type.Length, 10, type.Scale) : DuckDbText.NameOf(type) switch
        {
            "TINYINT" => (8, 2, 0), "SMALLINT" => (16, 2, 0), "INTEGER" => (32, 2, 0), "BIGINT" => (64, 2, 0), "HUGEINT" => (128, 2, 0), "FLOAT" => (24, 2, 0), "DOUBLE" => (53, 2, 0), _ => ((int?)null, (int?)null, (int?)null)
        };
        var made = generated == null ? null : $"CAST({Written(generated)} AS {DuckDbWriter.Type(type)})";
        return [S(name), N(at), S(comment), B(isOwn), S(made ?? (normal == null ? null : Written(normal))), B(nullable), S(DuckDbText.NameOf(type)), N(Id(type)), Null, N(precision), N(radix), N(scale), identity == null ? Empty : DuckDbText.MapFrom([(S("identity"), S(identity.Always ? "ALWAYS" : "BY DEFAULT"))]), B(generated != null), S(made)];
    }

    // The numbers of the types
    private static int Id(SqlType type) => type.Enum != null ? 104 : DuckDbText.IsDecimal(type) ? 21 : DuckDbText.NameOf(type) is var name && name.EndsWith("[]") ? 101 : name.EndsWith(']') ? 108 : name.Split('(')[0] switch
    {
        "\"NULL\"" => 1, "BOOLEAN" => 10, "TINYINT" => 11, "SMALLINT" => 12, "INTEGER" => 13, "BIGINT" => 14, "DATE" => 15, "TIME" => 16, "TIMESTAMP_S" => 17, "TIMESTAMP_MS" => 18, "TIMESTAMP" => 19, "TIMESTAMP_NS" => 20, "FLOAT" => 22, "DOUBLE" => 23,
        "BLOB" => 26, "INTERVAL" => 27, "UTINYINT" => 28, "USMALLINT" => 29, "UINTEGER" => 30, "UBIGINT" => 31, "TIMESTAMP WITH TIME ZONE" => 32, "TIME WITH TIME ZONE" => 34, "BIT" => 36, "UHUGEINT" => 49, "HUGEINT" => 50, "UUID" => 54,
        "STRUCT" => 100, "MAP" => 102, "UNION" => 107, _ => 25
    };

    private static string Base(SqlType t) => t.Enum != null ? "ENUM" : t.Code == SqlTypeCode.Json ? "VARCHAR" : DuckDbText.IsDecimal(t) ? "DECIMAL" : DuckDbText.NameOf(t) is var name && name.EndsWith("[]") ? "LIST" : name.EndsWith(']') ? "ARRAY" : name.Split('(')[0];
    private static string? Category(SqlType t) => t.IsNumber ? "NUMERIC" : Base(t) switch
    {
        "VARCHAR" => "STRING", "BOOLEAN" => "BOOLEAN", "LIST" or "ARRAY" or "STRUCT" or "MAP" or "UNION" => "COMPOSITE", "DATE" or "TIME" or "TIMESTAMP" or "TIMESTAMP_S" or "TIMESTAMP_MS" or "TIMESTAMP_NS" or "TIMESTAMP WITH TIME ZONE" or "TIME WITH TIME ZONE" or "INTERVAL" => "DATETIME", _ => null
    };
    private static long? Size(SqlType t) => Base(t) switch
    {
        "ENUM" => t.Enum!.Values.Length <= 255 ? 1 : t.Enum.Values.Length <= 65535 ? 2 : 4, "BOOLEAN" or "TINYINT" or "UTINYINT" => 1, "SMALLINT" or "USMALLINT" => 2, "INTEGER" or "UINTEGER" or "FLOAT" or "DATE" => 4, "STRUCT" or "ARRAY" or "UNION" => 0,
        "DECIMAL" => t.Length < 0 ? null : t.Length <= 4 ? 2 : t.Length <= 9 ? 4 : t.Length <= 18 ? 8 : 16, "HUGEINT" or "UHUGEINT" or "VARCHAR" or "BLOB" or "BIT" or "UUID" or "INTERVAL" or "LIST" or "MAP" => 16, _ => 8
    };

    private static readonly string[] Known = ("bigint binary bit bitstring blob bool boolean bpchar bytea char date datetime dec decimal double enum float float4 float8 guid hugeint int int1 int128 int16 int2 int32 int4 int64 int8 integer integral interval json " +
        "list logical long map null numeric nvarchar oid real row short signed smallint string struct text time timestamp timestamp_ms timestamp_ns timestamp_s timestamp_us timestamptz tinyint ubigint uhugeint uint128 uint16 uint32 uint64 uint8 uinteger union " +
        "usmallint utinyint uuid varbinary varchar").Split(' ');

    // ---- Constraints

    private sealed record Constraint(string Order, string Type, string Text, string? Expression, int[] Columns, string Name, TableDef? Target = null, int[]? Targets = null) { public bool Inline => Order.Length > 4 && Order[4] == 'i'; }

    private static IEnumerable<Constraint> Constraints(World w, TableDef t)
    {
        string Names(IEnumerable<int> columns) => string.Join(", ", columns.Select(i => DuckDbWriter.Name(t.Columns[i].Name)));
        string Called(IEnumerable<int> columns, string end) => string.Join('_', [t.Name, .. columns.Select(i => t.Columns[i].Name), end]);
        var all = new List<Constraint>();
        foreach (var i in t.Indexes)
            if (i.Constraint) all.Add(new(i.Name, i.Primary ? "PRIMARY KEY" : "UNIQUE", $"{(i.Primary ? "PRIMARY KEY" : "UNIQUE")}({Names(i.Columns)})", null, i.Columns, Called(i.Columns, i.Primary ? "pkey" : "key")));
        foreach (var k in t.Checks)
        {
            var e = Parser.ParseExpression(k.Sql, Duck);
            int[] columns = [.. Used(e).Select(t.Find).Where(i => i >= 0).Distinct()];
            all.Add(new(k.Name, "CHECK", $"CHECK({Bracketed(e)})", DuckDbWriter.Write(e), columns, Called(columns, "check")));
        }
        foreach (var f in t.Foreign)
        {
            var target = w.Root.Catalog.Table(f.Target);
            all.Add(new(f.Name, "FOREIGN KEY", $"FOREIGN KEY ({Names(f.Columns)}) REFERENCES {Qualified(target.Schema, target.Name)}({string.Join(", ", f.TargetColumns.Select(i => DuckDbWriter.Name(target.Columns[i].Name)))}){Action(" ON DELETE ", f.OnDelete)}{Action(" ON UPDATE ", f.OnUpdate)}", null, f.Columns,
                string.Join('_', [t.Name, .. f.Columns.Select(i => t.Columns[i].Name), .. f.TargetColumns.Select(i => target.Columns[i].Name), "fkey"]), target, f.TargetColumns));
        }
        for (var i = 0; i < t.Columns.Length; i++)
            if (t.Columns[i] is { Nullable: false, DefaultName: { } at }) all.Add(new(at, "NOT NULL", "NOT NULL", null, [i], Called([i], "not_null")));
        return all.OrderBy(k => k.Order, StringComparer.Ordinal);
    }

    private static string Action(string when, RefAction a) => a switch { RefAction.Cascade => when + "CASCADE", RefAction.SetNull => when + "SET NULL", RefAction.SetDefault => when + "SET DEFAULT", _ => "" };

    private static IEnumerable<string> Used(Expr e) => e is ColumnExpr c ? [c.Name] : e.Kids.SelectMany(Used);

    // ---- Definitions as text

    private static string Written(string sql) => DuckDbWriter.Write(Parser.ParseExpression(sql, Duck));
    // CHECK has one more pair of parentheses than the expression brings along
    private static string Bracketed(Expr e) => DuckDbWriter.Write(e);
    private static string Qualified(string schema, string name) => (Duck.Same(DuckNames.Shown(schema), "main") ? "" : DuckDbWriter.Name(DuckNames.Shown(schema)) + ".") + DuckDbWriter.Name(name);

    private static string Sql(World w, TableDef t)
    {
        var constraints = Constraints(w, t).ToList();
        var key = t.PrimaryKey?.Columns;
        var parts = new List<string>();
        for (var i = 0; i < t.Columns.Length; i++)
        {
            var x = t.Columns[i];
            if (x.Hidden) continue;
            var text = $"{DuckDbWriter.Name(x.Name)} {DuckDbText.NameOf(x.Type)}{(x.Collation == null ? "" : " COLLATE " + x.Collation)}";
            if (x.Generated != null) text += $" GENERATED ALWAYS AS({Written(x.Generated)})";
            if (x.Identity is { } own) text += $" GENERATED {(own.Always ? "ALWAYS" : "BY DEFAULT")} AS IDENTITY{(own.Start == 1 && own.Increment == 1 ? "" : $" (START WITH {own.Start} INCREMENT BY {own.Increment})")}";
            if (x.Default != null) text += $" DEFAULT({Written(x.Default)})";
            var mine = constraints.FindAll(k => k.Inline && k.Columns is [var only] && only == i);
            if (!x.Nullable && key?.Contains(i) != true) text += " NOT NULL";
            if (mine.Exists(k => k.Type == "PRIMARY KEY")) text += " PRIMARY KEY";
            if (mine.Exists(k => k.Type == "UNIQUE")) text += " UNIQUE";
            parts.Add(text);
        }
        parts.AddRange(constraints.Where(k => !k.Inline && k.Type != "NOT NULL").Select(k => k.Text));
        return $"CREATE {(w.Temp ? "TEMP " : "")}TABLE {Qualified(t.Schema, t.Name)}({string.Join(", ", parts)});";
    }

    private static string Sql(World w, ViewDef v, DuckDef? note)
    {
        var names = (note?.Sql ?? "").Split('\n')[0];
        return $"CREATE {(w.Temp ? "TEMP " : "")}VIEW {Qualified(v.Schema, v.Name)}{(names.Length == 0 ? "" : $" ({names})")} AS {DuckDbWriter.Write(v.Query(Duck))};";
    }

    private static string Sql(TableDef t, TriggerDef g)
    {
        var body = Parser.ParseChange(g.When!, Duck);
        var text = body is InsertStatement { Source: { } source, With: null, Output: null } i
            ? $"INSERT INTO {(i.Table.Schema is { } s ? DuckDbWriter.Name(s) + "." : "")}{DuckDbWriter.Name(i.Table.Name)} {(i.Columns == null ? "" : $"({string.Join(", ", i.Columns.Select(n => DuckDbWriter.Name(n)))}) ")}{(source.Body is ValuesBody ? $"({DuckDbWriter.Write(source)})" : DuckDbWriter.Write(source))}"
            : g.When!;
        if (g.Row) text = Regex.Replace(text, @"\b(OLD|NEW)\.", m => $"\"{m.Groups[1].Value.ToUpperInvariant()}\".", RegexOptions.IgnoreCase);
        var rows = (g.NewTable == null ? "" : $" NEW TABLE AS {DuckDbWriter.Name(g.NewTable)}") + (g.OldTable == null ? "" : $" OLD TABLE AS {DuckDbWriter.Name(g.OldTable)}");
        return $"CREATE TRIGGER {DuckDbWriter.Name(g.Name)} {g.Time.ToString().ToUpperInvariant()} {g.Events.ToString().ToUpperInvariant()}{(g.Columns.Length == 0 ? "" : " OF " + string.Join(", ", g.Columns.Select(n => DuckDbWriter.Name(n))))} ON {Qualified(t.Schema, t.Name)}" +
            $"{(rows.Length == 0 ? "" : " REFERENCING" + rows)} FOR EACH {(g.Row ? "ROW" : "STATEMENT")} {text};";
    }

    // ---- Views

    private sealed class OwnView(ViewDef def, long oid)
    {
        public ViewDef Def => def;
        public long Oid => oid;
        private Col[]? _cols;
        public Col[] Cols => _cols ??= Array.ConvertAll(new Binder(Root.Empty(Duck), def.Schema, [], false).Query(def.Query(Duck), null, null).Cols, c => c with { Type = DuckDbText.Plain(c.Type) });
    }

    private static readonly Dictionary<(string Schema, string Name), OwnView> Own = [];
    public static bool IsOwn(ViewDef v) => Own.TryGetValue((v.Schema, v.Name), out var own) && ReferenceEquals(own.Def, v);

    public static ViewDef? View(string? schema, string name)
    {
        name = name.ToLowerInvariant();
        foreach (var s in schema != null ? [schema.ToLowerInvariant()] : new[] { "main", "pg_catalog" })
            if (Own.TryGetValue((s, name), out var v)) return v.Def;
        return null;
    }

    /// <summary>The queries behind PRAGMA.</summary>
    public static string? Pragma(string name) => name switch
    {
        "table_info" => "SELECT column_index - 1 AS cid, column_name AS name, data_type AS type, NOT is_nullable AS \"notnull\", column_default AS dflt_value, coalesce(list_contains((SELECT any_value(constraint_column_names) FROM duckdb_constraints() k " +
            "WHERE k.table_oid = c.table_oid AND constraint_type = 'PRIMARY KEY'), column_name), false) AS pk FROM duckdb_columns() c WHERE table_name = {0} AND schema_name = {1} AND database_name {2} ORDER BY column_index",
        "show_tables" => "SELECT name FROM (SHOW TABLES)",
        "show_tables_expanded" => "FROM (SHOW ALL TABLES)",
        "show_databases" => "SELECT database_name FROM duckdb_databases() WHERE NOT internal ORDER BY 1",
        "database_list" => "SELECT database_oid AS seq, database_name AS name, path AS file FROM duckdb_databases() WHERE NOT internal ORDER BY 1",
        "database_size" => "SELECT current_database() AS database_name, '0 bytes' AS database_size, 0::BIGINT AS block_size, 0::BIGINT AS total_blocks, 0::BIGINT AS used_blocks, 0::BIGINT AS free_blocks, '0 bytes' AS wal_size, '0 bytes' AS memory_usage, current_setting('memory_limit') AS memory_limit",
        "version" => "SELECT 'v2.0.1' AS library_version, 'DnPDB' AS source_id, 'Cyanoptera' AS codename",
        _ => null
    };

    // A view from its source and its columns. Each of them is a name, or name=expression; name:type is NULL of that type, and name- only NULL
    private static void View(string schema, string name, string columns, params string[] sources)
    {
        // Each source can give other expressions than the first
        var parts = sources.Select(source =>
        {
            var given = source.Split('|');
            var own = given.Skip(1).Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x[1]);
            return "SELECT " + string.Join(", ", columns.Split('|').Select(c =>
            {
                var (key, e) = c.Split('=', 2) is [var k, var v] ? (k, v) : c.EndsWith('-') ? (c[..^1], "NULL") : c.Split(':') is [var n, var t] ? (n, $"CAST(NULL AS {t})") : (c, null);
                e = own.GetValueOrDefault(key, e!);
                return e == null ? $"\"{key}\"" : $"{e} AS \"{key}\"";
            })) + " FROM " + given[0];
        });
        Own[(schema, name)] = new(new ViewDef(schema, name, null, string.Join(" UNION ALL ", parts)), 900000 + Own.Count);
    }

    private static void Define()
    {
        foreach (var f in new[] { "columns", "databases", "schemas", "tables", "views" }) Plain("duckdb_" + f, $"SELECT * FROM duckdb_{f}() WHERE NOT internal");
        foreach (var f in new[] { "constraints", "indexes", "types" }) Plain("duckdb_" + f, $"SELECT * FROM duckdb_{f}()");
        Plain("pragma_database_list", Pragma("database_list")!);
        View("main", "sqlite_master", "type='table'|name=table_name|tbl_name=table_name|rootpage=0|sql", "duckdb_tables()", "duckdb_views() WHERE NOT internal|type='view'|name=view_name|tbl_name=view_name", "duckdb_indexes()|type='index'|name=index_name");
        foreach (var n in new[] { "sqlite_schema", "sqlite_temp_master", "sqlite_temp_schema" }) Plain(n, "SELECT * FROM sqlite_master");
        Plain("duckdb_logs", "SELECT * FROM duckdb_logs()");

        const string info = "information_schema", pg = "pg_catalog";
        const string constraint = "constraint_catalog=database_name|constraint_schema=schema_name|constraint_name", table = "table_catalog=database_name|table_schema=schema_name|table_name";
        View(info, "schemata", "catalog_name=database_name|schema_name|schema_owner='duckdb'|default_character_set_catalog:VARCHAR|default_character_set_schema:VARCHAR|default_character_set_name:VARCHAR|sql_path=sql", "duckdb_schemas()");
        View(info, "tables", table + "|table_type=CASE WHEN temporary THEN 'LOCAL TEMPORARY' ELSE 'BASE TABLE' END|self_referencing_column_name:VARCHAR|reference_generation:VARCHAR|user_defined_type_catalog:VARCHAR|user_defined_type_schema:VARCHAR|" +
            "user_defined_type_name:VARCHAR|is_insertable_into='YES'|is_typed='NO'|commit_action=CASE WHEN temporary THEN 'PRESERVE' END|TABLE_COMMENT=comment", "duckdb_tables()", "duckdb_views() WHERE NOT internal|table_name=view_name|table_type='VIEW'|is_insertable_into='NO'|commit_action=NULL");
        View(info, "columns", table + "|column_name|ordinal_position=column_index|column_default|is_nullable=CASE WHEN is_nullable THEN 'YES' ELSE 'NO' END|data_type|character_maximum_length|character_octet_length:INTEGER|numeric_precision|numeric_precision_radix|numeric_scale|" +
            "datetime_precision:INTEGER|interval_type:VARCHAR|interval_precision:INTEGER|character_set_catalog:VARCHAR|character_set_schema:VARCHAR|character_set_name:VARCHAR|collation_catalog:VARCHAR|collation_schema:VARCHAR|collation_name:VARCHAR|" +
            "domain_catalog:VARCHAR|domain_schema:VARCHAR|domain_name:VARCHAR|udt_catalog:VARCHAR|udt_schema:VARCHAR|udt_name:VARCHAR|scope_catalog:VARCHAR|scope_schema:VARCHAR|scope_name:VARCHAR|maximum_cardinality:BIGINT|dtd_identifier:VARCHAR|" +
            "is_self_referencing:BOOLEAN|is_identity=CASE WHEN tags['identity'] IS NOT NULL THEN true END|identity_generation=tags['identity']|identity_start:VARCHAR|identity_increment:VARCHAR|identity_maximum:VARCHAR|identity_minimum:VARCHAR|identity_cycle:BOOLEAN|" +
            "is_generated=CASE WHEN is_generated THEN 'ALWAYS' ELSE 'NEVER' END|generation_expression|is_updatable:BOOLEAN|COLUMN_COMMENT=comment", "duckdb_columns() WHERE NOT internal");
        View(info, "views", table + "=view_name|view_definition=sql|check_option='NONE'|is_updatable='NO'|is_insertable_into='NO'|is_trigger_updatable='NO'|is_trigger_deletable='NO'|is_trigger_insertable_into='NO'", "duckdb_views()");
        View(info, "table_constraints", constraint + "|" + table + "|constraint_type=CASE constraint_type WHEN 'NOT NULL' THEN 'CHECK' ELSE constraint_type END|is_deferrable='NO'|initially_deferred='NO'|enforced='YES'|nulls_distinct='YES'", "duckdb_constraints()");
        View(info, "key_column_usage", constraint + "|" + table + "|column_name=unnest(constraint_column_names)|ordinal_position=generate_subscripts(constraint_column_names, 1)|position_in_unique_constraint=CASE WHEN constraint_type = 'FOREIGN KEY' THEN generate_subscripts(constraint_column_names, 1) END",
            "duckdb_constraints() WHERE constraint_type IN ('PRIMARY KEY', 'UNIQUE', 'FOREIGN KEY')");
        View(info, "referential_constraints", "constraint_catalog=f.database_name|constraint_schema=f.schema_name|constraint_name=f.constraint_name|unique_constraint_catalog=c.database_name|unique_constraint_schema=c.schema_name|unique_constraint_name=c.constraint_name|" +
            "match_option='NONE'|update_rule=coalesce(nullif(regexp_extract(f.constraint_text, 'ON UPDATE ((?:SET )?[A-Z]+)', 1), ''), 'NO ACTION')|delete_rule=coalesce(nullif(regexp_extract(f.constraint_text, 'ON DELETE ((?:SET )?[A-Z]+)', 1), ''), 'NO ACTION')", "duckdb_constraints() f JOIN duckdb_constraints() c ON c.constraint_type IN ('PRIMARY KEY', 'UNIQUE') AND f.schema_oid = c.schema_oid AND f.referenced_table = c.table_name " +
            "AND f.referenced_column_names = c.constraint_column_names WHERE f.constraint_type = 'FOREIGN KEY'");
        View(info, "check_constraints", constraint + "|check_clause=CASE constraint_type WHEN 'NOT NULL' THEN concat(constraint_column_names[1], ' IS NOT NULL') ELSE constraint_text END", "duckdb_constraints() WHERE constraint_type IN ('CHECK', 'NOT NULL')");
        View(info, "constraint_column_usage", table + "|column_name=unnest(constraint_column_names)|" + constraint + "|constraint_type|constraint_text", "duckdb_constraints() WHERE constraint_type <> 'NOT NULL'");
        View(info, "constraint_table_usage", table + "|" + constraint + "|constraint_type", "duckdb_constraints() WHERE constraint_type <> 'NOT NULL'");
        View(info, "character_sets", "character_set_catalog:VARCHAR|character_set_schema:VARCHAR|character_set_name='UTF8'|character_repertoire='UCS'|form_of_use='UTF8'|default_collate_catalog=current_database()|default_collate_schema='pg_catalog'|default_collate_name='ucs_basic'", "(VALUES (1))");

        View(pg, "pg_namespace", "oid|nspname=schema_name|nspowner=0|nspacl-", "duckdb_schemas() WHERE database_name = current_database()");
        View(pg, "pg_database", "oid=database_oid|datname=database_name|datallowconn=true|datistemplate=false", "duckdb_databases()");
        View(pg, "pg_tables", "schemaname=schema_name|tablename=table_name|tableowner='duckdb'|tablespace-|hasindexes=index_count > 0|hasrules=false|hastriggers=false", "duckdb_tables()");
        View(pg, "pg_views", "schemaname=schema_name|viewname=view_name|viewowner='duckdb'|definition=sql", "duckdb_views()");
        View(pg, "pg_indexes", "schemaname=schema_name|tablename=table_name|indexname=index_name|tablespace-|indexdef=sql", "duckdb_indexes()");
        View(pg, "pg_sequences", "schemaname=schema_name|sequencename=sequence_name|sequenceowner='duckdb'|data_type=0|start_value|min_value|max_value|increment_by|cycle|cache_size=0|last_value", "duckdb_sequences()");
        View(pg, "pg_sequence", "seqrelid=sequence_oid|seqtypid=0|seqstart=start_value|seqincrement=increment_by|seqmax=max_value|seqmin=min_value|seqcache=0|seqcycle=cycle", "duckdb_sequences()");
        View(pg, "pg_settings", "name|setting=value|short_desc=description|vartype=input_type", "duckdb_settings()");
        View(pg, "pg_attrdef", "oid=column_index|adrelid=table_oid|adnum=column_index|adbin=column_default", "duckdb_columns() WHERE column_default IS NOT NULL");
        const string number = "CASE data_type_id WHEN 10 THEN 16 WHEN 12 THEN 21 WHEN 13 THEN 23 WHEN 14 THEN 20 WHEN 22 THEN 700 WHEN 23 THEN 701 WHEN 21 THEN 1700 WHEN 25 THEN 1043 WHEN 26 THEN 17 WHEN 15 THEN 1082 WHEN 16 THEN 1083 WHEN 19 THEN 1114 " +
            "WHEN 32 THEN 1184 WHEN 27 THEN 1186 WHEN 54 THEN 2950 WHEN 36 THEN 1560 WHEN 34 THEN 1266 ELSE data_type_id + 16384 END";
        View(pg, "pg_attribute", $"attrelid=table_oid|attname=column_name|atttypid=CAST({number} AS BIGINT)|attstattarget=0|attlen-|attnum=column_index|attndims=0|attcacheoff=-1|atttypmod=CASE WHEN data_type LIKE 'DECIMAL%' THEN numeric_precision * 1000 + numeric_scale ELSE -1 END|" +
            "attbyval=false|attstorage-|attalign-|attnotnull=NOT is_nullable|atthasdef=column_default IS NOT NULL|atthasmissing=false|attidentity=''|attgenerated=''|attisdropped=false|attislocal=true|attinhcount=0|attcollation=0|attcompression-|attacl-|attoptions-|attfdwoptions-|attmissingval-", "duckdb_columns()");
        View(pg, "pg_class", "oid=table_oid|relname=table_name|relnamespace=schema_oid|reltype=0|reloftype=0|relowner=0|relam=0|relfilenode=0|reltablespace=0|relpages=0|reltuples=CAST(estimated_size AS FLOAT)|relallvisible=0|reltoastrelid=0|reltoastidxid=0|relhasindex=index_count > 0|" +
            "relisshared=false|relpersistence=CASE WHEN temporary THEN 't' ELSE 'p' END|relkind='r'|relnatts=column_count|relchecks=check_constraint_count|relhasoids=false|relhaspkey=has_primary_key|relhasrules=false|relhastriggers=false|relhassubclass=false|relrowsecurity=false|" +
            "relispopulated=true|relreplident-|relispartition=false|relrewrite=0|relfrozenxid=0|relminmxid-|relacl-|reloptions-|relpartbound-", "duckdb_tables()",
            "duckdb_views()|oid=view_oid|relname=view_name|reltuples=0|relhasindex=false|relkind='v'|relchecks=0|relhaspkey=false", "duckdb_sequences()|oid=sequence_oid|relname=sequence_name|reltuples=0|relhasindex=false|relkind='S'|relnatts=0|relchecks=0|relhaspkey=false",
            "duckdb_indexes()|oid=index_oid|relname=index_name|reltuples=0|relhasindex=false|relpersistence='t'|relkind='i'|relnatts=NULL|relchecks=0|relhaspkey=false");
        View(pg, "pg_index", "indexrelid=index_oid|indrelid=table_oid|indnatts=0|indnkeyatts=0|indisunique=is_unique|indisprimary=is_primary|indisexclusion=false|indimmediate=true|indisclustered=false|indisvalid=true|indcheckxmin=false|indisready=true|indislive=true|indisreplident=false|" +
            "indkey:INTEGER[]|indcollation:BIGINT[]|indclass:BIGINT[]|indoption:INTEGER[]|indexprs=expressions|indpred-", "duckdb_indexes()");
        View(pg, "pg_constraint", "oid=table_oid * 1000000 + constraint_index|conname=constraint_text|connamespace=schema_oid|contype=CASE constraint_type WHEN 'CHECK' THEN 'c' WHEN 'UNIQUE' THEN 'u' WHEN 'PRIMARY KEY' THEN 'p' WHEN 'FOREIGN KEY' THEN 'f' ELSE 'x' END|condeferrable=false|" +
            "condeferred=false|convalidated=true|conrelid=table_oid|contypid=0|conindid=0|conparentid=0|confrelid=0|confupdtype-|confdeltype-|confmatchtype-|conislocal=true|coninhcount=0|connoinherit=false|conkey=constraint_column_indexes|confkey-|conpfeqop-|conppeqop-|conffeqop-|conexclop-|conbin=expression", "duckdb_constraints()");
        View(pg, "pg_type", "oid=CASE WHEN internal THEN " + number.Replace("data_type_id", "type_oid").Replace("type_oid + 16384", "NULL") + " ELSE type_oid END|typname=CASE logical_type WHEN 'BOOLEAN' THEN 'bool' WHEN 'SMALLINT' THEN 'int2' WHEN 'INTEGER' THEN 'int4' WHEN 'BIGINT' THEN 'int8' WHEN 'FLOAT' THEN 'float4' WHEN 'DOUBLE' THEN 'float8' WHEN 'DECIMAL' THEN 'numeric' WHEN 'BLOB' THEN 'bytea' " +
            "WHEN 'TIMESTAMP WITH TIME ZONE' THEN 'timestamptz' WHEN 'ENUM' THEN lower(type_name) ELSE lower(logical_type) END|typnamespace=schema_oid|typowner=0|typlen=type_size|typbyval=false|typtype=CASE logical_type WHEN 'ENUM' THEN 'e' ELSE 'b' END|typcategory=CASE type_category WHEN 'NUMERIC' THEN 'N' WHEN 'STRING' THEN 'S' WHEN 'DATETIME' THEN 'D' " +
            "WHEN 'BOOLEAN' THEN 'B' WHEN 'COMPOSITE' THEN 'C' ELSE 'X' END|typispreferred=false|typisdefined=true|typdelim-|typrelid-|typsubscript-|typelem-|typarray-|typinput-|typoutput-|typreceive-|typsend-|typmodin-|typmodout-|typanalyze-|typalign='d'|typstorage='p'|typnotnull-|typbasetype-|" +
            "typtypmod-|typndims-|typcollation-|typdefaultbin-|typdefault-|typacl-", "duckdb_types()");
        View(pg, "pg_enum", "oid-|enumtypid=type_oid|enumsortorder=CAST(n AS INTEGER)|enumlabel=label", "(SELECT type_oid, unnest(labels) AS label, generate_subscripts(labels, 1) AS n FROM duckdb_types() WHERE logical_type = 'ENUM' AND labels IS NOT NULL)");
        View(pg, "pg_description", "objoid=table_oid|classoid=CAST(database_oid AS VARCHAR)|objsubid=0|description=comment", "duckdb_tables()", "duckdb_columns() WHERE NOT internal|objsubid=column_index", "duckdb_views() WHERE NOT internal|objoid=view_oid", "duckdb_indexes()|objoid=index_oid",
            "duckdb_sequences()|objoid=sequence_oid", "duckdb_types() WHERE NOT internal|objoid=type_oid", "duckdb_functions() WHERE NOT internal|objoid=function_oid");
        View(pg, "pg_depend", "classid|objid|objsubid|refclassid|refobjid|refobjsubid|deptype", "duckdb_dependencies()");
        View(pg, "pg_proc", "oid=function_oid|proname=function_name|pronamespace=s.oid|prokind=CASE function_type WHEN 'aggregate' THEN 'a' ELSE 'f' END|proretset=function_type LIKE 'table%'|pronargs=len(parameters)|prorettype=return_type|proargtypes=parameter_types|proargnames=parameters|prosqlbody=macro_definition|" +
            "proisagg=function_type = 'aggregate'", "duckdb_functions() f LEFT JOIN duckdb_schemas() s USING (database_name, schema_name)");
        View(pg, "pg_collation", "oid=CAST(0 AS BIGINT)|collname='nocase'", "(VALUES (1))");
        View(pg, "pg_am", "oid=0|amname='art'|amhandler-|amtype='i'", "(VALUES (1))");
        View(pg, "pg_tablespace", "oid=0|spcname='pg_default'|spcowner=0|spcacl-|spcoptions-", "(VALUES (1))");

        void Plain(string name, string sql) => Own[("main", name)] = new(new ViewDef("main", name, null, sql), 900000 + Own.Count);
    }
}
