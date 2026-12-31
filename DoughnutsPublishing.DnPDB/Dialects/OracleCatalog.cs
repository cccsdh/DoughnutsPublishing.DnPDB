namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>DUAL and the views of the data dictionary: USER_ for the own schema, ALL_ and DBA_ for all of them.</summary>
internal static partial class OracleCatalog
{
    /// <summary>What a view shows: rows with the owner, and values by the name of their column. Those that are always the same stand in Fixed.</summary>
    private sealed record Def(string Fixed, Func<Ctx, IEnumerable<(string Owner, Dictionary<string, object?> Values)>> Rows)
    {
        /// <summary>The name of the column with the owner in ALL_ views, and whether USER_ views have it as well.</summary>
        public string Owner { get; init; } = "OWNER";
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Information?> Known = new();

    public static Information? Find(string schema, string name) => Known.GetOrAdd(name, Make);

    private const string Banner = "Oracle AI Database 26ai Free Release 23.26.3.0.0 - Develop, Learn, and Run for Free";
    private const long MaxNumber = long.MaxValue;
    private static readonly SqlValue Nines = SqlValue.Dec(9999999999999999999999999999m);

    private static Information? Make(string name)
    {
        switch (name)
        {
            case "DUAL": return new Information("DUAL", [new Col("DUMMY", new SqlType(SqlTypeCode.VarChar, 1))], _ => [[SqlValue.Str("X")]]);
            case "V$VERSION": return Simple(name, "BANNER BANNER_FULL BANNER_LEGACY CON_ID#", _ => [[Banner, Banner + "\nVersion 23.26.3.0.0", Banner, 0L]]);
            case "PRODUCT_COMPONENT_VERSION": return Simple(name, Shapes[name], _ => [["Oracle AI Database 26ai Free", "23.0.0.0.0", "23.26.3.0.0", "Develop, Learn, and Run for Free"]]);
            case "GLOBAL_NAME": return Simple(name, Shapes[name], c => [[c.Session.Database.Name.ToUpperInvariant()]]);
            case "NLS_SESSION_PARAMETERS" or "V$NLS_PARAMETERS": return Simple(name, Shapes["NLS_SESSION_PARAMETERS"], c => Settings(c.Session.Nls));
            case "NLS_DATABASE_PARAMETERS" or "NLS_INSTANCE_PARAMETERS": return Simple(name, Shapes["NLS_SESSION_PARAMETERS"], _ => [.. Settings(OracleNls.Usual), ["NLS_CHARACTERSET", "AL32UTF8"], ["NLS_NCHAR_CHARACTERSET", "AL16UTF16"]]);
            case "SESSION_PRIVS": return Simple(name, Shapes[name], _ => Privileges.Select(p => new object?[] { p }));
            case "SESSION_ROLES": return Simple(name, "ROLE", _ => [["CONNECT"], ["RESOURCE"]]);
            case "ALL_USERS" or "DBA_USERS": return Simple(name, Shapes["ALL_USERS"], c => c.Root.Catalog.Schemas.Select((s, i) => new object?[] { c.Root.Catalog.Shown(s), 100L + i, null, "NO", "N", "NO", "USING_NLS_COMP", "NO", "NO", "NO", "NO", "NO", "NO" }));
            case "DICTIONARY" or "DICT": return Simple(name, Shapes["DICTIONARY"], _ => Defs.Keys.SelectMany(k => new[] { "USER_", "ALL_", "DBA_" }.Select(p => new object?[] { p + k, null })));
            case "CAT" or "TAB" or "COLS" or "OBJ" or "SEQ" or "SYN" or "IND": name = name switch { "CAT" => "USER_CATALOG", "COLS" => "USER_TAB_COLUMNS", "OBJ" => "USER_OBJECTS", "SEQ" => "USER_SEQUENCES", "SYN" => "USER_SYNONYMS", "IND" => "USER_INDEXES", _ => "USER_CATALOG" }; break;
        }
        var prefix = name.StartsWith("USER_", StringComparison.Ordinal) ? "USER_" : name.StartsWith("ALL_", StringComparison.Ordinal) ? "ALL_" : name.StartsWith("DBA_", StringComparison.Ordinal) ? "DBA_" : null;
        if (prefix == null || !Defs.TryGetValue(name[prefix.Length..], out var def)) return null;
        var kind = name[prefix.Length..];
        var user = prefix == "USER_";
        var words = Shapes["USER_" + kind].Split(' ').ToList();
        if (!user && !words.Contains(def.Owner))
        {
            if (def.Owner == "INDEX_OWNER") words.InsertRange(words.IndexOf("TABLE_NAME"), ["TABLE_OWNER"]);
            words.Insert(0, def.Owner);
        }
        var cols = Columns(words);
        var fixedValues = def.Fixed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Split('=')).ToDictionary(f => f[0], f => (object?)f[1].Replace('_', ' ').Replace('|', '_'));
        return new Information(name, cols, c => def.Rows(c).Where(r => !user || r.Owner == c.Session.Schema).Select(r => Array.ConvertAll(cols, x =>
            x.Name == def.Owner || x.Name == "TABLE_OWNER" && def.Owner == "INDEX_OWNER" ? SqlValue.Str(c.Root.Catalog.Shown(r.Owner)) : Value(r.Values.TryGetValue(x.Name, out var v) ? v : fixedValues.GetValueOrDefault(x.Name)))));
    }

