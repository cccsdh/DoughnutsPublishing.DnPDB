namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What PostgreSQL defines in its own way: enums, domains, indexes on expressions, materialized views, and names of its own.</summary>
internal sealed partial class Ddl
{
    private bool IsPg => Catalog.Dialect.Postgres;

    // Gives the number of rows, or null for a statement that is like those of others
    private int? RunPg(Statement s)
    {
        if (temporary == null && IsTemporary(s)) return RunTemporary(s);
        switch (s)
        {
            case CreateRoutineStatement x: CreateRoutine(x); return 0;
            case AlterRoutineStatement x: AlterRoutine(x); return 0;
            case CreateTriggerStatement x: CreateTrigger(x); return 0;
            case CreateTableStatement x: return CreateTablePg(x);
            case CreateIndexStatement x: CreateIndexPg(x); return 0;
            case CreateSequenceStatement x: CreateSequencePg(x); return 0;
            case AlterSequenceStatement x: AlterSequencePg(x); return 0;
            case CreateEnumStatement x:
            {
                var schema = SchemaOf(x.Name);
                FreeType(schema, x.Name.Name);
                if (x.Labels.Distinct().Count() != x.Labels.Count) throw Err.Make("23505", "A value is named twice.");
                PutType(schema, x.Name.Name, new EnumDef(schema, x.Name.Name, [.. x.Labels.Select((l, i) => (l, (i + 1) * EnumDef.Step))]));
                return 0;
            }
            case AlterEnumStatement x: AlterEnum(x); return 0;
            case CreateDomainStatement x:
            {
                var schema = SchemaOf(x.Name);
                FreeType(schema, x.Name.Name);
                var type = Known(x.Type);
                if (type.Domain != null) throw Err.Unsupported("A domain made of another one");
                var checks = new List<CheckDef>();
                foreach (var (name, condition) in x.Checks) checks.Add(new CheckDef(name ?? Free($"{x.Name.Name}_check", n => checks.Exists(k => k.Name == n)), condition.Sql));
                var def = new DomainDef(schema, x.Name.Name, type, x.NotNull, x.Default?.Sql, [.. checks]);
                _ = new DomainRules(def, _root);
                PutType(schema, x.Name.Name, def);
                return 0;
            }
            case AlterDomainStatement x: AlterDomain(x); return 0;
            case RefreshStatement x: Refresh(x); return 0;
            case AlterTableStatement x:
                if (Find<TableDef>(x.Name) == null && x.IfExists) return 0;
                foreach (var a in x.Actions) AlterPg(Table(x.Name), a);
                return 0;
            case RenameStatement x: RenamePg(x); return 0;
            case MoveStatement x: MovePg(x); return 0;
            case DropStatement x: DropPg(x); return 0;
            case TruncateStatement x: TruncatePg(x); return 0;
            default: return null;
        }
    }

    // ---- Names

    // A name with the first number that makes it free
    private static string Free(string wanted, Func<string, bool> taken)
    {
        if (wanted.Length > 63) wanted = wanted[..63];
        var name = wanted;
        for (var n = 1; taken(name); n++) name = $"{wanted}{n}";
        return name;
    }

    // Tables, indexes, sequences and views of a schema share their names
    private bool IsTaken(string schema, string name) => Catalog.Find(schema, name) != null || Catalog.Tables.Any(t => t.Schema == schema && Array.Exists(t.Indexes, i => i.Name == name));
    private string FreeName(TableDef t, string wanted) => Free(wanted, n => IsTaken(t.Schema, n) || HasName(t, n) || n == t.Name);

    private static string Joined(IEnumerable<string> columns) => string.Join('_', columns);

    // ---- Types

    private SqlType Known(SqlType t) => new Binder(_root, c.Session.SearchPath, [], false).Known(t);

    private void FreeType(string schema, string name)
    {
        if (Catalog.FindType(schema, name) != null || Catalog.Find(schema, name) != null) throw Err.Make("42710", $"There is a type {name} already.");
    }

    private void PutType(string schema, string name, object def) => _root = _root.WithCatalog(Catalog.With(schema, Catalog.TypeName(name), def));

    private T? FindType<T>(ObjectName n) where T : class
    {
        foreach (var schema in n.Schema != null ? [n.Schema] : c.Session.Path) if (Catalog.FindType(schema, n.Name) is { } found) return found as T;
        return null;
    }

    private static DnpDbException NoType(ObjectName n) => Err.Make("42704", $"There is no type {n}.");

    private static bool Has(SqlType t, EnumDef e) => (t.Element ?? t).Enum == e;
    private static SqlType With(SqlType t, EnumDef e) => t.Element is { } item ? t with { Element = With(item, e) } : t with { Enum = e };

    private void AlterEnum(AlterEnumStatement s)
    {
        var e = FindType<EnumDef>(s.Name) ?? throw NoType(s.Name);
        if (s.NewName != null)
        {
            if (e.Find(s.Label) is not { } old) throw Err.Make("22023", $"{e.Name} has no value {s.Label}.");
            if (e.Find(s.NewName) != null) throw Err.Make("42710", $"{e.Name} has a value {s.NewName} already.");
            // Definitions are kept as text, so they get the new name as well
            foreach (var t in Catalog.Tables.Where(t => Array.Exists(t.Columns, x => Has(x.Type, e))).ToList())
                _root = _root.WithCatalog(Catalog.With(t.Schema, t.Name, t with
                {
                    Columns = Array.ConvertAll(t.Columns, x => x with { Default = Has(x.Type, e) ? Renamed(x.Default) : x.Default, Generated = Renamed(x.Generated) }),
                    Checks = Array.ConvertAll(t.Checks, k => k with { Sql = Renamed(k.Sql)! }), Indexes = Array.ConvertAll(t.Indexes, i => i with { Filter = Renamed(i.Filter) })
                }));
            Retype(e, e with { Values = Array.ConvertAll(e.Values, v => v.Label == s.Label ? (s.NewName, v.Order) : v) }, old.Bits, s.NewName);
            foreach (var v in Catalog.Views.ToList())
            {
                try { new Binder(_root, v.Path ?? v.Schema, [], false).Query(v.Query(Catalog.Dialect), null, null); }
                catch (DnpDbException ex) when (ex.SqlState == "22P02") { _root = _root.WithCatalog(Catalog.With(v.Schema, v.Name, v with { Sql = Renamed(v.Sql)! })); }
            }
            return;
        }
        if (e.Find(s.Label) != null) { if (s.IfNotExists) return; throw Err.Make("42710", $"{e.Name} has a value {s.Label} already."); }
        var values = e.Values.ToList();
        var at = values.Count;
        if (s.Neighbour != null)
        {
            at = values.FindIndex(v => v.Label == s.Neighbour);
            if (at < 0) throw Err.Make("22023", $"{e.Name} has no value {s.Neighbour}.");
            if (!s.Before) at++;
        }
        var low = at > 0 ? values[at - 1].Order : values.Count > 0 ? values[0].Order - 2 * EnumDef.Step : 0;
        var high = at < values.Count ? values[at].Order : low + 2 * EnumDef.Step;
        if (high - low < 2) throw Err.Make("54000", "There is no room between these two values any more.");
        values.Insert(at, (s.Label, low + (high - low) / 2));
        Retype(e, e with { Values = [.. values] });

        string? Renamed(string? sql)
        {
            if (sql != null)
                foreach (var k in Lexer.Read(sql, Catalog.Dialect).AsEnumerable().Reverse())
                    if (k.Kind == TokenKind.String && k.Text == s.Label) sql = sql[..k.Start] + PostgreSqlFunctions.Literal(s.NewName!) + sql[k.End..];
            return sql;
        }
    }

