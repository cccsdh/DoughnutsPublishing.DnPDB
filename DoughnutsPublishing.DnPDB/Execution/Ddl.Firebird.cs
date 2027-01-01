namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What definitions of Firebird do differently from ISO SQL.</summary>
internal sealed partial class Ddl
{
    private string Main => Catalog.Dialect.DefaultSchema;

    private int? DefineFb(Statement s)
    {
        switch (s)
        {
            case CreateTableStatement x: CreateTableFb(x); return 0;
            case AlterTableStatement x:
                foreach (var a in x.Actions) AlterFb(Table(x.Name), a);
                return 0;
            case CreateViewStatement x: CreateViewFb(x); return 0;
            case FbIndexStatement x: CreateIndexFb(x); return 0;
            case FbSwitchStatement x: SwitchIndex(x); return 0;
            case CreateSequenceStatement x: CreateSequenceFb(x); return 0;
            case AlterSequenceStatement x: AlterSequenceFb(x); return 0;
            case CreateDomainStatement x: CreateDomainFb(x); return 0;
            case FbDomainStatement x: foreach (var step in x.Steps) AlterDomainFb(x, step); return 0;
            case FbUnitStatement x: UnitFb(x); return 0;
            case FbTriggerStatement x: AlterTriggerFb(x); return 0;
            case FbObjectStatement x: PutObject(x); return 0;
            case FbCommentStatement x: CommentFb(x); return 0;
            case DropStatement x: DropFb(x); return 0;
            default: return null;
        }
    }

    // ---- What is kept besides: see DuckDef

    private void NoteFb(char kind, string name, string sql, long? made = null) =>
        _root = _root.WithCatalog(Catalog.With(Main, DuckDef.Key(kind, name), new DuckDef(Main, kind, name, sql, null, made ?? Catalog.LastMade + 1)));
    private DuckDef? KnownNote(char kind, string name) => Catalog.Duck(kind, Main, name);

    private void PutObject(FbObjectStatement s)
    {
        var what = s.Kind == 'X' ? "Exception" : "Collation";
        var old = KnownNote(s.Kind, s.Name);
        if (old != null && s.Mode == FbMode.Create) throw Err.Make("42710", $"{what} {s.Name} already exists");
        if (old == null && s.Mode == FbMode.Alter) throw Err.Make("42704", $"{what} not found: {s.Name}");
        if (s.Kind == 'L' && FirebirdCatalog.VariantOf(s.Name) != null) throw Err.Make("42710", $"Collation {s.Name} already exists");
        NoteFb(s.Kind, s.Name, s.Kind == 'L' ? CollationFb(s.Sql).ToString() : s.Sql, old?.Made);
    }

    /// <summary>How strings with a collation compare.</summary>
    private Variant CollationFb(string name) => FirebirdCatalog.VariantOf(name) ?? (KnownNote('L', name) is { } own ? Enum.Parse<Variant>(own.Sql) : throw Err.Make("42704", $"COLLATION {name} is not defined"));

    private void CommentFb(FbCommentStatement s)
    {
        object? thing = s.Kind switch
        {
            "TABLE" => Find<TableDef>(new(null, s.Name)), "VIEW" => Find<ViewDef>(new(null, s.Name)), "SEQUENCE" => SequenceFb(s.Name), "DOMAIN" => Catalog.FindType(Main, s.Name),
            "INDEX" => Catalog.Tables.FirstOrDefault(t => FindIndex(t, s.Name) != null), "EXCEPTION" => KnownNote('X', s.Name), "COLUMN" => Catalog.Find(Main, s.Name),
            "PROCEDURE" or "FUNCTION" => RoutineFb(s.Kind == "FUNCTION", s.Name), "TRIGGER" or "PACKAGE" => UnitFb(s.Kind, s.Name),
            "PROCEDURE PARAMETER" => HasParameter(false), "FUNCTION PARAMETER" => HasParameter(true), "PARAMETER" => HasParameter(false) ?? HasParameter(true), _ => s
        };
        FbProc? HasParameter(bool function) => RoutineFb(function, s.Name) is { } p && p.Head.Parameters.Exists(a => a.Name == s.Column) ? p : null;
        if (thing == null) throw Err.Make("42704", $"COMMENT ON {s.Name} failed: {s.Kind} {s.Name} not found");
        if (s.Kind == "COLUMN" && !(thing is TableDef t ? t.Find(s.Column!) >= 0 : thing is ViewDef v && v.Columns!.Contains(s.Column))) throw Err.Make("42703", $"column {s.Column} does not exist in table/view {s.Name}");
        if (s.Kind.EndsWith("PARAMETER", StringComparison.Ordinal)) s = s with { Kind = ((FbProc)thing).Head.IsFunction ? "FUNCTION PARAMETER" : "PROCEDURE PARAMETER" };
        var key = s.Column == null ? $"{s.Kind}:{s.Name}" : $"{s.Kind}:{s.Name}.{s.Column}";
        if (string.IsNullOrEmpty(s.Comment)) Forget(key); else NoteFb('C', key, s.Comment);
    }

