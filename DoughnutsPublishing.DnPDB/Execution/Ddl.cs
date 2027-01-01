namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Definitions. Each statement gives a new version of the database, so DDL takes part in transactions like anything else.</summary>
internal sealed partial class Ddl(Ctx c, Root? temporary = null)
{
    // Temporary tables have a catalog of their own
    private Root _root = temporary ?? c.Root;
    private int NewId => temporary != null ? ~Catalog.NextTableId : Catalog.NextTableId;
    private Catalog Catalog => _root.Catalog;

    /// <returns>The new version, and for CREATE TABLE AS the number of rows.</returns>
    public (Root Root, int Rows) Run(Statement s)
    {
        var rows = 0;
        if (IsPg && RunPg(s) is { } done) return (_root, done);
        if (Catalog.Dialect.MySql && RunMy(s) is { } own) return (_root, own);
        if (Catalog.Dialect.Oracle && RunOra(s) is { } theirs) return (_root, theirs);
        if (Catalog.Dialect.Duck && RunDuck(s) is { } duck) return (_root, duck);
        if (Catalog.Dialect.Firebird && RunFb(s) is { } fire) return (_root, fire);
        switch (s)
        {
            case CreateSchemaStatement x:
                if (Catalog.Schema(x.Name) != null || Catalog.IsInformation(x.Name))
                {
                    if (!x.IfNotExists) throw Err.Make("42P06", $"Schema {x.Name} exists already.");
                    break;
                }
                _root = _root.WithCatalog(Catalog.WithSchema(x.Name));
                break;
            case CreateTableStatement x: rows = CreateTable(x); break;
            case CreateViewStatement x: CreateView(x); break;
            case CreateIndexStatement x: CreateIndex(x); break;
            case CreateSequenceStatement x: CreateSequence(x); break;
            case AlterSequenceStatement x: AlterSequence(x); break;
            case AlterTableStatement x:
                foreach (var a in x.Actions) Alter(Table(x.Name), a);
                break;
            case RenameStatement x: Rename(x); break;
            case MoveStatement x: Move(x); break;
            case DropStatement x: Drop(x); break;
            case TruncateStatement x: Truncate(x); break;
            case CreateProcedureStatement x: CreateProcedure(x); break;
            case SeveralStatement x: foreach (var part in x.Parts) Run(part.Text.Length > 0 ? part : part with { Text = x.Text }); break;
            default: throw Err.Internal(s.GetType().Name);
        }
        return (_root, rows);
    }

    // ---- Names

    private string SchemaOf(ObjectName n)
    {
        if (temporary != null && !Catalog.Dialect.Oracle) return Catalog.Dialect.DefaultSchema;
        var schema = n.Schema ?? c.Session.Schema;
        if (schema.Length == 0) throw Err.Make("3F000", "No schema of the search_path exists, so there is none to create in.");
        if (IsPg && schema == "pg_catalog") throw Err.Make("42501", "pg_catalog cannot be changed.");
        if (Catalog.IsInformation(schema)) throw Err.Make("42501", "INFORMATION_SCHEMA cannot be changed.");
        if (Catalog.Dialect.ImplicitSchemas && Catalog.Schema(schema) == null) _root = _root.WithCatalog(Catalog.WithSchema(schema));
        return Catalog.Schema(schema) ?? throw Err.Make("3F000", $"There is no schema {schema}.");
    }

    private T? Find<T>(ObjectName n) where T : class =>
        temporary != null && !Catalog.Dialect.Oracle ? Catalog.Find(Catalog.Dialect.DefaultSchema, n.Name) as T :
        IsPg && n.Schema == null ? c.Session.Path.Select(s => Catalog.Find(s, n.Name)).FirstOrDefault(o => o != null) as T :
        (n.Schema != null ? Catalog.Find(n.Schema, n.Name) : Catalog.Find(c.Session.Schema, n.Name) ?? (Catalog.Dialect.MySql || Catalog.Dialect.Oracle ? null : Catalog.Find(Catalog.Dialect.DefaultSchema, n.Name))) as T;

    private TableDef Table(ObjectName n) => Find<TableDef>(n) ?? throw Binder.NoTable(Catalog, n);

    private bool IsFree(string schema, string name, bool ifNotExists)
    {
        if (Catalog.Find(schema, name) == null) return true;
        return ifNotExists ? false : throw Err.Make("42P07", $"{schema}.{name} exists already.");
    }

    private static int Column(TableDef t, string name)
    {
        var i = t.Find(name);
        return i >= 0 ? i : throw Err.Make("42703", $"Table {t.Name} has no column {name}.");
    }

    private static int[] Columns(TableDef t, List<string> names)
    {
        var columns = names.ConvertAll(n => Column(t, n));
        return columns.Distinct().Count() == columns.Count ? [.. columns] : throw Err.Make("42701", "A column is named twice.");
    }

    // ---- Putting tables in place

    private void Put(TableDef def, Func<object, TableData?> data) => _root = _root.WithTable(Catalog.With(def.Schema, def.Name, def), def, data);

    /// <summary>A definition that stores rows as before.</summary>
    private TableDef Redefine(TableDef def)
    {
        var old = _root.Table(def.Id);
        Put(def, token => old.Redefine(def, token, old.Identity));
        def.Rules(_root);
        return def;
    }

    /// <summary>Writes every row anew, for a definition that stores them differently.</summary>
    private TableDef Rebuild(TableDef old, TableDef def, Func<SqlValue[], SqlValue[]>? map = null, SequenceState? identity = null)
    {
        var data = _root.Table(old.Id);
        Put(def, token =>
        {
            var t = new TableData(def, token, identity ?? (def.IdentityColumn >= 0 ? data.Identity : null)) { NextRowId = data.NextRowId };
            if (old.RowIdColumn >= 0)
            {
                var last = data.Rows.Last();
                t.NextRowId = last.Previous() ? last.Key + 1 : 0;
            }
            var cursor = data.Rows.First();
            while (cursor.Next())
            {
                c.Tick();
                t.Insert(map?.Invoke(cursor.Value) ?? (SqlValue[])cursor.Value.Clone());
            }
            return t;
        });
        def.Rules(_root);
        return def;
    }

    private static TableDef Keyed(TableDef t) => t with { RowIdColumn = TableDef.ChooseRowId(t.Columns, t.Indexes) };

    /// <summary>Views are kept as text, so whether they still work shows when they are bound.</summary>
    private void CheckViews(bool cascade)
    {
        // Here a view may refer to what is not there, and a temporary table is in no view
        if (Catalog.Dialect.TSql || Catalog.Dialect.MySql || Catalog.Dialect.Oracle || Catalog.Dialect.Duck || IsPg && temporary != null) return;
        var broken = true;
        while (broken)
        {
            broken = false;
            foreach (var v in Catalog.Views)
            {
                // Each session has temporary tables of its own, which follow what is defined here
                try { new Binder(Catalog.Dialect.Firebird ? _root.With(null) : _root, v.Path ?? v.Schema, [], false).Query(v.Query(Catalog.Dialect), null, null); }
                catch (DnpDbException ex)
                {
                    if (!cascade) throw Err.Make("2BP01", $"View {v.Schema}.{v.Name} depends on this: {ex.Message}");
                    _root = _root.WithCatalog(Catalog.Without(v.Schema, v.Name));
                    broken = true;
                    break;
                }
            }
        }
    }

