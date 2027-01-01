namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>A block of a client, ready to run.</summary>
internal sealed record PsCode(PsLevel Level, Act Run, bool Autonomous);

/// <summary>Finds out what the names in PL/SQL mean, and turns statements into acts.</summary>
internal sealed partial class PsCompiler
{
    private sealed record Mark(string? Label);

    private Root _root;
    private readonly string _schema, _owner;
    private readonly PsLibrary _library;
    private readonly SqlType[] _types;
    private PsLevel _level = null!;
    private PsScope _scope = null!;
    private readonly List<Mark> _loops = [];
    private int _handlers;
    private PsProc? _proc;
    // Those that are declared, whose bodies may still come
    private readonly Dictionary<PsProc, PsScope> _heads = [];
    private bool _inBody;

    public PsCompiler(Root root, string schema, string owner, PsLibrary library, SqlType[] types) => (_root, _schema, _owner, _library, _types) = (root, schema, owner, library, types);

    private static DnpDbException Pls(int number, string message, int position) => Err.Make("42601", $"PLS-{number:00000}: {message}", position).As(6550);

    // An error of a statement of SQL is one of the program here
    private static DnpDbException Wrapped(DnpDbException ex, int position)
    {
        if (ex.SqlState == "0A000" || ex.Number is >= 4082 and <= 4085) return ex;
        if (ex.Number == 6550) return ex.Position >= 0 || position < 0 ? ex : Err.Make(ex.SqlState, ex.Message, position).As(6550);
        return Err.Make("42601", $"PL/SQL: ORA-{OracleErrors.Translated(ex).Number:00000}: {ex.Message}", ex.Position >= 0 ? ex.Position : position).As(6550);
    }

    private T At<T>(int position, Func<T> make)
    {
        try { return make(); }
        catch (DnpDbException ex) { throw Wrapped(ex, position); }
    }

    // ---- What is compiled

    public static PsCode Block(PsBlock block, Root root, string schema, SqlType[] types)
    {
        var c = new PsCompiler(root, schema, "__anonymous_block", root.Catalog.Library, types);
        c.Enter(new PsLevel(null, null));
        var run = c.BlockOf(block, null);
        c._root = null!;
        return new PsCode(c._level, run, block.Autonomous);
    }

    /// <summary>The functions of WITH FUNCTION.</summary>
    public static PsScope Locals(List<PsDeclaration> all, Root root, string schema)
    {
        var c = new PsCompiler(root, schema, "__with", root.Catalog.Library, []);
        c.Enter(new PsLevel(null, null));
        c.Declare(all, []);
        c._root = null!;
        return c._scope;
    }

    private void Enter(PsLevel level, PsScope? parent = null, string? label = null)
    {
        (_level, _scope) = (level, new PsScope(parent, level, label, _library));
        level.Binder ??= new Binder(_root, _schema, _types, false);
    }

    public void Unit(PsUnitCode code)
    {
        if (_root.Catalog.Dialect.Firebird) { UnitFb(code); return; }
        PsUnit unit;
        try { unit = code.Def.Parsed; }
        catch (DnpDbException ex) { code.Error = Wrapped(ex, 0); return; }
        try
        {
            switch (unit)
            {
                case { Routine: { } r }:
                {
                    Enter(new PsLevel(null, null));
                    var p = Head(r.Head, null);
                    code.Thing = new List<PsProc> { p };
                    Body(p, r);
                    break;
                }
                case { Type: { } t }: Enter(new PsLevel(null, null)); code.Thing = TypeOf(t.Type, t.IsObject); break;
                case { Trigger: { } g }: code.Trigger = Trigger(g, code.Def); break;
                case { Package: { } s }: Package(code, s); break;
            }
        }
        catch (DnpDbException ex) { code.Error = Wrapped(ex, 0); }
        _root = null!;
    }

    private void Package(PsUnitCode code, PsPackage spec)
    {
        code.Level = new PsLevel(null, code);
        Enter(code.Level, null, spec.Name);
        code.Thing = _scope;
        Declare(spec.Declarations, code.Start);
        _scope.Public = [.. _scope.Names.Keys];
        if (code.BodyDef == null) return;
        try
        {
            var body = code.BodyDef.Parsed.Package!;
            _inBody = true;
            Declare(body.Declarations, code.Start);
            if (_heads.Keys.FirstOrDefault(p => p.Body == null) is { } missing) throw Pls(323, $"subprogram or cursor '{missing.Name}' is declared in a package specification and must be defined in the package body", missing.Head!.Pos);
            if (body.Start != null) code.Start.Add(Guarded(ListOf(body.Start), body.Handlers));
        }
        catch (DnpDbException ex) { code.BodyError = Wrapped(ex, 0); }
    }