    private void Forget(string comment) => _root = _root.WithCatalog(Catalog.Without(Main, DuckDef.Key('C', comment)));
    private void ForgetAll(string kind, string name)
    {
        Forget($"{kind}:{name}");
        foreach (var d in Catalog.Ducks('C').Where(d => d.Name.StartsWith($"{(kind is "TABLE" or "VIEW" ? "COLUMN" : kind == "PACKAGE" ? "PROCEDURE" : kind + " PARAMETER")}:{name}.", StringComparison.Ordinal)).ToList()) Forget(d.Name);
        if (kind == "PACKAGE") foreach (var d in Catalog.Ducks('C').Where(d => d.Name.StartsWith($"FUNCTION:{name}.", StringComparison.Ordinal)).ToList()) Forget(d.Name);
    }

    // ---- Domains

    private SqlType KnownFb(SqlType t) => t.Wanted == null ? t : new Binder(_root, Main, [], false).KnownFb(t);

    private void CreateDomainFb(CreateDomainStatement s)
    {
        var name = s.Name.Name;
        if (Catalog.FindType(Main, name) != null) throw Err.Make("42710", $"Domain {name} already exists");
        if (s.Checks.Count > 1) throw Err.Make("42710", "Only one constraint allowed for a domain");
        var type = s.Collation == null ? s.Type : s.Type with { Variant = CollationFb(s.Collation) };
        PutDomain(new DomainDef(Main, name, type, s.NotNull, s.Default?.Sql, [.. s.Checks.Select(k => new CheckDef("", k.Condition.Sql))]) { Charset = SetOf(s.Charset, s.Collation) });
    }

    // The character set and collation as they were written, for the system tables
    private static string? SetOf(string? set, string? collation) => collation != null ? $"{set ?? "UTF8"}:{collation}" : set == "UTF8" ? null : set;

    private void PutDomain(DomainDef d)
    {
        _ = new DomainRules(d, _root);
        PutType(Main, d.Name, d);
    }

    private void AlterDomainFb(FbDomainStatement s, FbDomainStep step)
    {
        var d = Catalog.FindType(Main, s.Name) as DomainDef ?? throw Err.Make("42704", $"Domain not found: {s.Name}");
        if (step.What == "TO")
        {
            if (Catalog.FindType(Main, step.To!) != null) throw Err.Make("42710", $"Domain {step.To} already exists");
            PutDomain(d with { Name = step.To! });
            foreach (var t in Users(d)) Redefine(t with { Columns = Array.ConvertAll(t.Columns, x => x.Domain == Key(d) ? x with { Domain = $"{Main}.{step.To}" } : x) });
            _root = _root.WithCatalog(Catalog.Without(Main, Catalog.TypeName(d.Name)));
            return;
        }
        if (step.What == "CHECK" && d.Checks.Length > 0) throw Err.Make("42710", "Only one constraint allowed for a domain");
        var next = step.What switch
        {
            "TYPE" => d with { Type = KnownFb(step.Type!) with { Domain = null } }, "DEFAULT" => d with { Default = step.E!.Sql }, "DROP DEFAULT" => d with { Default = null },
            "CHECK" => d with { Checks = [new CheckDef("", step.E!.Sql)] }, "DROP CHECK" => d with { Checks = [] }, _ => d with { NotNull = step.What == "NOT NULL" }
        };
        if (step.What == "TYPE") CheckChange(d.Name, d.Type, next.Type);
        PutDomain(next);
        foreach (var t in Users(d))
        {
            if (step.What != "TYPE")
            {
                var def = Redefine(t with { });
                if (step.What == "NOT NULL") foreach (var x in t.Columns) if (x.Domain == Key(d)) NoNulls(def, t.Find(x.Name));
                continue;
            }
            foreach (var x in t.Columns) if (x.Domain == Key(d)) Change(Catalog.Table(t.Id), new AlterColumn(x.Name, ColumnChange.Type) { Type = next.Type });
        }
    }