    // ---- CREATE TABLE

    private int CreateTable(CreateTableStatement s)
    {
        var schema = SchemaOf(s.Name);
        if (!IsFree(schema, s.Name.Name, s.IfNotExists)) return 0;
        if (s.As != null) return CreateTableAs(s, schema);
        var names = new HashSet<string>(Names);
        foreach (var column in s.Columns) if (!names.Add(column.Name)) throw Err.Make("42701", $"Column {column.Name} is defined twice.");
        if (s.Columns.Count(x => x.Identity != null) > 1) throw Err.Make("42P16", "A table can have only one identity column.");
        var t = new TableDef(NewId, schema, s.Name.Name, [.. s.Columns.Select(Define)]) { Dialect = Catalog.Dialect };
        t = Typed(t);
        foreach (var k in s.Columns.SelectMany(x => x.Constraints).Concat(s.Constraints)) if (k is not ForeignSpec) t = With(t, k);
        t = Keyed(t);
        Put(t, token => new TableData(t, token, t.IdentityColumn >= 0 ? new SequenceState(t.Columns[t.IdentityColumn].Identity!.Start) : null));
        t.Rules(_root);
        // SQL Server does not enforce foreign keys of temporary tables
        foreach (var k in s.Columns.SelectMany(x => x.Constraints).Concat(s.Constraints))
            if (k is ForeignSpec && temporary == null) t = Redefine(With(t, k));
        return 0;
    }

    private int CreateTableAs(CreateTableStatement s, string schema)
    {
        var b = new Binder(c.Root, c.Session.SearchPath, c.Types, false) { Ask = Catalog.Dialect.Duck ? c.Session.Asking(c.Root, c.Params, c.Deadline, c.Cancel) : null };
        var q = b.Query(s.As!, null, null);
        if (IsPg && s.AsColumns != null && s.AsColumns.Count < q.Cols.Length) s = s with { AsColumns = [.. s.AsColumns, .. q.Cols.Skip(s.AsColumns.Count).Select(x => x.Name)] };
        if (s.AsColumns != null && s.AsColumns.Count != q.Cols.Length) throw Err.Make(IsPg ? "42601" : "42811", $"The query has {q.Cols.Length} column(s), but {s.AsColumns.Count} name(s) are given.");
        var columns = q.Cols.Select((x, i) => new ColumnDef(s.AsColumns?[i] ?? x.Name, IsPg ? x.Type.IsNull || PostgreSqlText.IsUnknown(x.Type) ? SqlType.Clob : x.Type : Storable(x))).ToArray();
        if (Catalog.Dialect.Oracle) columns = AsOra(q, columns);
        if (Catalog.Dialect.TSql && Array.Exists(columns, x => x.Name.Length == 0)) throw Err.Make("42601", "Every column of SELECT INTO needs a name.");
        if (columns.Select(x => x.Name).Distinct(Names).Count() != columns.Length) throw Err.Make("42701", "Two columns have the same name.");
        var t = new TableDef(NewId, schema, s.Name.Name, columns) { Dialect = Catalog.Dialect };
        var rows = s.WithData ? Read(b, q, columns) : [];
        Fill(t, rows);
        return rows.Count;

        SqlType Storable(Col x) => x.Type.Code switch
        {
            SqlTypeCode.Null when Catalog.Dialect.Oracle => throw Ora("42P16", 1723, $"Column {x.Name} is only NULL. Give it a type with CAST."),
            SqlTypeCode.Numeric when Catalog.Dialect.Oracle => x.Type,
            SqlTypeCode.Null => throw Err.Make("42P16", $"Column {x.Name} is only NULL. Give it a type with CAST."),
            SqlTypeCode.Numeric when x.Type.Length < 0 => SqlType.DecFloat,
            SqlTypeCode.VarChar when x.Type.Length == 0 => new SqlType(SqlTypeCode.VarChar, 1),
            _ => x.Type
        };
    }

    private List<SqlValue[]> Read(Binder b, Bound_ q, ColumnDef[] columns)
    {
        var rows = new List<SqlValue[]>();
        var run = new Ctx { Root = c.Root, Session = c.Session, Params = c.Params, Rows = new SqlValue[]?[b.Slots], Cache = new object?[b.Caches], Now = c.Now, Cancel = c.Cancel };
        foreach (var _ in q.Op.Run(run)) rows.Add(Catalog.Dialect.Own([.. run.Rows[q.Slot]!.Select((v, i) => Convert.Store(v, columns[i].Type, columns[i].Name, c.Zone)), SqlValue.Null]));
        return rows;
    }

    private List<SqlValue[]> RowsOf(Query query, ColumnDef[] columns, string schema)
    {
        var b = new Binder(c.Root, schema, [], false);
        return Read(b, b.Query(query, null, null), columns);
    }

    // Puts a table in place with just these rows
    private void Fill(TableDef t, List<SqlValue[]> rows) => Put(t, token =>
    {
        var data = new TableData(t, token, null);
        foreach (var r in rows) data.Insert(r);
        return data;
    });

    /// <summary>Gives columns that only have an expression its type.</summary>
    private static TableDef Typed(TableDef t)
    {
        for (var i = 0; i < t.Columns.Length; i++)
        {
            if (t.Columns[i] is not { Type.Code: SqlTypeCode.Null, Generated: { } sql } x) continue;
            t = t with { Columns = [.. t.Columns] };
            t.Columns[i] = x with { Type = TableRules.TypeOf(t with { Columns = Array.FindAll(t.Columns, o => o.Generated == null) }, sql) };
        }
        return t;
    }

    private static ColumnDef Define(ColumnSpec s)
    {
        if ((s.Default != null ? 1 : 0) + (s.Generated != null ? 1 : 0) + (s.Identity != null ? 1 : 0) > 1) throw Err.Make("42601", $"Column {s.Name} can have only one of DEFAULT, GENERATED and IDENTITY.");
        if (s.Default != null) NoSubquery(s.Default.E);
        return new ColumnDef(s.Name, s.Type)
        {
            Nullable = !s.NotNull && s.Identity == null && !s.Constraints.Exists(k => k is KeySpec { Primary: true }),
            Default = s.Default?.Sql, DefaultName = s.DefaultName, Generated = s.Generated?.Sql, Identity = s.Identity == null ? null : Identity(s.Type, s.Identity, s.IdentityAlways), Stored = s.Stored, Invisible = s.Invisible == true
        };
    }

