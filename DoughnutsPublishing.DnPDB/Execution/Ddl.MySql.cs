namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What MySQL defines in its own way: AUTO_INCREMENT, indexes on beginnings and expressions, the places of columns, and names of its own.</summary>
internal sealed partial class Ddl
{
    /// <summary>Where a foreign key points whose table is not there.</summary>
    private const int NoTable = int.MinValue;

    // Gives the number of rows, or null for a statement that is like those of others
    private int? RunMy(Statement s)
    {
        if (temporary == null && IsTemporaryMy(s)) return RunTemporary(s);
        switch (s)
        {
            case CreateTableStatement x: return CreateTableMy(x);
            case CreateViewStatement { IfNotExists: true } x when Catalog.Find(SchemaOf(x.Name), x.Name.Name) != null: return 0;
            case AlterTableStatement x: AlterMy(x); return 0;
            case DropStatement { Kind: "TABLE" or "VIEW" } x: DropMy(x); return 0;
            case TruncateStatement x: TruncateMy(x); return 0;
            // The database of the connection is always there, and is only emptied
            case CreateSchemaStatement x when Catalog.SameSchema(x.Name, Catalog.Dialect.DefaultSchema) && !Catalog.InSchema(Catalog.Dialect.DefaultSchema).Any(): return 0;
            case CreateSchemaStatement { IfNotExists: false } x when Catalog.Schema(x.Name) != null || Catalog.IsInformation(x.Name): throw My(1007, "HY000", $"Can't create database '{x.Name}'; database exists.");
            case DropStatement { Kind: "SCHEMA" } x: DropDatabase(x); return 0;
            case CreateProgramStatement x: if (x.Program.Kind == MyProgram.Trigger) CreateTrigger(x); else CreateProgram(x); return 0;
            case AlterProgramStatement x: AlterProgram(x); return 0;
            case DropStatement { Kind: "PROCEDURE" or "FUNCTION" } x:
                if (ProgramOf(x.Name, x.Kind == "FUNCTION" ? MyProgram.Function : MyProgram.Procedure, x.IfExists) is { } gone) _root = _root.WithCatalog(Catalog.Without(gone.Schema, ProgramDef.Key(gone.Kind, gone.Name)));
                return 0;
            case DropStatement { Kind: "TRIGGER" } x: DropTriggerMy(x); return 0;
            default: return null;
        }
    }

    private bool IsTemporaryMy(Statement s)
    {
        if (s is CreateTableStatement { OwnSession: true }) return true;
        if (c.Root.Temporary is not { } own) return false;
        return s switch { AlterTableStatement x => Has(x.Name), TruncateStatement x => Has(x.Table), DropStatement { Kind: "TABLE", Also: null or { Count: 0 } } x => Has(x.Name), _ => false };

        bool Has(ObjectName n) => (n.Schema == null || Catalog.SameSchema(n.Schema, Catalog.Dialect.DefaultSchema)) && own.Catalog.Find(Catalog.Dialect.DefaultSchema, n.Name) != null;
    }

    private static DnpDbException My(int number, string state, string message) => Err.Make(state, message).As(number);

    // ---- CREATE TABLE

    private int CreateTableMy(CreateTableStatement s)
    {
        var schema = SchemaOf(s.Name);
        if (Catalog.Find(schema, s.Name.Name) != null) return s.IfNotExists ? 0 : throw My(1050, "42S01", $"Table '{s.Name.Name}' already exists.");
        if (s.Like != null)
        {
            var from = new Binder(c.Root, c.Session.SearchPath, [], false).Table(s.Like);
            var n = 0;
            var same = new TableDef(NewId, schema, s.Name.Name, from.Columns)
            {
                Dialect = Catalog.Dialect, Indexes = from.Indexes, Checks = [.. from.Checks.Select(k => k with { Name = $"{s.Name.Name}_chk_{++n}" })], Comment = from.Comment, Collation = from.Collation, RowIdColumn = from.RowIdColumn
            };
            Put(same, token => new TableData(same, token, same.IdentityColumn >= 0 ? new SequenceState(1) : null));
            same.Rules(_root);
            Arrived(same);
            return 0;
        }
        var specs = s.Columns;
        Binder? b = null;
        Bound_? query = null;
        if (s.As != null)
        {
            b = new Binder(c.Root, c.Session.SearchPath, c.Types, false);
            query = b.Query(s.As, null, null);
            if (query.Cols.Select(x => x.Name).Distinct(Names).Count() < query.Cols.Length) throw My(1060, "42S21", "Two columns of the query have the same name.");
            // Columns that the query does not have come first
            specs = [.. s.Columns.Where(x => !query.Cols.Any(q => Same(q.Name, x.Name))), .. query.Cols.Select(q => s.Columns.Find(x => Same(x.Name, q.Name)) ?? Copied(q))];
        }
        var names = new HashSet<string>(Names);
        foreach (var x in specs) if (!names.Add(x.Name)) throw My(1060, "42S21", $"Duplicate column name '{x.Name}'.");
        var t = new TableDef(NewId, schema, s.Name.Name, []) { Dialect = Catalog.Dialect, Collation = s.Options?.Collation ?? Variant.None, Comment = s.Options?.Comment };
        t = t with { Columns = [.. specs.Select(x => DefineMy(t, x))] };
        if (t.Columns.Count(x => x.Identity != null) > 1) throw NoKey();
        var constraints = specs.SelectMany(x => x.Constraints).Concat(s.Constraints).ToList();
        foreach (var k in constraints) if (k is not ForeignSpec) t = WithMy(t, k);
        t = Keyed(t);
        CheckNumbered(t);
        Put(t, token => new TableData(t, token, t.IdentityColumn >= 0 ? new SequenceState(Math.Max(1, s.Options?.AutoIncrement ?? 1)) : null));
        CheckDefaultsMy(t);
        foreach (var k in constraints) if (k is ForeignSpec) t = WithReference(t, k);
        Arrived(t);
        if (query == null) return 0;
        var rows = new List<SqlValue[]>();
        var run = new Ctx { Root = c.Root, Session = c.Session, Params = c.Params, Types = c.Types, Rows = new SqlValue[]?[b!.Slots], Cache = new object?[b.Caches], Now = c.Now, Cancel = c.Cancel, Deadline = c.Deadline, Fit = StrictFit };
        var to = query.Cols.Select(q => t.Find(q.Name)).ToArray();
        var values = query.Cols.Select((q, i) => b.Assigned(new XCol(query.Slot, i, q.Type, q.Name), t.Columns[to[i]].Type)).ToArray();
        foreach (var _ in query.Op.Run(run)) rows.Add(Array.ConvertAll(values, x => x.Eval(run)));
        var at = At(_root);
        at.Fit = StrictFit;
        var maker = new RowMaker(at, t);
        Put(t, token =>
        {
            var data = new TableData(t, token, _root.Table(t.Id).Identity);
            foreach (var row in rows) data.Insert(maker.Make(to, row, false));
            return data;
        });
        return rows.Count;

        // A column like the one behind the query, with its default
        ColumnSpec Copied(Col q)
        {
            var origin = q.Origin is { } o && (Catalog.Find(o.Schema, o.Table) ?? c.Root.Temporary?.Catalog.Find(o.Schema, o.Table)) is TableDef from && from.Find(o.Column) is >= 0 and var i ? from.Columns[i] : null;
            var type = origin?.Type ?? (q.Type.IsNull ? new SqlType(SqlTypeCode.VarBinary, 0) : q.Type.Code == SqlTypeCode.BigInt ? SqlType.BigInt : q.Type);
            return new ColumnSpec(q.Name, type) { NotNull = origin is { Nullable: false }, Default = origin?.Identity != null ? Parsed("0") : origin?.Default == null ? null : Parsed(origin.Default), Comment = origin?.Comment, Collated = true };
        }
    }

