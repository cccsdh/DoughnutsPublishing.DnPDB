namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// Definitions of DuckDB. Its constraints have no names of their own, so here the name is their number in the order of the definition,
/// with an i behind it for a key that was written at its column. NOT NULL has such a number too, in the place for the name of a default.
/// </summary>
internal sealed partial class Ddl
{
    private static readonly Dictionary<char, string> Words = new() { ['T'] = "Table", ['V'] = "View", ['S'] = "Sequence", ['I'] = "Index", ['Y'] = "Type", ['N'] = "Schema", ['M'] = "Macro Function", ['F'] = "Table Macro Function" };

    private int? RunDuck(Statement s)
    {
        if (temporary == null && IsTemporaryDuck(s)) return RunTemporaryDuck(s);
        switch (s)
        {
            case CreateSchemaStatement x: CreateSchemaDuck(x); return 0;
            case CreateTableStatement x: return CreateTableDuck(x);
            case CreateViewStatement x: CreateViewDuck(x); return 0;
            case CreateIndexStatement x: CreateIndexDuck(x); return 0;
            case CreateSequenceStatement x: CreateSequenceDuck(x); return 0;
            case CreateDuckStatement { Kind: 'Y' } x: CreateTypeDuck(x); return 0;
            case CreateDuckStatement x: CreateMacroDuck(x); return 0;
            case CreateDuckTriggerStatement x: CreateTriggerDuck(x); return 0;
            case CommentDuckStatement x: CommentDuck(x); return 0;
            case DropStatement x: DropDuck(x); return 0;
            case RenameStatement x: RenameDuck(x); return 0;
            case AlterSequenceStatement x:
                if (SequenceDuck(x.Name) == null) { if (x.IfExists) return 0; throw Missing('S', x.Name); }
                if (FindDuck<TableDef>(x.Owner!.Value.Table) == null) throw Err.Make("42P01", $"Catalog Error: CatalogElement \"{x.Owner.Value.Table.Schema ?? "main"}.{x.Owner.Value.Table.Name}\" does not exist!");
                return 0;
            case AlterTableStatement x:
                if (FindDuck<TableDef>(x.Name) is not { } t) { if (x.IfExists) return 0; throw Missing('T', x.Name); }
                foreach (var a in x.Actions) AlterDuck(t, a);
                return 0;
            default: return null;
        }
    }

    // ---- Temporary things live in a catalog of the session, which DuckDB calls temp

    // Statements that say TEMPORARY mean the catalog of the session, also while another database is in use
    private bool _ownDuck;

    /// <summary>Where a name belongs in attached databases; null if it is not in one.</summary>
    private string[]? AttachedDuck(ObjectName n) => _ownDuck ? null : DuckNames.Places(temporary != null ? Catalog : c.Root.Temporary?.Catalog, c.Root.Catalog, c.Session.Schema, n);

    private bool IsAttachedDuck(Statement s)
    {
        if (c.Root.Temporary == null) return false;
        ObjectName? target = s switch
        {
            CreateSchemaStatement x => new("main", "") { Database = x.Database ?? DuckNames.Split(c.Session.Schema).Database ?? "" }, DropStatement { Kind: "SCHEMA" } x => new("main", "") { Database = x.Name.Schema ?? DuckNames.Split(c.Session.Schema).Database ?? "" },
            CreateTableStatement x => x.Name, CreateViewStatement x => x.Name, CreateSequenceStatement x => x.Name, CreateDuckStatement x => x.Name, CreateIndexStatement x => x.Table, AlterTableStatement x => x.Name,
            TruncateStatement x => x.Table, CreateDuckTriggerStatement x => x.Table, RenameStatement x => x.Name, DropStatement x => x.On ?? x.Name, AlterSequenceStatement x => x.Name, CommentDuckStatement x => x.Name, _ => null
        };
        if (target == null || AttachedDuck(target) is not [var place, ..]) return false;
        c.Session.NeedsWritable(place);
        return true;
    }

    private bool IsTemporaryDuck(Statement s)
    {
        switch (s)
        {
            case CreateTableStatement { OwnSession: true } or CreateViewStatement { OwnSession: true } or CreateSequenceStatement { OwnSession: true } or CreateDuckStatement { OwnSession: true }: return true;
            case CreateTableStatement x when IsTemp(x.Name): throw Err.Make("42601", "Parser Error: Only TEMPORARY table names can use the \"temp\" catalog");
            case CreateViewStatement or CreateSequenceStatement or CreateDuckStatement: return IsAttachedDuck(s);
        }
        if (c.Root.Temporary?.Catalog is not { } own) return false;
        if (IsAttachedDuck(s)) return true;
        return s switch
        {
            CreateIndexStatement x => Has(x.Table), AlterTableStatement x => Has(x.Name), TruncateStatement x => Has(x.Table), CreateDuckTriggerStatement x => Has(x.Table), RenameStatement x => Has(x.Name),
            DropStatement { On: { } on } => Has(on), DropStatement { Kind: "TABLE" or "VIEW" } x => Has(x.Name), DropStatement { Kind: "SEQUENCE" } x => Has(x.Name, 'S'), DropStatement { Kind: "TYPE" } x => Has(x.Name, 'Y'),
            DropStatement { Kind: "INDEX" } x => Has(x.Name, 'I'), DropStatement { Kind: "MACRO" } x => Has(x.Name, 'M') || Has(x.Name, 'F'), DropStatement { Kind: "MACRO TABLE" } x => Has(x.Name, 'F'),
            CommentDuckStatement x => x.Kind switch { "TABLE" or "VIEW" or "COLUMN" => Has(x.Name), "INDEX" => Has(x.Name, 'I'), "SEQUENCE" => Has(x.Name, 'S'), "TYPE" => Has(x.Name, 'Y'), "MACRO" => Has(x.Name, 'M'), "MACRO TABLE" => Has(x.Name, 'F'), _ => false },
            _ => false
        };

        bool IsTemp(ObjectName n) => Same(n.Database ?? n.Schema, "temp");
        bool Has(ObjectName n, char kind = '\0') => (n.Schema == null || IsTemp(n)) && own.Find("main", kind == '\0' ? n.Name : DuckDef.Key(kind, n.Name)) != null;
    }

    private int RunTemporaryDuck(Statement s)
    {
        var at = new Ctx { Root = _root, Session = c.Session, Params = c.Params, Types = c.Types, Rows = [], Cache = [], Now = c.Now, Cancel = c.Cancel, Deadline = c.Deadline };
        var (own, rows) = new Ddl(at, (_root.Temporary ?? Root.Empty(Catalog.Dialect)).Inside(_root.With(null))) { _ownDuck = s is CreateTableStatement { OwnSession: true } or CreateViewStatement { OwnSession: true } or CreateSequenceStatement { OwnSession: true } or CreateDuckStatement { OwnSession: true } }.Run(s);
        _root = _root.With(own.Inside(null));
        return rows;
    }

    // ---- Names

    private string SchemaDuck(ObjectName n)
    {
        if (temporary != null && AttachedDuck(n) is { } places)
            return places.Select(Catalog.Schema).FirstOrDefault(p => p != null) ?? throw Err.Make("3F000", $"Catalog Error: Schema with name {DuckNames.Shown(places[0])} does not exist!");
        if (temporary != null) return n.Schema == null || Same(n.Database ?? n.Schema, "temp") ? "main" : throw Err.Make("42601", "Parser Error: TEMPORARY table names can *only* use the \"temp\" catalog");
        if (n.Database != null && !Same(n.Database, Catalog.Called)) throw Err.Make("3F000", $"Catalog Error: Schema with name {n.Database} does not exist!");
        return Catalog.Schema(n.Schema ?? c.Session.Schema) ?? throw Err.Make("3F000", $"Catalog Error: Schema with name {n.Schema} does not exist!");
    }

