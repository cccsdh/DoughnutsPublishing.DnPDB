namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>PSQL of Firebird. Its errors are found when something is defined, and its statements see variables only with a colon.</summary>
internal sealed partial class PsCompiler
{
    private FbProc? _own;
    // The text that is compiled, where it begins, and what errors call the program
    private string _text = "";
    private int _begin;
    private string _shown = "block";

    // ---- What is compiled

    public static FbProgram Program(FbRunStatement s, Root root, SqlType[] types)
    {
        var c = new PsCompiler(root, root.Catalog.Dialect.DefaultSchema, "", root.Catalog.Library, types) { _text = s.Sql, _begin = s.Start };
        c.Enter(new PsLevel(null, null));
        FbProgram made;
        if (s.Block is { } block)
        {
            var level = c._level;
            var p = c.HeadFb(block.Head, null, "block");
            c.BodyFb(p, block);
            made = new FbProgram(p, [], level, true);
        }
        else
        {
            var (proc, args) = c.ProcedureFb(s.Call!);
            made = new FbProgram(proc, args, c._level, false);
        }
        c._root = null!;
        return made;
    }

    private void UnitFb(PsUnitCode code)
    {
        _text = code.Def.Sql;
        try
        {
            switch (code.Def.Parsed)
            {
                case { Routine: { } r }:
                {
                    Enter(new PsLevel(null, null));
                    var p = HeadFb(r.Head, null, $"{(r.Head.IsFunction ? "function" : "procedure")} '{r.Name}'");
                    p.Suspends = r.Head.Suspends;
                    code.Thing = p;
                    BodyFb(p, r);
                    break;
                }
                case { Trigger: { } g }: TriggerFb(code, g); break;
                case { Package: { } s }: PackageFb(code, s); break;
            }
        }
        catch (DnpDbException ex) { code.Error = ex; }
        _root = null!;
    }

    private void PackageFb(PsUnitCode code, PsPackage spec)
    {
        Enter(new PsLevel(null, null), null, spec.Name);
        code.Thing = _scope;
        foreach (var d in spec.Declarations) Put(Declared((PsRoutine)d), d.Pos);
        _scope.Public = [.. _scope.Names.Keys];
        if (code.BodyDef == null) return;
        _text = code.BodyDef.Sql;
        try
        {
            var all = code.BodyDef.Parsed.Package!.Declarations.Cast<PsRoutine>().ToList();
            // Those of the body can call each other whatever their order
            foreach (var r in all.Where(r => r.Body == null)) Put(Declared(r), r.Pos);
            foreach (var r in all.Where(r => r.Body != null))
            {
                if (_scope.Names.GetValueOrDefault(KeyFb(r.Head.IsFunction, r.Name)) is not FbProc known) { Put(Declared(r), r.Pos); continue; }
                if (known.Body != null) throw Err.Make("42710", $"{r.Name} is defined twice in package {spec.Name}", r.Pos);
                if (known.Head.Parameters.Count != r.Head.Parameters.Count || known.Head.Parameters.Zip(r.Head.Parameters).Any(p => p.First.Name != p.Second.Name || p.First.Mode != p.Second.Mode || p.First.Type.Known != p.Second.Type.Known && p.First.Type.Known!.Wanted == null))
                    throw Err.Make("42809", $"{r.Name} has a signature mismatch on package body {spec.Name}", r.Pos);
                if (r.Head.Parameters.Exists(p => p.Default != null)) throw Err.Make("42809", $"Default values for parameters are allowed only in the header of package {spec.Name}", r.Pos);
                known.Suspends = r.Head.Suspends;
            }
            foreach (var r in all.Where(r => r.Body != null)) BodyFb((FbProc)_scope.Names[KeyFb(r.Head.IsFunction, r.Name)], r);
            if (_scope.Names.Values.OfType<FbProc>().FirstOrDefault(p => p.Body == null) is { } missing) throw Err.Make("42704", $"{missing.Name} in the header of package {spec.Name} has no body");
        }
        catch (DnpDbException ex) { code.BodyError = ex; }

        FbProc Declared(PsRoutine r)
        {
            var p = HeadFb(r.Head, null, $"{(r.Head.IsFunction ? "function" : "procedure")} '{spec.Name}.{r.Name}'");
            p.Suspends = r.Head.Suspends;
            return p;
        }
        void Put(FbProc p, int position)
        {
            if (!_scope.Names.TryAdd(KeyFb(p.Head.IsFunction, p.Name), p)) throw Err.Make("42710", $"{p.Name} is declared twice in package {spec.Name}", position);
        }
    }

