namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What Oracle defines in its own way: names of constraints, indexes on expressions, synonyms, MODIFY, and tables whose rows belong to a session.</summary>
internal sealed partial class Ddl
{
    private static DnpDbException Ora(string state, int number, string message) => Err.Make(state, message).As(number);

    // Gives errors of shared code the numbers that they have in this place
    private static void Numbered(Action run, params (string State, int Number)[] numbers)
    {
        try { run(); }
        catch (DnpDbException ex) when (!ex.IsNumbered && Array.Exists(numbers, n => n.State == ex.SqlState)) { throw ex.As(Array.Find(numbers, n => n.State == ex.SqlState).Number); }
    }

    private object? Any(ObjectName n) => Catalog.Find(n.Schema ?? c.Session.Schema, n.Name);
    private static bool IsPrivate(string name) => name.StartsWith("ORA$PTT_", StringComparison.Ordinal);

    private int? RunOra(Statement s)
    {
        if (temporary == null && s is CreateTableStatement { OwnSession: true } or DropStatement { Kind: "TABLE" } or AlterTableStatement or TruncateStatement or CreateIndexStatement && PrivateName(s) is { } own && IsPrivate(own)) return RunPrivate(s);
        switch (s)
        {
            case CreateTableStatement x:
                if (IsPrivate(x.Name.Name) != x.OwnSession) throw Ora("42602", 903, $"Names of private temporary tables, and only those, begin with ORA$PTT_, unlike {x.Name.Name}.");
                return CreateTableOra(x);
            case CreateViewStatement x: CreateViewOra(x); return 0;
            case CreateSynonymStatement x: CreateSynonym(x); return 0;
            case CreateIndexStatement x: CreateIndexOra(x); return 0;
            case CreateSequenceStatement x:
                CheckNumbers(x.Options.Start ?? (x.Options.Increment > 0 ? x.Options.Min ?? 1 : x.Options.Max ?? -1), x.Options.Increment, x.Options.Min, x.Options.Max);
                CreateSequence(x);
                return 0;
            case AlterSequenceStatement x: AlterSequenceOra(x); return 0;
            case CreateSchemaStatement x when Catalog.Schema(x.Name) != null:
                return x.IfNotExists ? 0 : throw Ora("42P06", 1920, $"The user {x.Name} exists already.");
            case AlterTableStatement x:
            {
                var found = Table(x.Name);
                if (found.Materialized != null) throw Ora("42809", 942, $"{x.Name} is a materialized view.");
                var added = x.Actions.OfType<AddColumn>().Select(a => a.Column.Name).ToList();
                if (added.Distinct().Count() != added.Count) throw Ora("42701", 957, "A column is added twice.");
                foreach (var a in x.Actions) AlterOra(Table(x.Name), a);
                return 0;
            }
            case RenameStatement x: RenameOra(x); return 0;
            case CreateUnitStatement x: CreateUnit(x); return 0;
            case AlterUnitStatement x: AlterUnit(x); return 0;
            case DropStatement x when IsUnit(x.Kind): DropUnit(x); return 0;
            case DropStatement x:
            {
                var gone = Any(x.Name);
                DropOra(x);
                if (gone is TableDef or ViewDef && Any(x.Name) == null) WithTriggers(x.Name.Schema ?? c.Session.Schema, x.Name.Name, _ => null);
                return 0;
            }
            case TruncateStatement x: TruncateOra(x); return 0;
            case CommentStatement x: Comment(x); return 0;
            case TouchStatement x:
                if (x.Kind == "INDEX") OwnerOfIndex(x.Name);
                else if (x.Kind == "VIEW" && Any(x.Name) is not ViewDef || x.Kind == "MATERIALIZED VIEW" && Any(x.Name) is not TableDef { Materialized: not null } || x.Kind == "SYNONYM" && Any(x.Name) is not SynonymDef)
                    throw Binder.NoTable(Catalog, x.Name);
                return 0;
            case RefreshStatement x: Refresh(x); return 0;
            default: return null;
        }
    }

    // ---- Tables of a session

    private static string? PrivateName(Statement s) => s switch
    {
        CreateTableStatement x => x.Name.Name, DropStatement x => x.Name.Name, AlterTableStatement x => x.Name.Name, TruncateStatement x => x.Table.Name, CreateIndexStatement x => x.Table.Name, _ => null
    };

    private int RunPrivate(Statement s)
    {
        var at = new Ctx { Types = c.Types, Root = _root, Session = c.Session, Params = c.Params, Rows = [], Cache = [], Now = c.Now, Cancel = c.Cancel, Deadline = c.Deadline };
        var inner = _root.Temporary ?? Root.Empty(Catalog.Dialect);
        if (inner.Catalog.Schema(c.Session.Schema) == null) inner = inner.WithCatalog(inner.Catalog.WithSchema(c.Session.Schema));
        var (own, rows) = new Ddl(at, inner.Inside(_root.With(null))).Run(s);
        if (s is CreateTableStatement t && own.Catalog.Find(c.Session.Schema, t.Name.Name) is TableDef def)
        {
            var next = def with { OnCommit = t.OnCommit };
            own = own.WithTable(own.Catalog.With(next.Schema, next.Name, next), next, token => own.Table(def.Id).Redefine(next, token, own.Table(def.Id).Identity));
        }
        _root = _root.With(own.Inside(null));
        return rows;
    }

    /// <summary>Gives a session its own rows for each table that is temporary for everybody, as the tables are defined now.</summary>
    public static Root? SessionTables(Root root, Root? own)
    {
        var tables = root.Catalog.HasSessionTables ? root.Catalog.Tables.Where(t => t is { Materialized: null, OnCommit: not null }).ToList() : [];
        foreach (var t in own?.Catalog.Tables.ToList() ?? [])
            if (!IsPrivate(t.Name) && !tables.Exists(x => IsCopy(t, x))) own = Without(own!, t);
        foreach (var t in tables)
        {
            own ??= Root.Empty(root.Catalog.Dialect);
            if (own.Catalog.Find(t.Schema, t.Name) != null) continue;
            var copy = t with { Id = ~own.Catalog.NextTableId, Foreign = [], Triggers = t.Triggers };
            own = own.WithTable(own.Catalog.With(copy.Schema, copy.Name, copy), copy, token => new TableData(copy, token, copy.IdentityColumn >= 0 ? root.Table(t.Id).Identity : null));
        }
        return own;

        static bool IsCopy(TableDef copy, TableDef t) => copy.Name == t.Name && copy.Schema == t.Schema && copy.Columns == t.Columns && copy.Indexes == t.Indexes && copy.Checks == t.Checks && copy.Triggers == t.Triggers && copy.OnCommit == t.OnCommit;
    }

