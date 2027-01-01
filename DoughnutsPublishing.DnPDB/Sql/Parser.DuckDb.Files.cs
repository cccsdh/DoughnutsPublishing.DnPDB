namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Statements of DuckDB that the session carries out: files, prepared statements and variables.</summary>
internal sealed partial class Parser
{
    private Statement? DuckStep()
    {
        var t = Current;
        switch (t.Text)
        {
            case "COPY": _i++; return DuckCopy();
            case "EXPORT" when IsAt(1, "DATABASE"):
            {
                _i += 2;
                var path = DuckPath();
                return new ExportDuckStatement(false, path, DuckOptions());
            }
            case "IMPORT" when IsAt(1, "DATABASE"): _i += 2; return new ExportDuckStatement(true, DuckPath(), []);
            case "PREPARE":
            {
                _i++;
                var name = Name("the name of a statement");
                if (TrySymbol("(")) { Separated(ParseType); ExpectSymbol(")"); }
                Expect("AS");
                if (Is("CREATE") || Is("DROP") || Is("ALTER") || Is("PREPARE")) throw Err.Syntax($"Parser Error: {Current.Text}_STATEMENT is not a preparable statement", Current.Start);
                var from = Current.Start;
                while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++;
                return new PrepareDuckStatement(name, Parse(_sql[from..Previous.End], _dialect));
            }
            case "EXECUTE":
            {
                _i++;
                var name = Name("the name of a statement");
                var values = new List<(string?, Expr)>();
                if (TrySymbol("(") && !TrySymbol(")"))
                {
                    do
                    {
                        string? given = null;
                        if (IsSymbolAt(1, ":=") || IsSymbolAt(1, "=>")) { given = Name("the name of a parameter"); _i++; }
                        values.Add((given, ParseExpr()));
                    } while (TrySymbol(","));
                    ExpectSymbol(")");
                }
                return new ExecuteDuckStatement(name, values);
            }
            case "ATTACH":
            {
                _i++;
                var replace = Is("OR") && IsAt(1, "REPLACE");
                if (replace) _i += 2;
                Try("DATABASE");
                var unless = Is("IF");
                if (unless) { _i++; Expect("NOT"); Expect("EXISTS"); }
                var path = DuckPath();
                return new AttachDuckStatement(path, Try("AS") ? Name("the name of a database") : null, unless, replace, DuckOptions());
            }
            case "DETACH":
            {
                _i++;
                Try("DATABASE");
                var exists = Is("IF");
                if (exists) { _i++; Expect("EXISTS"); }
                return new DetachDuckStatement(Name("the name of a database"), exists);
            }
            case "DEALLOCATE": _i++; Try("PREPARE"); return new DeallocateDuckStatement(Name("the name of a statement"));
        }
        return null;
    }

    private Expr DuckPath() => IsSymbol("(") || Current.Kind is TokenKind.String or TokenKind.Parameter || IsSymbolAt(1, "(") ? ParseExpr() : new LiteralExpr(SqlValue.Str(NameOf(_tokens[_i++])), SqlType.VarChar);

    private Statement DuckCopy()
    {
        ObjectName? table = null;
        List<string>? columns = null;
        Query? query = null;
        if (TrySymbol("(")) { query = ParseQueryExpression(); ExpectSymbol(")"); }
        else
        {
            table = QualifiedName("a table name");
            if (TrySymbol("(")) { columns = NameList1(); ExpectSymbol(")"); }
        }
        var from = query == null && Try("FROM");
        if (!from) Expect("TO");
        var path = DuckPath();
        return new CopyDuckStatement(table, columns, query, from, path, DuckOptions());

        List<string> NameList1() { var list = new List<string>(); do list.Add(Name("a column name")); while (TrySymbol(",")); return list; }
    }

    // (FORMAT csv, HEADER, DELIMITER '|', FORCE_QUOTE (a, b)), and the older CSV HEADER DELIMITER '|'
    private List<DuckOption> DuckOptions()
    {
        var all = new List<DuckOption>();
        var with = Try("WITH");
        if (TrySymbol("("))
        {
            do
            {
                var name = Current.Kind is TokenKind.Word or TokenKind.Quoted ? NameOf(_tokens[_i++]) : throw DuckUnexpected();
                TrySymbol("=");
                all.Add(new(name.ToLowerInvariant(), IsSymbol(",") || IsSymbol(")") ? null : Value()));
            } while (TrySymbol(","));
            ExpectSymbol(")");
            return all;
        }
        while (Current.Kind == TokenKind.Word)
        {
            var word = _tokens[_i++].Text;
            if (word is "CSV" or "JSON" or "PARQUET") all.Add(new("format", Text(word.ToLowerInvariant())));
            else if (word == "HEADER") all.Add(new("header", null));
            else if (word is "DELIMITER" or "DELIM" or "SEP" or "NULL" or "QUOTE" or "ESCAPE") { Try("AS"); all.Add(new(word.ToLowerInvariant(), Value())); }
            else throw DuckUnexpected();
        }
        return with && all.Count == 0 ? throw DuckUnexpected() : all;

        static Expr Text(string s) => new LiteralExpr(SqlValue.Str(s), SqlType.VarChar);

        Expr Value()
        {
            if (TrySymbol("*")) return Text("*");
            if (TrySymbol("("))
            {
                var items = new List<Expr>();
                do items.Add(TrySymbol("*") ? Text("*") : Current.Kind is TokenKind.Word or TokenKind.Quoted && (IsSymbolAt(1, ",") || IsSymbolAt(1, ")")) ? Text(NameOf(_tokens[_i++])) : ParseExpr()); while (TrySymbol(","));
                ExpectSymbol(")");
                return new ArrayExpr(items);
            }
            if (Current.Kind is TokenKind.Word or TokenKind.Quoted && !IsSymbolAt(1, "(") && Current.Text is not ("TRUE" or "FALSE" or "NULL" or "MAP")) return Text(NameOf(_tokens[_i++]));
            return ParseExpr();
        }
    }
}