    public static string KeyFb(bool function, string name) => (function ? "\0f:" : "\0p:") + name;

    private void TriggerFb(PsUnitCode code, PsTrigger g)
    {
        Enter(new PsLevel(null, null));
        _shown = $"trigger '{g.Name}'";
        var row = code.Def.On is { } on ? RowOf(new ObjectName(null, on.Name), 0) : SqlType.Null;
        var made = new PsTriggerCode(g, _level) { Row = row };
        if (code.Def.On is { } its && _root.Catalog.Find(its.Schema, its.Name) is TableDef t) _computed = [.. t.Columns.Where(x => x.Generated != null).Select(x => x.Name)];
        // In the order of the constants of PsTriggerCode
        foreach (var name in new[] { "NEW", "OLD" })
        {
            var slot = _level.Count++;
            if (row.Fields == null || (name == "NEW" ? g.Events == TriggerEvent.Delete : g.Events == TriggerEvent.Insert)) continue;
            _scope.Names[name] = new PsVar(name, _level, slot, row) { Given = name == "OLD" || g.Time == TriggerTime.After };
        }
        foreach (var name in new[] { "INSERTING", "UPDATING", "DELETING" }) _scope.Names["\0" + name] = new PsVar(name, _level, _level.Count++, SqlType.Boolean) { Given = true };
        _level.Count++;
        made.Parts.Add((g.Time, true, BlockFb(g.Body!, true)));
        code.Trigger = made;
    }

    // ---- Heads and bodies

    private SqlType TypeFb(PsType t)
    {
        try { return _level.Binder.KnownFb(t.Known!); }
        catch (DnpDbException ex) when (ex.SqlState == "42704") { throw Err.Make("42704", ex.Message, t.Pos).As(336397265); }
    }

    private FbProc HeadFb(PsHead h, PsLevel? parent, string shown)
    {
        var before = (_level, _scope);
        var level = new PsLevel(parent, null);
        Enter(level, _scope, h.Name);
        var given = h.Parameters.Where(a => a.Mode == ParameterMode.In).SkipWhile(a => a.Default == null).FirstOrDefault(a => a.Default == null);
        if (given != null) throw Err.Make("42000", "can not define a not null column with NULL as default value; defaults must be last", given.Pos).As(h.IsFunction ? 336397260 : 336397265);
        var returns = h.Returns == null ? null : TypeFb(h.Returns);
        var all = h.Parameters.ConvertAll(a =>
        {
            var type = TypeFb(a.Type);
            var made = new FbPlace(a.Name, type, a.NotNull, _level.Count++) { Source = a.Source };
            // The defaults know nothing of the program
            made.Default = a.Default != null ? Fitting(a.Default, made) : a.NotNull && type.Domain == null ? null : DefaultOf(type);
            if (!_scope.Names.TryAdd(a.Name, new PsVar(a.Name, _level, made.Slot, type) { NotNull = a.NotNull })) throw Err.Make("42710", $"duplicate specification of {a.Name}", a.Pos).As(335544569);
            return (a.Mode, Place: made, HasDefault: a.Default != null || made.Default != null);
        });
        var outs = all.Where(a => a.Mode == ParameterMode.Out).Select(a => a.Place).ToArray();
        var p = new FbProc(h.Name, shown)
        {
            Head = h, Returns = returns, Level = level, Parent = parent, Outs = outs, Ins = [.. all.Where(a => a.Mode == ParameterMode.In).Select(a => a.Place)],
            Cols = Array.ConvertAll(outs, o => new Col(o.Name, o.Type with { Domain = null }, !o.NotNull))
        };
        _scopes[p] = _scope;
        (_level, _scope) = before;
        return p;
    }

    private readonly Dictionary<FbProc, PsScope> _scopes = [];