    // The schemas in which a name can be
    private string[] PlacesDuck(ObjectName n) =>
        temporary != null && AttachedDuck(n) is { } places ? n.Schema == null ? ["main", .. places] : places :
        temporary != null ? n.Schema == null || Same(n.Database ?? n.Schema, "temp") ? ["main"] : [] :
        n.Database != null && !Same(n.Database, Catalog.Called) ? [] : n.Schema != null ? [n.Schema] : [c.Session.Schema, "main"];

    private object? AnyDuck(ObjectName n, Func<string, string> key) => PlacesDuck(n).Select(s => Catalog.Find(s, key(n.Name))).FirstOrDefault(o => o != null);
    private T? FindDuck<T>(ObjectName n) where T : class => AnyDuck(n, x => x) as T;
    private SequenceDef? SequenceDuck(ObjectName n) => AnyDuck(n, Catalog.SequenceName) as SequenceDef;
    private DuckDef? NoteDuck(char kind, ObjectName n) => AnyDuck(n, x => DuckDef.Key(kind, x)) as DuckDef;
    private TableDef TableDuck(ObjectName n) => FindDuck<TableDef>(n) ?? throw Missing('T', n);

    private DnpDbException Missing(char kind, ObjectName n) => Err.Make(kind switch { 'T' or 'V' => "42P01", 'N' => "3F000", 'M' or 'F' => "42883", _ => "42704" },
        n.Schema != null && kind != 'N' && Catalog.Schema(n.Schema) == null ? $"Catalog Error: {Words[kind]} with name \"{n}\" does not exist because schema \"{n.Schema}\" does not exist." : $"Catalog Error: {Words[kind]} with name {n.Name} does not exist!");

    private static DnpDbException Exists(char kind, string name) => Err.Make(kind is 'T' or 'V' ? "42P07" : "42710", $"Catalog Error: {Words[kind]} with name \"{DuckNames.Shown(name)}\" already exists!");
    private static DnpDbException Needed(string verb, string name) => Err.Make("2BP01", $"Dependency Error: Cannot {verb} entry \"{name}\" because there are entries that depend on it.");

    // What is known besides the definition: see DuckDef
    private void Note(char kind, string schema, string name, string sql = "", string? comment = null, long? made = null) =>
        _root = _root.WithCatalog(Catalog.With(schema, DuckDef.Key(kind, name), new DuckDef(schema, kind, name, sql, comment, made ?? Catalog.LastMade + 1)));
    private void Forget(char kind, string schema, string name) => _root = _root.WithCatalog(Catalog.Without(schema, DuckDef.Key(kind, name)));
    private void Renamed(char kind, string schema, string from, string to)
    {
        if (Catalog.Duck(kind, schema, from) is not { } note) return;
        Forget(kind, schema, from);
        Note(kind, schema, to, note.Sql, note.Comment, note.Made);
    }

    /// <summary>Whether a table or view can be made. What it replaces goes away.</summary>
    private bool FreeDuck(char kind, string schema, string name, bool ifNotExists, bool replace)
    {
        if (Catalog.Find(schema, name) is not { } there) return true;
        var is_ = there is TableDef ? 'T' : 'V';
        if (ifNotExists) return false;
        if (!replace) throw Exists(is_, there is TableDef t ? t.Name : ((ViewDef)there).Name);
        if (is_ != kind) throw Err.Make("42809", $"Catalog Error: Existing object \"{name}\" is of type {Words[is_]}, trying to replace with type {Words[kind]}");
        if (there is TableDef old) DropTableDuck(old);
        else _root = _root.WithCatalog(Catalog.Without(schema, name));
        return true;
    }

    private bool FreeNote(char kind, string schema, string name, bool ifNotExists, bool replace) =>
        Catalog.Duck(kind, schema, name) is not { } there || (ifNotExists ? false : replace ? true : throw Exists(kind, there.Name));

    private void CreateSchemaDuck(CreateSchemaStatement s)
    {
        if (temporary != null) s = new(DuckNames.Join(s.Database ?? DuckNames.Split(c.Session.Schema).Database!, s.Name), s.IfNotExists);
        else if (s.Database != null && !Same(s.Database, Catalog.Called)) throw Err.Make("3F000", $"Binder Error: Catalog \"{s.Database}\" does not exist!");
        if (Catalog.Schema(s.Name) != null) { if (s.IfNotExists) return; throw Exists('N', s.Name); }
        if (Same(s.Name, "pg_catalog") || Catalog.IsInformation(s.Name)) throw Exists('N', s.Name);
        _root = _root.WithCatalog(Catalog.WithSchema(s.Name));
        Note('N', s.Name, s.Name);
    }

    // ---- CREATE TABLE

    private static IEnumerable<string> ColumnsIn(Expr e) => e is ColumnExpr c ? [c.Name] : e.Kids.SelectMany(ColumnsIn);

    private SqlType KnownDuck(SqlType t) => new Binder(_root, c.Session.SearchPath, [], false).KnownDuck(t);

    // The types of its own that a column uses, for DROP TYPE
    private IEnumerable<string> TypesIn(SqlType t) => t.Wanted is { } w ? NoteOfType(w.Name) is { } d ? [$"{d.Schema}.{d.Name}"] : []
        : t.Element is { } e && t.Code == SqlTypeCode.Array && !DuckDbText.IsNested(t) ? TypesIn(e) : (t.Fields ?? []).SelectMany(f => TypesIn(f.Type));
    private DuckDef? NoteOfType(ObjectName n) => NoteDuck('Y', n);

    // A name that was given stands behind it, for DROP CONSTRAINT
    private static string Order(int n, bool inline = false, string? name = null) => $"{n:0000}{(inline ? "i" : "")}{(name == null ? "" : ":" + name)}";
    // The statement itself is kept for the next time, and stays as it is
    private static ConstraintSpec Numbered(ConstraintSpec k, int n, bool inline = false) => k with { Name = Order(n, inline, k.Name) };
    private static bool IsInline(string order) => order.Length > 4 && order[4] == 'i';
    private static int LastOrder(TableDef t) => t.Indexes.Where(i => i.Constraint).Select(i => i.Name).Concat(t.Checks.Select(k => k.Name)).Concat(t.Foreign.Select(f => f.Name)).Concat(t.Columns.Select(x => x.DefaultName).OfType<string>())
        .Select(n => int.TryParse(n.AsSpan(0, Math.Min(4, n.Length)), out var k) ? k : -1).DefaultIfEmpty(-1).Max();

