using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Recursive descent over the tokens. This file has the plumbing, types and queries; the others expressions and statements.</summary>
internal sealed partial class Parser
{
    // Words that end a name position. ISO reserves many more, but these are the ones the grammar needs.
    private static readonly HashSet<string> Reserved = new(
        ("ALL AND ANY AS BETWEEN BOTH BY CASE CAST CHECK CONSTRAINT CREATE CROSS CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP DEFAULT DELETE DISTINCT DROP ELSE END " +
         "EXCEPT EXISTS FALSE FETCH FOR FOREIGN FROM FULL GROUP HAVING IN INNER INSERT INTERSECT INTO IS JOIN LATERAL LEFT LIKE LIMIT LOCALTIME LOCALTIMESTAMP " +
         "NATURAL NOT NULL OFFSET ON OR ORDER OUTER PRIMARY REFERENCES RETURNING RIGHT SELECT SET SOME TABLE THEN TO TRUE UNION UNIQUE UNKNOWN UPDATE USING VALUES WHEN " +
         "WHERE WINDOW WITH").Split(' '));

    private readonly string _sql;
    private readonly bool _strict;
    private readonly Dialect _dialect;
    private readonly List<Token> _tokens;
    private readonly List<string?> _parameters = [];
    private int _i;
    private bool _writes, _assigns;

    private Parser(string sql, Dialect dialect, bool strict)
    {
        _dialect = dialect;
        _sql = sql;
        _strict = strict;
        _tokens = Lexer.Read(sql, dialect);
    }

    public static Script Parse(string sql, Dialect dialect, bool strict = false)
    {
        try
        {
            var p = new Parser(sql, dialect, strict);
            if (dialect.TSql) return new Script(sql, p.TSqlScript(), p._parameters) { Dialect = dialect };
            var statements = new List<Statement>();
            while (true)
            {
                while (p._term == null ? p.TrySymbol(";") : p.EndStatement()) { }
                if (p.Current.Kind == TokenKind.End) break;
                p._writes = p._assigns = p._changedTerm = false;
                var start = p.Current.Start;
                var s = p.ParseStatement();
                if (p._changedTerm) continue;
                if (p.Current.Kind != TokenKind.End && !p.AtTerm && !(dialect.Firebird && p.Previous.Text == ";")) throw p.Unexpected();
                statements.Add(s with { Writes = p._writes, Assigns = p._assigns, Text = sql[start..p.Previous.End] });
            }
            return new Script(sql, statements, p._parameters) { Dialect = dialect };
        }
        catch (DnpDbException ex) when (ex.Position >= 0) { throw ex.Locate(sql); }
    }

    /// <summary>Reads one expression, such as a default out of the catalog.</summary>
    public static Expr ParseExpression(string sql, Dialect dialect)
    {
        var p = new Parser(sql, dialect, false);
        var e = p.ParseExpr();
        return p.Current.Kind == TokenKind.End ? e : throw p.Unexpected();
    }

    public static SqlType ParseType(string sql, Dialect dialect)
    {
        var p = new Parser(sql, dialect, false);
        var t = p.ParseType();
        return p.Current.Kind == TokenKind.End ? t : throw p.Unexpected();
    }

    public static Query ParseQuery(string sql, Dialect dialect)
    {
        var p = new Parser(sql, dialect, false);
        var q = p.ParseQueryExpression();
        return p.Current.Kind == TokenKind.End ? q : throw p.Unexpected();
    }

    // ---- Tokens

    /// <summary>Whether expressions are read as PostgreSQL does, which DuckDB took over.</summary>
    private bool LikePg => _dialect.Postgres || _dialect.Duck;

    private Token Current => _tokens[_i];
    private Token Previous => _tokens[_i - 1];
    private Token Peek(int n = 1) => _tokens[Math.Min(_i + n, _tokens.Count - 1)];
    private bool Is(string word) => Current.Kind == TokenKind.Word && Current.Text == word;
    private bool IsAt(int n, string word) => Peek(n) is { Kind: TokenKind.Word } t && t.Text == word;
    private bool IsSymbol(string s) => Current.Kind == TokenKind.Symbol && Current.Text == s;
    private bool IsSymbolAt(int n, string s) => Peek(n) is { Kind: TokenKind.Symbol } t && t.Text == s;

    private bool Try(string word)
    {
        if (!Is(word)) return false;
        _i++;
        return true;
    }

    private bool Try(string first, string second)
    {
        if (!Is(first) || !IsAt(1, second)) return false;
        _i += 2;
        return true;
    }

    private bool TrySymbol(string s)
    {
        if (!IsSymbol(s)) return false;
        _i++;
        return true;
    }

    private void Expect(string word) { if (!Try(word)) throw Unexpected(word); }
    private void ExpectSymbol(string s) { if (!TrySymbol(s)) throw Unexpected($"'{s}'"); }

    private DnpDbException Unexpected(string? wanted = null)
    {
        if (_dialect.Duck) return DuckUnexpected();
        var t = Current;
        var shown = t.Kind == TokenKind.End ? "the end" : $"'{_sql[t.Start..t.End]}'";
        var hint = t.Kind != TokenKind.Word ? null : t.Text switch
        {
            "LIMIT" => " ISO SQL limits rows with OFFSET n ROWS FETCH FIRST m ROWS ONLY.",
            "RETURNING" => " ISO SQL reads changed rows with SELECT ... FROM FINAL TABLE (INSERT ...).",
            "ON" when IsAt(1, "CONFLICT") => " ISO SQL inserts or updates with MERGE.",
            "ILIKE" => " Compare LOWER(value) with LIKE instead.",
            "AUTO_INCREMENT" or "AUTOINCREMENT" or "IDENTITY" => " ISO SQL writes GENERATED BY DEFAULT AS IDENTITY.",
            "GO" => " Separate statements with a semicolon.",
            _ => null
        };
        return Err.Syntax($"Unexpected {shown}{(wanted == null ? "" : $", expected {wanted}")}.{hint}", t.Start);
    }

