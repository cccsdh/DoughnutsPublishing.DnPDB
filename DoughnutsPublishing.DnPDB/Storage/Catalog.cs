namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed record ColumnDef(string Name, SqlType Type)
{
    public bool Nullable { get; init; } = true;
    public string? Default { get; init; }
    public string? DefaultName { get; init; }
    /// <summary>The expression of a generated column.</summary>
    public string? Generated { get; init; }
    public IdentityDef? Identity { get; init; }
    /// <summary>The domain whose checks its values must pass.</summary>
    public string? Domain { get; init; }
    /// <summary>Whether it only holds the values of an index on an expression.</summary>
    public bool Hidden { get; init; }
    /// <summary>In MySQL, what it gets when another column of the row changes.</summary>
    public string? OnUpdate { get; init; }
    /// <summary>Whether SHOW says that a generated value is stored. In Oracle, whether NULL gives the default, too.</summary>
    public bool Stored { get; init; }
    public string? Comment { get; init; }
    /// <summary>In DuckDB, such as NOCASE. In Firebird, the character set it was given.</summary>
    public string? Collation { get; init; }
    /// <summary>In Oracle, whether only statements that name it see it.</summary>
    public bool Invisible { get; init; }
}

internal sealed record IdentityDef(long Start, long Increment, long Min, long Max, bool Cycle, bool Always)
{
    /// <summary>The name by which functions such as setval know it.</summary>
    public string? Sequence { get; init; }
}

internal sealed record CheckDef(string Name, string Sql) { public bool Disabled { get; init; } }
internal sealed record IndexDef(string Name, int[] Columns, bool Unique)
{
    /// <summary>Whether it stands for a PRIMARY KEY or UNIQUE constraint.</summary>
    public bool Constraint { get; init; }
    public bool Primary { get; init; }
    public bool NullsDistinct { get; init; } = true;
    /// <summary>The condition of the rows whose values must differ. The index holds the others too.</summary>
    public string? Filter { get; init; }
    /// <summary>Whether a foreign key can refer to it.</summary>
    public bool IsKey => Unique && Filter == null;
    /// <summary>For PostgreSQL's own description: btree and the like, what stands behind each column, and columns that only come along.</summary>
    public string Method { get; init; } = "btree";
    public string[]? Options { get; init; }
    public int[] Include { get; init; } = [];
    /// <summary>Whether values may be there twice until the statement or, if deferred, the transaction ends.</summary>
    public bool Deferrable { get; init; }
    public bool Deferred { get; init; }
}
internal sealed record MissingTable(string Schema, string Name, string[] Columns);
internal sealed record ForeignDef(string Name, int[] Columns, int Target, int[] TargetColumns, RefAction OnDelete, RefAction OnUpdate)
{
    public bool Disabled { get; init; }
    /// <summary>With foreign_key_checks = 0, a key can refer to a table that is not there yet. It is disabled until then.</summary>
    public MissingTable? Missing { get; init; }
    public bool Deferrable { get; init; }
    /// <summary>Whether it is looked at when the transaction ends, unless SET CONSTRAINTS says otherwise.</summary>
    public bool Deferred { get; init; }
}

internal sealed record TableDef(int Id, string Schema, string Name, ColumnDef[] Columns)
{
    public IndexDef[] Indexes { get; init; } = [];
    public CheckDef[] Checks { get; init; } = [];
    public ForeignDef[] Foreign { get; init; } = [];

    /// <summary>The query of a materialized view.</summary>
    public string? Materialized { get; init; }
    public TriggerDef[] Triggers { get; init; } = [];

    /// <summary>The whole-number primary key that serves as row id, or -1. Rows then need no separate primary key index.</summary>
    public int RowIdColumn { get; init; } = -1;

    public string? Comment { get; init; }
    /// <summary>The collation of new columns.</summary>
    public Variant Collation { get; init; }

    /// <summary>What COMMIT does to a temporary table: DELETE its rows, DROP it, or nothing.</summary>
    public string? OnCommit { get; init; }
    /// <summary>Whether its rows cannot change.</summary>
    public bool ReadOnly { get; init; }

