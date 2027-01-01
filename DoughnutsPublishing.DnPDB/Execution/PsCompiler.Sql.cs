namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Statements of SQL in PL/SQL, and cursors.</summary>
internal sealed partial class PsCompiler
{
    /// <summary>Where rows go: into variables, one record, or whole collections.</summary>
    private sealed class Into(PsTarget[] targets, bool bulk)
    {
        // How the columns of the last rows are converted, since the same come again
        private Tuple<Col[], PsConversion[], bool>? _known;
        public bool Bulk => bulk;

        /// <summary>Whether rows with these columns fit. Where they are known only later, the run says so.</summary>
        public bool Fits(Col[] cols) => IsWhole(cols) || targets.Length == cols.Length;

        private SqlType Of(int i) => bulk ? targets[i].Type.Shape!.Element : targets[i].Type;
        private bool IsWhole(Col[] cols) => targets.Length == 1 && Of(0) is { Variant: Variant.Row, Fields: { } fields } && !(cols is [{ Type.Variant: Variant.Row }]) && fields.Length == cols.Length;

        private (Col[], PsConversion[] How, bool Whole) How(Col[] cols)
        {
            if (_known is { } k && ReferenceEquals(k.Item1, cols)) return (k.Item1, k.Item2, k.Item3);
            if (!Fits(cols)) throw Ps.Error(targets.Length < cols.Length ? 913 : 947, targets.Length < cols.Length ? "too many values" : "not enough values");
            var whole = IsWhole(cols);
            var how = cols.Select((c, i) => PsConversion.Of(c.Type, whole ? Of(0).Fields![i].Type : Of(i))).ToArray();
            _known = Tuple.Create(cols, how, whole);
            return (cols, how, whole);
        }

        public void Put(PsFrame f, Col[] cols, SqlValue[] row)
        {
            var (_, how, whole) = How(cols);
            if (whole) { targets[0].Set(f, SqlValue.Array([.. how.Select((h, i) => f.Convert(h, row[i]))])); return; }
            for (var i = 0; i < targets.Length; i++) targets[i].Set(f, f.Convert(how[i], row[i]));
        }

        public void PutAll(PsFrame f, Col[] cols, List<SqlValue[]> rows)
        {
            var (_, how, whole) = How(cols);
            for (var i = 0; i < targets.Length; i++)
            {
                var (at, table) = (i, new PsTable(targets[i].Type.Shape!));
                foreach (var row in rows)
                {
                    if (table.Size >= table.Shape.Limit) throw Ps.Error(22165, $"given index [{table.Size + 1}] must be in the range of [1] to [{table.Shape.Limit}]");
                    var v = whole ? SqlValue.Array([.. how.Select((h, k) => f.Convert(h, row[k]))]) : f.Convert(how[at], row[at]);
                    table.Items.Add(SqlValue.Int(++table.Size), v);
                }
                targets[i].Set(f, SqlValue.Object(table));
            }
        }
    }

    private Into TargetsOf(List<Expr> into, bool bulk, int position)
    {
        var all = into.ConvertAll(Target);
        if (bulk && all.Exists(t => t.Type.Variant != Variant.Collection)) throw Pls(497, "cannot mix between single row and multi-row (BULK) in INTO list", position);
        if (!bulk && all.Exists(t => t.Type.Variant == Variant.Collection)) throw Pls(642, "local collection types not allowed in SQL statements", position);
        return new Into([.. all], bulk);
    }

    // ---- Statements of SQL

    private T Named<T>(T s) where T : Statement => (T)(Statement)(s with { Scope = _scope });