    private static void NoSubquery(Expr e)
    {
        if (e is SubqueryExpr or ExistsExpr or InQueryExpr or QuantifiedExpr) throw Err.Unsupported("A subquery in a definition", e.Pos);
        foreach (var k in e.Kids) NoSubquery(k);
    }

    private static IdentityDef Identity(SqlType type, SequenceOptions o, bool always)
    {
        var (start, min, max) = Range(type, o);
        return new IdentityDef(start, o.Increment, min, max, o.Cycle, always);
    }

    private static (long Start, long Min, long Max) Range(SqlType type, SequenceOptions o)
    {
        var (low, high) = type.Code switch
        {
            SqlTypeCode.TinyInt when type.Variant == Variant.Byte => (0, 255),
            SqlTypeCode.TinyInt => (sbyte.MinValue, sbyte.MaxValue),
            SqlTypeCode.SmallInt => (short.MinValue, short.MaxValue),
            SqlTypeCode.Integer => (int.MinValue, int.MaxValue),
            SqlTypeCode.BigInt => (long.MinValue, long.MaxValue),
            SqlTypeCode.Numeric when type.Variant == Variant.Number => (long.MinValue, long.MaxValue),
            _ => throw Err.Make("42804", $"Generated numbers need a whole-number type, not {type}.")
        };
        var up = o.Increment > 0;
        // Going up from 1, or down from -1, unless a start on the other side is given
        if (o.Full) return Checked(o.Start ?? (up ? o.Min ?? low : o.Max ?? high), o.Min ?? low, o.Max ?? high);
        var min = o.Min ?? (up && (o.Start ?? 1) >= 1 ? 1 : low);
        var max = o.Max ?? (up || (o.Start ?? -1) > -1 ? high : -1);
        return Checked(o.Start ?? (up ? min : max), min, max);

        (long, long, long) Checked(long start, long min, long max) =>
            min >= max || start < min || start > max || min < low || max > high ? throw Err.Make("2200H", "The start, minimum and maximum do not go together.") : (start, min, max);
    }

    // ---- Constraints

    private static string NewName(TableDef t, string wanted)
    {
        var name = wanted;
        for (var n = 1; HasName(t, name); n++) name = $"{wanted}_{n}";
        return name;
    }

    private static bool HasName(TableDef t, string name) => Array.Exists(t.Indexes, i => t.Names.Equals(i.Name, name)) || Array.Exists(t.Checks, k => t.Names.Equals(k.Name, name)) || Array.Exists(t.Foreign, f => t.Names.Equals(f.Name, name)) || Array.Exists(t.Columns, c => c.DefaultName != null && t.Names.Equals(c.DefaultName, name));
    private StringComparer Names => Catalog.Dialect.Names;
    private bool Same(string? a, string? b) => Names.Equals(a, b);

    private TableDef With(TableDef t, ConstraintSpec s)
    {
        if (IsPg && s is KeySpec or CheckSpec && IsPg) return WithPg(t, s);
        if (Catalog.Dialect.Oracle) return WithOra(t, s);
        if (s.Name != null && HasName(t, s.Name)) throw Err.Make("42710", $"Table {t.Name} has a constraint or index {s.Name} already.");
        switch (s)
        {
            case KeySpec k:
            {
                var columns = Columns(t, k.Columns);
                if (k.Primary && t.PrimaryKey != null) throw Err.Make("42P16", $"Table {t.Name} has a primary key already.");
                foreach (var i in columns) CheckIndexable(t.Columns[i]);
                if (k.Primary) t = t with { Columns = [.. t.Columns.Select((x, i) => columns.Contains(i) ? x with { Nullable = false } : x)] };
                var name = k.Name ?? NewName(t, k.Primary ? $"PK_{t.Name}" : $"UQ_{t.Name}_{string.Join('_', k.Columns)}");
                return t with { Indexes = [.. t.Indexes, new IndexDef(name, columns, true) { Constraint = true, Primary = k.Primary, NullsDistinct = k.NullsDistinct }] };
            }
            case IndexSpec k:
                return t with { Indexes = [.. t.Indexes, Index(t, k.Name!, k.Columns, k.Unique, k.Filter, k.ExcludeNulls)] };
            case CheckSpec k:
                NoSubquery(k.Condition.E);
                return t with { Checks = [.. t.Checks, new CheckDef(k.Name ?? NewName(t, $"CK_{t.Name}"), k.Condition.Sql)] };
            case ForeignSpec f:
            {
                var columns = Columns(t, f.Columns);
                if (IsPg && temporary != null && Find<TableDef>(f.Target) == null && f.Target.Name != t.Name) throw Err.Make("42P16", "A temporary table can only refer to temporary tables.");
                var target = Find<TableDef>(f.Target) is { } found ? found.Id == t.Id ? t : found : throw Binder.NoTable(Catalog, f.Target);
                var targets = f.TargetColumns != null ? Columns(target, f.TargetColumns) : target.PrimaryKey?.Columns ?? throw Err.Make(IsPg ? "42704" : "42830", $"Table {target.Name} has no primary key to refer to.");
                if (targets.Length != columns.Length) throw Err.Make("42830", "The foreign key and what it refers to differ in length.");
                if (!Array.Exists(target.Indexes, i => i.IsKey && i.Columns.Length == targets.Length && i.Columns.All(targets.Contains)))
                    throw Err.Make("42830", $"The columns ({string.Join(", ", targets.Select(i => target.Columns[i].Name))}) of table {target.Name} have no primary key or unique constraint.");
                for (var i = 0; i < columns.Length; i++)
                    if (t.Columns[columns[i]].Type.Kind != target.Columns[targets[i]].Type.Kind)
                        throw Err.Make("42804", $"Column {t.Columns[columns[i]].Name} is {t.Columns[columns[i]].Type}, but {target.Name}.{target.Columns[targets[i]].Name} is {target.Columns[targets[i]].Type}.");
                var name = f.Name ?? (IsPg ? FreeName(t, $"{t.Name}_{Joined(f.Columns)}_fkey") : NewName(t, $"FK_{t.Name}_{string.Join('_', f.Columns)}"));
                return t with { Foreign = [.. t.Foreign, new ForeignDef(name, columns, target.Id, targets, f.OnDelete, f.OnUpdate) { Deferrable = f.Deferrable, Deferred = f.Deferred, Disabled = f.Off }] };
            }
            default: throw Err.Internal(s.GetType().Name);
        }
    }

    private static void CheckIndexable(ColumnDef x)
    {
        if (x.Type.Code == SqlTypeCode.Json) throw Err.Make("42804", $"Column {x.Name} is JSON, which cannot be a key or indexed.");
    }