    // What Firebird does not turn into something else
    private static void CheckChange(string name, SqlType from, SqlType to)
    {
        if (from.IsString && !to.IsString) throw Err.Make("42846", $"Cannot change datatype for {name} from a character type to a non-character type.");
        if (from.IsString && to.Length >= 0 && from.Length > to.Length) throw Err.Make("42846", $"New size specified for {name} must be at least {from.Length} characters.");
        if (FirebirdText.IsExact(from) && FirebirdText.IsExact(to) && (FirebirdText.Size(from) > FirebirdText.Size(to) || Before(from) > Before(to))
            || from.IsNumber && !to.IsNumber && !to.IsString || from.IsFloat && FirebirdText.IsExact(to) || from.Code == SqlTypeCode.Double && to.Code == SqlTypeCode.Real || from.Code == SqlTypeCode.Boolean && to.Code != from.Code
            || from.IsDateTime && to.Code != from.Code && !to.IsString && !(from.Code is SqlTypeCode.Date or SqlTypeCode.Timestamp && to.Code is SqlTypeCode.Date or SqlTypeCode.Timestamp))
            throw Err.Make("42846", $"Conversion of {name} from {FirebirdText.Declared(from)} to {FirebirdText.Declared(to)} is not supported.");
        if (from.Code is SqlTypeCode.Clob or SqlTypeCode.Blob || to.Code is SqlTypeCode.Clob or SqlTypeCode.Blob) throw Err.Make("42846", $"Cannot change datatype for {name}. Changing datatype is not supported for BLOB or ARRAY columns.");

        // Digits before the point
        static int Before(SqlType t) => t.Code switch { SqlTypeCode.SmallInt => 5, SqlTypeCode.Integer => 10, SqlTypeCode.BigInt => 19, _ => t.Length - t.Scale };
    }

    private static void CheckUnkeyed(TableDef t, string column)
    {
        var at = Column(t, column);
        if (Array.Exists(t.Indexes, i => i.Constraint && i.Columns.Contains(at)) || Array.Exists(t.Foreign, f => f.Columns.Contains(at))) throw Err.Make("2BP01", "Cannot update index segment used by an Integrity Constraint");
    }

    // ---- Names of constraints

    // INTEG_1 and so on, over the whole database
    private int LastNumber() => Catalog.Tables.SelectMany(ConstraintNames).Select(n => n.StartsWith("INTEG_", StringComparison.Ordinal) && int.TryParse(n.AsSpan(6), out var i) ? i : 0).DefaultIfEmpty().Max();

    private static IEnumerable<string> ConstraintNames(TableDef t) =>
        t.Indexes.Where(i => i.Constraint).Select(i => i.Name).Concat(t.Checks.Select(k => k.Name)).Concat(t.Foreign.Select(f => f.Name)).Concat(t.Columns.Where(x => x.DefaultName != null).Select(x => x.DefaultName!));

    private sealed class Names_(Ddl ddl)
    {
        private int _last = ddl.LastNumber();
        private readonly HashSet<string> _taken = [.. ddl.Catalog.Tables.SelectMany(ConstraintNames)];
        public string Next(string? given) => given == null ? $"INTEG_{++_last}" : _taken.Add(given) ? given : throw Err.Make("42710", $"There is a constraint {given} already.");
    }