    private void Extension(string what, int position)
    {
        if (_strict) throw Err.Make("0A000", $"{what} is not ISO SQL, and Strict=true allows nothing else.", position);
    }

    private bool IsReserved(string word) => (_ps is { InSql: false } ? PlSqlReserved : _dialect.TSql ? TSqlReserved : _dialect.Postgres ? PostgresReserved : _dialect.MySql ? MySqlReserved : _dialect.Oracle ? OracleReserved : _dialect.Duck ? DuckReserved : _dialect.Firebird ? FirebirdReserved : Reserved).Contains(word);
    private bool IsName => Current.Kind == TokenKind.Quoted || Current.Kind == TokenKind.Word && !IsReserved(Current.Text) && !(_dialect.Db2Syntax && StartsDb2Clause) && !(_variables != null && Current.Text == "LOOP");
    /// <summary>Whether an alias without AS follows.</summary>
    private bool IsAlias => IsName && !(_dialect.TSql && StartsTSqlClause) && !(_dialect.Oracle && StartsOracleClause);

    private string Name(string what = "a name")
    {
        if (!IsName) throw Unexpected(what);
        return NameOf(_tokens[_i++]);
    }

    /// <summary>The text of a token that is a name. Words are in upper case only for the grammar, if the dialect keeps the case.</summary>
    private string NameOf(Token t) => t.Kind != TokenKind.Word ? t.Text : _dialect.KeepsCase ? _sql[t.Start..t.End] : _dialect.LowerNames ? t.Text.ToLowerInvariant() : t.Text;

    private ObjectName QualifiedName(string what = "a name")
    {
        if (_dialect.TSql) return TSqlName(what);
        var first = Name(what);
        if (!TrySymbol(".")) return new ObjectName(null, first);
        // After a dot, Db2 has no reserved words: SYSCAT.REFERENCES
        if (_dialect.Db2Syntax && Current.Kind == TokenKind.Word) return new ObjectName(first, _tokens[_i++].Text);
        var second = Name(what);
        if (_dialect.Duck && TrySymbol(".")) return new ObjectName(second, Name(what)) { Database = first };
        return new ObjectName(first, second);
    }

    private List<string> NameList()
    {
        ExpectSymbol("(");
        var names = new List<string>();
        do names.Add(Name("a column name")); while (TrySymbol(","));
        ExpectSymbol(")");
        return names;
    }

    private List<T> Separated<T>(Func<T> one)
    {
        var list = new List<T>();
        do list.Add(one()); while (TrySymbol(","));
        return list;
    }

    private long Whole()
    {
        var negative = TrySymbol("-");
        if (!negative) TrySymbol("+");
        if (Current is not { Kind: TokenKind.Number, Value.Kind: Kind.Integer }) throw Unexpected("a whole number");
        var n = _tokens[_i++].Value.Bits;
        return negative ? -n : n;
    }

    private int Size()
    {
        var position = Current.Start;
        var n = Whole();
        return n is >= 0 and <= int.MaxValue ? (int)n : throw Err.Syntax("The length is out of range.", position);
    }

    private string Slice(int firstToken) => Lexer.MySqlMark(_dialect.Modes) + _sql[_tokens[firstToken].Start.._tokens[_i - 1].End];

    // ---- Types