    private int CreateTableDuck(CreateTableStatement s)
    {
        var schema = SchemaDuck(s.Name);
        if (s.As == null)
        {
            foreach (var x in s.Columns) if (s.Columns.Find(o => Same(o.Name, x.Name)) is { } twin && !ReferenceEquals(twin, x)) throw Err.Make("42701", $"Catalog Error: Column with name \"{x.Name}\" already exists!");
            if (s.Columns.SelectMany(x => x.Constraints).Concat(s.Constraints).Count(k => k is KeySpec { Primary: true }) > 1) throw Err.Make("42P16", $"Parser Error: table \"{s.Name.Name}\" has more than one primary key");
        }
        var (source, rows) = s.As == null ? (null, null) : SelectedDuck(s);
        if (!FreeDuck('T', schema, s.Name.Name, s.IfNotExists, s.Replace)) return 0;
        if (source != null)
        {
            var made = new TableDef(NewId, schema, s.Name.Name, source) { Dialect = Catalog.Dialect };
            Fill(made, rows!);
            Note('T', schema, s.Name.Name);
            return rows!.Count;
        }
        var t = new TableDef(NewId, schema, s.Name.Name, []) { Dialect = Catalog.Dialect };
        t = WithColumnsDuck(t, s.Columns);
        var order = 0;
        var foreign = new List<ForeignSpec>();
        foreach (var (x, at) in s.Columns.Select((x, i) => (x, i)))
            foreach (var given in x.Constraints.OrderBy(k => k is CheckSpec ? 0 : 1))
            {
                if (given is NotNullSpec) { if (t.Columns[at].DefaultName == null) t.Columns[at] = t.Columns[at] with { Nullable = false, DefaultName = Order(order++) }; continue; }
                var k = Numbered(given, order++, given is KeySpec);
                if (k is ForeignSpec f) foreign.Add(f); else t = WithDuck(t, k);
            }
        foreach (var given in s.Constraints)
        {
            var k = Numbered(given, order++);
            if (k is ForeignSpec f) foreign.Add(f); else t = WithDuck(t, k);
        }
        // A primary key is NOT NULL, which shows behind everything else
        t = t with { Columns = [.. t.Columns.Select(x => x.Nullable || x.DefaultName != null ? x : x with { DefaultName = Order(order++) })] };
        t = Keyed(t);
        foreach (var f in foreign) t = WithDuck(t, f);
        if (t.Columns.Count(x => x.Identity != null) > 1) throw Err.Make("42P16", "Binder Error: A table can have only one identity column");
        Put(t, token => new TableData(t, token, t.IdentityColumn >= 0 ? new SequenceState(t.Columns[t.IdentityColumn].Identity!.Start) : null));
        t.Rules(_root);
        Note('T', schema, s.Name.Name, string.Join('\n', s.Columns.SelectMany(x => TypesIn(x.Type)).Distinct()));
        return 0;
    }

    private (ColumnDef[], List<SqlValue[]>) SelectedDuck(CreateTableStatement s)
    {
        var b = new Binder(c.Root, c.Session.SearchPath, c.Types, false) { Ask = c.Session.Asking(c.Root, c.Params, c.Deadline, c.Cancel), Sorting = c.Session.SortingDuck };
        var q = b.Query(s.As!, null, null);
        if (s.AsColumns != null && s.AsColumns.Count > q.Cols.Length) throw Err.Make("42601", "Binder Error: Target table has more column names than query result.");
        string[] names = DistinctNames([.. q.Cols.Select((x, i) => s.AsColumns?.ElementAtOrDefault(i) ?? x.Name)], s.AsColumns != null);
        var columns = q.Cols.Select((x, i) => new ColumnDef(names[i], DuckDbText.Plain(x.Type))).ToArray();
        return (columns, s.WithData ? Read(b, q, columns) : []);
    }

    // a, a_1, a_2
    private string[] DistinctNames(string[] names, bool given)
    {
        var seen = new Dictionary<string, int>(Names);
        for (var i = 0; i < names.Length; i++)
        {
            if (!seen.TryGetValue(names[i], out var n)) { seen[names[i]] = 0; continue; }
            if (given) throw Err.Make("42701", $"Catalog Error: Column with name \"{names[i]}\" already exists!");
            seen[names[i]] = ++n;
            names[i] = $"{names[i]}_{n}";
        }
        return names;
    }

    // Adds the columns, with the types of those that only have an expression
    private TableDef WithColumnsDuck(TableDef t, List<ColumnSpec> specs)
    {
        var columns = new ColumnDef[specs.Count];
        var b = new Binder(_root, c.Session.SearchPath, [], false);
        for (var i = 0; i < columns.Length; i++)
        {
            var s = specs[i];
            if (s.Default != null)
            {
                NoSubquery(s.Default.E);
                try { b.Bind(s.Default.E, new Scope(null, null) { Place = "DEFAULT" }); }
                catch (DnpDbException ex) when (ex.SqlState == "42703") { throw Err.Make("42703", "Binder Error: DEFAULT value cannot contain column names"); }
            }
            columns[i] = new ColumnDef(s.Name, s.Type == SqlType.Null ? s.Type : b.KnownDuck(s.Type)) { Default = s.Default?.Sql, Generated = s.Generated?.Sql, Collation = s.Collation };
            if (s.Identity != null) columns[i] = columns[i] with { Identity = Identity(columns[i].Type, s.Identity, s.IdentityAlways), Nullable = false };
        }
        // Each expression can use others, in any order
        var waiting = Enumerable.Range(0, columns.Length).Where(i => specs[i].Generated != null).ToList();
        foreach (var i in waiting)
        {
            NoSubquery(specs[i].Generated!.E);
            if (ColumnsIn(specs[i].Generated!.E).FirstOrDefault(n => !specs.Exists(o => Same(o.Name, n))) is { } none) throw Err.Make("42703", $"Binder Error: Column \"{none}\" referenced by generated column does not exist");
        }
        while (waiting.Count > 0)
        {
            var ready = waiting.FindIndex(i => !ColumnsIn(specs[i].Generated!.E).Any(n => waiting.Exists(w => Same(specs[w].Name, n))));
            if (ready < 0) throw Err.Make("42P17", "Invalid Input Error: Circular dependency encountered when resolving generated column expressions");
            var at = waiting[ready];
            waiting.RemoveAt(ready);
            if (columns[at].Type.IsNull) columns[at] = columns[at] with { Type = TableRules.TypeOf(t with { Columns = [.. columns.Where((x, i) => !waiting.Contains(i) && i != at)] }, specs[at].Generated!.Sql, _root) };
        }
        return t with { Columns = [.. t.Columns, .. columns] };
    }

    private static int[] KeyColumns(TableDef t, List<string> names) => [.. names.Select(n => t.Find(n) is >= 0 and var i ? i : throw Err.Make("42703", $"Catalog Error: table \"{t.Name}\" does not have a column named \"{n}\""))];