    private ColumnSpec Prepared(ColumnSpec x, TableDef before, Names_ names)
    {
        var type = KnownFb(x.Type);
        if (x.Collation != null) type = type.IsString ? type with { Variant = CollationFb(x.Collation) } : throw Err.Make("42804", $"COLLATE needs a string, which column {x.Name} is not.");
        if (x.Generated != null && type.IsNull) type = Kept(TableRules.TypeOf(before, x.Generated.Sql, _root));
        if (x.Identity != null && !(FirebirdText.IsExact(type) && type.Scale == 0)) throw Err.Make("42804", $"Identity column {x.Name} must be of exact number type with zero scale");
        if (x.Identity is { Increment: 0 }) throw Err.Make("42804", $"INCREMENT BY 0 is an illegal option for identity column {x.Name}");
        return x with { Type = type, NotNullName = x.NotNull ? names.Next(x.NotNullName) : null, Constraints = x.Constraints.ConvertAll(k => k with { Name = names.Next(k.Name) }) };
    }

    // The type of an expression as a column has it
    private static SqlType Kept(SqlType t) => t.Code == SqlTypeCode.Null ? new SqlType(SqlTypeCode.Char, 1) : t.Variant == Variant.Scaled && t.Scale == 0 && FirebirdText.Size(t) <= 2 ? SqlType.BigInt : t;

    // What the shared code does not know of columns and keys
    private TableDef Finished(TableDef t, List<ColumnSpec> columns, IEnumerable<ConstraintSpec> constraints)
    {
        var used = constraints.Where(k => k.Using != null).ToDictionary(k => k.Name!, k => k.Using!.Split(':', 2));
        foreach (var x in used.Values) CheckIndexName(x[1]);
        return Redefine(t with
        {
            Columns = Array.ConvertAll(t.Columns, x => columns.Find(s => s.Name == x.Name) is { } s ? x with { Type = x.Type with { Domain = null }, Domain = s.Type.Domain, DefaultName = s.NotNullName, Collation = SetOf(s.Charset, s.Collation) } : x),
            Indexes = Array.ConvertAll(t.Indexes, i => used.TryGetValue(i.Name, out var u) ? i with { Options = [.. u] } : i)
        });
    }

    // ---- Tables

    private void CreateTableFb(CreateTableStatement s)
    {
        if (Catalog.Find(Main, s.Name.Name) is { }) throw Err.Make("42P07", $"Table {s.Name.Name} already exists");
        var names = new Names_(this);
        var before = new TableDef(0, Main, s.Name.Name, []) { Dialect = Catalog.Dialect };
        var columns = new List<ColumnSpec>();
        foreach (var x in s.Columns)
        {
            columns.Add(Prepared(x, before, names));
            before = before with { Columns = [.. before.Columns, new ColumnDef(x.Name, columns[^1].Type with { Domain = null })] };
        }
        var constraints = s.Constraints.ConvertAll(k => k with { Name = names.Next(k.Name) });
        foreach (var k in columns.SelectMany(x => x.Constraints).Concat(constraints)) if (k is ForeignSpec f) SameTypes(before, f);
        CreateTable(s with { Columns = columns, Constraints = constraints });
        var t = Finished(Table(s.Name), columns, columns.SelectMany(x => x.Constraints).Concat(constraints));
        if (s.Global) Redefine(t with { OnCommit = s.OnCommit });
    }

    private void SameTypes(TableDef t, ForeignSpec f)
    {
        var target = f.Target.Name == t.Name ? t : Table(f.Target);
        var to = f.TargetColumns ?? target.PrimaryKey?.Columns.Select(i => target.Columns[i].Name).ToList();
        if (to == null || to.Count != f.Columns.Count) return;
        for (var i = 0; i < to.Count; i++)
            if (t.Find(f.Columns[i]) is >= 0 and var a && target.Find(to[i]) is >= 0 and var b && (t.Columns[a].Type, target.Columns[b].Type) is var (x, y)
                && (FirebirdText.IsExact(x) && FirebirdText.IsExact(y) ? FirebirdText.Size(x) != FirebirdText.Size(y) || x.Scale != y.Scale : x.Kind != y.Kind))
                throw Err.Make("42804", $"partner index segment no {i + 1} has incompatible data type");
    }