    private SqlType ParseType()
    {
        var position = Current.Start;
        if (_dialect.TSql && TSqlType() is { } other) return other;
        if (_dialect.Postgres) return PostgresType();
        if (_dialect.MySql) return MySqlType();
        if (_dialect.Oracle) return OracleType();
        if (_dialect.Duck) return DuckType();
        if (_dialect.Firebird) return FirebirdType();
        if (Current.Kind != TokenKind.Word) throw Unexpected("a type");
        var word = _tokens[_i++].Text;
        if (_dialect.Db2Syntax && Db2Type(word, position) is { } special) return special;
        switch (word)
        {
            case "BOOLEAN": return SqlType.Boolean;
            case "TINYINT": Extension("TINYINT", position); return SqlType.TinyInt;
            case "SMALLINT": return SqlType.SmallInt;
            case "INTEGER" or "INT": return SqlType.Integer;
            case "BIGINT": return SqlType.BigInt;
            case "NUMERIC" or "DECIMAL" or "DEC":
                int precision = SqlType.MaxPrecision, scale = 0;
                if (TrySymbol("("))
                {
                    precision = Size();
                    if (TrySymbol(",")) scale = Size();
                    ExpectSymbol(")");
                }
                if (precision is < 1 or > SqlType.MaxPrecision) throw Err.Make("42611", $"{word} has 1 to {SqlType.MaxPrecision} digits here, not {precision}.", position);
                if (scale > precision) throw Err.Make("42611", "The scale is larger than the precision.", position);
                return new SqlType(SqlTypeCode.Numeric, precision, scale);
            case "DECFLOAT":
                if (TrySymbol("(")) { Size(); ExpectSymbol(")"); }
                return SqlType.DecFloat;
            case "REAL": return SqlType.Real;
            case "FLOAT":
                var bits = 53;
                if (TrySymbol("(")) { bits = Size(); ExpectSymbol(")"); }
                return bits <= 24 ? SqlType.Real : SqlType.Double;
            case "DOUBLE": Expect("PRECISION"); return SqlType.Double;
            case "CHAR" or "CHARACTER" or "NCHAR" or "NATIONAL":
                if (word == "NATIONAL" && !Try("CHARACTER")) Expect("CHAR");
                if (Try("VARYING")) return Sized(SqlTypeCode.VarChar);
                if (Try("LARGE", "OBJECT")) return Sized(SqlTypeCode.Clob);
                return Sized(SqlTypeCode.Char, 1);
            case "VARCHAR": return Sized(SqlTypeCode.VarChar);
            case "CLOB" or "NCLOB": return Sized(SqlTypeCode.Clob);
            case "BINARY":
                if (Try("VARYING")) return Sized(SqlTypeCode.VarBinary);
                if (Try("LARGE", "OBJECT")) return Sized(SqlTypeCode.Blob);
                return Sized(SqlTypeCode.Binary, 1);
            case "VARBINARY": return Sized(SqlTypeCode.VarBinary);
            case "BLOB": return Sized(SqlTypeCode.Blob);
            case "DATE": return SqlType.Date;
            case "TIME":
                var time = Fraction(0);
                if (WithZone()) throw Err.Unsupported("TIME WITH TIME ZONE", position);
                return new SqlType(SqlTypeCode.Time, -1, time);
            case "TIMESTAMP":
                var digits = Fraction(6);
                return new SqlType(WithZone() ? SqlTypeCode.TimestampTz : SqlTypeCode.Timestamp, -1, digits);
            case "INTERVAL": return IntervalQualifier();
            case "UUID": Extension("UUID", position); return SqlType.Uuid;
            case "JSON": return SqlType.Json;
        }
        var hint = word switch
        {
            "TEXT" or "NTEXT" or "STRING" or "LONGTEXT" => " Use VARCHAR or CLOB.",
            "NVARCHAR" or "VARCHAR2" => " Use VARCHAR.",
            "DATETIME" or "DATETIME2" or "SMALLDATETIME" => " Use TIMESTAMP.",
            "DATETIMEOFFSET" or "TIMESTAMPTZ" => " Use TIMESTAMP WITH TIME ZONE.",
            "BIT" or "BOOL" => " Use BOOLEAN.",
            "BYTEA" or "IMAGE" => " Use VARBINARY or BLOB.",
            "MONEY" => " Use NUMERIC(19,4).",
            "SERIAL" or "BIGSERIAL" => " Use INTEGER GENERATED BY DEFAULT AS IDENTITY.",
            "UNIQUEIDENTIFIER" => " Use UUID.",
            _ => ""
        };
        throw Err.Make("42704", $"Unknown type {word}.{hint}", position);

        int Fraction(int normal)
        {
            if (!TrySymbol("(")) return normal;
            var n = Size();
            ExpectSymbol(")");
            // .NET stores ticks of 100 ns
            return n <= (_dialect.Db2Syntax ? 12 : 9) ? Math.Min(n, 7) : throw Err.Make("42611", "Seconds have at most 7 decimals.", position);
        }

        bool WithZone()
        {
            if (Is("WITH") && IsAt(1, "TIME")) { _i += 2; Expect("ZONE"); return true; }
            if (Is("WITHOUT") && IsAt(1, "TIME")) { _i += 2; Expect("ZONE"); }
            return false;
        }
    }

    private SqlType Sized(SqlTypeCode code, int normal = -1)
    {
        if (!TrySymbol("(")) return new SqlType(code, normal);
        var position = Current.Start;
        long n = Size();
        if (Current is { Kind: TokenKind.Word, Text: "K" or "M" or "G" }) n *= _tokens[_i++].Text switch { "K" => 1024L, "M" => 1024 * 1024L, _ => 1024 * 1024 * 1024L };
        if (!Try("CHARACTERS") && !Try("OCTETS") && _dialect.Db2Syntax && !Try("CODEUNITS32")) Try("CODEUNITS16");
        ExpectSymbol(")");
        if (n < 1) throw Err.Make("42611", "The length must be at least 1.", position);
        return new SqlType(code, (int)Math.Min(n, int.MaxValue));
    }

    private bool IsIntervalField(int at = 0) => Peek(at) is { Kind: TokenKind.Word, Text: "YEAR" or "MONTH" or "DAY" or "HOUR" or "MINUTE" or "SECOND" };

    private SqlType IntervalQualifier()
    {
        var position = Current.Start;
        var from = Field();
        int digits = 2, scale = 6;
        if (TrySymbol("("))
        {
            digits = Size();
            if (from == IntervalField.Second && TrySymbol(",")) scale = Size();
            ExpectSymbol(")");
        }
        var to = from;
        if (Try("TO"))
        {
            to = Field();
            if (to == IntervalField.Second && TrySymbol("(")) { scale = Size(); ExpectSymbol(")"); }
        }
        if (to < from || from <= IntervalField.Month != to <= IntervalField.Month) throw Err.Syntax("Invalid interval fields.", position);
        return new SqlType(from <= IntervalField.Month ? SqlTypeCode.IntervalYM : SqlTypeCode.IntervalDT, digits, to == IntervalField.Second ? Math.Min(scale, 7) : 0, from, to);

        IntervalField Field()
        {
            if (!IsIntervalField()) throw Unexpected("YEAR, MONTH, DAY, HOUR, MINUTE or SECOND");
            return Enum.Parse<IntervalField>(_tokens[_i++].Text, ignoreCase: true);
        }
    }

    // ---- Queries

