namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>How DuckDB finds what has been defined: names, types, sequences and macros, and what DESCRIBE, SHOW and SUMMARIZE give.</summary>
internal sealed partial class Binder
{
    /// <summary>The rows that a trigger sees under names.</summary>
    public Dictionary<string, (Col[] Cols, List<SqlValue[]> Rows)> RowsDuck { get; init; } = [];

    // ---- Names

    private bool IsTemp(string? name) => Same(name, "temp") && root.Catalog.Schema("temp") == null;

    /// <summary>Looks in the temporary catalog, the schema of the session, and main.</summary>
    private object? LookDuck(ObjectName n, Func<string, string> key)
    {
        var name = key(n.Name);
        if (DuckNames.Places(root.Temporary?.Catalog, root.Catalog, schema, n) is { } places)
        {
            UsesTemporary = true;
            return (n.Schema == null ? Temporary(name) : null) ?? places.Select(p => root.Temporary!.Catalog.Find(p, name)).FirstOrDefault(o => o != null);
        }
        if (n.Database is { } database) return IsTemp(database) ? Same(n.Schema, "main") ? Temporary(name) : null : Same(database, root.Catalog.Called) ? root.Catalog.Find(n.Schema!, name) : null;
        if (n.Schema is { } s && !(Same(s, root.Catalog.Called) && root.Catalog.Schema(s) == null)) return IsTemp(s) ? Temporary(name) : (Same(s, "main") ? Temporary(name) : null) ?? root.Catalog.Find(s, name);
        return (n.Schema == null ? Temporary(name) : null) ?? root.Catalog.Find(schema, name) ?? root.Catalog.Find("main", name);
    }

    private object? FindDuck(ObjectName n) => LookDuck(n, x => x) ?? (n.Database == null || Same(n.Database, "system") ? DuckDbCatalog.View(n.Schema, n.Name) : null);

    private DuckDef? NoteDuck(char kind, ObjectName n) => LookDuck(n, x => DuckDef.Key(kind, x)) as DuckDef;

    // ---- Sequences

    private X? SequenceDuck(FunctionExpr f, Scope scope)
    {
        var function = f.Name.ToLowerInvariant();
        if (f.Args.Count is 0 or > 3 || f.Args.Count > 1 != (function == "setval")) throw NoMatch(function, f.Args.Select(a => Bind(a, scope).Type), f.Pos);
        var x = Bind(f.Args[0], scope);
        if (x.Type.IsNull) return new XConst(SqlValue.Null, SqlType.BigInt);
        if (x is not XConst { Value: { IsNull: false } text }) throw Err.Make("42601", $"Binder Error: The \"sequence_name\" argument in function \"{function}\" must be a constant expression", f.Pos);
        var name = Parser.TryName(text.AsString, _dialect) ?? throw Err.Make("42602", $"Catalog Error: Sequence with name {text.AsString} does not exist!", f.Pos);
        if (LookDuck(name, root.Catalog.SequenceName) is not SequenceDef s) throw Err.Make("42704", $"Catalog Error: Sequence with name {name.Name} does not exist!", f.Pos);
        var (own, schemaName, key) = (ReferenceEquals(root.Temporary?.Catalog.Find(s.Schema, root.Catalog.SequenceName(s.Name)), s), s.Schema, root.Catalog.SequenceName(s.Name));
        SequenceDef Now(Ctx c) => (own ? c.Root.Temporary?.Catalog : c.Root.Catalog)?.Find(schemaName, key) as SequenceDef ?? throw Err.Make("42704", $"Catalog Error: Sequence with name {s.Name} does not exist!");
        switch (function)
        {
            case "nextval":
                return new XCall(DuckDbWriter.Write(f), SqlType.BigInt, [], (c, _) =>
                {
                    var q = Now(c);
                    try { return SqlValue.Int(q.Take()); }
                    catch (DnpDbException ex) when (ex.SqlState == "2200H")
                    {
                        throw Err.Make("2200H", $"Sequence Error: nextval: reached {(q.Increment > 0 ? "maximum" : "minimum")} value of sequence \"{q.Name}\" ({(q.Increment > 0 ? q.Max : q.Min)})");
                    }
                }, true, true);
            case "currval":
                return new XCall(DuckDbWriter.Write(f), SqlType.BigInt, [], (c, _) => DuckDbCatalog.Last(Now(c)) is { } last ? SqlValue.Int(last) : throw Err.Make("55000", "Sequence Error: currval: sequence is not yet defined in this session"), true, true);
            default:
                X[] args = [ToDuck(Bind(f.Args[1], scope), SqlType.BigInt), f.Args.Count > 2 ? ToDuck(Bind(f.Args[2], scope), SqlType.Boolean) : new XConst(SqlValue.True, SqlType.Boolean)];
                return new XCall(DuckDbWriter.Write(f), SqlType.BigInt, args, (c, v) =>
                {
                    var q = Now(c);
                    if (v[0].Bits < q.Min || v[0].Bits > q.Max) throw Err.Make("22003", $"Sequence Error: setval: value {v[0].Bits} is out of bounds for sequence \"{q.Name}\" ({q.Min}..{q.Max})");
                    q.State.Restart(v[1].IsTrue ? v[0].Bits + q.Increment : v[0].Bits);
                    return v[0];
                }, true, true);
        }
    }

