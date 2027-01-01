namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Functions of Oracle whose arguments are more than a list of values.</summary>
internal sealed partial class Parser
{
    /// <summary>What follows ( after the name; null if it is a function like others.</summary>
    private Expr? OracleCall(Token name)
    {
        var position = name.Start;
        if (name.Text.StartsWith("XML") || name.Text == "EXTRACTVALUE") throw Err.Unsupported(name.Text, position);
        switch (name.Text)
        {
            case "TO_NUMBER" or "TO_DATE" or "TO_TIMESTAMP" or "TO_TIMESTAMP_TZ" or "TO_DSINTERVAL" or "TO_YMINTERVAL" or "TO_BINARY_DOUBLE" or "TO_BINARY_FLOAT":
            {
                var args = new List<Expr> { ParseExpr() };
                var otherwise = OnConversionError();
                while (TrySymbol(",")) args.Add(ParseExpr());
                ExpectSymbol(")");
                // The other value has the same format
                if (otherwise != null && otherwise is not LiteralExpr { Value.IsNull: true }) otherwise = new FunctionExpr(name.Text, [otherwise, .. args.Skip(1)]) { Pos = position };
                return Guarded(new FunctionExpr(name.Text, args) { Pos = position }, otherwise);
            }
            case "VALIDATE_CONVERSION":
            {
                var value = ParseExpr();
                Expect("AS");
                var type = ParseType();
                var e = Converted(value, type, position);
                ExpectSymbol(")");
                return new FunctionExpr(name.Text, [e]) { Pos = position };
            }
            case "TREAT":
            {
                var value = ParseExpr();
                Expect("AS");
                if (!Try("JSON")) throw Err.Unsupported("TREAT for a type of objects", position);
                ExpectSymbol(")");
                return new FunctionExpr("JSON", [value]) { Pos = position };
            }
            case "CHR" or "TRANSLATE":
            {
                var args = Separated(ParseExpr);
                var national = false;
                if (Try("USING")) { national = Is("NCHAR_CS"); if (!national && !Is("CHAR_CS")) throw Unexpected("CHAR_CS"); _i++; }
                ExpectSymbol(")");
                if (name.Text == "TRANSLATE" && args.Count == 1) return new FunctionExpr("CONVERT", args) { Pos = position };
                return new FunctionExpr(national ? "NCHR" : name.Text, args) { Pos = position };
            }
            case "LISTAGG":
            {
                var distinct = Try("DISTINCT");
                if (!distinct) Try("ALL");
                var args = Separated(ParseExpr);
                var options = new Dictionary<string, object?>();
                if (Try("ON"))
                {
                    Expect("OVERFLOW");
                    if (!Try("ERROR"))
                    {
                        Expect("TRUNCATE");
                        options["FILLER"] = Current.Kind == TokenKind.String ? _tokens[_i++].Text : "...";
                        options["COUNT"] = !Is("WITHOUT");
                        if (Try("WITH") || Try("WITHOUT")) Expect("COUNT");
                    }
                }
                ExpectSymbol(")");
                return ParseTail(new FunctionExpr(name.Text, args) { Pos = position, Distinct = distinct, Options = options });
            }
            case "FIRST_VALUE" or "LAST_VALUE" or "LAG" or "LEAD":
            {
                var args = new List<Expr> { ParseExpr() };
                var ignore = Is("IGNORE");
                if (ignore || Is("RESPECT")) { _i++; Expect("NULLS"); }
                while (TrySymbol(",")) args.Add(ParseExpr());
                ExpectSymbol(")");
                var call = ParseTail(new FunctionExpr(name.Text, args) { Pos = position });
                return ignore ? call with { IgnoreNulls = true } : call;
            }
            case "JSON_VALUE" or "JSON_QUERY" or "JSON_EXISTS" or "JSON_OBJECT" or "JSON_ARRAY" or "JSON_OBJECTAGG" or "JSON_ARRAYAGG" or "JSON_SERIALIZE" or "JSON_MERGEPATCH" or "JSON_TRANSFORM" or "JSON" or "JSON_SCALAR" or "JSON_EQUAL":
                return ParseTail(OracleJsonCall(name));
        }
        return null;
    }

