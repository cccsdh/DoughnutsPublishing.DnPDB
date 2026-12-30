using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Functions, procedures and triggers in pg_catalog and information_schema, and their definitions as text.</summary>
internal static partial class PostgreSqlCatalog
{
    // Overloads have numbers of their own
    private static string KeyOf(RoutineDef r) => $"{r.Name}({string.Join(",", r.Head.Parameters.Where(p => p.IsInput).Select(p => (p.Type.Element ?? p.Type).Wanted is { } w ? $"{w.Name}.{w.Column}{(p.Type.Element != null ? "[]" : "")}" : PostgreSqlText.NameOf(p.Type, true)))})";
    private static long RoutineId(RoutineDef r) => IdOf('f', r.Schema, KeyOf(r));
    // A trigger belongs to the first overload without parameters
    private static long RoutineId(Ctx c, string schema, string name) => c.Root.Catalog.Routines(schema, name) is { Length: > 0 } all ? RoutineId(Array.Find(all, r => r.Head.Parameters.Count == 0) ?? all[0]) : 0;

    private static IEnumerable<(string Schema, string Table, TriggerDef Def)> Triggers(Ctx c) =>
        Tables(c).SelectMany(t => t.Triggers.Select(g => (t.Schema, t.Name, g))).Concat(c.Root.Catalog.Views.SelectMany(v => v.Triggers.Select(g => (v.Schema, v.Name, g))));
    private static long TriggerId((string Schema, string Table, TriggerDef Def) g) => IdOf('g', g.Schema, $"{g.Table}.{g.Def.Name}");

    private static RoutineDef? RoutineOf(Ctx c, long id) => Find(c, id)?.Def as RoutineDef;

    // ---- regproc and regprocedure

    // Of functions with one name, regprocedure takes the one with these types
    private static SqlValue LookRoutine(Binder b, Root root, IEnumerable<string> path, string text, bool typed)
    {
        var open = text.IndexOf('(');
        if (typed && (open < 0 || !text.TrimEnd().EndsWith(')'))) throw Err.Make("22P02", $"'{text}' has no parentheses with types.");
        var name = Name(typed ? text[..open] : text);
        var found = (name.Schema != null ? [name.Schema] : path).SelectMany(s => root.Catalog.Routines(s, name.Name)).ToList();
        if (typed)
        {
            var inner = text.TrimEnd()[(open + 1)..^1];
            var types = string.IsNullOrWhiteSpace(inner) ? [] : inner.Split(',').Select(t => Routine.Resolved(b, Parser.ParseType(t.Trim(), Dialect.PostgreSql))).ToArray();
            found = found.FindAll(r => r.In(root).Takes(types));
        }
        else if (found.Count == 0 && name.Schema is null or "pg_catalog" && PostgreSqlFunctions.Has(name.Name.ToUpperInvariant())) return SqlValue.Enum(IdOf('f', "pg_catalog", name.Name), name.Name);
        return found.Count switch
        {
            0 => throw Err.Make("42883", $"There is no function {text}."),
            1 => SqlValue.Enum(RoutineId(found[0]), Shown(found[0], root, path, typed)),
            _ => throw Err.Make("42725", $"There are several functions {text}.")
        };
    }

    private static string Shown(RoutineDef r, Root root, IEnumerable<string> path, bool typed) =>
        (path.Contains(r.Schema) ? "" : PostgreSqlText.Quoted(r.Schema) + ".") + PostgreSqlText.Quoted(r.Name) + (typed ? $"({string.Join(",", r.In(root).Inputs.Select(p => TypeOf(r, root, p)))})" : "");

    // ---- As text

    private static string TypeOf(RoutineDef r, Root root, RoutineParameter p) => TypeText(p.Type, r.In(root).TypeOf(p));
    private static string TypeText(SqlType written, SqlType known) => (written.Element ?? written).Wanted is { Column: null, Name: var name }
        ? (name.Schema is null or "public" or "pg_catalog" ? "" : PostgreSqlText.Quoted(name.Schema) + ".") + PostgreSqlText.Quoted(name.Name) + (written.Element != null ? "[]" : "") : Routine.NameOf(known);

    private static string Arguments(RoutineDef r, Root root, bool defaults) => string.Join(", ", r.Head.Parameters.Where(p => p.Mode != ParameterMode.Table).Select(p =>
        (p.Mode switch { ParameterMode.Out => "OUT ", ParameterMode.InOut => "INOUT ", ParameterMode.Variadic => "VARIADIC ", _ => r.Head.IsProcedure ? "IN " : "" }) + (p.Name == null ? "" : PostgreSqlText.Quoted(p.Name) + " ") + TypeOf(r, root, p) +
        (defaults && p.Default != null ? " DEFAULT " + p.Default.Sql : "")));