    private static Col[] Columns(IEnumerable<string> words) => [.. words.Select(w => w[^1] switch
    {
        '#' => new Col(w[..^1], SqlType.Number), '@' => new Col(w[..^1], SqlType.OracleDate), '~' => new Col(w[..^1], SqlType.Clob), _ => new Col(w, new SqlType(SqlTypeCode.VarChar, 4000))
    })];

    private static Information Simple(string name, string cols, Func<Ctx, IEnumerable<object?[]>> rows) => new(name, Columns(cols.Split(' ')), c => rows(c).Select(r => Array.ConvertAll(r, Value)));

    private static SqlValue Value(object? v) => v switch { null => SqlValue.Null, string s => SqlValue.Str(s), long n => SqlValue.Dec(n), int n => SqlValue.Dec(n), bool b => SqlValue.Str(b ? "YES" : "NO"), SqlValue x => x, _ => throw Err.Internal(v.GetType().Name) };
    private static string YN(bool b) => b ? "Y" : "N";

    private static IEnumerable<object?[]> Settings(OracleNls nls) =>
    [
        ["NLS_LANGUAGE", "AMERICAN"], ["NLS_TERRITORY", "AMERICA"], ["NLS_CURRENCY", "$"], ["NLS_ISO_CURRENCY", "AMERICA"], ["NLS_NUMERIC_CHARACTERS", ".,"], ["NLS_CALENDAR", "GREGORIAN"], ["NLS_DATE_FORMAT", nls.Date],
        ["NLS_DATE_LANGUAGE", "AMERICAN"], ["NLS_SORT", "BINARY"], ["NLS_TIME_FORMAT", "HH.MI.SSXFF AM"], ["NLS_TIMESTAMP_FORMAT", nls.Timestamp], ["NLS_TIME_TZ_FORMAT", "HH.MI.SSXFF AM TZR"],
        ["NLS_TIMESTAMP_TZ_FORMAT", nls.TimestampTz], ["NLS_DUAL_CURRENCY", "$"], ["NLS_COMP", "BINARY"], ["NLS_LENGTH_SEMANTICS", "BYTE"], ["NLS_NCHAR_CONV_EXCP", "FALSE"]
    ];

    private static readonly string[] Privileges = ["CREATE SESSION", "CREATE TABLE", "CREATE CLUSTER", "CREATE SYNONYM", "CREATE VIEW", "CREATE SEQUENCE", "CREATE PROCEDURE", "CREATE TRIGGER", "CREATE MATERIALIZED VIEW", "CREATE TYPE"];

    // ---- Columns and types

    private static IEnumerable<(string Schema, string Table, ColumnDef Column, int Id, int At)> AllColumns(Ctx c, bool hidden)
    {
        foreach (var t in c.Root.Catalog.Tables)
        {
            var id = 0;
            for (var i = 0; i < t.Columns.Length; i++)
                if (!t.Columns[i].Hidden || hidden) yield return (t.Schema, t.Name, t.Columns[i], t.Columns[i].Hidden || t.Columns[i].Invisible ? 0 : ++id, i);
        }
        foreach (var v in c.Root.Catalog.Views)
        {
            var i = 0;
            foreach (var x in ColumnsOf(c, v)) yield return (v.Schema, v.Name, new ColumnDef(v.Columns != null && i < v.Columns.Length ? v.Columns[i] : x.Name, x.Type) { Nullable = x.Nullable }, i + 1, i++);
        }
    }

    private static Col[] ColumnsOf(Ctx c, ViewDef v)
    {
        try { return new Binder(c.Root, v.Schema, [], false).Query(v.Query(Dialect.OracleServer), null, null).Cols; }
        catch (DnpDbException) { return []; }
    }
    private static bool Works(Ctx c, ViewDef v) => ColumnsOf(c, v).Length > 0;

    private static (string Name, long Length, long? Precision, long? Scale) Shape(SqlType t)
    {
        var per = t.Variant == Variant.National ? 2 : t.Variant == Variant.Characters ? 4 : 1;
        var name = OracleText.NameOf(t);
        return t.Code switch
        {
            SqlTypeCode.Numeric when t.Length == OracleText.WholeLength => ("NUMBER", 22, null, 0),
            SqlTypeCode.Numeric when t.Length < 0 => t.Scale > 0 && t.Variant == Variant.Number ? ("FLOAT", 22, t.Scale, null) : ("NUMBER", 22, null, null),
            SqlTypeCode.Numeric => ("NUMBER", 22, t.Length, t.Scale),
            SqlTypeCode.Real => (name, 4, null, null),
            SqlTypeCode.Double => (name, 8, null, null),
            SqlTypeCode.Char or SqlTypeCode.VarChar => (name.Split('(')[0], Math.Min((long)t.Length * per, 32767), null, null),
            SqlTypeCode.Binary or SqlTypeCode.VarBinary => ("RAW", t.Length, null, null),
            SqlTypeCode.Clob or SqlTypeCode.Blob => (name, 4000, null, null),
            SqlTypeCode.Json => (name, 8200, null, null),
            SqlTypeCode.Boolean => (name, 1, null, null),
            SqlTypeCode.Timestamp when OracleText.IsDate(t) => ("DATE", 7, null, null),
            SqlTypeCode.Timestamp => (name, t.Scale == 0 ? 7 : 11, null, t.Scale),
            SqlTypeCode.TimestampTz => (name, t.Variant == Variant.LocalZone ? 11 : 13, null, t.Scale),
            SqlTypeCode.IntervalYM => (name, 5, t.Length, 0),
            SqlTypeCode.IntervalDT => (name, 11, t.Length, t.Scale),
            _ => (name, 22, null, null)
        };
    }

