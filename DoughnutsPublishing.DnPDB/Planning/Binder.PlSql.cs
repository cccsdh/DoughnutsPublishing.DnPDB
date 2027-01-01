using System.Globalization;

namespace DoughnutsPublishing.DnPDB.Engine;

// ---- What names of PL/SQL mean

/// <summary>What one call has for itself. Blocks and loops inside a program share its level.</summary>
internal sealed class PsLevel(PsLevel? outer, PsUnitCode? package)
{
    public PsLevel? Outer => outer;
    /// <summary>For the variables of a package, which last as long as the session.</summary>
    public PsUnitCode? Package => package;
    public int Count { get; set; }
    public Binder Binder { get; set; } = null!;
}

/// <summary>The names that a block declares.</summary>
internal sealed class PsScope(PsScope? parent, PsLevel level, string? label, PsLibrary library)
{
    public PsScope? Parent => parent;
    public PsLevel Level => level;
    public string? Label => label;
    public PsLibrary Library => library;
    public Dictionary<string, object> Names { get; } = [];
    /// <summary>For a package, those that everybody sees.</summary>
    public HashSet<string>? Public { get; set; }
}

internal sealed record PsVar(string Name, PsLevel Level, int Slot, SqlType Type)
{
    public bool Constant { get; init; }
    /// <summary>Whether it is a parameter that only goes in.</summary>
    public bool Given { get; init; }
    public bool NotNull { get; init; }
}

/// <summary>A cursor that a program declares. The slot holds its rows once it is open.</summary>
internal sealed class PsCursorDef(string name, PsLevel level, int slot)
{
    public string Name => name;
    public PsLevel Level => level;
    public int Slot => slot;
    public PsArgument[] Arguments { get; set; } = [];
    public Statement? Query { get; set; }
    public SqlType Row { get; set; } = SqlType.Null;
    public bool Locks { get; set; }
}

internal sealed partial class Binder
{
    /// <summary>The names of the program around, if there is one.</summary>
    public PsScope? Program { get; set; }

    private static DnpDbException Pls(int number, string message, int position) => Err.Make("42601", $"PLS-{number:00000}: {message}", position).As(6550);

    // ---- Finding

    // What a dotted name leads to, and how many of its parts say so
    private object? Look(string[] p, out int used)
    {
        used = 1;
        for (var s = Program; s != null; s = s.Parent)
        {
            if (s.Names.TryGetValue(p[0], out var thing)) return thing;
            if (p.Length > 1 && s.Label == p[0] && s.Names.TryGetValue(p[1], out thing)) { used = 2; return thing; }
        }
        var library = root.Catalog.Library;
        // Those of the system
        var at = p.Length > 1 && p[0] is "SYS" or "STANDARD" ? 1 : 0;
        if (OraclePackages.TypeOf(p[at]) is { } type) { used = at + 1; return type; }
        if (p.Length > at + 1 && OraclePackages.Find(p[at], p[at + 1]) is { } built) { used = at + 2; return built; }
        if (Member(library.Find(root, schema, null, p[0]), 0, ref used) is { } mine) return mine;
        return p.Length > 1 && root.Catalog.Schema(p[0]) is { } other && root.Catalog.Find(schema, p[0]) == null ? Member(library.Find(root, schema, other, p[1]), 1, ref used) : null;

        object? Member(PsUnitCode? unit, int i, ref int used)
        {
            if (unit == null) return null;
            used = i + 1;
            if (!unit.IsPackage) return unit.Usable(root);
            if (p.Length <= i + 1) return null;
            used = i + 2;
            return unit.Usable(root) is PsScope scope && scope.Public!.Contains(p[i + 1]) ? scope.Names[p[i + 1]] : throw Pls(302, $"component '{p[i + 1]}' must be declared", -1);
        }
    }

    /// <summary>Whether a function of a program or the catalog has this name.</summary>
    private bool IsProgram(string name)
    {
        for (var s = Program; s != null; s = s.Parent) if (s.Names.ContainsKey(name)) return true;
        return root.Catalog.HasUnits && root.Catalog.Library.Find(root, schema, null, name) != null;
    }

    private bool IsVariable(string name)
    {
        for (var s = Program; s != null; s = s.Parent) if (s.Names.TryGetValue(name, out var thing)) return thing is PsVar;
        return false;
    }

    private PsPlace? PlaceOf(PsLevel level, int slot)
    {
        var hops = 0;
        for (var l = Program?.Level; l != null; l = l.Outer, hops++) if (l == level) return new PsPlace(hops, null, slot);
        return level.Package != null ? new PsPlace(0, level.Package, slot) : null;
    }

    private XVar Variable(PsVar v) => new(PlaceOf(v.Level, v.Slot)!.Value, v.Type, v.Name);

    /// <summary>A type that a program or the catalog declares under a name.</summary>
    public SqlType? TypeNamed(string[] name) => Look(name, out var used) is SqlType t && used == name.Length ? t : null;
    public object? Named(string[] name) => Look(name, out var used) is { } thing && used == name.Length ? thing : null;

    // ---- Values