    private Expr? OnConversionError()
    {
        if (!Try("DEFAULT")) return null;
        var e = ParseExpr();
        Expect("ON");
        Expect("CONVERSION");
        Expect("ERROR");
        return e;
    }

    private static Expr Guarded(Expr e, Expr? otherwise) => otherwise == null ? e : new FunctionExpr("DEFAULT ON CONVERSION ERROR", [e, otherwise]) { Pos = e.Pos };

    // CAST(x AS DATE, 'YYYY-MM-DD') is what TO_DATE does
    private Expr Converted(Expr value, SqlType type, int position)
    {
        if (!IsSymbol(",")) return new CastExpr(value, type) { Pos = position };
        var args = new List<Expr> { value };
        while (TrySymbol(",")) args.Add(ParseExpr());
        var name = type.IsNumber ? "TO_NUMBER" : OracleText.IsDate(type) ? "TO_DATE" : type.Code == SqlTypeCode.Timestamp ? "TO_TIMESTAMP" : type.Code == SqlTypeCode.TimestampTz ? "TO_TIMESTAMP_TZ" : type.IsString ? "TO_CHAR" : throw Err.Unsupported("A format for this type", position);
        return new CastExpr(new FunctionExpr(name, args) { Pos = position }, type) { Pos = position };
    }

    private Expr OracleCast(int position)
    {
        Expr value;
        if (Is("MULTISET") && IsSymbolAt(1, "(")) { _i++; value = new PsRowsExpr(ParenthesizedQuery()) { Pos = position }; }
        else value = ParseExpr();
        Expect("AS");
        if (PsNamedType() is { } named)
        {
            ExpectSymbol(")");
            return new PsCastExpr(value, named) { Pos = position };
        }
        var type = ParseType();
        var otherwise = OnConversionError();
        var e = Converted(value, type, position);
        ExpectSymbol(")");
        return Guarded(e, otherwise);
    }

    // ---- JSON

    // IS JSON [VALUE | OBJECT | ...] [STRICT] [WITH UNIQUE KEYS]
    private string OracleIsJson()
    {
        TryWords("FORMAT", "JSON");
        var closed = TrySymbol("(");
        var item = Is("VALUE") || Is("OBJECT") || Is("ARRAY") || Is("SCALAR") ? _tokens[_i++].Text : "VALUE";
        if (closed) ExpectSymbol(")");
        while (true)
        {
            if (Try("STRICT")) item += " STRICT";
            else if (Try("LAX") || TryWords("ALLOW", "SCALARS")) { }
            else if (TryWords("DISALLOW", "SCALARS")) item = item.Replace("VALUE", "DISALLOW");
            else if ((Is("WITH") || Is("WITHOUT")) && IsAt(1, "UNIQUE")) { if (Is("WITH")) item += " UNIQUE"; _i += 2; Try("KEYS"); }
            else return item;
        }
    }

    private SqlType JsonReturning()
    {
        // VARCHAR2 may stand without a length here
        if ((Is("VARCHAR2") || Is("VARCHAR")) && !IsSymbolAt(1, "(")) { _i++; return OracleJson.Text; }
        return ParseType();
    }

    private Expr FormatJson(Expr e) => Is("FORMAT") && IsAt(1, "JSON") && Skip(2) ? new FunctionExpr("FORMAT JSON", [e]) { Pos = e.Pos } : e;

    private bool Skip(int n) { _i += n; return true; }

    private string? Wrapper()
    {
        if (!Is("WITH") && !Is("WITHOUT") || IsAt(1, "UNIQUE")) return null;
        var with = _tokens[_i++].Text == "WITH";
        var conditional = Try("CONDITIONAL");
        if (!conditional) Try("UNCONDITIONAL");
        Try("ARRAY");
        Expect("WRAPPER");
        return with ? conditional ? "CONDITIONAL" : "WITH" : "WITHOUT";
    }