    private TableDef WithDuck(TableDef t, ConstraintSpec s)
    {
        switch (s)
        {
            case KeySpec k:
            {
                var columns = KeyColumns(t, k.Columns);
                var text = $"{(k.Primary ? "PRIMARY KEY" : "UNIQUE")}({string.Join(", ", k.Columns.Select(n => DuckDbWriter.Name(n)))})";
                if (k.Primary && t.PrimaryKey != null) throw Err.Make("42P16", $"Catalog Error: table \"{t.Name}\" can have only one primary key: {text}");
                if (k.Primary) t = t with { Columns = [.. t.Columns.Select((x, i) => columns.Contains(i) ? x with { Nullable = false } : x)] };
                return t with { Indexes = [.. t.Indexes, new IndexDef(k.Name!, columns, true) { Constraint = true, Primary = k.Primary }] };
            }
            case CheckSpec k:
                NoSubquery(k.Condition.E);
                try { TableRules.TypeOf(t, k.Condition.Sql, _root); }
                catch (DnpDbException ex) when (ex.SqlState == "42703" && ColumnsIn(k.Condition.E).FirstOrDefault(n => t.Find(n) < 0) is { } none) { throw Err.Make("42703", $"Binder Error: Table does not contain column \"{none}\" referenced in check constraint!"); }
                return t with { Checks = [.. t.Checks, new CheckDef(k.Name!, k.Condition.Sql)] };
            case ForeignSpec f:
            {
                var own = f.Target.Schema == null && Same(f.Target.Name, t.Name);
                var target = own ? t : FindDuck<TableDef>(f.Target) ?? throw Missing('T', f.Target);
                if (!Same(target.Schema, t.Schema)) throw Err.Make("0A000", "Binder Error: Creating foreign keys across different schemas or catalogs is not supported");
                foreach (var n in f.Columns) if (t.Find(n) < 0) throw Err.Make("42703", $"Binder Error: column \"{n}\" named in key does not exist");
                const string failed = "Binder Error: Failed to create foreign key: ";
                if (f.TargetColumns == null && target.PrimaryKey == null) throw Err.Make("42830", $"{failed}there is no primary key for referenced table \"{target.Name}\"");
                foreach (var n in f.TargetColumns ?? []) if (target.Find(n) < 0) throw Err.Make("42703", $"{failed}referenced table \"{target.Name}\" does not have a column named \"{n}\"");
                var columns = KeyColumns(t, f.Columns);
                var targets = f.TargetColumns == null ? target.PrimaryKey!.Columns : KeyColumns(target, f.TargetColumns);
                if (targets.Length != columns.Length) throw Err.Make("42830", "Parser Error: The number of referencing and referenced columns for foreign keys must be the same");
                if (!Array.Exists(target.Indexes, i => i.Constraint && i.Columns.Length == targets.Length && i.Columns.All(targets.Contains)))
                    throw Err.Make("42830", $"{failed}referenced table \"{target.Name}\" does not have a primary key or unique constraint on the columns {string.Join(",", targets.Select(i => target.Columns[i].Name))}");
                for (var i = 0; i < columns.Length; i++)
                    if (t.Columns[columns[i]].Type is var a && target.Columns[targets[i]].Type is var b && DuckDbText.NameOf(a) != DuckDbText.NameOf(b))
                        throw Err.Make("42804", $"{failed}incompatible types between column \"{target.Columns[targets[i]].Name}\" (\"{DuckDbText.NameOf(b)}\") and column \"{t.Columns[columns[i]].Name}\" (\"{DuckDbText.NameOf(a)}\")");
                return t with { Foreign = [.. t.Foreign, new ForeignDef(f.Name!, columns, target.Id, targets, f.OnDelete, f.OnUpdate)] };
            }
            default: throw Err.Internal(s.GetType().Name);
        }
    }

    // ---- Views, indexes, sequences, types and macros

    private void CreateViewDuck(CreateViewStatement s)
    {
        var schema = SchemaDuck(s.Name);
        if (!s.Replace && !FreeDuck('V', schema, s.Name.Name, s.IfNotExists, false)) return;
        var q = new Binder(_root, temporary == null || DuckNames.Split(schema).Database != null ? schema : c.Session.SearchPath, [], false) { Ask = c.Session.Asking(c.Root, [], c.Deadline, c.Cancel) with { Run = null } }.Query(s.Query, null, null);
        if (s.Columns?.Count > q.Cols.Length) throw Err.Make("42601", "Binder Error: More VIEW aliases than columns in query result");
        FreeDuck('V', schema, s.Name.Name, false, s.Replace);
        string[] names = DistinctNames([.. q.Cols.Select((x, i) => s.Columns?.ElementAtOrDefault(i) ?? x.Name)], false);
        // A temporary view can use what is in the schema of the session
        _root = _root.WithCatalog(Catalog.With(schema, s.Name.Name, new ViewDef(schema, s.Name.Name, s.Columns == null ? null : [.. s.Columns], s.Sql)));
        Note('V', schema, s.Name.Name, string.Join('\n', [string.Join(", ", (s.Columns ?? []).Select(n => DuckDbWriter.Name(n))), .. q.Cols.Select((x, i) => names[i] + '\u0001' + DuckDbText.NameOf(DuckDbText.Plain(x.Type)))]));
    }

    private TableDef? OwnerDuck(string schema, string index) => Catalog.Tables.FirstOrDefault(t => Same(t.Schema, schema) && Array.Exists(t.Indexes, i => !i.Constraint && Same(i.Name, index)));

    private void CreateIndexDuck(CreateIndexStatement s)
    {
        var t = TableDuck(s.Table);
        if (s.Keys!.SelectMany(k => ColumnsIn(k.E.E)).FirstOrDefault(n => t.Find(n) < 0) is { } none) throw Err.Make("42703", $"Binder Error: Table \"{t.Name}\" does not have a column named \"{none}\"");
        if (!FreeNote('I', t.Schema, s.Name, s.IfNotExists, false)) return;
        var old = t;
        var columns = new List<int>();
        foreach (var k in s.Keys!)
        {
            if (k.E.E is ColumnExpr { Parts: [var name] })
            {
                columns.Add(t.Find(name));
                continue;
            }
            NoSubquery(k.E.E);
            var known = HiddenColumn(t, k.E.Sql);
            if (known >= 0) { columns.Add(known); continue; }
            columns.Add(t.Columns.Length);
            var at = 1;
            while (t.Find($"\u0001{at}") >= 0) at++;
            t = t with { Columns = [.. t.Columns, new ColumnDef($"\u0001{at}", TableRules.TypeOf(t, k.E.Sql, _root)) { Generated = k.E.Sql, Hidden = true }] };
        }
        WidenedDuck(old, t with { Indexes = [.. t.Indexes, new IndexDef(s.Name, [.. columns], s.Unique)] });
        Note('I', t.Schema, s.Name);
    }

    // The same rows, with the values of columns that were added at the end and have an expression
    private TableDef WidenedDuck(TableDef old, TableDef def)
    {
        var rules = def.Rules(_root);
        var rc = rules.Begin(At(_root));
        var more = def.Columns.Length - old.Columns.Length;
        return Rebuild(old, def, more == 0 ? null : row =>
        {
            SqlValue[] wide = [.. row[..^1], .. new SqlValue[more], row[^1]];
            rules.Finish(rc, def, wide);
            return wide;
        });
    }

    private void CreateSequenceDuck(CreateSequenceStatement s)
    {
        var schema = SchemaDuck(s.Name);
        if (!FreeNote('S', schema, s.Name.Name, s.IfNotExists, s.Replace)) return;
        var (start, min, max) = Range(SqlType.BigInt, s.Options);
        if (s.Options is { Increment: < 0, Min: null }) min = long.MinValue;
        _root = _root.WithCatalog(Catalog.With(schema, Catalog.SequenceName(s.Name.Name), new SequenceDef(schema, s.Name.Name, SqlType.BigInt, start, s.Options.Increment, min, max, s.Options.Cycle, new SequenceState(start))));
        Note('S', schema, s.Name.Name);
    }

    private void CreateTypeDuck(CreateDuckStatement s)
    {
        var schema = SchemaDuck(s.Name);
        if (!FreeNote('Y', schema, s.Name.Name, s.IfNotExists, s.Replace)) return;
        SqlType type;
        if (s.Labels != null)
        {
            var b = new Binder(c.Root, c.Session.SearchPath, c.Types, false);
            var q = b.Query(s.Labels, null, null);
            if (q.Cols is not [{ Type: var of }] || !DuckDbText.IsText(of) && !of.IsNull) throw Err.Make("42804", "Binder Error: The query must return one varchar column");
            var labels = Read(b, q, [new ColumnDef("label", SqlType.VarChar)]).ConvertAll(r => r[0].IsNull ? throw Err.Make("22004", "Invalid Input Error: Attempted to create ENUM type with NULL value!") : r[0].AsString);
            if (labels.GroupBy(l => l).FirstOrDefault(g => g.Count() > 1) is { } twice) throw Err.Make("23505", $"Invalid Input Error: Attempted to create ENUM type with duplicate value {twice.Key}");
            type = DuckDbText.EnumOf(labels);
        }
        else type = KnownDuck(s.Type!);
        if (s.Labels == null && type.Enum?.Values.GroupBy(l => l.Label).FirstOrDefault(g => g.Count() > 1) is { } same) throw Err.Make("23505", $"Invalid Input Error: Attempted to create ENUM type with duplicate value {same.Key}");
        Note('Y', schema, s.Name.Name, DuckDbText.NameOf(type));
    }