    private PsTriggerCode Trigger(PsTrigger g, UnitDef def)
    {
        Enter(new PsLevel(null, null));
        var row = def.On is { } on ? RowOf(new ObjectName(on.Schema, on.Name), 0) : SqlType.Null;
        var code = new PsTriggerCode(g, _level) { Row = row };
        var each = g.Row || g.Parts.Exists(p => p.Row);
        // In the order of the constants of PsTriggerCode
        var before = g.Time == TriggerTime.Before || g.Parts.Exists(p => p is { Row: true, Time: TriggerTime.Before });
        foreach (var name in new[] { ":NEW", ":OLD" })
            _scope.Names[name] = new PsVar(name, _level, _level.Count++, row) { Given = name == ":OLD" || !before && g.Time != TriggerTime.InsteadOf || g.Events == TriggerEvent.Delete };
        foreach (var name in new[] { "INSERTING", "UPDATING", "DELETING" }) _scope.Names[name] = new PsVar(name, _level, _level.Count++, SqlType.Boolean) { Given = true };
        _level.Count++;
        if (g.When != null)
        {
            // Without the colon there
            (_scope.Names[g.New], _scope.Names[g.Old]) = (_scope.Names[":NEW"], _scope.Names[":OLD"]);
            code.When = Condition(g.When);
            _scope.Names.Remove(g.New);
            _scope.Names.Remove(g.Old);
        }
        if (g.Compound == null)
        {
            code.Autonomous = g.Body!.Autonomous;
            code.Parts.Add((g.Time, g.Row, Checked(g.Body, g.Row, g.Time)));
            return code;
        }
        Declare(g.Compound, code.Start);
        foreach (var (time, rows, body) in g.Parts) code.Parts.Add((time, rows, Checked(body, rows, time)));
        return code;

        Act Checked(PsBlock body, bool rows, TriggerTime time)
        {
            var (made, old) = (_scope.Names[":NEW"], _scope.Names[":OLD"]);
            // Without rows there is no :NEW, and after the change it is too late to set it
            if (!rows) { _scope.Names.Remove(":NEW"); _scope.Names.Remove(":OLD"); }
            else if (time == TriggerTime.After) _scope.Names[":NEW"] = (PsVar)made with { Given = true };
            try { return BlockOf(body, null); }
            catch (DnpDbException ex) when (ex.Message.Contains("':NEW'") || ex.Message.Contains("':OLD'"))
            {
                throw rows ? ex.Message.Contains("':OLD'") ? Err.Make("42601", "cannot change OLD values for this trigger type", ex.Position).As(4085) : g.Events == TriggerEvent.Delete ? ex : Err.Make("42601", "cannot change NEW values for this trigger type", ex.Position).As(4084)
                    : Err.Make("42601", "NEW or OLD references not allowed in table level triggers", ex.Position).As(4082);
            }
            finally { (_scope.Names[":NEW"], _scope.Names[":OLD"]) = (made, old); }
        }
    }

    // ---- Types

    private SqlType TypeOf(PsType t, bool ofVariable = false) => At(t.Pos, () =>
    {
        if (t.Known != null) return t.Known;
        Bind();
        if (t.Percent == "ROWTYPE")
            return _level.Binder.Named(t.Name) switch
            {
                PsCursorDef c => c.Row, PsVar { Type.Variant: Variant.Cursor } => throw Err.Unsupported("%ROWTYPE of a variable for a cursor", t.Pos),
                _ => t.Name.Length > 2 ? throw Unknown() : RowOf(new ObjectName(t.Name.Length == 2 ? t.Name[0] : null, t.Name[^1]), t.Pos)
            };
        if (t.Percent == "TYPE")
        {
            if (_level.Binder.Named(t.Name) is PsVar v) return v.Type;
            // A field of a record, or a column
            if (t.Name.Length > 1 && _level.Binder.Named(t.Name[..^1]) is PsVar { Type.Variant: Variant.Row } r) return Field(r.Type);
            if (t.Name.Length is < 2 or > 3) throw Unknown();
            return Field(RowOf(new ObjectName(t.Name.Length == 3 ? t.Name[0] : null, t.Name[^2]), t.Pos));
        }
        return _level.Binder.TypeNamed(t.Name) ?? (t.Name.Length == 1 || t.Name is ["SYS" or "STANDARD", _] ? Binder.Special(t.Name[^1]) : null) ?? throw Unknown();

        DnpDbException Unknown() => Pls(201, $"identifier '{string.Join('.', t.Name)}' must be declared", t.Pos);
        SqlType Field(SqlType row) => Array.Find(row.Fields!, f => f.Name == t.Name[^1])?.Type ?? throw Pls(302, $"component '{t.Name[^1]}' must be declared", t.Pos);
    });

    // The columns of a table or view as a record
    private SqlType RowOf(ObjectName table, int position)
    {
        var all = new SelectBody { Items = [new SelectItem(null, null, true, null, position)], From = [new NamedTable(table, null, null) { Pos = position }] };
        try { return Row(Plan.Make(new QueryStatement(new Query(all)), _root, _schema, [], false).Cols); }
        catch (DnpDbException ex) when (OracleErrors.Translated(ex).Number == 942) { throw Pls(201, $"identifier '{table}' must be declared", position); }
    }

    private static SqlType Row(Col[] cols) => new(SqlTypeCode.Array) { Variant = Variant.Row, Fields = Array.ConvertAll(cols, c => new Col(c.Name, c.Type, true)) };