    private bool StartsQuery(int at = 0) => Peek(at) is { Kind: TokenKind.Word, Text: "SELECT" or "VALUES" or "WITH" or "TABLE" } || _dialect.Duck && Peek(at) is { Kind: TokenKind.Word, Text: "FROM" or "PIVOT" or "PIVOT_WIDER" or "UNPIVOT" or "PIVOT_LONGER" };

    /// <summary>Whether a parenthesis here holds a query, possibly inside more of them.</summary>
    // Whether a comma stands behind the parentheses that open at the next token
    private bool EndsWithComma()
    {
        var (n, depth) = (1, 0);
        do
        {
            if (Peek(n).Kind == TokenKind.End) return false;
            if (IsSymbolAt(n, "(")) depth++;
            else if (IsSymbolAt(n, ")")) depth--;
            n++;
        } while (depth > 0);
        return IsSymbolAt(n, ",");
    }

    private bool StartsNestedQuery()
    {
        var n = 0;
        while (IsSymbolAt(n, "(")) n++;
        return n > 0 && StartsQuery(n);
    }

    private Query ParseQueryExpression(List<Cte>? given = null)
    {
        var with = given;
        var recursive = given != null;
        if (Try("WITH"))
        {
            recursive = Try("RECURSIVE") || _dialect.Db2Syntax || _dialect.TSql || _dialect.Oracle;
            with = Separated(() =>
            {
                var name = Name();
                var columns = IsSymbol("(") ? NameList() : null;
                Expect("AS");
                if (LikePg && (Try("MATERIALIZED") || Try("NOT", "MATERIALIZED"))) { }
                ExpectSymbol("(");
                if (LikePg && StartsChange)
                {
                    var change = _dialect.Duck ? DuckChange(null) : PgChange(null);
                    ExpectSymbol(")");
                    return new Cte(name, columns, new Query(new ValuesBody([]))) { Change = change };
                }
                var q = ParseQueryExpression();
                ExpectSymbol(")");
                if (Is("SEARCH") || Is("CYCLE")) throw Err.Unsupported(Current.Text + " in a recursive query", Current.Start);
                return new Cte(name, columns, q);
            });
        }
        // The rest is not a query, but a change that uses it
        if ((_dialect.TSql || LikePg || _dialect.MySql) && with != null && !StartsQuery() && !IsSymbol("(")) return new Query(new ValuesBody([])) { With = with };
        var body = ParseSetOperation();
        var order = Try("ORDER", "BY") ? ParseSortList() : null;
        Expr? offset = null, fetch = null;
        bool percent = false, ties = false;
        if (_dialect.Db2Syntax && Try("LIMIT"))
        {
            fetch = ParseAdditive();
            // LIMIT offset, count
            if (TrySymbol(",")) (offset, fetch) = (fetch, ParseAdditive());
            else if (Try("OFFSET")) offset = ParseAdditive();
            Db2QueryEnd();
            return new Query(body) { With = with, Recursive = recursive, OrderBy = order, Offset = offset, Fetch = fetch };
        }
        if (_dialect.Firebird) return FirebirdQuery(body, with, recursive, order);
        if (LikePg)
        {
            (offset, fetch, ties) = PgQueryEnd();
            if (ties && order == null) throw Err.Syntax("WITH TIES needs ORDER BY.", Previous.Start);
            return new Query(body) { With = with, Recursive = recursive, OrderBy = order, Offset = offset, Fetch = fetch, WithTies = ties, FetchPercent = _percent && fetch != null && _dialect.Duck };
        }
        if (_dialect.MySql)
        {
            (offset, fetch) = MyQueryEnd();
            return new Query(body) { With = with, Recursive = recursive, OrderBy = order, Offset = offset, Fetch = fetch };
        }
        if (Try("OFFSET"))
        {
            offset = ParseAdditive();
            if (!Try("ROWS")) Try("ROW");
        }
        if (Try("FETCH"))
        {
            if (!Try("FIRST")) Expect("NEXT");
            fetch = Is("ROW") || Is("ROWS") ? new LiteralExpr(SqlValue.Int(1), SqlType.Integer) : ParseAdditive();
            percent = Try("PERCENT");
            if (!Try("ROWS")) Expect("ROW");
            if (Try("WITH")) { Expect("TIES"); ties = true; }
            else Expect("ONLY");
            if (ties && order == null) throw Err.Syntax("WITH TIES needs ORDER BY.", Previous.Start);
        }
        if (_dialect.Db2Syntax) Db2QueryEnd();
        if (_dialect.Oracle) OracleQueryEnd();
        if (body is SelectBody { Top: { } top })
        {
            if (offset != null || fetch != null) throw Err.Syntax("TOP does not go with OFFSET.", top.Count.Pos);
            if (top.Ties && order == null) throw Err.Syntax("WITH TIES needs ORDER BY.", top.Count.Pos);
            (fetch, percent, ties) = (top.Count, top.Percent, top.Ties);
        }
        return new Query(body) { With = with, Recursive = recursive, OrderBy = order, Offset = offset, Fetch = fetch, FetchPercent = percent, WithTies = ties, For = _dialect.TSql ? TSqlQueryEnd() : null };
    }