    public IndexDef? PrimaryKey => Array.Find(Indexes, i => i.Primary);
    public int IdentityColumn => Array.FindIndex(Columns, c => c.Identity != null);
    public Dialect Dialect { get; init; } = Dialect.Iso;
    public StringComparer Names => Dialect.Names;
    // How the strings of each column compare, where the columns differ
    private short[]? _marks;
    private bool? _collated;
    /// <summary>Marks the strings of a row so that they compare as the dialect and the columns want.</summary>
    public SqlValue[] Own(SqlValue[] row)
    {
        if (!Dialect.MySql)
        {
            row = Dialect.Own(row);
            if (Dialect.Duck && (_collated ??= Array.Exists(Columns, c => c.Collation != null)) == true)
                for (var i = 0; i < Columns.Length; i++) if (Columns[i].Collation?.Contains("NOCASE", StringComparison.OrdinalIgnoreCase) == true) row[i] = row[i].Marked(SqlValue.NoCase);
            if (Dialect.Firebird && (_collated ??= Array.Exists(Columns, c => c.Type.Variant >= Variant.Unicode)) == true)
                for (var i = 0; i < Columns.Length; i++) if (Columns[i].Type.Variant >= Variant.Unicode) row[i] = row[i].Marked(FirebirdText.MarkOf(Columns[i].Type.Variant));
            return row;
        }
        var marks = _marks ??= Array.ConvertAll(Columns, c => MySqlText.MarkOf(c.Type));
        for (var i = 0; i < marks.Length; i++) row[i] = row[i].Marked(marks[i]);
        return row;
    }

    /// <summary>The columns that a user sees.</summary>
    public IEnumerable<ColumnDef> Shown => Columns.Where(c => !c.Hidden);
    public int Find(string name) => Array.FindIndex(Columns, c => Names.Equals(c.Name, name));
    public string FullName => $"{Schema}.{Name}";

    public static int ChooseRowId(ColumnDef[] columns, IndexDef[] indexes) =>
        Array.Find(indexes, i => i.Primary) is { Columns: [var only], Deferrable: false } && columns[only].Type.IsInteger ? only : -1;

    // Bound defaults, checks and generated columns. Records copy fields, so a changed definition must start without them.
    private TableRules? _rules;
    public TableRules Rules(Root root) => _rules ??= new TableRules(this, root);

    private TriggerSet? _fires;
    public TriggerSet Fires(Root root) => _fires ??= new TriggerSet(this, root);

    private Func<SqlValue[], bool>?[]? _filters;
    /// <summary>Tells whether a row meets the condition of an index; null for an index without one.</summary>
    public Func<SqlValue[], bool>? Filter(int index) => (_filters ??= Array.ConvertAll(Indexes, i => i.Filter == null ? null : TableRules.Test(this, i.Filter)))[index];

    private TableDef(TableDef other)
    {
        (Id, Schema, Name, Columns) = (other.Id, other.Schema, other.Name, other.Columns);
        (Indexes, Checks, Foreign, RowIdColumn, Dialect) = (other.Indexes, other.Checks, other.Foreign, other.RowIdColumn, other.Dialect);
        (Materialized, Triggers, OnCommit, Comment, Collation, ReadOnly) = (other.Materialized, other.Triggers, other.OnCommit, other.Comment, other.Collation, other.ReadOnly);
    }
}

internal sealed record ViewDef(string Schema, string Name, string[]? Columns, string Sql)
{
    /// <summary>Where names without a schema are looked for, if not in the schema of the view.</summary>
    public string? Path { get; init; }
    /// <summary>In Oracle, CHECK if changes must stay visible, or READ if there can be none, and the name of that constraint.</summary>
    public string? Check { get; init; }
    public string? CheckName { get; init; }
    public string? Comment { get; init; }
    public TriggerDef[] Triggers { get; init; } = [];
    // With its text, since a changed copy gets this too. One object, so that other threads see all of it or nothing.
    private Tuple<string, Query>? _query;
    public Query Query(Dialect dialect) => _query is { } q && q.Item1 == Sql ? q.Item2 : (_query = Tuple.Create(Sql, Parser.ParseQuery(Sql, dialect))).Item2;
}