    // Every column that has the type gets its new form, and if a value has another name, every row
    private void Retype(EnumDef old, EnumDef e, long order = 0, string? label = null)
    {
        _root = _root.WithCatalog(Catalog.Without(old.Schema, Catalog.TypeName(old.Name)).With(e.Schema, Catalog.TypeName(e.Name), e));
        foreach (var d in Catalog.Domains.Where(d => Has(d.Type, old)).ToList()) PutType(d.Schema, d.Name, d with { Type = With(d.Type, e) });
        foreach (var t in Catalog.Tables.Where(t => Array.Exists(t.Columns, x => Has(x.Type, old))).ToList())
        {
            var def = t with { Columns = Array.ConvertAll(t.Columns, x => Has(x.Type, old) ? x with { Type = With(x.Type, e) } : x) };
            if (label == null) Redefine(def);
            else Rebuild(t, def, row => Array.ConvertAll(row, (v) => v.Kind == Kind.Array ? SqlValue.Array(Array.ConvertAll(v.AsArray, Named)) : Named(v)));
        }

        SqlValue Named(SqlValue v) => v.Kind == Kind.Enum && v.Bits == order ? SqlValue.Enum(order, label!) : v;
    }

    private void AlterDomain(AlterDomainStatement s)
    {
        var d = FindType<DomainDef>(s.Name) ?? throw NoType(s.Name);
        var next = s.What switch
        {
            "SET NOT NULL" => d with { NotNull = true },
            "DROP NOT NULL" => d with { NotNull = false },
            "SET DEFAULT" => d with { Default = s.E!.Sql },
            "DROP DEFAULT" => d with { Default = null },
            "ADD" => d with { Checks = [.. d.Checks, new CheckDef(s.Constraint ?? Free($"{d.Name}_check", n => Array.Exists(d.Checks, k => k.Name == n)), s.E!.Sql)] },
            _ when Array.Exists(d.Checks, k => k.Name == s.Constraint) => d with { Checks = Array.FindAll(d.Checks, k => k.Name != s.Constraint) },
            _ when s.IfExists => d,
            _ => throw Err.Make("42704", $"Domain {d.Name} has no constraint {s.Constraint}.")
        };
        _ = new DomainRules(next, _root);
        PutType(d.Schema, d.Name, next);
        foreach (var t in Users(d))
        {
            var def = Redefine(t with { });
            if (s.What is "ADD" or "SET NOT NULL") CheckRows(def);
        }
    }

    private static string Key(DomainDef d) => $"{d.Schema}.{d.Name}";
    private List<TableDef> Users(DomainDef d) => [.. Catalog.Tables.Where(t => Array.Exists(t.Columns, x => x.Domain == Key(d)))];

    // ---- CREATE TABLE

    private int CreateTablePg(CreateTableStatement s)
    {
        var schema = SchemaOf(s.Name);
        if (IsTaken(schema, s.Name.Name)) return s.IfNotExists ? 0 : throw Err.Make("42P07", $"{s.Name.Name} exists already.");
        if (s.As != null)
        {
            var rows = CreateTableAs(s, schema);
            if (s.Materialized != null) Redefine(Table(new ObjectName(schema, s.Name.Name)) with { Materialized = s.Materialized });
            return rows;
        }
        var (columns, constraints, indexes) = (new List<ColumnSpec>(), s.Constraints.ToList(), new List<(IndexDef, TableDef)>());
        foreach (var x in s.Columns)
        {
            if (x.Like == null) columns.Add(x with { Type = Known(x.Type) });
            else Like(x);
        }
        var names = new HashSet<string>();
        foreach (var x in columns) if (!names.Add(x.Name)) throw Err.Make("42701", $"Column {x.Name} is defined twice.");
        if (columns.Count(x => x.Identity != null) > 1) throw Err.Unsupported("A table with several identity columns");
        var t = new TableDef(NewId, schema, s.Name.Name, []) { Dialect = Catalog.Dialect };
        t = t with { Columns = [.. columns.Select(x => DefinePg(t, x))] };
        if (constraints.Concat(columns.SelectMany(x => x.Constraints)).Count(k => k is KeySpec { Primary: true }) > 1) throw Err.Make("42P16", $"Table {t.Name} has more than one primary key.");
        // Those of the columns come after those of the table, except for the primary key
        foreach (var k in columns.SelectMany(x => x.Constraints).Concat(constraints)) if (k is not ForeignSpec) t = With(t, k);
        t = Keyed(t);
        Put(t, token => new TableData(t, token, t.IdentityColumn >= 0 ? new SequenceState(t.Columns[t.IdentityColumn].Identity!.Start) : null));
        t.Rules(_root);
        foreach (var (i, from) in indexes) CreateIndexPg(new CreateIndexStatement("", new ObjectName(schema, t.Name), [], i.Unique, false) { Keys = KeysOf(from, i), Method = i.Method, ExcludeNulls = i.NullsDistinct, Filter = i.Filter == null ? null : Parsed(i.Filter) });
        t = Catalog.Table(t.Id);
        foreach (var k in columns.SelectMany(x => x.Constraints).Concat(constraints)) if (k is ForeignSpec) t = Redefine(With(t, k));
        return 0;

        void Like(ColumnSpec x)
        {
            var from = Find<TableDef>(x.Like!) ?? new Binder(c.Root, c.Session.SearchPath, [], false).Table(x.Like!);
            foreach (var o in from.Shown)
            {
                columns.Add(new ColumnSpec(o.Name, o.Type with { Domain = o.Domain })
                {
                    NotNull = !o.Nullable, Default = o.Default != null && x.Including.Contains("DEFAULTS") ? Parsed(o.Default) : null, Generated = o.Generated != null && x.Including.Contains("GENERATED") ? Parsed(o.Generated) : null,
                    Identity = o.Identity is { } i && x.Including.Contains("IDENTITY") ? new SequenceOptions { Start = i.Start, Increment = i.Increment, Min = i.Min, Max = i.Max, Cycle = i.Cycle } : null, IdentityAlways = o.Identity?.Always == true
                });
            }
            if (x.Including.Contains("CONSTRAINTS")) constraints.AddRange(from.Checks.Select(k => new CheckSpec(Parsed(k.Sql)) { Name = k.Name }));
            if (!x.Including.Contains("INDEXES")) return;
            foreach (var i in from.Indexes)
                if (i.Constraint) constraints.Add(new KeySpec(i.Primary, [.. i.Columns.Select(n => from.Columns[n].Name)], i.NullsDistinct));
                else indexes.Add((i, from));
        }
    }