    private QueryBody ParseSetOperation()
    {
        var left = ParseIntersect();
        while (Is("UNION") || Is("EXCEPT") || (_dialect.Db2Syntax || _dialect.Oracle) && Is("MINUS"))
        {
            var kind = _tokens[_i++].Text == "UNION" ? SetKind.Union : SetKind.Except;
            var all = Try("ALL");
            if (!all) Try("DISTINCT");
            var byName = _dialect.Duck && Try("BY", "NAME") && (kind == SetKind.Union ? true : throw Err.Syntax("Parser Error: Invalid combination of EXCEPT and BY NAME", Previous.Start));
            if (Is("CORRESPONDING")) throw Err.Unsupported("CORRESPONDING", Current.Start);
            left = new SetBody(kind, all, Limited(left), Limited(ParseIntersect())) { ByName = byName };
        }
        if (Is("MINUS")) throw Err.Syntax("ISO SQL writes EXCEPT instead of MINUS.", Current.Start);
        return left;
    }

    // TOP belongs to one side only
    private static QueryBody Limited(QueryBody b) => b is SelectBody { Top: { } t } s ? new NestedBody(new Query(b) { Fetch = t.Count, FetchPercent = t.Percent, Offset = s.Skip }) : b is SelectBody { Skip: { } skip } ? new NestedBody(new Query(b) { Offset = skip }) : b;

    private QueryBody ParseIntersect()
    {
        var left = ParseQueryPrimary();
        while (Try("INTERSECT"))
        {
            var all = Try("ALL");
            if (!all) Try("DISTINCT");
            left = new SetBody(SetKind.Intersect, all, Limited(left), Limited(ParseQueryPrimary()));
        }
        return left;
    }

    private QueryBody ParseQueryPrimary()
    {
        if (TrySymbol("("))
        {
            var q = ParseQueryExpression();
            ExpectSymbol(")");
            return new NestedBody(q);
        }
        if (Try("VALUES"))
        {
            // VALUES r, where r is a record
            if (_ps != null && !IsSymbol("(")) return new ValuesBody([[new PsSpreadExpr(ParsePrimary()) { Pos = Previous.Start }]]);
            return new ValuesBody(Separated(() =>
            {
                if (_dialect.MySql) Try("ROW");
                // ((SELECT ...), 2) is a row with a query in it
                if (!IsSymbol("(") || StartsNestedQuery() && !(IsSymbolAt(1, "(") && EndsWithComma())) return [ParseExpr()];
                _i++;
                var row = Separated(ParseExprOrDefault);
                ExpectSymbol(")");
                return row;
            }));
        }
        if (Try("TABLE"))
        {
            var position = Current.Start;
            return new SelectBody { Items = [new SelectItem(null, null, true, null, position)], From = [new NamedTable(QualifiedName("a table name"), null, null) { Pos = position }] };
        }
        if (_dialect.Duck && DuckQuery() is { } other) return other;
        Expect("SELECT");
        return ParseSelect();
    }

    private SelectBody ParseSelect(List<TableRef>? first = null)
    {
        TopClause? top = null;
        if (!_dialect.TSql && Is("TOP") && Peek().Kind is TokenKind.Number or TokenKind.Parameter || !_dialect.TSql && Is("TOP") && IsSymbolAt(1, "("))
            throw Err.Syntax("ISO SQL limits rows with FETCH FIRST n ROWS ONLY at the end of the query.", Current.Start);
        var (fire, skipped) = _dialect.Firebird ? FirebirdFirst() : default;
        var distinct = _dialect.MySql ? MySelectOptions() : Try("DISTINCT") || _dialect.Oracle && Try("UNIQUE");
        if (!distinct) Try("ALL");
        if (_dialect.TSql) top = ParseTop();
        List<Expr>? distinctOn = null;
        if (distinct && LikePg && Try("ON"))
        {
            ExpectSymbol("(");
            distinctOn = Separated(ParseExpr);
            ExpectSymbol(")");
            distinct = false;
        }
        if (_dialect.Duck && (Is("FROM") || Current.Kind == TokenKind.End || IsSymbol(")") || IsSymbol(";"))) throw Err.Syntax("Parser Error: SELECT clause without selection list", Current.Start);
        // PostgreSQL allows no columns at all, which EXISTS (SELECT FROM t) uses
        var items = _dialect.Postgres && Is("FROM") ? [new SelectItem(new LiteralExpr(SqlValue.Null, SqlType.Null), null, false, null, Current.Start)] : Separated(ParseSelectItem);
        ObjectName? into = null;
        if (_dialect.TSql && Try("INTO")) { into = QualifiedName("a table name"); _writes = true; }
        else if (_dialect.Postgres && Try("INTO"))
        {
            var own = Try("TEMPORARY") || Try("TEMP");
            if (!own) Try("UNLOGGED");
            Try("TABLE");
            into = QualifiedName("a table name");
            if (own) into = into with { Schema = "pg_temp" };
            _writes = true;
        }
        else if (_dialect.MySql) MyInto();
        else if (_dialect.Oracle) PsInto();
        if (Is("INTO")) throw Err.Syntax("ISO SQL creates a table from a query with CREATE TABLE name AS (query) WITH DATA.", Current.Start);
        if (_dialect.Oracle) CheckOracleItems(items);
        if (_dialect.Firebird) CheckFirebirdItems(items);
        var from = first ?? (Try("FROM") && !(_dialect.MySql && Try("DUAL")) ? Separated(ParseTableRef) : []);
        return ParseSelectEnd(new SelectBody { Distinct = distinct, DistinctOn = distinctOn, Items = items, From = from, Top = top ?? fire, Skip = skipped, Into = into });
    }