    private void AlterFb(TableDef t, AlterAction action)
    {
        switch (action)
        {
            case AddColumn a:
            {
                var column = Prepared(a.Column, t, new Names_(this));
                foreach (var k in column.Constraints) if (k is ForeignSpec f) SameTypes(t with { Columns = [.. t.Columns, new ColumnDef(column.Name, column.Type)] }, f);
                // Rows that are there get the default only if they must have a value
                var domain = column.Type.Domain is { } d ? DomainRules.Of(d, _root) : null;
                var must = column.NotNull || domain?.NotNull == true;
                Add(t, new AddColumn(column with { NotNull = false, Identity = null, Default = must ? column.Default ?? (domain?.Source is { } sql ? new SourceExpr(Parser.ParseExpression(sql, Catalog.Dialect), sql) : null) : null }, false));
                t = Catalog.Table(t.Id);
                if (column.Identity != null && _root.Table(t.Id).Rows.Count > 0) throw Holds(t, column.Name);
                if (column.Identity != null) Change(t, new AlterColumn(column.Name, ColumnChange.AddIdentity) { Identity = column.Identity, Always = column.IdentityAlways });
                t = Catalog.Table(t.Id);
                var at = t.Find(column.Name);
                if (must) NoNulls(t, at);
                Finished(t with { Columns = [.. t.Columns.Select((x, i) => i == at ? x with { Default = column.Default?.Sql, Nullable = x.Nullable && !column.NotNull } : x)] }, [column], column.Constraints);
                return;
            }
            case AddConstraint a:
            {
                var k = a.Constraint with { Name = new Names_(this).Next(a.Constraint.Name) };
                if (k is ForeignSpec f) SameTypes(t, f);
                if (k is KeySpec { Primary: true } p && p.Columns.Find(n => t.Find(n) is >= 0 and var i && t.Columns[i] is { Nullable: true } x && (x.Domain == null || !DomainRules.Of(x.Domain, _root).NotNull)) is { } open)
                    throw Err.Make("42P16", $"Column: {open} not defined as NOT NULL - cannot be used in PRIMARY KEY constraint definition");
                // Rows that are there need not pass a new check
                Alter(t, new AddConstraint(k) { NoCheck = k is CheckSpec });
                if (k.Using != null) Finished(Catalog.Table(t.Id), [], [k]);
                return;
            }
            case DropConstraint a when Array.Find(t.Columns, x => x.DefaultName == a.Name) is { } x: Redefine(With(t, x with { Nullable = true, DefaultName = null })); return;
            case DropColumn a:
                var before = _root;
                Alter(t, a);
                CheckUsersFb(before, a.Name);
                Forget($"COLUMN:{t.Name}.{a.Name}");
                return;
            case RenameColumn a:
                CheckUnkeyed(t, a.From);
                var unchanged = _root;
                Alter(t, a);
                CheckUsersFb(unchanged, a.From);
                if (KnownNote('C', $"COLUMN:{t.Name}.{a.From}") is { } comment) { NoteFb('C', $"COLUMN:{t.Name}.{a.To}", comment.Sql); Forget(comment.Name); }
                return;
            case PlaceColumn a:
            {
                Column(t, a.Name);
                var others = t.Shown.Where(x => x.Name != a.Name).ToList();
                if (a.Position < 1) throw Err.Make("42P16", "The position of a column begins with 1.");
                Place(t, a.Name, a.Position == 1 ? "" : others[Math.Min(a.Position - 2, others.Count - 1)].Name);
                return;
            }
            case ComputeColumn a:
            {
                var at = Column(t, a.Name);
                if (t.Columns[at].Generated == null) throw Err.Make("42P16", $"Cannot add or remove COMPUTED from column {a.Name}");
                var type = a.Type != null ? KnownFb(a.Type) : Kept(TableRules.TypeOf(t with { Columns = t.Columns[..at] }, a.E.Sql, _root));
                var def = With(t, t.Columns[at] with { Generated = a.E.Sql, Type = type });
                var rules = def.Rules(_root);
                var rc = rules.Begin(At(_root));
                Rebuild(t, def, row => { var next = (SqlValue[])row.Clone(); rules.Compute(rc, def, next); return next; });
                return;
            }
            case NumberColumn a:
            {
                var at = Column(t, a.Name);
                if (t.Columns[at].Identity is not { } was) throw Err.Make("42P16", $"Column {a.Name} is not an identity column");
                if (a.Increment == 0) throw Err.Make("42804", $"INCREMENT BY 0 is an illegal option for identity column {a.Name}");
                var now = was with { Always = a.Always ?? was.Always, Increment = a.Increment ?? was.Increment };
                var state = _root.Table(t.Id).Identity!;
                var next = a.Restart ? a.With ?? was.Start : state.Next - was.Increment + now.Increment;
                Rebuild(t, With(t, t.Columns[at] with { Identity = now }), identity: new SequenceState(next));
                return;
            }
            case AlterColumn { Change: ColumnChange.Type } a:
            {
                var x = t.Columns[Column(t, a.Name)];
                if (x.Generated != null) throw Err.Make("42P16", $"Cannot add or remove COMPUTED from column {a.Name}");
                var type = KnownFb(a.Type!);
                CheckUnkeyed(t, a.Name);
                CheckChange("column " + a.Name, x.Type, type);
                if (type.IsString && type.Variant == Variant.None) type = type with { Variant = x.Type.Variant };
                Change(t, new AlterColumn(a.Name, ColumnChange.Type) { Type = type with { Domain = null } });
                t = Catalog.Table(t.Id);
                if (x.Domain != type.Domain) Redefine(With(t, t.Columns[t.Find(a.Name)] with { Domain = type.Domain }));
                return;
            }
            case AlterColumn { Change: ColumnChange.SetNotNull } a:
            {
                var at = Column(t, a.Name);
                NoNulls(t, at);
                if (t.Columns[at].Nullable) Redefine(With(t, t.Columns[at] with { Nullable = false, DefaultName = new Names_(this).Next(null) }));
                return;
            }
            case AlterColumn { Change: ColumnChange.DropNotNull } a:
                Alter(t, a);
                t = Catalog.Table(t.Id);
                Redefine(With(t, t.Columns[t.Find(a.Name)] with { DefaultName = null }));
                return;
            case AlterColumn { Change: ColumnChange.SetDefault or ColumnChange.DropDefault } a when t.Find(a.Name) is >= 0 and var i && t.Columns[i].Generated != null:
                throw Err.Make("42P16", $"Cannot add or remove COMPUTED from column {a.Name}");
            default: Alter(t, action); return;
        }

        static TableDef With(TableDef t, ColumnDef x) => t with { Columns = Array.ConvertAll(t.Columns, o => o.Name == x.Name ? x : o) };
    }