    private void CreateMacroDuck(CreateDuckStatement s)
    {
        var schema = SchemaDuck(s.Name);
        if (!FreeNote(s.Kind, schema, s.Name.Name, s.IfNotExists, s.Replace)) return;
        var def = new DuckDef(schema, s.Kind, s.Name.Name, s.Sql, null, 0);
        foreach (var form in def.Forms)
        {
            var given = form.Params.ToDictionary(p => p.Name, p => (Expr)new ParameterExpr(p.Name), Names);
            try
            {
                var query = s.Kind == 'F' ? Parser.MacroQuery(form.Body, Catalog.Dialect, given)
                    : new Query(new SelectBody { Items = [new SelectItem(Parser.MacroValue(form.Body, Catalog.Dialect, given), "value", false, null, -1)] });
                new Binder(_root, c.Session.SearchPath, [], false) { Ask = c.Session.Asking(c.Root, [], c.Deadline, c.Cancel) }.Query(query, null, null);
            }
            // Without values for the parameters, only names can be looked at
            catch (DnpDbException ex) when (ex.SqlState is not ("42703" or "42P01" or "42702") && !ex.Message.EndsWith("does not exist!")) { }
        }
        Note(s.Kind, schema, s.Name.Name, s.Sql);
    }

    private void CreateTriggerDuck(CreateDuckTriggerStatement s)
    {
        var t = TableDuck(s.Table);
        var others = Array.FindAll(t.Triggers, g => !Same(g.Name, s.Name));
        if (others.Length < t.Triggers.Length && !s.Replace) { if (s.IfNotExists) return; throw Err.Make("42710", $"Catalog Error: Trigger with name \"{s.Name}\" already exists!"); }
        if (Array.Exists(others, g => (g.Events & s.Def.Events) != 0 && g.Row != s.Def.Row)) throw Err.Make("0A000", "Not implemented Error: Mixing FOR EACH STATEMENT and FOR EACH ROW triggers on the same table is not yet supported");
        foreach (var n in s.Def.Columns) if (t.Find(n) < 0) throw Err.Make("42703", $"Binder Error: Table \"{t.Name}\" does not have a column with name \"{n}\"");
        // Its change has to be good
        DuckTriggers.Bind(_root, t, s.Def, null, null, []);
        Redefine(t with { Triggers = [.. others, s.Def with { Schema = t.Schema }] });
        Note('G', t.Schema, t.Name + "\0" + s.Name);
    }

    // ---- COMMENT

    private void CommentDuck(CommentDuckStatement s)
    {
        if (s.Kind == "COLUMN")
        {
            if (FindDuck<TableDef>(s.Name) is not { } t)
            {
                if (NoteDuck('V', s.Name) is { } view)
                {
                    // Behind the name and type of the column
                    var lines = view.Sql.Split('\n');
                    var k = Array.FindIndex(lines, 1, l => Same(l.Split('\u0001')[0], s.Column!));
                    if (k < 0) throw Err.Make("42703", $"Binder Error: View \"{view.Name}\" does not have a column with name \"{s.Column}\"");
                    lines[k] = string.Join('\u0001', [.. lines[k].Split('\u0001')[..2], .. s.Comment == null ? [] : new[] { s.Comment.Replace('\n', '\u0002') }]);
                    Note('V', view.Schema, view.Name, string.Join('\n', lines), view.Comment, view.Made);
                    return;
                }
                throw Missing('T', s.Name);
            }
            var at = ColumnDuck(t, s.Column!);
            Redefine(t with { Columns = [.. t.Columns.Select((x, i) => i == at ? x with { Comment = s.Comment } : x)] });
            return;
        }
        var kind = s.Kind switch { "TABLE" => 'T', "VIEW" => 'V', "INDEX" => 'I', "SEQUENCE" => 'S', "TYPE" => 'Y', "MACRO" => 'M', "MACRO TABLE" => 'F', "SCHEMA" => 'N', _ => throw Err.Make("0A000", "Not implemented Error: Adding comments to databases is not implemented") };
        var name = kind == 'N' ? new ObjectName(s.Name.Name, s.Name.Name) : s.Name;
        if (kind is 'T' or 'V' && AnyDuck(s.Name, x => x) is { } there && there is TableDef != (kind == 'T'))
            throw Err.Make("42809", $"Catalog Error: Existing object \"{s.Name.Name}\" is of type {(there is TableDef ? "Table" : "View")}, trying to comment on type {Words[kind]}");
        if (NoteDuck(kind, name) is not { } note) throw Missing(kind, s.Name);
        Note(kind, note.Schema, note.Name, note.Sql, s.Comment, note.Made);
    }

    // ---- DROP

    private void DropDuck(DropStatement s)
    {
        switch (s.Kind)
        {
            case "TABLE" or "VIEW":
            {
                var kind = s.Kind[0];
                if (AnyDuck(s.Name, x => x) is not { } there) { if (s.IfExists) return; throw Missing(kind, s.Name); }
                var is_ = there is TableDef ? 'T' : 'V';
                if (is_ != kind) throw Err.Make("42809", $"Catalog Error: Existing object \"{s.Name.Name}\" is of type {Words[is_]}, trying to drop type {Words[kind]}");
                if (there is TableDef t) DropTableDuck(t);
                else if (there is ViewDef v) { _root = _root.WithCatalog(Catalog.Without(v.Schema, v.Name)); Forget('V', v.Schema, v.Name); }
                return;
            }
            case "INDEX":
            {
                if (NoteDuck('I', s.Name) is not { } note || OwnerDuck(note.Schema, note.Name) is not { } owner) { if (s.IfExists) return; throw Missing('I', s.Name); }
                DropIndexDuck(owner, note.Name);
                return;
            }
            case "SEQUENCE":
            {
                if (SequenceDuck(s.Name) is not { } q) { if (s.IfExists) return; throw Missing('S', s.Name); }
                var users = Catalog.Tables.Where(t => Array.Exists(t.Columns, x => x.Default != null && Takes(x.Default, q))).ToList();
                if (users.Count > 0 && !s.Cascade) throw Needed("drop", q.Name);
                foreach (var t in users) DropTableDuck(t);
                _root = _root.WithCatalog(Catalog.Without(q.Schema, Catalog.SequenceName(q.Name)));
                Forget('S', q.Schema, q.Name);
                return;
            }
            case "TYPE":
            {
                if (NoteDuck('Y', s.Name) is not { } type) { if (s.IfExists) return; throw Missing('Y', s.Name); }
                var users = Catalog.Tables.Where(t => Catalog.Duck('T', t.Schema, t.Name)?.Sql.Split('\n').Contains($"{type.Schema}.{type.Name}") == true).ToList();
                if (users.Count > 0 && !s.Cascade) throw Needed("drop", type.Name);
                foreach (var t in users) DropTableDuck(t);
                Forget('Y', type.Schema, type.Name);
                return;
            }
            case "MACRO" or "MACRO TABLE":
            {
                if ((s.Kind == "MACRO" ? NoteDuck('M', s.Name) ?? NoteDuck('F', s.Name) : NoteDuck('F', s.Name)) is not { } macro) { if (s.IfExists) return; throw Missing(s.Kind == "MACRO" ? 'M' : 'F', s.Name); }
                Forget(macro.Kind, macro.Schema, macro.Name);
                return;
            }
            case "TRIGGER":
            {
                if (FindDuck<TableDef>(s.On!) is not { } t) { if (s.IfExists) return; throw Missing('T', s.On!); }
                if (Array.Find(t.Triggers, g => Same(g.Name, s.Name.Name)) is not { } trigger) { if (s.IfExists) return; throw Err.Make("42704", $"Catalog Error: Trigger with name \"{s.Name.Name}\" does not exist on table \"{t.Name}\""); }
                Redefine(t with { Triggers = Array.FindAll(t.Triggers, g => g != trigger) });
                Forget('G', t.Schema, t.Name + "\0" + trigger.Name);
                return;
            }
            case "SCHEMA":
            {
                if (temporary != null) s = s with { Name = new ObjectName(null, DuckNames.Join(s.Name.Schema ?? DuckNames.Split(c.Session.Schema).Database!, s.Name.Name)) };
                if (Catalog.Schema(s.Name.Name) is not { } schema) { if (s.IfExists) return; throw Missing('N', s.Name); }
                if (Same(DuckNames.Shown(schema), "main")) throw Err.Make("42501", "Catalog Error: Cannot drop entry \"main\" because it is an internal system entry");
                var inside = Catalog.Keys(schema).Where(o => o.Definition is not DuckDef { Kind: 'N' }).ToList();
                if (inside.Count > 0 && !s.Cascade) throw Needed("drop", DuckNames.Shown(schema));
                foreach (var (key, definition) in inside) _root = definition is TableDef t ? _root.WithTable(Catalog.Without(t.Schema, t.Name), t, _ => null) : _root.WithCatalog(Catalog.Without(schema, key));
                Forget('N', schema, schema);
                _root = _root.WithCatalog(Catalog.WithoutSchema(schema));
                return;
            }
        }
    }