    private TableDef? OwnCopy(TableDef t) => t.OnCommit != null && t.Materialized == null ? _root.Temporary?.Catalog.Find(t.Schema, t.Name) as TableDef : null;
    private bool InUse(TableDef t) => OwnCopy(t) is { } copy && _root.Temporary!.Table(copy.Id).Rows.Count > 0;

    // ---- CREATE TABLE

    private int CreateTableOra(CreateTableStatement s)
    {
        var schema = SchemaOf(s.Name);
        if (Catalog.Find(schema, s.Name.Name) != null) return s.IfNotExists ? 0 : throw Ora("42P07", s.Materialized != null && Catalog.Find(schema, s.Name.Name) is TableDef { Materialized: not null } ? 12006 : 955, $"{schema}.{s.Name.Name} exists already.");
        var rows = 0;
        if (s.As != null)
        {
            if (s.AsColumns == null && IsUnnamed(s.As)) throw Ora("42601", 998, "An expression in a table made from a query needs a name.");
            // (id PRIMARY KEY, s DEFAULT 'x') AS SELECT ... names the columns, and says more about them
            var said = s.Columns;
            if (said.Count > 0) s = s with { AsColumns = said.ConvertAll(x => x.Name), Columns = [] };
            rows = CreateTableAs(s, schema);
            foreach (var x in said)
            {
                if (!x.Type.IsNull) throw Ora("42601", 1773, "Types of columns come from the query, and cannot be given.");
                AlterOra(Table(s.Name), new ModifyColumn(x with { NotNull = x.NotNull && Table(s.Name).Columns[Table(s.Name).Find(x.Name)].Nullable }, false, false));
            }
            foreach (var k in s.Constraints) AlterOra(Table(s.Name), new AddConstraint(k));
        }
        else
        {
            CreateTable(s);
            var t = Table(s.Name);
            NameNotNull(t, s.Columns);
        }
        if (s.Global || s.Materialized != null) Redefine(Table(s.Name) with { OnCommit = s.Materialized != null && s.OnCommit != "REFRESH" ? null : s.OnCommit, Materialized = s.Materialized });
        if (s.Global && rows > 0) ToSession(Table(s.Name));
        return rows;
    }

    // The rows of a new temporary table are those of this session
    private void ToSession(TableDef t)
    {
        var rows = new List<SqlValue[]>();
        for (var cursor = _root.Table(t.Id).Rows.First(); cursor.Next();) rows.Add(cursor.Value);
        Put(t, token => new TableData(t, token, null));
        var own = SessionTables(_root, _root.Temporary)!;
        var copy = (TableDef)own.Catalog.Find(t.Schema, t.Name)!;
        var inner = new Ddl(c, own);
        inner.Fill(copy, rows);
        _root = _root.With(inner._root);
    }

    // Columns keep NOT NULL, unless it only comes from a primary key
    private ColumnDef[] AsOra(Bound_ q, ColumnDef[] columns) => [.. columns.Select((x, i) =>
    {
        if (q.Cols[i].Origin is not var (schema, table, column) || Catalog.Find(schema, table) is not TableDef t || t.Find(column) is not (>= 0 and var at)) return x;
        var strict = !t.Columns[at].Nullable && (t.Columns[at].DefaultName != null || t.PrimaryKey?.Columns.Contains(at) != true);
        return strict ? x with { Nullable = false } : x;
    })];

    private static bool IsUnnamed(Query q) => q.Body is SelectBody body && body.Items.Exists(i => i.Unnamed);

    // The name of NOT NULL, which is a constraint as well
    private void NameNotNull(TableDef t, List<ColumnSpec> columns)
    {
        if (!columns.Exists(x => x.NotNullName != null)) return;
        foreach (var x in columns) if (x.NotNullName != null) CheckConstraintName(t, x.NotNullName);
        Redefine(t with { Columns = [.. t.Columns.Select(x => columns.Find(n => n.Name == x.Name)?.NotNullName is { } name ? x with { DefaultName = name } : x)] });
    }

    // ---- Constraints

    /// <summary>The next of the names that Oracle gives: SYS_C008001 and so on.</summary>
    private string SystemName(TableDef t)
    {
        var last = 8000L;
        foreach (var x in Catalog.Tables.Append(t))
            foreach (var name in x.Indexes.Select(i => i.Name).Concat(x.Checks.Select(k => k.Name)).Concat(x.Foreign.Select(f => f.Name)))
                if (name.StartsWith("SYS_C", StringComparison.Ordinal) && long.TryParse(name.AsSpan(5), out var n) && n < 1_000_000) last = Math.Max(last, n);
        return $"SYS_C{last + 1:000000}";
    }

    private static bool HasConstraint(TableDef t, string name) =>
        Array.Exists(t.Indexes, i => i.Constraint && i.Name == name) || Array.Exists(t.Checks, k => k.Name == name) || Array.Exists(t.Foreign, f => f.Name == name) || Array.Exists(t.Columns, x => !x.Nullable && x.DefaultName == name);

    private void CheckConstraintName(TableDef t, string name)
    {
        if (HasConstraint(t, name) || Catalog.Tables.Any(x => x.Schema == t.Schema && x.Id != t.Id && HasConstraint(x, name))) throw Ora("42710", 2264, $"The name {name} is used by a constraint already.");
    }

    private void CheckIndexName(TableDef t, string name)
    {
        if (Catalog.Tables.Append(t).Any(x => x.Schema == t.Schema && Array.Exists(x.Indexes, i => i.Name == name))) throw Ora("42P07", 955, $"The name {name} is used by an index already.");
    }

    private static int ColumnOra(TableDef t, string name) => t.Find(name) is >= 0 and var i ? i : throw Ora("42703", 904, $"\"{name}\": invalid identifier");
    private static int[] ColumnsOra(TableDef t, List<string> names)
    {
        var columns = names.ConvertAll(n => ColumnOra(t, n));
        return columns.Distinct().Count() == columns.Count ? [.. columns] : throw Ora("42701", 957, "A column is named twice.");
    }

    private static void CheckKeyColumn(ColumnDef x)
    {
        if (x.Type.Code is SqlTypeCode.Json or SqlTypeCode.Clob or SqlTypeCode.Blob) throw Ora("42804", 2327, $"Column {x.Name} is {x.Type}, which cannot be in an index.");
    }

    private const string OffPrimary = "off P", OffUnique = "off U";
    private static bool IsOff(IndexDef i) => i.Method is OffPrimary or OffUnique;