    private void NoNulls(TableDef t, int at)
    {
        var cursor = _root.Table(t.Id).Rows.First();
        while (cursor.Next()) if (cursor.Value[at].IsNull) throw Holds(t, t.Columns[at].Name);
    }
    private static DnpDbException Holds(TableDef t, string column) => Err.Make("42P16", $"Cannot make field {column} of table {t.Name} NOT NULL because there are NULLs present");

    // ---- Indexes

    /// <summary>The name of an index: that of its constraint, unless it has one of its own.</summary>
    public static string IndexName(IndexDef i) => i.Constraint && i.Options is [_, { Length: > 0 } name] ? name
        : i.Constraint && i.Name.StartsWith("INTEG_", StringComparison.Ordinal) ? (i.Primary ? "RDB$PRIMARY" : "RDB$") + i.Name[6..] : i.Name;
    private static IndexDef? FindIndex(TableDef t, string name) => Array.Find(t.Indexes, i => IndexName(i) == name);

    private void CheckIndexName(string name)
    {
        if (Catalog.Tables.Any(t => FindIndex(t, name) != null)) throw Err.Make("42P07", $"Index {name} already exists");
    }

    private void CreateIndexFb(FbIndexStatement s)
    {
        CheckIndexName(s.Name);
        var old = Table(s.Table);
        var t = old;
        int[] columns;
        if (s.E != null)
        {
            NoSubquery(s.E.E);
            var at = HiddenColumn(t, s.E.Sql);
            if (at < 0)
            {
                at = t.Columns.Length;
                var n = 1;
                while (t.Find($"\u0001{n}") >= 0) n++;
                t = t with { Columns = [.. t.Columns, new ColumnDef($"\u0001{n}", TableRules.TypeOf(t, s.E.Sql, _root)) { Generated = s.E.Sql, Hidden = true }] };
            }
            columns = [at];
        }
        else columns = Columns(t, s.Columns!);
        if (Array.Exists(columns, i => t.Columns[i].Type.Code is SqlTypeCode.Blob or SqlTypeCode.Clob)) throw Err.Make("42804", "attempt to index BLOB column in index " + s.Name);
        if (s.Filter != null) { NoSubquery(s.Filter.E); TableRules.Test(t, s.Filter.Sql); }
        var def = t with { Indexes = [.. t.Indexes, new IndexDef(s.Name, columns, s.Unique) { Filter = s.Filter?.Sql, Options = s.Descending ? ["DESC"] : null }] };
        if (def.Columns.Length == old.Columns.Length) { Rebuild(old, def); return; }
        var rules = def.Rules(_root);
        var rc = rules.Begin(At(_root));
        Rebuild(old, def, row =>
        {
            SqlValue[] wide = [.. row[..^1], SqlValue.Null, row[^1]];
            rules.Compute(rc, def, wide);
            return wide;
        });
    }