    private SqlType TypeOf(PsTypeDeclaration t, bool isObject = false)
    {
        var name = isObject || t.Pos < 0 ? _owner : $"{_owner}.{t.Name}:{t.Pos}";
        switch (t.Kind)
        {
            case PsTypeDeclaration.Subtype:
            {
                var of = TypeOf(t.Of!);
                if (t.Range is not { } range) return of;
                if (Value(range.Low, SqlType.Number) is XConst { Value: { IsNull: false } low } && Value(range.High, SqlType.Number) is XConst { Value: { IsNull: false } high })
                    return of with { Domain = Binder.RangeName((long)low.AsDecimal, (long)high.AsDecimal, t.NotNull) };
                throw Pls(103, "Encountered a range that is not constant", t.Pos);
            }
            case PsTypeDeclaration.Cursor: return Binder.Cursor;
            case PsTypeDeclaration.Record:
            {
                var fields = t.Fields.ConvertAll(f => (Col: new Col(f.Name, TypeOf(f.Type), !f.NotNull), f.Default, f.Pos));
                if (fields.GroupBy(f => f.Col.Name).FirstOrDefault(g => g.Count() > 1) is { } twice) throw Pls(410, $"duplicate fields in RECORD, TABLE or argument list are not permitted: {twice.Key}", t.Pos);
                var shape = new PsShape(name, PsKind.Record) { IsObject = isObject };
                shape.Defaults = [.. fields.Select(f => f.Default == null ? null : Value(f.Default, f.Col.Type))];
                return new SqlType(SqlTypeCode.Array) { Variant = Variant.Row, Fields = [.. fields.Select(f => f.Col)], Shape = shape };
            }
            default:
            {
                var element = TypeOf(t.Of!);
                var shape = new PsShape(name, t.Kind switch { PsTypeDeclaration.Table => PsKind.Table, PsTypeDeclaration.Varray => PsKind.Varray, _ => PsKind.Indexed })
                {
                    Limit = t.Kind == PsTypeDeclaration.Varray ? t.Limit : int.MaxValue, Element = element, ElementNotNull = t.NotNull, Key = t.Key == null ? OracleText.Whole : TypeOf(t.Key)
                };
                return new SqlType(SqlTypeCode.Array) { Variant = Variant.Collection, Element = element, Shape = shape };
            }
        }
    }

    // ---- Expressions

    private Scope Bind()
    {
        _level.Binder.Next(_scope);
        return new Scope(null, null) { Place = "PL/SQL", IsProgram = true };
    }

    private X Value(Expr e) => At(e.Pos, () =>
    {
        X x;
        try { x = _level.Binder.Bind(e, Bind()); }
        // What a constant cannot be converted to is found when it runs
        catch (DnpDbException ex) when (ex.Number is 1722 or 1426 or 1476 or 1861 or 1843 or 1858) { return new XFails(ex, SqlType.VarChar); }
        if (x.HasSubquery) throw Pls(405, "subquery not allowed in this context", e.Pos);
        return TakesNumbers(e) ? new XLocked(x) : x;
    });
    private X Value(Expr e, SqlType to) => Value(e) is var x ? At(e.Pos, () => _level.Binder.AssignedPs(x, to)) : null!;

    private static bool TakesNumbers(Expr e) => e is NextValueExpr || e.Kids.Any(k => k != null && TakesNumbers(k));

    private X Condition(Expr e) => Value(e) is { Type: { Code: SqlTypeCode.Boolean } or { IsNull: true } } x ? x : throw Pls(382, "expression is of wrong type", e.Pos);
    private X Whole(Expr e) => At(e.Pos, () => _level.Binder.AssignedPs(Value(e), Binder.Special("PLS_INTEGER")!));
    private PsTarget Target(Expr e) => At(e.Pos, () => _level.Binder.Target(e, Bind()));

    // ---- Declarations

    private void Name(string name, object thing, int position)
    {
        if (_scope.Names.TryGetValue(name, out var other))
        {
            if (other is List<PsProc> all && thing is List<PsProc> more) { all.AddRange(more); return; }
            throw Pls(371, $"at most one declaration for '{name}' is permitted", position);
        }
        _scope.Names[name] = thing;
    }