    private SourceExpr Parsed(string sql) => new(Parser.ParseExpression(sql, Catalog.Dialect), sql);

    private ColumnDef DefinePg(TableDef t, ColumnSpec s)
    {
        if (s.Serial)
        {
            var name = FreeName(t, $"{t.Name}_{s.Name}_seq");
            var (start, min, max) = Range(s.Type, new SequenceOptions());
            _root = _root.WithCatalog(Catalog.With(t.Schema, name, new SequenceDef(t.Schema, name, s.Type, start, 1, min, max, false, new SequenceState(start)) { Owner = (t.Id, s.Name) }));
            s = s with { Default = Parsed(NextValue(t.Schema, name)) };
        }
        var column = Define(s);
        if (column.Identity != null) column = column with { Identity = column.Identity with { Sequence = s.Identity!.Sequence ?? FreeName(t, $"{t.Name}_{s.Name}_seq") } };
        return column with { Type = s.Type with { Domain = null }, Domain = s.Type.Domain };
    }

    private static string NextValue(string schema, string name) => $"nextval({PostgreSqlFunctions.Literal((schema == "public" ? "" : PostgreSqlText.Quoted(schema) + ".") + PostgreSqlText.Quoted(name))}::regclass)";

    private void Refresh(RefreshStatement s)
    {
        if (Find<TableDef>(s.Name) is not { Materialized: { } sql } t) throw Err.Make("42809", $"{s.Name} is no materialized view.");
        var rows = s.WithData ? RowsOf(Parser.ParseQuery(sql, Catalog.Dialect), t.Columns, t.Schema) : [];
        Fill(t, rows);
    }

    // ---- Constraints

    private TableDef WithPg(TableDef t, ConstraintSpec s)
    {
        if (s.Name != null && HasName(t, s.Name)) throw Err.Make(s is KeySpec ? "42P07" : "42710", $"Table {t.Name} has a constraint or index {s.Name} already.");
        switch (s)
        {
            case KeySpec { Index: { } given } k:
            {
                var index = Array.Find(t.Indexes, i => i.Name == given) ?? throw Err.Make("42704", $"Table {t.Name} has no index {given}.");
                if (!index.IsKey || Array.Exists(index.Columns, i => t.Columns[i].Hidden)) throw Err.Make("42809", $"{given} is no unique index on columns.");
                if (k.Primary) t = NotNull(t, index.Columns);
                return t with { Indexes = Array.ConvertAll(t.Indexes, i => i == index ? i with { Name = k.Name ?? given, Constraint = true, Primary = k.Primary, Deferrable = k.Deferrable, Deferred = k.Deferred } : i) };
            }
            case KeySpec k:
            {
                var columns = ColumnsPg(t, k.Columns);
                if (k.Primary && t.PrimaryKey != null) throw Err.Make("42P16", $"Table {t.Name} has a primary key already.");
                foreach (var i in columns) CheckSortable(t.Columns[i]);
                if (k.Name != null && IsTaken(t.Schema, k.Name)) throw Err.Make("42P07", $"{k.Name} exists already.");
                if (k.Primary) t = NotNull(t, columns);
                var name = k.Name ?? FreeName(t, k.Primary ? $"{t.Name}_pkey" : $"{t.Name}_{Joined([.. k.Columns, .. k.Include ?? []])}_key");
                return t with
                {
                    Indexes = [.. t.Indexes, new IndexDef(name, columns, true) { Constraint = true, Primary = k.Primary, NullsDistinct = k.NullsDistinct, Deferrable = k.Deferrable, Deferred = k.Deferred, Include = k.Include == null ? [] : ColumnsPg(t, k.Include) }]
                };
            }
            case CheckSpec k:
            {
                NoSubquery(k.Condition.E);
                var used = t.Shown.Where(x => Uses(k.Condition.Sql, x.Name)).ToList();
                var name = k.Name ?? FreeName(t, used.Count == 1 ? $"{t.Name}_{used[0].Name}_check" : $"{t.Name}_check");
                return t with { Checks = [.. t.Checks, new CheckDef(name, k.Condition.Sql)] };
            }
            default: throw Err.Internal(s.GetType().Name);
        }

        static TableDef NotNull(TableDef t, int[] columns) => t with { Columns = [.. t.Columns.Select((x, i) => columns.Contains(i) ? x with { Nullable = false } : x)] };
    }

    private static int[] ColumnsPg(TableDef t, List<string> names)
    {
        var columns = names.ConvertAll(n => t.Find(n) is >= 0 and var i ? i : throw Err.Make("42703", $"Column {n} named in the key does not exist."));
        return columns.Distinct().Count() == columns.Count ? [.. columns] : throw Err.Make("42701", "A column is named twice.");
    }

    private static void CheckSortable(ColumnDef x)
    {
        if ((x.Type.Element ?? x.Type) is { Code: SqlTypeCode.Json, Variant: not Variant.Jsonb }) throw Err.Make("42704", $"Column {x.Name} is json, which has no order. Use jsonb.");
    }

    // ---- Indexes

