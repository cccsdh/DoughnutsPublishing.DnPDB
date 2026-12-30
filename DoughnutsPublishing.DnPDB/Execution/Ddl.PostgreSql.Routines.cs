namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Functions, procedures and triggers of PostgreSQL, and its temporary tables.</summary>
internal sealed partial class Ddl
{
    // ---- Temporary tables, which are a small database of their own

    /// <summary>Whether a statement is about a temporary table of the session.</summary>
    private bool IsTemporary(Statement s)
    {
        if (s is CreateTableStatement { OwnSession: true }) return true;
        if (c.Root.Temporary is not { } own) return false;
        return s switch
        {
            CreateIndexStatement x => Has(x.Table), AlterTableStatement x => Has(x.Name), TruncateStatement x => Has(x.Table), CreateTriggerStatement x => Has(x.Table),
            RenameStatement { Kind: "TABLE" or "INDEX" or "SEQUENCE" } x => Has(x.Name), DropStatement { Kind: "TABLE" or "INDEX" or "SEQUENCE" } x => Has(x.Name), DropStatement { Kind: "TRIGGER", On: { } on } => Has(on),
            AlterSequenceStatement x => Has(x.Name), _ => false
        };

        bool Has(ObjectName n) => n.Schema is null or "pg_temp" && PostgreSqlCatalog.Of(own.Catalog).Relation("public", n.Name) != null;
    }

    private int RunTemporary(Statement s)
    {
        // Names that are not temporary can stand next to those that are
        if (s is DropStatement { Also: { Count: > 0 } also } drop)
        {
            foreach (var n in (List<ObjectName>)[drop.Name, .. also]) Run(drop with { Name = n, Also = null });
            return 0;
        }
        if (s is TruncateStatement { Also: { Count: > 0 } more } empty)
        {
            foreach (var n in (List<ObjectName>)[empty.Table, .. more]) Run(empty with { Table = n, Also = null });
            return 0;
        }
        var at = new Ctx { Root = _root, Session = c.Session, Params = c.Params, Types = c.Types, Rows = [], Cache = [], Now = c.Now, Cancel = c.Cancel, Deadline = c.Deadline };
        var (own, rows) = new Ddl(at, (_root.Temporary ?? Root.Empty(Catalog.Dialect)).Inside(_root.With(null))).Run(s);
        if (s is CreateTableStatement t && t.OnCommit != "PRESERVE" && own.Catalog.Find("public", t.Name.Name) is TableDef def)
        {
            var data = own.Table(def.Id);
            var next = def with { OnCommit = t.OnCommit };
            own = own.WithTable(own.Catalog.With("public", def.Name, next), next, token => data.Redefine(next, token, data.Identity));
        }
        _root = _root.With(own.Inside(null));
        return rows;
    }

    /// <summary>The temporary tables without one of them.</summary>
    public static Root Without(Root temporary, TableDef t)
    {
        var catalog = temporary.Catalog.Without(t.Schema, t.Name);
        foreach (var q in temporary.Catalog.Sequences.Where(q => q.Owner is { } o && o.Table == t.Id)) catalog = catalog.Without(q.Schema, q.Name);
        return temporary.WithTable(catalog, t, _ => null);
    }

    // ---- Functions