    private Fit StrictFit => c.Session.IsStrict ? Fit.Strict : Fit.Nearest;

    private ColumnDef DefineMy(TableDef t, ColumnSpec s)
    {
        var type = s.Type;
        if (type.IsString && !s.Collated) type = type with { Variant = t.Collation };
        var notNull = s.NotNull || s.Identity != null;
        if (s.Identity != null && !type.IsInteger && type != MySqlText.UnsignedLong) throw My(1063, "42000", $"Incorrect column specifier for column '{s.Name}'.");
        if (s.Default != null)
        {
            NoSubquery(s.Default.E);
            var isNull = s.Default.E is LiteralExpr { Value.IsNull: true };
            if (s.Identity != null || isNull && notNull) throw NoDefault(s.Name);
            if (type.Code is SqlTypeCode.Clob or SqlTypeCode.Blob or SqlTypeCode.Json && !isNull && s.Default.E is LiteralExpr && !IsWrapped(s.Default.Sql)) throw My(1101, "42000", $"BLOB, TEXT or JSON column '{s.Name}' can't have a default value.");
        }
        if (s.Generated != null)
        {
            NoSubquery(s.Generated.E);
            if (s.Default != null || s.Identity != null) throw My(1221, "HY000", $"Column {s.Name} is generated, and has no default or AUTO_INCREMENT.");
        }
        return new ColumnDef(s.Name, type)
        {
            Nullable = !notNull, Default = s.Default?.Sql, Generated = s.Generated?.Sql, OnUpdate = s.OnUpdate, Stored = s.Stored, Comment = s.Comment,
            Identity = s.Identity == null ? null : new IdentityDef(1, 1, 1, Largest(type), false, false)
        };
    }

    // An expression in parentheses, behind the mark for sql_mode
    private bool IsWrapped(string sql) => Lexer.Read(sql, Catalog.Dialect)[0] is { Kind: TokenKind.Symbol, Text: "(" };

    private static long Largest(SqlType t) => (t.Code, t.Variant) switch
    {
        (SqlTypeCode.TinyInt, Variant.Byte) => 255, (SqlTypeCode.TinyInt, _) => 127, (SqlTypeCode.SmallInt, Variant.Unsigned) => 65535, (SqlTypeCode.SmallInt, _) => 32767,
        (SqlTypeCode.Integer, Variant.Medium) => 8388607, (SqlTypeCode.Integer, Variant.MediumUnsigned) => 16777215, (SqlTypeCode.Integer, Variant.Unsigned) => uint.MaxValue, (SqlTypeCode.Integer, _) => int.MaxValue, _ => long.MaxValue
    };

    private static DnpDbException NoDefault(string column) => My(1067, "42000", $"Invalid default value for '{column}'.");
    private static DnpDbException NoKey() => My(1075, "42000", "Incorrect table definition; there can be only one auto column and it must be defined as a key.");

    private static void CheckNumbered(TableDef t)
    {
        if (t.IdentityColumn is >= 0 and var i && !Array.Exists(t.Indexes, k => k.Columns[0] == i)) throw NoKey();
    }

