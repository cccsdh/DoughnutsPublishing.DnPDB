namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Procedures, functions, packages and triggers of Firebird. One that cannot be compiled is not defined.</summary>
internal sealed partial class Ddl
{
    private UnitDef? UnitFb(string kind, string name) => Catalog.Find(Main, UnitDef.FbKey(kind, name)) as UnitDef;

    private void UnitFb(FbUnitStatement s)
    {
        var (key, old) = (UnitDef.FbKey(s.Kind, s.Name), UnitFb(s.Kind, s.Name));
        if (old == null && s.Mode == FbMode.Alter) throw Err.Make("42704", $"{Called(s.Kind)} {s.Name} not found");
        if (old == null && s.Kind == "PROCEDURE" && Catalog.Find(Main, s.Name) is TableDef or ViewDef) throw Err.Make("42710", $"Table {s.Name} already exists");
        if (old != null && s.Mode == FbMode.Create || old == null && Catalog.Find(Main, key) != null) throw Err.Make("42710", $"{Called(s.Kind)} {s.Name} already exists");
        if (s.Mode == FbMode.Recreate && old != null) { DropUnitFb(s.Kind, s.Name); ForgetAll(s.Kind, s.Name); }
        var def = new UnitDef(Main, s.Name, s.Kind, s.Sql) { IsFb = true, Number = s.Mode != FbMode.Recreate && old != null ? old.Number : Catalog.Units.Select(u => u.Number).DefaultIfEmpty().Max() + 1 };
        if (s.Unit.Trigger is { } g) def = PlacedFb(def, g);
        // A new header needs a new body
        if (s.Kind == "PACKAGE" && old != null) _root = _root.WithCatalog(Catalog.Without(Main, UnitDef.FbKey("PACKAGE BODY", s.Name)));
        PutUnitFb(def);
    }

    private static string Called(string kind) => kind[0] + kind[1..].ToLowerInvariant();

    private void PutUnitFb(UnitDef def)
    {
        _root = _root.WithCatalog(Catalog.With(Main, def.OwnKey, def));
        if (BrokenFb(def) is { } ex) throw ex.Position >= 0 ? ex.Locate(def.Sql) : ex;
    }

    private DnpDbException? BrokenFb(UnitDef def)
    {
        if (def.Kind == "PACKAGE BODY" && UnitFb("PACKAGE", def.Name) is not { } spec) return Err.Make("42704", $"Package {def.Name} not found");
        else spec = def.Kind == "PACKAGE BODY" ? UnitFb("PACKAGE", def.Name)! : def;
        var code = Catalog.Library.Of(spec);
        code.Ready(_root);
        return def.Kind == "PACKAGE BODY" ? code.BodyError : code.Error;
    }

    private void DropUnitFb(string kind, string name)
    {
        // Without a body, there is nothing to do
        if (kind == "PACKAGE BODY" && UnitFb(kind, name) == null && UnitFb("PACKAGE", name) != null) return;
        var old = UnitFb(kind, name) ?? throw Err.Make("42704", $"{Called(kind)} {name} not found");
        var before = _root;
        _root = _root.WithCatalog(Catalog.Without(Main, old.OwnKey));
        if (kind == "PACKAGE") _root = _root.WithCatalog(Catalog.Without(Main, UnitDef.FbKey("PACKAGE BODY", name)));
        if (kind != "TRIGGER") CheckUsersFb(before, name);
    }

    /// <summary>What programs and views still use cannot go away.</summary>
    private void CheckUsersFb(Root before, string name)
    {
        foreach (var u in Catalog.Units.Where(u => u.On?.Name != name && Names(u.Sql)))
            if (BrokenFb(u) != null && new Ddl(c) { _root = before }.BrokenFb((UnitDef)before.Catalog.Find(Main, u.OwnKey)!) == null) throw InUse(u.Kind, u.Name);
        foreach (var v in Catalog.Views.Where(v => Names(v.Sql)))
            if (!Works(v, _root) && Works(v, before)) throw InUse("VIEW", v.Name);

        bool Names(string sql) => Lexer.Read(sql, Catalog.Dialect).Exists(t => t.Kind is TokenKind.Word or TokenKind.Quoted && t.Text == name);
        DnpDbException InUse(string kind, string user) => Err.Make("2BP01", $"cannot delete {name}, {kind} {user} depends on it");

        static bool Works(ViewDef v, Root root)
        {
            try { _ = new Binder(root, v.Schema, [], false).Query(v.Query(root.Catalog.Dialect), null, null); return true; }
            catch (DnpDbException) { return false; }
        }
    }

    // PK.P is one of a package
    private FbProc? RoutineFb(bool function, string name)
    {
        var dot = name.IndexOf('.');
        var unit = dot < 0 ? UnitFb(function ? "FUNCTION" : "PROCEDURE", name) : UnitFb("PACKAGE", name[..dot]);
        if (unit == null) return null;
        var code = Catalog.Library.Of(unit);
        code.Ready(_root);
        return dot < 0 ? code.Thing as FbProc : (code.Thing as PsScope)?.Names.GetValueOrDefault(PsCompiler.KeyFb(function, name[(dot + 1)..])) as FbProc;
    }
}