    // Whether a default takes numbers from a sequence
    private bool Takes(string sql, SequenceDef q)
    {
        var words = Lexer.Read(sql, Catalog.Dialect);
        return words.Exists(k => k is { Kind: TokenKind.Word, Text: "NEXTVAL" }) && words.Exists(k => k.Kind == TokenKind.String && Parser.TryName(k.Text, Catalog.Dialect) is { } n && Same(n.Name, q.Name) && (n.Schema == null || Same(n.Schema, q.Schema)));
    }

    private void DropTableDuck(TableDef t)
    {
        if (Catalog.ReferencesTo(t.Id).Find(r => r.Table.Id != t.Id) is { Key: not null } used) throw Err.Make("2BP01", $"Catalog Error: Could not drop the table because this table is main key table of the table \"{used.Table.Name}\"");
        _root = _root.WithTable(Catalog.Without(t.Schema, t.Name), t, _ => null);
        Forget('T', t.Schema, t.Name);
        foreach (var i in t.Indexes) if (!i.Constraint) Forget('I', t.Schema, i.Name);
        foreach (var g in t.Triggers) Forget('G', t.Schema, t.Name + "\0" + g.Name);
    }

    private void DropIndexDuck(TableDef t, string name)
    {
        var def = t with { Indexes = Array.FindAll(t.Indexes, i => i.Constraint || !Same(i.Name, name)) };
        // The columns that were only for it stand at the end, and go with it, unless others come behind
        var columns = def.Columns;
        while (columns is [.., { Hidden: true }] && !Array.Exists(def.Indexes, i => i.Columns.Contains(columns.Length - 1))) columns = columns[..^1];
        var gone = def.Columns.Length - columns.Length;
        Rebuild(t, def with { Columns = columns }, gone == 0 ? null : row => [.. row[..^(gone + 1)], row[^1]]);
        Forget('I', t.Schema, name);
    }

    // ---- ALTER

    private static int ColumnDuck(TableDef t, string name) => Array.FindIndex(t.Columns, x => !x.Hidden && t.Names.Equals(x.Name, name)) is >= 0 and var i ? i
        : throw Err.Make("42703", $"Binder Error: Table \"{t.Name}\" does not have a column with name \"{name}\"");

    // Whether an index or the foreign key of another table holds the table as it is
    private bool IsHeld(TableDef t) => Array.Exists(t.Indexes, i => !i.Constraint) || Catalog.ReferencesTo(t.Id).Exists(r => r.Table.Id != t.Id);

    private void RenameDuck(RenameStatement s)
    {
        var there = AnyDuck(s.Name, x => x);
        if (there == null || s.Kind == "VIEW" && there is TableDef) { if (s.IfExists) return; throw Missing(s.Kind[0], s.Name); }
        var (schema, name) = there is TableDef d ? (d.Schema, d.Name) : (((ViewDef)there).Schema, ((ViewDef)there).Name);
        if (there is TableDef held && IsHeld(held)) throw Needed("alter", name);
        if (!Same(name, s.To) && Catalog.Find(schema, s.To) != null) throw Err.Make("42P07", $"Catalog Error: Could not rename \"{name}\" to \"{s.To}\": another entry with this name already exists!");
        if (there is TableDef t)
        {
            Replace(t, t with { Name = s.To });
            Renamed('T', schema, name, s.To);
            foreach (var g in t.Triggers) Renamed('G', schema, name + "\0" + g.Name, s.To + "\0" + g.Name);
            return;
        }
        _root = _root.WithCatalog(Catalog.Without(schema, name).With(schema, s.To, (ViewDef)there with { Name = s.To }));
        Renamed('V', schema, name, s.To);
    }

    private void AlterDuck(TableDef t, AlterAction action)
    {
        if (action is AddColumn or DropColumn or RenameColumn or AlterColumn && PathOf(action) is { Length: > 1 } path) { AlterFieldDuck(t, path, action); return; }
        switch (action)
        {
            case AddColumn a: AddDuck(t, a); return;
            case DropColumn a: DropDuck(t, a); return;
            case RenameColumn a:
            {
                var at = ColumnDuck(t, a.From);
                if (t.Find(a.To) is var taken and >= 0 && taken != at) throw Err.Make("42701", $"Catalog Error: Column with name \"{a.To}\" already exists!");
                if (Array.Exists(t.Foreign, f => f.Columns.Contains(at))) throw Err.Make("2BP01", $"Catalog Error: Cannot rename column \"{t.Columns[at].Name}\" because this is involved in the foreign key constraint");
                if (IsHeld(t)) throw Needed("alter", t.Name);
                Rename(t, a);
                return;
            }
            case AlterColumn a: ChangeDuck(t, a); return;
            // DuckDB cannot do this, but ISO SQL can, and EF Core needs it
            case AddConstraint { Constraint: CheckSpec or ForeignSpec } a:
            {
                t = WithDuck(t, Numbered(a.Constraint, LastOrder(t) + 1));
                Redefine(t);
                if (a.Constraint is ForeignSpec) CheckForeign(t); else CheckRows(t);
                return;
            }
            case DropConstraint a:
            {
                bool Is(string? order) => order?.IndexOf(':') is >= 0 and var colon && Same(order[(colon + 1)..], a.Name);
                var left = t with { Indexes = Array.FindAll(t.Indexes, i => !i.Constraint || !Is(i.Name)), Checks = Array.FindAll(t.Checks, k => !Is(k.Name)), Foreign = Array.FindAll(t.Foreign, f => !Is(f.Name)) };
                if (left.Indexes.Length + left.Checks.Length + left.Foreign.Length == t.Indexes.Length + t.Checks.Length + t.Foreign.Length)
                {
                    if (a.IfExists) return;
                    throw Err.Make("42704", $"Catalog Error: Constraint with name \"{a.Name}\" does not exist!");
                }
                if (Array.Find(t.Indexes, i => !left.Indexes.Contains(i)) is { } key && Catalog.ReferencesTo(t.Id).Exists(r => r.Key.TargetColumns.Length == key.Columns.Length && r.Key.TargetColumns.All(key.Columns.Contains))) throw Needed("alter", t.Name);
                Rebuild(t, left);
                return;
            }
            case AddConstraint { Constraint: KeySpec k }:
            {
                var columns = KeyColumns(t, k.Columns);
                if (!k.Primary && Array.Exists(t.Indexes, i => i is { Constraint: true, Primary: false } && i.Columns.SequenceEqual(columns)))
                    throw Err.Make("42710", $"Catalog Error: table \"{t.Name}\" already has the constraint UNIQUE({string.Join(", ", k.Columns.Select(n => DuckDbWriter.Name(n)))})");
                var order = LastOrder(t) + 1;
                var def = WithDuck(t, Numbered(k, order++));
                def = Keyed(def with { Columns = [.. def.Columns.Select(x => x.Nullable || x.DefaultName != null ? x : x with { DefaultName = Order(order++) })] });
                NoNullsDuck(t, def);
                Rebuild(t, def);
                return;
            }
        }
    }

