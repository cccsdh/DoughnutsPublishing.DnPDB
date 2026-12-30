using System.Runtime.CompilerServices;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The schema pg_catalog as far as tools and scripts read it, and the functions that go with it.</summary>
internal static partial class PostgreSqlCatalog
{
    // ---- Everything that has a number

    /// <summary>Kind is as in pg_class.relkind, and for others c (constraint), t (type), n (schema), f (function), g (trigger).</summary>
    public sealed record Thing(char Kind, string Schema, string Name, object Def, TableDef? Table = null)
    {
        public long Id { get; } = Known.GetValueOrDefault(Kind == 'n' ? Name : "", IdOf(Kind is 'r' or 'v' or 'm' or 'S' or 'i' ? 'r' : Kind, Schema, Kind is 'c' or 'g' ? $"{Table?.Name}.{Name}" : Def is RoutineDef r ? KeyOf(r) : Name));
    }

    private static readonly Dictionary<string, long> Known = new() { ["pg_catalog"] = 11, ["public"] = 2200, ["information_schema"] = 13000 };

    // A number that stays the same as long as the name does, and is not in the files
    private static long IdOf(char kind, string schema, string name)
    {
        var hash = 2166136261u;
        foreach (var ch in $"{kind}{schema}.{name}") hash = (hash ^ ch) * 16777619;
        return (hash & 0x7FFFFFFF) | 0x4000;
    }

    internal sealed class Things
    {
        private readonly Dictionary<long, Thing> _byId = [];
        private readonly Dictionary<(string, string), Thing> _relations = [];
        public List<Thing> All { get; } = [];

        public Things(Catalog c)
        {
            foreach (var s in c.Schemas.Concat(["pg_catalog", "information_schema"])) Add(new Thing('n', "", s, s));
            foreach (var t in c.Tables)
            {
                Add(new Thing(t.Materialized != null ? 'm' : 'r', t.Schema, t.Name, t));
                Add(new Thing('t', t.Schema, t.Name, t));
                foreach (var i in t.Indexes)
                {
                    Add(new Thing('i', t.Schema, i.Name, i, t));
                    if (i.Constraint) Add(new Thing('c', t.Schema, i.Name, i, t));
                }
                foreach (var k in t.Checks) Add(new Thing('c', t.Schema, k.Name, k, t));
                foreach (var f in t.Foreign) Add(new Thing('c', t.Schema, f.Name, f, t));
                foreach (var x in t.Shown)
                {
                    if (!x.Nullable) Add(new Thing('c', t.Schema, $"{t.Name}_{x.Name}_not_null", x, t));
                    if (x.Identity?.Sequence is { } name) Add(new Thing('S', t.Schema, name, x, t));
                }
                foreach (var g in t.Triggers) Add(new Thing('g', t.Schema, g.Name, g, t));
            }
            foreach (var v in c.Views)
            {
                Add(new Thing('v', v.Schema, v.Name, v));
                Add(new Thing('t', v.Schema, v.Name, v));
            }
            foreach (var s in c.Sequences) Add(new Thing('S', s.Schema, s.Name, s));
            foreach (var e in c.Enums) Add(new Thing('t', e.Schema, e.Name, e));
            foreach (var d in c.Domains) Add(new Thing('t', d.Schema, d.Name, d));
            foreach (var r in c.AllRoutines) Add(new Thing('f', r.Schema, r.Name, r));
            foreach (var v in Views) Add(new Thing('v', "pg_catalog", v.Name, v));
        }

        private void Add(Thing t)
        {
            All.Add(t);
            _byId.TryAdd(t.Id, t);
            if (t.Kind is 'r' or 'v' or 'm' or 'S' or 'i') _relations.TryAdd((t.Schema, t.Name), t);
        }

        public Thing? ById(long id) => _byId.GetValueOrDefault(id);
        public Thing? Relation(string schema, string name) => _relations.GetValueOrDefault((schema, name));
        public IEnumerable<Thing> Relations => All.Where(t => t.Kind is 'r' or 'v' or 'm' or 'S' or 'i');
        public IEnumerable<Thing> Constraints => All.Where(t => t.Kind == 'c');
    }

    private static readonly ConditionalWeakTable<Catalog, Things> Cache = [];
    public static Things Of(Catalog c) => Cache.GetValue(c, k => new Things(k));
    private static long SchemaId(string name) => Known.GetValueOrDefault(name, IdOf('n', "", name));
    private static long TableId(TableDef t) => IdOf('r', t.Schema, t.Name);

    private static Thing? Find(Ctx c, long id) => (c.Root.Temporary == null ? null : Of(c.Root.Temporary.Catalog).ById(id)) ?? Of(c.Root.Catalog).ById(id);

    // ---- Types