    // WHERE and what follows it
    private SelectBody ParseSelectEnd(SelectBody s)
    {
        var where = Try("WHERE") ? ParseExpr() : null;
        var connect = _dialect.Oracle ? Connection() : null;
        List<List<Expr>>? group = null;
        if (Try("GROUP", "BY"))
        {
            var unique = Try("DISTINCT");
            if (!unique) Try("ALL");
            group = [[]];
            if (_dialect.Duck && !unique && (Previous.Text == "ALL" || TrySymbol("*"))) group = [[new AllExpr { Pos = Previous.Start }]];
            else do
            {
                var sets = ParseGroupingElement();
                group = [.. group.SelectMany(g => sets.Select(s => (List<Expr>)[.. g, .. s]))];
            } while (TrySymbol(","));
            if (unique) throw Err.Unsupported("GROUP BY DISTINCT", Current.Start);
            // The older way to write ROLLUP and CUBE
            if ((_dialect.TSql || _dialect.MySql) && group.Count == 1 && (Try("WITH", "ROLLUP") || Try("WITH", "CUBE")))
            {
                var keys = group[0];
                group = Previous.Text == "ROLLUP" ? [.. Enumerable.Range(0, keys.Count + 1).Select(n => keys.Take(keys.Count - n).ToList())]
                    : [.. Enumerable.Range(0, 1 << keys.Count).Select(mask => keys.Where((_, k) => (mask >> (keys.Count - 1 - k) & 1) == 0).ToList())];
            }
        }
        var having = Try("HAVING") ? ParseExpr() : null;
        if (connect != null) connect = connect with { Siblings = Siblings() };
        Dictionary<string, WindowSpec>? windows = null;
        if (Try("WINDOW"))
        {
            windows = new(_dialect.Names);
            do
            {
                var name = Name();
                Expect("AS");
                windows[name] = ParseWindow();
            } while (TrySymbol(","));
        }
        if (_dialect.Firebird) FirebirdPlan();
        s = s with { Where = where, GroupBy = group, Having = having, Windows = windows, Connect = connect };
        return _dialect.Duck ? s with { Qualify = Try("QUALIFY") ? ParseExpr() : null, Sample = Try("USING", "SAMPLE") ? DuckSample() : null } : s;
    }

    private SelectItem ParseSelectItem()
    {
        var position = Current.Start;
        if (_dialect.TSql && TSqlAssignment() is { } assigned) return assigned;
        if (_dialect.Duck && IsSymbol("*") && IsAt(1, "COLUMNS") && IsSymbolAt(2, "(")) return new SelectItem(ParseExpr(), null, false, null, position);
        if (TrySymbol("*")) return _dialect.Duck ? DuckStar(null, position) : new SelectItem(null, null, true, null, position);
        if (_dialect.Postgres && IsSymbol("(") && Peek().Kind is TokenKind.Word or TokenKind.Quoted && IsSymbolAt(2, ")") && IsSymbolAt(3, ".") && IsSymbolAt(4, "*"))
        {
            _i += 5;
            return new SelectItem(null, null, true, [NameOf(_tokens[_i - 4])], position);
        }
        // name.* and schema.name.*
        for (var n = 0; n <= 2; n += 2)
        {
            if (Peek(n).Kind is not (TokenKind.Word or TokenKind.Quoted) || !IsSymbolAt(n + 1, ".")) break;
            if (!IsSymbolAt(n + 2, "*")) continue;
            var parts = Enumerable.Range(0, n / 2 + 1).Select(k => NameOf(Peek(k * 2))).ToArray();
            _i += n + 3;
            return _dialect.Duck ? DuckStar(parts, position) : new SelectItem(null, null, true, parts, position);
        }
        // alias = value
        string? alias = null;
        if (_dialect.TSql && Current.Kind is TokenKind.Quoted or TokenKind.String or TokenKind.Word && IsSymbolAt(1, "=") && (Current.Kind == TokenKind.String || IsName))
        {
            alias = NameOf(_tokens[_i]);
            _i += 2;
            return new SelectItem(ParseExpr(), alias, false, null, position);
        }
        var first = _i;
        var e = ParseExpr();
        if (_dialect.MySql) return MySelectItem(e, position);
        if ((_dialect.TSql || _dialect.Duck) && (Current.Kind == TokenKind.String || Is("AS") && Peek().Kind == TokenKind.String)) { Try("AS"); alias = _tokens[_i++].Text; }
        else if (Try("AS")) alias = Current.Kind == TokenKind.Word ? NameOf(_tokens[_i++]) : Name("a column name");
        else if (IsAlias) alias = Name();
        else if (_dialect.Oracle && e is not ColumnExpr) return new SelectItem(e, Unnamed(first), false, null, position) { Unnamed = true };
        return new SelectItem(e, alias, false, null, position);
    }

    private List<List<Expr>> ParseGroupingElement()
    {
        if (_dialect.Firebird) return [[ParseExpr()]];
        if (Try("ROLLUP"))
        {
            var parts = Parts();
            return [.. Enumerable.Range(0, parts.Count + 1).Select(n => parts.Take(parts.Count - n).SelectMany(p => p).ToList())];
        }
        if (Try("CUBE"))
        {
            var position = Previous.Start;
            var parts = Parts();
            if (parts.Count > 10) throw Err.Make("54000", "CUBE takes at most 10 elements.", position);
            return [.. Enumerable.Range(0, 1 << parts.Count).Select(mask => parts.Where((_, k) => (mask >> (parts.Count - 1 - k) & 1) == 0).SelectMany(p => p).ToList())];
        }
        if (Try("GROUPING", "SETS"))
        {
            ExpectSymbol("(");
            var sets = Separated(ParseGroupingElement).SelectMany(s => s).ToList();
            ExpectSymbol(")");
            return sets;
        }
        return [OneSet()];

        List<List<Expr>> Parts()
        {
            ExpectSymbol("(");
            var parts = Separated(OneSet);
            ExpectSymbol(")");
            return parts;
        }

        List<Expr> OneSet()
        {
            if (IsSymbol("(") && IsSymbolAt(1, ")")) { _i += 2; return []; }
            var e = ParseExpr();
            return e is RowExpr row ? row.Items : [e];
        }
    }