    private X? DefaultOf(SqlType type) => type.Domain == null ? null : DomainRules.Of(type.Domain, _root).Default;

    private void BodyFb(FbProc p, PsRoutine r)
    {
        var before = (_level, _scope, _own, _handlers, _shown);
        var loops = _loops.ToArray();
        _loops.Clear();
        (_level, _scope, _own, _handlers, _shown) = (p.Level, _scopes[p], p, 0, p.Shown);
        p.Suspends = r.Head.Suspends;
        // Found while its own body is read, so that it can call itself
        p.Body = static _ => Flow.Next;
        try { p.Body = BlockFb(r.Body!, true); }
        finally
        {
            _loops.AddRange(loops);
            (_level, _scope, _own, _handlers, _shown) = before;
        }
    }

    private void DeclareFb(List<PsDeclaration> all, List<Act> acts)
    {
        foreach (var d in all)
        {
            switch (d)
            {
                case PsVariable v:
                {
                    var type = TypeFb(v.Type);
                    var place = new FbPlace(v.Name, type, v.NotNull, _level.Count++);
                    var value = v.Default == null ? DefaultOf(type) : Fitting(v.Default, place);
                    Put(v.Name, new PsVar(v.Name, _level, place.Slot, type) { NotNull = v.NotNull }, v.Pos);
                    if (value != null) acts.Add(Placed(f => { f.Values[place.Slot] = f.Eval(value); return Flow.Next; }, v.Pos));
                    break;
                }
                case PsCursorDeclaration c:
                {
                    var cursor = new FbCursor(c.Name, _level, _level.Count++);
                    Put("\0c:" + c.Name, cursor, c.Pos);
                    Keyed(cursor, c.Query!);
                    break;
                }
                case PsRoutine r:
                {
                    var key = KeyFb(r.Head.IsFunction, r.Name);
                    if (_scope.Names.GetValueOrDefault(key) is not FbProc p)
                    {
                        p = HeadFb(r.Head, _level, $"sub {(r.Head.IsFunction ? "function" : "procedure")} '{r.Name}'");
                        p.Suspends = r.Head.Suspends;
                        _scope.Names[key] = p;
                    }
                    else if (p.Body != null) throw Err.Make("42710", $"duplicate specification of {r.Name}", r.Pos).As(335544569);
                    if (r.Body != null) BodyFb(p, r);
                    break;
                }
            }
        }

        void Put(string name, object thing, int position)
        {
            if (_scope.Names.ContainsKey(name)) throw Err.Make("42710", $"duplicate specification of {name.TrimStart('\0')}", position).As(335544569);
            _scope.Names[name] = thing;
        }
    }

    // The rows of a cursor with their places, where they come from one table
    private void Keyed(FbCursor cursor, QueryStatement q)
    {
        Statement? made = null;
        Col[] cols = [];
        if (q.Query.Body is SelectBody { From: [NamedTable t], GroupBy: null, Distinct: false } body)
        {
            made = Named(new QueryStatement(q.Query with { Body = body with { Items = [.. body.Items, new SelectItem(new ColumnExpr([t.Alias ?? t.Name.Name, "RDB$DB_KEY"]), "RDB$DB_KEY", false, null, t.Pos)] } }) { Writes = q.Writes });
            try { cols = Plan.Make(made, _root, _schema, [], false).Cols; cursor.IsKeyed = true; }
            catch (DnpDbException) { made = null; }
        }
        made ??= Named(new QueryStatement(q.Query) { Writes = q.Writes });
        if (!cursor.IsKeyed) cols = Plan.Make(made, _root, _schema, [], false).Cols;
        (cursor.Query, cursor.Cols) = (made, cursor.IsKeyed ? cols[..^1] : cols);
    }

    // ---- Expressions

    private X ValueFb(Expr e)
    {
        var x = _level.Binder.Bind(e, Bind());
        return TakesNumbers(e) ? new XWrites(x) : x;
    }

    private X ConditionFb(Expr e)
    {
        _level.Binder.Next(_scope);
        var x = _level.Binder.Condition(e, new Scope(null, null) { Place = "PSQL", IsProgram = true }, "PSQL");
        return TakesNumbers(e) ? new XWrites(x) : x;
    }