    // Finds out whether defaults fit their columns
    private void CheckDefaultsMy(TableDef t)
    {
        var rules = t.Rules(_root);
        var at = At(_root);
        at.Fit = Fit.Strict;
        for (var i = 0; i < t.Columns.Length; i++)
        {
            var x = t.Columns[i];
            if (x.Default == null || Parser.ParseExpression(x.Default, Catalog.Dialect) is not (LiteralExpr or NegateExpr)) continue;
            try { TableRules.Default(rules.Begin(at), _root.Table(t.Id), i); }
            catch (DnpDbException) { throw NoDefault(x.Name); }
        }
    }

    // ---- Keys and constraints

    private int ColumnMy(TableDef t, string name, int number = 1054, string state = "42S22") => t.Find(name) is >= 0 and var i ? i : throw My(number, state, $"Unknown column '{name}' in table '{t.Name}'.");

    private string FreeIndex(TableDef t, string wanted)
    {
        var name = wanted;
        for (var n = 2; Array.Exists(t.Indexes, i => Same(i.Name, name)); n++) name = $"{wanted}_{n}";
        return name;
    }

    private TableDef WithMy(TableDef t, ConstraintSpec s)
    {
        switch (s)
        {
            case MyKeySpec k:
            {
                if (k.Primary && t.PrimaryKey != null) throw My(1068, "42000", "Multiple primary key defined.");
                if (k.Name != null && Array.Exists(t.Indexes, i => Same(i.Name, k.Name))) throw My(1061, "42000", $"Duplicate key name '{k.Name}'.");
                if (!k.Primary && Same(k.Name, "PRIMARY")) throw My(1280, "42000", "Incorrect index name 'PRIMARY'.");
                var (columns, options) = (new List<int>(), new List<string>());
                foreach (var part in k.Keys)
                {
                    options.Add(part.Options);
                    if (part.E.E is not ColumnExpr { Parts: [var name] })
                    {
                        if (k.Primary) throw My(3756, "HY000", "The primary key cannot be a functional index.");
                        NoSubquery(part.E.E);
                        columns.Add(HiddenFor(ref t, part.E.Sql));
                        continue;
                    }
                    var at = ColumnMy(t, name, 1072, "42000");
                    var type = t.Columns[at].Type;
                    var length = part.Options.StartsWith('(') ? int.Parse(part.Options[1..part.Options.IndexOf(')')]) : 0;
                    if (type.Code == SqlTypeCode.Json) throw My(3152, "42000", $"JSON column '{name}' supports indexing only via generated columns on a specified JSON path.");
                    if (type.Code is SqlTypeCode.Clob or SqlTypeCode.Blob && length == 0 && k.Method.Length == 0) throw My(1170, "42000", $"BLOB/TEXT column '{name}' used in key specification without a key length.");
                    if (length > 0 && !type.IsString && !type.IsBinary || length > 0 && type.Code is not (SqlTypeCode.Clob or SqlTypeCode.Blob) && type.Length < length) throw My(1089, "HY000", "Incorrect prefix key; the used key part isn't a string, or the used length is longer than the key part.");
                    // Only a unique index has to know where the beginning ends
                    columns.Add(length > 0 && k.Unique && type.Length != length ? HiddenFor(ref t, $"LEFT({MySqlText.Quoted(t.Columns[at].Name)}, {length})") : at);
                }
                if (columns.Distinct().Count() < columns.Count) throw My(1060, "42S21", "A column is named twice in the key.");
                if (k.Primary) t = t with { Columns = [.. t.Columns.Select((x, i) => columns.Contains(i) ? x with { Nullable = false } : x)] };
                var index = k.Primary ? "PRIMARY" : k.Name ?? FreeIndex(t, k.Keys[0].E.E is ColumnExpr first ? first.Name : "functional_index");
                return t with
                {
                    Indexes = [.. t.Indexes, new IndexDef(index, [.. columns], k.Unique) { Constraint = k.Unique, Primary = k.Primary, Method = k.Method.Length > 0 ? "fulltext" : "btree", Options = options.Exists(o => o.Length > 0) ? [.. options] : null }]
                };
            }
            case CheckSpec k:
            {
                NoSubquery(k.Condition.E);
                if (k.Name != null && Catalog.Tables.Append(t).Any(o => Same(o.Schema, t.Schema) && Array.Exists(o.Checks, x => Same(x.Name, k.Name)))) throw My(3822, "HY000", $"Duplicate check constraint name '{k.Name}'.");
                var n = 1;
                while (Array.Exists(t.Checks, x => Same(x.Name, $"{t.Name}_chk_{n}"))) n++;
                return t with { Checks = [.. t.Checks, new CheckDef(k.Name ?? $"{t.Name}_chk_{n}", k.Condition.Sql) { Disabled = k.Disabled }] };
            }
            default: throw Err.Internal(s.GetType().Name);
        }
    }

    // The column that holds the values of an expression
    private int HiddenFor(ref TableDef t, string sql)
    {
        var known = HiddenColumn(t, sql);
        if (known >= 0) return known;
        var at = 1;
        while (t.Find($"\u0001{at}") >= 0) at++;
        t = t with { Columns = [.. t.Columns, new ColumnDef($"\u0001{at}", TableRules.TypeOf(t, sql, _root)) { Generated = sql, Hidden = true }] };
        return t.Columns.Length - 1;
    }