    // One that is not active stays, but does not keep values unique
    private void SwitchIndex(FbSwitchStatement s)
    {
        var t = Catalog.Tables.FirstOrDefault(t => FindIndex(t, s.Index) != null) ?? throw Err.Make("42704", $"Index not found: {s.Index}");
        var i = FindIndex(t, s.Index)!;
        if (s.On == null) return;
        if (i.Constraint) { if (s.On == true) return; throw Err.Make("42P16", $"The index {s.Index} belongs to a constraint."); }
        var next = s.On == true ? i with { Unique = i.Unique || i.Method == "inactive unique", Method = "btree" } : i.Method != "btree" ? i : i with { Unique = false, Method = i.Unique ? "inactive unique" : "inactive" };
        Rebuild(t, t with { Indexes = Array.ConvertAll(t.Indexes, o => o.Name == i.Name ? next : o) });
    }

    // ---- Views and sequences

    private void CreateViewFb(CreateViewStatement s)
    {
        var name = s.Name.Name;
        var old = Catalog.Find(Main, name);
        if (old == null && s.MustExist) throw Err.Make("42P01", $"View {name} does not exist");
        if (old != null && !(s.Replace && old is ViewDef)) throw Err.Make("42P07", $"Table {name} already exists");
        var q = new Binder(_root.With(null), Main, [], false).Query(s.Query, null, null);
        if (s.Columns == null && FirstOf(s.Query.Body) is { } first && first.Items.Exists(i => i.Alias == null && !i.Star && i.E is not ColumnExpr)) throw Err.Make("42P16", "must specify column name for view select expression");
        if (s.Columns != null && s.Columns.Count != q.Cols.Length) throw Err.Make("42P16", "number of columns does not match select list");
        var names = s.Columns ?? [.. q.Cols.Select(x => x.Name)];
        if (names.Distinct().Count() != names.Count) throw Err.Make("42701", "Two columns of the view have the same name.");
        NoteFb('V', name, s.Check == null ? s.Sql : s.Sql + " WITH CHECK OPTION", KnownNote('V', name)?.Made);
        _root = _root.WithCatalog(Catalog.With(Main, name, new ViewDef(Main, name, [.. names], WithoutStars(s, Main)) { Check = s.Check, Triggers = (old as ViewDef)?.Triggers ?? [] }));
        if (old is ViewDef) CheckViews(false);

        static SelectBody? FirstOf(QueryBody b) => b switch { SelectBody s => s, SetBody o => FirstOf(o.L), NestedBody n => FirstOf(n.Query.Body), _ => null };
    }

    private SequenceDef? SequenceFb(string name) => Catalog.Find(Main, Catalog.SequenceName(name)) as SequenceDef;