    private X Fitting(Expr e, FbPlace to) => _level.Binder.AssignedFb(ValueFb(e), to.Type, to.NotNull, to.Name);

    /// <summary>What can be assigned to: a variable, or a column of NEW.</summary>
    private sealed record TargetFb(PsPlace Place, FbPlace To, int Field)
    {
        public void Set(PsFrame f, in SqlValue v)
        {
            var values = Place.Frame(f.Ctx).Values;
            if (Field < 0) values[Place.Slot] = v; else ((SqlValue[])values[Place.Slot].AsArray)[Field] = v;
        }
    }

    // The columns of a trigger's table that it cannot set
    private HashSet<string> _computed = [];

    private TargetFb TargetOf(Expr e)
    {
        Bind();
        var c = (ColumnExpr)e;
        var name = c.Parts[0][1..];
        if (_level.Binder.VariableFb(name) is not { } v || v.Type.Variant == Variant.Row != (c.Parts.Length == 2)) throw Err.Make("42703", $"Column unknown {string.Join('.', c.Parts).TrimStart(':')}", e.Pos);
        var place = _level.Binder.PlaceFb(v);
        if (v.Given || c.Parts.Length == 2 && _computed.Contains(c.Name)) throw Err.Make("42809", $"attempted update of read-only column {string.Join('.', c.Parts).TrimStart(':')}", e.Pos).As(335544359);
        if (c.Parts.Length == 1) return new TargetFb(place, new FbPlace(name, v.Type, v.NotNull, v.Slot), -1);
        var at = Array.FindIndex(v.Type.Fields!, f => f.Name == c.Name);
        return at >= 0 ? new TargetFb(place, new FbPlace(c.Name, v.Type.Fields![at].Type with { Domain = null }, false, v.Slot), at) : throw Err.Make("42703", $"Column unknown {name}.{c.Name}", e.Pos);
    }

    /// <summary>Where a row goes, whose types are perhaps known only when it comes.</summary>
    private sealed class IntoFb(TargetFb[] targets)
    {
        private Tuple<Col[], X[]>? _known;
        public int Count => targets.Length;

        public X[] Ready(Col[] cols, Binder b)
        {
            if (cols.Length != targets.Length) throw FirebirdErrors.Wrong("count of column list and variable list do not match");
            X[] how = [.. cols.Select((c, i) => b.AssignedFb(new XIn(c.Type), targets[i].To.Type, targets[i].To.NotNull, targets[i].To.Name))];
            _known = Tuple.Create(cols, how);
            return how;
        }

        public void Put(PsFrame f, Col[] cols, SqlValue[] row)
        {
            var how = _known is { } k && (ReferenceEquals(k.Item1, cols) || k.Item1.Select(x => x.Type).SequenceEqual(cols.Select(x => x.Type))) ? k.Item2
                : Ready(cols, new Binder(f.Ctx.Root, f.Run.Session.Dialect.DefaultSchema, [], false));
            for (var i = 0; i < targets.Length; i++)
            {
                f.Ctx.In = row[i];
                targets[i].Set(f, f.Eval(how[i]));
            }
        }
    }

    private IntoFb Targets(List<Expr> into) => new([.. into.Select(TargetOf)]);

    // ---- Statements

    // Says in an error where it came from, once for each program that it goes through
    private Act Placed(Act act, int position)
    {
        var where = Where(position);
        return f =>
        {
            try { return act(f); }
            catch (DnpDbException ex) when (ex.TracedTo != f) { throw Traced(ex, f, where); }
        };
    }

    private string Where(int position)
    {
        var at = Math.Clamp(position, _begin, Math.Max(_begin, _text.Length));
        var before = _text.AsSpan(_begin, at - _begin);
        return $"At {_shown} line: {before.Count('\n') + 1}, col: {before.Length - before.LastIndexOf('\n')}";
    }

    private static DnpDbException Traced(DnpDbException ex, PsFrame f, string where)
    {
        ex = FirebirdErrors.Translated(ex);
        ex.TracedTo = f;
        ex.Traces.Add((where, 0));
        return ex;
    }