    private void CreateRoutine(CreateRoutineStatement s)
    {
        var schema = SchemaOf(s.Name);
        CheckHead(s);
        var def = WithTypes(new RoutineDef(schema, s.Name.Name, s.Sql) { Path = string.Concat(c.Session.Path.Select(p => p + "\0")) });
        var made = def.In(_root);
        // Its body has to be understood, whatever it names
        _ = def.Body;
        var others = Catalog.Routines(schema, s.Name.Name);
        var old = Array.Find(others, r => r.In(_root).Takes(made.InputTypes));
        if (old != null)
        {
            if (!s.Replace) throw Err.Make("42723", $"There is a function {made} already.");
            if (old.Head.IsProcedure != s.IsProcedure) throw Err.Make("42809", $"{old.Name} is {(old.Head.IsProcedure ? "a procedure" : "a function")}.");
            var before = old.In(_root);
            if (Shape(before) != Shape(made)) throw Err.Make("42P13", $"CREATE OR REPLACE cannot change what {made} returns. Drop it first.");
            for (var i = 0; i < before.Inputs.Length; i++)
            {
                if (before.Inputs[i].Name is { } name && name != made.Inputs[i].Name) throw Err.Make("42P13", $"CREATE OR REPLACE cannot rename the parameter {name}. Drop the function first.");
                if (before.Inputs[i].Default != null && made.Inputs[i].Default == null) throw Err.Make("42P13", "CREATE OR REPLACE cannot take a default away. Drop the function first.");
            }
        }
        else if (Array.Exists(others, r => r.Head.IsProcedure != s.IsProcedure && r.In(_root).Takes(made.InputTypes))) throw Err.Make("42723", $"There is a function {made} already.");
        _root = _root.WithCatalog(Catalog.With(schema, Catalog.RoutineName(s.Name.Name), new RoutineSet(schema, s.Name.Name, old != null ? Array.ConvertAll(others, r => r == old ? def : r) : [.. others, def])));
        if (c.Session.Setting("check_function_bodies") != "off") CheckBody(def.In(_root));

        static string Shape(Routine r) => $"{r.Head.IsSet} {r.IsVoid} {r.IsRecord} {r.Head.IsTrigger} {string.Join(',', (r.Outputs.Length > 0 ? r.Outgoing(SqlType.Null) : [r.Result(SqlType.Null)]).Select(Routine.NameOf))} {string.Join(',', r.Outputs.Select(o => o.Name))}";
    }

    // The head keeps the type that table.column%TYPE is now, and does not need the table any more
    private RoutineDef WithTypes(RoutineDef def)
    {
        var sql = def.Sql;
        var b = new Binder(_root, def.Path, [], false);
        foreach (var w in def.Head.Parameters.Select(p => p.Type).Append(def.Head.Returns ?? SqlType.Null).Select(t => (t.Element ?? t).Wanted).OfType<WantedType>().Where(w => w.End >= 0 && !w.IsRow).DistinctBy(w => w.Pos).OrderByDescending(w => w.Pos))
        {
            var type = b.Known(SqlType.Null with { Wanted = w });
            var text = type.Domain is { } d ? string.Join('.', d.Split('.', 2).Select(PostgreSqlText.Quoted)) : type.Enum is { } e ? $"{PostgreSqlText.Quoted(e.Schema)}.{PostgreSqlText.Quoted(e.Name)}" : PostgreSqlText.NameOf(type);
            sql = sql[..w.Pos] + text + sql[w.End..];
        }
        return ReferenceEquals(sql, def.Sql) ? def : new RoutineDef(def.Schema, def.Name, sql) { Path = def.Path };
    }

    private static void CheckHead(CreateRoutineStatement s)
    {
        var seen = new HashSet<string>();
        var optional = false;
        foreach (var p in s.Parameters)
        {
            if (p.Name != null && !seen.Add(p.Name)) throw Err.Make("42P13", $"The parameter {p.Name} is there twice.");
            if (!p.IsInput) { if (p.Default != null) throw Err.Make("42P13", "Only parameters that go in can have a default."); continue; }
            if (p.Default != null) { NoSubquery(p.Default.E); optional = true; }
            else if (optional && p.Mode != ParameterMode.Variadic) throw Err.Make("42P13", "All parameters behind one with a default need a default too.");
        }
        var variadic = s.Parameters.FindIndex(p => p.Mode == ParameterMode.Variadic);
        if (variadic >= 0 && s.Parameters.Skip(variadic + 1).Any(p => p.IsInput)) throw Err.Make("42P13", "VARIADIC has to be the last parameter.");
        if (!s.IsProcedure && s.Returns == null && !s.Parameters.Exists(p => !p.IsInput || p.Mode == ParameterMode.InOut)) throw Err.Make("42P13", $"The function {s.Name} does not say what it returns.");
        if (s.IsTrigger && s.Language == "sql") throw Err.Make("42P13", "A function in SQL cannot return trigger.");
        if (s.IsTrigger && s.Parameters.Count > 0) throw Err.Make("42P13", "The function of a trigger has no parameters. Its arguments are in TG_ARGV.");
    }