    private TableRef ParseTableRef()
    {
        var left = ParseTablePrimary();
        while (true)
        {
            var position = Current.Start;
            if (_dialect.TSql && TSqlTable(left, position) is { } more) { left = more; continue; }
            if (_dialect.Oracle && OracleTable(left, position) is { } turned) { left = turned; continue; }
            if (_dialect.MySql && MyJoin(left, position) is { } joined) { left = joined; continue; }
            if (_dialect.Duck && DuckJoin(left, position) is { } own) { left = own; continue; }
            if (Try("CROSS"))
            {
                if (Is("APPLY")) throw Err.Syntax("ISO SQL writes CROSS JOIN LATERAL (query).", Current.Start);
                Expect("JOIN");
                left = new JoinTable(JoinKind.Inner, left, ParseTablePrimary(), null, null, false) { Pos = position };
                continue;
            }
            var natural = Try("NATURAL");
            JoinKind kind;
            if (Try("INNER")) { kind = JoinKind.Inner; TSqlJoinHint(); Expect("JOIN"); }
            else if (Is("LEFT") || Is("RIGHT") || Is("FULL"))
            {
                kind = _tokens[_i++].Text switch { "LEFT" => JoinKind.Left, "RIGHT" => JoinKind.Right, _ => JoinKind.Full };
                Try("OUTER");
                TSqlJoinHint();
                Expect("JOIN");
            }
            else if (Try("JOIN")) kind = JoinKind.Inner;
            else if (natural) throw Unexpected("JOIN");
            else return left;

            if (natural) { left = new JoinTable(kind, left, ParseTablePrimary(), null, null, true) { Pos = position }; continue; }
            // A JOIN B JOIN C ON .. ON ..
            var right = ParseTablePrimary();
            if (!Is("ON") && !Is("USING")) right = Continue(right);
            if (Try("USING")) left = new JoinTable(kind, left, right, null, NameList(), false) { Pos = position };
            else
            {
                Expect("ON");
                left = new JoinTable(kind, left, right, ParseExpr(), null, false) { Pos = position };
            }
        }

        TableRef Continue(TableRef start)
        {
            var position = Current.Start;
            JoinKind kind;
            if (Try("INNER")) kind = JoinKind.Inner;
            else if (Is("LEFT") || Is("RIGHT") || Is("FULL"))
            {
                kind = _tokens[_i++].Text switch { "LEFT" => JoinKind.Left, "RIGHT" => JoinKind.Right, _ => JoinKind.Full };
                Try("OUTER");
            }
            else if (Is("JOIN")) kind = JoinKind.Inner;
            else return start;
            Expect("JOIN");
            var right = ParseTablePrimary();
            if (!Is("ON")) right = Continue(right);
            Expect("ON");
            return new JoinTable(kind, start, right, ParseExpr(), null, false) { Pos = position };
        }
    }

    private TableRef ParseTablePrimary(bool apply = false) => _dialect.Duck ? DuckTable() : TablePrimary(apply);

    private TableRef TablePrimary(bool apply)
    {
        var position = Current.Start;
        if (Is("FINAL") || Is("NEW") || Is("OLD"))
        {
            if (IsAt(1, "TABLE") && IsSymbolAt(2, "("))
            {
                var kind = _tokens[_i].Text switch { "FINAL" => DeltaKind.Final, "NEW" => DeltaKind.New, _ => DeltaKind.Old };
                _i += 3;
                if (!(Is("INSERT") || Is("UPDATE") || Is("DELETE") || Is("MERGE"))) throw Unexpected("INSERT, UPDATE, DELETE or MERGE");
                var change = ParseStatement();
                ExpectSymbol(")");
                _writes = true;
                var (a, c) = Correlation();
                return new DeltaTable(kind, change, a, c) { Pos = position };
            }
        }
        // Db2's older way to write LATERAL
        var lateral = apply || Try("LATERAL") || _dialect.Db2Syntax && IsSymbolAt(1, "(") && Try("TABLE");
        if (IsSymbol("("))
        {
            if (_dialect.Duck && StartsShow(1))
            {
                _i++;
                var shown = DuckShown();
                ExpectSymbol(")");
                return shown with { Alias = Correlation().Item1 };
            }
            if (StartsQuery(1) || lateral)
            {
                _i++;
                var q = ParseQueryExpression();
                ExpectSymbol(")");
                var (a, c) = Correlation();
                if (a == null && _dialect.MySql) throw Err.Make("42000", "Every derived table must have its own alias.", position).As(1248);
                // In DuckDB every subquery sees the tables to its left
                return new DerivedTable(q, lateral || _dialect.Duck, a, c) { Pos = position };
            }
            if (StartsNestedQuery())
            {
                // ((SELECT ..) UNION ..) AS t, or ((SELECT ..) AS t JOIN ..)
                var (mark, count) = (_i, _parameters.Count);
                try
                {
                    _i++;
                    var q = ParseQueryExpression();
                    ExpectSymbol(")");
                    var (a, c) = Correlation();
                    return new DerivedTable(q, _dialect.Duck, a, c) { Pos = position };
                }
                catch (DnpDbException)
                {
                    _i = mark;
                    _parameters.RemoveRange(count, _parameters.Count - count);
                }
            }
            _i++;
            var inner = ParseTableRef();
            ExpectSymbol(")");
            return inner;
        }
        if (LikePg && PgTableFunction() is { } rows) return rows;
        if (lateral && !apply) throw Unexpected("'('");
        if (_dialect.MySql && Is("JSON_TABLE") && IsSymbolAt(1, "(")) return MyJsonTable();
        if (_dialect.Oracle && Is("JSON_TABLE") && IsSymbolAt(1, "(")) return OracleJsonTable();
        if (_dialect.Oracle && PsTableOf() is { } collection) return collection;
        if (Is("UNNEST") && IsSymbolAt(1, "(") || Is("JSON_TABLE") && IsSymbolAt(1, "(")) throw Err.Unsupported(Current.Text, position);
        if (_dialect.TSql && TSqlTableFunction() is { } function) return function;
        if (_dialect.Postgres && Is("ONLY") && Peek().Kind is TokenKind.Word or TokenKind.Quoted) _i++;
        var name = QualifiedName("a table name");
        if (_dialect.TSql) TSqlTableHints();
        if (_dialect.Oracle) OracleSample();
        if (_dialect.MySql && TryWords("PARTITION")) NameList();
        if (_dialect.Firebird && TrySymbol("("))
        {
            List<Expr> args = IsSymbol(")") ? [] : Separated(ParseExpr);
            ExpectSymbol(")");
            var (called, names) = Correlation();
            return new FunctionTable(name.Name, args, null, called, names) { Pos = position, Call = new FunctionExpr(name.Name, args) { Path = name.Schema == null ? null : [name.Schema, name.Name], Pos = position } };
        }
        if (IsSymbol("(")) throw Err.Unsupported("A table function", position);
        var (alias, columns) = Correlation();
        if (_dialect.TSql) TSqlTableHints();
        if (_dialect.MySql) MyIndexHints();
        return new NamedTable(name, alias, columns) { Pos = position };

    }