    private void Declare(List<PsDeclaration> all, List<Act> acts)
    {
        foreach (var d in all)
        {
            switch (d)
            {
                case PsVariable v:
                {
                    var type = TypeOf(v.Type, true);
                    var value = v.Default == null ? null : Value(v.Default, type);
                    var made = new PsVar(v.Name, _level, _level.Count++, type) { Constant = v.Constant, NotNull = v.NotNull };
                    Name(v.Name, made, v.Pos);
                    var (slot, strict, line) = (made.Slot, v.NotNull, v.Pos);
                    if (value == null && type.Shape == null && type.Variant != Variant.Row) acts.Add(f => { f.Values[slot] = SqlValue.Null; return Flow.Next; });
                    else if (value == null) acts.Add(f => { f.Values[slot] = Ps.Begin(type, f.Ctx); return Flow.Next; });
                    else acts.Add(Traced(f =>
                    {
                        var x = f.Eval(value);
                        f.Values[slot] = strict && x.IsNull ? throw Ps.Error(6502, "PL/SQL: value or conversion error") : x;
                        return Flow.Next;
                    }, line));
                    break;
                }
                case PsException e: Name(e.Name, new PsRaisable($"{_owner}.{e.Name}:{e.Pos}"), e.Pos); break;
                case PsExceptionNumber n:
                    if (_scope.Names.GetValueOrDefault(n.Name) is not PsRaisable named) throw Pls(109, $"unknown exception name '{n.Name}' in PRAGMA EXCEPTION_INIT", n.Pos);
                    named.Number = n.Number == 100 ? 1403 : Math.Abs(n.Number);
                    break;
                case PsTypeDeclaration t:
                    Name(t.Name, TypeOf(t), t.Pos);
                    break;
                case PsCursorDeclaration c: CursorOf(c, acts); break;
                case PsRoutine r:
                {
                    var p = _scope.Names.GetValueOrDefault(r.Name) is List<PsProc> known ? known.Find(k => k.Body == null && _heads.ContainsKey(k) && Alike(k.Head!, r.Head)) : null;
                    if (p == null)
                    {
                        p = Head(r.Head, _level);
                        p.IsPrivate = _owner != "__with" && (_inBody || _level.Package == null);
                        Name(r.Name, new List<PsProc> { p }, r.Pos);
                    }
                    if (r.Body != null) Body(p, r);
                    break;
                }
            }
        }

        static bool Alike(PsHead a, PsHead b) => a.IsFunction == b.IsFunction && a.Parameters.Count == b.Parameters.Count && a.Parameters.Zip(b.Parameters).All(p => p.First.Name == p.Second.Name
            && p.First.Mode == p.Second.Mode && p.First.Type.Known?.Code == p.Second.Type.Known?.Code && string.Join('.', p.First.Type.Name) == string.Join('.', p.Second.Type.Name));
    }

    private void CursorOf(PsCursorDeclaration c, List<Act> acts)
    {
        var def = _scope.Names.GetValueOrDefault(c.Name) as PsCursorDef;
        if (def == null || def.Query != null)
        {
            Name(c.Name, def = new PsCursorDef(c.Name, _level, _level.Count++), c.Pos);
            var slot = def.Slot;
            acts.Add(f => { f.Values[slot] = SqlValue.Object(new PsCursor()); return Flow.Next; });
            if (c.Returns != null) def.Row = TypeOf(c.Returns);
        }
        if (c.Query == null) return;
        var outer = _scope;
        _scope = new PsScope(outer, _level, c.Name, _library);
        def.Arguments = [.. c.Parameters.Select(Argument)];
        var (query, cols) = Rows(c.Query);
        (def.Query, def.Locks, def.Row) = (query, c.Query.Locks, Row(cols));
        _scope = outer;
    }

    private PsArgument Argument(PsParameter p)
    {
        var type = TypeOf(p.Type);
        var made = new PsArgument(p.Name, p.Mode, type) { Slot = _level.Count++, Optional = p.Default != null, Default = p.Default == null ? null : Value(p.Default, type) };
        Name(p.Name, new PsVar(p.Name, _level, made.Slot, type) { Given = p.Mode == ParameterMode.In }, p.Pos);
        return made;
    }

    /// <summary>A procedure or function that is built in.</summary>
    public static PsProc Native(string package, PsHead h, Func<PsRun, SqlValue[], SqlValue> run)
    {
        var root = Root.Empty(Dialect.OracleServer);
        var c = new PsCompiler(root, "MAIN", package, root.Catalog.Library, []);
        c.Enter(new PsLevel(null, null));
        var arguments = h.Parameters.Select(c.Argument).ToArray();
        return new PsProc(h.Name, package) { Head = h, Arguments = arguments, Returns = h.Returns == null ? null : c.TypeOf(h.Returns), Level = c._level, Native = run };
    }

    private PsProc Head(PsHead h, PsLevel? parent)
    {
        var before = (_level, _scope);
        Enter(new PsLevel(parent, null), parent == null ? null : _scope, h.Name);
        var arguments = h.Parameters.Select(Argument).ToArray();
        var p = new PsProc(h.Name, _owner)
        {
            Head = h, Arguments = arguments, Returns = h.Returns == null ? null : TypeOf(h.Returns), Level = _level, Parent = parent, Pipelined = h.Pipelined, Deterministic = h.Deterministic
        };
        if (h.Pipelined && p.Returns is not { Variant: Variant.Collection }) throw Pls(630, "pipelined functions must have a supported collection return type", h.Pos);
        _heads[p] = _scope;
        (_level, _scope) = before;
        return p;
    }

    private void Body(PsProc p, PsRoutine r)
    {
        var before = (_level, _scope, _proc, _handlers);
        var loops = _loops.ToArray();
        _loops.Clear();
        (_level, _scope, _proc, _handlers) = (p.Level, _heads[p], p, 0);
        p.Autonomous = r.Autonomous;
        // Found while its own body is read, so that it can call itself
        p.Body = _ => Flow.Next;
        try { p.Body = BlockOf(r.Body!, null, true); }
        finally
        {
            _loops.AddRange(loops);
            (_level, _scope, _proc, _handlers) = before;
        }
    }