    // A function in SQL is looked at when it is created; one in PL/pgSQL only has to have types that exist
    private void CheckBody(Routine r)
    {
        var types = r.Variables(SqlType.Null, c.Session.SearchPath);
        if (r.Head.Language != "sql" || Array.Exists(types, t => (t.Element ?? t).IsNull)) return;
        Col[]? cols = null;
        foreach (var s in r.Body.Statements)
        {
            cols = null;
            if (s is QueryStatement or ChangeStatement) cols = Plan.Make(s, _root, c.Session.SearchPath, types, false) is { Query: not null } p ? p.Cols : null;
        }
        if (r.IsVoid || r.Head.IsProcedure && r.Outputs.Length == 0) return;
        if (cols == null) throw Err.Make("42P13", $"The last statement of {r.Name} has to give what it returns.");
        var result = r.Result(SqlType.Null);
        if (r.IsRecord || cols is [{ Type.Variant: Variant.Row }]) return;
        var wanted = result.Variant == Variant.Row ? Array.ConvertAll(result.Fields!, f => f.Type) : [result];
        if (cols.Length != wanted.Length) throw Err.Make("42P13", $"The last statement of {r.Name} gives {cols.Length} column(s) instead of {wanted.Length}.");
        for (var i = 0; i < cols.Length; i++)
            if (PostgreSqlText.Conversion(cols[i].Type, wanted[i]) > 1) throw Err.Make("42P13", $"The last statement of {r.Name} gives {PostgreSqlText.NameOf(cols[i].Type)} instead of {PostgreSqlText.NameOf(wanted[i])}.");
    }

    private static bool IsKind(string kind, RoutineDef r) => kind == "ROUTINE" || kind == "PROCEDURE" == r.Head.IsProcedure;

    // The one function that a name, and types if it has them, stand for
    private RoutineDef? FindRoutine(string kind, ObjectName name, List<SqlType>? types)
    {
        if (name.Schema != null && Catalog.Schema(name.Schema) == null) throw Err.Make("3F000", $"There is no schema {name.Schema}.");
        var b = new Binder(_root, c.Session.SearchPath, [], false);
        var wanted = types?.ConvertAll(t => Routine.Resolved(b, t));
        foreach (var schema in name.Schema != null ? [name.Schema] : c.Session.Path)
        {
            var found = Array.FindAll(Catalog.Routines(schema, name.Name), r => IsKind(kind, r) && (wanted == null || r.In(_root).Takes(wanted)));
            if (found.Length > 1) throw Err.Make("42725", $"There are several functions {name}. Give the types of its parameters.");
            if (found.Length == 1) return found[0];
        }
        return null;
    }

    private DnpDbException NoRoutine(string kind, ObjectName name) => Err.Make("42883", $"There is no {kind.ToLowerInvariant()} {name} with these parameters.");

    private void PutRoutine(RoutineDef old, RoutineDef? now)
    {
        var left = Array.FindAll(Catalog.Routines(old.Schema, old.Name), r => !ReferenceEquals(r, old));
        var catalog = left.Length > 0 ? Catalog.With(old.Schema, Catalog.RoutineName(old.Name), new RoutineSet(old.Schema, old.Name, left)) : Catalog.Without(old.Schema, Catalog.RoutineName(old.Name));
        if (now != null) catalog = catalog.With(now.Schema, Catalog.RoutineName(now.Name), new RoutineSet(now.Schema, now.Name, [.. catalog.Routines(now.Schema, now.Name), now]));
        _root = _root.WithCatalog(catalog);
    }

    private void DropRoutine(DropStatement s)
    {
        if (s.Kind == "TRIGGER") { DropTrigger(s); return; }
        foreach (var name in (List<ObjectName>)[s.Name, .. s.Also ?? []])
        {
            if (FindRoutine(s.Kind, name, s.Types) is not { } r)
            {
                if (!s.IfExists) throw NoRoutine(s.Kind, name);
                continue;
            }
            // Triggers know it by its name
            if (r.Head.IsTrigger)
            {
                foreach (var (schema, table, triggers) in WithTriggers().ToList())
                {
                    if (Array.Find(triggers, g => g.Schema == r.Schema && g.Function == r.Name) is not { } used) continue;
                    if (!s.Cascade) throw Err.Make("2BP01", $"Trigger {used.Name} of {table} uses the function {r.Name}.");
                    PutTriggers(schema, table, Array.FindAll(triggers, g => !(g.Schema == r.Schema && g.Function == r.Name)));
                }
            }
            PutRoutine(r, null);
            CheckUsers(r.Name, s.Cascade);
            CheckViews(s.Cascade);
        }
    }