    private void CreateIndexPg(CreateIndexStatement s)
    {
        var t = Table(s.Table);
        if (s.Name.Length > 0 && (IsTaken(t.Schema, s.Name) || HasName(t, s.Name))) { if (s.IfNotExists) return; throw Err.Make("42P07", $"{s.Name} exists already."); }
        if (s.Unique && s.Method != "btree") throw Err.Make("0A000", $"An index with the method {s.Method} cannot be unique.");
        var (columns, options, parts) = (new List<int>(), new List<string>(), new List<string>());
        foreach (var k in s.Keys!)
        {
            options.Add(k.Options);
            if (k.E.E is ColumnExpr { Parts: [var name] })
            {
                var i = t.Find(name);
                columns.Add(i >= 0 ? i : throw Err.Make("42703", $"Table {t.Name} has no column {name}."));
                if (s.Method is "btree") CheckSortable(t.Columns[i]);
                parts.Add(name);
                continue;
            }
            NoSubquery(k.E.E);
            parts.Add(k.E.E is FunctionExpr f && (f.Called != null || char.IsLetter(f.Name[0])) ? f.Called?.Name ?? f.Name.ToLowerInvariant() : "expr");
            var known = HiddenColumn(t, k.E.Sql);
            if (known >= 0) { columns.Add(known); continue; }
            columns.Add(t.Columns.Length);
            var at = 1;
            while (t.Find($"\u0001{at}") >= 0) at++;
            t = t with { Columns = [.. t.Columns, new ColumnDef($"\u0001{at}", TableRules.TypeOf(t, k.E.Sql, _root)) { Generated = k.E.Sql, Hidden = true }] };
        }
        var index = new IndexDef(s.Name.Length > 0 ? s.Name : FreeName(t, $"{t.Name}_{Joined(parts)}_idx"), [.. columns], s.Unique)
        {
            NullsDistinct = s.ExcludeNulls, Filter = s.Filter?.Sql, Method = s.Method, Options = options.Exists(o => o.Length > 0) ? [.. options] : null, Include = s.Include == null ? [] : ColumnsPg(t, s.Include)
        };
        if (s.Filter != null) { NoSubquery(s.Filter.E); TableRules.Test(t, s.Filter.Sql); }
        var def = t with { Indexes = [.. t.Indexes, index] };
        var old = Catalog.Table(t.Id);
        var rules = def.Rules(_root);
        var rc = rules.Begin(At(_root));
        var more = def.Columns.Length - old.Columns.Length;
        Rebuild(old, def, more == 0 ? null : row =>
        {
            SqlValue[] wide = [.. row[..^1], .. new SqlValue[more], row[^1]];
            rules.Finish(rc, def, wide);
            return wide;
        });
    }

    /// <summary>The column that holds the values of an expression for an index, or -1.</summary>
    public static int HiddenColumn(TableDef t, string sql)
    {
        var wanted = Plain(sql);
        return Array.FindIndex(t.Columns, x => x.Hidden && Plain(x.Generated!) == wanted);

        // The same words, whatever blanks and parentheses are around them
        string Plain(string s)
        {
            var words = Lexer.Read(s, t.Dialect).Select(k => k.Kind switch { TokenKind.Word => k.Text.ToLowerInvariant(), TokenKind.String => "'" + k.Text + "'", TokenKind.End => "", _ => k.Text }).ToList();
            while (words is ["(", ..] && Closes()) words = words[1..^2].Append("").ToList();
            return string.Join(' ', words);

            bool Closes()
            {
                var depth = 0;
                for (var i = 0; i < words.Count; i++)
                    if (words[i] == "(") depth++;
                    else if (words[i] == ")" && --depth == 0) return i == words.Count - 2;
                return false;
            }
        }
    }

    private List<IndexKey> KeysOf(TableDef t, IndexDef i) => [.. i.Columns.Select((n, k) => new IndexKey(Parsed(t.Columns[n].Hidden ? t.Columns[n].Generated! : PostgreSqlText.Quoted(t.Columns[n].Name)), i.Options?[k] ?? ""))];

    // Drops an index, and the columns that only it needed
    private TableDef DropIndexPg(TableDef t, string name)
    {
        t = Rebuild(t, t with { Indexes = [.. t.Indexes.Where(i => i.Name != name)] });
        while (Array.Find(t.Columns, x => x.Hidden && !Array.Exists(t.Indexes, i => i.Columns.Contains(t.Find(x.Name)))) is { } spare)
        {
            Drop(t, new DropColumn(spare.Name, false, false));
            t = Catalog.Table(t.Id);
        }
        return t;
    }

    // ---- Sequences

    private void CreateSequencePg(CreateSequenceStatement s)
    {
        var schema = SchemaOf(s.Name);
        if (IsTaken(schema, s.Name.Name)) { if (s.IfNotExists) return; throw Err.Make("42P07", $"{s.Name.Name} exists already."); }
        var type = Known(s.Options.Type);
        var (start, min, max) = Range(type, s.Options);
        _root = _root.WithCatalog(Catalog.With(schema, s.Name.Name, new SequenceDef(schema, s.Name.Name, type, start, s.Options.Increment, min, max, s.Options.Cycle, new SequenceState(start)) { Owner = OwnerOf(s.Owner) }));
    }

    private (int, string)? OwnerOf((ObjectName Table, string Column)? o)
    {
        if (o is not { } owner) return null;
        var t = Table(owner.Table);
        return (t.Id, t.Columns[Column(t, owner.Column)].Name);
    }

    // An identity column has a sequence too, which can be changed by its name
    private (TableDef Table, int Column)? IdentityOf(ObjectName n)
    {
        foreach (var schema in n.Schema != null ? [n.Schema] : c.Session.Path)
            foreach (var t in Catalog.Tables)
                if (t.Schema == schema && t.IdentityColumn is >= 0 and var i && t.Columns[i].Identity!.Sequence == n.Name) return (t, i);
        return null;
    }

    private void AlterSequencePg(AlterSequenceStatement s)
    {
        if (IdentityOf(s.Name) is { } own) { Change(own.Table, new AlterColumn(own.Table.Columns[own.Column].Name, ColumnChange.SetIdentity) { Identity = s.Options, Given = s.Given }); return; }
        if (Find<SequenceDef>(s.Name) is not { } old) { if (s.IfExists) return; throw Err.Make("42P01", $"There is no sequence {s.Name}."); }
        var type = s.Given.Contains("AS") ? Known(s.Options.Type) : old.Type;
        var (_, _, before) = Range(old.Type, new SequenceOptions());
        var (_, _, now) = Range(type, new SequenceOptions());
        var state = s.Given.Overlaps(["START", "INCREMENT", "MIN", "MAX", "CYCLE", "RESTART", "AS"]);
        if (state)
        {
            AlterSequence(s);
            var next = (SequenceDef)Catalog.Find(old.Schema, old.Name)!;
            if (type != old.Type) _root = _root.WithCatalog(Catalog.With(old.Schema, old.Name, next with { Type = type, Max = next.Max == before ? now : next.Max }));
        }
        if (s.Given.Contains("OWNER")) _root = _root.WithCatalog(Catalog.With(old.Schema, old.Name, (SequenceDef)Catalog.Find(old.Schema, old.Name)! with { Owner = OwnerOf(s.Owner) }));
    }