    private FunctionExpr OracleJsonCall(Token name)
    {
        var args = new List<Expr>();
        var options = new Dictionary<string, object?>();
        List<SortItem>? order = null;
        switch (name.Text)
        {
            case "JSON_OBJECT" or "JSON_OBJECTAGG":
                while (!IsSymbol(")") && !IsNullClause() && !Is("RETURNING") && !IsUnique() && !Is("STRICT"))
                {
                    if (args.Count > 0) ExpectSymbol(",");
                    if (TrySymbol("*")) { args.Add(new FunctionExpr("ALL COLUMNS", [])); args.Add(new FunctionExpr("ALL COLUMNS", [])); continue; }
                    if (Is("KEY") && !IsSymbolAt(1, ":") && !IsAt(1, "VALUE") && !IsSymbolAt(1, ",")) _i++;
                    var (first, start) = (_i, Current.Start);
                    var key = ParseAdditive();
                    if (Try("VALUE") || Try("IS") || name.Text == "JSON_OBJECT" && TryColon()) { args.Add(key); args.Add(FormatJson(ParseExpr())); }
                    // A column stands for its name and value
                    else if (key is ColumnExpr && name.Text == "JSON_OBJECT")
                    {
                        var last = _tokens[_i - 1];
                        args.Add(new LiteralExpr(SqlValue.Str(last.Kind == TokenKind.Quoted ? last.Text : _sql[last.Start..last.End]), SqlType.VarChar) { Pos = start });
                        args.Add(FormatJson(key));
                    }
                    else throw Unexpected("VALUE").As(2000);
                }
                break;
            case "JSON_ARRAY" or "JSON_ARRAYAGG":
                while (!IsSymbol(")") && !IsNullClause() && !Is("RETURNING") && !Is("ORDER") && !Is("STRICT"))
                {
                    if (args.Count > 0) ExpectSymbol(",");
                    if (args.Count == 0 && StartsQuery() && name.Text == "JSON_ARRAY")
                    {
                        // JSON_ARRAY(SELECT ...) is JSON_ARRAYAGG of the rows
                        var query = new DerivedTable(ParseQueryExpression(), false, "Q", ["V"]);
                        ExpectSymbol(")");
                        return JsonOfRows(query, name.Start);
                    }
                    args.Add(FormatJson(ParseExpr()));
                }
                if (Try("ORDER", "BY")) order = ParseSortList();
                break;
            case "JSON_TRANSFORM":
            {
                args.Add(FormatJson(ParseExpr()));
                var steps = new List<(string, string, int, Dictionary<string, string>)>();
                while (TrySymbol(","))
                {
                    if (Current.Kind != TokenKind.Word || Current.Text is not ("SET" or "INSERT" or "REPLACE" or "APPEND" or "PREPEND" or "REMOVE" or "RENAME" or "KEEP")) throw Err.Unsupported($"{Current.Text} in JSON_TRANSFORM", Current.Start);
                    var how = _tokens[_i++].Text;
                    while (true)
                    {
                        var path = JsonPathText();
                        var value = -1;
                        if (how is not ("REMOVE" or "KEEP"))
                        {
                            if (!TrySymbol("=")) Expect("WITH");
                            args.Add(FormatJson(ParseAdditive()));
                            value = args.Count - 1;
                        }
                        var on = new Dictionary<string, string>();
                        while (Is("IGNORE") || Is("ERROR") || Is("CREATE") || Is("REPLACE") || Is("REMOVE") || Is("NULL"))
                        {
                            var choice = _tokens[_i++].Text;
                            Expect("ON");
                            on[_tokens[_i++].Text] = choice;
                        }
                        steps.Add((how, path, value, on));
                        if (how != "KEEP" || !IsSymbol(",") || Peek().Kind != TokenKind.String) break;
                        _i++;
                    }
                }
                options["STEPS"] = steps;
                break;
            }
            case "JSON_VALUE" or "JSON_QUERY" or "JSON_EXISTS":
                args.Add(FormatJson(ParseExpr()));
                ExpectSymbol(",");
                args.Add(ParseAdditive());
                if (Try("PASSING"))
                {
                    var names = new List<string>();
                    options["PASSED"] = args.Count;
                    do
                    {
                        args.Add(ParseExpr());
                        Expect("AS");
                        var t = _tokens[_i++];
                        names.Add(t.Kind == TokenKind.Quoted ? t.Text : _sql[t.Start..t.End]);
                    }
                    while (TrySymbol(","));
                    options["PASSING"] = names;
                }
                break;
            default:
                args.Add(FormatJson(ParseExpr()));
                while (TrySymbol(",")) args.Add(FormatJson(ParseExpr()));
                break;
        }
        while (!IsSymbol(")"))
        {
            if (Try("RETURNING")) options["RETURNING"] = JsonReturning();
            else if (IsNullClause()) { options["NULLS"] = Current.Text; _i += 2; Expect("NULL"); }
            else if (IsUnique()) { options["UNIQUE"] = Is("WITH"); _i += 2; Try("KEYS"); }
            else if (Try("PRETTY")) options["PRETTY"] = true;
            else if (Try("TRUNCATE")) options["TRUNCATE"] = true;
            else if (Try("ASCII") || Try("STRICT") || Try("ORDERED") || Try("SCALARS") || Try("ALLOW") || Try("DISALLOW")) { }
            else if (Wrapper() is { } wrapper) options["WRAPPER"] = wrapper;
            else
            {
                if (!(Is("NULL") || Is("ERROR") || Is("DEFAULT") || Is("EMPTY") || Is("TRUE") || Is("FALSE"))) throw Unexpected("')'");
                object choice = _tokens[_i++].Text;
                if (choice is "DEFAULT") { args.Add(ParseAdditive()); choice = args.Count - 1; }
                else if (choice is "EMPTY") { if (Try("OBJECT")) choice = "{}"; else { Try("ARRAY"); choice = "[]"; } }
                Expect("ON");
                if (Try("EMPTY")) options["EMPTY"] = choice;
                else if (Try("MISMATCH")) { }
                else { Expect("ERROR"); options["ERROR"] = choice; }
            }
        }
        ExpectSymbol(")");
        return new FunctionExpr(name.Text, args) { Pos = name.Start, Options = options, WithinGroup = order };

        bool IsNullClause() => (Is("NULL") || Is("ABSENT")) && IsAt(1, "ON") && IsAt(2, "NULL");
        bool IsUnique() => (Is("WITH") || Is("WITHOUT")) && IsAt(1, "UNIQUE");
    }