    // ---- Statements

    private Act BlockOf(PsBlock b, string? label, bool ofRoutine = false)
    {
        var outer = _scope;
        _scope = new PsScope(outer, _level, b.Label ?? label, _library);
        var acts = new List<Act>();
        Declare(b.Declarations, acts);
        var body = Guarded(ListOf(b.Body), b.Handlers);
        _scope = outer;
        if (acts.Count == 0) return body;
        var all = acts.ToArray();
        return f =>
        {
            foreach (var a in all) a(f);
            return body(f);
        };
    }

    private Act Guarded(Act body, List<PsHandler> handlers)
    {
        if (handlers.Count == 0) return body;
        _handlers++;
        var all = handlers.Select(h => (Names: h.Names.Select(n => Raisable(n, h.Pos)).ToArray(), h.Others, Body: ListOf(h.Body))).ToArray();
        _handlers--;
        return f =>
        {
            var run = f.Run;
            run.Guards++;
            try { return body(f); }
            catch (DnpDbException ex) when (Handler(ex) >= 0)
            {
                var i = Handler(ex);
                var before = run.Failed;
                run.Failed = OracleErrors.Translated(ex);
                run.Guards--;
                try { return all[i].Body(f); }
                finally
                {
                    run.Failed = before;
                    run.Guards++;
                }
            }
            finally { run.Guards--; }
        };

        int Handler(DnpDbException ex)
        {
            // Nothing can hold up a cancellation
            if (ex.SqlState == "57014") return -1;
            var number = OracleErrors.Translated(ex).Number;
            return Array.FindIndex(all, h => h.Others || Array.Exists(h.Names, n => ex.Thrown is { Number: 0 } own ? own.Equals(n) : n.Number != 0 && (n.Number == number || n.Number == 1403 && number == 100)));
        }
    }

    private PsRaisable Raisable(string[] name, int position)
    {
        Bind();
        if (At(position, () => _level.Binder.Named(name)) is PsRaisable own) return own;
        return name.Length <= 2 && Ps.Predefined.TryGetValue(name[^1], out var number) ? new PsRaisable(name[^1]) { Number = number } : throw Pls(201, $"identifier '{string.Join('.', name)}' must be declared", position);
    }

    // Remembers where an error came through, for FORMAT_ERROR_BACKTRACE
    private Act Traced(Act act, int position)
    {
        var owner = _owner;
        return f =>
        {
            try { return act(f); }
            catch (DnpDbException ex) when (Note(ex, f, owner, position)) { throw; }
        };
    }

    private static bool Note(DnpDbException ex, PsFrame f, string owner, int position)
    {
        if (ReferenceEquals(ex.TracedTo, f)) return false;
        ex.TracedTo = f;
        ex.Traces.Add((owner, position));
        return false;
    }

    private Act ListOf(List<PsNode> nodes)
    {
        var acts = new Act[nodes.Count];
        var positions = new int[nodes.Count];
        Dictionary<string, int>? labels = null;
        for (var i = 0; i < acts.Length; i++)
        {
            positions[i] = nodes[i].Pos;
            foreach (var l in nodes[i].Labels ?? []) (labels ??= [])[l] = i;
            acts[i] = StatementOf(nodes[i]);
        }
        var owner = _owner;
        return f =>
        {
            var i = 0;
            try
            {
                while (i < acts.Length)
                {
                    var flow = acts[i](f);
                    if (flow == Flow.Next) { i++; continue; }
                    if (flow != Flow.Goto || labels == null || !labels.TryGetValue((string)f.Target!, out var to)) return flow;
                    i = to;
                }
                return Flow.Next;
            }
            catch (DnpDbException ex) when (Note(ex, f, owner, positions[i])) { throw; }
        };
    }