    // Adds a foreign key, and the index that it needs
    private TableDef WithReference(TableDef t, ConstraintSpec s)
    {
        var f = (ForeignSpec)s;
        var columns = f.Columns.ConvertAll(n => ColumnMy(t, n, 1072, "42000")).ToArray();
        if (columns.Distinct().Count() < columns.Length) throw My(1060, "42S21", "A column is named twice in the key.");
        if (f.Name != null && Catalog.Tables.Any(o => Same(o.Schema, t.Schema) && Array.Exists(o.Foreign, x => Same(x.Name, f.Name)))) throw My(1826, "HY000", $"Duplicate foreign key constraint name '{f.Name}'.");
        if ((f.OnDelete == RefAction.SetNull || f.OnUpdate == RefAction.SetNull) && Array.Exists(columns, i => !t.Columns[i].Nullable)) throw My(1830, "HY000", $"Column '{f.Columns.First(n => !t.Columns[t.Find(n)].Nullable)}' cannot be NOT NULL: needed in a foreign key constraint SET NULL.");
        var n = 1;
        while (Array.Exists(t.Foreign, x => Same(x.Name, $"{t.Name}_ibfk_{n}"))) n++;
        var key = new ForeignDef(f.Name ?? $"{t.Name}_ibfk_{n}", columns, NoTable, [], f.OnDelete, f.OnUpdate);
        var schema = f.Target.Schema ?? t.Schema;
        if (Catalog.Find(schema, f.Target.Name) is TableDef target) key = Reference(t, key, target.Id == t.Id ? t : target, f.TargetColumns);
        else if (c.Session.SkipsReferences && temporary == null) key = key with { Disabled = true, Missing = new MissingTable(schema, f.Target.Name, [.. f.TargetColumns ?? []]) };
        else throw My(1824, "HY000", $"Failed to open the referenced table '{f.Target.Name}'.");
        var def = t with { Foreign = [.. t.Foreign, key] };
        if (!Array.Exists(t.Indexes, i => Leads(i, columns))) return Rebuild(t, def with { Indexes = [.. t.Indexes, new IndexDef(FreeIndex(t, f.Name ?? f.Columns[0]), columns, false)] });
        return Redefine(def);
    }

    private static bool Leads(IndexDef i, int[] columns) => i.Columns.Length >= columns.Length && i.Columns.Take(columns.Length).SequenceEqual(columns);

    private ForeignDef Reference(TableDef t, ForeignDef f, TableDef target, List<string>? names)
    {
        var targets = names is { Count: > 0 } ? names.ConvertAll(n => target.Find(n) is >= 0 and var i ? i : throw My(3734, "HY000", $"Failed to add the foreign key constraint. Missing column '{n}' in the referenced table '{target.Name}'.")).ToArray()
            : target.PrimaryKey?.Columns ?? throw My(1822, "HY000", $"Table {target.Name} has no primary key to refer to.");
        if (targets.Length != f.Columns.Length) throw My(1239, "42000", $"Incorrect foreign key definition for '{f.Name}': key reference and table reference don't match.");
        if (!Array.Exists(target.Indexes, i => i.IsKey && i.Columns.Length == targets.Length && i.Columns.All(targets.Contains)))
            throw My(6125, "HY000", $"Failed to add the foreign key constraint. Missing unique key for constraint '{f.Name}' in the referenced table '{target.Name}'.");
        for (var i = 0; i < targets.Length; i++)
        {
            var (a, b) = (t.Columns[f.Columns[i]].Type, target.Columns[targets[i]].Type);
            if (a.Kind != b.Kind || a.IsInteger && a.Code != b.Code || a.Variant != b.Variant && !(a.Code == SqlTypeCode.TinyInt)) throw My(3780, "HY000", $"Referencing column '{t.Columns[f.Columns[i]].Name}' and referenced column '{target.Columns[targets[i]].Name}' in foreign key constraint '{f.Name}' are incompatible.");
        }
        return f with { Target = target.Id, TargetColumns = targets, Disabled = false, Missing = null };
    }

    // Keys that were waiting for this table find it now
    private void Arrived(TableDef t)
    {
        if (temporary != null) return;
        foreach (var other in Catalog.Tables.Where(o => Array.Exists(o.Foreign, Waits)).ToList())
            Redefine(other with { Foreign = Array.ConvertAll(other.Foreign, f => Waits(f) ? Reference(other, f, other.Id == t.Id ? other : Catalog.Table(t.Id), [.. f.Missing!.Columns]) : f) });

        bool Waits(ForeignDef f) => f.Missing is { } m && Same(m.Schema, t.Schema) && Same(m.Name, t.Name);
    }

    // Keys to a table that goes away wait until it comes back
    private void Left(TableDef t)
    {
        foreach (var other in Catalog.Tables.Where(o => o.Id != t.Id && Array.Exists(o.Foreign, f => f.Target == t.Id)).ToList())
            Redefine(other with { Foreign = Array.ConvertAll(other.Foreign, f => f.Target != t.Id ? f : f with { Target = NoTable, TargetColumns = [], Disabled = true, Missing = new MissingTable(t.Schema, t.Name, [.. f.TargetColumns.Select(i => t.Columns[i].Name)]) }) });
    }

    // ---- ALTER TABLE

    private void AlterMy(AlterTableStatement s)
    {
        if (Find<ViewDef>(s.Name) != null) throw My(1347, "HY000", $"'{s.Name}' is not BASE TABLE.");
        var id = Table(s.Name).Id;
        // What goes away makes room for the rest
        foreach (var a in s.Actions.OrderBy(a => a is DropKey or DropColumn ? 0 : 1)) AlterMy(Catalog.Table(id), a);
        var t = Catalog.Table(id);
        CheckNumbered(t);
        foreach (var f in t.Foreign) if (!Array.Exists(t.Indexes, i => Leads(i, f.Columns))) throw Needed(f);
        foreach (var (_, f) in Catalog.ReferencesTo(id)) if (!Array.Exists(t.Indexes, i => i.IsKey && i.Columns.Length == f.TargetColumns.Length && i.Columns.All(f.TargetColumns.Contains))) throw Needed(f);

        static DnpDbException Needed(ForeignDef f) => My(1553, "HY000", $"Cannot drop an index needed in foreign key constraint '{f.Name}'.");
    }