    private Act ListFb(List<PsNode> nodes, bool guarded = false)
    {
        var acts = nodes.ConvertAll(n => { _guarded = guarded; return StatementFb(n); }).ToArray();
        var places = nodes.ConvertAll(n => n is PsBlock ? null : Where(n.Pos)).ToArray();
        var changes = nodes.ConvertAll(n => guarded && n is not (PsLoop or FbForRows or FbSuspend or PsExit or PsNull or FbRaise or FbFetch or PsReturn { Value: null })).ToArray();
        return f =>
        {
            for (var i = 0; i < acts.Length; i++)
            {
                // What a statement did before it failed is undone, but not what was before it
                var back = changes[i] ? f.Run.Session.Here(f.Run) : null;
                try
                {
                    var flow = acts[i](f);
                    if (flow != Flow.Next) return flow;
                }
                catch (DnpDbException ex)
                {
                    back?.Invoke();
                    if (ex.TracedTo == f || places[i] == null) throw;
                    throw Traced(ex, f, places[i]!);
                }
            }
            return Flow.Next;
        };
    }

    private Act BlockFb(PsBlock b, bool ofRoutine = false)
    {
        var acts = new List<Act>();
        if (ofRoutine) DeclareFb(b.Declarations, acts);
        var body = ListFb(b.Body, b.Handlers.Count > 0);
        if (b.Handlers.Count > 0) body = HandledFb(body, b.Handlers);
        if (acts.Count == 0) return body;
        var all = acts.ToArray();
        return f =>
        {
            foreach (var a in all) a(f);
            return body(f);
        };
    }

    private Act HandledFb(Act body, List<PsHandler> handlers)
    {
        _handlers++;
        var all = handlers.ConvertAll(h => (Names: h.Names.ConvertAll(n =>
        {
            if (n[0] == "EXCEPTION" && _root.Catalog.Duck('X', _schema, n[1]) == null) throw Err.Make("HY000", $"invalid EXCEPTION name {n[1]}", h.Pos).As(335544343);
            return (Kind: n[0], Name: n.Length > 1 ? n[1] : "", Number: n[0] == "GDSCODE" ? FirebirdErrors.Codes.GetValueOrDefault(n[1].ToLowerInvariant()) : n[0] == "SQLCODE" ? int.Parse(n[1]) : 0);
        }), Body: ListFb(h.Body)));
        _handlers--;
        return f =>
        {
            try { return body(f); }
            catch (DnpDbException ex) when (Handler(ex) >= 0)
            {
                var before = f.Run.Failed;
                f.Run.Failed = FirebirdErrors.Translated(ex);
                try { return all[Handler(ex)].Body(f); }
                finally { f.Run.Failed = before; }
            }
        };

        int Handler(DnpDbException ex)
        {
            // Nothing can hold up a cancellation
            if (ex.SqlState == "57014") return -1;
            var (code, sql, state) = FirebirdErrors.InPsql(FirebirdErrors.Translated(ex));
            return all.FindIndex(h => h.Names.Exists(n => n.Kind switch
            {
                "ANY" => true, "GDSCODE" => n.Number == code, "SQLCODE" => n.Number == sql, "SQLSTATE" => n.Name == state, _ => ex.Thrown?.Name == n.Name
            }));
        }
    }