    /// <summary>A name that is no column.</summary>
    private X? NameOra(ColumnExpr e, Scope scope)
    {
        var p = e.Json == null || e.Parts.Length == 3 ? e.Parts : null;
        if (p == null) return null;
        if (Program != null && p is ["SQLCODE"]) return new XCall(p[0], SqlType.Number, [], (c, _) => SqlValue.Int(Ps.Code(PsRun.Of(c).Failed)), false, true);
        if (Program != null && p is ["SQLERRM"]) return Message(null);
        try
        {
            switch (Look(p, out var used))
            {
                case PsVar v:
                {
                    if (Program == null) throw Err.Make("42601", $"PLS-221: '{v.Name}' is not a procedure or is undefined", e.Pos).As(6553);
                    X x = Variable(v);
                    for (; used < p.Length; used++) x = Part(x, p[used], [], e.Pos);
                    return x;
                }
                case X constant when used == p.Length: return constant;
                case List<PsProc> all:
                {
                    var x = Called(all, [], null, scope, p[used - 1], e.Pos);
                    for (; used < p.Length; used++) x = Part(x, p[used], [], e.Pos);
                    return x;
                }
                case PsCursorDef c: throw Pls(320, $"the declaration of the type of this expression is incomplete or malformed: {c.Name}", e.Pos);
                case SqlType or PsRaisable: throw Pls(382, "expression is of wrong type", e.Pos);
            }
        }
        catch (DnpDbException ex) when (ex.Position < 0 && ex.Number == 6550 && e.Pos >= 0) { throw Err.Make(ex.SqlState, ex.Message, e.Pos).As(6550); }
        return null;
    }

    private XCall Message(X? code) => new("SQLERRM", SqlType.VarChar with { Length = 512 }, code == null ? [] : [NumberOra(code)], (c, v) =>
    {
        if (v.Length == 0) return SqlValue.Str(PsRun.Of(c).Failed is { } ex ? Ps.Message(ex) : "ORA-0000: normal, successful completion");
        var n = v[0].IsNull ? 0 : (int)v[0].AsDecimal;
        return SqlValue.Str(n switch
        {
            0 => "ORA-0000: normal, successful completion", 100 => "ORA-01403: no data found", 1 => "User-Defined Exception", > 0 => $"-{n}: non-ORACLE exception ",
            _ => $"ORA-{-n:00000}: {Ps.Text(-n)}"
        });
    }, false, true);

    /// <summary>A field, or what a collection tells about itself.</summary>
    private X Part(X x, string name, X[] args, int position)
    {
        var t = x.Type;
        if (t.Variant == Variant.Row && args.Length == 0)
        {
            var i = Array.FindIndex(t.Fields!, f => f.Name == name);
            if (i < 0) throw Pls(302, $"component '{name}' must be declared", position);
            return new XCall("." + name, t.Fields![i].Type, [x], (_, v) => v[0].IsNull ? SqlValue.Null : v[0].AsArray[i], strict: false);
        }
        if (t.Variant != Variant.Collection) throw Pls(302, $"component '{name}' must be declared", position);
        var shape = t.Shape!;
        var key = shape.Kind == PsKind.Indexed ? shape.Key : SqlType.Number;
        var keys = Array.ConvertAll(args, a => KeyFor(a, shape));
        Func<PsTable, SqlValue[], SqlValue> f = (name, args.Length) switch
        {
            ("COUNT", 0) => (c, _) => SqlValue.Int(c.Items.Count),
            ("FIRST", 0) => (c, _) => c.First,
            ("LAST", 0) => (c, _) => c.Last,
            ("LIMIT", 0) => (c, _) => shape.Kind == PsKind.Varray ? SqlValue.Int(shape.Limit) : SqlValue.Null,
            ("NEXT", 1) => (c, v) => c.Next(v[1]),
            ("PRIOR", 1) => (c, v) => c.Prior(v[1]),
            ("EXISTS", 1) => (c, v) => SqlValue.Bool(!v[1].IsNull && c.Find(v[1]) != null),
            _ => throw Pls(name is "EXTEND" or "TRIM" or "DELETE" ? 221 : 302, name is "EXTEND" or "TRIM" or "DELETE" ? $"'{name}' is not a procedure or is undefined" : $"component '{name}' must be declared", position)
        };
        var exists = name == "EXISTS";
        return new XCall(name, exists ? SqlType.Boolean : name is "COUNT" or "LIMIT" ? SqlType.Number : key, [x, .. keys], (_, v) =>
            v[0].IsNull ? exists ? SqlValue.False : throw Ps.Error(6531) : f((PsTable)v[0].AsObject, v), strict: false, isVolatile: true);
    }

    /// <summary>The place in a collection: a whole number, or text.</summary>
    public X KeyFor(X x, PsShape shape)
    {
        if (shape.Kind == PsKind.Indexed && shape.Key.IsString) return AssignedPs(x, shape.Key);
        var number = NumberOra(x);
        return new XCall("KEY", OracleText.Whole, [number], (_, v) => SqlValue.Int(v[0].Kind == Kind.Integer ? v[0].Bits : (long)Math.Round(v[0].AsDecimal, MidpointRounding.AwayFromZero)));
    }

    private XCall Element(X x, X key)
    {
        var shape = x.Type.Shape!;
        return new XCall("AT", shape.Element, [x, KeyFor(key, shape)], (_, v) => v[0].IsNull ? throw Ps.Error(6531) : ((PsTable)v[0].AsObject).Get(v[1]), strict: false, isVolatile: true);
    }

    // ---- Calls