    private void AlterMy(TableDef t, AlterAction action)
    {
        switch (action)
        {
            case AddColumn a:
            {
                if (t.Find(a.Column.Name) >= 0) throw My(1060, "42S21", $"Duplicate column name '{a.Column.Name}'.");
                var column = DefineMy(t, a.Column);
                if (column.Identity != null && t.IdentityColumn >= 0) throw NoKey();
                var at = t.Columns.Length;
                var def = t with { Columns = [.. t.Columns, column] };
                foreach (var k in a.Column.Constraints) if (k is not ForeignSpec) def = WithMy(def, k);
                Widen(t, Keyed(def), column.Identity == null ? null : new SequenceState(1), (probe, rc, row) => { if (column.Generated == null) row[at] = TableRules.Default(rc, probe, at); });
                CheckDefaultsMy(Catalog.Table(t.Id));
                foreach (var k in a.Column.Constraints) if (k is ForeignSpec) CheckForeign(WithReference(Catalog.Table(t.Id), k));
                Place(Catalog.Table(t.Id), a.Column.Name, a.Place);
                return;
            }
            case ReplaceColumn a: ReplaceMy(t, a); return;
            case DropColumn a: DropMy(t, a); return;
            case AddConstraint { Constraint: ForeignSpec f }:
                t = WithReference(t, f);
                if (!c.Session.SkipsReferences) CheckForeign(t);
                return;
            case AddConstraint { Constraint: MyKeySpec k }:
                var keyed = Keyed(WithMy(t, k));
                if (k.Primary) NoNulls(t, keyed);
                Widen(t, keyed, null, null);
                return;
            case AddConstraint a: CheckRows(Redefine(WithMy(t, a.Constraint))); return;
            case EnableConstraints { Names: [var name] } a when !Array.Exists(t.Checks, k => Same(k.Name, name)): throw My(3821, "HY000", $"Check constraint '{name}' is not found in the table.");
            case DropKey a: DropMy(t, a); return;
            case AlterColumn { Change: ColumnChange.SetDefault or ColumnChange.DropDefault } a:
            {
                var at = ColumnMy(t, a.Name);
                var x = t.Columns[at];
                if (a.Default != null) NoSubquery(a.Default.E);
                if (a.Default?.E is LiteralExpr { Value.IsNull: true } && !x.Nullable) throw NoDefault(x.Name);
                CheckDefaultsMy(Redefine(t with { Columns = [.. t.Columns.Select((o, i) => i == at ? o with { Default = a.Default?.Sql } : o)] }));
                return;
            }
            case RenameColumn a: ColumnMy(t, a.From); Rename(t, a); return;
            case RenameConstraint a:
                if (!Array.Exists(t.Indexes, i => Same(i.Name, a.From))) throw My(1176, "42000", $"Key '{a.From}' doesn't exist in table '{t.Name}'.");
                if (!Same(a.From, a.To) && Array.Exists(t.Indexes, i => Same(i.Name, a.To))) throw My(1061, "42000", $"Duplicate key name '{a.To}'.");
                Redefine(t with { Indexes = Array.ConvertAll(t.Indexes, i => Same(i.Name, a.From) ? i with { Name = a.To } : i) });
                return;
            case RenameTable a:
            {
                var schema = temporary != null ? t.Schema : SchemaOf(a.To);
                if (schema != t.Schema && t.Triggers.Length > 0) throw My(1435, "HY000", "Trigger in wrong schema.");
                if (Catalog.Find(schema, a.To.Name) is { } other && !(other is TableDef { } o && o.Id == t.Id)) throw My(1050, "42S01", $"Table '{a.To.Name}' already exists.");
                // Names that MySQL gave go with the table
                string Follow(string name, string part) => name.StartsWith(t.Name + part, StringComparison.OrdinalIgnoreCase) ? a.To.Name + name[t.Name.Length..] : name;
                Replace(t, t with { Schema = schema, Name = a.To.Name, Foreign = Array.ConvertAll(t.Foreign, f => f with { Name = Follow(f.Name, "_ibfk_") }), Checks = Array.ConvertAll(t.Checks, k => k with { Name = Follow(k.Name, "_chk_") }) });
                Arrived(Catalog.Table(t.Id));
                return;
            }
            case ChangeOptions a:
            {
                var def = t with { Comment = a.Options.Comment ?? t.Comment, Collation = a.Options.Collation ?? t.Collation };
                if (a.Converts) def = def with { Columns = Array.ConvertAll(t.Columns, x => x.Type.IsString ? x with { Type = x.Type with { Variant = def.Collation } } : x) };
                SequenceState? identity = null;
                if (a.Options.AutoIncrement is { } next && t.IdentityColumn is >= 0 and var i)
                {
                    identity = new SequenceState(1);
                    Pass(identity, t, i);
                    if (next > identity.Next) identity.Restart(next);
                }
                Widen(t, def, identity, null);
                return;
            }
            default: Alter(t, action); return;
        }
    }

    private void Pass(SequenceState identity, TableDef t, int column)
    {
        var cursor = _root.Table(t.Id).Rows.First();
        while (cursor.Next()) if (!cursor.Value[column].IsNull) identity.Pass(SequenceState.Whole(cursor.Value[column]), 1);
    }

