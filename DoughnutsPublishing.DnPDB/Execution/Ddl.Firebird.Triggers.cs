namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Triggers of Firebird, and those among them that definitions fire.</summary>
internal sealed partial class Ddl
{
    private UnitDef PlacedFb(UnitDef def, PsTrigger g)
    {
        if (g.On != null) return def with { Disabled = g.Disabled };
        (string, string) on = Catalog.Find(Main, g.Table.Name) switch { TableDef t => (t.Schema, t.Name), ViewDef v => (v.Schema, v.Name), _ => throw Binder.NoTable(Catalog, g.Table) };
        return def with { On = on, Disabled = g.Disabled };
    }

    // ALTER TRIGGER says only what changes, and the rest comes from the old text
    private void AlterTriggerFb(FbTriggerStatement s)
    {
        var old = UnitFb("TRIGGER", s.Name) ?? throw Err.Make("42704", $"Trigger {s.Name} not found");
        var active = s.Active ?? !old.Disabled;
        if (s.Event == null && s.Position == null && s.Body == null)
        {
            _root = _root.WithCatalog(Catalog.With(Main, old.OwnKey, old with { Disabled = !active }));
            return;
        }
        var g = old.Parsed.Trigger!;
        var sql = $"CREATE TRIGGER {Catalog.Quoted(s.Name)}{(old.On is { } on ? " FOR " + Catalog.Quoted(on.Name) : "")} {(active ? "ACTIVE" : "INACTIVE")} {s.Event ?? g.EventText} POSITION {s.Position ?? g.Position} {s.Body ?? old.Sql[g.BodyAt..g.BodyEnd]}";
        PutUnitFb(PlacedFb(new UnitDef(Main, s.Name, "TRIGGER", sql) { IsFb = true, Number = old.Number }, Parser.ParseFbUnit(sql).Trigger!));
    }

    // ---- Triggers for definitions

    private sealed record Definition(string Verb, string Kind, string Name, string? Old = null, string? New = null);

    private int? RunFb(Statement s)
    {
        if (!Catalog.HasUnits) return DefineFb(s);
        var before = Catalog.Library.TriggersFor("DDL");
        var what = before.Length > 0 ? About(s) : [];
        foreach (var d in what) foreach (var u in before) FireFor(u, TriggerTime.Before, d, s);
        var done = DefineFb(s);
        if (what.Count == 0) return done;
        // One that goes away still fires for that, but a new one not for itself
        foreach (var d in what) foreach (var u in before) FireFor(u, TriggerTime.After, d, s);
        return done;
    }

    private void FireFor(PsUnitCode u, TriggerTime time, Definition d, Statement s)
    {
        var g = u.Def.Parsed.Trigger!;
        if (g.Time != time || !g.Ddl!.Contains("ANY") && !g.Ddl.Contains($"{d.Verb} {d.Kind}")) return;
        var about = new Dictionary<string, string> { ["DDL_EVENT"] = $"{d.Verb} {d.Kind}", ["EVENT_TYPE"] = d.Verb, ["OBJECT_TYPE"] = d.Kind, ["OBJECT_NAME"] = d.Name, ["SQL_TEXT"] = s.Text };
        if (d.Old != null) (about["OLD_OBJECT_NAME"], about["NEW_OBJECT_NAME"]) = (d.Old, d.New!);
        var at = new Ctx { Root = _root, Session = c.Session, Params = [], Rows = [], Cache = [], Now = c.Now, Cancel = c.Cancel, Deadline = c.Deadline, Frame = c.Frame };
        c.Session.Fire(u, at, about);
        _root = at.Root;
    }

    private List<Definition> About(Statement s)
    {
        return s switch
        {
            CreateTableStatement x => [new("CREATE", "TABLE", x.Name.Name)],
            AlterTableStatement x => [new("ALTER", "TABLE", x.Name.Name)],
            CreateViewStatement x => [new(Verb(Catalog.Find(Main, x.Name.Name) is ViewDef), "VIEW", x.Name.Name)],
            FbIndexStatement x => [new("CREATE", "INDEX", x.Name)],
            FbSwitchStatement { On: not null } x => [new("ALTER", "INDEX", x.Index)],
            CreateSequenceStatement x => [new(Verb(SequenceFb(x.Name.Name) != null), "SEQUENCE", x.Name.Name)],
            AlterSequenceStatement { IsGiven: false } x => [new("ALTER", "SEQUENCE", x.Name.Name)],
            CreateDomainStatement x => [new("CREATE", "DOMAIN", x.Name.Name)],
            FbDomainStatement x => [x.Steps.Find(p => p.What == "TO")?.To is { } to ? new("ALTER", "DOMAIN", to, x.Name, to) : new("ALTER", "DOMAIN", x.Name)],
            FbTriggerStatement x => [new("ALTER", "TRIGGER", x.Name)],
            FbUnitStatement x => Made(x.Mode, UnitFb(x.Kind, x.Name) != null, x.Kind, x.Name),
            FbObjectStatement x => Made(x.Mode, KnownNote(x.Kind, x.Name) != null, x.Kind == 'X' ? "EXCEPTION" : "COLLATION", x.Name),
            DropStatement x when !x.IfExists || Exists(x) => [new("DROP", x.Kind, x.Name.Name)],
            _ => []
        };

        static string Verb(bool alters) => alters ? "ALTER" : "CREATE";
        static List<Definition> Made(FbMode mode, bool exists, string kind, string name) =>
            mode == FbMode.Recreate ? exists ? [new("DROP", kind, name), new("CREATE", kind, name)] : [new("CREATE", kind, name)] : [new(Verb(mode == FbMode.Alter || exists), kind, name)];
        bool Exists(DropStatement x) => x.Kind == "SEQUENCE" ? SequenceFb(x.Name.Name) != null : Catalog.Find(Main, x.Name.Name) != null;
    }
}