    private Act StatementOf(PsNode node)
    {
        switch (node)
        {
            case PsNull: return static _ => Flow.Next;
            case PsBlock b: return BlockOf(b, b.Label);
            case PsAssign a: return Assign(a);
            case PsCall c: return Call(c);
            case PsIf i: return If(i);
            case PsLoop l:
            {
                var condition = l.While == null ? null : Condition(l.While);
                var mark = new Mark(l.Label);
                var body = Loop(mark, l.Body);
                return f =>
                {
                    while (condition == null || f.Eval(condition).IsTrue)
                    {
                        f.Run.Tick();
                        var flow = body(f);
                        if (Leaves(ref flow, f, mark)) return flow;
                    }
                    return Flow.Next;
                };
            }
            case PsFor l: return For(l);
            case PsForRows l: return ForRows(l);
            case PsForAll l: return ForAll(l);
            case PsForEach l: return ForEach(l);
            case PsExit e:
            {
                var at = e.Label == null ? _loops.Count - 1 : _loops.FindLastIndex(l => l.Label == e.Label);
                if (at < 0) throw e.Label == null ? Pls(376, "illegal EXIT/CONTINUE statement; it must appear inside a loop", e.Pos) : Pls(201, $"identifier '{e.Label}' must be declared", e.Pos);
                var (mark, flow, when) = (_loops[at], e.Again ? Flow.Continue : Flow.Exit, e.When == null ? null : Condition(e.When));
                return f =>
                {
                    if (when != null && !f.Eval(when).IsTrue) return Flow.Next;
                    f.Target = mark;
                    return flow;
                };
            }
            case PsGoto g: return f => { f.Run.Tick(); f.Target = g.Label; return Flow.Goto; };
            case PsReturn r:
            {
                if (r.Value == null) return _proc is { Returns: not null, Pipelined: false } ? throw Pls(503, "RETURN <value> statement is required for this return from function", r.Pos) : static _ => Flow.Return;
                if (_proc?.Returns == null) throw _proc == null ? Pls(372, "In a procedure, RETURN statement cannot contain an expression", r.Pos) : Pls(372, "In a procedure, RETURN statement cannot contain an expression", r.Pos);
                if (_proc.Pipelined) throw Pls(633, "RETURN statement in a pipelined function cannot contain an expression", r.Pos);
                var value = Value(r.Value, _proc.Returns);
                return f => { f.Returned = f.Eval(value); return Flow.Return; };
            }
            case PsRaise { Name: null } r:
                if (_handlers == 0) throw Pls(367, "a RAISE statement with no exception name must be inside an exception handler", r.Pos);
                return f => throw f.Run.Failed!;
            case PsRaise r:
            {
                var e = Raisable(r.Name, r.Pos);
                return _ => throw Ps.Raised(e);
            }
            case PsPipe p:
            {
                if (_proc is not { Pipelined: true }) throw Pls(629, "PIPE statement cannot be used in non-pipelined functions", p.Pos);
                var value = Value(p.Row, _proc.Returns!.Shape!.Element);
                return f => { f.Run.Tick(); f.Piped!.Add(f.Eval(value)); return Flow.Next; };
            }
            case PsSql s: return Sql(s);
            case PsExecute e: return Execute(e);
            case PsOpen o: return Open(o);
            case PsFetch t: return Fetch(t);
            case PsClose c:
            {
                var cursor = Cursor(c.Cursor);
                return f => { (Held(f, cursor) ?? throw Ps.Error(1001)).Close(); return Flow.Next; };
            }
        }
        throw Err.Internal(node.GetType().Name);
    }

    private Act Loop(Mark mark, List<PsNode> body)
    {
        _loops.Add(mark);
        try { return ListOf(body); }
        finally { _loops.RemoveAt(_loops.Count - 1); }
    }

    // Whether a loop ends, and with what
    private static bool Leaves(ref Flow flow, PsFrame f, Mark mark)
    {
        if (flow == Flow.Next) return false;
        if (flow is Flow.Return or Flow.Goto || !ReferenceEquals(f.Target, mark)) return true;
        if (flow == Flow.Continue) return false;
        flow = Flow.Next;
        return true;
    }

    private Act Assign(PsAssign a)
    {
        var target = Target(a.Target);
        var value = Value(a.Value, target.Type);
        if (target.NotNull && value is XConst { Value.IsNull: true }) throw Pls(382, "expression is of wrong type", a.Value.Pos);
        if (target is { Parameter: < 0, Path.Length: 0, NotNull: false, Place: { Hops: 0, Package: null, Slot: var slot } }) return f => { f.Values[slot] = f.Eval(value); return Flow.Next; };
        return f => { target.Set(f, f.Eval(value)); return Flow.Next; };
    }

    private Act If(PsIf i)
    {
        if (i.Operand is { } operand)
        {
            // Its value is taken once
            var type = Value(operand);
            var slot = new PsVar("", _level, _level.Count++, type.Type);
            var name = "\0" + slot.Slot;
            _scope.Names[name] = slot;
            var of = i.Branches.ConvertAll(b => (Condition(new BinaryExpr(BinOp.Eq, new ColumnExpr([name]) { Pos = b.Condition.Pos }, b.Condition) { Pos = b.Condition.Pos }), ListOf(b.Then)));
            var choose = Choose([.. of], i.Else == null ? null : ListOf(i.Else), true);
            return f => { f.Values[slot.Slot] = f.Eval(type); return choose(f); };
        }
        return Choose([.. i.Branches.Select(b => (Condition(b.Condition), ListOf(b.Then)))], i.Else == null ? null : ListOf(i.Else), i.Complete);

        static Act Choose((X Condition, Act Then)[] all, Act? other, bool complete) => f =>
        {
            foreach (var (condition, then) in all) if (f.Eval(condition).IsTrue) return then(f);
            return other != null ? other(f) : complete ? throw Ps.Error(6592) : Flow.Next;
        };
    }