    private void CreateIndex(CreateIndexStatement s)
    {
        var t = Table(s.Table);
        if (HasName(t, s.Name)) { if (s.IfNotExists) return; throw Err.Make("42P07", $"Table {t.Name} has an index or constraint {s.Name} already."); }
        Rebuild(t, t with { Indexes = [.. t.Indexes, Index(t, s.Name, s.Columns, s.Unique, s.Filter, s.ExcludeNulls)] });
    }

    private IndexDef Index(TableDef t, string name, List<string> names, bool unique, SourceExpr? filter, bool excludeNulls)
    {
        var columns = Columns(t, names);
        foreach (var i in columns) CheckIndexable(t.Columns[i]);
        if (filter != null) { NoSubquery(filter.E); TableRules.Test(t, filter.Sql); }
        return new IndexDef(name, columns, unique) { NullsDistinct = excludeNulls || !(unique && Catalog.Dialect.UniqueNulls), Filter = filter?.Sql };
    }

    // ---- Views and sequences

    private void CreateView(CreateViewStatement s)
    {
        var schema = SchemaOf(s.Name);
        if (IsPg && Catalog.Find(schema, s.Name.Name) is var taken && !(s.Replace && taken is ViewDef) && IsTaken(schema, s.Name.Name)) throw Err.Make(s.Replace && taken != null ? "42809" : "42P07", $"{s.Name.Name} exists already.");
        if (s.MustExist && Find<ViewDef>(s.Name) == null) throw Err.Make("42P01", $"There is no view {s.Name}.");
        if (!(s.Replace && Catalog.Find(schema, s.Name.Name) is ViewDef)) IsFree(schema, s.Name.Name, false);
        var q = new Binder(_root, IsPg ? c.Session.SearchPath : schema, [], false).Query(s.Query, null, null);
        if (IsPg && s.Columns != null && s.Columns.Count < q.Cols.Length) s = s with { Columns = [.. s.Columns, .. q.Cols.Skip(s.Columns.Count).Select(x => x.Name)] };
        if (s.Columns != null && s.Columns.Count != q.Cols.Length) throw Err.Make("42811", $"The query has {q.Cols.Length} column(s), but {s.Columns.Count} name(s) are given.");
        var names = s.Columns ?? [.. q.Cols.Select(x => x.Name)];
        if (names.Distinct(Names).Count() != names.Count) throw Err.Make("42701", "Two columns of the view have the same name.");
        var old = Catalog.Find(schema, s.Name.Name) as ViewDef;
        if (IsPg && old != null)
        {
            var before = new Binder(_root, old.Path ?? schema, [], false).Query(old.Query(Catalog.Dialect), null, null).Cols;
            if (before.Length > names.Count || before.Where((x, i) => old.Columns![i] != names[i] || !Equals(x.Type, q.Cols[i].Type)).Any()) throw Err.Make("42P16", $"CREATE OR REPLACE can only add columns to view {s.Name.Name}, not change those it has.");
        }
        // The names are fixed now, so that SELECT * keeps its meaning only as long as the tables do
        _root = _root.WithCatalog(Catalog.With(schema, s.Name.Name, new ViewDef(schema, s.Name.Name, [.. names], s.Sql) { Path = IsPg && c.Session.SearchPath != $"{schema}\0" ? c.Session.SearchPath : null, Triggers = old?.Triggers ?? [] }));
        if (s.Replace) CheckViews(false);
    }

    private void CreateProcedure(CreateProcedureStatement s)
    {
        if (s.MustExist && Find<ProcedureDef>(s.Name) == null) throw Err.Make("42P01", $"There is no procedure {s.Name}.");
        var schema = SchemaOf(s.Name);
        if (!(s.Replace && Catalog.Find(schema, s.Name.Name) is ProcedureDef)) IsFree(schema, s.Name.Name, false);
        _root = _root.WithCatalog(Catalog.With(schema, s.Name.Name, new ProcedureDef(schema, s.Name.Name, s.Sql)));
    }

    private void CreateSequence(CreateSequenceStatement s)
    {
        var schema = SchemaOf(s.Name);
        if (!IsFree(schema, s.Name.Name, s.IfNotExists)) return;
        var (start, min, max) = Range(s.Options.Type, s.Options);
        _root = _root.WithCatalog(Catalog.With(schema, s.Name.Name, new SequenceDef(schema, s.Name.Name, s.Options.Type, start, s.Options.Increment, min, max, s.Options.Cycle, new SequenceState(start))));
    }

    private void AlterSequence(AlterSequenceStatement s)
    {
        var old = Find<SequenceDef>(s.Name) ?? throw Err.Make("42704", $"There is no sequence {s.Name}.");
        var o = s.Options;
        var given = s.Given;
        var increment = given.Contains("INCREMENT") ? o.Increment : old.Increment;
        var (_, low, high) = Range(old.Type, new SequenceOptions { Increment = increment });
        var next = old with
        {
            Increment = increment, Cycle = given.Contains("CYCLE") ? o.Cycle : old.Cycle, Start = o.Start ?? old.Start,
            Min = given.Contains("MIN") ? o.Min ?? low : old.Min, Max = given.Contains("MAX") ? o.Max ?? high : old.Max, State = old.State.Copy()
        };
        if (next.Min >= next.Max) throw Err.Make("2200H", "The minimum must be below the maximum.");
        if (o.Restart) next.State.Restart((o.RestartWith ?? next.Start) + (s.IsGiven ? increment : 0));
        _root = _root.WithCatalog(Catalog.With(old.Schema, old.Name, next));
    }

    // ---- ALTER TABLE

    private void Alter(TableDef t, AlterAction action)
    {
        switch (action)
        {
            case AddColumn a: Add(t, a); break;
            case DropColumn a: Drop(t, a); break;
            case AddConstraint { Constraint: ForeignSpec f } a:
                t = Redefine(With(t, f));
                if (!a.NoCheck) CheckForeign(t);
                break;
            case AddConstraint { Constraint: IndexSpec i }: Rebuild(t, With(t, i)); break;
            case AddConstraint { Constraint: KeySpec k }:
                var keyed = Keyed(With(t, k));
                CheckNulls(t, keyed);
                Rebuild(t, keyed);
                break;
            case AddConstraint a:
                t = Redefine(With(t, a.Constraint));
                if (!a.NoCheck) CheckRows(t);
                break;
            case EnableConstraints a:
                if (a.Names?.Find(n => !Array.Exists(t.Checks, k => Same(k.Name, n)) && !Array.Exists(t.Foreign, f => Same(f.Name, n))) is { } none) throw Err.Make("42704", $"Table {t.Name} has no constraint {none}.");
                bool Named(string name) => a.Names == null || a.Names.Exists(n => Same(n, name));
                t = Redefine(t with
                {
                    Checks = [.. t.Checks.Select(k => Named(k.Name) ? k with { Disabled = !a.On } : k)], Foreign = [.. t.Foreign.Select(f => Named(f.Name) ? f with { Disabled = !a.On } : f)]
                });
                if (!a.On || !a.Check) break;
                CheckRows(t);
                foreach (var f in t.Foreign) if (Named(f.Name)) new Writer(At(_root)).CheckAll(t, f);
                break;
            case DropConstraint a: Drop(t, a); break;
            case RenameColumn a: Rename(t, a); break;
            case AlterColumn a: Change(t, a); break;
        }
    }

