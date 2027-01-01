using System.Runtime.CompilerServices;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The tables of Firebird that describe the database: RDB$, MON$ and SEC$.</summary>
internal static partial class FirebirdCatalog
{
    private const string Owner = "SYSDBA";
    // What a compiled form would be, which is only ever compared with NULL
    private static readonly byte[] Compiled = [5, 76];

    private sealed record Domain(string Name, SqlType Type, int Code, int Length, int? Characters, int? SubType, int? Set, bool NotNull);
    private sealed record Relation(string Name, int Id, int Kind, (string Name, Domain Domain, bool NotNull)[] Columns);

    private static readonly Dictionary<string, Domain> Domains = Words(SystemDomains).Select(w =>
    {
        var (name, x) = (w[..w.IndexOf(':')], w[(w.IndexOf(':') + 1)..].Split(','));
        int? N(int i) => x[i].Length == 0 ? null : int.Parse(x[i]);
        var (code, length, set) = (N(0)!.Value, N(1)!.Value, N(4));
        var type = code switch
        {
            7 => SqlType.SmallInt, 8 => SqlType.Integer, 16 => SqlType.BigInt, 23 => SqlType.Boolean, 27 => SqlType.Double, 29 => FirebirdText.TimestampTz, 35 => FirebirdText.Timestamp,
            14 => new SqlType(set == 1 ? SqlTypeCode.Binary : SqlTypeCode.Char, N(2) ?? length), 37 => new SqlType(SqlTypeCode.VarChar, N(2) ?? length), _ => N(3) == 1 ? SqlType.Clob : SqlType.Blob
        };
        return new Domain(name, type, code, length, N(2), N(3), set, N(5) == 1);
    }).ToDictionary(d => d.Name);

    private static readonly List<Relation> System = [.. SystemTables.Split('=', StringSplitOptions.RemoveEmptyEntries).Select(t =>
    {
        var w = Words(t);
        return new Relation(w[0], int.Parse(w[1]), int.Parse(w[2]), [.. w[3..].Select(c => c.TrimEnd('!').Split(':') is var p ? (p[0], Domains[p[1]], c.EndsWith('!')) : default)]);
    })];

    private static readonly Dictionary<string, Information> All = System.ToDictionary(r => r.Name, r =>
        new Information(r.Name, [.. r.Columns.Select(c => new Col(c.Name, c.Domain.Type))], c => Rows(r, c)));

    private static readonly List<(int Set, int Id, string Name, int Attributes, string? Base)> Known = [.. Words(Collations).Select(w => w.Split(',')).Select(x => (int.Parse(x[0]), int.Parse(x[1]), x[2], int.Parse(x[3]), x[4].Length == 0 ? null : x[4]))];
    private static readonly List<(int Id, string Name, int Bytes)> CharacterSets = [.. Words(Sets).Select(w => w.Split(',')).Select(x => (int.Parse(x[0]), x[1], int.Parse(x[2])))];