    private TableDef WithOra(TableDef t, ConstraintSpec s)
    {
        if (s.Name != null) CheckConstraintName(t, s.Name);
        switch (s)
        {
            case KeySpec k:
            {
                var columns = ColumnsOra(t, k.Columns);
                if (k.Primary && Array.Exists(t.Indexes, i => i.Primary || i.Method == OffPrimary)) throw Ora("42P16", 2260, $"Table {t.Name} can have only one primary key.");
                if (Array.Exists(t.Indexes, i => i.Constraint && i.Columns.SequenceEqual(columns))) throw Ora("42P16", 2261, "Such a unique or primary key exists already.");
                foreach (var i in columns) CheckKeyColumn(t.Columns[i]);
                if (k.Name != null && !Array.Exists(t.Indexes, i => i.Name == k.Name)) CheckIndexName(t, k.Name);
                if (k.Primary && !k.Off) t = t with { Columns = [.. t.Columns.Select((x, i) => columns.Contains(i) ? x with { Nullable = false } : x)] };
                var index = new IndexDef(k.Name ?? SystemName(t), columns, !k.Off) { Constraint = true, Primary = k.Primary && !k.Off, Deferrable = k.Deferrable, Deferred = k.Deferred };
                if (k.Off) index = index with { Method = k.Primary ? OffPrimary : OffUnique };
                // An index on the same columns serves the constraint
                return t with { Indexes = [.. t.Indexes.Where(i => i.Name != index.Name), index] };
            }
            case CheckSpec k:
                if (Has(k.Condition.E, e => e is SubqueryExpr or ExistsExpr or InQueryExpr or QuantifiedExpr)) throw Ora("0A000", 2251, "A check cannot hold a query.");
                return t with { Checks = [.. t.Checks, new CheckDef(k.Name ?? SystemName(t), k.Condition.Sql) { Disabled = k.Off }] };
            case ForeignSpec f:
            {
                var columns = ColumnsOra(t, f.Columns);
                var target = Find<TableDef>(f.Target) is { } found ? found.Id == t.Id ? t : found : throw Binder.NoTable(Catalog, f.Target);
                var targets = f.TargetColumns != null ? ColumnsOra(target, f.TargetColumns) : target.PrimaryKey?.Columns ?? throw Ora("42830", 2268, $"Table {target.Name} has no primary key to refer to.");
                if (targets.Length != columns.Length) throw Ora("42830", 2256, "The foreign key and what it refers to differ in length.");
                if (!Array.Exists(target.Indexes, i => (i.IsKey || IsOff(i)) && i.Constraint && i.Columns.Length == targets.Length && i.Columns.All(targets.Contains)))
                    throw Ora("42830", 2270, $"No primary or unique key of {target.Name} has the columns that the foreign key refers to.");
                for (var i = 0; i < columns.Length; i++)
                    if (t.Columns[columns[i]].Type.Kind != target.Columns[targets[i]].Type.Kind) throw Ora("42804", 2267, $"Column {t.Columns[columns[i]].Name} has another type than {target.Name}.{target.Columns[targets[i]].Name}.");
                return t with { Foreign = [.. t.Foreign, new ForeignDef(f.Name ?? SystemName(t), columns, target.Id, targets, f.OnDelete, f.OnUpdate) { Deferrable = f.Deferrable, Deferred = f.Deferred, Disabled = f.Off }] };
            }
            default: throw Err.Internal(s.GetType().Name);
        }
    }

    private static bool Has(Expr e, Func<Expr, bool> what) => what(e) || e.Kids.Any(k => Has(k, what));

    // ---- Indexes

    private void CreateIndexOra(CreateIndexStatement s)
    {
        var t = Table(s.Table);
        if (InUse(t)) throw Ora("55006", 14452, $"The temporary table {t.Name} is in use.");
        if (Catalog.Tables.Any(x => x.Schema == t.Schema && Array.Exists(x.Indexes, i => i.Name == s.Name)))
        {
            if (s.IfNotExists) return;
            CheckIndexName(t, s.Name);
        }
        var old = t;
        var columns = new List<int>();
        foreach (var k in s.Keys!)
        {
            if (k.E.E is ColumnExpr { Parts: [.., var name], Json: null })
            {
                columns.Add(ColumnOra(t, name));
                CheckKeyColumn(t.Columns[columns[^1]]);
                continue;
            }
            if (Has(k.E.E, e => e is SubqueryExpr)) throw Ora("0A000", 2251, "An index cannot hold a query.");
            if (Lexer.Read(k.E.Sql, Catalog.Dialect).Exists(w => w.Kind == TokenKind.Word && w.Text is "SYSDATE" or "SYSTIMESTAMP" or "CURRENT_DATE" or "CURRENT_TIMESTAMP" or "LOCALTIMESTAMP" or "USER" or "UID" or "SYS_GUID" or "SYS_CONTEXT" or "USERENV"))
                throw Ora("42P17", 1743, "Only functions that always give the same can be in an index.");
            if (Has(k.E.E, e => e is FunctionExpr f && IsUncertain(f))) throw Ora("42P17", 30553, "The function is not deterministic.");
            var known = Array.FindIndex(t.Columns, x => x.Generated != null && SameSql(x.Generated, k.E.Sql));
            if (known >= 0) { columns.Add(known); continue; }
            columns.Add(t.Columns.Length);
            t = t with { Columns = [.. t.Columns, new ColumnDef(HiddenName(t), TableRules.TypeOf(t, k.E.Sql, _root)) { Generated = k.E.Sql, Hidden = true }] };
        }
        if (columns.Distinct().Count() != columns.Count) throw Ora("42701", 957, "A column is named twice.");
        var options = s.Keys.ConvertAll(k => k.Options).ToArray();
        if (Array.Exists(t.Indexes, i => !IsOff(i) && i.Columns.SequenceEqual(columns) && (i.Options ?? new string[columns.Count]).Select(o => o ?? "").SequenceEqual(options))) throw Ora("42P07", 1408, "These columns have an index already.");
        var index = new IndexDef(s.Name, [.. columns], s.Unique) { Method = s.Method, Options = Array.Exists(options, o => o.Length > 0) ? options : null };
        var def = t with { Indexes = [.. t.Indexes, index] };
        var more = def.Columns.Length - old.Columns.Length;
        Numbered(() =>
        {
            var rules = def.Rules(_root);
            var rc = rules.Begin(At(_root));
            Rebuild(old, def, more == 0 ? null : row =>
            {
                SqlValue[] wide = [.. row[..^1], .. new SqlValue[more], row[^1]];
                rules.Finish(rc, def, wide);
                return wide;
            });
        }, ("23505", 1452));
    }