    // FOR i IN 1 .. 10 BY 2, 20, VALUES OF c
    private Act ForEach(PsForEach l)
    {
        var whole = Binder.Special("PLS_INTEGER")!;
        var controls = l.Controls.ConvertAll(k =>
        {
            var of = k.Walk is PsWalk.Values or PsWalk.Indices or PsWalk.Pairs ? Value(k.From) : null;
            if (of != null && of.Type.Variant != Variant.Collection) throw Pls(382, "expression is of wrong type", k.From.Pos);
            return (Control: k, Of: of);
        });
        // What the variable is, if the loop does not say so, the first control does
        var (walk, shape) = (controls[0].Control.Walk, controls[0].Of?.Type.Shape);
        var type = l.Type != null ? TypeOf(l.Type) : walk switch { PsWalk.Values => shape!.Element, PsWalk.Indices or PsWalk.Pairs => shape!.Kind == PsKind.Indexed ? shape.Key : whole, _ => whole };
        if (l.Second != null != (walk == PsWalk.Pairs)) throw Pls(103, "Encountered the wrong number of variables for this loop", l.Pos);
        var made = controls.ConvertAll(c => (c.Control, c.Of, From: c.Of == null ? Value(c.Control.From, type) : null, To: c.Control.To == null ? null : Value(c.Control.To, type), By: c.Control.By == null ? null : Value(c.Control.By, SqlType.Number)));
        var outer = _scope;
        _scope = new PsScope(outer, _level, l.Label, _library);
        var slot = _level.Count++;
        _scope.Names[l.Name] = new PsVar(l.Name, _level, slot, type) { Given = true };
        var second = _level.Count++;
        if (l.Second != null) _scope.Names[l.Second] = new PsVar(l.Second, _level, second, shape!.Element) { Given = true };
        var tests = controls.ConvertAll(c => (While: c.Control.While == null ? null : Condition(c.Control.While), When: c.Control.When == null ? null : Condition(c.Control.When)));
        var mark = new Mark(l.Label);
        var body = Loop(mark, l.Body);
        _scope = outer;
        return f =>
        {
            for (var n = 0; n < made.Count; n++)
            {
                foreach (var (key, value) in Walk(f, made[n]))
                {
                    f.Run.Tick();
                    (f.Values[slot], f.Values[second]) = (key, value);
                    if (tests[n].While is { } goes && !f.Eval(goes).IsTrue) break;
                    if (tests[n].When is { } wanted && !f.Eval(wanted).IsTrue) continue;
                    var flow = body(f);
                    if (Leaves(ref flow, f, mark)) return flow;
                }
            }
            return Flow.Next;
        };

        static IEnumerable<(SqlValue, SqlValue)> Walk(PsFrame f, (PsControl Control, X? Of, X? From, X? To, X? By) c)
        {
            if (c.Of != null)
            {
                var given = f.Eval(c.Of);
                if (given.IsNull) throw Ps.Error(6531);
                IEnumerable<KeyValuePair<SqlValue, SqlValue>> items = ((PsTable)given.AsObject).Items.ToList();
                if (c.Control.Reverse) items = items.Reverse();
                foreach (var (k, v) in items) yield return c.Control.Walk == PsWalk.Values ? (v, SqlValue.Null) : (k, v);
                yield break;
            }
            var from = f.Eval(c.From!);
            if (c.To == null) { yield return (from, SqlValue.Null); yield break; }
            var (to, by) = (f.Eval(c.To), c.By == null ? SqlValue.Int(1) : f.Eval(c.By));
            if (from.IsNull || to.IsNull || by.IsNull || by.AsDecimal <= 0) throw Ps.Error(6502, "PL/SQL: value or conversion error");
            var (low, high, step) = (from.AsDecimal, to.AsDecimal, by.AsDecimal);
            if (c.Control.Reverse) for (var i = high; i >= low; i -= step) yield return (SqlValue.Dec(i), SqlValue.Null);
            else for (var i = low; i <= high; i += step) yield return (SqlValue.Dec(i), SqlValue.Null);
        }
    }

    private Act For(PsFor l)
    {
        var (from, to) = (Whole(l.From), Whole(l.To));
        var outer = _scope;
        _scope = new PsScope(outer, _level, l.Label, _library);
        var slot = _level.Count++;
        _scope.Names[l.Name] = new PsVar(l.Name, _level, slot, Binder.Special("PLS_INTEGER")!) { Given = true };
        var mark = new Mark(l.Label);
        var body = Loop(mark, l.Body);
        _scope = outer;
        var reverse = l.Reverse;
        return f =>
        {
            var (a, b) = (f.Eval(from), f.Eval(to));
            if (a.IsNull || b.IsNull) throw Ps.Error(6502, "PL/SQL: value or conversion error");
            var (low, high) = ((long)a.AsDecimal, (long)b.AsDecimal);
            for (var i = reverse ? high : low; reverse ? i >= low : i <= high; i += reverse ? -1 : 1)
            {
                f.Run.Tick();
                f.Values[slot] = SqlValue.Int(i);
                var flow = body(f);
                if (Leaves(ref flow, f, mark)) return flow;
            }
            return Flow.Next;
        };
    }