    // Defaults, checks and generated columns are kept as text, so whether they still work shows when they are bound
    private void CheckUsers(string function, bool cascade)
    {
        foreach (var t in _root.Temporary?.Catalog.Tables ?? [])
            if (t.Columns.Any(x => x.Default != null && Broken(x.Default, null) || x.Generated != null && Broken(x.Generated, t)) || t.Checks.Any(k => Broken(k.Sql, t)))
                throw cascade ? Err.Unsupported($"DROP with CASCADE while the temporary table {t.Name} uses the function") : Err.Make("2BP01", $"The temporary table {t.Name} uses the function {function}.");
        foreach (var t in Catalog.Tables.ToList())
        {
            var defaults = t.Columns.Where(x => x.Default != null && Broken(x.Default, null)).Select(x => x.Name).ToList();
            var checks = t.Checks.Where(k => Broken(k.Sql, t)).Select(k => k.Name).ToList();
            var columns = t.Columns.Where(x => x.Generated != null && Broken(x.Generated, t)).Select(x => x.Name).ToList();
            var indexes = t.Indexes.Where(i => i.Filter != null && Broken(i.Filter, t)).Select(i => i.Name).ToList();
            if (defaults.Count + checks.Count + columns.Count + indexes.Count == 0) continue;
            if (!cascade)
            {
                var what = checks.Count > 0 ? $"The check {checks[0]}" : defaults.Count > 0 ? $"The default of column {defaults[0]}" : columns.Count > 0 && !t.Columns[t.Find(columns[0])].Hidden ? $"The column {columns[0]}" : "An index";
                throw Err.Make("2BP01", $"{what} of table {t.Name} uses the function {function}.");
            }
            // First nothing calls it any more, since every step looks at the whole table
            Rebuild(t, t with
            {
                Columns = Array.ConvertAll(t.Columns, x => defaults.Contains(x.Name) ? x with { Default = null } : columns.Contains(x.Name) ? x with { Generated = "NULL" } : x),
                Checks = Array.FindAll(t.Checks, k => !checks.Contains(k.Name)), Indexes = Array.FindAll(t.Indexes, i => !indexes.Contains(i.Name))
            });
            foreach (var x in columns) AlterPg(Catalog.Table(t.Id), new DropColumn(x, true, true));
        }

        bool Broken(string sql, TableDef? t)
        {
            if (!Uses(sql, function)) return false;
            try
            {
                var b = new Binder(_root, t?.Schema ?? c.Session.SearchPath, [], false);
                b.Bind(Parser.ParseExpression(sql, Catalog.Dialect), new Scope(null, null) { Sources = t == null ? [] : [new Source(t.Name, null, b.NewSlot(), Array.ConvertAll(t.Columns, x => new Col(x.Name, x.Type)))], Place = "a definition" });
                return false;
            }
            catch (DnpDbException ex) when (ex.SqlState is "42883" or "42725" or "3F000") { return true; }
        }
    }

    /// <summary>Functions need the types that their heads name.</summary>
    private void CheckRoutines(bool cascade)
    {
        if (!Catalog.HasRoutines) return;
        foreach (var r in Catalog.AllRoutines.ToList())
        {
            try { _ = new Routine(r, _root); }
            catch (DnpDbException ex)
            {
                if (!cascade) throw Err.Make("2BP01", $"The function {r.Name} depends on this: {ex.Message}");
                PutRoutine(r, null);
            }
        }
    }

    private void MoveRoutine(string kind, ObjectName name, List<SqlType>? types, string schema, string? to)
    {
        var r = FindRoutine(kind, name, types) ?? throw NoRoutine(kind, name);
        var now = Moved(r, schema, to ?? r.Name);
        if (Array.Exists(Catalog.Routines(now.Schema, now.Name), o => o.In(_root).Takes(r.In(_root).InputTypes))) throw Err.Make("42723", $"There is a function {now.Name} with these parameters already.");
        PutRoutine(r, now);
        if (r.Head.IsTrigger)
            foreach (var (s, table, triggers) in WithTriggers().ToList())
                if (Array.Exists(triggers, Uses)) PutTriggers(s, table, Array.ConvertAll(triggers, g => Uses(g) ? g with { Schema = now.Schema, Function = now.Name } : g));
        CheckUsers(r.Name, false);
        CheckViews(false);

        bool Uses(TriggerDef g) => g.Schema == r.Schema && g.Function == r.Name;
    }

