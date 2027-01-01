namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What the dictionary of Oracle says about programs, triggers and types.</summary>
internal static partial class OracleCatalog
{
    private const long UnitIds = 20_000_000;
    private static long IdOf(UnitDef u) => UnitIds + u.Number;

    // What cannot be read has no parts
    private static PsUnit? Read(UnitDef u) { try { return u.Parsed; } catch (DnpDbException) { return null; } }

    private static IEnumerable<(UnitDef Unit, PsHead Head, int Id, int? Overload, PsProc? Made)> Heads(Ctx c)
    {
        var library = c.Root.Catalog.Library;
        foreach (var u in c.Root.Catalog.Units)
        {
            if (Read(u) is not { } unit) continue;
            if (unit.Routine != null) yield return (u, unit.Routine.Head, 1, null, Made(u, null, 0));
            if (u.Kind != "PACKAGE" || unit.Package is not { } package) continue;
            var id = 0;
            var counts = package.Declarations.OfType<PsRoutine>().GroupBy(r => r.Name).ToDictionary(g => g.Key, g => (All: g.Count(), Next: 0));
            foreach (var d in package.Declarations)
            {
                if (d is not (PsRoutine or PsCursorDeclaration)) continue;
                id++;
                if (d is not PsRoutine r) continue;
                var (all, next) = counts[r.Name];
                counts[r.Name] = (all, next + 1);
                yield return (u, r.Head, id, all > 1 ? next + 1 : null, Made(u, r.Name, next));
            }
        }

        PsProc? Made(UnitDef u, string? member, int at)
        {
            var code = library.Of(u);
            code.Ready(c.Root);
            if (code.Error != null) return null;
            return (member == null ? code.Thing : (code.Thing as PsScope)?.Names.GetValueOrDefault(member)) is List<PsProc> all && at < all.Count ? all[at] : null;
        }
    }

    private static IEnumerable<(string, Dictionary<string, object?>)> Procedures(Ctx c) => Heads(c).Select(h => (h.Unit.Schema, new Dictionary<string, object?>
    {
        ["OBJECT_NAME"] = h.Unit.Name, ["PROCEDURE_NAME"] = h.Unit.Kind == "PACKAGE" ? h.Head.Name : null, ["OBJECT_ID"] = IdOf(h.Unit), ["SUBPROGRAM_ID"] = h.Id, ["OVERLOAD"] = h.Overload?.ToString(), ["OBJECT_TYPE"] = h.Unit.Kind,
        ["PIPELINED"] = h.Head.Pipelined, ["DETERMINISTIC"] = h.Head.Deterministic, ["AUTHID"] = h.Head.AsInvoker || Read(h.Unit)?.Package is { AsInvoker: true } ? "CURRENT_USER" : "DEFINER", ["IS_FUNCTION"] = h.Head.IsFunction
    }));

    private static IEnumerable<(string, Dictionary<string, object?>)> Arguments(Ctx c)
    {
        foreach (var h in Heads(c))
        {
            var n = 0;
            if (h.Head.Returns != null) yield return Row(null, 0, h.Made?.Returns, h.Head.Returns, "OUT", false);
            for (var i = 0; i < h.Head.Parameters.Count; i++)
            {
                var p = h.Head.Parameters[i];
                yield return Row(p.Name, i + 1, h.Made?.Arguments[i].Type, p.Type, p.Mode switch { ParameterMode.Out => "OUT", ParameterMode.InOut => "IN/OUT", _ => "IN" }, p.Default != null);
            }

            (string, Dictionary<string, object?>) Row(string? name, int position, SqlType? type, PsType written, string way, bool defaulted)
            {
                var (kind, precision, scale) = Argument(type ?? written.Known);
                var named = type?.Shape is { Kind: not PsKind.Cursor } shape ? shape.Name.Split(':')[0].Split('.') : null;
                return (h.Unit.Schema, new()
                {
                    ["OBJECT_NAME"] = h.Head.Name, ["PACKAGE_NAME"] = h.Unit.Kind == "PACKAGE" ? h.Unit.Name : null, ["OBJECT_ID"] = IdOf(h.Unit), ["OVERLOAD"] = h.Overload?.ToString(), ["SUBPROGRAM_ID"] = h.Id, ["ARGUMENT_NAME"] = name,
                    ["POSITION"] = position, ["SEQUENCE"] = ++n, ["DATA_LEVEL"] = 0, ["DATA_TYPE"] = kind, ["DEFAULTED"] = YN(defaulted), ["IN_OUT"] = way, ["DATA_PRECISION"] = precision, ["DATA_SCALE"] = scale,
                    ["TYPE_OWNER"] = named?[0], ["TYPE_NAME"] = named?.ElementAtOrDefault(1), ["TYPE_SUBNAME"] = named?.ElementAtOrDefault(2), ["PLS_TYPE"] = named != null ? null : type?.Domain ?? kind
                });
            }
        }
    }