    private static string[] PathOf(AlterAction a) => (a switch { AddColumn x => x.Column.Name, DropColumn x => x.Name, RenameColumn x => x.From, AlterColumn x => x.Name, _ => "" }).Split('\0');

    private void NoNullsDuck(TableDef old, TableDef def)
    {
        var cursor = _root.Table(old.Id).Rows.First();
        while (cursor.Next())
            for (var i = 0; i < old.Columns.Length; i++)
                if (!def.Columns[i].Nullable && cursor.Value[i].IsNull) throw Err.Make("23502", $"Constraint Error: NOT NULL constraint failed: {def.Name}.{def.Columns[i].Name}").For(def, null, def.Columns[i].Name);
    }

    private void AddDuck(TableDef t, AddColumn a)
    {
        if (Array.Exists(t.Columns, x => !x.Hidden && Same(x.Name, a.Column.Name))) { if (a.IfNotExists) return; throw Err.Make("42701", $"Catalog Error: Column with name \"{a.Column.Name}\" already exists!"); }
        // Hidden columns stay behind the others
        var at = Array.FindIndex(t.Columns, x => x.Hidden) is >= 0 and var first ? first : t.Columns.Length;
        var column = WithColumnsDuck(t with { Columns = [] }, [a.Column]).Columns[0];
        var order = LastOrder(t) + 1;
        if (a.Column.Constraints.Exists(k => k is NotNullSpec)) column = column with { Nullable = false, DefaultName = Order(order++) };
        int[] Shift(int[] columns) => Array.ConvertAll(columns, i => i >= at ? i + 1 : i);
        var def = t with { Columns = [.. t.Columns[..at], column, .. t.Columns[at..]], Indexes = Array.ConvertAll(t.Indexes, i => i with { Columns = Shift(i.Columns) }) };
        foreach (var k in a.Column.Constraints)
        {
            if (k is NotNullSpec) continue;
            def = WithDuck(def, Numbered(k, order++, k is KeySpec));
        }
        def = Keyed(def);
        var rules = def.Rules(_root);
        var rc = rules.Begin(At(_root));
        var probe = new TableData(def, new object(), null);
        def = Rebuild(t, def, row =>
        {
            SqlValue[] wide = [.. row[..at], TableRules.Default(rc, probe, at), .. row[at..]];
            rules.Finish(rc, def, wide);
            return wide;
        });
        TypesDuck(def, a.Column.Type);
    }

    // The table uses more types than before
    private void TypesDuck(TableDef t, SqlType type)
    {
        if (Catalog.Duck('T', t.Schema, t.Name) is { } note && TypesIn(type).ToList() is { Count: > 0 } used)
            Note('T', t.Schema, t.Name, string.Join('\n', note.Sql.Split('\n', StringSplitOptions.RemoveEmptyEntries).Union(used)), note.Comment, note.Made);
    }

    private bool UsedByGenerated(TableDef t, string name) => Array.Exists(t.Columns, x => !x.Hidden && x.Generated != null && !Same(x.Name, name) && ColumnsIn(Parser.ParseExpression(x.Generated, Catalog.Dialect)).Any(n => Same(n, name)));
    private bool Needs(string sql, string name) => ColumnsIn(Parser.ParseExpression(sql, Catalog.Dialect)).Any(n => Same(n, name));
    private bool Indexes(TableDef t, IndexDef i, int at) => !i.Constraint && Array.Exists(i.Columns, k => k == at || t.Columns[k].Hidden && Needs(t.Columns[k].Generated!, t.Columns[at].Name));

    private void DropDuck(TableDef t, DropColumn a)
    {
        if (a.IfExists && t.Find(a.Name) < 0) return;
        var at = ColumnDuck(t, a.Name);
        var name = t.Columns[at].Name;
        if (t.Columns.Count(x => !x.Hidden) == 1) throw Err.Make("42P16", "Catalog Error: Cannot drop column: table only has one column remaining!");
        if (Array.Find(t.Indexes, i => i.Constraint && i.Columns.Contains(at)) is { } key)
        {
            var what = key.Primary ? "primary key" : "unique";
            throw Err.Make("2BP01", IsInline(key.Name) ? $"Catalog Error: Cannot drop column \"{name}\" because there is a {(key.Primary ? "PRIMARY KEY" : "UNIQUE")} constraint that depends on it"
                : $"Catalog Error: Cannot drop column \"{name}\" because it is referenced in {what} constraint {(key.Primary ? "PRIMARY KEY" : "UNIQUE")}({string.Join(", ", key.Columns.Select(i => DuckDbWriter.Name(t.Columns[i].Name)))})");
        }
        if (Array.Exists(t.Checks, k => Needs(k.Sql, name) && ColumnsIn(Parser.ParseExpression(k.Sql, Catalog.Dialect)).Any(n => !Same(n, name)))) throw Depends("CHECK");
        if (Array.Exists(t.Foreign, f => f.Columns.Contains(at))) throw Depends("FOREIGN KEY");
        if (UsedByGenerated(t, name) || t.Columns[at].Generated != null && UsedByGenerated(t, name)) throw Err.Make("2BP01", "Catalog Error: Cannot drop column: column is a dependency of 1 or more generated column(s)");
        if (Array.Exists(t.Indexes, i => Indexes(t, i, at))) throw Err.Make("2BP01", "Catalog Error: Cannot drop this column: an index depends on it!");
        if (Array.Exists(t.Indexes, i => !i.Constraint && Array.Exists(i.Columns, k => k > at))) throw Err.Make("2BP01", "Catalog Error: Cannot drop this column: an index depends on a column after it!");
        if (IsHeld(t)) throw Needed("alter", t.Name);
        int[] Shift(int[] columns) => Array.ConvertAll(columns, i => i > at ? i - 1 : i);
        Rebuild(t, Keyed(t with
        {
            Columns = [.. t.Columns.Where((_, i) => i != at)], Checks = Array.FindAll(t.Checks, k => !Needs(k.Sql, name)), Indexes = Array.ConvertAll(t.Indexes, i => i with { Columns = Shift(i.Columns) }),
            Foreign = Array.ConvertAll(t.Foreign, f => f with { Columns = Shift(f.Columns), TargetColumns = f.Target == t.Id ? Shift(f.TargetColumns) : f.TargetColumns })
        }), row => [.. row[..at], .. row[(at + 1)..]]);

        DnpDbException Depends(string kind) => Err.Make("2BP01", $"Catalog Error: Cannot drop column \"{name}\" because there is a {kind} constraint that depends on it");
    }

