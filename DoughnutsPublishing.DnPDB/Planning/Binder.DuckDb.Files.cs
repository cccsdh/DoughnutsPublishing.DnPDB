namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Files where DuckDB expects tables, and variables of the session.</summary>
internal sealed partial class Binder
{
    /// <summary>A variable has its type only now, so the plan is good for one time.</summary>
    public X VariableDuck(string name)
    {
        Asked = true;
        return Ask?.Session.Variables.TryGetValue(name, out var v) == true ? new XConst(v.Value, v.Type) : new XConst(SqlValue.Null, SqlType.Null);
    }

    /// <summary>The table that COPY fills.</summary>
    public TableDef FilledDuck(ObjectName n) => FindDuck(n) as TableDef ?? throw NoTable(root.Catalog, n, -1);

    private (SqlValue Value, SqlType Type) KnownNow(Expr e, Scope scope) => Bind(e, scope) switch
    {
        XConst c => (c.Value, c.Type),
        XParam p when Ask is { } ask => (ask.Values[p.Index], p.Type),
        _ => throw Err.Make("42601", "Binder Error: Table function cannot contain subqueries or columns", e.Pos)
    };

    /// <summary>read_csv, read_json and the like. What a file holds is found out while the statement is planned.</summary>
    private From? FilesDuck(FunctionTable f, FunctionExpr call, Scope scope)
    {
        var name = call.Name.ToLowerInvariant();
        if (name is "read_parquet" or "parquet_scan" or "parquet_metadata" or "parquet_schema") throw DuckDbFiles.NoParquet();
        if (name is not ("read_csv" or "read_csv_auto" or "sniff_csv" or "read_json" or "read_json_auto" or "read_ndjson" or "read_ndjson_auto" or "read_json_objects" or "read_json_objects_auto" or "read_ndjson_objects" or "read_text" or "read_blob" or "glob")) return null;
        Asked = true;
        var options = new FileOptions(name, f.Known != null, s => KnownDuck(Parser.ParseType(s, _dialect)));
        List<(SqlValue Value, SqlType Type)> given = [];
        for (var i = 0; i < call.Args.Count; i++)
        {
            var (key, e) = call.Names?[i] is { } called ? (called, call.Args[i]) : call.Args[i] is BinaryExpr { Op: BinOp.Eq, L: ColumnExpr { Parts: [var left] } } b ? (left, b.R) : (null, call.Args[i]);
            var (value, type) = KnownNow(e, scope);
            if (key == null) given.Add((value, type)); else options.Add(key, value, type);
        }
        if (given is not [var (where, kind)] || !(DuckDbText.IsText(kind) || kind.Element is { } element && DuckDbText.IsText(element))) throw NoMatch(name, given.Select(g => g.Type), f.Pos);
        if (where.IsNull) throw Err.Make("22004", $"Binder Error: {name} cannot take NULL list as parameter", f.Pos);
        string[] patterns = where.Kind == Kind.Array ? [.. where.AsArray.Select(x => x.AsString)] : [where.AsString];
        foreach (var p in patterns) Ask?.Session.NeedsFiles(p);
        var paths = patterns.SelectMany(p => DuckDbFiles.Find(p, name is not ("read_text" or "read_blob" or "glob"))).ToList();
        var read = name switch
        {
            "glob" => new FileRows([new Col("file", SqlType.VarChar)], _ => paths.Select(p => new[] { SqlValue.Str(p) })),
            "read_text" or "read_blob" => DuckDbFiles.Whole(paths, name == "read_text"),
            "read_csv" or "read_csv_auto" => DuckDbFiles.Csv(paths, options, f.Known),
            "sniff_csv" => DuckDbFiles.Look(paths[0], options),
            "read_json_objects" or "read_json_objects_auto" or "read_ndjson_objects" => DuckDbFiles.Objects(paths, options, name == "read_ndjson_objects" ? "newline_delimited" : "auto"),
            _ => DuckDbFiles.Json(paths, options, name.StartsWith("read_nd") ? "newline_delimited" : "auto", f.Known)
        };
        var slot = NewSlot();
        var alias = f.Alias ?? name;
        return new From(new LeafRel(slot, null, new Computed(slot, name, read.Rows)), [new Source(alias, null, slot, RenameDuck(read.Cols, f.Columns, alias))], []);
    }
}