    private static string[] Words(string s) => s.Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);

    public static Information? Find(string schema, string name) => All.GetValueOrDefault(name);

    /// <summary>What a collation that comes with Firebird is like; null if there is none of this name.</summary>
    public static Variant? VariantOf(string collation)
    {
        var at = Known.FindIndex(k => k.Name == collation);
        if (at < 0) return null;
        return Known[at] switch { { Attributes: 7 } => Variant.UnicodeNoAccent, { Attributes: 3 } => Variant.UnicodeNoCase, { Id: 0 } or { Name: "UCS_BASIC" } => Variant.None, _ => Variant.Unicode };
    }

    // ---- Rows

    private static readonly ConditionalWeakTable<Catalog, Dictionary<string, List<SqlValue[]>>> Made = [];

    private static IEnumerable<SqlValue[]> Rows(Relation r, Ctx c)
    {
        var catalog = c.Root.Catalog;
        if (r.Name[0] != 'R') return Monitored(r.Name, c).Select(x => Row(r, x));
        // The same version of the database gives the same rows
        var made = Made.GetValue(catalog, _ => []);
        lock (made)
        {
            if (!made.TryGetValue(r.Name, out var rows)) made[r.Name] = rows = [.. (r.Name switch
            {
                "RDB$DATABASE" => [[("RDB$RELATION_ID", 128), ("RDB$CHARACTER_SET_NAME", "UTF8"), ("RDB$DESCRIPTION", Comment(catalog, "DATABASE", ""))]],
                "RDB$CHARACTER_SETS" => OfSets(catalog), "RDB$COLLATIONS" => OfCollations(catalog), "RDB$TYPES" => OfTypes(),
                "RDB$ROLES" => [[("RDB$ROLE_NAME", "RDB$ADMIN"), ("RDB$OWNER_NAME", Owner), ("RDB$SYSTEM_FLAG", 1), ("RDB$SYSTEM_PRIVILEGES", new byte[] { 255, 255, 255, 255, 255, 255, 255, 255 })]],
                _ => new Model(c.Root).Rows(r.Name)
            }).Select(x => Row(r, x))];
            return rows;
        }
    }

    private static SqlValue[] Row(Relation r, (string Column, object? Value)[] values)
    {
        var row = new SqlValue[r.Columns.Length];
        foreach (var (column, value) in values)
        {
            var at = Array.FindIndex(r.Columns, c => c.Name == column);
            if (at < 0) throw Err.Internal(column);
            var type = r.Columns[at].Domain.Type;
            row[at] = value switch
            {
                null => SqlValue.Null, bool b => SqlValue.Bool(b), int n => SqlValue.Int(n), long n => SqlValue.Int(n), byte[] b => SqlValue.Bytes(b), SqlValue v => v,
                string s => SqlValue.Str(type.Code == SqlTypeCode.Char ? s.PadRight(type.Length) : s).Marked(SqlValue.Padded), _ => throw Err.Internal(column)
            };
        }
        return row;
    }

    private static string? Comment(Catalog c, string kind, string name) => c.Duck('C', c.Dialect.DefaultSchema, $"{kind}:{name}")?.Sql;

    private static IEnumerable<(string, object?)[]> OfSets(Catalog c) => CharacterSets.Select(s => new (string, object?)[]
    {
        ("RDB$CHARACTER_SET_NAME", s.Name), ("RDB$DEFAULT_COLLATE_NAME", s.Name), ("RDB$CHARACTER_SET_ID", s.Id), ("RDB$SYSTEM_FLAG", 1), ("RDB$BYTES_PER_CHARACTER", s.Bytes), ("RDB$OWNER_NAME", Owner),
        ("RDB$DESCRIPTION", Comment(c, "CHARACTER", s.Name))
    });

    private static IEnumerable<(string, object?)[]> OfCollations(Catalog c) => Known.Select(k => (k.Set, k.Id, k.Name, k.Attributes, k.Base, 1)).Concat(Own(c)).Select(k => new (string, object?)[]
    {
        ("RDB$COLLATION_NAME", k.Item3), ("RDB$COLLATION_ID", k.Item2), ("RDB$CHARACTER_SET_ID", k.Item1), ("RDB$COLLATION_ATTRIBUTES", k.Item4), ("RDB$SYSTEM_FLAG", k.Item6), ("RDB$BASE_COLLATION_NAME", k.Item5),
        ("RDB$OWNER_NAME", Owner), ("RDB$DESCRIPTION", Comment(c, "COLLATION", k.Item3))
    });

    // Those made with CREATE COLLATION count down from 126
    private static IEnumerable<(int Set, int Id, string Name, int Attributes, string? Base, int System)> Own(Catalog c) => c.Ducks('L').Select((d, i) =>
        (4, 126 - i, d.Name, Enum.Parse<Variant>(d.Sql) switch { Variant.UnicodeNoAccent => 7, Variant.UnicodeNoCase => 3, _ => 1 }, (string?)"UNICODE", 0));

    private static IEnumerable<(string, object?)[]> OfTypes()
    {
        foreach (var line in Types.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var at = line.IndexOf(": ", StringComparison.Ordinal);
            foreach (var one in line[(at + 2)..].Split("; "))
                yield return [("RDB$FIELD_NAME", line[..at]), ("RDB$TYPE", int.Parse(one.AsSpan(0, one.IndexOf(' ')))), ("RDB$TYPE_NAME", one[(one.IndexOf(' ') + 1)..]), ("RDB$SYSTEM_FLAG", 1)];
        }
    }

    // What is going on: one session looks at its own database
    private static IEnumerable<(string, object?)[]> Monitored(string table, Ctx c)
    {
        var now = SqlValue.TimestampTz(c.Now.UtcTicks, 0);
        var transaction = c.Now.UtcTicks / TimeSpan.TicksPerMillisecond % 1_000_000_000;
        switch (table)
        {
            case "MON$DATABASE":
                yield return
                [
                    ("MON$DATABASE_NAME", "DNPDB"), ("MON$PAGE_SIZE", 8192), ("MON$ODS_MAJOR", 13), ("MON$ODS_MINOR", 1), ("MON$OLDEST_TRANSACTION", transaction), ("MON$OLDEST_ACTIVE", transaction),
                    ("MON$OLDEST_SNAPSHOT", transaction), ("MON$NEXT_TRANSACTION", transaction + 1), ("MON$PAGE_BUFFERS", 2048), ("MON$SQL_DIALECT", 3), ("MON$SHUTDOWN_MODE", 0), ("MON$SWEEP_INTERVAL", 20000),
                    ("MON$READ_ONLY", 0), ("MON$FORCED_WRITES", 1), ("MON$RESERVE_SPACE", 1), ("MON$CREATION_DATE", now), ("MON$PAGES", 0), ("MON$STAT_ID", 1), ("MON$BACKUP_STATE", 0), ("MON$OWNER", Owner),
                    ("MON$SEC_DATABASE", "Default"), ("MON$CRYPT_STATE", 0), ("MON$REPLICA_MODE", 0)
                ];
                break;
            case "MON$ATTACHMENTS":
                yield return
                [
                    ("MON$ATTACHMENT_ID", 1), ("MON$SERVER_PID", Environment.ProcessId), ("MON$STATE", 1), ("MON$ATTACHMENT_NAME", "DNPDB"), ("MON$USER", Owner), ("MON$ROLE", "NONE"), ("MON$CHARACTER_SET_ID", 4),
                    ("MON$TIMESTAMP", now), ("MON$GARBAGE_COLLECTION", 1), ("MON$STAT_ID", 2), ("MON$SYSTEM_FLAG", 0), ("MON$IDLE_TIMEOUT", 0), ("MON$STATEMENT_TIMEOUT", 0), ("MON$WIRE_COMPRESSED", false),
                    ("MON$WIRE_ENCRYPTED", false), ("MON$SESSION_TIMEZONE", FirebirdText.NameOf(c.Zone)), ("MON$PARALLEL_WORKERS", 1)
                ];
                break;
            case "MON$TRANSACTIONS":
                yield return
                [
                    ("MON$TRANSACTION_ID", transaction), ("MON$ATTACHMENT_ID", 1), ("MON$STATE", 1), ("MON$TIMESTAMP", now), ("MON$TOP_TRANSACTION", transaction), ("MON$OLDEST_TRANSACTION", transaction),
                    ("MON$OLDEST_ACTIVE", transaction), ("MON$ISOLATION_MODE", 1), ("MON$LOCK_TIMEOUT", -1), ("MON$READ_ONLY", 0), ("MON$AUTO_COMMIT", 0), ("MON$AUTO_UNDO", 1), ("MON$STAT_ID", 3)
                ];
                break;
            case "SEC$USERS":
                yield return [("SEC$USER_NAME", Owner), ("SEC$ACTIVE", true), ("SEC$ADMIN", true), ("SEC$PLUGIN", "Srp")];
                break;
        }
    }

    // ---- What the database has

    /// <summary>The definitions under the names and numbers that Firebird gives them.</summary>
    private sealed partial class Model
    {
        private readonly Root _root;
        private readonly Catalog _c;
        private readonly List<TableDef> _tables;
        private readonly List<(ViewDef Def, int Id, string Source)> _views;
        // The domain of every column that was given none, by table and column
        private readonly Dictionary<(string Relation, string Column), string> _sources = [];
        private readonly List<(string, object?)[]> _fields = [], _columns = [];
        private readonly Dictionary<(int Table, string Constraint), string> _indexes = [];
        private readonly List<(string Name, TableDef Table, IdentityDef Numbers)> _identities = [];

        public Model(Root root)
        {
            (_root, _c) = (root.With(null), root.Catalog);
            _tables = [.. _c.Tables.Where(t => t.Id >= 0)];
            var notes = _c.Ducks('V').Select((d, i) => (d, i)).ToDictionary(x => x.d.Name);
            _views = [.. _c.Views.Where(v => notes.ContainsKey(v.Name)).OrderBy(v => notes[v.Name].i).Select(v => (v, 128 + _c.NextTableId + notes[v.Name].i, notes[v.Name].d.Sql))];
            Number();
        }

        private string? Said(string kind, string name) => Comment(_c, kind, name);

        private void Number()
        {
            foreach (var d in _c.Domains)
                _fields.Add([.. Described(d.Type, d.Charset, false), ("RDB$FIELD_NAME", d.Name), ("RDB$NULL_FLAG", d.NotNull ? 1 : null), ("RDB$DEFAULT_SOURCE", d.Default == null ? null : "DEFAULT " + d.Default),
                    ("RDB$DEFAULT_VALUE", d.Default == null ? null : Compiled), ("RDB$VALIDATION_SOURCE", d.Checks is [var k, ..] ? $"CHECK ({k.Sql})" : null), ("RDB$VALIDATION_BLR", d.Checks.Length > 0 ? Compiled : null),
                    ("RDB$DESCRIPTION", Said("DOMAIN", d.Name))]);
            var last = 0;
            foreach (var t in _tables)
            {
                var at = 0;
                foreach (var x in t.Shown)
                {
                    var source = x.Domain is { } domain ? domain[(domain.IndexOf('.') + 1)..] : $"RDB${++last}";
                    _sources[(t.Name, x.Name)] = source;
                    if (x.Domain == null)
                        _fields.Add([.. Described(x.Type, x.Collation, x.Generated != null), ("RDB$FIELD_NAME", source), ("RDB$COMPUTED_SOURCE", x.Generated == null ? null : $"({x.Generated})"),
                            ("RDB$COMPUTED_BLR", x.Generated == null ? null : Compiled)]);
                    if (x.Identity is { } numbers) _identities.Add(($"RDB${_identities.Count + 1}", t, numbers));
                    var key = t.PrimaryKey?.Columns.Contains(t.Find(x.Name)) == true;
                    _columns.Add([("RDB$FIELD_NAME", x.Name), ("RDB$RELATION_NAME", t.Name), ("RDB$FIELD_SOURCE", source), ("RDB$FIELD_POSITION", at), ("RDB$FIELD_ID", at++), ("RDB$UPDATE_FLAG", x.Generated == null ? 1 : 0),
                        ("RDB$SYSTEM_FLAG", 0), ("RDB$NULL_FLAG", !x.Nullable || key ? 1 : null), ("RDB$DEFAULT_SOURCE", x.Default == null ? null : "DEFAULT " + x.Default), ("RDB$DEFAULT_VALUE", x.Default == null ? null : Compiled),
                        ("RDB$COLLATION_ID", CollationOf(x.Type, x.Collation) is > 0 and var n ? n : null), ("RDB$GENERATOR_NAME", x.Identity == null ? null : _identities[^1].Name),
                        ("RDB$IDENTITY_TYPE", x.Identity == null ? null : x.Identity.Always ? 0 : 1), ("RDB$DESCRIPTION", Said("COLUMN", $"{t.Name}.{x.Name}"))]);
                }
            }
            NumberPrograms(ref last);
            foreach (var (v, _, _) in _views)
            {
                Col[] cols;
                try { cols = new Binder(_root, v.Schema, [], false).Query(v.Query(_c.Dialect), null, null).Cols; }
                catch (DnpDbException) { continue; }
                var named = Relations(v);
                for (var i = 0; i < cols.Length; i++)
                {
                    var name = v.Columns![i];
                    var from = cols[i].Origin is { } o && _sources.TryGetValue((o.Table, o.Column), out var found) ? (o.Table, o.Column, Source: found) : default;
                    var source = from.Source ?? $"RDB${++last}";
                    _sources[(v.Name, name)] = source;
                    if (from.Source == null) _fields.Add([.. Described(cols[i].Type, null, true), ("RDB$FIELD_NAME", source), ("RDB$COMPUTED_BLR", Compiled)]);
                    var context = from.Source == null ? -1 : named.FindIndex(n => n.Name == from.Table);
                    _columns.Add([("RDB$FIELD_NAME", name), ("RDB$RELATION_NAME", v.Name), ("RDB$FIELD_SOURCE", source), ("RDB$FIELD_POSITION", i), ("RDB$FIELD_ID", i), ("RDB$UPDATE_FLAG", from.Source == null ? 0 : 1),
                        ("RDB$SYSTEM_FLAG", 0), ("RDB$BASE_FIELD", from.Source == null ? null : from.Column), ("RDB$VIEW_CONTEXT", from.Source == null ? null : context + 1), ("RDB$DESCRIPTION", Said("COLUMN", $"{v.Name}.{name}"))]);
                }
            }
            // Keys without a name of their own are numbered over the whole database
            var unnamed = _tables.SelectMany(t => t.Indexes.Where(i => i.Constraint).Select(i => (t, i.Name, Kind: i.Primary ? "RDB$PRIMARY" : "RDB$", Own: i.Options is [_, { Length: > 0 } own] ? own : null))
                .Concat(t.Foreign.Select(f => (t, f.Name, Kind: "RDB$FOREIGN", Own: (string?)null)))).ToList();
            var n1 = 0;
            foreach (var (t, name, kind, own) in unnamed.OrderBy(x => x.Name.StartsWith("INTEG_", StringComparison.Ordinal) && int.TryParse(x.Name.AsSpan(6), out var n) ? n : 0))
                _indexes[(t.Id, name)] = own ?? (name.StartsWith("INTEG_", StringComparison.Ordinal) ? $"{kind}{++n1}" : name);
        }

        /// <summary>How a type stands in RDB$FIELDS.</summary>
        public static (string, object?)[] Described(SqlType t, string? charset, bool computed)
        {
            var size = FirebirdText.Size(t);
            var (set, _) = SetOf(charset);
            var (code, length, sub, precision) = t.Code switch
            {
                SqlTypeCode.Boolean => (23, 1, (int?)null, (int?)null),
                SqlTypeCode.SmallInt or SqlTypeCode.TinyInt => (7, 2, 0, computed ? 4 : 0),
                SqlTypeCode.Integer => (8, 4, 0, computed ? 9 : 0),
                SqlTypeCode.BigInt => (16, 8, 0, computed ? 18 : 0),
                SqlTypeCode.Numeric when t.Length == 38 && t.Scale == 0 && t.Variant == Variant.Scaled => (26, 16, 0, computed ? 38 : 0),
                SqlTypeCode.Numeric => (size == 3 ? 26 : size == 2 ? 16 : t.Length is > 0 and <= 4 && t.Variant == Variant.None ? 7 : 8, size == 3 ? 16 : size == 2 ? 8 : t.Length is > 0 and <= 4 && t.Variant == Variant.None ? 2 : 4,
                    t.Variant == Variant.Decimal ? 2 : t.Scale == 0 && computed ? 0 : 1, computed ? size == 3 ? 38 : size == 2 ? 18 : t.Length is > 0 and <= 4 && t.Variant == Variant.None ? 4 : 9 : t.Length),
                SqlTypeCode.DecFloat => t.Length == 16 ? (24, 8, null, 16) : (25, 16, null, 34),
                SqlTypeCode.Real => (10, 4, null, null),
                SqlTypeCode.Double => (27, 8, null, null),
                SqlTypeCode.Date => (12, 4, null, null),
                SqlTypeCode.Time => (13, 4, null, null),
                SqlTypeCode.Timestamp => (35, 8, null, null),
                SqlTypeCode.TimestampTz => (29, 12, null, null),
                SqlTypeCode.Char or SqlTypeCode.Null => (14, Math.Max(t.Length, 1) * set.Bytes, 0, null),
                SqlTypeCode.VarChar => (37, t.Length < 0 ? 32765 : t.Length * set.Bytes, 0, null),
                // BINARY says so, and CHAR CHARACTER SET OCTETS does not
                SqlTypeCode.Binary => (14, t.Length, charset == null ? 1 : 0, null),
                SqlTypeCode.VarBinary => (37, t.Length < 0 ? 32765 : t.Length, charset == null ? 1 : 0, null),
                SqlTypeCode.Clob => (261, 8, 1, null),
                _ => (261, 8, 0, null)
            };
            var (blob, binary, text) = (code == 261, t.Code is SqlTypeCode.Binary or SqlTypeCode.VarBinary, t.IsString || t.IsNull);
            return
            [
                ("RDB$FIELD_TYPE", code), ("RDB$FIELD_SUB_TYPE", sub), ("RDB$FIELD_LENGTH", length), ("RDB$FIELD_SCALE", t.Code == SqlTypeCode.Numeric ? -t.Scale : 0), ("RDB$FIELD_PRECISION", precision),
                ("RDB$SEGMENT_LENGTH", blob ? 80 : null), ("RDB$CHARACTER_LENGTH", blob || !text && !binary ? null : binary ? length : length / set.Bytes), ("RDB$CHARACTER_SET_ID", binary ? 1 : text ? set.Id : null),
                ("RDB$COLLATION_ID", binary || text ? CollationOf(t, charset) : null), ("RDB$SYSTEM_FLAG", 0), ("RDB$OWNER_NAME", Owner)
            ];
        }

        private static ((int Id, string Name, int Bytes) Set, string? Collation) SetOf(string? charset)
        {
            var parts = charset?.Split(':') ?? ["UTF8"];
            return (CharacterSets.Find(s => s.Name == parts[0]), parts.Length > 1 ? parts[1] : null);
        }

        public static int CollationOf(SqlType t, string? charset)
        {
            var (set, name) = SetOf(charset);
            if (name != null && Known.Find(k => k.Name == name && k.Set == set.Id) is { Name: not null } known) return known.Id;
            return set.Id != 4 || !t.IsString ? 0 : t.Variant switch { Variant.Unicode => 2, Variant.UnicodeNoCase => 3, Variant.UnicodeNoAccent => 4, _ => 0 };
        }

        // The tables and views that the query of a view names, in their order
        private List<(string Name, string Alias)> Relations(ViewDef v)
        {
            var found = new List<(string, string)>();
            Body(v.Query(_c.Dialect).Body);
            return found;

            void Body(QueryBody b)
            {
                if (b is SetBody s) { Body(s.L); Body(s.R); }
                else if (b is NestedBody n) Body(n.Query.Body);
                else if (b is SelectBody q) foreach (var t in q.From) Table(t);
            }
            void Table(TableRef t)
            {
                if (t is NamedTable n) found.Add((n.Name.Name, n.Alias ?? n.Name.Name));
                else if (t is FunctionTable f) found.Add((f.Name, f.Alias ?? f.Name));
                else if (t is JoinTable j) { Table(j.L); Table(j.R); }
                else if (t is DerivedTable d) Body(d.Query.Body);
            }
        }

        public IEnumerable<(string, object?)[]> Rows(string table) => table switch
        {
            "RDB$FIELDS" => _fields.Concat(Domains.Values.Select(d => new (string, object?)[]
            {
                ("RDB$FIELD_NAME", d.Name), ("RDB$FIELD_TYPE", d.Code), ("RDB$FIELD_LENGTH", d.Length), ("RDB$CHARACTER_LENGTH", d.Characters), ("RDB$FIELD_SUB_TYPE", d.SubType), ("RDB$CHARACTER_SET_ID", d.Set),
                ("RDB$NULL_FLAG", d.NotNull ? 1 : null), ("RDB$FIELD_SCALE", 0), ("RDB$SYSTEM_FLAG", 1), ("RDB$OWNER_NAME", Owner), ("RDB$COLLATION_ID", d.Set == null ? null : 0)
            })),
            "RDB$RELATIONS" => _tables.Select(t => OfRelation(t.Name, 128 + t.Id, t.Shown.Count(), t.OnCommit switch { null => 0, "PRESERVE" => 4, _ => 5 }, null, "TABLE"))
                .Concat(_views.Select(v => OfRelation(v.Def.Name, v.Id, v.Def.Columns!.Length, 1, v.Source, "VIEW")))
                .Concat(System.Select(r => new (string, object?)[] { ("RDB$RELATION_NAME", r.Name), ("RDB$RELATION_ID", r.Id), ("RDB$SYSTEM_FLAG", 1), ("RDB$DBKEY_LENGTH", 8), ("RDB$FORMAT", 0), ("RDB$FIELD_ID", r.Columns.Length), ("RDB$OWNER_NAME", Owner), ("RDB$RELATION_TYPE", r.Kind) })),
            "RDB$RELATION_FIELDS" => _columns.Concat(System.SelectMany(r => r.Columns.Select((c, i) => new (string, object?)[]
            {
                ("RDB$FIELD_NAME", c.Name), ("RDB$RELATION_NAME", r.Name), ("RDB$FIELD_SOURCE", c.Domain.Name), ("RDB$FIELD_POSITION", i), ("RDB$FIELD_ID", i), ("RDB$UPDATE_FLAG", 1), ("RDB$SYSTEM_FLAG", 1),
                ("RDB$NULL_FLAG", c.NotNull ? 1 : null)
            }))),
            "RDB$INDICES" => Indexes().Select(x => x.Row),
            "RDB$INDEX_SEGMENTS" => Indexes().SelectMany(x => x.Columns.Select((c, i) => new (string, object?)[] { ("RDB$INDEX_NAME", x.Name), ("RDB$FIELD_NAME", c), ("RDB$FIELD_POSITION", i), ("RDB$STATISTICS", 0) })),
            "RDB$RELATION_CONSTRAINTS" => Constraints(),
            "RDB$REF_CONSTRAINTS" => _tables.SelectMany(t => t.Foreign.Select(f => new (string, object?)[]
            {
                ("RDB$CONSTRAINT_NAME", f.Name), ("RDB$CONST_NAME_UQ", KeyOf(f).Name), ("RDB$MATCH_OPTION", "FULL"), ("RDB$UPDATE_RULE", RuleOf(f.OnUpdate)), ("RDB$DELETE_RULE", RuleOf(f.OnDelete))
            })),
            "RDB$CHECK_CONSTRAINTS" => Guards().Where(g => g.Constraint != null).Select(g => new (string, object?)[] { ("RDB$CONSTRAINT_NAME", g.Constraint), ("RDB$TRIGGER_NAME", g.Name) })
                .Concat(_tables.SelectMany(t => t.Columns.Where(x => x.DefaultName != null).Select(x => new (string, object?)[] { ("RDB$CONSTRAINT_NAME", x.DefaultName), ("RDB$TRIGGER_NAME", x.Name) }))),
            "RDB$TRIGGERS" => Guards().Select(g => new (string, object?)[]
            {
                ("RDB$TRIGGER_NAME", g.Name), ("RDB$RELATION_NAME", g.Relation), ("RDB$TRIGGER_SEQUENCE", 0), ("RDB$TRIGGER_TYPE", g.Type), ("RDB$TRIGGER_SOURCE", g.Source), ("RDB$TRIGGER_BLR", Compiled), ("RDB$TRIGGER_INACTIVE", 0),
                ("RDB$SYSTEM_FLAG", g.System), ("RDB$FLAGS", g.System == 4 ? 3 : 1)
            }).Concat(OfTriggers()),
            "RDB$PROCEDURES" => OfProcedures(),
            "RDB$PROCEDURE_PARAMETERS" => OfParameters(),
            "RDB$FUNCTIONS" => OfFunctions(),
            "RDB$FUNCTION_ARGUMENTS" => OfArguments(),
            "RDB$PACKAGES" => OfPackages(),
            "RDB$GENERATORS" => Generators(),
            "RDB$EXCEPTIONS" => _c.Ducks('X').Select((d, i) => new (string, object?)[]
                { ("RDB$EXCEPTION_NAME", d.Name), ("RDB$EXCEPTION_NUMBER", i + 1), ("RDB$MESSAGE", d.Sql), ("RDB$SYSTEM_FLAG", 0), ("RDB$OWNER_NAME", Owner), ("RDB$DESCRIPTION", Said("EXCEPTION", d.Name)) }),
            "RDB$VIEW_RELATIONS" => _views.SelectMany(v => Relations(v.Def).Select((r, i) => new (string, object?)[]
                { ("RDB$VIEW_NAME", v.Def.Name), ("RDB$RELATION_NAME", r.Name), ("RDB$VIEW_CONTEXT", i + 1), ("RDB$CONTEXT_NAME", r.Alias), ("RDB$CONTEXT_TYPE", _c.Find(_c.Dialect.DefaultSchema, r.Name) is UnitDef ? 2 : 0) })),
            "RDB$DEPENDENCIES" => Dependencies().Concat(OfUnits()),
            _ => []
        };

        private (string, object?)[] OfRelation(string name, int id, int columns, int kind, string? source, string what) =>
        [
            ("RDB$RELATION_NAME", name), ("RDB$RELATION_ID", id), ("RDB$SYSTEM_FLAG", 0), ("RDB$DBKEY_LENGTH", 8), ("RDB$FORMAT", 1), ("RDB$FIELD_ID", columns), ("RDB$OWNER_NAME", Owner), ("RDB$FLAGS", 1),
            ("RDB$RELATION_TYPE", kind), ("RDB$VIEW_SOURCE", source), ("RDB$VIEW_BLR", source == null ? null : Compiled), ("RDB$DESCRIPTION", Said(what, name))
        ];

        // ---- Indexes and constraints

        private IndexDef KeyOf(ForeignDef f) => Array.Find(_c.Table(f.Target).Indexes, i => i.Constraint && i.Columns.Length == f.TargetColumns.Length && i.Columns.All(f.TargetColumns.Contains))!;
        private static string RuleOf(RefAction a) => a switch { RefAction.Cascade => "CASCADE", RefAction.SetNull => "SET NULL", RefAction.SetDefault => "SET DEFAULT", _ => "RESTRICT" };

        private IEnumerable<(string Name, string[] Columns, (string, object?)[] Row)> Indexes()
        {
            foreach (var t in _tables)
            {
                var id = 0;
                foreach (var i in t.Indexes.Where(i => i.Constraint)) yield return One(t, _indexes[(t.Id, i.Name)], i, null);
                foreach (var f in t.Foreign) yield return One(t, _indexes[(t.Id, f.Name)], new IndexDef(f.Name, f.Columns, false) { Constraint = true }, _indexes[(f.Target, KeyOf(f).Name)]);
                foreach (var i in t.Indexes.Where(i => !i.Constraint)) yield return One(t, i.Name, i, null);

                (string, string[], (string, object?)[]) One(TableDef t, string name, IndexDef i, string? target)
                {
                    var off = i.Method != "btree";
                    var e = t.Columns[i.Columns[0]] is { Hidden: true, Generated: { } sql } ? sql : null;
                    var down = i.Options is ["DESC", ..];
                    return (name, e != null ? [] : Array.ConvertAll(i.Columns, k => t.Columns[k].Name),
                    [
                        ("RDB$INDEX_NAME", name), ("RDB$RELATION_NAME", t.Name), ("RDB$INDEX_ID", off ? null : ++id), ("RDB$UNIQUE_FLAG", i.Unique || i.Method == "inactive unique" ? 1 : 0), ("RDB$DESCRIPTION", Said("INDEX", name)),
                        ("RDB$SEGMENT_COUNT", e != null ? 0 : i.Columns.Length), ("RDB$INDEX_INACTIVE", off ? 1 : 0), ("RDB$INDEX_TYPE", i.Constraint && !down ? null : down ? 1 : 0), ("RDB$FOREIGN_KEY", target), ("RDB$SYSTEM_FLAG", 0),
                        ("RDB$EXPRESSION_SOURCE", e == null ? null : $"({e})"), ("RDB$EXPRESSION_BLR", e == null ? null : Compiled), ("RDB$CONDITION_SOURCE", i.Filter == null ? null : "WHERE " + i.Filter),
                        ("RDB$CONDITION_BLR", i.Filter == null ? null : Compiled), ("RDB$STATISTICS", SqlValue.Dbl(0))
                    ]);
                }
            }
        }

        private IEnumerable<(string, object?)[]> Constraints()
        {
            foreach (var t in _tables)
            {
                foreach (var i in t.Indexes.Where(i => i.Constraint)) yield return One(i.Name, i.Primary ? "PRIMARY KEY" : "UNIQUE", _indexes[(t.Id, i.Name)]);
                foreach (var f in t.Foreign) yield return One(f.Name, "FOREIGN KEY", _indexes[(t.Id, f.Name)]);
                foreach (var k in t.Checks) yield return One(k.Name, "CHECK", null);
                foreach (var x in t.Columns) if (x.DefaultName != null) yield return One(x.DefaultName, "NOT NULL", null);

                (string, object?)[] One(string name, string type, string? index) =>
                    [("RDB$CONSTRAINT_NAME", name), ("RDB$CONSTRAINT_TYPE", type), ("RDB$RELATION_NAME", t.Name), ("RDB$DEFERRABLE", "NO"), ("RDB$INITIALLY_DEFERRED", "NO"), ("RDB$INDEX_NAME", index)];
            }
        }

        // Firebird has triggers for checks, for what foreign keys do, and for WITH CHECK OPTION
        private IEnumerable<(string Name, string Relation, int Type, string? Source, int System, string? Constraint)> Guards()
        {
            var n = 0;
            foreach (var t in _tables)
            {
                foreach (var k in t.Checks) foreach (var type in new[] { 1, 3 }) yield return ($"CHECK_{++n}", t.Name, type, $"CHECK ({k.Sql})", 3, k.Name);
                foreach (var f in t.Foreign)
                {
                    if (f.OnUpdate is not (RefAction.NoAction or RefAction.Restrict)) yield return ($"CHECK_{++n}", _c.Table(f.Target).Name, 4, null, 4, f.Name);
                    if (f.OnDelete is not (RefAction.NoAction or RefAction.Restrict)) yield return ($"CHECK_{++n}", _c.Table(f.Target).Name, 6, null, 4, f.Name);
                }
            }
            foreach (var (v, _, _) in _views) if (v.Check == "CHECK") foreach (var type in new[] { 3, 1 }) yield return ($"CHECK_{++n}", v.Name, type, null, 5, null);
        }

        private IEnumerable<(string, object?)[]> Generators()
        {
            string[] system = ["RDB$SECURITY_CLASS", "SQL$DEFAULT", "RDB$PROCEDURES", "RDB$EXCEPTIONS", "RDB$CONSTRAINT_NAME", "RDB$FIELD_NAME", "RDB$INDEX_NAME", "RDB$TRIGGER_NAME", "RDB$BACKUP_HISTORY", "RDB$FUNCTIONS", "RDB$GENERATOR_NAME"];
            var id = 0;
            foreach (var s in system) yield return One(s, 1, 0, 1, null);
            var order = _c.Ducks('G').Select((d, i) => (d.Name, i)).ToDictionary(x => x.Name, x => x.i);
            foreach (var s in _c.Sequences.OrderBy(s => order.GetValueOrDefault(s.Name))) yield return One(s.Name, 0, s.Start, s.Increment, Said("SEQUENCE", s.Name));
            foreach (var (name, _, i) in _identities) yield return One(name, 6, i.Start, i.Increment, null);

            (string, object?)[] One(string name, int flag, long start, long step, string? comment) =>
                [("RDB$GENERATOR_NAME", name), ("RDB$GENERATOR_ID", ++id), ("RDB$SYSTEM_FLAG", flag), ("RDB$DESCRIPTION", comment), ("RDB$OWNER_NAME", Owner), ("RDB$INITIAL_VALUE", start), ("RDB$GENERATOR_INCREMENT", step)];
        }

        // ---- What uses what

        private IEnumerable<(string, object?)[]> Dependencies()
        {
            foreach (var (v, _, source) in _views)
                foreach (var r in Relations(v).Select(r => r.Name).Distinct())
                {
                    yield return One(v.Name, r, null, 1);
                    foreach (var x in Named(source, r)) yield return One(v.Name, r, x, 1);
                }
            foreach (var t in _tables)
            {
                foreach (var x in t.Shown.Where(x => x.Generated != null)) foreach (var u in Named(x.Generated!, t.Name)) yield return One(_sources[(t.Name, x.Name)], t.Name, u, 3);
                foreach (var i in t.Indexes)
                {
                    if (t.Columns[i.Columns[0]] is { Hidden: true, Generated: { } sql }) foreach (var u in Named(sql, t.Name)) yield return One(i.Name, t.Name, u, 6);
                    if (i.Filter != null) foreach (var u in Named(i.Filter, t.Name)) yield return One(i.Name, t.Name, u, 37);
                }
            }
            foreach (var g in Guards().Where(g => g.System == 3)) foreach (var u in Named(g.Source!, g.Relation)) yield return One(g.Name, g.Relation, u, 2);
        }

        private (string, object?)[] One(string user, string used, string? column, int kind) =>
            [("RDB$DEPENDENT_NAME", user), ("RDB$DEPENDED_ON_NAME", used), ("RDB$FIELD_NAME", column), ("RDB$DEPENDENT_TYPE", kind), ("RDB$DEPENDED_ON_TYPE", _c.Find(_c.Dialect.DefaultSchema, used) is ViewDef ? 1 : 0)];

        // The columns of a table or view whose names stand in a text
        private IEnumerable<string> Named(string sql, string relation)
        {
            var columns = _c.Find(_c.Dialect.DefaultSchema, relation) switch { TableDef t => t.Shown.Select(x => x.Name), ViewDef v => v.Columns!, _ => [] };
            var words = Lexer.Read(sql, _c.Dialect).Where(k => k.Kind is TokenKind.Word or TokenKind.Quoted).Select(k => k.Text).ToHashSet();
            return columns.Where(words.Contains);
        }
    }
}