    private static Dictionary<string, object?> Column(Ctx c, (string Schema, string Table, ColumnDef Column, int Id, int At) k)
    {
        var x = k.Column;
        var (name, length, precision, scale) = Shape(x.Type);
        var text = x.Type.Code is SqlTypeCode.Char or SqlTypeCode.VarChar;
        var def = (x.Generated == null ? null : Written(x.Generated)) ?? x.Default ?? (x.Identity != null ? $"\"{c.Root.Catalog.Shown(k.Schema)}\".\"{SequenceOf(c.Root.Catalog.Find(k.Schema, k.Table) as TableDef)}\".nextval" : null);
        return new()
        {
            ["TABLE_NAME"] = k.Table, ["COLUMN_NAME"] = x.Name, ["DATA_TYPE"] = name, ["DATA_LENGTH"] = length, ["DATA_PRECISION"] = precision, ["DATA_SCALE"] = scale, ["NULLABLE"] = YN(x.Nullable),
            ["COLUMN_ID"] = k.Id == 0 ? null : (long)k.Id, ["DATA_DEFAULT"] = def, ["DATA_DEFAULT_VC"] = def, ["DEFAULT_LENGTH"] = def?.Length,
            ["CHARACTER_SET_NAME"] = text || x.Type.Code == SqlTypeCode.Clob ? x.Type.Variant == Variant.National ? "NCHAR_CS" : "CHAR_CS" : null, ["CHAR_COL_DECL_LENGTH"] = text ? length : null,
            ["CHAR_LENGTH"] = text ? (long)x.Type.Length : 0L, ["CHAR_USED"] = !text ? null : x.Type.Variant is Variant.National or Variant.Characters ? "C" : "B",
            ["IDENTITY_COLUMN"] = x.Identity != null, ["DEFAULT_ON_NULL"] = x.Stored, ["HIDDEN_COLUMN"] = x.Hidden || x.Invisible, ["VIRTUAL_COLUMN"] = x.Generated != null, ["USER_GENERATED"] = !x.Hidden,
            ["INTERNAL_COLUMN_ID"] = k.At + 1, ["SEGMENT_COLUMN_ID"] = x.Generated != null ? null : SegmentOf(c, k), ["QUALIFIED_COL_NAME"] = x.Name, ["COLLATION"] = text ? "USING_NLS_COMP" : null
        };

        static object? SegmentOf(Ctx c, (string Schema, string Table, ColumnDef Column, int Id, int At) k) =>
            c.Root.Catalog.Find(k.Schema, k.Table) is TableDef t ? t.Columns.Take(k.At + 1).Count(o => o.Generated == null) : k.At + 1;
    }

    // An expression as Oracle writes it down: names in quotes, functions in capitals, and no spaces that are not needed
    private static string Written(string sql)
    {
        var words = Lexer.Read(sql, Dialect.OracleServer);
        var text = new System.Text.StringBuilder();
        var after = false;
        for (var i = 0; i < words.Count && words[i].Kind != TokenKind.End; i++)
        {
            var w = words[i];
            var word = w.Kind is TokenKind.Word;
            var call = i + 1 < words.Count && words[i + 1] is { Kind: TokenKind.Symbol, Text: "(" };
            var plain = word && (call || Plain.Contains(w.Text));
            if (after && w.Kind != TokenKind.Symbol) text.Append(' ');
            text.Append(w.Kind == TokenKind.Quoted || word && !plain ? Quote(w.Text) : word ? w.Text : sql[w.Start..w.End]);
            after = w.Kind != TokenKind.Symbol;
        }
        return text.ToString();
    }

    private static readonly HashSet<string> Plain = ["AND", "OR", "NOT", "NULL", "IS", "IN", "LIKE", "BETWEEN", "CASE", "WHEN", "THEN", "ELSE", "END", "AS", "CAST", "DATE", "TIMESTAMP", "INTERVAL", "NUMBER", "VARCHAR2", "CHAR", "SYSDATE", "FROM", "DAY", "MONTH", "YEAR", "ESCAPE", "TRUE", "FALSE"];

    // ---- Names that Oracle makes up

