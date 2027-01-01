namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Procedures, functions, packages, triggers and types of Oracle. One with errors is kept as well, and USER_ERRORS tells what is wrong.</summary>
internal sealed partial class Ddl
{
    private static bool IsUnit(string kind) => kind is "PROCEDURE" or "FUNCTION" or "PACKAGE" or "PACKAGE BODY" or "TRIGGER" or "TYPE" or "TYPE BODY";

    private void CreateUnit(CreateUnitStatement s)
    {
        if (s.Kind == "TYPE BODY") throw Err.Unsupported("A type with methods");
        var schema = s.Name.Schema == null ? c.Session.Schema : Catalog.Schema(s.Name.Schema) ?? throw Ora("3F000", 1435, $"The user {s.Name.Schema} does not exist.");
        var key = UnitDef.Key(s.Kind, s.Name.Name);
        var before = Catalog.Find(schema, key);
        if (before != null)
        {
            if (s.IfNotExists) return;
            if (!s.Replace || before is not UnitDef u || u.Kind != s.Kind) throw Ora("42710", 955, "name is already used by an existing object");
        }
        var def = new UnitDef(schema, s.Name.Name, s.Kind, s.Sql) { Number = (before as UnitDef)?.Number ?? Catalog.Units.Select(u => u.Number).DefaultIfEmpty().Max() + 1 };
        if (s.Kind == "TRIGGER")
        {
            var on = Of(def);
            var target = Catalog.Find(on.Schema ?? schema, on.Name) ?? throw Binder.NoTable(Catalog, on);
            def = def with { On = target switch { TableDef t => (t.Schema, t.Name), ViewDef v => (v.Schema, v.Name), _ => throw Binder.NoTable(Catalog, on) } };
            if (before is UnitDef { On: { } other } && other != def.On) throw Ora("42710", 4095, $"trigger '{def.Name}' already exists on another table, cannot replace it");
            PsTrigger? tree = null;
            try { tree = def.Parsed.Trigger; } catch (DnpDbException) { }
            if (tree != null)
            {
                def = def with { Disabled = tree.Disabled };
                if (tree.Time == TriggerTime.InsteadOf && target is TableDef) throw Ora("42809", 25002, "cannot create INSTEAD OF triggers on tables");
                if (tree is { Time: not TriggerTime.InsteadOf, Compound: null } && target is ViewDef) throw Ora("42809", 25001, "cannot create this trigger type on this type of view");
            }
        }
        _root = _root.WithCatalog(Catalog.With(schema, key, def));
        var errors = Check(def);
        if (errors is { SqlState: "0A000" } or { Number: >= 4082 and <= 4085 }) throw errors.Position >= 0 ? errors.Locate(def.Sql) : errors;

        // Where a trigger belongs is known even if the rest of it is wrong
        ObjectName Of(UnitDef d)
        {
            try { return d.Parsed.Trigger!.Table; }
            catch (DnpDbException ex)
            {
                if (ex.SqlState == "0A000") throw ex.Locate(d.Sql);
                var tokens = Lexer.Read(d.Sql, Catalog.Dialect);
                var i = tokens.FindIndex(t => t is { Kind: TokenKind.Word, Text: "ON" });
                if (i < 0 || tokens[i + 1].Kind is not (TokenKind.Word or TokenKind.Quoted)) throw Ora("42601", 969, "missing ON keyword");
                return tokens[i + 2].Text == "." ? new ObjectName(tokens[i + 1].Text, tokens[i + 3].Text) : new ObjectName(null, tokens[i + 1].Text);
            }
        }
    }

    private DnpDbException? Check(UnitDef def)
    {
        if (def.Kind == "PACKAGE BODY" && Catalog.Find(def.Schema, def.Name) is not UnitDef { Kind: "PACKAGE" }) return null;
        var code = Catalog.Library.Of(def.Kind == "PACKAGE BODY" ? (UnitDef)Catalog.Find(def.Schema, def.Name)! : def);
        code.Ready(_root);
        return def.Kind == "PACKAGE BODY" ? code.BodyError : code.Error;
    }

    private UnitDef Unit(string kind, ObjectName name) => Catalog.Find(name.Schema ?? c.Session.Schema, UnitDef.Key(kind, name.Name)) is UnitDef u && u.Kind == kind ? u
        : kind == "TRIGGER" ? throw Ora("42704", 4080, $"trigger '{name.Name}' does not exist") : throw Ora("42883", 4043, $"Object {name.Name} does not exist.");

    private bool IsUncertain(FunctionExpr f)
    {
        var path = f.Path ?? [f.Name];
        if (Catalog.Library.Find(_root, c.Session.Schema, null, path[0]) is not { } unit) return false;
        return (unit.Usable(_root) is PsScope s && path.Length > 1 ? s.Names.GetValueOrDefault(path[1]) : unit.Thing) is List<PsProc> all && !all[0].Deterministic;
    }

    private void AlterUnit(AlterUnitStatement s)
    {
        var u = Unit(s.Kind, s.Name);
        if (s.On is { } on) _root = _root.WithCatalog(Catalog.With(u.Schema, u.OwnKey, u with { Disabled = !on }));
        if (s.To is not { } to) return;
        if (Catalog.Find(u.Schema, UnitDef.Key(u.Kind, to)) != null) throw Ora("42710", 955, "name is already used by an existing object");
        // Its text says the name, too
        var at = Lexer.Read(u.Sql, Catalog.Dialect)[1];
        var next = u with { Name = to, Sql = u.Sql[..at.Start] + Catalog.Quoted(to) + u.Sql[at.End..] };
        _root = _root.WithCatalog(Catalog.Without(u.Schema, u.OwnKey).With(u.Schema, next.OwnKey, next));
    }

    private void DropUnit(DropStatement s)
    {
        UnitDef u;
        try { u = Unit(s.Kind, s.Name); }
        catch (DnpDbException) when (s.IfExists) { return; }
        if (u.Kind == "TYPE" && !s.Cascade && Catalog.Units.Any(o => o.Kind == "TYPE" && o != u && o.Schema == u.Schema && Lexer.Read(o.Sql, Catalog.Dialect).Exists(w => w.Kind is TokenKind.Word or TokenKind.Quoted && w.Text == u.Name)))
            throw Ora("2BP01", 2303, "Cannot DROP or REPLACE a type with type or table dependents.");
        var next = Catalog.Without(u.Schema, u.OwnKey);
        if (u.Kind == "PACKAGE") next = next.Without(u.Schema, UnitDef.Key("PACKAGE BODY", u.Name));
        _root = _root.WithCatalog(next);
    }

    /// <summary>What becomes of the triggers of a table or view: they go with it, or get its new name.</summary>
    private void WithTriggers(string schema, string name, Func<UnitDef, UnitDef?> change)
    {
        if (!Catalog.HasUnits) return;
        var next = Catalog;
        foreach (var u in Catalog.Units.Where(u => u.On == (schema, name)).ToList())
            next = change(u) is { } other ? next.With(u.Schema, u.OwnKey, other) : next.Without(u.Schema, u.OwnKey);
        _root = _root.WithCatalog(next);
    }
}