    private (string?, List<string>?) Correlation()
    {
        string? alias = null;
        if (_fb != null && Is("AS") && IsAt(1, "CURSOR")) return (null, null);
        if (_dialect.Oracle && Is("AS") && !IsAt(1, "OF")) throw Err.Syntax("AS cannot stand before the alias of a table.", Current.Start).As(3048);
        if (Try("AS")) alias = Name();
        else if (IsAlias && !Is("CROSS")) alias = Name();
        if (alias == null) return (null, null);
        return (alias, IsSymbol("(") && !(_dialect.TSql && StartsTableHints) ? NameList() : null);
    }

    private List<SortItem> ParseSortList()
    {
        // ORDER BY ALL stands alone
        if (_dialect.Duck && (Is("ALL") || IsSymbol("*") && !IsAt(1, "COLUMNS"))) return [ParseSortItem()];
        return Separated(ParseSortItem);
    }

    private SortItem ParseSortItem()
    {
        var e = _dialect.Duck && (Try("ALL") || IsSymbol("*") && !IsAt(1, "COLUMNS") && TrySymbol("*")) ? new AllExpr { Pos = Previous.Start } : ParseExpr();
        var descending = Try("DESC");
        var bare = !descending && !Try("ASC");
        bool? nullsFirst = null;
        if (Try("NULLS"))
        {
            nullsFirst = Try("FIRST");
            if (nullsFirst == false) Expect("LAST");
        }
        return new SortItem(e, descending, nullsFirst) { Bare = bare };
    }

    private WindowSpec ParseWindow()
    {
        ExpectSymbol("(");
        string? name = null;
        if (IsName && !(Is("PARTITION") || Is("ROWS") || Is("RANGE") || Is("GROUPS"))) name = Name();
        var partition = Try("PARTITION", "BY") ? Separated(ParseExpr) : null;
        var order = Try("ORDER", "BY") ? ParseSortList() : null;
        var unit = FrameUnit.Range;
        FrameBound? start = null, end = null;
        var exclusion = FrameExclusion.NoOthers;
        if (Is("ROWS") || Is("RANGE") || Is("GROUPS") && !_dialect.Firebird)
        {
            unit = Enum.Parse<FrameUnit>(_tokens[_i++].Text, ignoreCase: true);
            if (Try("BETWEEN"))
            {
                start = Bound();
                Expect("AND");
                end = Bound();
            }
            else start = Bound();
            if (_dialect.Firebird && Is("EXCLUDE") && !IsAt(1, "NO")) throw Err.Make("HY000", "feature is not supported: window EXCLUDE clause", Current.Start).As(335544343);
            if (Try("EXCLUDE"))
            {
                if (Try("CURRENT", "ROW")) exclusion = FrameExclusion.CurrentRow;
                else if (Try("GROUP")) exclusion = FrameExclusion.Group;
                else if (Try("TIES")) exclusion = FrameExclusion.Ties;
                else { Expect("NO"); Expect("OTHERS"); }
            }
        }
        ExpectSymbol(")");
        return new WindowSpec(name, partition, order, unit, start, end, exclusion);

        FrameBound Bound()
        {
            if (Try("CURRENT", "ROW")) return new(BoundKind.CurrentRow, null);
            if (Try("UNBOUNDED")) return new(Preceding() ? BoundKind.UnboundedPreceding : BoundKind.UnboundedFollowing, null);
            var offset = ParseAdditive();
            return new(Preceding() ? BoundKind.Preceding : BoundKind.Following, offset);
        }

        bool Preceding()
        {
            if (Try("PRECEDING")) return true;
            Expect("FOLLOWING");
            return false;
        }
    }
}