    private static readonly HashSet<string> OnlyInSql = ["DECODE", "STANDARD_HASH", "DUMP", "VSIZE", "ORA_HASH", "COUNT", "SUM", "AVG", "MIN", "MAX", "LISTAGG", "MEDIAN", "ROW_NUMBER", "RANK", "DENSE_RANK", "PRIOR"];

    /// <summary>Before the next statement or expression, which takes its own numbers of sequences.</summary>
    public void Next(PsScope program) { Program = program; _taken = []; }

    /// <summary>A call that is none of a function that SQL has.</summary>
    private X? CallOra(FunctionExpr f, Scope scope)
    {
        if (f.Path == null)
        {
            if (OfCollections(f, scope) is { } set) return set;
            if (f.Name == "SQLERRM" && Program != null && f.Args is [var code]) return Message(Bind(code, scope));
            if (scope.IsProgram && !IsProgram(f.Name) && OnlyInSql.Contains(f.Name)) throw f.Name == "STANDARD_HASH" ? Pls(201, "identifier 'STANDARD_HASH' must be declared", f.Pos) : Pls(204, $"function or pseudo-column '{f.Name}' may be used inside a SQL statement only", f.Pos);
            if (!IsProgram(f.Name) || f.Over != null || f.Star) return null;
        }
        var p = f.Path ?? [f.Name];
        object? thing;
        int used;
        try { thing = Look(p, out used); }
        catch (DnpDbException ex) when (ex.Position < 0 && ex.Number == 6550) { throw Err.Make(ex.SqlState, ex.Message, f.Pos).As(6550); }
        switch (thing)
        {
            case PsVar { Name: "UPDATING", Given: true, Slot: PsTriggerCode.Updating } v when used == p.Length && f.Args is [var column]:
                return new XCall("UPDATING", SqlType.Boolean, [new XVar(PlaceOf(v.Level, PsTriggerCode.Columns)!.Value, SqlType.Null, "COLUMNS"), ToText(Bind(column, scope))], (_, v) =>
                    SqlValue.Bool(!v[0].IsNull && !v[1].IsNull && ((HashSet<string>)v[0].AsObject).Contains(v[1].AsString.ToUpperInvariant())), strict: false, isVolatile: true);
            case PsVar v:
            {
                X x = Variable(v);
                for (; used < p.Length; used++)
                {
                    if (used == p.Length - 1 && x.Type.Variant == Variant.Collection) return Part(x, p[used], [.. f.Args.Select(a => Bind(a, scope))], f.Pos);
                    x = Part(x, p[used], [], f.Pos);
                }
                if (x.Type.Variant != Variant.Collection) throw Pls(224, $"object '{f.Name}' must be of type function or array to be used this way", f.Pos);
                return f.Args is [var at] ? Element(x, Bind(at, scope)) : throw Pls(306, $"wrong number or types of arguments in call to '{f.Name}'", f.Pos);
            }
            case List<PsProc> all when used == p.Length: return Called(all, f.Args, f.Names, scope, f.Name, f.Pos);
            // f(1).x and f.first(1)
            case List<PsProc> all: return Part(Called(all, [], null, scope, p[used - 1], f.Pos), p[used], [.. f.Args.Select(a => Bind(a, scope))], f.Pos);
            case SqlType type when used == p.Length: return Made(type, f, scope);
        }
        if (f.Path == null) return null;
        // A function of SQL with the name of its package
        if (p is ["STANDARD" or "SYS", _] or ["SYS", "STANDARD", _]) return FunctionOf(f with { Path = null }, scope);
        if (Program != null) throw Pls(201, $"identifier '{string.Join('.', p)}' must be declared", f.Pos);
        throw Err.Make("42883", $"\"{string.Join("\".\"", p)}\": invalid identifier", f.Pos).As(904);
    }

    // A collection of values, or an object of fields
    private XCall Made(SqlType type, FunctionExpr f, Scope scope)
    {
        if (type.Shape is not { } shape || shape.Kind is PsKind.Cursor || shape is { Kind: PsKind.Record, IsObject: false } && f.Args.Count != type.Fields!.Length)
            throw Pls(222, $"no function with name '{f.Name}' exists in this scope", f.Pos);
        var args = f.Args.Select(a => Bind(a, scope)).ToArray();
        if (shape.Kind == PsKind.Record)
        {
            if (args.Length != type.Fields!.Length) throw Pls(306, $"wrong number or types of arguments in call to '{f.Name}'", f.Pos);
            if (f.Names != null) args = [.. type.Fields.Select((t, i) => f.Names.IndexOf(t.Name) is >= 0 and var at ? args[at] : args[i])];
            return new XCall(f.Name, type, [.. args.Select((a, i) => AssignedPs(a, type.Fields[i].Type))], (_, v) => SqlValue.Array((SqlValue[])v.Clone()), strict: false, isVolatile: true);
        }
        var items = Array.ConvertAll(args, a => AssignedPs(a, shape.Element));
        if (shape.Kind != PsKind.Indexed)
            return new XCall(f.Name, type, items, (_, v) => v.Length > shape.Limit ? throw Ps.Error(6532) : SqlValue.Object(new PsTable(shape, v)), strict: false, isVolatile: true);
        // Places are numbers, texts or variables
        var keys = f.Keys != null ? [.. f.Keys.Select(k => KeyFor(Bind(k, scope), shape))] : f.Names?.Select(n => KeyFor(n == null ? throw Pls(306, $"wrong number or types of arguments in call to '{f.Name}'", f.Pos) : Bind(new ColumnExpr([n]) { Pos = f.Pos }, scope), shape)).ToArray();
        var n = items.Length;
        return new XCall(f.Name, type, [.. items, .. keys ?? []], (_, v) =>
        {
            var t = new PsTable(shape);
            for (var i = 0; i < n; i++) t.Items[keys == null ? SqlValue.Int(i + 1) : v[n + i]] = v[i];
            return SqlValue.Object(t);
        }, strict: false, isVolatile: true);
    }

    private X Called(List<PsProc> all, List<Expr> args, List<string?>? names, Scope scope, string name, int position)
    {
        var site = Site(all, args, names, scope, name, position, true);
        return new XRoutine(site, !scope.IsProgram);
    }

    /// <summary>Chooses among the procedures or functions of one name, and converts what is given.</summary>
    public PsCallSite Site(List<PsProc> all, List<Expr> args, List<string?>? names, Scope scope, string name, int position, bool function)
    {
        var given = args.ConvertAll(a => Bind(a, scope));
        (PsProc Proc, int[] From)? best = null;
        var least = int.MaxValue;
        foreach (var p in all)
        {
            if (p.Returns != null != function && all.Count > 1) continue;
            if (Fits(p) is not { } from) continue;
            var cost = 0;
            for (var i = 0; i < from.Length && cost >= 0; i++) if (from[i] >= 0) cost = Cost(given[from[i]].Type, p.Arguments[i].Type) is >= 0 and var c ? cost + c : -1;
            if (cost >= 0 && cost < least) (best, least) = ((p, from), cost);
        }
        if (best is not var (proc, order)) throw Pls(306, $"wrong number or types of arguments in call to '{name}'", position);
        if (function && proc.Returns == null) throw Pls(222, $"no function with name '{name}' exists in this scope", position);
        if (!scope.IsProgram && proc.IsPrivate) throw Pls(231, $"function '{name}' may not be used in SQL", position);
        if (!function && proc.Returns != null) throw Pls(221, $"'{name}' is not a procedure or is undefined", position);
        var n = proc.Arguments.Length;
        var (values, targets, back) = (new X?[n], new PsTarget?[n], new PsConversion?[n]);
        for (var i = 0; i < n; i++)
        {
            if (order[i] < 0) continue;
            var a = proc.Arguments[i];
            if (a.Goes)
            {
                if (!scope.IsProgram) throw Err.Make("42809", $"{name} has parameters that go out, and cannot be called in SQL.", position).As(6572);
                targets[i] = Target(args[order[i]], scope);
                back[i] = PsConversion.Of(a.Type, targets[i]!.Type);
            }
            values[i] = a.Mode == ParameterMode.Out ? new XConst(SqlValue.Null, a.Type) : AsGiven(given[order[i]], a.Type);
        }
        Calls = true;
        return new PsCallSite(proc, proc.Parent == null ? null : PlaceOf(proc.Parent, 0), values, targets, back);

        int[]? Fits(PsProc p)
        {
            var from = new int[p.Arguments.Length];
            Array.Fill(from, -1);
            for (var i = 0; i < args.Count; i++)
            {
                var at = names?[i] is { } called ? Array.FindIndex(p.Arguments, a => a.Name == called) : i;
                if (at < 0 || at >= from.Length || from[at] >= 0) return null;
                from[at] = i;
            }
            for (var i = 0; i < from.Length; i++) if (from[i] < 0 && !p.Arguments[i].Optional) return null;
            return from;
        }
    }

    // How far a type is from another; -1 if there is no way
    private static int Cost(SqlType from, SqlType to)
    {
        if (from.IsNull || to.IsNull) return 0;
        if (IsComposite(from) || IsComposite(to))
        {
            if (from.Variant != to.Variant) return -1;
            if (to.Variant == Variant.Row) return from.Shape is { } a && to.Shape is { } b && !a.Equals(b) || from.Fields!.Length != to.Fields!.Length ? -1 : 0;
            return to.Variant == Variant.Cursor || Equals(from.Shape, to.Shape) ? 0 : -1;
        }
        if (from.IsNumber && to.IsNumber) return from.Code == to.Code ? from.Domain == to.Domain ? 0 : 1 : 2;
        if (from.IsString && to.IsString) return (from.Code == SqlTypeCode.Clob) == (to.Code == SqlTypeCode.Clob) ? 0 : 2;
        if (from.Code == to.Code) return from.Variant == to.Variant ? 0 : 1;
        if (from.IsDateTime && to.IsDateTime || from.IsBinary && to.IsBinary) return 3;
        if (from.Code == SqlTypeCode.Boolean || to.Code == SqlTypeCode.Boolean) return -1;
        if (from.IsString || to.IsString) return 10;
        return -1;
    }

    private static bool IsComposite(SqlType t) => t.Variant is Variant.Row or Variant.Collection or Variant.Cursor;

    // Parameters that go in are not copied
    private X AsGiven(X x, SqlType to) => IsComposite(to) && (Equals(x.Type.Shape, to.Shape) && x.Type.Variant == to.Variant && ReferenceEquals(x.Type.Fields, to.Fields)) ? x : AssignedPs(x, to);

    private bool IsInsteadOra(ViewDef v, TriggerEvent e) => root.Catalog.HasUnits && Array.Exists(root.Catalog.Library.TriggersOn(v.Schema, v.Name), u =>
    {
        try { return u.Def.Parsed.Trigger is { } g && (g.Events & e) != 0 && (g.Time == TriggerTime.InsteadOf || g.Parts.Exists(p => p.Time == TriggerTime.InsteadOf)); }
        catch (DnpDbException) { return true; }
    });

    // ---- Assignments

    private static readonly Dictionary<string, (long Low, long High, bool NotNull)> Ranges = new()
    {
        ["PLS_INTEGER"] = (int.MinValue, int.MaxValue, false), ["NATURAL"] = (0, int.MaxValue, false), ["NATURALN"] = (0, int.MaxValue, true), ["POSITIVE"] = (1, int.MaxValue, false),
        ["POSITIVEN"] = (1, int.MaxValue, true), ["SIGNTYPE"] = (-1, 1, false), ["SIMPLE_INTEGER"] = (int.MinValue, int.MaxValue, true)
    };

    /// <summary>What a type with RANGE has as its domain.</summary>
    public static string RangeName(long low, long high, bool notNull) => $"{low}..{high}{(notNull ? "!" : "")}";
    private static (long Low, long High, bool NotNull)? RangeOf(string? domain)
    {
        if (domain == null) return null;
        if (Ranges.TryGetValue(domain, out var known)) return known;
        return domain.IndexOf("..", StringComparison.Ordinal) is > 0 and var at && long.TryParse(domain.AsSpan(0, at), CultureInfo.InvariantCulture, out var low) && long.TryParse(domain.AsSpan(at + 2).TrimEnd('!'), CultureInfo.InvariantCulture, out var high)
            ? (low, high, domain[^1] == '!') : null;
    }

    /// <summary>The types that only PL/SQL has.</summary>
    public static SqlType? Special(string name) => name switch
    {
        "PLS_INTEGER" or "BINARY_INTEGER" => OracleText.Whole with { Domain = "PLS_INTEGER" },
        "SYS_REFCURSOR" => Cursor,
        "ROWID" or "UROWID" => SqlType.VarChar with { Length = 4000 },
        "SIMPLE_DOUBLE" => SqlType.Double, "SIMPLE_FLOAT" => SqlType.Real,
        "TIMESTAMP_UNCONSTRAINED" => new SqlType(SqlTypeCode.Timestamp, -1, 9), "TIMESTAMP_TZ_UNCONSTRAINED" => new SqlType(SqlTypeCode.TimestampTz, -1, 9),
        "YMINTERVAL_UNCONSTRAINED" => SqlType.YearToMonth, "DSINTERVAL_UNCONSTRAINED" => SqlType.DayToSecond with { Length = 9, Scale = 9 },
        _ => Ranges.ContainsKey(name) ? OracleText.Whole with { Domain = name } : null
    };
    public static readonly SqlType Cursor = new(SqlTypeCode.Array) { Variant = Variant.Cursor, Shape = new PsShape("SYS_REFCURSOR", PsKind.Cursor) };

    /// <summary>A value on its way into a variable of a type.</summary>
    public X AssignedPs(X x, SqlType to)
    {
        var from = x.Type;
        if (to.IsNull) return x;
        if (IsComposite(to))
        {
            if (from.IsNull || x is XConst { Value.IsNull: true })
                return to.Variant == Variant.Row && to.Shape is not { IsObject: true } || to.Shape?.Kind == PsKind.Indexed ? throw Pls(382, "expression is of wrong type", -1) : new XConst(SqlValue.Null, to);
            if (Cost(from, to) < 0) throw Pls(382, "expression is of wrong type", -1);
            if (to.Variant == Variant.Cursor) return x;
            if (to.Variant == Variant.Row && !(from.Shape != null && Equals(from.Shape, to.Shape)) && !ReferenceEquals(from.Fields, to.Fields))
            {
                var how = to.Fields!.Select((t, i) => Of(from.Fields![i].Type, t.Type)).ToArray();
                if (Array.Exists(how, h => !h.IsSame))
                    return new XCall("RECORD", to, [x], (c, v) => SqlValue.Array([.. v[0].AsArray.Select((k, i) => how[i].IsSame ? Ps.Copy(k) : how[i].Eval(c, k))]));
            }
            if (x is XRoutine or XCall { Type.Shape: not null } and not XCall { Volatile: false }) return new XTyped(x, to);
            return new XCall("COPY", to, [x], (_, v) => Ps.Copy(v[0]));
        }
        if (IsComposite(from)) throw Pls(382, "expression is of wrong type", -1);
        X made;
        try { made = ToOra(x, to, false); }
        catch (DnpDbException ex) when (ex.Number == 932) { throw Pls(382, "expression is of wrong type", -1); }
        // A literal that does not fit is only found when it runs
        catch (DnpDbException ex) when (Ps.IsConversion(ex) && x is XConst) { return new XFails(ex, to); }
        if (RangeOf(to.Domain) is not { } range || from.Domain == to.Domain && !range.NotNull) return made;
        return new XCall(to.Domain!, to, [made], (_, v) =>
        {
            if (v[0].IsNull) return range.NotNull ? throw Ps.Error(6502, "PL/SQL: value or conversion error") : v[0];
            var n = v[0].AsDecimal;
            if (n >= range.Low && n <= range.High) return v[0];
            throw n is < int.MinValue or > int.MaxValue ? Ps.Error(1426) : Ps.Error(6502, "PL/SQL: value or conversion error");
        }, strict: false);

        static PsConversion Of(SqlType a, SqlType b) => a == b ? PsConversion.Of(SqlType.Null, SqlType.Null) : PsConversion.Of(a, b);
    }

    /// <summary>What an assignment, INTO or a parameter that goes out writes to.</summary>
    public PsTarget Target(Expr e, Scope scope)
    {
        switch (e)
        {
            case ParamExpr p: return new PsTarget { Parameter = p.Index, Type = parameters[p.Index] };
            case ColumnExpr c:
            {
                var thing = Look(c.Parts, out var used);
                if (thing is not PsVar v)
                    throw thing switch { null when c.Parts.Length == 1 => Pls(201, $"identifier '{c.Name}' must be declared", c.Pos), null => Pls(201, $"identifier '{string.Join('.', c.Parts)}' must be declared", c.Pos), _ => NoTarget(string.Join('.', c.Parts), c.Pos) };
                return Stepped(v, c.Parts[used..], c.Pos);
            }
            case FunctionExpr f when Look(f.Path ?? [f.Name], out var used) is PsVar v:
            {
                var t = Stepped(v, (f.Path ?? [f.Name])[used..], f.Pos);
                return f.Args is [var at] ? Indexed(t, at) : throw NoTarget(f.Name, f.Pos);
            }
            case FieldExpr f: return Fielded(Target(f.E, scope), f.Name, f.Pos);
            case PsIndexExpr { Args: [var at] } x: return Indexed(Target(x.E, scope), at);
        }
        throw NoTarget("expression", e.Pos);

        PsTarget Stepped(PsVar v, string[] rest, int position)
        {
            if (v.Constant || v.Given) throw NoTarget(v.Name, position);
            var t = new PsTarget { Place = PlaceOf(v.Level, v.Slot)!.Value, Type = v.Type, NotNull = v.NotNull };
            foreach (var name in rest) t = Fielded(t, name, position);
            return t;
        }

        PsTarget Fielded(PsTarget t, string name, int position)
        {
            var i = t.Type.Variant == Variant.Row ? Array.FindIndex(t.Type.Fields!, k => k.Name == name) : -1;
            if (i < 0) throw Pls(302, $"component '{name}' must be declared", position);
            return new PsTarget { Place = t.Place, Type = t.Type.Fields![i].Type, NotNull = !t.Type.Fields[i].Nullable, Path = [.. t.Path, new(i, null, t.Type)] };
        }

        PsTarget Indexed(PsTarget t, Expr at)
        {
            if (t.Type.Variant != Variant.Collection) throw Pls(306, "wrong number or types of arguments in call", at.Pos);
            return new PsTarget { Place = t.Place, Type = t.Type.Shape!.Element, Path = [.. t.Path, new(0, KeyFor(Bind(at, scope), t.Type.Shape), t.Type)] };
        }

        static DnpDbException NoTarget(string name, int position) => Pls(363, $"expression '{name}' cannot be used as an assignment target", position);
    }

    // A collection of one type as one of another
    private X CastOra(X x, SqlType to, int position)
    {
        var from = x.Type;
        if (from.Variant != Variant.Collection || to.Variant != Variant.Collection) return from.IsNull || Equals(from.Shape, to.Shape) ? AssignedPs(x, to) : throw Err.Make("42804", "inconsistent datatypes", position).As(932);
        var (how, shape) = (PsConversion.Of(from.Shape!.Element, to.Shape!.Element), to.Shape);
        return new XCall("CAST", to, [x], (c, v) => SqlValue.Object(new PsTable(shape, ((PsTable)v[0].AsObject).Items.Values.Select(i => how.IsSame ? i : how.Eval(c, i)))));
    }

    // MULTISET, MEMBER OF, SET(c), CARDINALITY(c) and what else SQL does with nested tables
    private X? OfCollections(FunctionExpr f, Scope scope)
    {
        if (f.Name is "SET" or "CARDINALITY" or "POWERMULTISET" && IsProgram(f.Name) || f.Name is not ("MULTISET UNION" or "MULTISET UNION DISTINCT" or "MULTISET EXCEPT" or "MULTISET EXCEPT DISTINCT" or "MULTISET INTERSECT" or "MULTISET INTERSECT DISTINCT"
            or "MEMBER" or "SUBMULTISET" or "IS A SET" or "IS EMPTY" or "SET" or "CARDINALITY")) return null;
        var args = f.Args.Select(a => Bind(a, scope)).ToArray();
        var last = args[^1].Type;
        if (last.Shape?.Kind == PsKind.Varray) throw Err.Make("42804", $"expression is of data type {last.Shape.Name.Split('.')[^1]}, which is incompatible with expected data type NESTED TABLE", f.Pos).As(932);
        if (last.Shape is not { Kind: PsKind.Table } shape) throw Pls(306, $"wrong number or types of arguments in call to '{f.Name}'", f.Pos);
        if (f.Name == "MEMBER") args[0] = AssignedPs(args[0], shape.Element);
        var name = f.Name;
        var distinct = name.EndsWith(" DISTINCT", StringComparison.Ordinal);
        if (name.StartsWith("MULTISET", StringComparison.Ordinal))
            return new XCall(name, last, args, (_, v) =>
            {
                var (a, b) = (Items(v[0]), Items(v[1]));
                List<SqlValue> made;
                if (name.Contains("UNION")) made = [.. a, .. b];
                else
                {
                    // Each one of the right meets one of the left
                    made = [];
                    foreach (var x in a)
                    {
                        var at = b.FindIndex(y => SqlValue.Same(x, y));
                        if (at >= 0 && !distinct) b.RemoveAt(at);
                        if (at >= 0 == name.Contains("INTERSECT")) made.Add(x);
                    }
                }
                return SqlValue.Object(new PsTable(shape, distinct ? Unique(made) : made));
            }, isVolatile: true);
        return name switch
        {
            "SET" => new XCall(name, last, args, (_, v) => SqlValue.Object(new PsTable(shape, Unique(Items(v[0])))), isVolatile: true),
            "CARDINALITY" => new XCall(name, SqlType.Number, args, (_, v) => SqlValue.Int(Items(v[0]).Count), isVolatile: true),
            "IS EMPTY" => new XCall(name, SqlType.Boolean, args, (_, v) => SqlValue.Bool(Items(v[0]).Count == 0), isVolatile: true),
            "IS A SET" => new XCall(name, SqlType.Boolean, args, (_, v) => SqlValue.Bool(Unique(Items(v[0])).Count == Items(v[0]).Count), isVolatile: true),
            "MEMBER" => new XCall(name, SqlType.Boolean, args, (_, v) => SqlValue.Bool(Items(v[1]).Exists(y => SqlValue.Same(v[0], y))), isVolatile: true),
            _ => new XCall(name, SqlType.Boolean, args, (_, v) =>
            {
                var b = Items(v[1]);
                return SqlValue.Bool(Items(v[0]).TrueForAll(x => b.FindIndex(y => SqlValue.Same(x, y)) is >= 0 and var at && Removed(b, at)));
            }, isVolatile: true)
        };

        static List<SqlValue> Items(SqlValue v) => [.. ((PsTable)v.AsObject).Items.Values];
        static bool Removed(List<SqlValue> all, int at) { all.RemoveAt(at); return true; }
        static List<SqlValue> Unique(List<SqlValue> all)
        {
            var made = new List<SqlValue>();
            foreach (var x in all) if (!made.Exists(y => SqlValue.Same(x, y))) made.Add(x);
            return made;
        }
    }

    // a = b for nested tables: the same elements in any order
    private XCall? SameSets(BinOp op, X l, X r)
    {
        if (op is not (BinOp.Eq or BinOp.Ne) || l.Type.Shape is not { Kind: PsKind.Table } a || !Equals(a, r.Type.Shape)) return null;
        return new XCall("SAME", SqlType.Boolean, [l, r], (_, v) =>
        {
            var (x, y) = (((PsTable)v[0].AsObject).Items.Values.ToList(), ((PsTable)v[1].AsObject).Items.Values.ToList());
            var same = x.Count == y.Count;
            foreach (var k in x)
            {
                var at = same ? y.FindIndex(z => SqlValue.Same(k, z)) : -1;
                if (at < 0) { same = false; break; }
                y.RemoveAt(at);
            }
            return SqlValue.Bool(same == (op == BinOp.Eq));
        }, isVolatile: true);
    }

    // TABLE(x) in FROM: a row for each element
    private From Unnested(FunctionTable f, X x)
    {
        if (x.Type.Variant != Variant.Collection) throw Err.Make("42804", "cannot access rows from a non-nested table item", f.Pos).As(22905);
        var element = x.Type.Shape!.Element;
        Col[] cols = element.Variant == Variant.Row ? element.Fields! : [new Col("COLUMN_VALUE", element)];
        var (slot, whole) = (NewSlot(), element.Variant == Variant.Row);
        var width = cols.Length;
        var rows = new Generator(slot, "TABLE", [x], (_, v) => v[0].IsNull ? [] : ((PsTable)v[0].AsObject).Items.Values.Select(i => whole ? i.IsNull ? new SqlValue[width] : i.AsArray : [i]).ToList());
        return new From(new LeafRel(slot, null, rows), [new Source(f.Alias, null, slot, Rename(cols, f.Columns, f.Alias ?? "TABLE"))], []);
    }

    // ---- Other expressions

    private X? OtherOra(Expr e, Scope scope)
    {
        switch (e)
        {
            case FieldExpr f:
            {
                // Its name can go further than three parts
                var x = Bind(f.E, scope);
                return Part(x, f.Name, [], f.Pos);
            }
            case PsIndexExpr x:
            {
                // t(1).COUNT(...) is a method, and all else an element
                if (x.E is FieldExpr m && Bind(m.E, scope) is { Type.Variant: Variant.Collection } of) return Part(of, m.Name, [.. x.Args.Select(a => Bind(a, scope))], x.Pos);
                var v = Bind(x.E, scope);
                return v.Type.Variant == Variant.Collection && x.Args is [var at] ? Element(v, Bind(at, scope)) : throw Pls(306, "wrong number or types of arguments in call", x.Pos);
            }
            // ... nor of others
            case PsAttributeExpr a when !scope.IsProgram: throw Err.Make("42601", $"%{a.Name}: a cursor attribute cannot stand in a statement of SQL", a.Pos).As(911);
            case PsAttributeExpr { Cursor: null, Name: "BULK_ROWCOUNT" }:
                return new XCall("SQL%BULK_ROWCOUNT", Session.CountsType, [], (c, _) => c.Session.BulkCounts is { } t ? SqlValue.Object(t) : SqlValue.Null, false, true);
            case PsAttributeExpr { Cursor: null, Name: "BULK_EXCEPTIONS" }:
                return new XCall("SQL%BULK_EXCEPTIONS", Session.ErrorsType, [], (c, _) => c.Session.BulkErrors is { } t ? SqlValue.Object(t) : SqlValue.Null, false, true);
            case PsAttributeExpr { Cursor: null } a:
                return new XCall("SQL%" + a.Name, a.Name == "ROWCOUNT" ? SqlType.Number : SqlType.Boolean, [], (c, _) =>
                    c.Session.Touched is var n && a.Name == "ISOPEN" ? SqlValue.False : n == null ? SqlValue.Null : a.Name switch { "ROWCOUNT" => SqlValue.Int(n.Value), "FOUND" => SqlValue.Bool(n > 0), _ => SqlValue.Bool(n == 0) }, false, true);
            case PsAttributeExpr a:
            {
                var cursor = CursorOf(a.Cursor!, scope);
                return new XCall("%" + a.Name, a.Name == "ROWCOUNT" ? SqlType.Number : SqlType.Boolean, [cursor], (_, v) =>
                {
                    var now = v[0].IsNull ? null : (PsCursor)v[0].AsObject;
                    if (a.Name == "ISOPEN") return SqlValue.Bool(now?.Rows != null);
                    if (now?.Rows == null) throw Ps.Error(1001);
                    return a.Name == "ROWCOUNT" ? SqlValue.Int(now.At) : now.Found is not { } found ? SqlValue.Null : SqlValue.Bool(found == (a.Name == "FOUND"));
                }, false, true);
            }
            case PsCurrentExpr p:
            {
                var cursor = CursorOf(new ColumnExpr(p.Cursor) { Pos = p.Pos }, scope);
                return new XCall("CURRENT OF", SqlType.VarChar, [cursor], (_, v) =>
                    v[0].IsNull || (PsCursor)v[0].AsObject is not { Rows: not null, Places: { } places, At: > 0 and var at, Found: true } ? throw Ps.Error(1410) : places[at - 1], false, false);
            }
            case PsCastExpr x:
            {
                var to = TypeNamed(x.Type) ?? throw Err.Make("42704", $"\"{string.Join("\".\"", x.Type)}\": invalid datatype", x.Pos).As(902);
                if (x.E is not PsRowsExpr all) return CastOra(Bind(x.E, scope), to, x.Pos);
                if (to.Shape is not { Kind: PsKind.Table or PsKind.Varray } shape) throw Err.Make("42804", "inconsistent datatypes", x.Pos).As(932);
                // The rows of a query, gathered as one value
                var q = Query(all.Query, scope, scope.Ctes);
                var row = new XCol(q.Slot, 0, q.Cols[0].Type, "row");
                var many = shape.Element.Variant == Variant.Row && q.Cols[0].Type.Variant != Variant.Row;
                X one = !many ? AssignedPs(row, shape.Element) : new XCall("ROW", shape.Element, [.. q.Cols.Select((k, i) => AssignedPs(new XCol(q.Slot, i, k.Type, k.Name), shape.Element.Fields![i].Type))], (_, v) => SqlValue.Array((SqlValue[])v.Clone()), strict: false);
                var (key, slot, result) = (NewSlot(), NewSlot(), NewSlot());
                var gather = new Aggregate(q.Op, [], [[]], [new AggCall("COLLECT", [one], to) { Own = () => new OracleCollected(shape, true) }], key, slot);
                return new XSubquery(SubqueryUse.Scalar, new Project(gather, [new XCol(slot, 1, to, "all")], result), result, NewCache(), [], default, to);
            }
            case PsSpreadExpr s: throw Pls(382, "expression is of wrong type", s.Pos);
        }
        return null;
    }

    /// <summary>The state of a cursor, or a variable that holds one.</summary>
    public X CursorOf(Expr e, Scope scope)
    {
        if (e is ColumnExpr c && Look(c.Parts, out var used) is PsCursorDef d && used == c.Parts.Length) return new XVar(PlaceOf(d.Level, d.Slot)!.Value, Cursor, d.Name);
        var x = Bind(e, scope);
        return x.Type.Variant == Variant.Cursor || x is XParam ? x : throw Pls(456, "item is not a cursor", e.Pos);
    }
}

/// <summary>A value that is the same, under another type.</summary>
internal sealed class XTyped : X
{
    private readonly X _e;
    public XTyped(X e, SqlType type) => (_e, Type, Slots, Volatile, HasSubquery) = (e, type, e.Slots, e.Volatile, e.HasSubquery);
    public override SqlValue Eval(Ctx c) => _e.Eval(c);
    public override string ToString() => _e.ToString()!;
}

/// <summary>A conversion that fails whenever it runs.</summary>
internal sealed class XFails : X
{
    private readonly DnpDbException _error;
    public XFails(DnpDbException error, SqlType type) => (_error, Type, Volatile) = (error, type, true);
    public override SqlValue Eval(Ctx c) => throw _error.With(_error.Message);
    public override string ToString() => "error";
}