    private static (string? Name, long? Precision, long? Scale) Argument(SqlType? t)
    {
        if (t == null) return (null, null, null);
        if (t.Variant == Variant.Cursor) return ("REF CURSOR", null, null);
        if (t.Shape is { } shape) return (shape.Kind switch { PsKind.Record => shape.IsObject ? "OBJECT" : "PL/SQL RECORD", PsKind.Varray => "VARRAY", PsKind.Table => "TABLE", _ => "PL/SQL TABLE" }, null, null);
        if (t.Variant == Variant.Row) return ("PL/SQL RECORD", null, null);
        if (t.Domain != null) return ("BINARY_INTEGER", null, null);
        var (name, _, precision, scale) = Shape(t);
        return (name, precision, scale);
    }

    private static IEnumerable<(string, Dictionary<string, object?>)> Source(Ctx c) => c.Root.Catalog.Units.SelectMany(u =>
    {
        var lines = u.Sql.Replace("\r", "").Split('\n');
        return lines.Select((line, i) => (u.Schema, new Dictionary<string, object?> { ["NAME"] = u.Name, ["TYPE"] = u.Kind, ["LINE"] = i + 1, ["TEXT"] = i < lines.Length - 1 ? line + "\n" : line }));
    });

    private static IEnumerable<(string, Dictionary<string, object?>)> Errors(Ctx c) => c.Root.Catalog.Units.SelectMany(u => c.Root.Catalog.Library.Errors(u, c.Root).Select((e, i) => (u.Schema, new Dictionary<string, object?>
    {
        ["NAME"] = u.Name, ["TYPE"] = u.Kind, ["SEQUENCE"] = i + 1, ["LINE"] = e.Line, ["POSITION"] = e.Column, ["TEXT"] = e.Text, ["ATTRIBUTE"] = "ERROR",
        ["MESSAGE_NUMBER"] = e.Text.StartsWith("PLS-", StringComparison.Ordinal) && int.TryParse(e.Text.AsSpan(4, 5), out var n) ? n : 0
    })));

    private static IEnumerable<(string, Dictionary<string, object?>)> Triggers(Ctx c)
    {
        foreach (var u in c.Root.Catalog.Units)
        {
            if (u.Kind != "TRIGGER" || Read(u)?.Trigger is not { } g) continue;
            var words = Lexer.Read(u.Sql, Dialect.OracleServer);
            var when = words.FindIndex(w => w is { Kind: TokenKind.Word, Text: "WHEN" });
            var events = new[] { (TriggerEvent.Insert, "INSERT"), (TriggerEvent.Update, "UPDATE"), (TriggerEvent.Delete, "DELETE") }.Where(e => (g.Events & e.Item1) != 0).Select(e => e.Item2);
            var compound = g.Compound != null;
            bool At(TriggerTime time, bool row) => compound ? g.Parts.Exists(p => p.Time == time && p.Row == row) : g.Time == time && g.Row == row;
            yield return (u.Schema, new()
            {
                ["TRIGGER_NAME"] = u.Name, ["TRIGGER_TYPE"] = compound ? "COMPOUND" : g.Time == TriggerTime.InsteadOf ? "INSTEAD OF" : (g.Time == TriggerTime.Before ? "BEFORE " : "AFTER ") + (g.Row ? "EACH ROW" : "STATEMENT"),
                ["TRIGGERING_EVENT"] = string.Join(" OR ", events), ["TABLE_OWNER"] = c.Root.Catalog.Shown(u.On!.Value.Schema), ["BASE_OBJECT_TYPE"] = c.Root.Catalog.Find(u.On.Value.Schema, u.On.Value.Name) is ViewDef ? "VIEW" : "TABLE",
                ["TABLE_NAME"] = u.On.Value.Name, ["REFERENCING_NAMES"] = $"REFERENCING NEW AS {g.New} OLD AS {g.Old}", ["WHEN_CLAUSE"] = g.WhenText, ["STATUS"] = u.Disabled ? "DISABLED" : "ENABLED",
                ["DESCRIPTION"] = u.Sql[words[1].Start..(when >= 0 && words[when].Start < g.BodyAt ? words[when].Start : g.BodyAt)], ["TRIGGER_BODY"] = u.Sql[g.BodyAt..],
                ["BEFORE_STATEMENT"] = At(TriggerTime.Before, false), ["BEFORE_ROW"] = At(TriggerTime.Before, true), ["AFTER_ROW"] = At(TriggerTime.After, true), ["AFTER_STATEMENT"] = At(TriggerTime.After, false), ["INSTEAD_OF_ROW"] = At(TriggerTime.InsteadOf, true)
            });
        }
    }

    // ---- Types

    private static IEnumerable<(UnitDef Unit, SqlType Type)> Types(Ctx c)
    {
        foreach (var u in c.Root.Catalog.Units)
        {
            if (u.Kind != "TYPE") continue;
            var code = c.Root.Catalog.Library.Of(u);
            code.Ready(c.Root);
            if (code is { Error: null, Thing: SqlType t }) yield return (u, t);
        }
    }