    /// <summary>Writes every row anew for a definition that may have more columns.</summary>
    private void Widen(TableDef t, TableDef def, SequenceState? identity, Action<TableData, Ctx, SqlValue[]>? fill)
    {
        var rules = def.Rules(_root);
        var at = At(_root);
        at.Fit = Fit.Nearest;
        var rc = rules.Begin(at);
        var more = def.Columns.Length - t.Columns.Length;
        var probe = new TableData(def, new object(), identity ?? _root.Table(t.Id).Identity);
        Rebuild(t, def, row =>
        {
            SqlValue[] wide = [.. row[..^1], .. new SqlValue[more], row[^1]];
            fill?.Invoke(probe, rc, wide);
            rules.Finish(rc, def, wide);
            return wide;
        }, identity);
    }

    private void NoNulls(TableDef old, TableDef def)
    {
        try { CheckNulls(old, def); }
        catch (DnpDbException ex) { throw ex.Restated("22004", 1138); }
    }

    private void ReplaceMy(TableDef t, ReplaceColumn a)
    {
        var at = ColumnMy(t, a.Old);
        if (!Same(a.Old, a.Column.Name))
        {
            if (t.Find(a.Column.Name) >= 0) throw My(1060, "42S21", $"Duplicate column name '{a.Column.Name}'.");
            Rename(t, new RenameColumn(a.Old, a.Column.Name));
            t = Catalog.Table(t.Id);
        }
        var old = t.Columns[at];
        var column = DefineMy(t, a.Column);
        if (t.PrimaryKey?.Columns.Contains(at) == true) column = column with { Nullable = false };
        if (column.Identity != null && t.IdentityColumn >= 0 && t.IdentityColumn != at) throw NoKey();
        foreach (var f in t.Foreign.Where(f => f.Columns.Contains(at)))
        {
            if (column.Type.Kind != old.Type.Kind || column.Type.IsInteger && column.Type.Code != old.Type.Code || column.Type.Variant != old.Type.Variant) throw My(1832, "HY000", $"Cannot change column '{a.Old}': used in a foreign key constraint '{f.Name}'.");
            if (!column.Nullable && (f.OnDelete == RefAction.SetNull || f.OnUpdate == RefAction.SetNull)) throw My(1830, "HY000", $"Column '{a.Old}' cannot be NOT NULL: needed in a foreign key constraint '{f.Name}' SET NULL.");
        }
        foreach (var (other, f) in Catalog.ReferencesTo(t.Id))
            if (f.TargetColumns.Contains(at) && (column.Type.Kind != old.Type.Kind || column.Type.IsInteger && column.Type.Code != old.Type.Code || column.Type.Variant != old.Type.Variant)) throw My(1833, "HY000", $"Cannot change column '{a.Old}': used in a foreign key constraint '{f.Name}' of table '{other.Name}'.");
        var def = t with { Columns = [.. t.Columns.Select((x, i) => i == at ? column : x)] };
        foreach (var k in a.Column.Constraints) if (k is not ForeignSpec) def = WithMy(def, k);
        def = Keyed(def);
        NoNulls(t, def);
        var identity = column.Identity == null ? null : old.Identity != null ? _root.Table(t.Id).Identity : new SequenceState(1);
        if (column.Identity != null && old.Identity == null) Pass(identity!, t, at);
        // The new value is the old one, as if it were stored again
        var b = new Binder(_root, c.Session.SearchPath, [], false);
        var slot = b.NewSlot();
        var value = old.Generated != null && column.Generated == null || column.Generated == null ? b.Assigned(b.Bind(new BoundExpr(b.LocalMy(new XCol(slot, at, old.Type, old.Name))), new Scope(null, null)), column.Type) : null;
        var run = At(_root);
        run.Rows = new SqlValue[]?[b.Slots];
        run.Cache = new object?[b.Caches];
        run.Fit = StrictFit;
        Widen(t, def, identity, (_, _, row) =>
        {
            if (value == null) return;
            run.Rows[slot] = row;
            row[at] = value.Eval(run);
        });
        CheckDefaultsMy(Catalog.Table(t.Id));
        foreach (var k in a.Column.Constraints) if (k is ForeignSpec) CheckForeign(WithReference(Catalog.Table(t.Id), k));
        Place(Catalog.Table(t.Id), column.Name, a.Place);
    }

    // Puts a column behind another one, or first
    private void Place(TableDef t, string name, string? behind)
    {
        if (behind == null) return;
        var from = t.Find(name);
        var order = Enumerable.Range(0, t.Columns.Length).Where(i => i != from).ToList();
        order.Insert(behind.Length == 0 ? 0 : order.IndexOf(ColumnMy(t, behind)) + 1, from);
        int[] Moved(int[] columns) => Array.ConvertAll(columns, i => order.IndexOf(i));
        Rebuild(t, Keyed(t with
        {
            Columns = [.. order.Select(i => t.Columns[i])], Indexes = Array.ConvertAll(t.Indexes, i => i with { Columns = Moved(i.Columns) }),
            Foreign = Array.ConvertAll(t.Foreign, f => f with { Columns = Moved(f.Columns), TargetColumns = f.Target == t.Id ? Moved(f.TargetColumns) : f.TargetColumns })
        }), row => [.. order.Select(i => row[i]), row[^1]]);
        foreach (var other in Catalog.Tables.Where(o => o.Id != t.Id && o.Foreign.Any(f => f.Target == t.Id)).ToList())
            Redefine(other with { Foreign = Array.ConvertAll(other.Foreign, f => f.Target == t.Id ? f with { TargetColumns = Moved(f.TargetColumns) } : f) });
    }

    // ---- Programs