    private static long ObjectId(int id) => 70000L + id;
    private static string SequenceOf(TableDef? t) => $"ISEQ$$_{ObjectId(t?.Id ?? 0)}";
    private static string NotNullName(TableDef t, int column) => t.Columns[column].DefaultName ?? $"SYS_C{1_000_000 + t.Id * 1000L + column}";
    private static bool IsMade(string name) => name.StartsWith("SYS_C", StringComparison.Ordinal) && long.TryParse(name.AsSpan(5), out _);
    private static bool IsNotNull(TableDef t, int i) => t.Columns[i] is { Nullable: false, Hidden: false } x && (x.DefaultName != null || x.Identity != null || t.PrimaryKey?.Columns.Contains(i) != true);
    private static bool IsOff(IndexDef i) => i.Method.StartsWith("off", StringComparison.Ordinal);
    private static bool IsPrimary(IndexDef i) => i.Primary || i.Method == "off P";
    private static string Quote(string name) => Ddl.Quote(name);

    // The same order for names as for objects
    private static IEnumerable<(TableDef Table, IndexDef Index)> Indexes(Ctx c) => c.Root.Catalog.Tables.SelectMany(t => t.Indexes.Where(i => !IsOff(i)).Select(i => (t, i)));

    private static IEnumerable<(string, Dictionary<string, object?>)> Constraints(Ctx c)
    {
        foreach (var t in c.Root.Catalog.Tables)
        {
            for (var i = 0; i < t.Columns.Length; i++)
                if (IsNotNull(t, i)) yield return Row(NotNullName(t, i), "C", false, new() { ["SEARCH_CONDITION"] = $"{Quote(t.Columns[i].Name)} IS NOT NULL", ["SEARCH_CONDITION_VC"] = $"{Quote(t.Columns[i].Name)} IS NOT NULL" });
            foreach (var k in t.Checks) yield return Row(k.Name, "C", k.Disabled, new() { ["SEARCH_CONDITION"] = k.Sql, ["SEARCH_CONDITION_VC"] = k.Sql });
            foreach (var i in t.Indexes)
                if (i.Constraint) yield return Row(i.Name, IsPrimary(i) ? "P" : "U", IsOff(i), new() { ["INDEX_NAME"] = IsOff(i) ? null : i.Name, ["DEFERRABLE"] = i.Deferrable ? "DEFERRABLE" : "NOT DEFERRABLE", ["DEFERRED"] = i.Deferred ? "DEFERRED" : "IMMEDIATE" });
            foreach (var f in t.Foreign)
            {
                var target = c.Root.Catalog.Table(f.Target);
                yield return Row(f.Name, "R", f.Disabled, new()
                {
                    ["R_OWNER"] = c.Root.Catalog.Shown(target.Schema), ["R_CONSTRAINT_NAME"] = KeyOf(target, f)?.Name, ["DELETE_RULE"] = f.OnDelete switch { RefAction.Cascade => "CASCADE", RefAction.SetNull => "SET NULL", _ => "NO ACTION" },
                    ["DEFERRABLE"] = f.Deferrable ? "DEFERRABLE" : "NOT DEFERRABLE", ["DEFERRED"] = f.Deferred ? "DEFERRED" : "IMMEDIATE"
                });
            }

            (string, Dictionary<string, object?>) Row(string name, string type, bool off, Dictionary<string, object?> more)
            {
                (more["CONSTRAINT_NAME"], more["CONSTRAINT_TYPE"], more["TABLE_NAME"]) = (name, type, t.Name);
                (more["STATUS"], more["VALIDATED"], more["GENERATED"]) = (off ? "DISABLED" : "ENABLED", off ? "NOT VALIDATED" : "VALIDATED", IsMade(name) ? "GENERATED NAME" : "USER NAME");
                return (t.Schema, more);
            }
        }
        foreach (var v in c.Root.Catalog.Views)
            if (v.Check != null)
                yield return (v.Schema, new()
                {
                    ["CONSTRAINT_NAME"] = v.CheckName ?? $"SYS_C2{Math.Abs(v.Name.Aggregate(7, (h, x) => h * 31 + x)) % 1_000_000:000000}", ["CONSTRAINT_TYPE"] = v.Check == "READ" ? "O" : "V", ["TABLE_NAME"] = v.Name, ["STATUS"] = "ENABLED", ["VALIDATED"] = "NOT VALIDATED",
                    ["GENERATED"] = v.CheckName == null ? "GENERATED NAME" : "USER NAME"
                });
    }

    private static IndexDef? KeyOf(TableDef target, ForeignDef f) => Array.Find(target.Indexes, i => i.Constraint && i.Columns.Length == f.TargetColumns.Length && i.Columns.All(f.TargetColumns.Contains));