    private static string HiddenName(TableDef t)
    {
        var n = t.Columns.Length + 1;
        while (t.Find($"SYS_NC{n:00000}$") >= 0) n++;
        return $"SYS_NC{n:00000}$";
    }

    /// <summary>Whether two texts have the same words.</summary>
    public static bool SameSql(string a, string b)
    {
        return Words(a).SequenceEqual(Words(b));
        static IEnumerable<string> Words(string s) => Lexer.Read(s, Dialect.OracleServer).Select(k => k.Kind == TokenKind.String ? "'" + k.Text : k.Text);
    }

    private TableDef OwnerOfIndex(ObjectName index) =>
        Catalog.Tables.FirstOrDefault(t => t.Schema == (index.Schema ?? c.Session.Schema) && Array.Exists(t.Indexes, i => i.Name == index.Name && !IsOff(i))) ?? throw Ora("42704", 1418, $"There is no index {index}.");

    private TableDef DropIndexOra(TableDef t, string name)
    {
        return WithoutSpare(Rebuild(t, t with { Indexes = [.. t.Indexes.Where(i => i.Name != name)] }));
    }

    // Hidden columns go with the last index that has them
    private TableDef WithoutSpare(TableDef t)
    {
        while (Array.Find(t.Columns, x => x.Hidden && !Array.Exists(t.Indexes, i => i.Columns.Contains(t.Find(x.Name)))) is { } spare)
        {
            Drop(t, new DropColumn(spare.Name, false, false));
            t = Catalog.Table(t.Id);
        }
        return t;
    }

    // ---- Views and synonyms

    private void CreateViewOra(CreateViewStatement s)
    {
        var schema = SchemaOf(s.Name);
        var old = Catalog.Find(schema, s.Name.Name);
        if (old != null && s.IfNotExists) return;
        if (old != null && !(s.Replace && old is ViewDef)) throw Ora("42P07", 955, $"{s.Name.Name} exists already.");
        List<string>? names = null;
        var sql = s.Sql;
        try
        {
            var q = new Binder(_root.With(null), schema, [], false).Query(s.Query, null, null);
            if (s.Columns != null && s.Columns.Count != q.Cols.Length) throw Ora("42811", 1730, $"The query has {q.Cols.Length} column(s), but {s.Columns.Count} name(s) are given.");
            if (s.Columns == null && IsUnnamed(s.Query)) throw Ora("42601", 998, "An expression in a view needs a name.");
            names = s.Columns ?? [.. q.Cols.Select(x => x.Name)];
            if (names.Distinct().Count() != names.Count) throw Ora("42701", 957, "Two columns of the view have the same name.");
            sql = WithoutStars(s, schema);
        }
        catch (DnpDbException) when (s.Force) { names = s.Columns; }
        _root = _root.WithCatalog(Catalog.With(schema, s.Name.Name, new ViewDef(schema, s.Name.Name, names == null ? null : [.. names], sql) { Check = s.Check, CheckName = s.CheckName, Comment = (old as ViewDef)?.Comment }));
    }

    // * stands for the columns that are there now, also when others are added later
    private string WithoutStars(CreateViewStatement s, string schema)
    {
        if (s.Query.Body is not SelectBody { Connect: null } body || !body.Items.Exists(i => i.Star)) return s.Sql;
        var tokens = Lexer.Read(s.Sql, Catalog.Dialect);
        var sql = s.Sql;
        // The stars of the first SELECT, from the last to the first
        var at = tokens.FindIndex(t => t.Kind == TokenKind.Word && t.Text == "SELECT");
        if (at < 0 || tokens[0].Text != "SELECT") return sql;
        var found = new List<(int From, int To)>();
        for (int i = at + 1, depth = 0; i < tokens.Count && !(depth == 0 && tokens[i] is { Kind: TokenKind.Word, Text: "FROM" }); i++)
        {
            if (tokens[i] is { Kind: TokenKind.Symbol, Text: "(" }) depth++;
            else if (tokens[i] is { Kind: TokenKind.Symbol, Text: ")" }) depth--;
            else if (depth == 0 && tokens[i] is { Kind: TokenKind.Symbol, Text: "*" } && (tokens[i - 1].Text is "," or "." or "SELECT" or "ALL" or "DISTINCT" or "UNIQUE"))
            {
                var from = i;
                while (tokens[from - 1] is { Kind: TokenKind.Symbol, Text: "." }) from -= 2;
                found.Add((from, i));
            }
        }
        var stars = body.Items.FindAll(i => i.Star);
        if (found.Count != stars.Count) return sql;
        for (var k = stars.Count - 1; k >= 0; k--)
        {
            var (from, to) = found[k];
            string text;
            if (stars[k].Qualifier is { } q) text = Of(stars[k], string.Join('.', q.Select(Quote)) + ".");
            else if (body.From is [NamedTable or DerivedTable]) text = Of(stars[k], "");
            else if (body.From.TrueForAll(IsPlain))
                text = string.Join(", ", body.From.SelectMany(Tables).Select(x => Of(stars[k] with { Qualifier = [x] }, Quote(x) + ".")));
            else return s.Sql;
            sql = sql[..tokens[from].Start] + text + sql[tokens[to].End..];
        }
        return sql;

        string Of(SelectItem star, string prefix)
        {
            var one = new Query(new SelectBody { Items = [star], From = body.From }) { With = s.Query.With };
            return string.Join(", ", new Binder(_root.With(null), schema, [], false).Query(one, null, null).Cols.Select(x => prefix + Quote(x.Name)));
        }
        static bool IsPlain(TableRef t) => t is NamedTable or DerivedTable { Alias: not null } || t is JoinTable { Using: null, Natural: false } j && IsPlain(j.L) && IsPlain(j.R);
        static IEnumerable<string> Tables(TableRef t) => t is JoinTable j ? Tables(j.L).Concat(Tables(j.R)) : [t is NamedTable n ? n.Alias ?? n.Name.Name : ((DerivedTable)t).Alias!];
    }

    private void CreateSynonym(CreateSynonymStatement s)
    {
        var schema = s.Name.Schema == "PUBLIC" ? "PUBLIC" : SchemaOf(s.Name);
        if (Catalog.Find(schema, s.Name.Name) is { } old)
        {
            if (s.IfNotExists && old is SynonymDef) return;
            if (!(s.Replace && old is SynonymDef)) throw Ora("42P07", 955, $"{s.Name.Name} exists already.");
        }
        _root = _root.WithCatalog(Catalog.With(schema, s.Name.Name, new SynonymDef(schema, s.Name.Name, s.Target.Schema ?? c.Session.Schema, s.Target.Name)));
    }