    // Of options that contradict each other, the last one counts
    private void AlterRoutine(AlterRoutineStatement s)
    {
        var r = FindRoutine(s.Kind, s.Name, s.Types) ?? throw NoRoutine(s.Kind, s.Name);
        var now = new RoutineDef(r.Schema, r.Name, $"{r.Sql} {s.Options}") { Path = r.Path };
        _ = now.Head;
        PutRoutine(r, now);
    }

    // Its text begins with its name
    private RoutineDef Moved(RoutineDef r, string schema, string name)
    {
        var words = Lexer.Read(r.Sql, Catalog.Dialect);
        var open = words.FindIndex(k => k is { Kind: TokenKind.Symbol, Text: "(" });
        var first = words.FindIndex(k => k is { Kind: TokenKind.Word, Text: "FUNCTION" or "PROCEDURE" }) + 1;
        return new RoutineDef(schema, name, $"{r.Sql[..words[first].Start]}{PostgreSqlText.Quoted(schema)}.{PostgreSqlText.Quoted(name)}{r.Sql[words[open].Start..]}") { Path = r.Path };
    }

    private void RenameRoutine(RenameStatement s)
    {
        if (s.Kind != "TRIGGER")
        {
            var r = FindRoutine(s.Kind, s.Name, s.Types) ?? throw NoRoutine(s.Kind, s.Name);
            MoveRoutine(s.Kind, s.Name, s.Types, r.Schema, s.To);
            return;
        }
        var parts = s.Name.Name.Split('\0');
        var (schema, table, triggers) = Triggers(new ObjectName(s.Name.Schema, parts[0]));
        if (!Array.Exists(triggers, g => g.Name == parts[1])) throw Err.Make("42704", $"{table} has no trigger {parts[1]}.");
        if (Array.Exists(triggers, g => g.Name == s.To)) throw Err.Make("42710", $"{table} has a trigger {s.To} already.");
        PutTriggers(schema, table, Array.ConvertAll(triggers, g => g.Name == parts[1] ? g with { Name = s.To } : g));
    }

    // ---- Triggers

    private IEnumerable<(string Schema, string Name, TriggerDef[] Triggers)> WithTriggers() =>
        Catalog.Tables.Select(t => (t.Schema, t.Name, t.Triggers)).Concat(Catalog.Views.Select(v => (v.Schema, v.Name, v.Triggers))).Where(x => x.Triggers.Length > 0);

    private (string Schema, string Name, TriggerDef[] Triggers) Triggers(ObjectName n) =>
        Find<TableDef>(n) is { } t ? (t.Schema, t.Name, t.Triggers) : Find<ViewDef>(n) is { } v ? (v.Schema, v.Name, v.Triggers) : throw Binder.NoTable(Catalog, n);

    private void PutTriggers(string schema, string name, TriggerDef[] triggers)
    {
        if (Catalog.Find(schema, name) is TableDef t) Redefine(t with { Triggers = triggers });
        else if (Catalog.Find(schema, name) is ViewDef v) _root = _root.WithCatalog(Catalog.With(schema, name, v with { Triggers = triggers }));
    }