    private void DropOwned(int table, string? column)
    {
        foreach (var q in Catalog.Sequences.Where(q => q.Owner is { } o && o.Table == table && (column == null || o.Column == column)).ToList()) _root = _root.WithCatalog(Catalog.Without(q.Schema, q.Name));
    }

    // Defaults name their sequence in text, which has to follow it
    private void FollowSequence(SequenceDef old, SequenceDef? now)
    {
        foreach (var t in Catalog.Tables.Where(t => Array.Exists(t.Columns, x => x.Default != null && Names(x.Default))).ToList())
            Redefine(t with { Columns = Array.ConvertAll(t.Columns, x => x.Default != null && Names(x.Default) ? x with { Default = now == null ? null : NextValue(now.Schema, now.Name) } : x) });

        bool Names(string sql)
        {
            var words = Lexer.Read(sql, Catalog.Dialect);
            return words.Exists(k => k is { Kind: TokenKind.Word, Text: "NEXTVAL" }) && words.Exists(k => k.Kind == TokenKind.String && PostgreSqlCatalog.Name(k.Text) is var n && n.Name == old.Name && (n.Schema ?? old.Schema) == old.Schema);
        }
    }

    // ---- ALTER TABLE

    private void AlterPg(TableDef t, AlterAction action)
    {
        switch (action)
        {
            case AddColumn a:
                Add(t, a);
                return;
            case DropColumn a:
            {
                var at = t.Find(a.Name);
                if (at >= 0)
                {
                    // Indexes on expressions with it go too
                    var gone = t.Indexes.Where(i => Array.Exists(i.Columns, n => t.Columns[n].Hidden && Uses(t.Columns[n].Generated!, a.Name)) || i.Filter != null && Uses(i.Filter, a.Name)).Select(i => i.Name).ToList();
                    foreach (var name in gone) t = DropIndexPg(t, name);
                    DropOwned(t.Id, a.Name);
                    t = DropFromTriggers(Catalog.Table(t.Id), a);
                }
                Drop(t, a);
                return;
            }
            case RenameColumn a:
                if (t.Find(a.To) < 0) t = RenameInTriggers(t, t.Columns[Column(t, a.From)].Name, a.To);
                RenameInViews(t.Columns[Column(t, a.From)].Name, a.To, () => Rename(t, a));
                foreach (var q in Catalog.Sequences.Where(q => q.Owner is { } o && o.Table == t.Id && o.Column == a.From).ToList()) _root = _root.WithCatalog(Catalog.With(q.Schema, q.Name, q with { Owner = (t.Id, a.To) }));
                return;
            case RenameConstraint a:
                if (!HasName(t, a.From)) throw Err.Make("42704", $"Table {t.Name} has no constraint {a.From}.");
                if (HasName(t, a.To)) throw Err.Make("42710", $"Table {t.Name} has a constraint {a.To} already.");
                Redefine(t with
                {
                    Indexes = Array.ConvertAll(t.Indexes, i => i.Name == a.From ? i with { Name = a.To } : i), Checks = Array.ConvertAll(t.Checks, k => k.Name == a.From ? k with { Name = a.To } : k),
                    Foreign = Array.ConvertAll(t.Foreign, f => f.Name == a.From ? f with { Name = a.To } : f)
                });
                return;
            case DeferConstraint a:
                if (!Array.Exists(t.Foreign, f => f.Name == a.Name)) throw Err.Make(HasName(t, a.Name) ? "42809" : "42704", $"Table {t.Name} has no foreign key {a.Name}.");
                Redefine(t with { Foreign = Array.ConvertAll(t.Foreign, f => f.Name == a.Name ? f with { Deferrable = a.Deferrable, Deferred = a.Deferred } : f) });
                return;
            case AlterColumn { Change: ColumnChange.SetIdentity } a: SetIdentity(t, a); return;
            case AlterColumn { Change: ColumnChange.Type } a: Change(t, a with { Type = Known(a.Type!) }); return;
            case AlterColumn { IfExists: true } a when t.Find(a.Name) >= 0 && (a.Change == ColumnChange.DropIdentity ? t.Columns[t.Find(a.Name)].Identity == null : t.Columns[t.Find(a.Name)].Generated == null): return;
            case AlterColumn { Change: ColumnChange.DropIdentity or ColumnChange.RestartIdentity or ColumnChange.DropExpression } a when t.Columns[Column(t, a.Name)] is var x && (a.Change == ColumnChange.DropExpression ? x.Generated == null : x.Identity == null):
                throw Err.Make("55000", $"Column {a.Name} is not {(a.Change == ColumnChange.DropExpression ? "generated" : "an identity")}.");
            case AlterColumn { Change: ColumnChange.AddIdentity } a:
                Change(t, a);
                t = Catalog.Table(t.Id);
                Redefine(t with { Columns = Array.ConvertAll(t.Columns, x => x.Identity == null ? x : x with { Identity = x.Identity with { Sequence = a.Identity!.Sequence ?? FreeName(t, $"{t.Name}_{x.Name}_seq") } }) });
                return;
            case EnableTrigger a:
                if (a.Name != null && !Array.Exists(t.Triggers, g => g.Name == a.Name)) throw Err.Make("42704", $"Table {t.Name} has no trigger {a.Name}.");
                Redefine(t with { Triggers = Array.ConvertAll(t.Triggers, g => a.Name == null || g.Name == a.Name ? g with { Disabled = !a.On } : g) });
                return;
            default: Alter(t, action); return;
        }
    }