    private void CheckForeign(TableDef t) => new Writer(At(_root)).CheckAll(t, t.Foreign[^1]);

    private Ctx At(Root root) => new() { Root = root.Whole, Session = c.Session, Params = [], Rows = [], Cache = [], Now = c.Now, Cancel = c.Cancel };

    private void CheckNulls(TableDef old, TableDef def)
    {
        var cursor = _root.Table(old.Id).Rows.First();
        while (cursor.Next())
            for (var i = 0; i < def.Columns.Length; i++)
                if (!def.Columns[i].Nullable && cursor.Value[i].IsNull) throw Err.Make("23502", $"Column \"{def.Columns[i].Name}\" of table \"{def.Name}\" holds NULL.").For(def, null, def.Columns[i].Name);
    }

    private void CheckRows(TableDef t)
    {
        var rules = t.Rules(_root);
        var rc = rules.Begin(At(_root));
        var cursor = _root.Table(t.Id).Rows.First();
        while (cursor.Next()) rules.Finish(rc, t, (SqlValue[])cursor.Value.Clone());
    }

    private void Add(TableDef t, AddColumn a)
    {
        if (t.Find(a.Column.Name) >= 0) { if (a.IfNotExists) return; throw Err.Make("42701", $"Table {t.Name} has a column {a.Column.Name} already."); }
        if (IsPg) a = a with { Column = a.Column with { Type = Known(a.Column.Type) } };
        var column = IsPg ? DefinePg(t, a.Column) : Define(a.Column);
        if (column.Type.Code == SqlTypeCode.Null) column = column with { Type = TableRules.TypeOf(t with { Columns = Array.FindAll(t.Columns, o => o.Generated == null) }, column.Generated!) };
        if (column.Identity != null && t.IdentityColumn >= 0) throw Err.Make("42P16", "A table can have only one identity column.");
        var at = t.Columns.Length;
        var def = t with { Columns = [.. t.Columns, column] };
        foreach (var k in a.Column.Constraints) if (k is not ForeignSpec) def = With(def, k);
        def = Keyed(def);
        // Existing rows get what an INSERT without the column would give them
        var rules = def.Rules(_root);
        var rc = rules.Begin(At(_root));
        var identity = column.Identity == null ? _root.Table(t.Id).Identity : new SequenceState(column.Identity.Start);
        var probe = new TableData(def, new object(), identity);
        def = Rebuild(t, def, row =>
        {
            SqlValue[] wide = [.. row[..^1], SqlValue.Null, row[^1]];
            if (column.Generated == null && (!Catalog.Dialect.TSql || !column.Nullable || a.Column.WithValues)) wide[at] = TableRules.Default(rc, probe, at);
            // In Firebird, rows that exist pass no check
            if (Catalog.Dialect.Firebird) rules.Compute(rc, def, wide);
            else rules.Finish(rc, def, wide);
            return wide;
        }, identity);
        foreach (var k in a.Column.Constraints)
            if (k is ForeignSpec) { def = Redefine(With(def, k)); CheckForeign(def); }
    }

    private void Drop(TableDef t, DropColumn a)
    {
        var at = t.Find(a.Name);
        if (at < 0) { if (a.IfExists) return; Column(t, a.Name); }
        if (t.Columns.Length == 1) throw Err.Make("42P16", $"{a.Name} is the only column of table {t.Name}.");
        if (Catalog.Dialect.TSql)
        {
            if (Array.Find(t.Indexes, i => i.Columns.Contains(at) || i.Filter != null && Uses(i.Filter, a.Name)) is { } index) throw InUse($"index {index.Name}");
            if (Array.Find(t.Foreign, f => f.Columns.Contains(at)) is { } key) throw InUse($"foreign key {key.Name}");
            if (Array.Find(t.Checks, k => Uses(k.Sql, a.Name)) is { } condition) throw InUse($"check {condition.Name}");
        }
        if (IsPg && a.Cascade)
            foreach (var x in t.Columns.Where(x => x.Generated != null && x.Name != a.Name && Uses(x.Generated, a.Name)).Select(x => x.Name).ToList())
            {
                AlterPg(Catalog.Table(t.Id), new DropColumn(x, true, true));
                t = Catalog.Table(t.Id);
                at = t.Find(a.Name);
            }
        // What uses only this column goes with it; what uses others too needs CASCADE
        foreach (var i in t.Indexes)
            if (i.Constraint && i.Columns.Contains(at) && (i.Columns.Length > 1 && !IsPg || IsTarget(t, i)) && !a.Cascade) throw InUse($"constraint {i.Name}");
        foreach (var f in t.Foreign) if (f.Columns.Length > 1 && !IsPg && f.Columns.Contains(at) && !a.Cascade) throw InUse($"foreign key {f.Name}");
        if (a.Cascade) DropReferences(t, f => f.TargetColumns.Contains(at));
        t = Catalog.Table(t.Id);
        var checks = t.Checks.Where(k => !Uses(k.Sql, a.Name)).ToArray();
        if (Array.Find(t.Checks, k => Uses(k.Sql, a.Name) && t.Columns.Any(x => !Same(x.Name, a.Name) && Uses(k.Sql, x.Name))) is { } check && !a.Cascade && !IsPg) throw InUse($"check {check.Name}");
        if (Array.Find(t.Columns, x => x.Generated != null && !Same(x.Name, a.Name) && Uses(x.Generated, a.Name)) is { } g) throw InUse($"generated column {g.Name}");
        int Moved(int i) => i > at ? i - 1 : i;
        int[] Shift(int[] columns) => Array.ConvertAll(columns, Moved);
        var def = Keyed(t with
        {
            Columns = [.. t.Columns.Where((_, i) => i != at)], Checks = checks,
            Indexes = [.. t.Indexes.Where(i => !i.Columns.Contains(at) && !i.Include.Contains(at)).Select(i => i with { Columns = Shift(i.Columns), Include = Shift(i.Include) })],
            Foreign = [.. t.Foreign.Where(f => !f.Columns.Contains(at)).Select(f => f with { Columns = Shift(f.Columns), TargetColumns = f.Target == t.Id ? Shift(f.TargetColumns) : f.TargetColumns })]
        });
        Rebuild(t, def, row => [.. row[..at], .. row[(at + 1)..]]);
        // Others that refer to this table know its columns by number
        foreach (var other in Catalog.Tables.Where(o => o.Id != t.Id && o.Foreign.Any(f => f.Target == t.Id)).ToList())
            Redefine(other with { Foreign = [.. other.Foreign.Select(f => f.Target == t.Id ? f with { TargetColumns = Shift(f.TargetColumns) } : f)] });
        CheckViews(a.Cascade);

        DnpDbException InUse(string what) => Err.Make("2BP01", $"Column {a.Name} of table {t.Name} is used by {what}.");
    }