    private void Comment(CommentStatement s)
    {
        var text = s.Comment.Length == 0 ? null : s.Comment;
        switch (Any(s.Name))
        {
            case TableDef t when s.Column == null: Redefine(t with { Comment = text }); break;
            case TableDef t:
                var at = ColumnOra(t, s.Column);
                Redefine(t with { Columns = [.. t.Columns.Select((x, i) => i == at ? x with { Comment = text } : x)] });
                break;
            case ViewDef v when s.Column == null: _root = _root.WithCatalog(Catalog.With(v.Schema, v.Name, v with { Comment = text })); break;
            // Comments on columns of views are not kept
            case ViewDef v: if (v.Columns != null && !v.Columns.Contains(s.Column)) throw Ora("42703", 904, $"\"{s.Column}\": invalid identifier"); break;
            default: throw Binder.NoTable(Catalog, s.Name);
        }
    }

    // ---- Sequences

    private static void CheckNumbers(long start, long increment, long? min, long? max)
    {
        if (increment == 0) throw Ora("2200H", 4002, "INCREMENT must be a non-zero integer.");
        if (min is { } low && max is { } high && low >= high) throw Ora("2200H", 4004, "MINVALUE must be less than MAXVALUE.");
        if (min > start) throw Ora("2200H", 4006, "START WITH cannot be less than MINVALUE.");
        if (max < start) throw Ora("2200H", 4008, "START WITH cannot be more than MAXVALUE.");
        if (min is { } a && max is { } b && (decimal)b - a < Math.Abs((decimal)increment)) throw Ora("2200H", 4005, "INCREMENT must be less than MAXVALUE minus MINVALUE.");
    }

    private void AlterSequenceOra(AlterSequenceStatement s)
    {
        var old = Any(s.Name) as SequenceDef ?? throw Ora("42704", 2289, $"The sequence {s.Name} does not exist.");
        var (min, max) = (s.Given.Contains("MIN") ? s.Options.Min : old.Min, s.Given.Contains("MAX") ? s.Options.Max : old.Max);
        var increment = s.Given.Contains("INCREMENT") ? s.Options.Increment : old.Increment;
        var last = s.Options.Restart ? s.Options.Start ?? old.Start : old.State.Next;
        if (min is { } low && max is { } high && low >= high) throw Ora("2200H", 4004, "MINVALUE must be less than MAXVALUE.");
        if (min is { } a && max is { } b && (decimal)b - a < Math.Abs((decimal)increment)) throw Ora("2200H", 4005, "INCREMENT must be less than MAXVALUE minus MINVALUE.");
        if (min > last) throw Ora("2200H", 4007, "MINVALUE cannot be made to exceed the current value.");
        if (!old.State.Exhausted && max < last - old.Increment) throw Ora("2200H", 4009, "MAXVALUE cannot be made to be less than the current value.");
        AlterSequence(s);
        // The next number is one new step behind the last one
        if (increment != old.Increment && !s.Options.Restart && Any(s.Name) is SequenceDef made && !old.State.Exhausted)
            made.State.Restart(Math.Clamp(old.State.Next - old.Increment + increment, made.Min, made.Max));
    }

    // ---- ALTER TABLE

    private bool HasRows(TableDef t) => _root.Table(t.Id).Rows.Count > 0;

    private void AlterOra(TableDef t, AlterAction action)
    {
        if (InUse(t)) throw Ora("55006", 14450, $"The temporary table {t.Name} is in use.");
        switch (action)
        {
            case AddColumn a:
                if (t.Find(a.Column.Name) >= 0) throw Ora("42701", 1430, $"Table {t.Name} has a column {a.Column.Name} already.");
                if (a.Column is { NotNull: true, Default: null, Identity: null, Generated: null } && HasRows(t)) throw Ora("23502", 1758, "The table must be empty to add a column that is NOT NULL.");
                // Columns of indexes on expressions stay at the end
                Numbered(() => Add(t, a), ("23503", 2298), ("23513", 2293), ("23505", 2299), ("23502", 1758));
                NameNotNull(Catalog.Table(t.Id), [a.Column]);
                break;
            case AddConstraint { Constraint: ForeignSpec f } a:
                t = Redefine(With(t, f));
                if (!f.Off && !a.NoCheck) Numbered(() => CheckForeign(t), ("23503", 2298));
                break;
            case AddConstraint { Constraint: KeySpec k }:
                var keyed = Keyed(With(t, k));
                if (k.Primary) Numbered(() => CheckNulls(t, keyed), ("23502", 1449));
                Numbered(() => Rebuild(t, keyed), ("23505", k.Primary ? 2437 : 2299));
                break;
            case AddConstraint a:
                t = Redefine(With(t, a.Constraint));
                if (!a.Constraint.Off && !a.NoCheck) Numbered(() => CheckRows(t), ("23513", 2293));
                break;
            case SwitchConstraint a: Switch(t, a); break;
            case DeferConstraint a:
                Redefine(t with { Foreign = [.. t.Foreign.Select(f => f.Name == a.Name ? f with { Deferred = a.Deferred } : f)], Indexes = [.. t.Indexes.Select(i => i.Name == a.Name ? i with { Deferred = a.Deferred } : i)] });
                break;
            case DropConstraint a: DropConstraintOra(t, a); break;
            case DropUnique a:
            {
                var columns = ColumnsOra(t, a.Columns);
                var key = Array.Find(t.Indexes, i => i.Constraint && !i.Primary && i.Columns.SequenceEqual(columns)) ?? throw Ora("42704", 2442, "Cannot drop nonexistent unique key.");
                DropConstraintOra(t, new DropConstraint(key.Name, false, a.Cascade));
                break;
            }
            case DropColumns a when a.Names.Find(n => t.Find(n) >= 0 && Array.Exists(t.Columns, x => x is { Hidden: false, Generated: not null } && x.Name != n && Uses(x.Generated, n))) is { } used:
                throw Ora("2BP01", 54031, $"Column {used} is used in a virtual column.");
            case DropColumns a: foreach (var name in a.Names) DropColumnOra(Catalog.Table(t.Id), name, a); break;
            case RenameColumn a:
                if (t.Find(a.To) >= 0) throw Ora("42701", 957, $"Table {t.Name} has a column {a.To} already.");
                ColumnOra(t, a.From);
                Rename(t, a);
                break;
            case RenameConstraint a:
                if (!HasConstraint(t, a.From)) throw Ora("42704", 23292, $"The constraint {a.From} does not exist.");
                CheckConstraintName(t, a.To);
                string New(string name) => name == a.From ? a.To : name;
                Redefine(t with
                {
                    Indexes = [.. t.Indexes.Select(i => i.Constraint ? i with { Name = New(i.Name) } : i)], Checks = [.. t.Checks.Select(k => k with { Name = New(k.Name) })],
                    Foreign = [.. t.Foreign.Select(f => f with { Name = New(f.Name) })], Columns = [.. t.Columns.Select(x => x.DefaultName == a.From ? x with { DefaultName = a.To } : x)]
                });
                break;
            case SetReadOnly a:
                if (a.On == t.ReadOnly) throw Ora("55000", a.On ? 14139 : 14140, $"Table {t.Name} is {(a.On ? "read only" : "in read/write mode")} already.");
                Redefine(t with { ReadOnly = a.On });
                break;
            case ModifyColumn a: Modify(t, a); break;
            case EnableTrigger a: WithTriggers(t.Schema, t.Name, u => u with { Disabled = !a.On }); break;
            default: throw Err.Internal(action.GetType().Name);
        }
    }

