namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>COPY, EXPORT and IMPORT, prepared statements and variables of DuckDB.</summary>
internal sealed partial class Session
{
    public Dictionary<string, (SqlValue Value, SqlType Type)> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Script> Prepared { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether statements may read and write files. A server does not let them, unless its options say so.</summary>
    public bool FilesAllowed { get; set; } = true;

    public void NeedsFiles(string path)
    {
        if (!FilesAllowed) throw Err.Make("42501", $"Permission Error: Cannot access file \"{path}\" - file system operations are disabled by configuration");
    }

    private StatementResult Step(DuckStatement step, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        switch (step)
        {
            case CopyDuckStatement copy: return Copy(copy);
            case ExportDuckStatement { Import: false } export: return Export(export);
            case ExportDuckStatement import:
            {
                var folder = Folder(import.Path).Replace('/', System.IO.Path.DirectorySeparatorChar);
                var (schema, load) = (System.IO.Path.Combine(folder, "schema.sql"), System.IO.Path.Combine(folder, "load.sql"));
                NeedsFiles(schema);
                if (!File.Exists(schema)) throw Err.Make("58P01", $"IO Error: Cannot open file \"{schema}\": The system cannot find the path specified.");
                Together(() => { Run(DuckDbFiles.Text(schema)); if (File.Exists(load)) Run(DuckDbFiles.Text(load)); });
                return new StatementResult(-1);
            }
            case PrepareDuckStatement p:
            {
                // What the parameters are is known only later, so only missing names count
                try { foreach (var s in p.Script.Statements) database.PlanFor(s, Seen, SearchPath, [.. p.Script.Parameters.Select(_ => SqlType.Null)], strict, null, false, _order, Asking(Seen, new SqlValue[p.Script.Parameters.Count], deadline, cancel)); }
                catch (DnpDbException ex) when (p.Script.Parameters.Count > 0 && !ex.Message.StartsWith("Catalog Error: Table")) { }
                Prepared[p.Name] = p.Script;
                return new StatementResult(-1);
            }
            case ExecuteDuckStatement e:
            {
                if (!Prepared.TryGetValue(e.Name, out var script)) throw Err.Make("26000", $"Binder Error: Prepared statement \"{e.Name}\" does not exist");
                var given = Now([.. e.Values.Select(v => v.Value)]);
                string[] wanted = [.. script.Parameters.Select((p, i) => p ?? (i + 1).ToString())], got = [.. e.Values.Select((v, i) => v.Name ?? (i + 1).ToString())];
                if (got.Except(wanted, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } more) throw Err.Make("07001", $"Invalid Input Error: Parameter argument/count mismatch, identifiers of the excess parameters: {string.Join(", ", more)}");
                if (wanted.Except(got, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } lost) throw Err.Make("07001", $"Invalid Input Error: Values were not provided for the following parameters: {string.Join(", ", lost)}");
                var order = Array.ConvertAll(wanted, w => Array.FindIndex(got, g => g.Equals(w, StringComparison.OrdinalIgnoreCase)));
                if (script.Statements.Count == 0) return new StatementResult(-1);
                var r = ExecuteDuck(script, 0, Array.ConvertAll(order, i => given[i].Value), Array.ConvertAll(order, i => given[i].Type), deadline, cancel);
                r.Affected = -1;
                return r;
            }
            case DeallocateDuckStatement d: Prepared.Remove(d.Name); return new StatementResult(-1);
            case AttachDuckStatement a:
            {
                var (path, options) = Said(a.Path, a.Options);
                return Attach(a, path, options, Run, (root, other) => other.Context(root, null, [], deadline, cancel));
            }
            case DetachDuckStatement d: return Detach(d);
            case VariableDuckStatement v:
                if (v.Value == null) Variables.Remove(v.Name);
                else Variables[v.Name] = Now([v.Value])[0];
                return new StatementResult(-1);
            default: throw Err.Unsupported("This statement");
        }

        // ---- Values

        (SqlValue Value, SqlType Type)[] Now(List<Expr> all)
        {
            if (all.Count == 0) return [];
            using var r = Execute(new QueryStatement(new Query(new SelectBody { Items = all.ConvertAll(e => new SelectItem(e, null, false, null, -1)) })), values, types, deadline, cancel);
            var row = r.Next()!;
            return [.. row.Select((v, i) => (v, DuckDbText.Plain(r.Cols![i].Type)))];
        }

        // The values of options, and the path in front of them
        (string Path, List<(string Name, SqlValue Value, SqlType Type)> Options) Said(Expr path, List<DuckOption> options)
        {
            var all = Now([path, .. options.Select(o => o.Value ?? new LiteralExpr(SqlValue.True, SqlType.Boolean))]);
            if (all[0].Value.Kind != Kind.String) throw Err.Make("22023", "Binder Error: The name of the file must be a VARCHAR");
            return (all[0].Value.AsString, [.. options.Select((o, i) => (o.Name, all[i + 1].Value, all[i + 1].Type))]);
        }

        string Folder(Expr path) => DuckDbFiles.Local(Said(path, []).Path);

        // ---- Files

        static string FormatOf(string path, IEnumerable<(string Name, SqlValue Value, SqlType Type)> options)
        {
            foreach (var o in options) if (o.Name == "format" && o.Value.Kind == Kind.String) return o.Value.AsString.ToLowerInvariant() switch { "ndjson" or "jsonl" => "json", "parquet_v2" => "parquet", var f => f };
            return DuckDbFiles.FunctionFor(path) switch { "read_json_auto" => "json", "read_parquet" => "parquet", _ => "csv" };
        }

        StatementResult Copy(CopyDuckStatement s)
        {
            var (path, options) = Said(s.Path, s.Options);
            if (path.Length > 0) NeedsFiles(path);
            var format = FormatOf(path, options);
            if (format == "parquet") throw DuckDbFiles.NoParquet();
            if (!s.From)
            {
                var query = s.Query ?? new Query(new SelectBody { Items = s.Columns?.ConvertAll(c => new SelectItem(new ColumnExpr([c]), null, false, null, -1)) ?? [new SelectItem(null, null, true, null, -1)], From = [new NamedTable(s.Table!, null, null)] });
                var o = new FileOptions("copy", true, Typed);
                foreach (var (name, value, type) in options) o.Add(name, value, type);
                return Written(query, path, format, o);
            }
            if (format is not ("csv" or "json")) throw Err.Make("42883", $"Catalog Error: Copy Function with name {format} does not exist!");
            if (options.Exists(o => o.Name == "columns")) throw Err.Make("0A000", $"Not implemented Error: Unrecognized option \"columns\" for {format}");
            var t = new Binder(Seen, SearchPath, [], false).FilledDuck(s.Table!);
            string[] names = s.Columns == null ? [.. t.Columns.Where(c => !c.Hidden && c.Generated == null).Select(c => c.Name)] : [.. s.Columns];
            var known = Array.ConvertAll(names, n => t.Find(n) is >= 0 and var i ? (t.Columns[i].Name, t.Columns[i].Type) : throw Err.Make("42703", $"Binder Error: Table \"{t.Name}\" does not have a column with name \"{n}\""));
            var call = new FunctionExpr(format == "csv" ? "READ_CSV" : "READ_JSON", [new LiteralExpr(SqlValue.Str(path), SqlType.VarChar), .. options.Select(o => new LiteralExpr(o.Value, o.Type))]) { Names = [null, .. options.Select(o => o.Name)] };
            var source = new Query(new SelectBody { Items = [new SelectItem(null, null, true, null, -1)], From = [new FunctionTable("file", [], null, null, null) { Call = call, Known = known }] });
            if (_tx is { ReadOnly: true }) throw Err.Make("25006", $"TransactionContext Error: Cannot write to database \"{DatabaseName}\" - transaction is launched in read-only mode");
            return Execute(new InsertStatement(s.Table!, [.. names], source, null) { Writes = true }, [], [], deadline, cancel);
        }

        SqlType Typed(string s) => new Binder(Seen, SearchPath, [], false).KnownDuck(Parser.ParseType(s, Dialect));

        StatementResult Written(Query query, string path, string format, FileOptions o)
        {
            using var r = Execute(new QueryStatement(query), values, types, deadline, cancel);
            Col[] cols = Array.ConvertAll(r.Cols!, c => c with { Type = DuckDbText.Plain(c.Type) });
            long count = 0;
            var files = new List<string>();
            if (o.List("partition_by") is { } keys)
            {
                var at = Array.ConvertAll(keys, k => Array.FindIndex(cols, c => c.Name.Equals(k, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i ? i : throw Err.Make("42703", $"Binder Error: Column \"{k}\" to partition by is not in the query"));
                int[] rest = [.. Enumerable.Range(0, cols.Length).Where(i => o.Flag("write_partition_columns") == true || Array.IndexOf(at, i) < 0)];
                var write = DuckDbFiles.Writer(format, [.. rest.Select(i => cols[i])], o, Zone);
                if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any() && o.Flag("overwrite") != true && o.Flag("overwrite_or_ignore") != true && o.Flag("append") != true)
                    throw Err.Make("58P02", $"IO Error: Directory \"{path}\" is not empty! Enable OVERWRITE option to overwrite files");
                foreach (var g in All().GroupBy(row => string.Join('/', at.Select(i => $"{cols[i].Name}={(row[i].IsNull ? "NULL" : Uri.EscapeDataString(DuckDbText.Write(row[i], cols[i].Type, Zone)))}"))))
                {
                    var folder = $"{path}/{g.Key}";
                    Directory.CreateDirectory(folder);
                    files.Add($"{folder}/data_0.{o.Text("file_extension") ?? format}");
                    DuckDbFiles.Write(files[^1], o.Text("compression"), stream => write(stream, g.Select(row => Array.ConvertAll(rest, i => row[i]))));
                }
            }
            else
            {
                var write = DuckDbFiles.Writer(format, cols, o, Zone);
                files.Add(path);
                DuckDbFiles.Write(path, o.Text("compression"), stream => write(stream, All()));
            }
            if (o.Flag("return_files") != true) return new StatementResult((int)Math.Min(count, int.MaxValue));
            return new StatementResult((int)Math.Min(count, int.MaxValue), [new Col("Count", SqlType.BigInt), new Col("Files", SqlType.ArrayOf(SqlType.VarChar))], new List<SqlValue[]> { new[] { SqlValue.Int(count), SqlValue.Array([.. files.Select(f => SqlValue.Str(f))]) } }.GetEnumerator());

            IEnumerable<SqlValue[]> All() { while (r.Next() is { } row) { count++; yield return row; } }
        }

        StatementResult Export(ExportDuckStatement s)
        {
            var (path, options) = Said(s.Path, s.Options);
            path = DuckDbFiles.Local(path);
            NeedsFiles(path);
            var format = FormatOf("", options);
            if (format == "parquet") throw DuckDbFiles.NoParquet();
            try { Directory.CreateDirectory(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw Err.Make("58030", $"IO Error: Cannot open file \"{path}\": {ex.Message}"); }
            var (first, last, tables) = DuckDbCatalog.Exported(Context(Seen, null, [], deadline, cancel));
            File.WriteAllText(System.IO.Path.Combine(path, "schema.sql"), string.Concat(first.Concat(last).Select(x => x + "\n")) + "\n");
            // The files must be read the way they were written
            if (format == "csv")
                foreach (var (name, value) in new[] { ("header", SqlValue.Int(1)), ("delimiter", SqlValue.Str(",")), ("quote", SqlValue.Str("\"")) })
                    if (!options.Exists(o => o.Name == name)) options.Add((name, value, value.Kind == Kind.Integer ? SqlType.Integer : SqlType.VarChar));
            var load = new System.Text.StringBuilder();
            foreach (var t in tables)
            {
                var file = $"{path}/{(t.Schema == "main" ? "" : Safe(t.Schema) + "_")}{Safe(t.Name)}.{format}";
                var o = new FileOptions("copy", true, Typed);
                foreach (var (name, value, type) in options) o.Add(name, value, type);
                var columns = t.Columns.Where(c => !c.Hidden && c.Generated == null).ToList();
                Written(new Query(new SelectBody { Items = [.. columns.Select(c => new SelectItem(new ColumnExpr([c.Name]), null, false, null, -1))], From = [new NamedTable(new ObjectName(t.Schema, t.Name), null, null)] }), file, format, o).Dispose();
                var said = string.Join(", ", options.Where(x => x.Name != "format").Select(x => $"{x.Name} {(x.Value.Kind == Kind.Integer ? x.Value.Bits.ToString() : DuckDbWriter.Text(DuckDbText.Write(x.Value, x.Type, null)))}"));
                var full = columns.Where(c => !c.Nullable).Select(c => DuckDbWriter.Text(c.Name)).ToList();
                load.Append($"COPY {(t.Schema == "main" ? "" : DuckDbWriter.Name(t.Schema) + ".")}{DuckDbWriter.Name(t.Name)} FROM {DuckDbWriter.Text(file)} (FORMAT '{format}'{(format == "csv" ? ", allow_quoted_nulls false" : "")}{(said.Length == 0 ? "" : ", " + said)}" +
                    $"{(format == "csv" && full.Count > 0 ? $", force_not_null {(full.Count == 1 ? full[0] : $"({string.Join(", ", full)})")}" : "")});\n");
            }
            File.WriteAllText(System.IO.Path.Combine(path, "load.sql"), load.ToString());
            return new StatementResult(-1);

            static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_'));
        }

        // ---- Several statements

        void Run(string sql)
        {
            var script = Database.ScriptFor(sql, strict, Dialect);
            for (var i = 0; i < script.Statements.Count; i++) using (var r = ExecuteDuck(script, i, [], [], deadline, cancel)) if (r.Cols != null) while (r.Next() != null) { }
        }

        // All of them, or none
        void Together(Action run)
        {
            if (_tx != null) { run(); return; }
            Begin(System.Data.IsolationLevel.Snapshot);
            try { run(); Commit(); }
            catch { Rollback(); throw; }
        }
    }
}