    // Records stand for several values, whose names are known here
    private Statement Prepared(Statement s)
    {
        switch (s)
        {
            case InsertStatement { Source: { Body: ValuesBody { Rows: [[PsSpreadExpr r]] } } source } i:
                return Named(i with { Source = source with { Body = new ValuesBody([[.. Fields(r).Select(f => f.Value)]]) } });
            case UpdateStatement { Set: [{ Columns: ["\0ROW"], Value: PsSpreadExpr r }] } u:
            {
                var fields = Fields(r);
                var cols = RowOf(u.Table, u.Pos).Fields!;
                if (cols.Length != fields.Count) throw Err.Make("42601", $"PL/SQL: ORA-{(cols.Length < fields.Count ? "00913: too many values" : "00947: not enough values")}", r.Pos).As(6550);
                return Named(u with { Set = [.. cols.Select((c, k) => new Assignment([c.Name], fields[k].Value, u.Pos))] });
            }
            case QueryStatement { Locks: true, Query: { Body: SelectBody { From: [NamedTable t, ..], GroupBy: null, Distinct: false } body } query } q:
                return Named(q with { Query = query with { Body = body with { Items = [.. Starred(body, t), new SelectItem(new ColumnExpr([t.Alias ?? t.Name.Name, "ROWID"]), "ROWID", false, null, t.Pos)] } } });
        }
        return Named(s);

        List<(string Name, Expr Value)> Fields(PsSpreadExpr r) => Value(r.Record).Type is { Variant: Variant.Row, Fields: { } fields } ? [.. fields.Select(f => (f.Name, (Expr)new FieldExpr(r.Record, f.Name) { Pos = r.Pos }))]
            : throw Pls(382, "expression is of wrong type", r.Pos);

        // A single * cannot stand beside others
        static IEnumerable<SelectItem> Starred(SelectBody body, NamedTable t) => body.Items is [{ Star: true, Qualifier: null } star] && body.From.Count == 1 ? [star with { Qualifier = [t.Alias ?? t.Name.Name] }] : body.Items;
    }

    private Plan Planned(Statement s, int position) => At(position, () => Plan.Make(s, _root, _schema, _types, false));

    // The same, or null where it only fails over a value, which happens again when it runs
    private Plan? Tried(Statement s, int position) => At(position, () =>
    {
        try { return Plan.Make(s, _root, _schema, _types, false); }
        catch (DnpDbException ex) when (OracleErrors.Translated(ex).Number is 1722 or 1426 or 1476 or 1861 or 1843 or 1858 or 12899 or 1438) { return null; }
    });

    private (Statement, Col[]) Rows(QueryStatement q)
    {
        var made = Prepared(q);
        var cols = Planned(made, q.Query.Body is SelectBody { Items: [var first, ..] } ? first.Pos : -1).Cols;
        return (made, q.Locks && made is QueryStatement { Query.Body: SelectBody { Items: [.., { Alias: "ROWID" }] } } ? cols[..^1] : cols);
    }

    private Act Sql(PsSql s)
    {
        if (s.Statement is TransactionStatement or SetStatement or NoStatement)
        {
            var plain = s.Statement;
            return f => { f.Run.Session.Step(plain, f, int.MaxValue); return Flow.Next; };
        }
        if (s.Statement is not (QueryStatement or ChangeStatement)) throw Pls(103, "Encountered a statement that only EXECUTE IMMEDIATE can run", s.Pos);
        var made = At(s.Pos, () => Prepared(s.Statement));
        var plan = Tried(made, s.Pos);
        var into = s.Into == null ? null : TargetsOf(s.Into, s.Bulk, s.Pos);
        if (made is QueryStatement && into == null) throw Pls(428, "an INTO clause is expected in this SELECT statement", s.Pos);
        var cols = plan == null ? null : made is QueryStatement { Locks: true } && plan.Cols is [.., { Name: "ROWID" }] ? plan.Cols[..^1] : plan.Cols;
        if (into != null && cols != null && !into.Fits(cols)) throw Err.Make("42601", $"PL/SQL: ORA-{(s.Into!.Count < cols.Length ? "00913: too many values" : "00947: not enough values")}", s.Pos).As(6550);
        var isQuery = made is QueryStatement;
        return f => { Selected(f, f.Run.Session.Step(made, f, isQuery && !s.Bulk ? 2 : int.MaxValue), into, isQuery); return Flow.Next; };
    }

    // What a query or RETURNING gives goes to its places
    private static void Selected(PsFrame f, (int Count, Col[]? Cols, List<SqlValue[]> Rows) made, Into? into, bool isQuery)
    {
        var session = f.Run.Session;
        session.Touched = made.Count;
        if (into == null) return;
        if (into.Bulk) { into.PutAll(f, made.Cols!, made.Rows); return; }
        if (made.Rows.Count > 1 && isQuery) session.Touched = 1;
        if (made.Rows.Count > 1) throw Ps.Error(1422);
        if (made.Rows.Count == 1) into.Put(f, made.Cols!, made.Rows[0]);
        else if (isQuery) throw Ps.Error(1403);
    }