    private void Switch(TableDef t, SwitchConstraint a)
    {
        var name = a.Name;
        if (name == null)
        {
            var columns = a.Columns == null ? null : ColumnsOra(t, a.Columns);
            var wanted = Array.Find(t.Indexes, i => i.Constraint && (columns == null ? i.Primary || i.Method == OffPrimary : i.Columns.SequenceEqual(columns)));
            name = wanted?.Name ?? throw Ora("42704", a.On ? 2433 : columns == null ? 2433 : 2432, $"Table {t.Name} has no such key.");
        }
        if (Array.Find(t.Indexes, i => i.Constraint && i.Name == name) is { } key)
        {
            if (a.On)
            {
                if (!IsOff(key)) return;
                var primary = key.Method == OffPrimary;
                var on = key with { Unique = true, Primary = primary, Method = "btree" };
                var def = Keyed(t with
                {
                    Indexes = [.. t.Indexes.Select(i => i == key ? on : i)], Columns = !primary ? t.Columns : [.. t.Columns.Select((x, i) => key.Columns.Contains(i) ? x with { Nullable = false } : x)]
                });
                Numbered(() => { CheckNulls(t, def); Rebuild(t, def); }, ("23505", primary ? 2437 : 2299), ("23502", 1449));
                return;
            }
            if (IsOff(key)) return;
            foreach (var (table, f) in Catalog.ReferencesTo(t.Id).Where(r => !r.Key.Disabled && r.Key.TargetColumns.Length == key.Columns.Length && r.Key.TargetColumns.All(key.Columns.Contains)).ToList())
            {
                if (!a.Cascade) throw Ora("2BP01", 2297, $"Cannot disable constraint {name}: foreign keys depend on it.");
                var now = Catalog.Table(table.Id);
                Redefine(now with { Foreign = [.. now.Foreign.Select(x => x.Name == f.Name ? x with { Disabled = true } : x)] });
            }
            t = Catalog.Table(t.Id);
            // Without the key, its columns can be NULL again, unless they say otherwise. That is not known here, so they stay as they are.
            Rebuild(t, Keyed(t with { Indexes = [.. t.Indexes.Select(i => i.Name == name && i.Constraint ? i with { Unique = false, Primary = false, Method = i.Primary ? OffPrimary : OffUnique } : i)] }));
            return;
        }
        if (Array.Exists(t.Checks, k => k.Name == name))
        {
            t = Redefine(t with { Checks = [.. t.Checks.Select(k => k.Name == name ? k with { Disabled = !a.On } : k)] });
            if (a is { On: true, Checks: true }) Numbered(() => CheckRows(t), ("23513", 2293));
        }
        else if (Array.Exists(t.Foreign, f => f.Name == name))
        {
            if (a.On && Array.Find(t.Foreign, f => f.Name == name) is { } f && !Array.Exists((f.Target == t.Id ? t : Catalog.Table(f.Target)).Indexes, i => i.IsKey && i.Columns.Length == f.TargetColumns.Length && i.Columns.All(f.TargetColumns.Contains)))
                throw Ora("55000", 2270, "The key that the foreign key refers to is disabled.");
            t = Redefine(t with { Foreign = [.. t.Foreign.Select(x => x.Name == name ? x with { Disabled = !a.On } : x)] });
            if (a is { On: true, Checks: true }) Numbered(() => new Writer(At(_root)).CheckAll(t, Array.Find(t.Foreign, x => x.Name == name)!), ("23503", 2298));
        }
        else throw Ora("42704", a.On ? 2430 : 2431, $"Cannot {(a.On ? "enable" : "disable")} constraint ({name}): there is none.");
    }

    private void DropConstraintOra(TableDef t, DropConstraint a)
    {
        if (a.Name == null) a = a with { Name = Array.Find(t.Indexes, i => i.Primary || i.Method == OffPrimary)?.Name ?? throw Ora("42704", 2441, "Cannot drop nonexistent primary key.") };
        if (Array.FindIndex(t.Columns, x => !x.Nullable && x.DefaultName == a.Name) is >= 0 and var at)
        {
            Redefine(t with { Columns = [.. t.Columns.Select((x, i) => i == at ? x with { Nullable = true, DefaultName = null } : x)] });
            return;
        }
        if (!HasConstraint(t, a.Name!)) { if (a.IfExists) return; throw Ora("42704", 2443, $"Cannot drop constraint {a.Name}: there is none."); }
        var key = Array.Find(t.Indexes, i => i.Constraint && i.Name == a.Name);
        if (key is { } off && IsOff(off)) { Rebuild(t, t with { Indexes = [.. t.Indexes.Where(i => i != off)] }); return; }
        Numbered(() => Drop(t, a), ("2BP01", 2273));
        // NOT NULL came with the primary key, and goes with it
        if (key is { Primary: true } && Catalog.Table(t.Id) is var left)
            Redefine(left with { Columns = [.. left.Columns.Select((x, i) => key.Columns.Contains(i) && x is { Identity: null, DefaultName: null } && !x.Nullable ? x with { Nullable = true } : x)] });
    }