    // 'a': 1 has the colon alone, and in 'a':1 the lexer takes :1 for a parameter
    private bool TryColon()
    {
        if (TrySymbol(":")) return true;
        if (Current.Kind != TokenKind.Parameter || _sql[Current.Start] != ':') return false;
        var t = Current;
        var tokens = Lexer.Read(_sql[(t.Start + 1)..t.End], _dialect);
        _tokens[_i] = tokens[0] with { Start = t.Start + 1, End = t.End };
        return true;
    }

    private string JsonPathText() => Current.Kind == TokenKind.String ? _tokens[_i++].Text : throw Unexpected("a JSON path");

    private FunctionExpr JsonOfRows(DerivedTable rows, int position)
    {
        var call = new FunctionExpr("JSON_ARRAYAGG", [new ColumnExpr(["V"])]) { Pos = position, Options = new Dictionary<string, object?>() };
        var query = new Query(new SelectBody { Items = [new SelectItem(call, "V", false, null, position)], From = [rows] });
        return new FunctionExpr("FORMAT JSON", [new FunctionExpr("COALESCE", [new SubqueryExpr(query), new LiteralExpr(SqlValue.Str("[]"), SqlType.VarChar)])]) { Pos = position };
    }

    private FunctionTable OracleJsonTable()
    {
        var position = Current.Start;
        _i += 2;
        var value = FormatJson(ParseExpr());
        var path = "$";
        if (TrySymbol(",")) path = JsonPathText();
        // JSON_TABLE(t.data.items[*] COLUMNS ...)
        else if (value is ColumnExpr { Json: { } tail } c && c.Parts.Length == 2) (value, path) = (c with { Json = null }, "$" + tail);
        var fails = false;
        while (Is("ERROR") || Is("NULL"))
        {
            fails = _tokens[_i++].Text == "ERROR";
            Expect("ON");
            if (!Try("EMPTY")) Expect("ERROR");
        }
        var columns = Columns();
        ExpectSymbol(")");
        var (alias, names) = Correlation();
        return new FunctionTable("JSON_TABLE", [value, new LiteralExpr(SqlValue.Str(path), SqlType.VarChar)], null, alias, names) { Pos = position, Json = columns, JsonFails = fails };

        List<JsonColumn> Columns()
        {
            Expect("COLUMNS");
            var closed = TrySymbol("(");
            var list = Separated(Column);
            if (closed) ExpectSymbol(")");
            return list;
        }

        JsonColumn Column()
        {
            if (Is("NESTED") && (IsAt(1, "PATH") || Peek().Kind == TokenKind.String)) { _i++; Try("PATH"); return new JsonColumn("", null, JsonPathText(), Columns()); }
            var written = Current;
            var name = Name("a column name");
            if (TryWords("FOR", "ORDINALITY")) return new JsonColumn(name, null, "", null);
            var type = Current.Kind == TokenKind.Word && Current.Text is not ("PATH" or "EXISTS" or "FORMAT" or "ERROR" or "NULL" or "DEFAULT" or "TRUNCATE") ? JsonReturning() : OracleJson.Text;
            var format = TryWords("FORMAT", "JSON") || type.Code == SqlTypeCode.Json;
            if (Try("ALLOW") || Try("DISALLOW")) Expect("SCALARS");
            var exists = Try("EXISTS");
            var wrapper = Wrapper();
            var at = Try("PATH") ? JsonPathText() : "$." + (written.Kind == TokenKind.Quoted ? $"\"{name}\"" : _sql[written.Start..written.End]);
            if (!at.StartsWith('$')) at = "$." + at;
            Try("TRUNCATE");
            (bool, string?) empty = default, error = default;
            while (Is("NULL") || Is("ERROR") || Is("DEFAULT") || Is("EMPTY") || Is("TRUE") || Is("FALSE"))
            {
                var word = _tokens[_i++].Text;
                var text = word == "DEFAULT" ? (TrySymbol("-") ? "-" : "") + _tokens[_i++].Text : word == "EMPTY" ? Try("OBJECT") ? "{}" : Try("ARRAY") || true ? "[]" : null : null;
                Expect("ON");
                if (Try("EMPTY")) empty = (word == "ERROR", text);
                else { Expect("ERROR"); error = (word == "ERROR", text); }
            }
            return new JsonColumn(name, type, at, null) { Exists = exists, Empty = empty, Error = error, Format = format, Wrapper = wrapper };
        }
    }