    // ---- Macros

    private bool HasMacros => root.Catalog.HasMacros || root.Temporary?.Catalog.HasMacros == true;
    private int _macros;

    private DuckDef? MacroOf(FunctionExpr f, char kind)
    {
        if (kind == 'M' && !HasMacros || f.Over != null) return null;
        var name = f.Called ?? new ObjectName(null, f.Name.ToLowerInvariant());
        return NoteDuck(kind, name);
    }

    /// <summary>The form of a macro that the arguments fit, and what its parameters stand for. Without a scope, only the number of arguments counts.</summary>
    private (DuckMacro Form, Dictionary<string, Expr> Given)? FormOf(DuckDef macro, FunctionExpr f, Scope? scope)
    {
        (DuckMacro, Dictionary<string, Expr>)? best = null;
        var least = int.MaxValue;
        foreach (var form in macro.Forms)
        {
            var given = new Dictionary<string, Expr>(StringComparer.OrdinalIgnoreCase);
            var (fits, cost) = (true, 0);
            for (var i = 0; i < f.Args.Count && fits; i++)
            {
                var name = f.Names?[i] ?? (i < form.Params.Count ? form.Params[i].Name : null);
                fits = name != null && form.Params.Exists(p => Same(p.Name, name)) && given.TryAdd(name, f.Args[i]);
            }
            if (!fits || form.Params.Exists(p => !given.ContainsKey(p.Name) && p.Default == null)) continue;
            foreach (var p in form.Params)
            {
                if (!given.ContainsKey(p.Name)) { given[p.Name] = Parser.ParseExpression(p.Default!, _dialect); continue; }
                if (p.Type == null) { cost += 1; continue; }
                if (scope == null) return null;
                var to = KnownDuck(p.Type);
                var one = DuckDbFunctions.Cost(Bind(given[p.Name], scope).Type, to);
                if (one < 0 || one == 20 && !DuckDbText.IsText(to)) { fits = false; break; }
                cost += one;
                given[p.Name] = new CastExpr(given[p.Name], p.Type) { Pos = f.Pos };
            }
            if (!fits || cost >= least) continue;
            (best, least) = ((form, given), cost);
        }
        return best ?? throw Err.Make("42883", $"Binder Error: Macro {macro.Name}() does not support the supplied arguments. You might need to add explicit type casts.", f.Pos);
    }

    /// <summary>What a macro stands for, or null if there is none of that name.</summary>
    private X? MacroDuck(FunctionExpr f, Scope scope)
    {
        if (MacroOf(f, 'M') is not { } macro)
            return !_dialect.Duck || DuckDbFunctions.Has(f.Name) || MacroOf(f, 'F') == null ? null
                : throw Err.Make("42809", $"Binder Error: Function \"{macro_(f)}\" is a table function but it was used as a scalar function. This function has to be called in a FROM clause (similar to a table).", f.Pos);
        if (FormOf(macro, f, scope) is not { } form) return null;
        Deeper();
        try { return Bind(Parser.MacroValue(form.Form.Body, _dialect, form.Given), scope); }
        finally { _macros--; }

        static string macro_(FunctionExpr f) => f.Called?.Name ?? f.Name.ToLowerInvariant();
    }

    private void Deeper()
    {
        if (++_macros <= 200) return;
        _macros = 0;
        throw Err.Make("54001", "Binder Error: Max expression depth limit of 1000 exceeded. Use \"SET max_expression_depth TO x\" to increase the maximum expression depth.");
    }