    private bool Uses(string sql, string column) => Lexer.Read(sql, Catalog.Dialect).Exists(k => Named(k, column));
    private bool Named(in Token k, string name) => k.Kind == TokenKind.Quoted && Same(k.Text, name) || k.Kind == TokenKind.Word && Same(Catalog.Dialect.LowerNames ? k.Text.ToLowerInvariant() : k.Text, name);

    private bool IsTarget(TableDef t, IndexDef i) =>
        Catalog.ReferencesTo(t.Id).Exists(r => r.Key.TargetColumns.Length == i.Columns.Length && r.Key.TargetColumns.All(i.Columns.Contains)
            // Another key on the same columns can take over
            && t.Indexes.Count(o => o.IsKey && o.Columns.Length == i.Columns.Length && o.Columns.All(i.Columns.Contains)) == 1);

    private void DropReferences(TableDef t, Func<ForeignDef, bool> which)
    {
        foreach (var other in Catalog.Tables.Where(o => o.Foreign.Any(f => f.Target == t.Id && which(f))).ToList())
            Redefine(other with { Foreign = [.. other.Foreign.Where(f => !(f.Target == t.Id && which(f)))] });
    }

    private void Drop(TableDef t, DropConstraint a)
    {
        if (a.Name == null) a = a with { Name = t.PrimaryKey?.Name ?? throw Err.Make("42704", $"Table {t.Name} has no primary key.") };
        if (Array.Find(t.Indexes, i => i.Constraint && Same(i.Name, a.Name)) is { } index)
        {
            if (IsTarget(t, index))
            {
                if (!a.Cascade) throw Err.Make("2BP01", $"A foreign key refers to constraint {a.Name}.");
                DropReferences(t, f => f.TargetColumns.Length == index.Columns.Length && f.TargetColumns.All(index.Columns.Contains));
                t = Catalog.Table(t.Id);
            }
            Rebuild(t, Keyed(t with { Indexes = [.. t.Indexes.Where(i => !Same(i.Name, a.Name))] }));
        }
        else if (Array.Exists(t.Checks, k => Same(k.Name, a.Name))) Redefine(t with { Checks = [.. t.Checks.Where(k => !Same(k.Name, a.Name))] });
        else if (Array.Exists(t.Foreign, f => Same(f.Name, a.Name))) Redefine(t with { Foreign = [.. t.Foreign.Where(f => !Same(f.Name, a.Name))] });
        else if (Catalog.Dialect.TSql && Array.FindIndex(t.Columns, x => x.Default != null && Same(DefaultName(t, Array.IndexOf(t.Columns, x)), a.Name)) is var at and >= 0)
            Redefine(t with { Columns = [.. t.Columns.Select((x, i) => i == at ? x with { Default = null, DefaultName = null } : x)] });
        else if (!a.IfExists) throw Err.Make("42704", $"Table {t.Name} has no constraint {a.Name}.");
    }

    /// <summary>The name of the constraint that SQL Server makes of a default.</summary>
    public static string DefaultName(TableDef t, int column) => t.Columns[column].DefaultName ?? $"DF__{t.Name}__{t.Columns[column].Name}";

    private void Rename(TableDef t, RenameColumn a)
    {
        var at = Column(t, a.From);
        if (t.Find(a.To) >= 0) throw Err.Make("42701", $"Table {t.Name} has a column {a.To} already.");
        Redefine(t with
        {
            Columns = [.. t.Columns.Select((x, i) => (i == at ? x with { Name = a.To } : x) with { Generated = x.Generated == null ? null : Replace(x.Generated) })],
            Checks = [.. t.Checks.Select(k => k with { Sql = Replace(k.Sql) })],
            Indexes = [.. t.Indexes.Select(i => i.Filter == null ? i : i with { Filter = Replace(i.Filter) })]
        });
        CheckViews(false);

        string Replace(string sql)
        {
            foreach (var k in Lexer.Read(sql, Catalog.Dialect).AsEnumerable().Reverse())
                if (Named(k, a.From)) sql = sql[..k.Start] + (Catalog.Dialect.MySql ? MySqlText.Quoted(a.To) : Quote(a.To)) + sql[k.End..];
            return sql;
        }
    }

