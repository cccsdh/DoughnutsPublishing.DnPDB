namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>A program of Oracle as the catalog keeps it: its text from the word PROCEDURE, PACKAGE BODY and so on, right or wrong.</summary>
internal sealed record UnitDef(string Schema, string Name, string Kind, string Sql)
{
    /// <summary>For a trigger, its table or view.</summary>
    public (string Schema, string Name)? On { get; init; }
    public bool Disabled { get; init; }
    /// <summary>In which order they were made, since the newest trigger fires first.</summary>
    public long Number { get; init; }

    /// <summary>The name in the catalog. Bodies and triggers do not get in the way of tables and programs.</summary>
    public static string Key(string kind, string name) => kind switch { "PACKAGE BODY" => "\0b:" + name, "TRIGGER" => "\0t:" + name, _ => name };
    public string OwnKey => IsFb ? FbKey(Kind, Name) : Key(Kind, Name);
    /// <summary>In Firebird, a procedure cannot have the name of a table, but all others can.</summary>
    public static string FbKey(string kind, string name) => kind switch { "FUNCTION" => "\0f:" + name, "PACKAGE" => "\0k:" + name, _ => Key(kind, name) };
    public bool IsFb { get; init; }

    private PsUnit? _parsed;
    public PsUnit Parsed => _parsed ??= IsFb ? Parser.ParseFbUnit(Sql) : Parser.ParseUnit(Sql);