    private void CreateTrigger(CreateTriggerStatement s)
    {
        var g = s.Def;
        var (schema, table, triggers) = Triggers(s.Table);
        var view = Find<ViewDef>(s.Table);
        if (view == null && g.Time == TriggerTime.InsteadOf) throw Err.Make("42809", $"{table} is a table. INSTEAD OF is for views.");
        if (view != null && (g.Time != TriggerTime.InsteadOf && g.Row || (g.Events & TriggerEvent.Truncate) != 0)) throw Err.Make("42809", $"{table} is a view. Its triggers FOR EACH ROW are INSTEAD OF.");
        if (g.Time == TriggerTime.InsteadOf && (!g.Row || g.When != null || g.Columns.Length > 0)) throw Err.Make("0A000", "A trigger INSTEAD OF is FOR EACH ROW, without WHEN and without columns.");
        if (g.Row && (g.Events & TriggerEvent.Truncate) != 0) throw Err.Make("0A000", "A trigger for TRUNCATE cannot be FOR EACH ROW.");
        Col[] cols = view != null ? new Binder(_root, c.Session.SearchPath, [], false).RowType(view).Fields! : [.. Find<TableDef>(s.Table)!.Shown.Select(x => new Col(x.Name, x.Type))];
        foreach (var name in g.Columns) if (!Array.Exists(cols, x => x.Name == name)) throw Err.Make("42703", $"{table} has no column {name}.");
        if (g.OldTable != null || g.NewTable != null)
        {
            if (g.Time != TriggerTime.After) throw Err.Make("42P17", "Only a trigger AFTER can have the changed rows as a table.");
            if (g.Events is not (TriggerEvent.Insert or TriggerEvent.Update or TriggerEvent.Delete)) throw Err.Make("0A000", "A trigger that has the changed rows as a table can only have one event.");
            if (g.Columns.Length > 0) throw Err.Make("0A000", "A trigger that has the changed rows as a table cannot be for some columns.");
            if (g.OldTable != null && g.Events == TriggerEvent.Insert || g.NewTable != null && g.Events == TriggerEvent.Delete) throw Err.Make("42P17", $"There is no {(g.Events == TriggerEvent.Insert ? "OLD" : "NEW")} TABLE for this event.");
        }
        // The function is one of the whole database, also for a temporary table
        var catalog = c.Root.Catalog;
        if (temporary == null) catalog = Catalog;
        RoutineDef? function = null;
        foreach (var p in g.Schema.Length > 0 ? [g.Schema] : c.Session.Path) function ??= Array.Find(catalog.Routines(p, g.Function), r => !r.Head.Parameters.Exists(q => q.IsInput));
        if (function == null) throw Err.Make("42883", $"There is no function {g.Function}() without parameters.");
        if (!function.Head.IsTrigger) throw Err.Make("42P17", $"The function {g.Function} does not return trigger.");
        g = g with { Schema = function.Schema };
        var old = Array.Find(triggers, o => o.Name == g.Name);
        if (old != null && !s.Replace) throw Err.Make("42710", $"{table} has a trigger {g.Name} already.");
        _ = new TriggerSet(schema, table, [g], [], cols, temporary == null ? _root : c.Root);
        PutTriggers(schema, table, old != null ? Array.ConvertAll(triggers, o => o == old ? g : o) : [.. triggers, g]);
    }

    private void DropTrigger(DropStatement s)
    {
        if (Find<object>(s.On!) == null && s.IfExists) return;
        var (schema, table, triggers) = Triggers(s.On!);
        if (!Array.Exists(triggers, g => g.Name == s.Name.Name)) { if (s.IfExists) return; throw Err.Make("42704", $"{table} has no trigger {s.Name.Name}."); }
        PutTriggers(schema, table, Array.FindAll(triggers, g => g.Name != s.Name.Name));
    }

    // Whether a trigger needs a column
    private bool Needs(TriggerDef g, string column) => g.Columns.Contains(column) || g.When != null && Uses(g.When, column);

    private TableDef RenameInTriggers(TableDef t, string from, string to)
    {
        if (!Array.Exists(t.Triggers, g => Needs(g, from))) return t;
        return Redefine(t with
        {
            Triggers = Array.ConvertAll(t.Triggers, g =>
            {
                var when = g.When;
                if (when != null)
                    foreach (var k in Lexer.Read(when, Catalog.Dialect).AsEnumerable().Reverse())
                        if (Named(k, from)) when = when[..k.Start] + PostgreSqlText.Quoted(to) + when[k.End..];
                return g with { When = when, Columns = Array.ConvertAll(g.Columns, x => x == from ? to : x) };
            })
        });
    }

    private TableDef DropFromTriggers(TableDef t, DropColumn a)
    {
        if (Array.Find(t.Triggers, g => Needs(g, a.Name)) is not { } used) return t;
        if (!a.Cascade) throw Err.Make("2BP01", $"Column {a.Name} of table {t.Name} is used by trigger {used.Name}.");
        return Redefine(t with { Triggers = Array.FindAll(t.Triggers, g => !Needs(g, a.Name)) });
    }
}