    private void DropColumnOra(TableDef t, string name, DropColumns a)
    {
        var at = ColumnOra(t, name);
        if (t.Shown.Count() == 1) throw Ora("42P16", 12983, "Cannot drop all columns of a table.");
        if (!a.Cascade)
        {
            bool Others(int[] columns) => columns.Contains(at) && Array.Exists(columns, i => !a.Names.Contains(t.Columns[i].Name));
            if (Array.Exists(t.Indexes, i => i.Constraint && IsTarget(t, i) && i.Columns.Contains(at))) throw Ora("2BP01", 12992, "Cannot drop a column that a foreign key refers to.");
            if (Array.Exists(t.Indexes, i => i.Constraint && Others(i.Columns)) || Array.Exists(t.Foreign, f => Others(f.Columns)) ||
                Array.Exists(t.Checks, k => Uses(k.Sql, name) && t.Shown.Any(x => !a.Names.Contains(x.Name) && Uses(k.Sql, x.Name)))) throw Ora("2BP01", 12991, $"Column {name} is in a constraint with other columns.");
        }
        foreach (var i in t.Indexes.Where(i => Array.Exists(i.Columns, n => t.Columns[n] is { Hidden: true, Generated: { } sql } && Uses(sql, name))).ToList()) t = DropIndexOra(t, i.Name);
        Drop(t, new DropColumn(name, false, true));
        WithoutSpare(Catalog.Table(t.Id));
    }

    private void Modify(TableDef t, ModifyColumn a)
    {
        var s = a.Column;
        var at = ColumnOra(t, s.Name);
        var x = t.Columns[at];
        TableDef Now() => Catalog.Table(t.Id);
        void Set(Func<ColumnDef, ColumnDef> change) => Redefine(Now() with { Columns = [.. Now().Columns.Select((o, i) => i == at ? change(o) : o)] });
        if (a.DropsIdentity)
        {
            if (x.Identity == null) throw Ora("42P16", 30673, "The column to be modified is not an identity column.");
            Rebuild(t, t with { Columns = [.. t.Columns.Select((o, i) => i == at ? o with { Identity = null } : o)] });
            return;
        }
        if (s.Generated != null)
        {
            if (x.Generated == null) throw Ora("42P16", 54026, "A real column cannot become virtual.");
            var made = t with { Columns = [.. t.Columns.Select((o, i) => i == at ? o with { Generated = s.Generated.Sql, Type = a.HasType ? s.Type : TableRules.TypeOf(t with { Columns = Array.FindAll(t.Columns, c => c.Generated == null) }, s.Generated.Sql) } : o)] };
            var rules = made.Rules(_root);
            var rc = rules.Begin(At(_root));
            Rebuild(t, made, row => { var next = (SqlValue[])row.Clone(); rules.Finish(rc, made, next); return next; });
            return;
        }
        if (a.HasType && !s.Type.Equals(x.Type)) ChangeType(t, at, x, s.Type);
        if (s.Default != null)
        {
            if (x.Generated != null) throw Ora("42601", 54025, "A virtual column cannot have a default value.");
            if (x.Identity != null) throw Ora("42601", 30674, "An identity column cannot have a default value.");
            NoSubquery(s.Default.E);
            var text = s.Default.E is LiteralExpr { Value.IsNull: true } ? null : s.Default.Sql;
            Set(o => o with { Default = text, Stored = s.Stored });
        }
        if (s.Identity != null)
        {
            if (x.Identity == null) throw Ora("42P16", 30673, "The column to be modified is not an identity column.");
            var said = Identity(Now().Columns[at].Type, s.Identity, s.IdentityAlways);
            var given = s.Identity != new SequenceOptions();
            var next = given ? said : x.Identity with { Always = s.IdentityAlways };
            var state = _root.Table(t.Id).Identity;
            if (s.Identity.Start is { } start) state = new SequenceState(start);
            Rebuild(Now(), Now() with { Columns = [.. Now().Columns.Select((o, i) => i == at ? o with { Identity = next, Stored = s.Stored } : o)] }, identity: state);
        }
        if (s.Invisible is { } hide) Set(o => o with { Invisible = hide });
        if (s.NotNull && s.Identity == null)
        {
            if (!x.Nullable && !s.Stored) throw Ora("42P16", 1442, $"Column {x.Name} is NOT NULL already.");
            var strict = Now() with { Columns = [.. Now().Columns.Select((o, i) => i == at ? o with { Nullable = false, DefaultName = s.NotNullName } : o)] };
            Numbered(() => CheckNulls(Now(), strict), ("23502", 2296));
            Redefine(strict);
        }
        else if (s.SaysNull)
        {
            if (x.Nullable || t.PrimaryKey?.Columns.Contains(at) == true) throw Ora("42P16", 1451, $"Column {x.Name} can be NULL already, or is part of the primary key.");
            Set(o => o with { Nullable = true, DefaultName = null });
        }
        foreach (var k in s.Constraints) AlterOra(Now(), new AddConstraint(k) { NoCheck = k.Trusts });
    }

    private void ChangeType(TableDef t, int at, ColumnDef x, SqlType type)
    {
        if (Array.Exists(t.Columns, o => o is { Hidden: false, Generated: not null } && Uses(o.Generated, x.Name))) throw Ora("2BP01", x.Type.Code == type.Code ? 54031 : 54033, $"Column {x.Name} is used in a virtual column.");
        if (Array.Exists(t.Columns, o => o is { Hidden: true, Generated: { } sql } && Uses(sql, x.Name))) throw Ora("2BP01", 30556, $"Column {x.Name} is used in an index on an expression.");
        var from = x.Type;
        var filled = false;
        for (var cursor = _root.Table(t.Id).Rows.First(); !filled && cursor.Next();) filled = !cursor.Value[at].IsNull;
        if (filled)
        {
            var other = from.Kind != type.Kind || from.Code != type.Code && !(from.IsString && type.IsString) && !(from.IsDecimal && type.IsDecimal) && !(from.Code == SqlTypeCode.Timestamp && type.Code == SqlTypeCode.Timestamp);
            if (other || from.Code == SqlTypeCode.Clob != (type.Code == SqlTypeCode.Clob)) throw Ora("42804", from.Code == SqlTypeCode.Clob || type.Code == SqlTypeCode.Clob ? 22858 : 1439, "The column must be empty to change its type.");
            if (from.IsDecimal && (Digits(type) < Digits(from) || Places(type) < Places(from))) throw Ora("42804", 1440, "The column must be empty to decrease its precision or scale.");
        }
        foreach (var f in t.Foreign.Where(f => f.Columns.Contains(at))) if (Catalog.Table(f.Target).Columns[f.TargetColumns[Array.IndexOf(f.Columns, at)]].Type.Kind != type.Kind) throw Ora("42804", 2267, "The column has another type than the one it refers to.");
        if (Catalog.ReferencesTo(t.Id).Exists(r => r.Key.TargetColumns.Contains(at)) && from.Kind != type.Kind) throw Ora("42804", 2267, "A column that refers to this one has another type.");
        var changed = x with { Type = type };
        Numbered(() => Rebuild(t, Keyed(t with { Columns = [.. t.Columns.Select((o, i) => i == at ? changed : o)] }), row =>
        {
            var next = (SqlValue[])row.Clone();
            next[at] = Convert.Store(next[at], type, x.Name, c.Zone);
            return Catalog.Dialect.Own(next);
        }), ("22001", 1441), ("22003", 1440));

        // Digits in front of the point and behind it; those of NUMBER are without limit
        static int Digits(SqlType n) => n.Length <= 0 ? 1000 : n.Length - Math.Max((int)n.Scale, 0);
        static int Places(SqlType n) => n.Length <= 0 ? 1000 : n.Scale;
    }