    /// <summary>The expression with what its macros stand for, so that aggregates in them are seen.</summary>
    private Expr ExpandedDuck(Expr e) => Replaced(e, x =>
    {
        if (x is not FunctionExpr f || MacroOf(f, 'M') is not { } macro || FormOf(macro, f, null) is not { } form) return null;
        Deeper();
        try { return ExpandedDuck(Parser.MacroValue(form.Form.Body, _dialect, form.Given)); }
        finally { _macros--; }
    });

    private SelectBody ExpandedDuck(SelectBody s, ref List<SortItem> order)
    {
        if (!HasMacros) return s;
        order = order.ConvertAll(o => o with { E = ExpandedDuck(o.E) });
        return s with
        {
            Items = s.Items.ConvertAll(i =>
            {
                if (i.E == null || ExpandedDuck(i.E) is var e && ReferenceEquals(e, i.E) || DuckDbWriter.Write(e) == DuckDbWriter.Write(i.E)) return i;
                // The column keeps the name of the call
                return i with { E = e, Alias = i.Alias ?? DuckDbWriter.Write(i.E) };
            }),
            GroupBy = s.GroupBy?.ConvertAll(set => set.ConvertAll(ExpandedDuck)), Having = s.Having == null ? null : ExpandedDuck(s.Having), Qualify = s.Qualify == null ? null : ExpandedDuck(s.Qualify)
        };
    }

    // While a macro is made, its parameters have no value
    private X ParameterDuck(ParameterExpr p, Scope scope)
    {
        for (var s = scope; s != null; s = s.Parent)
            if (!s.IsLambda && s.Sources.Exists(f => Array.Exists(f.Cols, c => Same(c.Name, p.Name)))) throw Err.Make("42702", $"Binder Error: Conflicting column names for column {p.Name}!", p.Pos);
        return new XConst(SqlValue.Null, SqlType.Null);
    }

    // ---- DESCRIBE, SHOW and SUMMARIZE