    /// <summary>What follows alias.column in a.data.addr.city, a.data.tags[0] and a.data.age.number(), as a path.</summary>
    private string? JsonTail(int first)
    {
        var sb = new System.Text.StringBuilder();
        // The parts that are read already, from the third on
        for (var i = first + 4; i < _i; i += 2) Part(_tokens[i]);
        while (true)
        {
            if (IsSymbol("["))
            {
                var start = Current.Start;
                while (!IsSymbol("]")) { if (Current.Kind == TokenKind.End) throw Unexpected("]"); _i++; }
                _i++;
                sb.Append(_sql, start, Previous.End - start);
            }
            else if (IsSymbol(".") && Peek().Kind is TokenKind.Word or TokenKind.Quoted) { Part(_tokens[_i + 1]); _i += 2; }
            else if (IsSymbol("(") && IsSymbolAt(1, ")") && Previous.Kind == TokenKind.Word && JsonPath.IsMethod(_sql[Previous.Start..Previous.End])) { sb.Append("()"); _i += 2; }
            else return sb.Length == 0 ? null : sb.ToString();
        }

        void Part(Token t) => sb.Append('.').Append(t.Kind == TokenKind.Quoted ? $"\"{t.Text}\"" : _sql[t.Start..t.End]);
    }
}