    // ---- EXECUTE IMMEDIATE

    private Act Execute(PsExecute e)
    {
        var text = Value(e.Text, SqlType.VarChar);
        var into = e.Into == null ? null : TargetsOf(e.Into, e.Bulk, e.Pos);
        var returning = e.Returning == null ? null : TargetsOf(e.Returning, e.Bulk, e.Pos);
        var given = e.Using.ConvertAll(u => (u.Mode, Value: Value(u.Value), Target: u.Mode == ParameterMode.In ? null : Target(u.Value)));
        // With RETURNING INTO, the last places are for what comes back
        var back = e.Returning == null ? 0 : e.Returning.Count;
        return f =>
        {
            var sql = f.Eval(text);
            if (sql.IsNull) throw Ps.Error(6535, "statement string in EXECUTE IMMEDIATE is NULL or 0 length");
            var values = given.ConvertAll(g => (g.Mode == ParameterMode.Out ? SqlValue.Null : f.Eval(g.Value), g.Value.Type));
            var session = f.Run.Session;
            var (made, outputs, isQuery) = session.Dynamic(sql.AsString, values, back, f, into == null ? 0 : into.Bulk ? int.MaxValue : 2);
            for (var i = 0; i < given.Count; i++) if (given[i].Target is { } t) t.Set(f, f.Convert(PsConversion.Of(given[i].Value.Type, t.Type), outputs[i]));
            if (isQuery && into == null) { session.Touched = 0; return Flow.Next; }
            Selected(f, made, into ?? returning, into != null);
            return Flow.Next;
        };
    }

    // ---- Cursors

    private X Cursor(Expr e) => At(e.Pos, () => _level.Binder.CursorOf(e, Bind()));

    private static PsCursor? Held(PsFrame f, X cursor) => f.Eval(cursor) is { IsNull: false } v ? (PsCursor)v.AsObject : null;

    // The cursor that a program declares, and what its parameters get
    private (PsCursorDef Def, PsPlace Place, (int Slot, X Value)[] Arguments)? Declared(Expr e)
    {
        var (path, args, names) = e switch { ColumnExpr c => (c.Parts, [], null), FunctionExpr f => (f.Path ?? [f.Name], f.Args, f.Names), _ => ((string[])[], (List<Expr>)[], (List<string?>?)null) };
        if (path.Length == 0) return null;
        Bind();
        if (At(e.Pos, () => _level.Binder.Named(path)) is not PsCursorDef d) return null;
        var values = new List<(int, X)>();
        if (args.Count > d.Arguments.Length) throw Pls(306, $"wrong number or types of arguments in call to '{d.Name}'", e.Pos);
        for (var i = 0; i < d.Arguments.Length; i++)
        {
            var a = d.Arguments[i];
            var at = names?.IndexOf(a.Name) is >= 0 and var k ? k : i < args.Count && names?[i] == null ? i : -1;
            values.Add((a.Slot, at >= 0 ? Value(args[at], a.Type) : a.Default ?? throw Pls(306, $"wrong number or types of arguments in call to '{d.Name}'", e.Pos)));
        }
        return (d, ((XVar)_level.Binder.CursorOf(new ColumnExpr(path) { Pos = e.Pos }, Bind())).Place, [.. values]);
    }

    private static void OpenDeclared(PsFrame f, PsCursorDef d, PsPlace place, (int Slot, X Value)[] arguments)
    {
        var at = place.Frame(f.Ctx);
        var cursor = (PsCursor)at.Values[place.Slot].AsObject;
        if (cursor.Rows != null) throw Ps.Error(6511);
        var values = Array.ConvertAll(arguments, a => f.Eval(a.Value));
        for (var i = 0; i < values.Length; i++) at.Values[arguments[i].Slot] = values[i];
        if (d.Query == null) throw Ps.Error(6508);
        // Its query sees the variables of the place where it is declared
        var made = f.Run.Session.Step(d.Query, ReferenceEquals(at, f) ? f : new PsFrame(at, f.Run), int.MaxValue);
        cursor.Open(made.Cols!, made.Rows, d.Locks && made.Cols is [.., { Name: "ROWID" }]);
    }