    private ProgramDef Defined(CreateProgramStatement s, string schema) => new(schema, s.Program.Name.Name, s.Program.Kind, s.Sql, c.Session.SettingMy("sql_mode").AsString)
    {
        Comment = s.Program.Comment, Access = s.Program.Access, AsInvoker = s.Program.AsInvoker
    };

    private ProgramDef? ProgramOf(ObjectName n, char kind, bool ifExists) =>
        Catalog.Program(n.Schema ?? c.Session.Schema, n.Name, kind) ?? (ifExists ? null : throw ProgramRun.Missing(Catalog, c.Session.Schema, n, kind));

    private void CreateProgram(CreateProgramStatement s)
    {
        var (schema, p) = (SchemaOf(s.Program.Name), s.Program);
        if (Catalog.Program(schema, p.Name.Name, p.Kind) != null) { if (s.IfNotExists) return; throw My(1304, "42000", $"{p.KindName} {p.Name.Name} already exists."); }
        _root = _root.WithCatalog(Catalog.With(schema, ProgramDef.Key(p.Kind, p.Name.Name), Defined(s, schema)));
    }

    private void AlterProgram(AlterProgramStatement s)
    {
        var p = ProgramOf(s.Name, s.Kind, false)!;
        p = p with { Comment = s.Comment ?? p.Comment, Access = s.Access ?? p.Access, AsInvoker = s.AsInvoker ?? p.AsInvoker };
        _root = _root.WithCatalog(Catalog.With(p.Schema, ProgramDef.Key(p.Kind, p.Name), p));
    }

    private (TableDef Table, int At)? TriggerOf(string schema, string name)
    {
        foreach (var t in Catalog.Tables) if (t.Schema == schema && Array.FindIndex(t.Triggers, g => Same(g.Name, name)) is >= 0 and var at) return (t, at);
        return null;
    }

    private void CreateTrigger(CreateProgramStatement s)
    {
        var p = s.Program;
        var target = p.Table! with { Schema = p.Table!.Schema ?? p.Name.Schema };
        if (Find<ViewDef>(target) != null) throw My(1347, "HY000", $"'{target}' is not BASE TABLE.");
        if (Find<TableDef>(target) == null && c.Root.Temporary?.Catalog.Find(Catalog.Dialect.DefaultSchema, target.Name) != null) throw My(1361, "HY000", $"Trigger's '{target.Name}' is a view, temporary table or system table.");
        var t = Table(target);
        if (p.Name.Schema != null && !Catalog.SameSchema(p.Name.Schema, t.Schema)) throw My(1435, "HY000", "Trigger in wrong schema.");
        if (TriggerOf(t.Schema, p.Name.Name) != null) { if (s.IfNotExists) return; throw My(1359, "HY000", "Trigger already exists."); }
        foreach (var r in p.Row) if (t.Find(r.Column) is var i && (i < 0 || t.Columns[i].Hidden)) throw ProgramRun.Unknown(r);
        var all = t.Triggers.ToList();
        var at = all.Count;
        if (p.Place is { } place)
        {
            at = all.FindIndex(g => Same(g.Name, place.Name) && g.Time == p.Time && g.Events == p.Event);
            if (at < 0) throw My(3011, "HY000", $"Referenced trigger '{place.Name}' for the given action time and event type does not exist.");
            if (!place.Before) at++;
        }
        all.Insert(at, Defined(s, t.Schema).AsTrigger());
        Redefine(t with { Triggers = [.. all] });
    }

    private void DropTriggerMy(DropStatement s)
    {
        if (TriggerOf(Catalog.Schema(s.Name.Schema ?? c.Session.Schema) ?? "", s.Name.Name) is not var (t, at)) { if (s.IfExists) return; throw My(1360, "HY000", "Trigger does not exist."); }
        Redefine(t with { Triggers = [.. t.Triggers.Where((_, i) => i != at)] });
    }

    // ---- DROP

    private void DropMy(TableDef t, DropColumn a)
    {
        var at = t.Find(a.Name);
        if (at < 0 || t.Columns[at].Hidden) throw My(1091, "42000", $"Can't DROP '{a.Name}'; check that column/key exists.");
        if (t.Shown.Count() == 1) throw My(1090, "42000", "You can't delete all columns with ALTER TABLE; use DROP TABLE instead.");
        if (Array.Find(t.Foreign, f => f.Columns.Contains(at)) is { } key) throw My(1828, "HY000", $"Cannot drop column '{a.Name}': needed in a foreign key constraint '{key.Name}'.");
        if (Catalog.ReferencesTo(t.Id).Find(r => r.Key.TargetColumns.Contains(at)) is { Key: { } used } by) throw My(1829, "HY000", $"Cannot drop column '{a.Name}': needed in a foreign key constraint '{used.Name}' of table '{by.Table.Name}'.");
        if (Array.Find(t.Checks, k => Uses(k.Sql, a.Name) && t.Shown.Any(x => !Same(x.Name, a.Name) && Uses(k.Sql, x.Name))) is { } check) throw My(3959, "HY000", $"Check constraint '{check.Name}' uses column '{a.Name}', hence column cannot be dropped or renamed.");
        if (t.Shown.FirstOrDefault(x => x.Generated != null && !Same(x.Name, a.Name) && Uses(x.Generated, a.Name)) is { } made) throw My(3108, "HY000", $"Column '{a.Name}' has a generated column dependency ({made.Name}).");
        // It leaves the indexes that it shares with others
        bool Gone(int i) => i == at || t.Columns[i].Hidden && Uses(t.Columns[i].Generated!, a.Name);
        t = WithIndexes(t, [.. t.Indexes.Where(i => !i.Columns.All(Gone)).Select(i => i with { Columns = Array.FindAll(i.Columns, n => !Gone(n)), Options = i.Options == null ? null : [.. i.Options.Where((_, n) => !Gone(i.Columns[n]))] })]);
        Drop(t, a);
    }