    public static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private void Change(TableDef t, AlterColumn a)
    {
        // DBCC CHECKIDENT: the next number is one step further, unless none was given yet
        if (a.Change == ColumnChange.Reseed)
        {
            if (t.IdentityColumn < 0) throw Err.Make("42809", $"Table {t.Name} has no identity column.");
            var numbers = t.Columns[t.IdentityColumn].Identity!;
            var next = a.Identity!.RestartWith!.Value;
            Rebuild(t, t with { }, identity: new SequenceState(_root.Table(t.Id).Identity!.Next == numbers.Start ? next : next + numbers.Increment));
            return;
        }
        var at = Column(t, a.Name);
        var x = t.Columns[at];
        TableDef With(ColumnDef column) => t with { Columns = [.. t.Columns.Select((o, i) => i == at ? column : o)] };
        switch (a.Change)
        {
            case ColumnChange.SetDefault:
                if (x.Generated != null || x.Identity != null) throw Err.Make("42601", $"Column {x.Name} is generated, and cannot have a default.");
                if (Catalog.Dialect.TSql && x.Default != null) throw Err.Make("42P16", $"Column {x.Name} has a default already.");
                if (a.ConstraintName != null && HasName(t, a.ConstraintName)) throw Err.Make("42710", $"Table {t.Name} has a constraint or index {a.ConstraintName} already.");
                NoSubquery(a.Default!.E);
                Redefine(With(x with { Default = a.Default.Sql, DefaultName = a.ConstraintName }));
                break;
            case ColumnChange.DropDefault: Redefine(With(x with { Default = null })); break;
            case ColumnChange.SetNotNull:
                var strict = With(x with { Nullable = false });
                CheckNulls(t, strict);
                Redefine(strict);
                break;
            case ColumnChange.DropNotNull:
                if (t.PrimaryKey?.Columns.Contains(at) == true || x.Identity != null) throw Err.Make("42P16", $"Column {x.Name} is part of the primary key or an identity, and cannot be NULL.");
                Redefine(With(x with { Nullable = true }));
                break;
            case ColumnChange.DropExpression:
                if (x.Generated == null) throw Err.Make("42P16", $"Column {x.Name} is not generated.");
                Redefine(With(x with { Generated = null }));
                break;
            case ColumnChange.DropIdentity:
                if (x.Identity == null) throw Err.Make("42P16", $"Column {x.Name} is not an identity.");
                Rebuild(t, With(x with { Identity = null }));
                break;
            case ColumnChange.AddIdentity:
                if (t.IdentityColumn >= 0) throw Err.Make("42P16", "A table can have only one identity column.");
                if (x.Default != null || x.Generated != null) throw Err.Make("42601", $"Column {x.Name} has a default or expression.");
                var identity = Identity(x.Type, a.Identity!, a.Always);
                var state = new SequenceState(identity.Start);
                var cursor = _root.Table(t.Id).Rows.First();
                while (cursor.Next()) if (!cursor.Value[at].IsNull) state.Pass(cursor.Value[at].Bits, identity.Increment);
                var numbered = With(x with { Identity = identity, Nullable = false });
                CheckNulls(t, numbered);
                Rebuild(t, numbered, identity: state);
                break;
            case ColumnChange.RestartIdentity:
                if (x.Identity == null) throw Err.Make("42P16", $"Column {x.Name} is not an identity.");
                Rebuild(t, t with { }, identity: new SequenceState(a.Identity!.RestartWith ?? x.Identity.Start));
                break;
            case ColumnChange.Type:
                if (IsPg) { ChangeTypePg(t, a, at); break; }
                if (!Convert.CanCast(x.Type, a.Type!)) throw Err.Make("42846", $"{x.Type} cannot be converted to {a.Type}.");
                var changed = x with { Type = a.Type!, Identity = x.Identity == null ? null : Widen(x.Identity, x.Type, a.Type!) };
                foreach (var f in t.Foreign.Where(f => f.Columns.Contains(at)).Select(f => (f, Catalog.Table(f.Target).Columns[f.TargetColumns[Array.IndexOf(f.Columns, at)]].Type))
                    .Concat(Catalog.ReferencesTo(t.Id).Where(r => r.Key.TargetColumns.Contains(at)).Select(r => (r.Key, r.Table.Columns[r.Key.Columns[Array.IndexOf(r.Key.TargetColumns, at)]].Type))))
                    if (f.Item2.Kind != a.Type!.Kind) throw Err.Make("42804", $"Foreign key {f.Item1.Name} connects column {x.Name} with a column of type {f.Item2}.");
                Rebuild(t, Keyed(With(changed)), row =>
                {
                    var next = (SqlValue[])row.Clone();
                    // Text forms depend on the old type; what does not fit is an error, not cut off
                    var v = next[at];
                    if (!v.IsNull && a.Type!.IsString && v.Kind != Kind.String) v = Catalog.Dialect.String(Convert.ToText(v, x.Type));
                    next[at] = Convert.Store(v, a.Type!, x.Name, c.Zone);
                    Catalog.Dialect.Own(next);
                    return next;
                });
                if (!Catalog.Dialect.Firebird) CheckRows(Catalog.Table(t.Id));
                CheckViews(false);
                if (a.Nullable is { } nullable && nullable != x.Nullable && x.Identity == null)
                {
                    if (t.PrimaryKey?.Columns.Contains(at) == true) throw Err.Make("42P16", $"Column {x.Name} is part of the primary key, and cannot be NULL.");
                    Change(Catalog.Table(t.Id), new AlterColumn(a.Name, nullable ? ColumnChange.DropNotNull : ColumnChange.SetNotNull));
                }
                break;
        }

    }

    private static IdentityDef Widen(IdentityDef i, SqlType from, SqlType to)
    {
        var (_, _, oldMax) = Range(from, new SequenceOptions());
        var (_, _, max) = Range(to, new SequenceOptions());
        return i with { Max = i.Max == oldMax ? max : Math.Min(i.Max, max) };
    }

    // ---- RENAME, SET SCHEMA, DROP, TRUNCATE

    private void Rename(RenameStatement s)
    {
        if (s.Kind == "INDEX")
        {
            var parts = s.Name.Name.Split('\0');
            var (table, index) = parts.Length == 2 ? (Table(new ObjectName(s.Name.Schema, parts[0])), parts[1]) : (IndexOwner(s.Name), s.Name.Name);
            if (!Array.Exists(table.Indexes, i => Same(i.Name, index))) throw Err.Make("42704", $"Table {table.Name} has no index {index}.");
            if (HasName(table, s.To)) throw Err.Make("42710", $"Table {table.Name} has a constraint or index {s.To} already.");
            Redefine(table with { Indexes = [.. table.Indexes.Select(i => Same(i.Name, index) ? i with { Name = s.To } : i)] });
            return;
        }
        if (s.Kind == "SEQUENCE")
        {
            var q = Find<SequenceDef>(s.Name) ?? throw Err.Make("42704", $"There is no sequence {s.Name}.");
            IsFree(q.Schema, s.To, false);
            _root = _root.WithCatalog(Catalog.Without(q.Schema, q.Name).With(q.Schema, s.To, q with { Name = s.To }));
            CheckDefaults();
            return;
        }
        var t = Table(s.Name);
        IsFree(t.Schema, s.To, false);
        Replace(t, t with { Name = s.To });
    }

    private void Replace(TableDef t, TableDef def)
    {
        var data = _root.Table(t.Id);
        _root = _root.WithTable(Catalog.Without(t.Schema, t.Name).With(def.Schema, def.Name, def), def, token => data.Redefine(def, token, data.Identity));
        def.Rules(_root);
        CheckViews(false);
    }

    private void Move(MoveStatement s)
    {
        var schema = SchemaOf(new ObjectName(s.Schema, ""));
        if (s.Kind == "SEQUENCE")
        {
            var q = Find<SequenceDef>(s.Name) ?? throw Err.Make("42704", $"There is no sequence {s.Name}.");
            if (Same(q.Schema, schema)) return;
            IsFree(schema, q.Name, false);
            _root = _root.WithCatalog(Catalog.Without(q.Schema, q.Name).With(schema, q.Name, q with { Schema = schema }));
            CheckDefaults();
            return;
        }
        var t = Table(s.Name);
        if (Same(t.Schema, schema)) return;
        IsFree(schema, t.Name, false);
        Replace(t, t with { Schema = schema });
    }