    private static string? Returned(RoutineDef r, Root root)
    {
        var h = r.Head;
        if (h.IsProcedure) return null;
        var columns = h.Parameters.FindAll(p => p.Mode == ParameterMode.Table);
        if (columns.Count > 0) return $"TABLE({string.Join(", ", columns.Select(p => $"{PostgreSqlText.Quoted(p.Name!)} {TypeOf(r, root, p)}"))})";
        var outputs = h.Parameters.FindAll(p => p.Mode is ParameterMode.Out or ParameterMode.InOut);
        return (h.IsSet ? "SETOF " : "") + (outputs.Count > 1 ? "record" : outputs.Count == 1 ? TypeOf(r, root, outputs[0]) : h.Returns == null ? "void" : TypeText(h.Returns, h.IsVoid || h.IsTrigger ? h.Returns : r.In(root).Result(SqlType.Null)));
    }

    public static SqlValue ArgumentsText(Ctx c, long id, bool defaults) => RoutineOf(c, id) is { } r ? S(Arguments(r, c.Root, defaults)) : SqlValue.Null;
    public static SqlValue ReturnedText(Ctx c, long id) => RoutineOf(c, id) is { } r ? S(Returned(r, c.Root)) : SqlValue.Null;

    public static SqlValue RoutineText(Ctx c, long id)
    {
        if (RoutineOf(c, id) is not { } r) return SqlValue.Null;
        var h = r.Head;
        var kind = h.IsProcedure ? "procedure" : "function";
        var s = new StringBuilder($"CREATE OR REPLACE {kind.ToUpperInvariant()} {PostgreSqlText.Quoted(r.Schema)}.{PostgreSqlText.Quoted(r.Name)}({Arguments(r, c.Root, true)})\n");
        if (Returned(r, c.Root) is { } returned) s.Append($" RETURNS {returned}\n");
        s.Append($" LANGUAGE {h.Language}\n");
        var marks = new[] { h.Volatility switch { 'i' => "IMMUTABLE", 's' => "STABLE", _ => "" }, h.Strict ? "STRICT" : "" }.Where(m => m.Length > 0).ToList();
        if (marks.Count > 0) s.Append($" {string.Join(' ', marks)}\n");
        foreach (var (name, value) in h.Settings) s.Append($" SET {name} TO '{value?.Replace("'", "''")}'\n");
        var quote = $"${kind}$";
        while (h.Body.Contains(quote)) quote = quote[..^1] + "x$";
        return S(s.Append($"AS {quote}{h.Body}{quote}\n").ToString());
    }

    public static SqlValue TriggerText(Ctx c, long id)
    {
        var g = Triggers(c).FirstOrDefault(t => TriggerId(t) == id);
        if (g.Def is not { } d) return SqlValue.Null;
        var events = new List<string>();
        if (d.Events.HasFlag(TriggerEvent.Insert)) events.Add("INSERT");
        if (d.Events.HasFlag(TriggerEvent.Delete)) events.Add("DELETE");
        if (d.Events.HasFlag(TriggerEvent.Update)) events.Add("UPDATE" + (d.Columns.Length > 0 ? " OF " + string.Join(", ", d.Columns.Select(n => PostgreSqlText.Quoted(n))) : ""));
        if (d.Events.HasFlag(TriggerEvent.Truncate)) events.Add("TRUNCATE");
        var tables = (d.OldTable != null ? $" OLD TABLE AS {PostgreSqlText.Quoted(d.OldTable)}" : "") + (d.NewTable != null ? $" NEW TABLE AS {PostgreSqlText.Quoted(d.NewTable)}" : "");
        return S($"CREATE {(d.Constraint ? "CONSTRAINT " : "")}TRIGGER {PostgreSqlText.Quoted(d.Name)} {TimeOf(d)} {string.Join(" OR ", events)} ON {PostgreSqlText.Quoted(g.Schema)}.{PostgreSqlText.Quoted(g.Table)}" +
            (d.Constraint ? $" {(d.Deferrable ? "" : "NOT ")}DEFERRABLE INITIALLY {(d.Deferred ? "DEFERRED" : "IMMEDIATE")}" : "") + (tables.Length > 0 ? " REFERENCING" + tables : "") + $" FOR EACH {(d.Row ? "ROW" : "STATEMENT")}" +
            (d.When != null ? $" WHEN ({Wrapped(d.When)})" : "") + " " + Executed(c, d));
    }

    private static string TimeOf(TriggerDef d) => d.Time switch { TriggerTime.Before => "BEFORE", TriggerTime.After => "AFTER", _ => "INSTEAD OF" };
    private static string Executed(Ctx c, TriggerDef d) =>
        $"EXECUTE FUNCTION {(c.Session.Path.Contains(d.Schema) ? "" : PostgreSqlText.Quoted(d.Schema) + ".")}{PostgreSqlText.Quoted(d.Function)}({string.Join(", ", d.Arguments.Select(a => $"'{a.Replace("'", "''")}'"))})";

    // ---- Views

    private static Information Procedures() => View("pg_proc", "oid# proname pronamespace# proowner# prolang# procost% prorows% provariadic# prokind prosecdef? proleakproof? proisstrict? proretset? provolatile proparallel pronargs& pronargdefaults& prorettype# proargtypes@ proallargtypes@ proargmodes* proargnames* prosrc proconfig*", c =>
        c.Root.Catalog.AllRoutines.Select(d =>
        {
            var (h, r) = (d.Head, d.In(c.Root));
            var all = h.Parameters;
            var result = h.IsTrigger ? 2279 : r.IsVoid ? h.IsProcedure && r.Outputs.Length > 0 ? 2249 : 2278 : RowId(c, d) ?? IdOf(r.Result(SqlType.Null));
            var modes = all.Exists(p => p.Mode != ParameterMode.In);
            return new[]
            {
                N(RoutineId(d)), S(d.Name), N(SchemaId(d.Schema)), Me, N(h.Language == "sql" ? 14 : 13499), SqlValue.Dbl(100), SqlValue.Dbl(h.IsSet ? 1000 : 0), Zero, S(h.IsProcedure ? "p" : "f"), No, No, B(h.Strict), B(h.IsSet), S(h.Volatility.ToString()), S("u"),
                N(r.Inputs.Length), N(r.Inputs.Count(p => p.Default != null)), N(result), Ids(r.Inputs), r.Outputs.Length == 0 ? None : Ids(all), !modes ? None : Texts(all.Select(p => p.Mode switch { ParameterMode.Out => "o", ParameterMode.InOut => "b", ParameterMode.Variadic => "v", ParameterMode.Table => "t", _ => "i" })),
                all.Exists(p => p.Name != null) ? Texts(all.Select(p => p.Name ?? "")) : None, S(h.Body), h.Settings.Count == 0 ? None : Texts(h.Settings.Select(s => $"{s.Name}={s.Value}"))
            };

            SqlValue Ids(IEnumerable<RoutineParameter> list) => SqlValue.Array([.. list.Select(p => N(IdOf(r.TypeOf(p))))]);
        }));

    // The type of a function that gives rows of a table
    private static long? RowId(Ctx c, RoutineDef r) => RowOf(c, r) is { } t ? t.Id : null;
    private static Thing? RowOf(Ctx c, RoutineDef r) => r.In(c.Root).Result(SqlType.Null).Variant == Variant.Row && r.Head.Returns?.Wanted is { Column: null, Name: var n }
        ? (n.Schema != null ? [n.Schema] : r.Path.Split('\0')).Select(s => Of(c.Root.Catalog).Relation(s, n.Name)).FirstOrDefault(t => t != null) is { } found ? Of(c.Root.Catalog).ById(IdOf('t', found.Schema, found.Name)) : null : null;

    private static SqlValue Texts(IEnumerable<string> list) => SqlValue.Array([.. list.Select(s => S(s))]);

    private static Information TriggerRows() => View("pg_trigger", "oid# tgrelid# tgparentid# tgname tgfoid# tgtype& tgenabled tgisinternal? tgconstrrelid# tgconstrindid# tgconstraint# tgdeferrable? tginitdeferred? tgnargs& tgattr~ tgqual tgoldtable tgnewtable", c => Triggers(c).Select(g =>
    {
        var d = g.Def;
        var kind = (d.Row ? 1 : 0) | (d.Time switch { TriggerTime.Before => 2, TriggerTime.InsteadOf => 64, _ => 0 }) | (d.Events.HasFlag(TriggerEvent.Insert) ? 4 : 0) | (d.Events.HasFlag(TriggerEvent.Delete) ? 8 : 0) | (d.Events.HasFlag(TriggerEvent.Update) ? 16 : 0) | (d.Events.HasFlag(TriggerEvent.Truncate) ? 32 : 0);
        var t = Tables(c).FirstOrDefault(x => x.Schema == g.Schema && x.Name == g.Table);
        return new[] { N(TriggerId(g)), N(IdOf('r', g.Schema, g.Table)), Zero, S(d.Name), N(RoutineId(c, d.Schema, d.Function)), N(kind), S(d.Disabled ? "D" : "O"), No, Zero, Zero, Zero, B(d.Deferrable), B(d.Deferred), N(d.Arguments.Length),
            t == null ? SqlValue.Array([]) : Numbered(t, d.Columns.Select(t.Find)), S(d.When), S(d.OldTable), S(d.NewTable) };
    }));

    // In information_schema, types that are not PostgreSQL's own have no name
    private static string DataType(SqlType written, SqlType known) => (written.Element ?? written) is { Wanted.Column: null, Wanted.Name.Name: "record" or "void" or "trigger" or "anyelement" or "anyarray" } ? TypeText(written, known)
        : known.Element != null && known.Variant != Variant.Row ? "ARRAY" : known.Enum != null || known.Variant == Variant.Row ? "USER-DEFINED" : PostgreSqlText.NameOf(known, true);

    private static Information Routines() => View("routines", "specific_catalog specific_schema specific_name routine_catalog routine_schema routine_name routine_type data_type type_udt_catalog type_udt_schema type_udt_name routine_body routine_definition external_language parameter_style is_deterministic " +
        "sql_data_access is_null_call security_type", c => c.Root.Catalog.AllRoutines.Select(d =>
    {
        var (h, r, db) = (d.Head, d.In(c.Root), S(c.Session.Database.Name));
        var type = r.Result(SqlType.Null);
        var data = h.IsProcedure ? null : h.IsTrigger ? "trigger" : r.IsVoid ? "void" : r.Outputs.Length > 1 ? "record" : DataType(h.Returns ?? type, type);
        return new[] { db, S(d.Schema), S($"{d.Name}_{RoutineId(d)}"), db, S(d.Schema), S(d.Name), S(h.IsProcedure ? "PROCEDURE" : "FUNCTION"), S(data), db, S(h.IsProcedure ? null : "pg_catalog"), S(h.IsProcedure ? null : r.Outputs.Length > 1 || h.IsTrigger || r.IsVoid ? data : RowOf(c, d)?.Name ?? PostgreSqlText.ShortName(type)), S("EXTERNAL"), S(h.Body),
            S(h.Language.ToUpperInvariant()), S("GENERAL"), YesNo(h.Volatility == 'i'), S("MODIFIES"), h.IsProcedure ? None : YesNo(h.Strict), S("INVOKER") };
    }));

    private static Information Parameters() => View("parameters", "specific_catalog specific_schema specific_name ordinal_position& parameter_mode is_result as_locator parameter_name data_type udt_catalog udt_schema udt_name parameter_default", c => c.Root.Catalog.AllRoutines.SelectMany(d => d.Head.Parameters.Select((p, i) =>
    {
        var (type, db) = (d.In(c.Root).TypeOf(p), S(c.Session.Database.Name));
        return new[] { db, S(d.Schema), S($"{d.Name}_{RoutineId(d)}"), N(i + 1), S(p.Mode switch { ParameterMode.Out or ParameterMode.Table => "OUT", ParameterMode.InOut => "INOUT", _ => "IN" }), S("NO"), S("NO"), S(p.Name), S(DataType(p.Type, type)), db, S(type.Enum?.Schema ?? "pg_catalog"), S(type.Enum?.Name ?? PostgreSqlText.ShortName(type)), S(p.Default?.Sql) };
    })));

    private static Information TriggersInformation() => View("triggers", "trigger_catalog trigger_schema trigger_name event_manipulation event_object_catalog event_object_schema event_object_table action_order& action_condition action_statement action_orientation action_timing action_reference_old_table action_reference_new_table " +
        "action_reference_old_row action_reference_new_row", c =>
    {
        var all = Triggers(c).ToList();
        return all.SelectMany(g => new[] { TriggerEvent.Insert, TriggerEvent.Delete, TriggerEvent.Update }.Where(e => g.Def.Events.HasFlag(e)).Select(e =>
        {
            var (d, db) = (g.Def, S(c.Session.Database.Name));
            var order = all.Count(o => o.Schema == g.Schema && o.Table == g.Table && o.Def.Events.HasFlag(e) && o.Def.Row == d.Row && o.Def.Time == d.Time && string.CompareOrdinal(o.Def.Name, d.Name) <= 0);
            return new[] { db, S(g.Schema), S(d.Name), S(e.ToString().ToUpperInvariant()), db, S(g.Schema), S(g.Table), N(order), S(d.When == null ? null : Wrapped(d.When)), S(Executed(c, d)), S(d.Row ? "ROW" : "STATEMENT"), S(TimeOf(d)), S(d.OldTable), S(d.NewTable), None, None };
        }));
    });
}