    private Act Call(PsCall c)
    {
        var e = c.Call;
        var (path, args, names) = e switch
        {
            ColumnExpr n => (n.Parts, [], null), FunctionExpr f => (f.Path ?? [f.Name], f.Args, f.Names),
            FieldExpr => ([], [], null), PsIndexExpr x => ([], x.Args, null), _ => throw Pls(103, "Encountered an expression when expecting a statement", c.Pos)
        };
        if (path is ["RAISE_APPLICATION_ERROR"] or ["DBMS_STANDARD", "RAISE_APPLICATION_ERROR"]) return Raise(args, c.Pos);
        var scope = Bind();
        var b = _level.Binder;
        var thing = path.Length == 0 ? null : At(c.Pos, () => b.Named(path));
        if (thing is List<PsProc> all)
        {
            var site = At(c.Pos, () => b.Site(all, args, names, scope, path[^1], c.Pos, false));
            return f => { f.Ctx.Root = f.Run.Outer?.Root ?? f.Run.Session.Seen; f.Eval(new XDo(site)); return Flow.Next; };
        }
        // t.EXTEND, t.TRIM(2) and t.DELETE
        var method = path.Length > 1 ? path[^1] : e is FieldExpr k ? k.Name : e is PsIndexExpr { E: FieldExpr m } ? m.Name : null;
        if (method is "EXTEND" or "TRIM" or "DELETE")
        {
            var of = path.Length > 1 ? new ColumnExpr(path[..^1]) { Pos = c.Pos } : e is FieldExpr k2 ? k2.E : ((FieldExpr)((PsIndexExpr)e).E).E;
            if (Value(of) is { Type: { Variant: Variant.Collection, Shape: { } shape } } table) return Change(table, shape, method, args, c.Pos);
        }
        if (thing != null) throw Pls(221, $"'{path[^1]}' is not a procedure or is undefined", c.Pos);
        if (path.Length == 0) throw Pls(221, "this is not a procedure or is undefined", c.Pos);
        // A function of SQL alone
        if (path.Length == 1)
        {
            var known = false;
            try { b.Bind(e, scope); known = true; }
            catch (DnpDbException ex) when (ex.Number is 904 or 6550 || ex.SqlState is "42883" or "42703") { }
            catch (DnpDbException) { known = true; }
            if (known) throw Pls(221, $"'{path[0]}' is not a procedure or is undefined", c.Pos);
        }
        throw Pls(201, $"identifier '{string.Join('.', path)}' must be declared", c.Pos);
    }

    private Act Raise(List<Expr> args, int position)
    {
        if (args.Count is < 2 or > 3) throw Pls(306, "wrong number or types of arguments in call to 'RAISE_APPLICATION_ERROR'", position);
        var (number, text, keeps) = (Value(args[0], SqlType.Number), Value(args[1], SqlType.VarChar), args.Count == 3 ? Condition(args[2]) : null);
        return f =>
        {
            var (n, t) = (f.Eval(number), f.Eval(text));
            var code = n.IsNull ? 0 : -(int)n.AsDecimal;
            if (code is < 20000 or > 20999) throw Ps.Error(21000, $"error number argument to raise_application_error of {-code} is out of range");
            var said = $"ORA-{code}: {(t.IsNull ? "" : t.AsString)}";
            if (keeps != null && f.Eval(keeps).IsTrue && f.Run.Failed is { } before) said += "\n" + Ps.Message(before);
            throw Ps.Error(code, said);
        };
    }

    private Act Change(X table, PsShape shape, string method, List<Expr> args, int position)
    {
        if (shape.Kind == PsKind.Indexed && method != "DELETE" || shape.Kind == PsKind.Varray && method == "DELETE" && args.Count > 0 || args.Count > (method == "TRIM" ? 1 : 2))
            throw Pls(306, $"wrong number or types of arguments in call to '{method}'", position);
        var keys = args.ConvertAll(a => method == "DELETE" ? _level.Binder.KeyFor(Value(a), shape) : Whole(a));
        return f =>
        {
            var v = f.Eval(table);
            if (v.IsNull) throw Ps.Error(6531);
            var t = (PsTable)v.AsObject;
            var k = keys.ConvertAll(f.Eval);
            switch (method)
            {
                case "EXTEND": t.Extend(k.Count == 0 ? 1 : (int)k[0].AsDecimal, k.Count < 2 ? Ps.Begin(shape.Element, f.Ctx) : t.Get(SqlValue.Int((long)k[1].AsDecimal))); break;
                case "TRIM": t.Trim(k.Count == 0 ? 1 : (int)k[0].AsDecimal); break;
                default: if (k.Count == 0) t.Clear(); else t.Delete(k[0], k[^1]); break;
            }
            return Flow.Next;
        };
    }
}

/// <summary>A call of a procedure, as an expression without a value.</summary>
internal sealed class XDo : X
{
    private readonly PsCallSite _site;
    public XDo(PsCallSite site) => (_site, Volatile) = (site, true);
    public override SqlValue Eval(Ctx c) => _site.Call(c);
    public override string ToString() => "call";
}

/// <summary>An expression that takes numbers out of a sequence, for which nobody else may write.</summary>
internal sealed class XLocked : X
{
    private readonly X _e;
    public XLocked(X e) => (_e, Type, Volatile) = (e, e.Type, true);
    public override SqlValue Eval(Ctx c)
    {
        c.Session.Hold(c);
        return _e.Eval(c);
    }
    public override string ToString() => _e.ToString()!;
}