    private void ChangeDuck(TableDef t, AlterColumn a)
    {
        var at = ColumnDuck(t, a.Name);
        var x = t.Columns[at];
        TableDef With(ColumnDef column) => t with { Columns = [.. t.Columns.Select((o, i) => i == at ? column : o)] };
        switch (a.Change)
        {
            case ColumnChange.SetDefault:
                if (x.Generated != null) throw Err.Make("0A000", "Binder Error: Cannot SET DEFAULT for generated column \"" + x.Name + "\"");
                WithColumnsDuck(t with { Columns = [] }, [new ColumnSpec(x.Name, x.Type) { Default = a.Default }]);
                Redefine(With(x with { Default = a.Default!.Sql }));
                return;
            case ColumnChange.DropDefault: Redefine(With(x with { Default = null })); return;
            case ColumnChange.SetNotNull:
                if (IsHeld(t)) throw Needed("alter", t.Name);
                if (!x.Nullable) return;
                var strict = With(x with { Nullable = false, DefaultName = Order(LastOrder(t) + 1) });
                NoNullsDuck(t, strict);
                Redefine(strict);
                return;
            case ColumnChange.DropNotNull:
                if (t.PrimaryKey?.Columns.Contains(at) == true) throw Err.Make("42P16", $"Catalog Error: column \"{x.Name}\" is in a primary key");
                if (IsHeld(t)) throw Needed("alter", t.Name);
                Redefine(With(x with { Nullable = true, DefaultName = null }));
                return;
        }
        // TYPE
        if (x.Generated != null || UsedByGenerated(t, x.Name)) throw Err.Make("0A000", "Binder Error: Using generated columns in alter statement not supported");
        const string cannot = "Binder Error: Cannot change the type of a column that has a ";
        if (Array.Exists(t.Checks, k => Needs(k.Sql, x.Name))) throw Err.Make("2BP01", cannot + "CHECK constraint specified");
        if (Array.Exists(t.Indexes, i => i.Constraint && i.Columns.Contains(at))) throw Err.Make("2BP01", cannot + "UNIQUE or PRIMARY KEY constraint specified");
        if (Array.Exists(t.Foreign, f => f.Columns.Contains(at)) || Catalog.ReferencesTo(t.Id).Exists(r => r.Key.TargetColumns.Contains(at))) throw Err.Make("2BP01", cannot + "FOREIGN KEY constraint specified");
        if (Array.Exists(t.Indexes, i => Indexes(t, i, at))) throw Err.Make("2BP01", "Catalog Error: Cannot change the type of this column: an index depends on it!");
        if (IsHeld(t)) throw Needed("alter", t.Name);
        var b = new Binder(_root, c.Session.SearchPath, [], false);
        var slot = b.NewSlot();
        var scope = new Scope(null, null) { Sources = [new Source(t.Name, t.Schema, slot, Array.ConvertAll(t.Columns, o => new Col(o.Name, o.Type)))], Place = "USING" };
        X value = a.Using == null ? new XCol(slot, at, x.Type, x.Name) : b.Bind(a.Using.E, scope);
        var type = a.Type == null ? DuckDbText.Plain(value.Type) : b.KnownDuck(a.Type);
        value = b.ToDuck(value, type);
        var run = At(_root);
        run.Rows = new SqlValue[]?[b.Slots];
        run.Cache = new object?[b.Caches];
        var def = With(x with { Type = type });
        var rules = def.Rules(_root);
        var rc = rules.Begin(At(_root));
        def = Rebuild(t, def, row =>
        {
            var next = (SqlValue[])row.Clone();
            run.Rows[slot] = row;
            next[at] = value.Eval(run);
            rules.Finish(rc, def, next);
            return next;
        });
        if (a.Type != null) TypesDuck(def, a.Type);
    }

    // ADD, DROP and RENAME of a field inside a STRUCT
    private void AlterFieldDuck(TableDef t, string[] path, AlterAction action)
    {
        var at = ColumnDuck(t, path[0]);
        if (action is AlterColumn) throw Err.Make("0A000", "Not implemented Error: Altering the type of a nested field is not supported");
        if (IsHeld(t)) throw Needed("alter", t.Name);
        var (type, map) = Inside(t.Columns[at].Type, 1);
        if (map == null) return;
        Rebuild(t, t with { Columns = [.. t.Columns.Select((x, i) => i == at ? x with { Type = type } : x)] }, row =>
        {
            var next = (SqlValue[])row.Clone();
            next[at] = map(row[at]);
            return next;
        });

        (SqlType, Func<SqlValue, SqlValue>?) Inside(SqlType of, int depth)
        {
            // A list or map is gone through by the words element, key and value
            if (!DuckDbText.IsStruct(of)) throw Err.Make("42804", $"Binder Error: Cannot {(action is AddColumn ? "add" : action is DropColumn ? "drop" : "rename")} field from column \"{path[0]}\" - \"{path[depth - 1]}\" is not a struct");
            var fields = of.Fields!.ToList();
            var i = fields.FindIndex(f => Same(f.Name, path[depth]));
            if (depth < path.Length - 1)
            {
                if (i < 0) throw Gone();
                var (inner, map) = Inside(fields[i].Type, depth + 1);
                fields[i] = fields[i] with { Type = inner };
                return (DuckDbText.StructOf(fields), map == null ? null : v => v.IsNull ? v : SqlValue.Array([.. v.AsArray.Select((x, k) => k == i ? map(x) : x)]));
            }
            switch (action)
            {
                case AddColumn a:
                    if (i >= 0) { if (a.IfNotExists) return (of, null); throw Err.Make("42701", $"Catalog Error: Duplicate field \"{path[depth]}\" - field already exists in struct \"{path[depth - 1]}\""); }
                    var column = WithColumnsDuck(t with { Columns = [] }, [a.Column with { Name = path[depth] }]).Columns[0];
                    var value = SqlValue.Null;
                    if (column.Default != null)
                    {
                        var b = new Binder(_root, c.Session.SearchPath, [], false);
                        value = b.ToDuck(b.Bind(Parser.ParseExpression(column.Default, Catalog.Dialect), new Scope(null, null)), column.Type).Eval(At(_root));
                    }
                    return (DuckDbText.StructOf([.. fields, new Col(path[depth], column.Type)]), v => v.IsNull ? v : SqlValue.Array([.. v.AsArray, value]));
                case DropColumn a:
                    if (i < 0) { if (a.IfExists) return (of, null); throw Gone(); }
                    if (fields.Count == 1) throw Err.Make("42P16", $"Catalog Error: Cannot drop field \"{path[depth]}\" from column \"{path[0]}\" - it is the last field of the struct");
                    return (DuckDbText.StructOf(fields.Where((_, k) => k != i)), v => v.IsNull ? v : SqlValue.Array([.. v.AsArray.Where((_, k) => k != i)]));
                default:
                    if (i < 0) throw Gone();
                    fields[i] = fields[i] with { Name = ((RenameColumn)action).To };
                    return (DuckDbText.StructOf(fields), v => v);
            }

            DnpDbException Gone() => Err.Make("42703", $"Catalog Error: Struct \"{path[depth - 1]}\" does not have a field \"{path[depth]}\"");
        }
    }
}