    private From ShownDuck(DuckShow s, Scope? outer, Cte_? ctes, List<From> before)
    {
        switch (s.Kind)
        {
            case "TABLES":
                var of = s.Name ?? DuckNames.Shown(schema);
                if (DuckNames.Split(schema).Database == null && root.Catalog.Schema(of) == null) throw Err.Make("3F000", $"Catalog Error: SHOW TABLES FROM: No catalog + schema named \"{root.Catalog.Called ?? "memory"}.{of}\" found.", s.Pos);
                return Given("SELECT name FROM (SHOW ALL TABLES) WHERE (database = current_database() OR temporary) AND schema " + (s.Name == null ? $"IN ('main', {DuckDbWriter.Text(of)})" : $"= {DuckDbWriter.Text(of)} AND NOT temporary") + " ORDER BY name");
            case "ALL TABLES":
                return Given("SELECT database_name AS database, schema_name AS schema, name, column_names, column_types, temporary FROM " +
                    "(SELECT database_name, schema_name, table_name AS name, temporary FROM duckdb_tables() UNION ALL SELECT database_name, schema_name, view_name, temporary FROM duckdb_views() WHERE NOT internal) " +
                    "LEFT JOIN (SELECT database_name, schema_name, table_name AS name, list(column_name ORDER BY column_index) AS column_names, list(data_type ORDER BY column_index) AS column_types FROM duckdb_columns() WHERE NOT internal GROUP BY ALL) " +
                    "USING (database_name, schema_name, name) ORDER BY ALL");
            case "DATABASES": return Given("SELECT database_name FROM duckdb_databases() WHERE NOT internal ORDER BY 1");
            case "SCHEMAS": return Given("SELECT database_name, schema_name, schema_name = current_schema() AS current FROM duckdb_schemas() WHERE database_name = current_database() ORDER BY ALL");
            case "VARIABLES": return Given("SELECT name, value, type FROM duckdb_variables() ORDER BY name");
            case "SUMMARIZE": return Summary();
        }
        // SHOW threads
        if (s.Name is { } setting && FindDuck(new ObjectName(null, setting)) == null && Session.TypeOfSetting(setting.ToLowerInvariant()) != null)
        {
            var (place, key) = (NewSlot(), setting.ToLowerInvariant());
            return new From(new LeafRel(place, null, new Computed(place, "SHOW", c => [[c.Session.SettingDuck(key) is { } v ? SqlValue.Str(v) : SqlValue.Null]])), [new Source(s.Alias, null, place, [new Col(setting, SqlType.VarChar)])], []);
        }
        var shown = Query(s.Query!, outer, ctes);
        var origins = OriginsDuck(s.Query!, shown.Cols.Length);
        var rows = shown.Cols.Select((c, i) =>
        {
            var (t, column) = origins[i] is { } o ? (o.Table, o.Table.Columns[o.Column]) : (null, null);
            return new[]
            {
                SqlValue.Str(c.Name), SqlValue.Str(DuckDbText.NameOf(DuckDbText.Plain(c.Type))), SqlValue.Str(column is { Nullable: false } ? "NO" : "YES"),
                t == null ? SqlValue.Null : t.PrimaryKey?.Columns.Contains(origins[i]!.Value.Column) == true ? SqlValue.Str("PRI") : Array.Exists(t.Indexes, k => k is { Constraint: true, Primary: false } && k.Columns.Contains(origins[i]!.Value.Column)) ? SqlValue.Str("UNI") : SqlValue.Null,
                column?.Default is { } normal ? SqlValue.Str(DuckDbWriter.Write(Parser.ParseExpression(normal, _dialect))) : SqlValue.Null, SqlValue.Null
            };
        }).ToList();
        var slot = NewSlot();
        string[] names = ["column_name", "column_type", "null", "key", "default", "extra"];
        return new From(new LeafRel(slot, null, new Computed(slot, "DESCRIBE", _ => rows)), [new Source(s.Alias, null, slot, Array.ConvertAll(names, n => new Col(n, SqlType.VarChar)))], []);

        From Given(string sql) => BindFrom(new DerivedTable(Parser.ParseQuery(sql, _dialect), false, s.Alias, null) { Pos = s.Pos }, null, null, before);

        From Summary()
        {
            // Its own binder, since only the types are wanted here
            var cols = Query(s.Query!, outer, ctes).Cols;
            var sql = "WITH s AS MATERIALIZED (SELECT 1) " + string.Join(" UNION ALL ", cols.Select((c, i) =>
            {
                var (x, type) = ("c" + i, DuckDbText.Plain(c.Type));
                var (number, time) = (type.IsNumber, type.IsDateTime && type.Code != SqlTypeCode.Time);
                string Text(string e, bool given = true) => given ? $"CAST({e} AS VARCHAR)" : "CAST(NULL AS VARCHAR)";
                string Quantile(string q) => Text($"approx_quantile({x}, {q})", number || time);
                return $"SELECT {i} AS n, {DuckDbWriter.Text(c.Name)} AS column_name, {DuckDbWriter.Text(DuckDbText.NameOf(type))} AS column_type, {Text($"min({x})")} AS min, {Text($"max({x})")} AS max, " +
                    $"approx_count_distinct({x}) AS approx_unique, {Text($"avg({x})", number || time)} AS avg, {Text($"stddev({x})", number)} AS std, {Quantile("0.25")} AS q25, {Quantile("0.5")} AS q50, {Quantile("0.75")} AS q75, " +
                    $"count(*) AS count, CAST((1 - count({x}) / nullif(count(*), 0)) * 100 AS DECIMAL(9,2)) AS null_percentage FROM s";
            }));
            var q = Parser.ParseQuery(sql, _dialect);
            q = q with { With = [q.With![0] with { Query = s.Query!, Columns = [.. cols.Select((_, i) => "c" + i)] }, .. q.With!.Skip(1)] };
            var outside = Parser.ParseQuery("SELECT * EXCLUDE (n) FROM s ORDER BY n", _dialect);
            var body = (SelectBody)outside.Body;
            return BindFrom(new DerivedTable(outside with { Body = body with { From = [new DerivedTable(q, false, "s", null)] } }, false, s.Alias, null) { Pos = s.Pos }, outer, ctes, before);
        }
    }