    // Other indexes, without the columns that only the old ones needed
    private TableDef WithIndexes(TableDef t, IndexDef[] indexes)
    {
        t = Rebuild(t, Keyed(t with { Indexes = indexes }));
        while (Array.Find(t.Columns, x => x.Hidden && !Array.Exists(t.Indexes, i => i.Columns.Contains(t.Find(x.Name)))) is { } spare)
        {
            Drop(t, new DropColumn(spare.Name, false, false));
            t = Catalog.Table(t.Id);
        }
        return t;
    }

    private void DropMy(TableDef t, DropKey a)
    {
        var kind = a.Kind != "CONSTRAINT" ? a.Kind : Array.Exists(t.Foreign, f => Same(f.Name, a.Name)) ? "FOREIGN" : Array.Exists(t.Checks, k => Same(k.Name, a.Name)) ? "CHECK"
            : Array.Exists(t.Indexes, i => i.Constraint && Same(i.Name, a.Name)) ? "INDEX" : throw My(3940, "HY000", $"Constraint '{a.Name}' does not exist.");
        switch (kind)
        {
            case "FOREIGN":
                if (!Array.Exists(t.Foreign, f => Same(f.Name, a.Name))) throw Missing();
                Redefine(t with { Foreign = Array.FindAll(t.Foreign, f => !Same(f.Name, a.Name)) });
                return;
            case "CHECK":
                if (!Array.Exists(t.Checks, k => Same(k.Name, a.Name))) throw My(3821, "HY000", $"Check constraint '{a.Name}' is not found in the table.");
                Redefine(t with { Checks = Array.FindAll(t.Checks, k => !Same(k.Name, a.Name)) });
                return;
            default:
                if (!Array.Exists(t.Indexes, i => Same(i.Name, a.Name))) throw Missing();
                WithIndexes(t, Array.FindAll(t.Indexes, i => !Same(i.Name, a.Name)));
                return;
        }

        DnpDbException Missing() => My(1091, "42000", $"Can't DROP '{a.Name}'; check that column/key exists.");
    }

    private void DropDatabase(DropStatement s)
    {
        if (Catalog.Schema(s.Name.Name) is not { } name) { if (s.IfExists) return; throw My(1008, "HY000", $"Can't drop database '{s.Name.Name}'; database doesn't exist."); }
        var tables = Catalog.Tables.Where(t => t.Schema == name).ToList();
        if (!c.Session.SkipsReferences && Catalog.Tables.SelectMany(t => t.Foreign.Select(f => (t, f))).FirstOrDefault(r => r.t.Schema != name && tables.Exists(t => t.Id == r.f.Target)) is { t: not null } used)
            throw My(3730, "HY000", $"Cannot drop a table referenced by a foreign key constraint '{used.f.Name}' on table '{used.t.Name}'.");
        foreach (var t in tables)
        {
            Left(t);
            _root = _root.WithTable(Catalog.Without(t.Schema, t.Name), t, _ => null);
        }
        foreach (var (key, _) in Catalog.Keys(name)) _root = _root.WithCatalog(Catalog.Without(name, key));
        if (name != Catalog.Dialect.DefaultSchema) _root = _root.WithCatalog(Catalog.WithoutSchema(name));
    }

    private void DropMy(DropStatement s)
    {
        List<ObjectName> names = [s.Name, .. s.Also ?? []];
        var view = s.Kind == "VIEW";
        if (view && names.Find(n => Find<TableDef>(n) != null) is { } table) throw My(1347, "HY000", $"'{table}' is not VIEW.");
        var missing = names.FindAll(n => (view ? Find<ViewDef>(n) == null : s.OnlyTemporary && temporary == null || Find<TableDef>(n) == null) && (view || temporary != null || !IsTemporaryMy(new DropStatement("TABLE", n, false, false))));
        if (missing.Count > 0 && !s.IfExists) throw My(1051, "42S02", $"Unknown table '{string.Join(", ", missing)}'.");
        var gone = names.Except(missing).Select(n => view ? 0 : Find<TableDef>(n)?.Id ?? 0).ToHashSet();
        foreach (var n in names.Except(missing))
        {
            if (view) { var v = Find<ViewDef>(n)!; _root = _root.WithCatalog(Catalog.Without(v.Schema, v.Name)); continue; }
            if (temporary == null && names.Count > 1 && IsTemporaryMy(new DropStatement("TABLE", n, false, false))) { RunTemporary(new DropStatement("TABLE", n, false, false)); continue; }
            var t = Find<TableDef>(n)!;
            if (Catalog.ReferencesTo(t.Id).Find(r => !gone.Contains(r.Table.Id)) is { Key: { } used } by && !c.Session.SkipsReferences) throw My(3730, "HY000", $"Cannot drop table '{t.Name}' referenced by a foreign key constraint '{used.Name}' on table '{by.Table.Name}'.");
            Left(t);
            _root = _root.WithTable(Catalog.Without(t.Schema, t.Name), t, _ => null);
        }
    }

    private void TruncateMy(TruncateStatement s)
    {
        var t = Table(s.Table);
        if (!c.Session.SkipsReferences && Catalog.ReferencesTo(t.Id).Find(r => r.Table.Id != t.Id) is { Key: { } used }) throw My(1701, "42000", $"Cannot truncate a table referenced in a foreign key constraint ({used.Name}).");
        Put(t, token => new TableData(t, token, t.IdentityColumn >= 0 ? new SequenceState(1) : null));
    }
}