    public bool Equals(UnitDef? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>A program made ready for one version of the catalog.</summary>
internal sealed class PsUnitCode(UnitDef def, UnitDef? body, PsLibrary library)
{
    public UnitDef Def => def;
    public UnitDef? BodyDef => body;
    public string Name => def.Schema + "." + def.Name;
    public bool IsPackage => def.Kind == "PACKAGE";
    public PsLibrary Library => library;
    /// <summary>Procedures, a type, or the names of a package.</summary>
    public object? Thing { get; set; }
    public PsLevel? Level { get; set; }
    /// <summary>What a package does when a session uses it first.</summary>
    public List<Act> Start { get; } = [];
    public PsTriggerCode? Trigger { get; set; }
    /// <summary>What is wrong with it, and for a package with its body.</summary>
    public DnpDbException? Error { get; set; }
    public DnpDbException? BodyError { get; set; }
    private int _state;

    /// <summary>Makes it ready. One that uses itself, also through others, finds its heads.</summary>
    public void Ready(Root root)
    {
        if (Volatile.Read(ref _state) == 2) return;
        lock (library)
        {
            if (_state != 0) return;
            _state = 1;
            new PsCompiler(root, def.Schema, Name, library, []).Unit(this);
            Volatile.Write(ref _state, 2);
        }
    }

    public object Usable(Root root)
    {
        Ready(root);
        return Error == null && Thing != null ? Thing : throw Err.Make("42601", $"PLS-00905: object {Name} is invalid", -1).As(6550);
    }
}

/// <summary>The programs of a catalog. A change of the catalog makes a new one, so that they always fit.</summary>
internal sealed class PsLibrary(Catalog catalog)
{
    private readonly Dictionary<(string, string), PsUnitCode> _units = [];

    /// <summary>The program of a name, also through a synonym. Without a schema, in that of the caller.</summary>
    public PsUnitCode? Find(Root _, string own, string? schema, string name)
    {
        if (!catalog.HasUnits) return null;
        var at = schema ?? own;
        for (var steps = 0; steps < 20; steps++)
        {
            var found = catalog.Find(at, name) ?? (schema == null && steps == 0 ? catalog.Find("PUBLIC", name) : null);
            if (found is UnitDef d) return Of(d);
            if (found is not SynonymDef s) return null;
            (at, name) = (s.Target, s.TargetName);
        }
        return null;
    }

    public PsUnitCode Of(UnitDef d)
    {
        lock (this)
        {
            if (_units.TryGetValue((d.Schema, d.OwnKey), out var known)) return known;
            return _units[(d.Schema, d.OwnKey)] = new PsUnitCode(d, d.Kind == "PACKAGE" ? catalog.Find(d.Schema, UnitDef.Key("PACKAGE BODY", d.Name)) as UnitDef : null, this);
        }
    }

    private Dictionary<string, PsUnitCode[]>? _others;
    /// <summary>In Firebird, the triggers that belong to no table, such as those for CONNECT or DDL.</summary>
    public PsUnitCode[] TriggersFor(string what)
    {
        lock (this)
        {
            _others ??= catalog.Units.Where(u => u is { Kind: "TRIGGER", Disabled: false, On: null, IsFb: true }).GroupBy(u => u.Parsed.Trigger!.On!).ToDictionary(g => g.Key, g => Placed(g));
            return _others.GetValueOrDefault(what) ?? [];
        }
    }

    private PsUnitCode[] Placed(IEnumerable<UnitDef> all) => [.. all.OrderBy(u => u.Parsed.Trigger!.Position).ThenBy(u => u.Name, StringComparer.Ordinal).Select(Of)];

    private Dictionary<(string, string), PsUnitCode[]>? _triggers;
    /// <summary>The triggers of a table or view that are not switched off, in the order in which they fire.</summary>
    public PsUnitCode[] TriggersOn(string schema, string name)
    {
        lock (this)
        {
            _triggers ??= catalog.Units.Where(u => u is { Kind: "TRIGGER", Disabled: false, On: not null }).GroupBy(u => u.On!.Value).ToDictionary(g => g.Key, g => g.First().IsFb ? Placed(g) : Ordered([.. g.OrderByDescending(u => u.Number)]));
            return _triggers.GetValueOrDefault((schema, name)) ?? [];
        }

        // FOLLOWS puts one behind another
        PsUnitCode[] Ordered(List<UnitDef> all)
        {
            for (var i = 0; i < all.Count * all.Count; i++)
            {
                var k = all.FindIndex(u => Follows(u) is { Count: > 0 } f && all.FindLastIndex(o => f.Contains(o.Name)) > all.IndexOf(u));
                if (k < 0) break;
                var (u, names) = (all[k], Follows(all[k]));
                all.RemoveAt(k);
                all.Insert(all.FindLastIndex(o => names.Contains(o.Name)) + 1, u);
            }
            return [.. all.Select(Of)];
        }

        static List<string> Follows(UnitDef u) { try { return u.Parsed.Trigger?.Follows ?? []; } catch (DnpDbException) { return []; } }
    }

    /// <summary>What is wrong with a program, with the line and column in its text.</summary>
    public (int Line, int Column, string Text)[] Errors(UnitDef d, Root root)
    {
        DnpDbException? error;
        if (d.Kind == "PACKAGE BODY")
        {
            if (catalog.Find(d.Schema, d.Name) is not UnitDef { Kind: "PACKAGE" } spec) return [(1, 14, $"PLS-00201: identifier '{d.Name}' must be declared"), (1, 14, $"PLS-00304: cannot compile body of '{d.Name}' without its specification"), (0, 0, "PL/SQL: Compilation unit analysis terminated")];
            var code = Of(spec);
            code.Ready(root);
            error = code.Error ?? code.BodyError;
        }
        else
        {
            var code = Of(d);
            code.Ready(root);
            error = code.Error;
        }
        if (error == null) return [];
        var before = d.Sql.AsSpan(0, Math.Clamp(error.Position, 0, d.Sql.Length));
        var (line, column) = (before.Count('\n') + 1, before.Length - before.LastIndexOf('\n'));
        var first = (line, column, error.Message);
        return error.Message.StartsWith("PLS-00103", StringComparison.Ordinal) || error.Message.StartsWith("PLS-00323", StringComparison.Ordinal) ? [first]
            : [first, (line, column, error.Message.StartsWith("PLS-00231", StringComparison.Ordinal) ? "PL/SQL: ORA-03066: invalid PL/SQL expression" : "PL/SQL: Statement ignored")];
    }
}

/// <summary>A trigger ready to fire. Its frame has the rows in the first two slots.</summary>
internal sealed class PsTriggerCode(PsTrigger tree, PsLevel level)
{
    public const int New = 0, Old = 1, Inserting = 2, Updating = 3, Deleting = 4, Columns = 5;
    public PsTrigger Tree => tree;
    public PsLevel Level => level;
    public X? When { get; set; }
    public SqlType Row { get; init; } = SqlType.Null;
    /// <summary>What it does at each time; one that is not compound has one part.</summary>
    public List<(TriggerTime Time, bool Row, Act Run)> Parts { get; } = [];
    /// <summary>What a compound trigger declares for all of its parts.</summary>
    public List<Act> Start { get; } = [];
    public bool Autonomous { get; set; }
}