    private void SetIdentity(TableDef t, AlterColumn a)
    {
        var at = Column(t, a.Name);
        var x = t.Columns[at];
        if (x.Identity is not { } i) throw Err.Make("55000", $"Column {x.Name} is not an identity.");
        var (given, o) = (a.Given!, a.Identity!);
        var increment = given.Contains("INCREMENT") ? o.Increment : i.Increment;
        var (_, low, high) = Range(x.Type, new SequenceOptions { Increment = increment });
        var next = i with
        {
            Increment = increment, Start = o.Start ?? i.Start, Min = given.Contains("MIN") ? o.Min ?? low : i.Min, Max = given.Contains("MAX") ? o.Max ?? high : i.Max, Cycle = given.Contains("CYCLE") ? o.Cycle : i.Cycle,
            Always = given.Contains("ALWAYS") ? a.Always : i.Always
        };
        var state = _root.Table(t.Id).Identity!.Copy();
        if (o.Restart) state.Restart(o.RestartWith ?? next.Start);
        Rebuild(t, t with { Columns = [.. t.Columns.Select((y, n) => n == at ? x with { Identity = next } : y)] }, identity: state);
    }

    // ---- Other names

    // Views are kept as text, so what they are made of has to be renamed there too
    private void RenameInViews(string from, string to, Action rename)
    {
        var before = _root;
        try { rename(); }
        catch (DnpDbException ex) when (ex.SqlState == "2BP01")
        {
            _root = before;
            foreach (var v in Catalog.Views.ToList())
            {
                var sql = v.Sql;
                foreach (var k in Lexer.Read(sql, Catalog.Dialect).AsEnumerable().Reverse())
                    if (k.Kind == TokenKind.Quoted ? k.Text == from : k.Kind == TokenKind.Word && k.Text.ToLowerInvariant() == from) sql = sql[..k.Start] + PostgreSqlText.Quoted(to) + sql[k.End..];
                if (sql != v.Sql) _root = _root.WithCatalog(Catalog.With(v.Schema, v.Name, v with { Sql = sql }));
            }
            rename();
        }
    }

    private void RenamePg(RenameStatement s)
    {
        switch (s.Kind)
        {
            case "TYPE" or "DOMAIN":
                if (FindType<EnumDef>(s.Name) is { } e)
                {
                    FreeType(e.Schema, s.To);
                    Retype(e, e with { Name = s.To });
                    return;
                }
                if (FindType<DomainDef>(s.Name) is not { } d) throw NoType(s.Name);
                FreeType(d.Schema, s.To);
                MoveDomain(d, d with { Name = s.To });
                return;
            case "SCHEMA":
                if (Catalog.Schema(s.Name.Name) == null) throw Err.Make("3F000", $"There is no schema {s.Name.Name}.");
                if (Catalog.Schema(s.To) != null) throw Err.Make("42P06", $"Schema {s.To} exists already.");
                if (s.Name.Name == "public") throw Err.Unsupported("Another name for the schema public");
                _root = _root.WithCatalog(Catalog.WithSchema(s.To));
                foreach (var t in Catalog.Tables.Where(t => t.Schema == s.Name.Name).ToList()) MovePg(new MoveStatement("TABLE", new ObjectName(t.Schema, t.Name), s.To));
                foreach (var q in Catalog.Sequences.Where(q => q.Schema == s.Name.Name).ToList()) MovePg(new MoveStatement("SEQUENCE", new ObjectName(q.Schema, q.Name), s.To));
                foreach (var v in Catalog.Views.Where(v => v.Schema == s.Name.Name).ToList()) MovePg(new MoveStatement("VIEW", new ObjectName(v.Schema, v.Name), s.To));
                foreach (var x in Catalog.Enums.Where(x => x.Schema == s.Name.Name).ToList()) Retype(x, x with { Schema = s.To });
                foreach (var x in Catalog.Domains.Where(x => x.Schema == s.Name.Name).ToList()) MoveDomain(x, x with { Schema = s.To });
                foreach (var r in Catalog.AllRoutines.Where(r => r.Schema == s.Name.Name).ToList()) MoveRoutine("ROUTINE", new ObjectName(r.Schema, r.Name), [.. r.In(_root).InputTypes], s.To, null);
                _root = _root.WithCatalog(Catalog.WithoutSchema(s.Name.Name));
                return;
            case "INDEX":
                if (FindIndex(s.Name) is not { } owner) { if (s.IfExists) return; throw Err.Make("42P01", $"There is no index {s.Name}."); }
                if (IsTaken(owner.Schema, s.To)) throw Err.Make("42P07", $"{s.To} exists already.");
                Redefine(owner with { Indexes = Array.ConvertAll(owner.Indexes, i => i.Name == s.Name.Name ? i with { Name = s.To } : i) });
                return;
            case "SEQUENCE":
                if (Find<SequenceDef>(s.Name) is { } sequence)
                {
                    if (IsTaken(sequence.Schema, s.To)) throw Err.Make("42P07", $"{s.To} exists already.");
                    PutSequence(sequence, sequence with { Name = s.To });
                    return;
                }
                if (IdentityOf(s.Name) is { } own) { Redefine(own.Table with { Columns = [.. own.Table.Columns.Select((x, i) => i == own.Column ? x with { Identity = x.Identity! with { Sequence = s.To } } : x)] }); return; }
                if (s.IfExists) return;
                throw Err.Make("42P01", $"There is no sequence {s.Name}.");
            case "VIEW" or "TABLE":
                if (Find<ViewDef>(s.Name) is { } view)
                {
                    if (IsTaken(view.Schema, s.To)) throw Err.Make("42P07", $"{s.To} exists already.");
                    RenameInViews(view.Name, s.To, () => { _root = _root.WithCatalog(Catalog.Without(view.Schema, view.Name).With(view.Schema, s.To, (ViewDef)Catalog.Find(view.Schema, view.Name)! with { Name = s.To })); CheckViews(false); });
                    return;
                }
                if (Find<TableDef>(s.Name) is not { } table) { if (s.IfExists) return; throw Binder.NoTable(Catalog, s.Name); }
                if (IsTaken(table.Schema, s.To)) throw Err.Make("42P07", $"{s.To} exists already.");
                RenameInViews(table.Name, s.To, () => Replace(table, table with { Name = s.To }));
                return;
            default: RenameRoutine(s); return;
        }
    }

    private void PutSequence(SequenceDef old, SequenceDef now)
    {
        _root = _root.WithCatalog(Catalog.Without(old.Schema, old.Name).With(now.Schema, now.Name, now));
        FollowSequence(old, now);
    }

    private void MoveDomain(DomainDef d, DomainDef now)
    {
        var users = Users(d);
        _root = _root.WithCatalog(Catalog.Without(d.Schema, Catalog.TypeName(d.Name)));
        PutType(now.Schema, now.Name, now);
        foreach (var t in users) Redefine(t with { Columns = Array.ConvertAll(t.Columns, x => x.Domain == Key(d) ? x with { Domain = Key(now) } : x) });
    }