    private Act Open(PsOpen o)
    {
        if (o is { Query: null, Text: null })
        {
            if (Declared(o.Cursor) is not var (d, place, arguments)) throw Pls(456, "item is not a cursor", o.Pos);
            return f => { OpenDeclared(f, d, place, arguments); return Flow.Next; };
        }
        var target = Target(o.Cursor);
        if (target.Type is not { Variant: Variant.Cursor } and not { IsNull: true }) throw Pls(382, "expression is of wrong type", o.Pos);
        var now = Value(o.Cursor);
        var (query, text) = (o.Query == null ? null : Rows(o.Query).Item1, o.Text == null ? null : Value(o.Text, SqlType.VarChar));
        var given = o.Using.ConvertAll(Value);
        return f =>
        {
            var held = f.Eval(now) is { Kind: Kind.Object } v ? (PsCursor)v.AsObject : null;
            var session = f.Run.Session;
            var made = query != null ? session.Step(query, f, int.MaxValue) : session.Dynamic(f.Eval(text!) is { IsNull: false } t ? t.AsString : throw Ps.Error(6535, "statement string in OPEN is NULL or 0 length"),
                given.ConvertAll(g => (f.Eval(g), g.Type)), 0, f, int.MaxValue).Made;
            if (made.Cols == null) throw Ps.Error(6539, "target of OPEN must be a query");
            var cursor = held ?? new PsCursor();
            cursor.Open(made.Cols, made.Rows, o.Query is { Locks: true } && made.Cols is [.., { Name: "ROWID" }]);
            if (held == null) target.Set(f, SqlValue.Object(cursor));
            return Flow.Next;
        };
    }

    private Act Fetch(PsFetch t)
    {
        var cursor = Cursor(t.Cursor);
        var into = TargetsOf(t.Into, t.Bulk, t.Pos);
        var limit = t.Limit == null ? null : Whole(t.Limit);
        if (Declared(t.Cursor) is var (d, _, _) && d.Row.Fields is { } fields && !into.Fits(fields)) throw Pls(394, "wrong number of values in the INTO list of a FETCH statement", t.Pos);
        return f =>
        {
            var c = Held(f, cursor) ?? throw Ps.Error(1001);
            if (!t.Bulk)
            {
                if (c.Fetch() is { } row) into.Put(f, c.Cols, row);
                return Flow.Next;
            }
            var rows = c.Opened;
            var most = limit == null ? int.MaxValue : (int)f.Eval(limit).AsDecimal;
            var n = Math.Min(most, rows.Count - c.At);
            into.PutAll(f, c.Cols, rows.GetRange(c.At, n));
            c.At += n;
            c.Found = limit == null ? n > 0 : n == most;
            return Flow.Next;
        };
    }

    private Act ForRows(PsForRows l)
    {
        var (query, cols) = l.Query == null ? (null, null) : Rows(l.Query);
        var declared = l.Cursor == null ? ((PsCursorDef Def, PsPlace Place, (int Slot, X Value)[] Arguments)?)null : Declared(l.Cursor) ?? throw Pls(456, $"item is not a cursor", l.Pos);
        var type = declared is { } known ? known.Def.Row : Row(cols!);
        var outer = _scope;
        _scope = new PsScope(outer, _level, l.Label, _library);
        var slot = _level.Count++;
        _scope.Names[l.Name] = new PsVar(l.Name, _level, slot, type);
        // WHERE CURRENT OF can name the cursor of the loop only if it is declared
        var mark = new Mark(l.Label);
        var body = Loop(mark, l.Body);
        _scope = outer;
        var hides = l.Query is { Locks: true };
        return f =>
        {
            PsCursor cursor;
            if (declared is { } d)
            {
                OpenDeclared(f, d.Def, d.Place, d.Arguments);
                cursor = (PsCursor)d.Place.Frame(f.Ctx).Values[d.Place.Slot].AsObject;
            }
            else
            {
                cursor = new PsCursor();
                var made = f.Run.Session.Step(query!, f, int.MaxValue);
                cursor.Open(made.Cols!, made.Rows, hides && made.Cols is [.., { Name: "ROWID" }]);
            }
            try
            {
                while (cursor.Fetch() is { } row)
                {
                    f.Run.Tick();
                    f.Values[slot] = SqlValue.Array(row);
                    var flow = body(f);
                    if (Leaves(ref flow, f, mark)) return flow;
                    if (cursor.Rows == null) throw Ps.Error(1001);
                }
                return Flow.Next;
            }
            finally { if (cursor.Rows != null) cursor.Close(); }
        };
    }