    private static IEnumerable<(string, Dictionary<string, object?>)> ConstraintColumns(Ctx c)
    {
        foreach (var t in c.Root.Catalog.Tables)
        {
            (string, Dictionary<string, object?>) Row(string name, int column, long? position) => (t.Schema, new() { ["CONSTRAINT_NAME"] = name, ["TABLE_NAME"] = t.Name, ["COLUMN_NAME"] = t.Columns[column].Name, ["POSITION"] = position });
            for (var i = 0; i < t.Columns.Length; i++) if (IsNotNull(t, i)) yield return Row(NotNullName(t, i), i, null);
            foreach (var k in t.Checks)
            {
                var words = Lexer.Read(k.Sql, Dialect.OracleServer);
                for (var i = 0; i < t.Columns.Length; i++) if (words.Exists(w => w.Kind is TokenKind.Word or TokenKind.Quoted && w.Text == t.Columns[i].Name)) yield return Row(k.Name, i, null);
            }
            foreach (var i in t.Indexes) if (i.Constraint) for (var n = 0; n < i.Columns.Length; n++) yield return Row(i.Name, i.Columns[n], n + 1);
            foreach (var f in t.Foreign) for (var n = 0; n < f.Columns.Length; n++) yield return Row(f.Name, f.Columns[n], n + 1);
        }
    }

    private static bool IsDescending(IndexDef i, int n) => i.Options?[n] == "DESC";

    private static IEnumerable<(string Owner, string Name, string Type, long Id, bool Valid, bool Temporary, bool Generated)> Objects(Ctx c)
    {
        var catalog = c.Root.Catalog;
        foreach (var t in catalog.Tables)
        {
            var own = t is { OnCommit: not null, Materialized: null };
            yield return (t.Schema, t.Name, "TABLE", ObjectId(t.Id), true, own, false);
            if (t.Materialized != null) yield return (t.Schema, t.Name, "MATERIALIZED VIEW", ObjectId(t.Id) + 100_000, true, false, false);
            if (t.IdentityColumn >= 0) yield return (t.Schema, SequenceOf(t), "SEQUENCE", ObjectId(t.Id) + 200_000, true, false, true);
            for (var i = 0; i < t.Indexes.Length; i++) if (!IsOff(t.Indexes[i])) yield return (t.Schema, t.Indexes[i].Name, "INDEX", 1_000_000 + t.Id * 1000L + i, true, own, IsMade(t.Indexes[i].Name));
        }
        var n = 10_000_000L;
        foreach (var v in catalog.Views) yield return (v.Schema, v.Name, "VIEW", n++, Works(c, v), false, false);
        foreach (var s in catalog.Sequences) yield return (s.Schema, s.Name, "SEQUENCE", n++, true, false, false);
        foreach (var y in catalog.Synonyms) yield return (y.Schema, y.Name, "SYNONYM", n++, true, false, false);
    }

    private static SqlValue Limit(long n) => n == MaxNumber ? Nines : n == long.MinValue ? SqlValue.Dec(-999999999999999999999999999m) : SqlValue.Dec(n);

    private static Dictionary<string, object?> Sequence(string name, long min, long max, long increment, bool cycle, long next) => new()
    {
        ["SEQUENCE_NAME"] = name, ["MIN_VALUE"] = Limit(min), ["MAX_VALUE"] = Limit(max), ["INCREMENT_BY"] = increment, ["CYCLE_FLAG"] = YN(cycle), ["LAST_NUMBER"] = next
    };

    private static string TextOf(ViewDef v) => v.Sql + (v.Check == "READ" ? " with read only" : v.Check == "CHECK" ? " with check option" : "");