    private void MovePg(MoveStatement s)
    {
        var schema = SchemaOf(new ObjectName(s.Schema, ""));
        if (s.Kind is "FUNCTION" or "PROCEDURE" or "ROUTINE") { MoveRoutine(s.Kind, s.Name, s.Types, schema, null); return; }
        if (s.Kind is "TYPE" or "DOMAIN")
        {
            if (FindType<EnumDef>(s.Name) is { } e) { FreeType(schema, e.Name); Retype(e, e with { Schema = schema }); }
            else if (FindType<DomainDef>(s.Name) is { } d) { FreeType(schema, d.Name); MoveDomain(d, d with { Schema = schema }); }
            else throw NoType(s.Name);
            return;
        }
        if (s.Kind != "SEQUENCE" && Find<ViewDef>(s.Name) is { } view)
        {
            if (IsTaken(schema, view.Name)) throw Err.Make("42P07", $"{view.Name} exists already.");
            _root = _root.WithCatalog(Catalog.Without(view.Schema, view.Name).With(schema, view.Name, view with { Schema = schema, Path = view.Path ?? view.Schema }));
            CheckViews(false);
            return;
        }
        if (s.Kind == "SEQUENCE")
        {
            if (Find<SequenceDef>(s.Name) is not { } q) { if (s.IfExists) return; throw Err.Make("42P01", $"There is no sequence {s.Name}."); }
            if (IsTaken(schema, q.Name)) throw Err.Make("42P07", $"{q.Name} exists already.");
            PutSequence(q, q with { Schema = schema });
            return;
        }
        if (Find<TableDef>(s.Name) is not { } t) { if (s.IfExists) return; throw Binder.NoTable(Catalog, s.Name); }
        if (t.Schema == schema) return;
        if (IsTaken(schema, t.Name)) throw Err.Make("42P07", $"{t.Name} exists already.");
        // The sequences that belong to it go with it
        foreach (var q in Catalog.Sequences.Where(q => q.Owner is { } o && o.Table == t.Id).ToList()) PutSequence(q, q with { Schema = schema });
        t = Catalog.Table(t.Id);
        Replace(t, t with { Schema = schema });
    }

    // ---- DROP and TRUNCATE

    private TableDef? FindIndex(ObjectName n)
    {
        foreach (var schema in temporary != null ? ["public"] : n.Schema != null ? [n.Schema] : c.Session.Path)
            if (Catalog.Tables.FirstOrDefault(t => t.Schema == schema && Array.Exists(t.Indexes, i => i.Name == n.Name)) is { } t) return t;
        return null;
    }

    private void DropPg(DropStatement s)
    {
        List<ObjectName> names = [s.Name, .. s.Also ?? []];
        switch (s.Kind)
        {
            case "TABLE" or "MATERIALIZED VIEW":
            {
                var tables = new List<TableDef>();
                foreach (var n in names)
                {
                    if (Find<TableDef>(n) is { } t && t.Materialized != null == (s.Kind != "TABLE")) tables.Add(t);
                    else if (Find<object>(n) != null) throw Err.Make("42809", $"{n} is no {s.Kind.ToLowerInvariant()}.");
                    else if (!s.IfExists) throw Binder.NoTable(Catalog, n);
                }
                foreach (var t in tables)
                    if (Catalog.ReferencesTo(t.Id).Find(r => !tables.Exists(o => o.Id == r.Table.Id)) is { Key: not null } used && !s.Cascade) throw Err.Make("2BP01", $"Foreign key {used.Key.Name} of table {used.Table.Name} refers to table {t.Name}.");
                foreach (var t in tables)
                {
                    DropReferences(t, _ => true);
                    _root = _root.WithTable(Catalog.Without(t.Schema, t.Name), t, _ => null);
                    DropOwned(t.Id, null);
                }
                CheckViews(s.Cascade);
                CheckRoutines(s.Cascade);
                return;
            }
            case "VIEW":
                foreach (var n in names)
                {
                    if (Find<ViewDef>(n) is { } v) _root = _root.WithCatalog(Catalog.Without(v.Schema, v.Name));
                    else if (Find<object>(n) != null) throw Err.Make("42809", $"{n} is no view.");
                    else if (!s.IfExists) throw Err.Make("42P01", $"There is no view {n}.");
                }
                CheckViews(s.Cascade);
                return;
            case "INDEX":
                foreach (var n in names)
                {
                    if (FindIndex(n) is not { } owner) { if (s.IfExists) continue; throw Err.Make("42704", $"There is no index {n}."); }
                    var index = Array.Find(owner.Indexes, i => i.Name == n.Name)!;
                    if (index.Constraint) throw Err.Make("2BP01", $"{index.Name} belongs to a constraint. Use ALTER TABLE {owner.Name} DROP CONSTRAINT.");
                    if (IsTarget(owner, index))
                    {
                        if (!s.Cascade) throw Err.Make("2BP01", $"A foreign key refers to index {index.Name}.");
                        DropReferences(owner, f => f.TargetColumns.Length == index.Columns.Length && f.TargetColumns.All(index.Columns.Contains));
                    }
                    DropIndexPg(Catalog.Table(owner.Id), index.Name);
                }
                return;
            case "SEQUENCE":
                foreach (var n in names)
                {
                    if (Find<SequenceDef>(n) is not { } q)
                    {
                        if (IdentityOf(n) != null) throw Err.Make("2BP01", $"Sequence {n} belongs to an identity column.");
                        if (s.IfExists) continue;
                        throw Err.Make("42P01", $"There is no sequence {n}.");
                    }
                    if (s.Cascade) FollowSequence(q, null);
                    _root = _root.WithCatalog(Catalog.Without(q.Schema, q.Name));
                    CheckDefaults();
                }
                return;
            case "TYPE" or "DOMAIN":
                foreach (var n in names)
                {
                    if (FindType<object>(n) is not { } type) { if (s.IfExists) continue; throw NoType(n); }
                    foreach (var t in _root.Temporary?.Catalog.Tables.ToList() ?? [])
                        foreach (var u in t.Columns.Where(y => type is EnumDef e ? Has(y.Type, e) : y.Domain == Key((DomainDef)type)))
                        {
                            if (!s.Cascade) throw Err.Make("2BP01", $"Column {u.Name} of the temporary table {t.Name} has this type.");
                            Run(new AlterTableStatement(new ObjectName("pg_temp", t.Name), [new DropColumn(u.Name, true, true)]));
                        }
                    var uses = Catalog.Tables.SelectMany(t => t.Columns.Where(x => type is EnumDef e ? Has(x.Type, e) : x.Domain == Key((DomainDef)type)).Select(x => (t.Id, x.Name))).ToList();
                    if (uses.Count > 0 && !s.Cascade) throw Err.Make("2BP01", $"Column {uses[0].Name} of table {Catalog.Table(uses[0].Id).Name} has the type {n}.");
                    foreach (var (id, column) in uses) AlterPg(Catalog.Table(id), new DropColumn(column, true, true));
                    if (type is EnumDef x) _root = _root.WithCatalog(Catalog.Without(x.Schema, Catalog.TypeName(x.Name)));
                    else if (type is DomainDef d) _root = _root.WithCatalog(Catalog.Without(d.Schema, Catalog.TypeName(d.Name)));
                }
                CheckRoutines(s.Cascade);
                return;
            case "SCHEMA":
                foreach (var n in names)
                {
                    var schema = Catalog.Schema(n.Name);
                    if (schema == null) { if (s.IfExists) continue; throw Err.Make("3F000", $"There is no schema {n.Name}."); }
                    // The schema public can go here as well, but comes back with the next CREATE SCHEMA
                    var inside = Catalog.InSchema(schema).ToList();
                    if (inside.Count > 0 && !s.Cascade) throw Err.Make("2BP01", $"Schema {schema} is not empty. Add CASCADE to drop what is in it.");
                    foreach (var kind in new[] { "VIEW", "TABLE", "MATERIALIZED VIEW", "SEQUENCE", "TYPE" })
                        foreach (var name in Catalog.InSchema(schema).Where(o => o.Kind == kind).Select(o => o.Name).ToList()) DropPg(new DropStatement(kind, new ObjectName(schema, name), true, true));
                    foreach (var r in Catalog.AllRoutines.Where(r => r.Schema == schema).ToList()) DropRoutine(new DropStatement("ROUTINE", new ObjectName(schema, r.Name), true, true) { Types = [.. r.In(_root).InputTypes] });
                    foreach (var o in Catalog.InSchema(schema).ToList()) _root = _root.WithCatalog(Catalog.Without(schema, o.Name));
                    _root = _root.WithCatalog(Catalog.WithoutSchema(schema));
                }
                return;
            default: DropRoutine(s); return;
        }
    }