    // ---- FORALL

    private Act ForAll(PsForAll l)
    {
        var (from, to, of) = (l.From == null ? null : Whole(l.From), l.To == null ? null : Whole(l.To), l.Of == null ? null : Value(l.Of));
        if (of != null && of.Type.Variant != Variant.Collection) throw Pls(382, "expression is of wrong type", l.Pos);
        var outer = _scope;
        _scope = new PsScope(outer, _level, null, _library);
        var slot = _level.Count++;
        _scope.Names[l.Name] = new PsVar(l.Name, _level, slot, Binder.Special("PLS_INTEGER")!) { Given = true };
        // All rows of all rounds come back together
        var gathers = l.Body is PsSql { Into: not null, Bulk: true } or PsExecute { Returning: not null };
        var body = l.Body switch
        {
            PsSql { Statement: ChangeStatement } s => gathers ? null : Sql(s),
            PsExecute e => Execute(e),
            _ => throw Pls(435, "DML statement without BULK In-BIND cannot be used inside FORALL", l.Pos)
        };
        Statement? made = null;
        Into? into = null;
        if (body == null)
        {
            var s = (PsSql)l.Body;
            made = At(s.Pos, () => Prepared(s.Statement));
            Planned(made, s.Pos);
            into = TargetsOf(s.Into!, true, s.Pos);
        }
        _scope = outer;
        return f =>
        {
            var session = f.Run.Session;
            var (counts, errors, total) = (new PsTable(Session.CountsShape), new PsTable(Session.ErrorsShape), 0);
            var (rows, cols) = (new List<SqlValue[]>(), (Col[]?)null);
            IEnumerable<long> places;
            if (of == null)
            {
                var (a, b) = (f.Eval(from!), f.Eval(to!));
                if (a.IsNull || b.IsNull) throw Ps.Error(6502, "PL/SQL: value or conversion error");
                places = Range((long)a.AsDecimal, (long)b.AsDecimal);
            }
            else
            {
                var table = (PsTable)f.Eval(of).AsObject;
                var (low, high) = (from == null ? long.MinValue : (long)f.Eval(from).AsDecimal, to == null ? long.MaxValue : (long)f.Eval(to).AsDecimal);
                places = l.Values ? [.. table.Items.Values.Select(v => (long)v.AsDecimal)] : [.. table.Items.Keys.Select(k => k.Bits).Where(k => k >= low && k <= high)];
            }
            session.BulkCounts = counts;
            session.BulkErrors = errors;
            var round = 0;
            foreach (var i in places)
            {
                f.Run.Tick();
                round++;
                f.Values[slot] = SqlValue.Int(i);
                try
                {
                    if (body != null) body(f);
                    else
                    {
                        var one = session.Step(made!, f, int.MaxValue);
                        session.Touched = one.Count;
                        (cols, _) = (one.Cols, 0);
                        rows.AddRange(one.Rows);
                    }
                    total += session.Touched ?? 0;
                    counts.Items[SqlValue.Int(i)] = SqlValue.Int(session.Touched ?? 0);
                }
                catch (DnpDbException ex) when (l.SaveExceptions && ex.SqlState != "57014")
                {
                    errors.Extend(1, SqlValue.Array([SqlValue.Int(round), SqlValue.Int(OracleErrors.Translated(ex).Number)]));
                    counts.Items[SqlValue.Int(i)] = SqlValue.Int(0);
                }
            }
            session.Touched = total;
            if (into != null) into.PutAll(f, cols ?? [], rows);
            return errors.Size == 0 ? Flow.Next : throw Ps.Error(24381);
        };

        static IEnumerable<long> Range(long from, long to) { for (var i = from; i <= to; i++) yield return i; }
    }
}