    private Act StatementFb(PsNode node)
    {
        switch (node)
        {
            case PsNull: return static _ => Flow.Next;
            case PsBlock b: return BlockFb(b);
            case PsAssign a:
            {
                var target = TargetOf(a.Target);
                var value = Fitting(a.Value, target.To);
                if (target is { Field: < 0, Place: { Hops: 0, Slot: var slot } }) return f => { f.Values[slot] = f.Eval(value); return Flow.Next; };
                return f => { target.Set(f, f.Eval(value)); return Flow.Next; };
            }
            case PsIf i:
            {
                var (condition, then, other) = (ConditionFb(i.Branches[0].Condition), ListFb(i.Branches[0].Then), i.Else == null ? null : ListFb(i.Else));
                return f => f.Eval(condition).IsTrue ? then(f) : other?.Invoke(f) ?? Flow.Next;
            }
            case PsLoop l:
            {
                var condition = ConditionFb(l.While!);
                var mark = new Mark(l.Label);
                var body = LoopFb(mark, l.Body, _guarded);
                return f =>
                {
                    while (f.Eval(condition).IsTrue)
                    {
                        f.Run.Tick();
                        var flow = body(f);
                        if (Leaves(ref flow, f, mark)) return flow;
                    }
                    return Flow.Next;
                };
            }
            case FbForRows l: return ForFb(l);
            case PsExit e:
            {
                var at = e.Label == null ? _loops.Count - 1 : _loops.FindLastIndex(l => l.Label == e.Label);
                if (at < 0) throw FirebirdErrors.Wrong(e.Label == null ? $"Token unknown {(e.Again ? "CONTINUE" : "LEAVE")} outside of a loop" : $"Invalid label {e.Label}", e.Pos);
                var (mark, flow) = (_loops[at], e.Again ? Flow.Continue : Flow.Exit);
                return f => { f.Target = mark; return flow; };
            }
            case PsReturn { Value: null }: return static _ => Flow.Return;
            case PsReturn r:
            {
                if (_own?.Returns == null) throw FirebirdErrors.Wrong("RETURN with a value can only stand in a function", r.Pos);
                var value = Fitting(r.Value, new FbPlace("RETURN", _own.Returns, _own.Head.ReturnsValue, -1));
                return f => { f.Returned = f.Eval(value); return Flow.Return; };
            }
            case FbSuspend s:
            {
                if (_own == null || _own.Returns != null) throw FirebirdErrors.Wrong("SUSPEND can only stand in a procedure or block", s.Pos);
                var own = _own;
                if (own.Outs.Length == 0) throw FirebirdErrors.Wrong("SUSPEND could not be used without RETURNS clause in PROCEDURE or EXECUTE BLOCK", s.Pos);
                return f =>
                {
                    f.Run.Tick();
                    f.Rows!.Add(own.Out(f));
                    return f.Rows.Count >= f.Most ? Flow.Return : Flow.Next;
                };
            }
            case FbRaise r: return RaiseFb(r);
            case FbCall c:
            {
                var (proc, args) = ProcedureFb(c);
                var into = c.Into == null ? null : Targets(c.Into);
                if ((into?.Count ?? 0) != proc.Outs.Length) throw FirebirdErrors.Wrong($"Output parameter mismatch for procedure {proc.Name}", c.Pos);
                into?.Ready(proc.Cols, _level.Binder);
                var outer = proc.Parent == null ? (PsPlace?)null : _level.Binder.PlaceFb(proc.Parent, 0);
                return f =>
                {
                    var given = Array.ConvertAll(args, f.Eval);
                    var made = proc.One(f.Run, outer?.Frame(f.Ctx), given);
                    into?.Put(f, proc.Cols, made);
                    f.Touched = 0;
                    return Flow.Next;
                };
            }
            case FbAlone a:
            {
                var body = ListFb([a.Body]);
                return f =>
                {
                    var flow = Flow.Next;
                    f.Run.Session.Alone(f.Run, run =>
                    {
                        // The same variables in another transaction
                        var own = new PsFrame(f, run) { Rows = f.Rows, Most = f.Most };
                        run.Failed = f.Run.Failed;
                        flow = body(own);
                        (f.Returned, f.Target, f.Touched) = (own.Returned, own.Target, own.Touched);
                        run.Session.Commit();
                        f.Run.Changed += run.Changed;
                        return SqlValue.Null;
                    });
                    return flow;
                };
            }
            case FbOpen o:
            {
                var (cursor, place) = CursorFb(o.Cursor, o.Pos);
                if (!o.Opens) return f => { place.Frame(f.Ctx).Values[place.Slot] = SqlValue.Null; return Flow.Next; };
                var query = cursor.Query ?? throw FirebirdErrors.Wrong($"Cursor {o.Cursor} belongs to a loop and cannot be opened", o.Pos);
                return f => { place.Frame(f.Ctx).Values[place.Slot] = SqlValue.Object(new FbRows(f.Run.Session.StepFb(query, f, int.MaxValue).Rows)); return Flow.Next; };
            }
            case FbFetch t:
            {
                var (cursor, place) = CursorFb(t.Cursor, t.Pos);
                var into = t.Into == null ? null : Targets(t.Into);
                into?.Ready(cursor.Cols, _level.Binder);
                var by = t.By == null ? null : _level.Binder.ToFb(ValueFb(t.By), SqlType.BigInt);
                return f =>
                {
                    var rows = Opened(place.Frame(f.Ctx).Values[place.Slot], cursor.Name);
                    var found = rows.Move(t.Direction, by == null ? 0 : f.Eval(by) is { IsNull: false } n ? n.Bits : 0);
                    f.Touched = found ? 1 : 0;
                    if (found) into?.Put(f, cursor.Cols, rows.Current);
                    return Flow.Next;
                };
            }
            case PsSql s: return SqlFb(s);
            case FbExecute e:
            {
                var run = DynamicFb(e);
                var into = e.Into == null ? null : Targets(e.Into);
                return f =>
                {
                    var made = run(f, into == null ? int.MaxValue : 2);
                    f.Touched = 0;
                    if (into == null) return Flow.Next;
                    if (made.Cols?.Length != into.Count) throw Err.Make("42000", "Output parameters mismatch").As(335544928);
                    PutOne(f, into, made.Cols, made.Rows);
                    return Flow.Next;
                };
            }
        }
        throw Err.Internal(node.GetType().Name);
    }