    private void TruncatePg(TruncateStatement s)
    {
        var tables = new List<TableDef>();
        foreach (var n in (List<ObjectName>)[s.Table, .. s.Also ?? []]) if (Table(n) is var t && !tables.Contains(t)) tables.Add(t);
        for (var i = 0; i < tables.Count; i++)
            foreach (var (child, key) in Catalog.ReferencesTo(tables[i].Id))
            {
                if (tables.Exists(t => t.Id == child.Id)) continue;
                if (!s.Cascade) throw Err.Make("0A000", $"Table {child.Name} refers to {tables[i].Name} (foreign key {key.Name}). Truncate it too, or use CASCADE.");
                tables.Add(child);
            }
        foreach (var t in tables) Fire(t, TriggerTime.Before);
        foreach (var t in tables)
        {
            var identity = s.RestartIdentity && t.IdentityColumn >= 0 ? new SequenceState(t.Columns[t.IdentityColumn].Identity!.Start) : _root.Table(t.Id).Identity;
            Put(t, token => new TableData(t, token, identity) { NextRowId = _root.Table(t.Id).NextRowId });
            if (!s.RestartIdentity) continue;
            foreach (var q in Catalog.Sequences.Where(q => q.Owner is { } o && o.Table == t.Id).ToList()) _root = _root.WithCatalog(Catalog.With(q.Schema, q.Name, q with { State = new SequenceState(q.Start) }));
        }
        foreach (var t in tables) Fire(t, TriggerTime.After);

        // The functions work on the version as it is now
        void Fire(TableDef t, TriggerTime time)
        {
            if (t.Triggers.Length == 0) return;
            var at = At(temporary == null ? _root : c.Root.With(_root));
            Firing.Truncate(at, t, time);
            _root = temporary == null ? at.Root : at.Root.Temporary!;
        }
    }
}

/// <summary>The checks and the default of a domain, ready to run on a value.</summary>
internal sealed class DomainRules
{
    private readonly DomainDef _def;
    private readonly (string Name, X Condition)[] _checks;
    private readonly int _caches;
    public X? Default { get; }
    public string? Source => _def.Default;
    public bool NotNull => _def.NotNull;

    public DomainRules(DomainDef d, Root root)
    {
        _def = d;
        var b = new Binder(root, d.Schema, [], false);
        var slot = b.NewSlot();
        var scope = new Scope(null, null) { Sources = [new Source("", null, slot, [new Col(root.Catalog.Dialect.Firebird ? "VALUE" : "value", d.Type)])], Place = "a domain" };
        _checks = Array.ConvertAll(d.Checks, k => (k.Name, b.Condition(Parser.ParseExpression(k.Sql, root.Catalog.Dialect), scope, "CHECK")));
        if (d.Default != null && root.Catalog.Dialect.Firebird) Default = b.ToFb(b.Bind(Parser.ParseExpression(d.Default, root.Catalog.Dialect), new Scope(null, null) { Place = "DEFAULT" }), d.Type);
        else if (d.Default != null) Default = b.AssignedPg(b.Bind(Parser.ParseExpression(d.Default, root.Catalog.Dialect), new Scope(null, null) { Place = "DEFAULT" }), d.Type) ?? throw Err.Make("42804", $"The default of domain {d.Name} has another type.");
        _caches = b.Caches;
    }

    public static DomainRules Of(string key, Root root)
    {
        var dot = key.IndexOf('.');
        root = root.Whole;
        return new DomainRules(root.Catalog.FindType(key[..dot], key[(dot + 1)..]) as DomainDef ?? throw Err.Make("42704", $"There is no domain {key}."), root);
    }

    public void Check(Ctx c, in SqlValue v)
    {
        if (_def.NotNull && v.IsNull) throw Err.Make("23502", $"The domain {_def.Name} does not allow NULL.");
        if (_checks.Length == 0) return;
        var own = c.ForRules(_caches);
        own.Rows[0] = [v];
        foreach (var (name, x) in _checks) if (x.Eval(own).IsFalse) throw Err.Make("23514", $"The value violates the constraint \"{name}\" of domain {_def.Name}.").For(new ErrorObject(_def.Schema, null, null, name));
    }
}