    private void ChangeTypePg(TableDef t, AlterColumn a, int at)
    {
        var (x, type) = (t.Columns[at], a.Type!);
        if (Array.Find(t.Columns, o => !o.Hidden && o.Generated != null && Uses(o.Generated, x.Name)) is { } made) throw Err.Make("0A000", $"Column {x.Name} is used by generated column {made.Name}.");
        var changed = x with { Type = type with { Domain = null }, Domain = type.Domain, Identity = x.Identity == null ? null : Widen(x.Identity, x.Type, type) };
        // The new value is an expression of the old row
        var b = new Binder(_root, c.Session.SearchPath, [], false);
        var slot = b.NewSlot();
        var scope = new Scope(null, null) { Sources = [new Source(t.Name, t.Schema, slot, Array.ConvertAll(t.Columns, o => new Col(o.Name, o.Type)))], Place = "USING" };
        var value = a.Using == null ? new XCol(slot, at, x.Type, x.Name) : b.Bind(a.Using.E, scope);
        value = b.AssignedPg(value, changed.Type) ?? throw Err.Make("42804", $"Column {x.Name} is {PostgreSqlText.NameOf(x.Type)}, which becomes {PostgreSqlText.NameOf(type)} only with USING.");
        if (x.Default != null)
        {
            var normal = b.Bind(Parser.ParseExpression(x.Default, Catalog.Dialect), new Scope(null, null) { Place = "DEFAULT" });
            if (b.AssignedPg(b.AssignedPg(normal, x.Type)!, changed.Type) == null) throw Err.Make("42804", $"The default of column {x.Name} cannot become {PostgreSqlText.NameOf(type)}.");
        }
        var run = At(_root);
        run.Rows = new SqlValue[]?[b.Slots];
        run.Cache = new object?[b.Caches];
        var def = Keyed(t with { Columns = [.. t.Columns.Select((o, i) => i == at ? changed : o)] });
        foreach (var i in def.Indexes) if (i.Columns.Contains(at) && i.Method == "btree") CheckSortable(changed);
        var rules = def.Rules(_root);
        var rc = rules.Begin(At(_root));
        Rebuild(t, def, row =>
        {
            var next = (SqlValue[])row.Clone();
            run.Rows[slot] = row;
            next[at] = Convert.Store(value.Eval(run), changed.Type, x.Name, c.Zone);
            rules.Finish(rc, def, next);
            return next;
        });
        CheckViews(false);
    }

    private void CheckDefaults()
    {
        if (Catalog.Dialect.Oracle) return;
        foreach (var t in Catalog.Tables.Where(t => t.Columns.Any(x => x.Default != null)))
        {
            try { _ = new TableRules(t, _root); }
            catch (DnpDbException ex) { throw Err.Make("2BP01", $"Table {t.Name} depends on this: {ex.Message}"); }
        }
    }

    private TableDef IndexOwner(ObjectName index)
    {
        var owners = Catalog.Tables.Where(t => (index.Schema == null || Same(t.Schema, index.Schema)) && t.Indexes.Any(i => !i.Constraint && Same(i.Name, index.Name))).ToList();
        return owners.Count switch
        {
            1 => owners[0],
            0 => throw Err.Make("42704", $"There is no index {index}."),
            _ => throw Err.Make("42725", $"Several tables have an index {index}. Name the table: DROP INDEX {index} ON table.")
        };
    }

    private void Drop(DropStatement s)
    {
        switch (s.Kind)
        {
            case "INDEX":
                TableDef owner;
                try { owner = s.On != null ? Table(s.On) : IndexOwner(s.Name); }
                catch (DnpDbException ex) when (s.IfExists && ex.SqlState is "42704" or "42P01" && s.IfExists) { return; }
                if (Array.Find(owner.Indexes, i => Same(i.Name, s.Name.Name)) is not { } index)
                {
                    if (s.IfExists) return;
                    throw Err.Make("42704", $"Table {owner.Name} has no index {s.Name.Name}.");
                }
                if (index.Constraint) throw Err.Make("2BP01", $"{index.Name} is a constraint. Use ALTER TABLE {owner.Name} DROP CONSTRAINT.");
                if (IsTarget(owner, index)) throw Err.Make("2BP01", $"A foreign key refers to index {index.Name}.");
                Rebuild(owner, owner with { Indexes = [.. owner.Indexes.Where(i => i.Name != index.Name)] });
                return;
            case "SCHEMA":
                if (Catalog.Schema(s.Name.Name) == null) { if (s.IfExists) return; throw Err.Make("3F000", $"There is no schema {s.Name.Name}."); }
                if (Same(s.Name.Name, Catalog.Dialect.DefaultSchema)) throw Err.Make("42501", $"Schema {Catalog.Dialect.DefaultSchema} cannot be dropped.");
                var inside = Catalog.Views.Select(v => (v.Schema, v.Name, Kind: "VIEW")).Concat(Catalog.Tables.Select(t => (t.Schema, t.Name, Kind: "TABLE")))
                    .Concat(Catalog.Sequences.Select(q => (q.Schema, q.Name, Kind: "SEQUENCE"))).Concat(Catalog.Procedures.Select(p => (p.Schema, p.Name, Kind: "PROCEDURE"))).Where(o => Same(o.Schema, s.Name.Name)).ToList();
                if (inside.Count > 0 && !s.Cascade) throw Err.Make("2BP01", $"Schema {s.Name.Name} is not empty. Add CASCADE to drop what is in it.");
                foreach (var o in inside) Drop(new DropStatement(o.Kind, new ObjectName(o.Schema, o.Name), true, true));
                _root = _root.WithCatalog(Catalog.WithoutSchema(s.Name.Name));
                return;
            case "VIEW":
                if (Find<ViewDef>(s.Name) is not { } view) { if (s.IfExists) return; throw Err.Make("42P01", $"There is no view {s.Name}."); }
                _root = _root.WithCatalog(Catalog.Without(view.Schema, view.Name));
                CheckViews(s.Cascade);
                return;
            case "PROCEDURE":
                if (Find<ProcedureDef>(s.Name) is not { } procedure) { if (s.IfExists) return; throw Err.Make("42704", $"There is no procedure {s.Name}."); }
                _root = _root.WithCatalog(Catalog.Without(procedure.Schema, procedure.Name));
                return;
            case "SEQUENCE":
                if (Find<SequenceDef>(s.Name) is not { } sequence) { if (s.IfExists) return; throw Err.Make("42704", $"There is no sequence {s.Name}."); }
                _root = _root.WithCatalog(Catalog.Without(sequence.Schema, sequence.Name));
                CheckDefaults();
                return;
            default:
                if (Find<TableDef>(s.Name) is not { } t) { if (s.IfExists) return; throw Binder.NoTable(Catalog, s.Name); }
                if (Catalog.ReferencesTo(t.Id).Find(r => r.Table.Id != t.Id) is { Key: not null } used && !s.Cascade && !Catalog.Dialect.DropsReferences) throw Err.Make("2BP01", $"Foreign key {used.Key.Name} of table {used.Table.Name} refers to table {t.Name}.");
                DropReferences(t, _ => true);
                _root = _root.WithTable(Catalog.Without(t.Schema, t.Name), t, _ => null);
                CheckViews(s.Cascade);
                return;
        }
    }

    private void Truncate(TruncateStatement s)
    {
        var t = Table(s.Table);
        if (Catalog.ReferencesTo(t.Id).Exists(r => r.Table.Id != t.Id)) throw Err.Make("2BP01", $"Another table refers to {t.Name}. Use DELETE.");
        var identity = s.RestartIdentity && t.IdentityColumn >= 0 ? new SequenceState(t.Columns[t.IdentityColumn].Identity!.Start) : _root.Table(t.Id).Identity;
        Put(t, token => new TableData(t, token, identity) { NextRowId = _root.Table(t.Id).NextRowId });
    }
}