internal sealed record TriggerDef(string Name, TriggerTime Time, TriggerEvent Events, bool Row, string Schema, string Function)
{
    public string[] Arguments { get; init; } = [];
    /// <summary>The columns of UPDATE OF.</summary>
    public string[] Columns { get; init; } = [];
    public string? When { get; init; }
    /// <summary>The names under which the function reads all rows that changed.</summary>
    public string? OldTable { get; init; }
    public string? NewTable { get; init; }
    public bool Constraint { get; init; }
    public bool Deferrable { get; init; }
    public bool Deferred { get; init; }
    public bool Disabled { get; init; }
    /// <summary>In MySQL, what it runs. Such triggers fire in their order.</summary>
    public ProgramDef? Program { get; init; }
}

/// <summary>A procedure, function or trigger of MySQL: its text from the word PROCEDURE on, and the sql_mode that it was made with.</summary>
internal sealed record ProgramDef(string Schema, string Name, char Kind, string Sql, string Mode)
{
    public required string Comment { get; init; }
    public required string Access { get; init; }
    public required bool AsInvoker { get; init; }

    private MyProgram? _parsed;
    public MyProgram Parsed => _parsed ??= Parser.ParseProgram(Sql, Dialect.MySqlServer);
    /// <summary>As its table has it.</summary>
    public TriggerDef AsTrigger() => new(Name, Parsed.Time, Parsed.Event, true, Schema, "") { Program = this };
    public static string Key(char kind, string name) => $"\0{kind}:{name}";

    // Whether running it can change data, also by what it calls
    private Tuple<Catalog, bool>? _writes;
    public bool Writes(Catalog catalog)
    {
        if (_writes is { } known && known.Item1 == catalog) return known.Item2;
        var writes = Any(this, catalog, []);
        _writes = Tuple.Create(catalog, writes);
        return writes;

        static bool Any(ProgramDef p, Catalog catalog, HashSet<ProgramDef> seen) =>
            seen.Add(p) && (p.Parsed.Writes || Array.Exists(p.Parsed.Called, k => catalog.Program(k.Name.Schema ?? p.Schema, k.Name.Name, k.Kind) is { } other && Any(other, catalog, seen)));
    }