    private static readonly Dictionary<string, Def> Defs = new()
    {
        ["TABLES"] = new("STATUS=VALID BACKED_UP=N PARTITIONED=NO SECONDARY=N NESTED=NO DROPPED=NO SKIP_CORRUPT=DISABLED MONITORING=YES DEPENDENCIES=DISABLED COMPRESSION=DISABLED ROW_MOVEMENT=DISABLED GLOBAL_STATS=NO USER_STATS=NO " +
            "TABLE_LOCK=ENABLED BUFFER_POOL=DEFAULT FLASH_CACHE=DEFAULT CELL_FLASH_CACHE=DEFAULT SEGMENT_CREATED=YES RESULT_CACHE=DEFAULT CLUSTERING=NO CONTAINER_DATA=NO INMEMORY=DISABLED DEFAULT_COLLATION=USING|NLS|COMP DUPLICATED=N " +
            "SHARDED=N EXTERNAL=NO HYBRID=NO CONTAINERS_DEFAULT=NO CONTAINER_MAP=NO EXTENDED_DATA_LINK=NO EXTENDED_DATA_LINK_MAP=NO", c => c.Root.Catalog.Tables.Select(t =>
        {
            var own = t is { OnCommit: not null, Materialized: null };
            return (t.Schema, new Dictionary<string, object?>
            {
                ["TABLE_NAME"] = t.Name, ["TABLESPACE_NAME"] = own ? null : "USERS", ["TEMPORARY"] = YN(own), ["DURATION"] = !own ? null : t.OnCommit == "DELETE" ? "SYS$TRANSACTION" : "SYS$SESSION", ["READ_ONLY"] = t.ReadOnly, ["LOGGING"] = !own,
                ["CACHE"] = "    N", ["DEGREE"] = "         1", ["INSTANCES"] = "         1", ["HAS_IDENTITY"] = t.IdentityColumn >= 0, ["PCT_FREE"] = 10L, ["INI_TRANS"] = 1L, ["MAX_TRANS"] = 255L
            });
        })),
        ["TAB_COLUMNS"] = new("GLOBAL_STATS=NO USER_STATS=NO V80_FMT_IMAGE=NO DATA_UPGRADED=YES HISTOGRAM=NONE DEFAULT_ON_NULL_UPD=NO RESERVABLE_COLUMN=NO", c => AllColumns(c, false).Select(k => (k.Schema, Column(c, k)))),
        ["TAB_COLS"] = new("GLOBAL_STATS=NO USER_STATS=NO V80_FMT_IMAGE=NO DATA_UPGRADED=YES HISTOGRAM=NONE DEFAULT_ON_NULL_UPD=NO RESERVABLE_COLUMN=NO", c => AllColumns(c, true).Select(k => (k.Schema, Column(c, k)))),
        ["CONSTRAINTS"] = new("DEFERRABLE=NOT_DEFERRABLE DEFERRED=IMMEDIATE", Constraints),
        ["CONS_COLUMNS"] = new("", ConstraintColumns),
        ["INDEXES"] = new("TABLE_TYPE=TABLE COMPRESSION=DISABLED STATUS=VALID VISIBILITY=VISIBLE PARTITIONED=NO SECONDARY=N JOIN_INDEX=NO DROPPED=NO LOGGING=YES BUFFER_POOL=DEFAULT FLASH_CACHE=DEFAULT CELL_FLASH_CACHE=DEFAULT USER_STATS=NO GLOBAL_STATS=NO " +
            "SEGMENT_CREATED=YES ORPHANED_ENTRIES=NO INDEXING=FULL AUTO=NO IOT_REDUNDANT_PKEY_ELIM=NO", c => Indexes(c).Select(p =>
        {
            var (t, i) = p;
            var made = Enumerable.Range(0, i.Columns.Length).Any(n => t.Columns[i.Columns[n]].Hidden || IsDescending(i, n));
            var own = t is { OnCommit: not null, Materialized: null };
            return (t.Schema, new Dictionary<string, object?>
            {
                ["INDEX_NAME"] = i.Name, ["INDEX_TYPE"] = (made ? "FUNCTION-BASED " : "") + (i.Method == "bitmap" ? "BITMAP" : "NORMAL"), ["TABLE_OWNER"] = c.Root.Catalog.Shown(t.Schema), ["TABLE_NAME"] = t.Name, ["UNIQUENESS"] = i.Unique ? "UNIQUE" : "NONUNIQUE",
                ["TABLESPACE_NAME"] = own ? null : "USERS", ["GENERATED"] = YN(IsMade(i.Name)), ["FUNCIDX_STATUS"] = made ? "ENABLED" : null, ["CONSTRAINT_INDEX"] = i.Constraint, ["TEMPORARY"] = YN(own), ["DEGREE"] = "1", ["INSTANCES"] = "1",
                ["PCT_FREE"] = 10L, ["INI_TRANS"] = 2L, ["MAX_TRANS"] = 255L
            });
        })),
        ["IND_COLUMNS"] = new("", c => Indexes(c).SelectMany(p => p.Index.Columns.Select((k, n) =>
        {
            var x = p.Table.Columns[k];
            var (_, length, _, _) = Shape(x.Type);
            var down = IsDescending(p.Index, n);
            return (p.Table.Schema, new Dictionary<string, object?>
            {
                ["INDEX_NAME"] = p.Index.Name, ["TABLE_NAME"] = p.Table.Name, ["COLUMN_NAME"] = down && !x.Hidden ? $"SYS_NC{p.Table.Columns.Length + n:00000}$" : x.Name, ["COLUMN_POSITION"] = n + 1,
                ["COLUMN_LENGTH"] = down ? length * 3 / 2 + 1 : length, ["CHAR_LENGTH"] = down ? 0L : x.Type.Code is SqlTypeCode.Char or SqlTypeCode.VarChar ? (long)x.Type.Length : 0L, ["DESCEND"] = down ? "DESC" : "ASC"
            });
        }))) { Owner = "INDEX_OWNER" },
        ["IND_EXPRESSIONS"] = new("", c => Indexes(c).SelectMany(p => p.Index.Columns.Select((k, n) => (k, n)).Where(x => p.Table.Columns[x.k].Hidden || IsDescending(p.Index, x.n)).Select(x => (p.Table.Schema, new Dictionary<string, object?>
        {
            ["INDEX_NAME"] = p.Index.Name, ["TABLE_NAME"] = p.Table.Name, ["COLUMN_POSITION"] = x.n + 1, ["COLUMN_EXPRESSION"] = p.Table.Columns[x.k] is { Hidden: true } h ? Written(h.Generated!) : Quote(p.Table.Columns[x.k].Name)
        })))) { Owner = "INDEX_OWNER" },
        ["SEQUENCES"] = new("ORDER_FLAG=N SCALE_FLAG=N EXTEND_FLAG=N SHARDED_FLAG=N SESSION_FLAG=N KEEP_VALUE=N", c =>
            c.Root.Catalog.Sequences.Select(s => (s.Schema, With20(Sequence(s.Name, s.Min, s.Max, s.Increment, s.Cycle, s.State.Next))))
                .Concat(c.Root.Catalog.Tables.Where(t => t.IdentityColumn >= 0).Select(t => (t.Schema, With20(t.Columns[t.IdentityColumn].Identity! is var i ? Sequence(SequenceOf(t), i.Min, i.Max, i.Increment, i.Cycle, c.Root.Table(t.Id).Identity!.Next) : []))))) { Owner = "SEQUENCE_OWNER" },
        ["VIEWS"] = new("EDITIONING_VIEW=N CONTAINER_DATA=N BEQUEATH=DEFINER DEFAULT_COLLATION=USING|NLS|COMP CONTAINERS_DEFAULT=NO CONTAINER_MAP=NO EXTENDED_DATA_LINK=NO EXTENDED_DATA_LINK_MAP=NO HAS_SENSITIVE_COLUMN=NO DUALITY_VIEW=NO",
            c => c.Root.Catalog.Views.Select(v => (v.Schema, new Dictionary<string, object?> { ["VIEW_NAME"] = v.Name, ["TEXT"] = TextOf(v), ["TEXT_VC"] = TextOf(v), ["TEXT_LENGTH"] = TextOf(v).Length, ["READ_ONLY"] = YN(v.Check == "READ") }))),
        ["SYNONYMS"] = new("", c => c.Root.Catalog.Synonyms.Select(y => (y.Schema, new Dictionary<string, object?> { ["SYNONYM_NAME"] = y.Name, ["TABLE_OWNER"] = c.Root.Catalog.Shown(y.Target), ["TABLE_NAME"] = y.TargetName }))),
        ["OBJECTS"] = new("SECONDARY=N SHARING=NONE ORACLE_MAINTAINED=N APPLICATION=N DUPLICATED=N SHARDED=N IMPORTED_OBJECT=N", c => Objects(c).Select(o => (o.Owner, new Dictionary<string, object?>
        {
            ["OBJECT_NAME"] = o.Name, ["OBJECT_TYPE"] = o.Type, ["OBJECT_ID"] = o.Id, ["DATA_OBJECT_ID"] = o.Type is "TABLE" or "INDEX" ? o.Id : null, ["STATUS"] = o.Valid ? "VALID" : "INVALID", ["TEMPORARY"] = YN(o.Temporary), ["GENERATED"] = YN(o.Generated),
            ["NAMESPACE"] = o.Type switch { "INDEX" => 4L, "TRIGGER" => 3L, "PACKAGE BODY" or "TYPE BODY" => 2L, "MATERIALIZED VIEW" => 19L, _ => 1L }, ["EDITIONABLE"] = o.Type is "TABLE" or "INDEX" or "SEQUENCE" or "MATERIALIZED VIEW" ? null : "Y"
        }))),
        ["TAB_COMMENTS"] = new("", c => c.Root.Catalog.Tables.Where(t => t.Materialized == null).Select(t => (t.Schema, t.Name, "TABLE", t.Comment)).Concat(c.Root.Catalog.Views.Select(v => (v.Schema, v.Name, "VIEW", v.Comment)))
            .Select(x => (x.Schema, new Dictionary<string, object?> { ["TABLE_NAME"] = x.Name, ["TABLE_TYPE"] = x.Item3, ["COMMENTS"] = x.Item4, ["ORIGIN_CON_ID"] = 3L }))),
        ["COL_COMMENTS"] = new("", c => AllColumns(c, false).Select(k => (k.Schema, new Dictionary<string, object?> { ["TABLE_NAME"] = k.Table, ["COLUMN_NAME"] = k.Column.Name, ["COMMENTS"] = k.Column.Comment, ["ORIGIN_CON_ID"] = 3L }))),
        ["TAB_IDENTITY_COLS"] = new("", c => c.Root.Catalog.Tables.Where(t => t.IdentityColumn >= 0).Select(t =>
        {
            var x = t.Columns[t.IdentityColumn];
            var i = x.Identity!;
            string L(long n) => n == MaxNumber ? "9999999999999999999999999999" : n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return (t.Schema, new Dictionary<string, object?>
            {
                ["TABLE_NAME"] = t.Name, ["COLUMN_NAME"] = x.Name, ["GENERATION_TYPE"] = i.Always ? "ALWAYS" : "BY DEFAULT", ["SEQUENCE_NAME"] = SequenceOf(t),
                ["IDENTITY_OPTIONS"] = $"START WITH: {L(i.Start)}, INCREMENT BY: {i.Increment}, MAX_VALUE: {L(i.Max)}, MIN_VALUE: {L(i.Min)}, CYCLE_FLAG: {YN(i.Cycle)}, CACHE_SIZE: 20, ORDER_FLAG: N, SCALE_FLAG: N, EXTEND_FLAG: N, SESSION_FLAG: N, KEEP_VALUE: N"
            });
        })),
        ["MVIEWS"] = new("UPDATABLE=N REFRESH_METHOD=FORCE BUILD_MODE=IMMEDIATE FAST_REFRESHABLE=DIRLOAD|DML STALENESS=FRESH COMPILE_STATE=VALID REWRITE_ENABLED=N", c => c.Root.Catalog.Tables.Where(t => t.Materialized != null).Select(t => (t.Schema, new Dictionary<string, object?>
        {
            ["MVIEW_NAME"] = t.Name, ["CONTAINER_NAME"] = t.Name, ["QUERY"] = t.Materialized, ["QUERY_LEN"] = t.Materialized!.Length, ["REFRESH_MODE"] = t.OnCommit == "REFRESH" ? "COMMIT" : "DEMAND"
        }))),
        ["USERS"] = new("ACCOUNT_STATUS=OPEN DEFAULT_TABLESPACE=USERS TEMPORARY_TABLESPACE=TEMP COMMON=NO ORACLE_MAINTAINED=N", c => c.Root.Catalog.Schemas.Select((s, i) => (s, new Dictionary<string, object?> { ["USERNAME"] = c.Root.Catalog.Shown(s), ["USER_ID"] = 100L + i }))),
        ["CATALOG"] = new("", c => Objects(c).Where(o => o.Type is "TABLE" or "VIEW" or "SEQUENCE" or "SYNONYM").Select(o => (o.Owner, new Dictionary<string, object?> { ["TABLE_NAME"] = o.Name, ["TABLE_TYPE"] = o.Type }))),
        ["UPDATABLE_COLUMNS"] = new("", c => AllColumns(c, false).Select(k => (k.Schema, new Dictionary<string, object?>
        {
            ["TABLE_NAME"] = k.Table, ["COLUMN_NAME"] = k.Column.Name, ["UPDATABLE"] = CanChange(c, k.Schema, k.Table, k.At), ["INSERTABLE"] = CanChange(c, k.Schema, k.Table, k.At), ["DELETABLE"] = CanChange(c, k.Schema, k.Table, k.At)
        }))),
        ["TAB_PRIVS"] = new("", _ => []),
        ["ROLE_PRIVS"] = new("", _ => []),
        ["SEGMENTS"] = new("TABLESPACE_NAME=USERS", c => Objects(c).Where(o => o is { Type: "TABLE" or "INDEX", Temporary: false }).Select(o => (o.Owner, new Dictionary<string, object?> { ["SEGMENT_NAME"] = o.Name, ["SEGMENT_TYPE"] = o.Type, ["BYTES"] = 65536L, ["BLOCKS"] = 8L, ["EXTENTS"] = 1L }))),
        ["DEPENDENCIES"] = new("DEPENDENCY_TYPE=HARD", Dependencies),
        ["TRIGGERS"] = new("", _ => []),
        ["SOURCE"] = new("", _ => []),
        ["ERRORS"] = new("", _ => []),
        ["PROCEDURES"] = new("", _ => []),
        ["ARGUMENTS"] = new("", _ => []),
        ["TYPES"] = new("", _ => []),
        ["COLL_TYPES"] = new("", _ => []),
        ["TYPE_ATTRS"] = new("", _ => [])
    };