    public static FbRows Opened(in SqlValue v, string name) => v.IsNull ? throw Err.Make("24000", $"Attempt to fetch from an unopened cursor {name}").As(335544834) : (FbRows)v.AsObject;

    private (FbCursor, PsPlace) CursorFb(string name, int position)
    {
        Bind();
        var c = _level.Binder.FindCursorFb(name) ?? throw FirebirdErrors.Wrong($"Cursor {name} is not found in the current context", position);
        return (c, _level.Binder.PlaceFb(c.Level, c.Slot));
    }

    // Whether the block of the statement that is compiled has handlers
    private bool _guarded;

    private Act LoopFb(Mark mark, List<PsNode> body, bool guarded)
    {
        _loops.Add(mark);
        try
        {
            var all = ListFb(body);
            if (!guarded) return all;
            // Only the round that failed is undone
            return f =>
            {
                var back = f.Run.Session.Here(f.Run);
                try { return all(f); }
                catch (DnpDbException) { back?.Invoke(); throw; }
            };
        }
        finally { _loops.RemoveAt(_loops.Count - 1); }
    }

    private static void PutOne(PsFrame f, IntoFb into, Col[] cols, List<SqlValue[]> rows)
    {
        if (rows.Count > 1) throw Err.Make("21000", "multiple rows in singleton select");
        // Without a row, the variables stay as they are
        if (rows.Count == 1) into.Put(f, cols, rows[0]);
    }

    private Act SqlFb(PsSql s)
    {
        var made = Named(s.Statement);
        var cols = Plan.Make(made, _root, _schema, [], false).Cols;
        var into = s.Into == null ? null : Targets(s.Into);
        into?.Ready(cols, _level.Binder);
        var changes = made is ChangeStatement;
        return f =>
        {
            f.Touched = 0;
            var (count, given, rows) = f.Run.Session.StepFb(made, f, changes ? int.MaxValue : 2);
            f.Touched = count;
            if (changes) f.Run.Changed += count;
            if (into != null) PutOne(f, into, given!, rows);
            return Flow.Next;
        };
    }

    private Act RaiseFb(FbRaise r)
    {
        if (r.Name == null)
        {
            if (_handlers == 0) return static f => f.Run.Failed is { } ex ? throw ex : Flow.Next;
            return static f => throw f.Run.Failed!;
        }
        if (_root.Catalog.Duck('X', _schema, r.Name) == null) throw Err.Make("HY000", $"invalid EXCEPTION name {r.Name}", r.Pos).As(335544343);
        var (name, message, values) = (r.Name, r.Message == null ? null : _level.Binder.ToFb(ValueFb(r.Message), SqlType.VarChar), r.Using.ConvertAll(u => _level.Binder.ToFb(ValueFb(u), SqlType.VarChar)));
        return f =>
        {
            var all = f.Ctx.Root.Catalog.Ducks('X').ToList();
            var at = all.FindIndex(x => x.Name == name);
            var text = message == null ? at < 0 ? "" : all[at].Sql : f.Eval(message) is { IsNull: false } t ? t.AsString : "";
            for (var i = values.Count; i > 0; i--) text = text.Replace($"@{i}", f.Eval(values[i - 1]) is { IsNull: false } v ? v.AsString : "*** null ***");
            var ex = Err.Make("HY000", $"{name}\n{text}").As(at + 1);
            (ex.Thrown, ex.IsSettled) = (new PsRaisable(name) { Number = at + 1 }, true);
            throw ex;
        };
    }