    private void CreateSequenceFb(CreateSequenceStatement s)
    {
        var name = s.Name.Name;
        if (s.Options.Increment == 0) throw Err.Make("42P16", $"INCREMENT BY 0 is an illegal option for sequence {name}");
        if (SequenceFb(name) != null)
        {
            if (!s.Replace) throw Err.Make("42P07", $"Sequence {name} already exists");
            var o = s.Options;
            AlterSequenceFb(new AlterSequenceStatement(s.Name, o with { Start = null, Restart = o.Restart || o.Start != null, RestartWith = o.RestartWith ?? o.Start }, o.Increment != 1 ? ["INCREMENT"] : []));
            return;
        }
        var start = s.Options.Start ?? s.Options.RestartWith ?? 1;
        _root = _root.WithCatalog(Catalog.With(Main, Catalog.SequenceName(name), new SequenceDef(Main, name, SqlType.BigInt, start, s.Options.Increment, long.MinValue, long.MaxValue, false, new SequenceState(start))));
        NoteFb('G', name, "");
    }

    private void AlterSequenceFb(AlterSequenceStatement s)
    {
        var old = SequenceFb(s.Name.Name) ?? throw Err.Make("42704", $"Sequence {s.Name.Name} not found");
        var increment = s.Given.Contains("INCREMENT") ? s.Options.Increment : old.Increment;
        if (increment == 0) throw Err.Make("42P16", $"INCREMENT BY 0 is an illegal option for sequence {s.Name.Name}");
        var next = old with { Increment = increment, State = old.State.Copy() };
        if (s.Options.Restart) next.State.Restart((s.Options.RestartWith ?? old.Start) + (s.IsGiven ? increment : 0));
        else next.State.Move(increment - old.Increment);
        _root = _root.WithCatalog(Catalog.With(Main, Catalog.SequenceName(old.Name), next));
    }

    // ---- DROP

    private void DropFb(DropStatement s)
    {
        var name = s.Name.Name;
        switch (s.Kind)
        {
            case "EXCEPTION" or "COLLATION":
                var kind = s.Kind == "EXCEPTION" ? 'X' : 'L';
                if (KnownNote(kind, name) == null) throw Err.Make("42704", $"{s.Kind} not found: {name}");
                var known = _root;
                _root = _root.WithCatalog(Catalog.Without(Main, DuckDef.Key(kind, name)));
                CheckUsersFb(known, name);
                break;
            case "DOMAIN":
                var d = Catalog.FindType(Main, name) as DomainDef ?? throw Err.Make("42704", $"Domain not found: {name}");
                if (Users(d) is [var user, ..]) throw Err.Make("2BP01", $"Domain {name} is used in table {user.Name} and cannot be dropped");
                var earlier = _root;
                _root = _root.WithCatalog(Catalog.Without(Main, Catalog.TypeName(name)));
                CheckUsersFb(earlier, name);
                break;
            case "INDEX":
                var owner = Catalog.Tables.FirstOrDefault(t => FindIndex(t, name) != null) ?? throw Err.Make("42704", $"Index not found: {name}");
                var index = FindIndex(owner, name)!;
                if (index.Constraint) throw Err.Make("2BP01", $"The index {name} belongs to a constraint.");
                Rebuild(owner, owner with { Indexes = [.. owner.Indexes.Where(i => i.Name != index.Name)] });
                break;
            case "PROCEDURE" or "FUNCTION" or "PACKAGE" or "PACKAGE BODY" or "TRIGGER": DropUnitFb(s.Kind, name); break;
            case "SEQUENCE":
                if (SequenceFb(name) == null) { if (s.IfExists) return; throw Err.Make("42704", $"Generator not found: {name}"); }
                var all = _root;
                _root = _root.WithCatalog(Catalog.Without(Main, Catalog.SequenceName(name)).Without(Main, DuckDef.Key('G', name)));
                CheckDefaults();
                CheckUsersFb(all, name);
                break;
            default:
                var old = Catalog.Find(Main, name);
                if (old == null && s.IfExists) return;
                if (s.Kind == "TABLE" && old is not TableDef || s.Kind == "VIEW" && old is not ViewDef) throw Err.Make("42P01", $"{(s.Kind == "VIEW" ? "View" : "Table")} {name} does not exist");
                var before = _root;
                Drop(s);
                CheckUsersFb(before, name);
                WithTriggers(Main, name, _ => null);
                _root = _root.WithCatalog(Catalog.Without(Main, DuckDef.Key('V', name)));
                break;
        }
        ForgetAll(s.Kind, name);
    }
}