    // A column of a table that is not computed, also when views stand in between
    private static bool CanChange(Ctx c, string schema, string name, int at)
    {
        switch (c.Root.Catalog.Find(schema, name))
        {
            case TableDef t: return t is { Materialized: null, ReadOnly: false } && t.Columns[at].Generated == null;
            case ViewDef { Check: not "READ" } v when v.Query(Dialect.OracleServer).Body is SelectBody { From: [NamedTable below], Distinct: false, GroupBy: null } body:
                if (at >= body.Items.Count || body.Items[at] is not { Star: false, E: ColumnExpr { Parts: [.., var column] } }) return false;
                return c.Root.Catalog.Find(below.Name.Schema ?? schema, below.Name.Name) switch
                {
                    TableDef t => t.Find(column) is >= 0 and var i && CanChange(c, t.Schema, t.Name, i),
                    ViewDef w => Array.FindIndex(ColumnsOf(c, w), x => x.Name == column) is >= 0 and var i && CanChange(c, w.Schema, w.Name, i),
                    _ => false
                };
            default: return false;
        }
    }

    private static Dictionary<string, object?> With20(Dictionary<string, object?> s) { s["CACHE_SIZE"] = 20L; return s; }

    private static IEnumerable<(string, Dictionary<string, object?>)> Dependencies(Ctx c)
    {
        foreach (var v in c.Root.Catalog.Views)
        {
            var seen = new HashSet<string>();
            foreach (var w in Lexer.Read(v.Sql, Dialect.OracleServer))
                if (w.Kind is TokenKind.Word or TokenKind.Quoted && c.Root.Catalog.Find(v.Schema, w.Text) is { } o && seen.Add(w.Text))
                    yield return (v.Schema, new()
                    {
                        ["NAME"] = v.Name, ["TYPE"] = "VIEW", ["REFERENCED_OWNER"] = c.Root.Catalog.Shown(v.Schema), ["REFERENCED_NAME"] = w.Text,
                        ["REFERENCED_TYPE"] = o switch { TableDef => "TABLE", ViewDef => "VIEW", SequenceDef => "SEQUENCE", _ => "SYNONYM" }
                    });
        }
    }
}