    // The procedure that is called, and the values for it
    private (FbProc, X[]) ProcedureFb(FbCall c)
    {
        Bind();
        var p = _level.Binder.FindFb(false, c.Package, c.Name) ?? throw Err.Make("42883", $"Procedure unknown {(c.Package == null ? "" : c.Package + ".")}{c.Name}", c.Pos);
        return (p, _level.Binder.GivenFb(p, c.Args.ConvertAll(ValueFb), c.Pos));
    }

    private Act ForFb(FbForRows l)
    {
        var guarded = _guarded;
        Func<PsFrame, (int Count, Col[]? Cols, List<SqlValue[]> Rows)> run;
        var cursor = new FbCursor(l.Cursor ?? "", _level, _level.Count++);
        if (l.Source is FbExecute e) { var made = DynamicFb(e); run = f => made(f, int.MaxValue); }
        else
        {
            var q = (QueryStatement)((PsSql)l.Source).Statement;
            if (l.Cursor != null) Keyed(cursor, q);
            else
            {
                cursor.Query = Named(q);
                cursor.Cols = Plan.Make(cursor.Query, _root, _schema, [], false).Cols;
            }
            var query = cursor.Query!;
            run = f => f.Run.Session.StepFb(query, f, int.MaxValue);
        }
        var into = l.Into == null ? null : Targets(l.Into);
        if (l.Source is not FbExecute) into?.Ready(cursor.Cols, _level.Binder);
        var (slot, known) = (cursor.Slot, l.Source is FbExecute ? null : cursor.Cols);
        // Its name is known in the loop alone, and it cannot be opened there
        cursor.Query = null;
        var outer = _scope;
        _scope = new PsScope(outer, _level, null, _library);
        if (l.Cursor != null) _scope.Names["\0c:" + l.Cursor] = cursor;
        var mark = new Mark(l.Label);
        var body = LoopFb(mark, l.Body, guarded);
        _scope = outer;
        return f =>
        {
            var made = run(f);
            var rows = new FbRows(made.Rows);
            f.Values[slot] = SqlValue.Object(rows);
            try
            {
                while (rows.Move("NEXT", 0))
                {
                    f.Run.Tick();
                    f.Touched = rows.At + 1;
                    into?.Put(f, known ?? made.Cols!, rows.Current);
                    var flow = body(f);
                    if (Leaves(ref flow, f, mark)) return flow;
                }
                f.Touched = rows.Rows.Count;
                return Flow.Next;
            }
            finally { f.Values[slot] = SqlValue.Null; }
        };
    }

    private Func<PsFrame, int, (int Count, Col[]? Cols, List<SqlValue[]> Rows)> DynamicFb(FbExecute e)
    {
        var text = _level.Binder.ToFb(ValueFb(e.Text), SqlType.VarChar);
        var given = e.Using.ConvertAll(u => (u.Name, Value: ValueFb(u.Value)));
        if (given.Exists(g => g.Name == null) && given.Exists(g => g.Name != null)) throw FirebirdErrors.Wrong("Named and positional parameters cannot be mixed in EXECUTE STATEMENT", e.Pos);
        var (names, types) = (given.Exists(g => g.Name != null) ? given.ConvertAll(g => g.Name!) : null, given.Select(g => g.Value.Type).ToArray());
        return (f, limit) =>
        {
            var sql = f.Eval(text);
            if (sql.IsNull) throw FirebirdErrors.Wrong("Statement text in EXECUTE STATEMENT is NULL");
            return f.Run.Session.DynamicFb(sql.AsString, names, [.. given.Select(g => f.Eval(g.Value))], types, f, limit, e.Alone);
        };
    }
}