    private static Dictionary<string, object?> Element(SqlType t, string prefix)
    {
        var named = t.Shape?.Name.Split('.');
        var (name, length, precision, scale) = named == null ? Shape(t) : (named[^1], 0, null, null);
        return new()
        {
            [prefix + "TYPE_OWNER"] = named?[0], [prefix + "TYPE_NAME"] = name, ["LENGTH"] = t.IsString && t.Code != SqlTypeCode.Clob || t.Code == SqlTypeCode.VarBinary ? length : null, ["PRECISION"] = precision, ["SCALE"] = scale,
            ["CHARACTER_SET_NAME"] = t.IsString ? "CHAR_CS" : null, ["CHAR_USED"] = !t.IsString ? null : t.Variant is Variant.National or Variant.Characters ? "C" : "B"
        };
    }

    private static IEnumerable<(string, Dictionary<string, object?>)> Attributes(Ctx c)
    {
        foreach (var (u, t) in Types(c))
            for (var i = 0; t.Variant == Variant.Row && i < t.Fields!.Length; i++)
                yield return (u.Schema, new(Element(t.Fields[i].Type, "ATTR_")) { ["TYPE_NAME"] = u.Name, ["ATTR_NAME"] = t.Fields[i].Name, ["ATTR_NO"] = i + 1, ["INHERITED"] = "NO" });
    }

    private static IEnumerable<(string, Dictionary<string, object?>)> Collections(Ctx c) => Types(c).Where(t => t.Type.Variant == Variant.Collection).Select(t => (t.Unit.Schema, new Dictionary<string, object?>(Element(t.Type.Shape!.Element, "ELEM_"))
    {
        ["TYPE_NAME"] = t.Unit.Name, ["COLL_TYPE"] = t.Type.Shape.Kind == PsKind.Varray ? "VARYING ARRAY" : "TABLE", ["UPPER_BOUND"] = t.Type.Shape.Kind == PsKind.Varray ? (long)t.Type.Shape.Limit : null, ["NULLS_STORED"] = "YES"
    }));

    // ---- What uses what, as far as names tell

    private static IEnumerable<(string, Dictionary<string, object?>)> Dependencies(Ctx c)
    {
        var catalog = c.Root.Catalog;
        foreach (var (schema, name, type, sql) in catalog.Views.Select(v => (v.Schema, v.Name, "VIEW", v.Sql)).Concat(catalog.Units.Select(u => (u.Schema, u.Name, u.Kind, u.Sql))))
        {
            var seen = new HashSet<object>();
            foreach (var word in Lexer.Read(sql, Dialect.OracleServer))
            {
                if (word.Kind is not (TokenKind.Word or TokenKind.Quoted) || catalog.Find(schema, word.Text) is not { } other || !seen.Add(other)) continue;
                var (kind, called) = other switch
                {
                    TableDef t => ("TABLE", t.Name), ViewDef v => ("VIEW", v.Name), SequenceDef s => ("SEQUENCE", s.Name), SynonymDef y => ("SYNONYM", y.Name), UnitDef u => (u.Kind, u.Name), _ => ("", "")
                };
                if (called.Length == 0 || called == name && kind == type) continue;
                yield return (schema, new() { ["NAME"] = name, ["TYPE"] = type, ["REFERENCED_OWNER"] = catalog.Shown(schema), ["REFERENCED_NAME"] = called, ["REFERENCED_TYPE"] = kind, ["DEPENDENCY_TYPE"] = "HARD" });
            }
        }
    }

    private static void AddUnits(Dictionary<string, Def> defs)
    {
        defs["TRIGGERS"] = new("ACTION_TYPE=PL/SQL CROSSEDITION=NO FIRE_ONCE=YES APPLY_SERVER_ONLY=NO", Triggers);
        defs["SOURCE"] = new("", Source);
        defs["ERRORS"] = new("", Errors);
        defs["PROCEDURES"] = new("AGGREGATE=NO PARALLEL=NO INTERFACE=NO RESULT_CACHE=NO", Procedures);
        defs["ARGUMENTS"] = new("", Arguments);
        defs["TYPES"] = new("PREDEFINED=NO INCOMPLETE=NO FINAL=YES INSTANTIABLE=YES PERSISTABLE=YES", c => Types(c).Select(t => (t.Unit.Schema, new Dictionary<string, object?>
        {
            ["TYPE_NAME"] = t.Unit.Name, ["TYPECODE"] = t.Type.Variant == Variant.Collection ? "COLLECTION" : "OBJECT", ["ATTRIBUTES"] = t.Type.Variant == Variant.Collection ? 0 : t.Type.Fields!.Length, ["METHODS"] = 0
        })));
        defs["TYPE_ATTRS"] = new("", Attributes);
        defs["COLL_TYPES"] = new("", Collections);
        defs["DEPENDENCIES"] = new("", Dependencies);
    }
}