    private static readonly (long Id, string Short, SqlType Type, int Size, char Category, long Array)[] Types =
    [
        (16, "bool", SqlType.Boolean, 1, 'B', 1000), (17, "bytea", SqlType.VarBinary, -1, 'U', 1001), (20, "int8", SqlType.BigInt, 8, 'N', 1016), (21, "int2", SqlType.SmallInt, 2, 'N', 1005), (23, "int4", SqlType.Integer, 4, 'N', 1007),
        (25, "text", SqlType.Clob, -1, 'S', 1009), (114, "json", SqlType.Json, -1, 'U', 199), (700, "float4", SqlType.Real, 4, 'N', 1021), (701, "float8", SqlType.Double, 8, 'N', 1022),
        (790, "money", new SqlType(SqlTypeCode.Numeric, 19, 2) { Variant = Variant.Money }, 8, 'N', 791), (869, "inet", SqlType.Clob with { Variant = Variant.Inet }, -1, 'I', 1041), (1042, "bpchar", new SqlType(SqlTypeCode.Char, 1), -1, 'S', 1014),
        (1043, "varchar", SqlType.VarChar, -1, 'S', 1015), (1082, "date", SqlType.Date, 4, 'D', 1182), (1083, "time", SqlType.Time with { Scale = 6 }, 8, 'D', 1183), (1114, "timestamp", SqlType.Timestamp with { Scale = 6 }, 8, 'D', 1115),
        (1184, "timestamptz", SqlType.TimestampTz with { Scale = 6 }, 8, 'D', 1185), (1186, "interval", SqlType.Interval, 16, 'T', 1187), (1700, "numeric", SqlType.Numeric, -1, 'N', 1231), (2950, "uuid", SqlType.Uuid, 16, 'U', 2951),
        (3802, "jsonb", SqlType.Jsonb, -1, 'U', 3807), (2205, "regclass", new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegClass }, 4, 'N', 2210), (2206, "regtype", new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegType }, 4, 'N', 2211),
        (705, "unknown", SqlType.Unknown, -2, 'X', 0), (2249, "record", new SqlType(SqlTypeCode.Array) { Variant = Variant.Row }, -1, 'P', 2287), (2278, "void", SqlType.Null, 4, 'P', 0), (2279, "trigger", SqlType.Null, 4, 'P', 0)
    ];

    /// <summary>int4 and the like, and _int4 for an array of it.</summary>
    public static SqlType? TypeNamed(string name) => Array.Find(Types, t => t.Short == name) is { Short: not null, Type.IsNull: false } known ? Modified(known.Type, -1)
        : name is ['_', ..] && Array.Find(Types, t => t.Short == name[1..]) is { Array: > 0 } item ? SqlType.ArrayOf(Modified(item.Type, -1)) : null;

    public static long IdOf(SqlType t)
    {
        if (t.Element is { } e) return e.Enum != null ? IdOf(e) + 1 : Array.Find(Types, x => x.Id == IdOf(e)).Array;
        if (t.Enum is { } own) return IdOf('t', own.Schema, own.Name);
        return Array.Find(Types, x => x.Type.Code == t.Code && x.Type.Variant == t.Variant || x.Type.IsBinary && t.IsBinary || x.Id == 21 && t.Code == SqlTypeCode.TinyInt || x.Id == 1700 && t.Code == SqlTypeCode.DecFloat || x.Id == 1186 && t.IsInterval).Id;
    }

    // Lengths and digits in one number
    private static long Modifier(SqlType t) => (t.Element ?? t) switch
    {
        { Code: SqlTypeCode.VarChar or SqlTypeCode.Char, Length: >= 0 } x => x.Length + 4, { Code: SqlTypeCode.Numeric, Length: >= 0, Variant: Variant.None } x => ((long)x.Length << 16 | (uint)x.Scale) + 4,
        { IsDateTime: true, Code: not SqlTypeCode.Date, Scale: < 6 } x => x.Scale, _ => -1
    };

    private static SqlType Modified(SqlType t, long m) => m < 0 ? t.Code == SqlTypeCode.Char ? t with { Length = -1 } : t : t.Code switch
    {
        SqlTypeCode.VarChar or SqlTypeCode.Char => t with { Length = (int)m - 4 }, SqlTypeCode.Numeric => t with { Length = (int)(m - 4 >> 16), Scale = (int)(m - 4 & 0xFFFF) }, SqlTypeCode.Time or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz => t with { Scale = (int)m }, _ => t
    };

    private static string? TypeText(Ctx c, long id, long modifier)
    {
        if (Array.Find(Types, x => x.Id == id) is { Short: not null } known) return known.Id is 2278 or 2279 ? known.Short : PostgreSqlText.NameOf(Modified(known.Type, modifier));
        if (Array.Find(Types, x => x.Array == id) is { Short: not null, Id: > 0 } item) return PostgreSqlText.NameOf(Modified(item.Type, modifier)) + "[]";
        if (Find(c, id) is { Kind: 't' } own) return Shown(own.Schema, own.Name);
        return Find(c, id - 1) is { Kind: 't' } element ? Shown(element.Schema, element.Name) + "[]" : null;

        string Shown(string schema, string name) => (c.Session.Path.Contains(schema) ? "" : PostgreSqlText.Quoted(schema) + ".") + PostgreSqlText.Quoted(name);
    }

    // ---- regclass, regtype

    /// <summary>The parts of a name in text, such as public."Order Items".</summary>
    public static ObjectName Name(string text)
    {
        List<string> parts;
        try { parts = [.. Lexer.Read(text, Dialect.PostgreSql).Where(k => k.Kind != TokenKind.End && k.Text != ".").Select(k => k.Kind == TokenKind.Word ? k.Text.ToLowerInvariant() : k.Kind == TokenKind.Quoted ? k.Text : throw Bad())]; }
        catch (DnpDbException) { throw Bad(); }
        return parts.Count is 1 or 2 or 3 ? new ObjectName(parts.Count > 1 ? parts[^2] : null, parts[^1]) : throw Bad();

        DnpDbException Bad() => Err.Make("42602", $"'{text}' is no name.");
    }

    public static SqlValue Look(Binder b, string text, Variant kind)
    {
        if (long.TryParse(text, out var number)) return SqlValue.Enum(number, text);
        if (text == "-") return SqlValue.Enum(0, "-");
        if (kind == Variant.RegType)
        {
            var type = b.Known(Parser.ParseType(text, Dialect.PostgreSql));
            return SqlValue.Enum(IdOf(type), PostgreSqlText.NameOf(type, true));
        }
        if (kind is Variant.RegProc or Variant.RegProcedure) return LookRoutine(b, b.Root, b.Path, text, kind == Variant.RegProcedure);
        var name = Name(text);
        if (kind == Variant.RegNamespace) return All(b.Root).FirstOrDefault(x => x.Kind == 'n' && x.Name == name.Name) is { } schema ? SqlValue.Enum(schema.Id, PostgreSqlText.Quoted(schema.Name)) : throw Err.Make("3F000", $"There is no schema {name.Name}.");
        var t = b.Relation(name) ?? throw Err.Make("42P01", $"There is no table {name}.");
        return SqlValue.Enum(t.Id, Shown(t, n => b.Relation(new ObjectName(null, n))?.Id == t.Id));
    }

    private static string Shown(Thing t, Func<string, bool> visible) => (visible(t.Name) ? "" : PostgreSqlText.Quoted(t.Schema) + ".") + PostgreSqlText.Quoted(t.Name);

    public static SqlValue Named(Ctx c, long id, Variant kind)
    {
        if (id == 0) return SqlValue.Enum(0, "-");
        if (kind == Variant.RegType) return SqlValue.Enum(id, TypeText(c, id, -1) ?? id.ToString());
        if (kind is Variant.RegProc or Variant.RegProcedure) return SqlValue.Enum(id, RoutineOf(c, id) is { } r ? Shown(r, c.Root, c.Session.Path, kind == Variant.RegProcedure) : id.ToString());
        if (kind == Variant.RegNamespace) return SqlValue.Enum(id, Find(c, id) is { Kind: 'n' } schema ? PostgreSqlText.Quoted(schema.Name) : id.ToString());
        return Find(c, id) is { } t ? SqlValue.Enum(id, Shown(t, n => c.Session.Path.Select(s => Of(c.Root.Catalog).Relation(s, n)).FirstOrDefault(x => x != null)?.Id == id || t.Schema == "pg_catalog")) : SqlValue.Enum(id, id.ToString());
    }

    // ---- Sequences

    // What to take numbers from: a sequence, or the identity column that has this one
    private static (Func<long> Take, Action<long, bool> Set, long Min, long Max, string Schema, string Name) Numbers(Ctx c, in SqlValue sequence)
    {
        if (Find(c, sequence.Bits) is not { Kind: 'S' } t) throw Err.Make(Find(c, sequence.Bits) == null ? "42P01" : "42809", $"{sequence.AsString} is no sequence.");
        if (t.Def is SequenceDef s) return (s.Take, (n, used) => Set(s.State, n, used, s.Increment, s.Min, s.Max), s.Min, s.Max, s.Schema, s.Name);
        var i = ((ColumnDef)t.Def).Identity!;
        var state = c.Root.Table(t.Table!.Id).Identity!;
        return (() => state.Take(i.Increment, i.Min, i.Max, i.Cycle, t.Name), (n, used) => Set(state, n, used, i.Increment, i.Min, i.Max), i.Min, i.Max, t.Schema, t.Name);

        static void Set(SequenceState state, long n, bool used, long increment, long min, long max)
        {
            // Beyond the end there is no next number
            if (used && (increment > 0 ? n > max - increment : n < min - increment)) state.Restore(n, true);
            else state.Restart(used ? n + increment : n);
        }
    }

    public static SqlValue Next(Ctx c, in SqlValue sequence)
    {
        var numbers = Numbers(c, sequence);
        var n = numbers.Take();
        c.Session.LastNumbers[(numbers.Schema, numbers.Name)] = n;
        c.Session.LastSequence = (numbers.Schema, numbers.Name);
        return SqlValue.Int(n);
    }

    public static SqlValue Current(Ctx c, in SqlValue sequence)
    {
        var numbers = Numbers(c, sequence);
        return c.Session.LastNumbers.TryGetValue((numbers.Schema, numbers.Name), out var n) ? SqlValue.Int(n) : throw Err.Make("55000", $"The session has taken no number from {numbers.Name} yet.");
    }

    public static SqlValue Set(Ctx c, in SqlValue sequence, long n, bool used)
    {
        var numbers = Numbers(c, sequence);
        if (n < numbers.Min || n > numbers.Max) throw Err.Make("22003", $"{n} is not between {numbers.Min} and {numbers.Max}, the ends of {numbers.Name}.");
        numbers.Set(n, used);
        if (used) c.Session.LastNumbers[(numbers.Schema, numbers.Name)] = n;
        return SqlValue.Int(n);
    }

    public static SqlValue Last(Ctx c) => c.Session.LastSequence is { } s && c.Session.LastNumbers.TryGetValue(s, out var n) ? SqlValue.Int(n) : throw Err.Make("55000", "The session has taken no number from a sequence yet.");

    public static SqlValue OwnedBy(Ctx c, string table, string column)
    {
        var name = Name(table);
        var t = new Binder(c.Root, c.Session.SearchPath, [], false).Find<TableDef>(name) ?? throw Binder.NoTable(c.Root.Catalog, name);
        var at = t.Find(column);
        if (at < 0) throw Err.Make("42703", $"Table {t.Name} has no column {column}.");
        var found = t.Columns[at].Identity?.Sequence ?? c.Root.Catalog.Sequences.FirstOrDefault(s => s.Owner is { } o && o.Table == t.Id && o.Column == column)?.Name;
        return S(found == null ? null : $"{PostgreSqlText.Quoted(t.Schema)}.{PostgreSqlText.Quoted(found)}");
    }

    // ---- Definitions as text

    private static string Wrapped(string sql) => sql.StartsWith('(') && sql.EndsWith(')') ? sql : $"({sql})";
    private static string Columns(TableDef t, IEnumerable<int> columns) => string.Join(", ", columns.Select(i => PostgreSqlText.Quoted(t.Columns[i].Name)));
    private static string Rule(RefAction a) => a switch { RefAction.NoAction => "NO ACTION", RefAction.SetNull => "SET NULL", RefAction.SetDefault => "SET DEFAULT", _ => a.ToString().ToUpperInvariant() };

    public static SqlValue TypeOf(Ctx c, in SqlValue id, in SqlValue modifier) => id.IsNull ? SqlValue.Null : S(TypeText(c, id.Bits, modifier.IsNull ? -1 : modifier.Bits) ?? "???");

    public static SqlValue IndexText(Ctx c, long id, int column = 0)
    {
        if (Find(c, id) is not { Kind: 'i', Def: IndexDef i, Table: { } t }) return SqlValue.Null;
        var parts = i.Columns.Select((n, k) => Part(t, n) + (column == 0 && i.Options?[k] is { Length: > 0 } o ? " " + o : "")).ToList();
        if (column > 0) return S(column <= parts.Count ? parts[column - 1] : "");
        return S($"CREATE {(i.Unique ? "UNIQUE " : "")}INDEX {PostgreSqlText.Quoted(i.Name)} ON {PostgreSqlText.Quoted(t.Schema)}.{PostgreSqlText.Quoted(t.Name)} USING {i.Method} ({string.Join(", ", parts)})" +
            (i.Include.Length > 0 ? $" INCLUDE ({Columns(t, i.Include)})" : "") + (i.Unique && !i.NullsDistinct && !i.Primary ? " NULLS NOT DISTINCT" : "") + (i.Filter != null ? $" WHERE {Wrapped(i.Filter)}" : ""));

        static string Part(TableDef t, int n)
        {
            if (!t.Columns[n].Hidden) return PostgreSqlText.Quoted(t.Columns[n].Name);
            var sql = t.Columns[n].Generated!;
            return Parser.ParseExpression(sql, Dialect.PostgreSql) is FunctionExpr f && (f.Called != null || char.IsLetter(f.Name[0])) ? sql : $"({Wrapped(sql)})";
        }
    }

    public static SqlValue ConstraintText(Ctx c, long id)
    {
        if (Find(c, id) is not { Kind: 'c', Table: { } t } k) return SqlValue.Null;
        return S(k.Def switch
        {
            IndexDef i => $"{(i.Primary ? "PRIMARY KEY" : i.NullsDistinct ? "UNIQUE" : "UNIQUE NULLS NOT DISTINCT")} ({Columns(t, i.Columns)}){(i.Include.Length > 0 ? $" INCLUDE ({Columns(t, i.Include)})" : "")}{Timing(i.Deferrable, i.Deferred)}",
            CheckDef x => $"CHECK (({x.Sql}))",
            ColumnDef x => $"NOT NULL {PostgreSqlText.Quoted(x.Name)}",
            ForeignDef f => $"FOREIGN KEY ({Columns(t, f.Columns)}) REFERENCES {Shown(new Thing('r', c.Root.Catalog.Table(f.Target).Schema, c.Root.Catalog.Table(f.Target).Name, t), _ => c.Session.Path.Contains(c.Root.Catalog.Table(f.Target).Schema))}({Columns(c.Root.Catalog.Table(f.Target), f.TargetColumns)})" +
                (f.OnUpdate != RefAction.NoAction ? $" ON UPDATE {Rule(f.OnUpdate)}" : "") + (f.OnDelete != RefAction.NoAction ? $" ON DELETE {Rule(f.OnDelete)}" : "") + Timing(f.Deferrable, f.Deferred),
            _ => ""
        });

        static string Timing(bool can, bool does) => !can ? "" : does ? " DEFERRABLE INITIALLY DEFERRED" : " DEFERRABLE";
    }

    public static SqlValue ViewText(Ctx c, long id) => Find(c, id)?.Def switch { ViewDef v => S(Definition(v.Sql)), TableDef { Materialized: { } sql } => S(Definition(sql)), _ => SqlValue.Null };
    private static string Definition(string sql) => " " + sql.Trim() + ";";
    public static SqlValue Visible(Ctx c, long id) => Find(c, id) is { } t ? SqlValue.Bool(t.Schema == "pg_catalog" || c.Session.Path.Select(s => Of(c.Root.Catalog).Relation(s, t.Name)).FirstOrDefault(x => x != null)?.Id == id) : SqlValue.Null;
    public static SqlValue Size(Ctx c, long id) => Find(c, id) is { } t ? SqlValue.Int(t.Def is TableDef d ? ((long)c.Root.Table(d.Id).Rows.Count * 64 + 8191) / 8192 * 8192 : 8192) : SqlValue.Null;

    // ---- Views

    private static SqlValue S(string? s) => Information.S(s);
    private static SqlValue N(long? n) => Information.N(n);
    private static SqlValue B(bool b) => SqlValue.Bool(b);
    private static readonly SqlValue None = SqlValue.Null, Me = SqlValue.Int(10), No = SqlValue.False, Yes = SqlValue.True, Zero = SqlValue.Int(0);
    private static SqlValue Numbered(TableDef t, IEnumerable<int> columns) => SqlValue.Array([.. columns.Select(i => t.Columns[i].Hidden ? Zero : SqlValue.Int(Position(t, i)))]);
    // Hidden columns do not count
    private static int Position(TableDef t, int column) => t.Columns.Take(column + 1).Count(x => !x.Hidden);
    private static SqlValue Char(RefAction a) => S(a switch { RefAction.NoAction => "a", RefAction.Restrict => "r", RefAction.Cascade => "c", RefAction.SetNull => "n", _ => "d" });

    // Names ending in # are BIGINT, in @ BIGINT[], in & INTEGER, in ? BOOLEAN, in % REAL, in ~ SMALLINT[], and in * TEXT[]
    private static Information View(string name, string cols, Func<Ctx, IEnumerable<SqlValue[]>> rows) => new(name, [.. cols.Split(' ').Select(c => c[^1] switch
    {
        '#' => new Col(c[..^1], SqlType.BigInt), '@' => new Col(c[..^1], SqlType.ArrayOf(SqlType.BigInt)), '&' => new Col(c[..^1], SqlType.Integer), '?' => new Col(c[..^1], SqlType.Boolean), '%' => new Col(c[..^1], SqlType.Real), '~' => new Col(c[..^1], SqlType.ArrayOf(SqlType.SmallInt)), '*' => new Col(c[..^1], SqlType.ArrayOf(SqlType.Clob)),
        _ => new Col(c, SqlType.Clob)
    })], rows);

    private static Information Empty(string name, string cols) => View(name, cols, _ => []);

    private static IEnumerable<(long Id, TableDef? Table, ColumnDef[] Columns)> Relations(Ctx c)
    {
        foreach (var t in Tables(c)) yield return (TableId(t), t, [.. t.Shown]);
        foreach (var v in c.Root.Catalog.Views) yield return (IdOf('r', v.Schema, v.Name), null, [.. Information.ColumnsOf(c, v).Select((x, i) => new ColumnDef(v.Columns?[i] ?? x.Name, x.Type))]);
    }

    private static IEnumerable<TableDef> Tables(Ctx c) => c.Root.Temporary == null ? c.Root.Catalog.Tables : c.Root.Temporary.Catalog.Tables.Concat(c.Root.Catalog.Tables);
    private static IEnumerable<Thing> All(Root root) => Of(root.Catalog).All;
    private static IEnumerable<Thing> All(Ctx c) => c.Root.Temporary == null ? Of(c.Root.Catalog).All : Of(c.Root.Temporary.Catalog).All.Where(t => t.Table != null || t.Kind == 'r').Concat(Of(c.Root.Catalog).All);

    private static readonly Information[] Views =
    [
        View("pg_namespace", "oid# nspname nspowner#", c => All(c).Where(t => t.Kind == 'n').Select(t => new[] { N(t.Id), S(t.Name), Me })),
        View("pg_class", "oid# relname relnamespace# reltype# relowner# relam# reltablespace# relpages& reltuples% relhasindex? relisshared? relpersistence relkind relnatts& relchecks& relhasrules? relhastriggers? relrowsecurity? relforcerowsecurity? relispopulated? relreplident relispartition? reloptions* relpartbound", c =>
            All(c).Where(t => t.Kind is 'r' or 'v' or 'm' or 'S' or 'i').Select(t =>
            {
                var d = t.Def as TableDef;
                return new[]
                {
                    N(t.Id), S(t.Name), N(SchemaId(t.Schema)), Zero, Me, N(t.Kind == 'i' ? 403 : t.Kind is 'r' or 'm' ? 2 : 0), Zero, Zero, SqlValue.Dbl(d != null ? c.Root.Table(d.Id).Rows.Count : 0), B(d?.Indexes.Length > 0), No, S((d ?? t.Table)?.Id < 0 ? "t" : "p"), S(t.Kind.ToString()),
                    N(d != null ? d.Shown.Count() : t.Def is IndexDef i ? i.Columns.Length + i.Include.Length : t.Def is ViewDef v ? v.Columns?.Length ?? 0 : t.Kind == 'S' ? 3 : 0), N(d?.Checks.Length ?? 0), B(t.Kind == 'v'), B(d?.Triggers.Length > 0 || d?.Foreign.Length > 0), No, No, Yes, S(t.Kind is 'r' or 'm' ? "d" : "n"), No, None, None
                };
            })),
        View("pg_attribute", "attrelid# attname atttypid# attstattarget& attlen& attnum& attndims& atttypmod& attnotnull? atthasdef? atthasmissing? attidentity attgenerated attisdropped? attislocal? attinhcount& attcollation# attstorage", c =>
            Relations(c).SelectMany(r => r.Columns.Select((x, i) => Attribute(r.Id, x, i, r.Table != null)))
                .Concat(Tables(c).SelectMany(t => t.Indexes.SelectMany(i => i.Columns.Concat(i.Include).Select((n, k) => Attribute(IdOf('r', t.Schema, i.Name), t.Columns[n].Hidden ? t.Columns[n] with { Name = "expr" } : t.Columns[n], k, false)))))),
        View("pg_attrdef", "oid# adrelid# adnum& adbin", c => Relations(c).SelectMany(r => r.Columns.Select((x, i) => (x, i)).Where(p => (p.x.Default ?? p.x.Generated) != null).Select(p => new[] { N(r.Id + p.i + 1), N(r.Id), N(p.i + 1), S(p.x.Default ?? p.x.Generated) }))),
        View("pg_type", "oid# typname typnamespace# typowner# typlen& typbyval? typtype typcategory typispreferred? typisdefined? typdelim typrelid# typelem# typarray# typnotnull? typbasetype# typtypmod& typndims& typcollation# typdefault", c =>
            Types.Select(t => Type(t.Id, t.Short, 11, t.Size, t.Category == 'P' ? "p" : "b", t.Category, 0, t.Array))
                .Concat(Types.Where(t => t.Array > 0).Select(t => Type(t.Array, "_" + t.Short, 11, -1, "b", 'A', t.Id, 0)))
                .Concat(c.Root.Catalog.Enums.SelectMany(e => new[] { Type(IdOf('t', e.Schema, e.Name), e.Name, SchemaId(e.Schema), 4, "e", 'E', 0, IdOf('t', e.Schema, e.Name) + 1), Type(IdOf('t', e.Schema, e.Name) + 1, "_" + e.Name, SchemaId(e.Schema), -1, "b", 'A', IdOf('t', e.Schema, e.Name), 0) }))
                // The rows of tables and views
                .Concat(All(c).Where(t => t.Kind == 't' && t.Def is TableDef or ViewDef).Select(t => { var type = Type(t.Id, t.Name, SchemaId(t.Schema), -1, "c", 'C', 0, 0); type[11] = N(IdOf('r', t.Schema, t.Name)); return type; }))
                .Concat(c.Root.Catalog.Domains.Select(d => Type(IdOf('t', d.Schema, d.Name) + 1, "_" + d.Name, SchemaId(d.Schema), -1, "b", 'A', IdOf('t', d.Schema, d.Name), 0)))
                .Concat(c.Root.Catalog.Domains.Select(d => Type(IdOf('t', d.Schema, d.Name), d.Name, SchemaId(d.Schema), Array.Find(Types, t => t.Id == IdOf(d.Type)).Size, "d", Array.Find(Types, t => t.Id == IdOf(d.Type)).Category, 0, 0, d)))),
        View("pg_enum", "oid# enumtypid# enumsortorder% enumlabel", c => c.Root.Catalog.Enums.SelectMany(e => e.Values.Select((v, i) => new[] { N(IdOf('e', e.Schema, $"{e.Name}.{v.Label}")), N(IdOf('t', e.Schema, e.Name)), SqlValue.Dbl(i + 1), S(v.Label) }))),
        View("pg_index", "indexrelid# indrelid# indnatts& indnkeyatts& indisunique? indnullsnotdistinct? indisprimary? indisexclusion? indimmediate? indisclustered? indisvalid? indcheckxmin? indisready? indislive? indisreplident? indkey~ indexprs indpred", c =>
            Tables(c).SelectMany(t => t.Indexes.Select(i => new[]
            {
                N(IdOf('r', t.Schema, i.Name)), N(TableId(t)), N(i.Columns.Length + i.Include.Length), N(i.Columns.Length), B(i.Unique), B(i.Unique && !i.NullsDistinct && !i.Primary), B(i.Primary), No, B(!i.Deferrable), No, Yes, No, Yes, Yes, No, Numbered(t, i.Columns.Concat(i.Include)),
                S(i.Columns.Any(n => t.Columns[n].Hidden) ? string.Join(", ", i.Columns.Where(n => t.Columns[n].Hidden).Select(n => t.Columns[n].Generated)) : null), S(i.Filter)
            }))),
        View("pg_constraint", "oid# conname connamespace# contype condeferrable? condeferred? conenforced? convalidated? conrelid# contypid# conindid# conparentid# confrelid# confupdtype confdeltype confmatchtype conislocal? coninhcount& connoinherit? conkey~ confkey~ conbin", c =>
            All(c).Where(t => t.Kind == 'c').Select(k =>
            {
                var t = k.Table!;
                var (i, f) = (k.Def as IndexDef, k.Def as ForeignDef);
                var target = f == null ? null : c.Root.Catalog.Table(f.Target);
                var keys = i?.Columns ?? f?.Columns ?? (k.Def is ColumnDef x ? [t.Find(x.Name)] : [.. t.Columns.Select((x, n) => (x, n)).Where(p => !p.x.Hidden && Lexer.Read(((CheckDef)k.Def).Sql, Dialect.PostgreSql).Exists(w => w.Kind == TokenKind.Quoted ? w.Text == p.x.Name : w.Kind == TokenKind.Word && w.Text.ToLowerInvariant() == p.x.Name)).Select(p => p.n)]);
                return new[]
                {
                    N(k.Id), S(k.Name), N(SchemaId(t.Schema)), S(k.Def switch { IndexDef { Primary: true } => "p", IndexDef => "u", ForeignDef => "f", ColumnDef => "n", _ => "c" }), B(i?.Deferrable ?? f?.Deferrable ?? false), B(i?.Deferred ?? f?.Deferred ?? false), Yes, Yes, N(TableId(t)), Zero,
                    N(i != null ? IdOf('r', t.Schema, k.Name) : target?.Indexes.FirstOrDefault(o => o.IsKey && o.Columns.Length == f!.TargetColumns.Length && o.Columns.All(f.TargetColumns.Contains)) is { } key ? IdOf('r', target.Schema, key.Name) : 0), Zero, N(target == null ? 0 : TableId(target)),
                    f == null ? S(" ") : Char(f.OnUpdate), f == null ? S(" ") : Char(f.OnDelete), S(f == null ? " " : "s"), Yes, Zero, B(k.Def is not (CheckDef or ColumnDef)), Numbered(t, keys), f == null ? None : Numbered(target!, f.TargetColumns), S((k.Def as CheckDef)?.Sql)
                };
            })),
        View("pg_sequence", "seqrelid# seqtypid# seqstart# seqincrement# seqmax# seqmin# seqcache# seqcycle?", c => All(c).Where(t => t.Kind == 'S').Select(t => (t, d: Described(t))).Select(p => new[] { N(p.t.Id), N(IdOf(p.d.Type)), N(p.d.Start), N(p.d.Increment), N(p.d.Max), N(p.d.Min), N(1), B(p.d.Cycle) })),
        View("pg_sequences", "schemaname sequencename sequenceowner data_type start_value# min_value# max_value# increment_by# cycle? cache_size# last_value#", c => All(c).Where(t => t.Kind == 'S').Select(t =>
        {
            var d = Described(t);
            var state = t.Def is SequenceDef s ? s.State : c.Root.Table(t.Table!.Id).Identity!;
            return new[] { S(t.Schema), S(t.Name), S("postgres"), S(PostgreSqlText.NameOf(d.Type)), N(d.Start), N(d.Min), N(d.Max), N(d.Increment), B(d.Cycle), N(1), state.Exhausted ? N(state.Next) : state.Next == d.Start ? None : N(state.Next - d.Increment) };
        })),
        View("pg_tables", "schemaname tablename tableowner tablespace hasindexes? hasrules? hastriggers? rowsecurity?", c => Tables(c).Where(t => t.Materialized == null).Select(t => new[] { S(t.Schema), S(t.Name), S("postgres"), None, B(t.Indexes.Length > 0), No, B(t.Triggers.Length > 0 || t.Foreign.Length > 0 || c.Root.Catalog.ReferencesTo(t.Id).Count > 0), No })),
        View("pg_views", "schemaname viewname viewowner definition", c => c.Root.Catalog.Views.Select(v => new[] { S(v.Schema), S(v.Name), S("postgres"), S(Definition(v.Sql)) })),
        View("pg_matviews", "schemaname matviewname matviewowner tablespace hasindexes? ispopulated? definition", c => c.Root.Catalog.Tables.Where(t => t.Materialized != null).Select(t => new[] { S(t.Schema), S(t.Name), S("postgres"), None, B(t.Indexes.Length > 0), Yes, S(Definition(t.Materialized!)) })),
        View("pg_indexes", "schemaname tablename indexname tablespace indexdef", c => Tables(c).SelectMany(t => t.Indexes.Select(i => new[] { S(t.Schema), S(t.Name), S(i.Name), None, IndexText(c, IdOf('r', t.Schema, i.Name)) }))),
        TriggerRows(), Procedures(),
        View("pg_extension", "oid# extname extowner# extnamespace# extrelocatable? extversion", _ => [[N(13500), S("plpgsql"), Me, N(11), No, S("1.0")]]),
        View("pg_database", "oid# datname datdba# encoding& datistemplate? datallowconn? datcollate datctype", c => [[N(5), S(c.Session.Database.Name), Me, N(6), No, Yes, S("en_US.utf8"), S("en_US.utf8")]]),
        View("pg_roles", "oid# rolname rolsuper? rolinherit? rolcreaterole? rolcreatedb? rolcanlogin? rolreplication?", _ => [[Me, S("postgres"), Yes, Yes, Yes, Yes, Yes, Yes]]),
        View("pg_user", "usename usesysid# usecreatedb? usesuper?", _ => [[S("postgres"), Me, Yes, Yes]]),
        View("pg_am", "oid# amname amtype", _ => new[] { (2, "heap", "t"), (403, "btree", "i"), (405, "hash", "i"), (783, "gist", "i"), (2742, "gin", "i"), (3580, "brin", "i") }.Select(a => new[] { N(a.Item1), S(a.Item2), S(a.Item3) })),
        View("pg_language", "oid# lanname lanispl?", _ => [[N(14), S("sql"), No], [N(13499), S("plpgsql"), Yes]]),
        View("pg_stat_activity", "datid# datname pid& usename application_name state query", c => [[N(5), S(c.Session.Database.Name), N(Environment.ProcessId), S("postgres"), S(c.Session.Setting("application_name")), S("active"), None]]),
        View("pg_stat_user_tables", "relid# schemaname relname n_live_tup#", c => c.Root.Catalog.Tables.Select(t => new[] { N(TableId(t)), S(t.Schema), S(t.Name), N(c.Root.Table(t.Id).Rows.Count) })),
        View("pg_settings", "name setting unit category short_desc context vartype source", c => c.Session.Settings.Select(s => new[] { S(s), S(c.Session.Setting(s)), None, None, None, S("user"), S("string"), S("default") })),
        Empty("pg_description", "objoid# classoid# objsubid& description"), Empty("pg_shdescription", "objoid# classoid# description"), Empty("pg_inherits", "inhrelid# inhparent# inhseqno&"), Empty("pg_depend", "classid# objid# objsubid& refclassid# refobjid# refobjsubid& deptype"),
        Empty("pg_locks", "locktype database# relation# pid& mode granted?"), Empty("pg_collation", "oid# collname collnamespace# collprovider collisdeterministic? collcollate collctype"), Empty("pg_tablespace", "oid# spcname"), Empty("pg_partitioned_table", "partrelid# partstrat"), Empty("pg_policy", "oid# polname polrelid#"),
        Empty("pg_rewrite", "oid# rulename ev_class#"), Empty("pg_range", "rngtypid# rngsubtype#"), Empty("pg_publication", "oid# pubname")
    ];

    private static (SqlType Type, long Start, long Increment, long Min, long Max, bool Cycle) Described(Thing t) => t.Def is SequenceDef s ? (s.Type, s.Start, s.Increment, s.Min, s.Max, s.Cycle)
        : (ColumnDef)t.Def is { Identity: { } i } x ? (x.Type, i.Start, i.Increment, i.Min, i.Max, i.Cycle) : throw Err.Internal(t.Name);

    private static SqlValue[] Attribute(long relation, ColumnDef x, int i, bool table)
    {
        var id = x.Domain is { } d ? IdOf('t', d[..d.IndexOf('.')], d[(d.IndexOf('.') + 1)..]) : IdOf(x.Type);
        return
        [
            N(relation), S(x.Name), N(id), None, N(x.Type.Element != null ? -1 : x.Type.Enum != null ? 4 : Array.Find(Types, t => t.Id == IdOf(x.Type)).Size), N(i + 1), N(x.Type.Element != null ? 1 : 0), N(x.Domain != null ? -1 : Modifier(x.Type)), B(table && !x.Nullable), B(table && (x.Default ?? x.Generated) != null), No,
            S(table && x.Identity is { } n ? n.Always ? "a" : "d" : ""), S(table && x.Generated != null ? "s" : ""), No, Yes, Zero, N(x.Type.IsString && x.Type.Variant != Variant.Inet ? 100 : 0), S("p")
        ];
    }

    private static SqlValue[] Type(long id, string name, long schema, int size, string kind, char category, long element, long array, DomainDef? d = null) =>
        [N(id), S(name), N(schema), Me, N(size), B(size is 1 or 2 or 4 or 8), S(kind), S(category.ToString()), B(id is 16 or 25 or 701 or 1184 or 1186), Yes, S(","), Zero, N(element), N(array), B(d?.NotNull == true), N(d == null ? 0 : IdOf(d.Type)), N(d == null ? -1 : Modifier(d.Type)), Zero, Zero, S(d?.Default)];

    public static Information? Find(string schema, string name) => schema == "pg_catalog" ? Array.Find(Views, v => v.Name == name) : null;

    // ---- INFORMATION_SCHEMA

    private static Information[]? _information;
    /// <summary>The views of ISO SQL in lower case, with PostgreSQL's names for types and columns of its own.</summary>
    public static Information? InInformation(string name) => Array.Find(_information ??= [Tables(), Columns(), Constraints(), Usage(), Routines(), Parameters(), TriggersInformation(), .. Information.Lower(["TABLES", "COLUMNS", "TABLE_CONSTRAINTS"])], v => v.Name == name);

    private static SqlValue YesNo(bool b) => S(b ? "YES" : "NO");

    private static Information Tables() => View("tables", "table_catalog table_schema table_name table_type self_referencing_column_name reference_generation user_defined_type_catalog user_defined_type_schema user_defined_type_name is_insertable_into is_typed commit_action", c =>
        Tables(c).Where(t => t.Materialized == null).Select(t => (t.Schema, t.Name, Type: t.Id < 0 ? "LOCAL TEMPORARY" : "BASE TABLE", Into: true)).Concat(c.Root.Catalog.Views.Select(v => (v.Schema, v.Name, Type: "VIEW", Into: Binder.Takes(c.Root, v))))
            .Concat(Views.Select(v => (Schema: "pg_catalog", v.Name, Type: "VIEW", Into: false))).Concat(_information!.Select(v => (Schema: "information_schema", v.Name, Type: "VIEW", Into: false)))
            .Select(t => new[] { S(c.Session.Database.Name), S(t.Schema), S(t.Name), S(t.Type), None, None, None, None, None, YesNo(t.Into), S("NO"), None }));

    private static Information Columns() => View("columns", "table_catalog table_schema table_name column_name ordinal_position& column_default is_nullable data_type character_maximum_length& character_octet_length& numeric_precision& numeric_precision_radix& numeric_scale& datetime_precision& interval_type " +
        "interval_precision& character_set_name collation_name domain_catalog domain_schema domain_name udt_catalog udt_schema udt_name maximum_cardinality& dtd_identifier is_self_referencing is_identity identity_generation identity_start identity_increment identity_maximum identity_minimum identity_cycle " +
        "is_generated generation_expression is_updatable column_type", c => Tables(c).Where(t => t.Materialized == null).Select(t => (t.Schema, t.Name, Columns: t.Shown.ToArray(), Table: true))
            .Concat(c.Root.Catalog.Views.Select(v => (v.Schema, v.Name, Columns: Information.ColumnsOf(c, v).Select((x, i) => new ColumnDef(v.Columns?[i] ?? x.Name, x.Type)).ToArray(), Table: false)))
            .SelectMany(t => t.Columns.Select((x, i) => Column(c, t.Schema, t.Name, x, i, t.Table))));

    private static SqlValue[] Column(Ctx c, string schema, string table, ColumnDef x, int i, bool isTable)
    {
        var (t, db) = (x.Type, S(c.Session.Database.Name));
        long? digits = t.Code switch { SqlTypeCode.SmallInt => 16, SqlTypeCode.Integer => 32, SqlTypeCode.BigInt => 64, SqlTypeCode.Real => 24, SqlTypeCode.Double => 53, SqlTypeCode.Numeric when t.Length >= 0 && t.Variant == Variant.None => t.Length, _ => null };
        var own = t.Element != null ? "ARRAY" : t.Enum != null ? "USER-DEFINED" : PostgreSqlText.NameOf(t with { Length = -1, Scale = t.IsDateTime ? 6 : t.Scale });
        var text = t.IsString && t.Variant != Variant.Inet;
        var cut = x.Domain?.IndexOf('.') ?? 0;
        return
        [
            db, S(schema), S(table), S(x.Name), N(i + 1), S(x.Default), YesNo(x.Nullable), S(own), N(text && t.Length >= 0 ? t.Length : null), N(text ? t.Length >= 0 ? t.Length * 4L : 1073741824 : null), N(digits), N(t.IsInteger || t.IsFloat ? 2 : t.IsDecimal && t.Variant == Variant.None ? 10 : null),
            N(t.IsInteger ? 0 : digits != null && t.IsDecimal ? t.Scale : null), N(t.Code == SqlTypeCode.Date ? 0 : t.IsDateTime || t.Code == SqlTypeCode.Interval ? t.Scale : null), None, None, None, None,
            x.Domain == null ? None : db, S(x.Domain?[..cut]), S(x.Domain?[(cut + 1)..]), db, S((t.Element ?? t).Enum?.Schema ?? "pg_catalog"), S(t.Element is { Enum: { } e } ? "_" + e.Name : t.Enum?.Name ?? PostgreSqlText.ShortName(t)), None, S((i + 1).ToString()), S("NO"),
            YesNo(x.Identity != null), S(x.Identity == null ? null : x.Identity.Always ? "ALWAYS" : "BY DEFAULT"), S(x.Identity?.Start.ToString()), S(x.Identity?.Increment.ToString()), S(x.Identity?.Max.ToString()), S(x.Identity?.Min.ToString()), YesNo(x.Identity?.Cycle == true),
            S(x.Generated == null ? "NEVER" : "ALWAYS"), S(x.Generated), YesNo(isTable), S(t.Enum != null ? PostgreSqlText.NameOf(t) : t.Element != null || t.Code == SqlTypeCode.Interval ? PostgreSqlText.NameOf(t) : t.ToString())
        ];
    }

    private static Information Constraints() => View("table_constraints", "constraint_catalog constraint_schema constraint_name table_catalog table_schema table_name constraint_type is_deferrable initially_deferred enforced nulls_distinct", c => Of(c.Root.Catalog).Constraints.Select(k =>
    {
        var (i, f, db) = (k.Def as IndexDef, k.Def as ForeignDef, S(c.Session.Database.Name));
        return new[] { db, S(k.Schema), S(k.Name), db, S(k.Schema), S(k.Table!.Name), S(i != null ? i.Primary ? "PRIMARY KEY" : "UNIQUE" : f != null ? "FOREIGN KEY" : "CHECK"), YesNo(i?.Deferrable ?? f?.Deferrable ?? false), YesNo(i?.Deferred ?? f?.Deferred ?? false), S("YES"), i is { Primary: false } ? YesNo(i.NullsDistinct) : None };
    }));

    // The columns that constraints use, on the side that is referred to
    private static Information Usage() => View("constraint_column_usage", "table_catalog table_schema table_name column_name constraint_catalog constraint_schema constraint_name", c => Of(c.Root.Catalog).Constraints.SelectMany(k =>
    {
        var db = S(c.Session.Database.Name);
        var (t, columns) = k.Def switch
        {
            ForeignDef f => (c.Root.Catalog.Table(f.Target), f.TargetColumns), IndexDef i => (k.Table!, i.Columns), ColumnDef x => (k.Table!, [k.Table!.Find(x.Name)]),
            _ => (k.Table!, k.Table!.Columns.Select((x, n) => (x, n)).Where(p => !p.x.Hidden && Lexer.Read(((CheckDef)k.Def).Sql, Dialect.PostgreSql).Exists(w => w.Kind is TokenKind.Word or TokenKind.Quoted && w.Text.ToLowerInvariant() == p.x.Name)).Select(p => p.n).ToArray())
        };
        return columns.Select(n => new[] { db, S(t.Schema), S(t.Name), S(t.Columns[n].Name), db, S(k.Schema), S(k.Name) });
    }));
}