    public bool Equals(ProgramDef? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>A function or procedure of PostgreSQL is kept as the statement that made it.</summary>
internal sealed record RoutineDef(string Schema, string Name, string Sql)
{
    /// <summary>Where names without a schema in its head were looked for.</summary>
    public string Path { get; init; } = "public";

    private CreateRoutineStatement? _head;
    public CreateRoutineStatement Head => _head ??= Parser.ParseRoutine(Sql, Dialect.PostgreSql);
    private RoutineBody? _body;
    public RoutineBody Body => _body ??= Parser.ParseBody(Head, Dialect.PostgreSql);
    private Routine? _known;
    /// <summary>With its types as the catalog knows them.</summary>
    public Routine In(Root root) => _known is { } r && r.IsOf(root) ? r : _known = new Routine(this, root);

    private RoutineDef(RoutineDef other) => (Schema, Name, Sql, Path) = (other.Schema, other.Name, other.Sql, other.Path);
}

/// <summary>
/// What DuckDB knows besides tables, views and sequences: types (Y) and macros (M, and F for those with rows), with their text. For everything else,
/// by the kinds T, V, I, S, N and G, there is one of these too, with its comment, the number of its creation, and for a table the types it uses.
/// In Firebird, these are exceptions (X) with their messages, collations (L), comments (C), and for views (V) and sequences (G) the order of their creation.
/// </summary>
internal sealed record DuckDef(string Schema, char Kind, string Name, string Sql, string? Comment, long Made)
{
    public static string Key(char kind, string name) => $"\0{kind}:{name}";

    private SqlType? _type;
    public SqlType Type => _type ??= Parser.ParseType(Sql, Dialect.DuckDbServer);
    private DuckMacro[]? _forms;
    public DuckMacro[] Forms => _forms ??= Parser.ParseMacros(Sql, Dialect.DuckDbServer).Forms;

    private DuckDef(DuckDef other) => (Schema, Kind, Name, Sql, Comment, Made) = (other.Schema, other.Kind, other.Name, other.Sql, other.Comment, other.Made);
}

/// <summary>All functions and procedures with one name.</summary>
internal sealed record RoutineSet(string Schema, string Name, RoutineDef[] All);

/// <summary>Another name for something. Those for everybody are in the schema PUBLIC.</summary>
internal sealed record SynonymDef(string Schema, string Name, string Target, string TargetName);

/// <summary>A type with fewer values than the one it is made of. In its checks, VALUE is the value.</summary>
internal sealed record DomainDef(string Schema, string Name, SqlType Type, bool NotNull, string? Default, CheckDef[] Checks)
{
    /// <summary>In Firebird, its character set.</summary>
    public string? Charset { get; init; }
}

/// <summary>A procedure is kept as the statement that made it.</summary>
internal sealed record ProcedureDef(string Schema, string Name, string Sql)
{
    private Procedure? _parsed;
    public Procedure Parsed => _parsed ??= Parser.ParseProcedure(Sql, Dialect.SqlServer);
}

internal sealed record SequenceDef(string Schema, string Name, SqlType Type, long Start, long Increment, long Min, long Max, bool Cycle, SequenceState State)
{
    public long Take() => State.Take(Increment, Min, Max, Cycle, Name);
    /// <summary>The column it goes away with.</summary>
    public (int Table, string Column)? Owner { get; init; }
}

/// <summary>
/// The position of a sequence or identity column. It is shared by all versions of the database: a rollback does not return numbers.
/// </summary>
internal sealed class SequenceState(long next)
{
    private readonly Lock _lock = new();
    private long _next = next;
    private bool _exhausted;

    public long Next { get { lock (_lock) return _next; } }
    public bool Exhausted { get { lock (_lock) return _exhausted; } }

    public long Take(long increment, long min, long max, bool cycle, string name)
    {
        lock (_lock)
        {
            if (_exhausted || _next < min || _next > max)
            {
                if (!cycle) throw Err.Make("2200H", $"Sequence \"{name}\" has no more values.");
                _next = increment > 0 ? min : max;
                _exhausted = false;
            }
            var v = _next;
            if (increment > 0 ? v > long.MaxValue - increment : v < long.MinValue - increment) _exhausted = true;
            else _next = v + increment;
            return v;
        }
    }

    /// <summary>Makes sure that a value given by hand is not handed out later.</summary>
    public void Pass(long value, long increment)
    {
        lock (_lock)
        {
            if (increment > 0 ? value < _next : value > _next) return;
            if (increment > 0 ? value > long.MaxValue - increment : value < long.MinValue - increment) { _exhausted = true; return; }
            // Stay on the numbers that the sequence would produce
            var steps = (value - _next) / increment + 1;
            _next += steps * increment;
        }
    }

    /// <summary>A number as a sequence knows it, also if its column has no sign.</summary>
    public static long Whole(in SqlValue v) => v.Kind == Kind.Decimal ? (long)Math.Min(v.AsDecimal, long.MaxValue) : v.Bits;

    /// <summary>Goes that far, without any limits.</summary>
    public long Move(long step) { lock (_lock) return _next = unchecked(_next + step); }
    public void Restart(long value) { lock (_lock) (_next, _exhausted) = (value, false); }
    public void Restore(long next, bool exhausted) { lock (_lock) (_next, _exhausted) = (next, exhausted); }
    public SequenceState Copy() { lock (_lock) return new SequenceState(_next) { _exhausted = _exhausted }; }
}

/// <summary>All definitions. Never changed: each DDL statement makes a new one, and plans hold on to the one they were made for.</summary>
internal sealed class Catalog
{
    public const string Information = "INFORMATION_SCHEMA";

    private readonly Dictionary<(string, string), object> _objects;
    public IReadOnlyCollection<string> Schemas { get; }
    public int NextTableId { get; }
    public Dialect Dialect { get; }
    // In MySQL, the name of the database, which is that of its first schema. It is not in the file.
    private readonly string? _called;
    /// <summary>The name of the database, if it counts in names.</summary>
    public string? Called => _called;

    private Catalog(Dialect dialect, Dictionary<(string, string), object> objects, IReadOnlyCollection<string> schemas, int nextTableId, string? called = null)
    {
        _called = called;
        Dialect = dialect;
        _objects = objects;
        Schemas = schemas;
        NextTableId = nextTableId;
    }

    public static Catalog Empty(Dialect dialect) => new(dialect, new(new NamePairs(dialect.Names, null, "")), [dialect.DefaultSchema], 0);

    /// <summary>The same definitions in a database with a name.</summary>
    public Catalog Named(string name) => name == _called ? this : new(Dialect, new(_objects, new NamePairs(Dialect.Names, name, Dialect.DefaultSchema)), Schemas, NextTableId, name);
    /// <summary>The name of a schema for users.</summary>
    public string Shown(string schema) => _called != null && schema == Dialect.DefaultSchema ? _called : schema;
    public bool SameSchema(string? a, string? b) => Dialect.Same(Real(a), Real(b));
    private string? Real(string? schema) => _called != null && schema != null && Dialect.Same(schema, _called) ? Dialect.DefaultSchema : schema;

    private sealed class NamePairs(StringComparer names, string? called, string first) : IEqualityComparer<(string Schema, string Name)>
    {
        public bool Equals((string Schema, string Name) x, (string Schema, string Name) y) => names.Equals(x.Name, y.Name) && names.Equals(Real(x.Schema), Real(y.Schema));
        public int GetHashCode((string Schema, string Name) x) => HashCode.Combine(names.GetHashCode(Real(x.Schema)), names.GetHashCode(x.Name));
        private string Real(string schema) => called != null && names.Equals(schema, called) ? first : schema;
    }

    /// <summary>The name of a schema as it was created; null if there is none.</summary>
    public string? Schema(string name) => Schemas.FirstOrDefault(s => Dialect.Same(s, Real(name)));
    public bool IsInformation(string schema) => Dialect.LowerNames ? schema == "information_schema" : Dialect.Same(schema, Information);

    public bool IsEmpty => _objects.Count == 0 && Schemas.Count == 1;
    public object? Find(string schema, string name) => _objects.GetValueOrDefault((schema, name));
    /// <summary>Types have names of their own, next to those of tables.</summary>
    public static string TypeName(string name) => "\0type:" + name;
    public object? FindType(string schema, string name) => Find(schema, TypeName(name));
    public IEnumerable<EnumDef> Enums => _objects.Values.OfType<EnumDef>().OrderBy(e => (e.Schema, e.Name));
    public IEnumerable<DomainDef> Domains => _objects.Values.OfType<DomainDef>().OrderBy(d => (d.Schema, d.Name));
    public IEnumerable<TableDef> Tables => _objects.Values.OfType<TableDef>().OrderBy(t => t.Id);
    public IEnumerable<ViewDef> Views => _objects.Values.OfType<ViewDef>().OrderBy(v => (v.Schema, v.Name));
    public IEnumerable<SynonymDef> Synonyms => _objects.Values.OfType<SynonymDef>().OrderBy(s => (s.Schema, s.Name));
    /// <summary>Programs of Oracle.</summary>
    public IEnumerable<UnitDef> Units => _objects.Values.OfType<UnitDef>().OrderBy(u => (u.Schema, u.Name, u.Kind));
    private bool? _hasUnits;
    public bool HasUnits => _hasUnits ??= _objects.Values.Any(o => o is UnitDef);
    private PsLibrary? _library;
    /// <summary>The programs made ready to run.</summary>
    public PsLibrary Library => _library ?? Interlocked.CompareExchange(ref _library, new PsLibrary(this), null) ?? _library;
    /// <summary>A name as it stands in SQL.</summary>
    public static string Quoted(string name) => name.All(ch => ch is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '$' or '#') && char.IsLetter(name[0]) ? name : $"\"{name}\"";
    private bool? _hasSessionTables;
    /// <summary>Whether there are tables whose rows each session has for itself.</summary>
    public bool HasSessionTables => _hasSessionTables ??= _objects.Values.Any(o => o is TableDef { Materialized: null, OnCommit: not null });
    private bool? _refreshes;
    public bool Refreshes => _refreshes ??= _objects.Values.Any(o => o is TableDef { Materialized: not null, OnCommit: "REFRESH" });
    public IEnumerable<SequenceDef> Sequences => _objects.Values.OfType<SequenceDef>().OrderBy(s => (s.Schema, s.Name));

    /// <summary>Functions have names of their own as well.</summary>
    public static string RoutineName(string name) => "\0f:" + name;
    public RoutineDef[] Routines(string schema, string name) => HasRoutines ? (Find(schema, RoutineName(name)) as RoutineSet)?.All ?? [] : [];
    private bool? _hasRoutines;
    public bool HasRoutines => _hasRoutines ??= _objects.Values.Any(o => o is RoutineSet);
    public IEnumerable<RoutineDef> AllRoutines => _objects.Values.OfType<RoutineSet>().OrderBy(r => (r.Schema, r.Name)).SelectMany(r => r.All);

    /// <summary>In DuckDB and Firebird, a sequence can have the name of a table.</summary>
    public string SequenceName(string name) => Dialect.Duck || Dialect.Firebird ? "\0q:" + name : name;
    public DuckDef? Duck(char kind, string schema, string name) => Find(schema, DuckDef.Key(kind, name)) as DuckDef;
    public IEnumerable<DuckDef> Ducks(char kind) => _objects.Values.OfType<DuckDef>().Where(d => d.Kind == kind).OrderBy(d => d.Made);
    private long? _lastMade;
    public long LastMade => _lastMade ??= _objects.Values.OfType<DuckDef>().Select(d => d.Made).DefaultIfEmpty().Max();
    private bool? _hasMacros;
    public bool HasMacros => _hasMacros ??= _objects.Values.Any(o => o is DuckDef { Kind: 'M' });
    private bool? _hasTriggers;
    public bool HasDuckTriggers => _hasTriggers ??= _objects.Values.Any(o => o is TableDef { Triggers.Length: > 0 });

    public ProgramDef? Program(string schema, string name, char kind) => Find(schema, ProgramDef.Key(kind, name)) as ProgramDef;
    public IEnumerable<ProgramDef> Programs => _objects.Values.OfType<ProgramDef>().OrderBy(p => (p.Schema, p.Kind, p.Name));

    public IEnumerable<ProcedureDef> Procedures => _objects.Values.OfType<ProcedureDef>().OrderBy(p => (p.Schema, p.Name));

    /// <summary>Everything in a schema, with the kind that DROP knows it by.</summary>
    public IEnumerable<(string Kind, string Name)> InSchema(string schema) => _objects.Where(o => Dialect.Same(o.Key.Item1, schema)).Select(o => o.Value switch
    {
        TableDef t => (t.Materialized != null ? "MATERIALIZED VIEW" : "TABLE", o.Key.Item2), ViewDef => ("VIEW", o.Key.Item2), SequenceDef => ("SEQUENCE", o.Key.Item2), SynonymDef => ("SYNONYM", o.Key.Item2),
        UnitDef u => (u.Kind, u.Name), EnumDef e => ("TYPE", e.Name), DomainDef d => ("TYPE", d.Name), RoutineSet r => ("ROUTINE", r.Name), _ => ("", o.Key.Item2)
    });

    /// <summary>What is in a schema, under the names it has here.</summary>
    public List<(string Key, object Definition)> Keys(string schema) => [.. _objects.Where(o => Dialect.Same(o.Key.Item1, schema)).Select(o => (o.Key.Item2, o.Value))];

    private Dictionary<int, TableDef>? _byId;
    public TableDef Table(int id) => (_byId ??= Tables.ToDictionary(t => t.Id))[id];

    private Dictionary<int, List<(TableDef Table, ForeignDef Key)>>? _references;
    /// <summary>The foreign keys that point to a table.</summary>
    public List<(TableDef Table, ForeignDef Key)> ReferencesTo(int id)
    {
        if (_references == null)
        {
            var map = new Dictionary<int, List<(TableDef, ForeignDef)>>();
            foreach (var t in Tables)
                foreach (var f in t.Foreign)
                {
                    if (!map.TryGetValue(f.Target, out var list)) map[f.Target] = list = [];
                    list.Add((t, f));
                }
            _references = map;
        }
        return _references.GetValueOrDefault(id) ?? [];
    }

    public Catalog With(string schema, string name, object definition) =>
        new(Dialect, new(_objects, _objects.Comparer) { [(schema, name)] = definition }, Schemas, definition is TableDef t ? Math.Max(NextTableId, Root.At(t.Id) + 1) : NextTableId, _called);

    public Catalog Without(string schema, string name)
    {
        var objects = new Dictionary<(string, string), object>(_objects, _objects.Comparer);
        objects.Remove((schema, name));
        return new(Dialect, objects, Schemas, NextTableId, _called);
    }

    public Catalog WithSchema(string name) => new(Dialect, _objects, [.. Schemas, name], NextTableId, _called);
    public Catalog WithoutSchema(string name) => new(Dialect, _objects, [.. Schemas.Where(s => !Dialect.Same(s, name))], NextTableId, _called);
}