    // ---- RENAME, DROP, TRUNCATE

    private void RenameOra(RenameStatement s)
    {
        if (s.Kind == "INDEX")
        {
            var owner = OwnerOfIndex(s.Name);
            CheckIndexName(owner, s.To);
            Redefine(owner with { Indexes = [.. owner.Indexes.Select(i => i.Name == s.Name.Name ? i with { Name = s.To } : i)] });
            return;
        }
        var found = Any(s.Name);
        if (found == null || s.Kind == "TABLE" && found is not TableDef) throw s.Kind == "ANY" ? Ora("42P01", 4043, $"Object {s.Name.Name} does not exist.") : Binder.NoTable(Catalog, s.Name);
        if (Catalog.Find(s.Name.Schema ?? c.Session.Schema, s.To) != null) throw Ora("42P07", 955, $"{s.To} exists already.");
        if (found is TableDef t) { Replace(t, t with { Name = s.To }); WithTriggers(t.Schema, t.Name, u => u with { On = (t.Schema, s.To) }); return; }
        var (schema, made) = found switch
        {
            ViewDef v => (v.Schema, (object)(v with { Name = s.To })), SequenceDef q => (q.Schema, q with { Name = s.To }), SynonymDef y => (y.Schema, y with { Name = s.To }), _ => throw Ora("42809", 3001, $"{s.Name.Name} cannot be renamed.")
        };
        _root = _root.WithCatalog(Catalog.Without(schema, s.Name.Name).With(schema, s.To, made));
    }

    private void DropOra(DropStatement s)
    {
        var found = Any(s.Name);
        switch (s.Kind)
        {
            case "TABLE":
                if (found is not TableDef { Materialized: null } t)
                {
                    if (found is TableDef) throw Ora("42809", 12083, $"Use DROP MATERIALIZED VIEW to drop {s.Name}.");
                    if (s.IfExists) return;
                    throw Binder.NoTable(Catalog, s.Name);
                }
                if (InUse(t)) throw Ora("55006", 14452, $"The temporary table {t.Name} is in use.");
                if (!s.Cascade && Catalog.ReferencesTo(t.Id).Exists(r => r.Table.Id != t.Id)) throw Ora("2BP01", 2449, $"Foreign keys refer to keys of table {t.Name}.");
                Drop(s);
                return;
            case "MATERIALIZED VIEW":
                if (found is not TableDef { Materialized: not null } m) { if (s.IfExists) return; throw Ora("42P01", 12003, $"The materialized view {s.Name} does not exist."); }
                _root = _root.WithTable(Catalog.Without(m.Schema, m.Name), m, _ => null);
                return;
            case "VIEW": if (found is not ViewDef) { if (s.IfExists) return; throw Binder.NoTable(Catalog, s.Name); } break;
            case "SEQUENCE": if (found is not SequenceDef) { if (s.IfExists) return; throw Ora("42704", 2289, $"The sequence {s.Name} does not exist."); } break;
            case "SYNONYM":
                if (found is not SynonymDef) { if (s.IfExists) return; throw s.Name.Schema == "PUBLIC" ? Ora("42704", 1432, $"There is no public synonym {s.Name.Name}.") : Ora("42704", 1434, $"There is no synonym {s.Name}."); }
                break;
            case "INDEX":
                TableDef owner;
                try { owner = OwnerOfIndex(s.Name); }
                catch (DnpDbException) when (s.IfExists) { return; }
                if (Array.Find(owner.Indexes, i => i.Name == s.Name.Name)!.Constraint) throw Ora("2BP01", 2429, "This index enforces a unique or primary key.");
                DropIndexOra(owner, s.Name.Name);
                return;
            case "SCHEMA":
                var schema = Catalog.Schema(s.Name.Name);
                if (schema == null) { if (s.IfExists) return; throw Ora("3F000", 1918, $"The user {s.Name.Name} does not exist."); }
                if (schema == Catalog.Dialect.DefaultSchema || schema == c.Session.Schema) throw Ora("42501", 1940, "A user that is connected cannot be dropped.");
                var keys = Catalog.Keys(schema);
                if (keys.Count > 0 && !s.Cascade) throw Ora("2BP01", 1922, $"CASCADE must be given to drop {schema}.");
                foreach (var (_, d) in keys) if (d is TableDef x) { DropReferences(Catalog.Table(x.Id), _ => true); _root = _root.WithTable(Catalog.Without(x.Schema, x.Name), x, _ => null); }
                foreach (var (key, d) in keys) if (d is not TableDef) _root = _root.WithCatalog(Catalog.Without(schema, key));
                _root = _root.WithCatalog(Catalog.WithoutSchema(schema));
                return;
            default: throw Err.Internal(s.Kind);
        }
        _root = _root.WithCatalog(Catalog.Without(s.Name.Schema ?? c.Session.Schema, s.Name.Name));
    }

    private void TruncateOra(TruncateStatement s)
    {
        var t = Table(s.Table);
        if (t.ReadOnly) throw Ora("25006", 12081, $"Table {t.Name} is read only.");
        if (OwnCopy(t) is { } copy) { _root.Temporary!.TableForWrite(copy.Id).Clear(); return; }
        foreach (var (table, f) in Catalog.ReferencesTo(t.Id).Where(r => r.Table.Id != t.Id && !r.Key.Disabled))
            if (!(s.Cascade && f.OnDelete == RefAction.Cascade)) throw Ora("2BP01", 2266, $"Foreign keys refer to keys of table {t.Name}.");
            else TruncateOra(new TruncateStatement(new ObjectName(table.Schema, table.Name), false) { Cascade = true });
        Put(t, token => new TableData(t, token, _root.Table(t.Id).Identity) { NextRowId = _root.Table(t.Id).NextRowId });
    }

    /// <summary>Makes materialized views new that say REFRESH ON COMMIT.</summary>
    public Root RefreshAll()
    {
        foreach (var t in Catalog.Tables.Where(t => t is { Materialized: not null, OnCommit: "REFRESH" }).ToList()) Refresh(new RefreshStatement(new ObjectName(t.Schema, t.Name), true));
        return _root;
    }
}