    // The column of a table that each column of a query is, where that is so
    private (TableDef Table, int Column)?[] OriginsDuck(Query q, int count)
    {
        var none = new (TableDef, int)?[count];
        if (q.Body is NestedBody nested) return OriginsDuck(nested.Query, count);
        if (q.With is { Count: > 0 } || q.Body is not SelectBody { From.Count: > 0, GroupBy: null } s) return none;
        var sources = new List<(string Name, (string Name, (TableDef, int)? Origin)[] Cols)>();
        foreach (var f in s.From)
        {
            if (f is not NamedTable { Columns: null } n) return none;
            if (Find<TableDef>(n.Name) is { } t) sources.Add((n.Alias ?? t.Name, [.. t.Columns.Select((c, i) => (c, i)).Where(c => !c.c.Hidden).Select(c => (c.c.Name, ((TableDef, int)?)(t, c.i)))]));
            else if (Find<ViewDef>(n.Name) is { } v && !DuckDbCatalog.IsOwn(v))
            {
                Col[] cols;
                try { cols = new Binder(root, v.Schema, [], false).Query(v.Query(_dialect), null, null).Cols; }
                catch (DnpDbException) { return none; }
                string[] names = [.. cols.Select((c, i) => v.Columns?.ElementAtOrDefault(i) ?? c.Name)];
                var within = OriginsDuck(v.Query(_dialect), names.Length);
                sources.Add((n.Alias ?? v.Name, [.. names.Select((c, i) => (c, within[i]))]));
            }
            else return none;
        }
        var result = new List<(TableDef, int)?>();
        foreach (var i in s.Items)
        {
            if (i.Star)
            {
                if (i != new SelectItem(null, null, true, i.Qualifier, i.Pos)) return none;
                foreach (var (name, cols) in sources) if (i.Qualifier == null || Same(i.Qualifier[^1], name)) result.AddRange(cols.Select(c => c.Origin));
            }
            else result.Add(i.E is ColumnExpr c ? sources.Where(f => c.Parts.Length == 1 || Same(c.Parts[^2], f.Name)).SelectMany(f => f.Cols).FirstOrDefault(x => Same(x.Name, c.Name)).Origin : null);
        }
        return result.Count == count ? [.. result] : none;
    }

    // ---- Functions in FROM that are defined, or that show the catalog

    private From? CatalogDuck(FunctionTable f, FunctionExpr call, Scope? outer, Cte_? ctes, List<From> before)
    {
        if (MacroOf(call, 'F') is { } macro && FormOf(macro, call, new Scope(outer, ctes)) is { } form)
        {
            Deeper();
            try { return BindFrom(new DerivedTable(Parser.MacroQuery(form.Form.Body, _dialect, form.Given), true, f.Alias ?? macro.Name, f.Columns) { Pos = f.Pos }, outer, ctes, before); }
            finally { _macros--; }
        }
        var name = (call.Called?.Name ?? call.Name).ToLowerInvariant();
        if (name.StartsWith("pragma_") && DuckDbCatalog.Pragma(name[7..]) is { } pragma)
        {
            var sql = pragma;
            if (name == "pragma_table_info")
            {
                if (call.Args.Count != 1) throw NoMatch(name, [], f.Pos);
                var text = call.Args[0] is ColumnExpr column ? column.Name : Bind(call.Args[0], new Scope(outer, ctes)) is XConst { Value: { IsNull: false } v } ? v.AsString : throw Err.Make("42601", "Binder Error: The name of the table must be a constant", f.Pos);
                var wanted = Parser.TryName(text, _dialect) ?? new ObjectName(null, text);
                var (schemaName, table, own) = FindDuck(wanted) switch
                {
                    TableDef t => (t.Schema, t.Name, ReferenceEquals(Temporary(t.Name), t)), ViewDef v1 => (v1.Schema, v1.Name, ReferenceEquals(Temporary(v1.Name), v1)), _ => throw NoTable(root.Catalog, wanted, f.Pos)
                };
                sql = string.Format(pragma, DuckDbWriter.Text(table), DuckDbWriter.Text(schemaName), own ? "= 'temp'" : "<> 'temp'");
            }
            return BindFrom(new DerivedTable(Parser.ParseQuery(sql, _dialect), false, f.Alias ?? name, f.Columns) { Pos = f.Pos }, null, null, before);
        }
        if (DuckDbCatalog.Function(name) is not { } known) return null;
        var slot = NewSlot();
        var alias = f.Alias ?? name;
        return new From(new LeafRel(slot, null, new Computed(slot, name, known.Rows)), [new Source(alias, null, slot, RenameDuck(known.Cols, f.Columns, alias))], []);
    }
}
