namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What the text of a MySQL database has besides: its names, types, operators and their order.</summary>
internal sealed partial class Parser
{
    private static HashSet<string> MySqlReserved => MySqlReserved_.All;
    private static class MySqlReserved_
    {
        public static readonly HashSet<string> All = new(
            ("ACCESSIBLE ADD ALL ALTER ANALYZE AND AS ASC ASENSITIVE BEFORE BETWEEN BIGINT BINARY BLOB BOTH BY CALL CASCADE CASE CHANGE CHAR CHARACTER CHECK COLLATE COLUMN CONDITION CONSTRAINT CONTINUE CONVERT CREATE CROSS " +
             "CUBE CUME_DIST CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP CURRENT_USER CURSOR DATABASE DATABASES DAY_HOUR DAY_MICROSECOND DAY_MINUTE DAY_SECOND DEC DECIMAL DECLARE DEFAULT DELAYED DELETE DENSE_RANK DESC " +
             "DESCRIBE DETERMINISTIC DISTINCT DISTINCTROW DIV DOUBLE DROP DUAL EACH ELSE ELSEIF EMPTY ENCLOSED ESCAPED EXCEPT EXISTS EXIT EXPLAIN FALSE FETCH FIRST_VALUE FLOAT FOR FORCE FOREIGN FROM FULLTEXT FUNCTION " +
             "GENERATED GET GRANT GROUP GROUPING GROUPS HAVING HIGH_PRIORITY HOUR_MICROSECOND HOUR_MINUTE HOUR_SECOND IF IGNORE IN INDEX INFILE INNER INOUT INSENSITIVE INSERT INT INTEGER INTERSECT INTERVAL INTO IS ITERATE " +
             "JOIN JSON_TABLE KEY KEYS KILL LAG LAST_VALUE LATERAL LEAD LEADING LEAVE LEFT LIKE LIMIT LINEAR LINES LOAD LOCALTIME LOCALTIMESTAMP LOCK LONG LONGBLOB LONGTEXT LOOP LOW_PRIORITY MATCH MEDIUMBLOB MEDIUMINT " +
             "MEDIUMTEXT MINUTE_MICROSECOND MINUTE_SECOND MOD MODIFIES NATURAL NOT NO_WRITE_TO_BINLOG NTH_VALUE NTILE NULL NUMERIC OF ON OPTIMIZE OPTION OPTIONALLY OR ORDER OUT OUTER OUTFILE OVER PARTITION PERCENT_RANK " +
             "PRECISION PRIMARY PROCEDURE PURGE RANGE RANK READ READS REAL RECURSIVE REFERENCES REGEXP RELEASE RENAME REPEAT REPLACE REQUIRE RESIGNAL RESTRICT RETURN REVOKE RIGHT RLIKE ROW ROWS ROW_NUMBER SCHEMA SCHEMAS " +
             "SECOND_MICROSECOND SELECT SENSITIVE SEPARATOR SET SHOW SIGNAL SMALLINT SPATIAL SPECIFIC SQL SQLEXCEPTION SQLSTATE SQLWARNING SQL_BIG_RESULT SQL_CALC_FOUND_ROWS SQL_SMALL_RESULT STARTING STORED STRAIGHT_JOIN " +
             "SYSTEM TABLE TERMINATED THEN TINYBLOB TINYINT TINYTEXT TO TRAILING TRIGGER TRUE UNDO UNION UNIQUE UNLOCK UNSIGNED UPDATE USAGE USE USING UTC_DATE UTC_TIME UTC_TIMESTAMP VALUES VARBINARY VARCHAR VARCHARACTER " +
             "VARYING VIRTUAL WHEN WHERE WHILE WINDOW WITH WRITE XOR YEAR_MONTH ZEROFILL").Split(' '));
    }

    // Functions whose names are reserved words
    private static HashSet<string> MyCalls => MyCalls_.All;
    private static class MyCalls_
    {
        public static readonly HashSet<string> All =
        [
            "CHAR", "IF", "LEFT", "RIGHT", "REPEAT", "REPLACE", "INSERT", "MOD", "DATABASE", "SCHEMA", "CONVERT", "VALUES", "CURRENT_USER", "RANK", "DENSE_RANK", "ROW_NUMBER", "PERCENT_RANK", "CUME_DIST", "NTILE", "LAG",
            "LEAD", "FIRST_VALUE", "LAST_VALUE", "NTH_VALUE", "GROUPING", "INTERVAL"
        ];
    }

    private bool IsWords(params ReadOnlySpan<string> words)
    {
        for (var n = 0; n < words.Length; n++) if (!IsAt(n, words[n])) return false;
        return true;
    }

    private bool TryWords(params ReadOnlySpan<string> words)
    {
        if (!IsWords(words)) return false;
        _i += words.Length;
        return true;
    }

    private static LiteralExpr Number(long n, int position = -1) => new(SqlValue.Int(n), SqlType.BigInt) { Pos = position };
    private static LiteralExpr Text(string s, int position = -1) => new(SqlValue.Str(s), SqlType.VarChar) { Pos = position };

    // ---- Types

    private SqlType MySqlType()
    {
        var position = Current.Start;
        if (Current.Kind != TokenKind.Word) throw Unexpected("a type");
        var word = _tokens[_i++].Text;
        switch (word)
        {
            case "BOOL" or "BOOLEAN": return SqlType.TinyInt with { Length = 1 };
            case "TINYINT" or "INT1": return Integer(SqlTypeCode.TinyInt, Variant.Byte);
            case "SMALLINT" or "INT2": return Integer(SqlTypeCode.SmallInt, Variant.Unsigned);
            case "MEDIUMINT" or "INT3" or "MIDDLEINT": return Integer(SqlTypeCode.Integer, Variant.MediumUnsigned) is { Variant: Variant.None } m ? m with { Variant = Variant.Medium } : new SqlType(SqlTypeCode.Integer) { Variant = Variant.MediumUnsigned };
            case "INT" or "INTEGER" or "INT4": return Integer(SqlTypeCode.Integer, Variant.Unsigned);
            case "BIGINT" or "INT8": return Integer(SqlTypeCode.BigInt, Variant.Unsigned) is { Variant: Variant.Unsigned } ? MySqlText.UnsignedLong : SqlType.BigInt;
            case "DECIMAL" or "NUMERIC" or "DEC" or "FIXED":
                int precision = 10, scale = 0;
                if (TrySymbol("("))
                {
                    precision = Size();
                    if (TrySymbol(",")) scale = Size();
                    ExpectSymbol(")");
                }
                Signs();
                if (scale > precision) throw Err.Make("42000", "The scale is larger than the precision.", position).As(1427);
                if (precision > 65) throw Err.Make("42000", $"{word} has at most 65 digits, not {precision}.", position).As(1426);
                return new SqlType(SqlTypeCode.Numeric, precision == 0 ? 10 : precision, Math.Min(scale, SqlType.MaxPrecision));
            case "FLOAT" or "FLOAT4":
                var bits = 24;
                if (TrySymbol("(")) { bits = Size(); if (TrySymbol(",")) { Size(); bits = 24; } ExpectSymbol(")"); }
                Signs();
                return bits <= 24 ? SqlType.Real : SqlType.Double;
            case "DOUBLE" or "REAL" or "FLOAT8":
                if (word == "DOUBLE") Try("PRECISION");
                if (TrySymbol("(")) { Size(); ExpectSymbol(","); Size(); ExpectSymbol(")"); }
                Signs();
                return SqlType.Double;
            case "BIT": return new SqlType(SqlTypeCode.Numeric, Width() ?? 1) { Variant = Variant.Bits };
            case "YEAR": Width(); return SqlType.SmallInt with { Variant = Variant.Year };
            case "DATE": return SqlType.Date;
            case "TIME": return MySqlText.Time(Fraction());
            case "DATETIME": return new SqlType(SqlTypeCode.Timestamp, -1, Fraction());
            case "TIMESTAMP": return new SqlType(SqlTypeCode.TimestampTz, -1, Fraction());
            case "CHAR" or "CHARACTER" or "NCHAR" or "NATIONAL":
                if (word == "NATIONAL") { if (Try("VARCHAR")) return OfText(SqlTypeCode.VarChar, Width()); if (!Try("CHARACTER")) Expect("CHAR"); }
                if (Try("VARYING")) return OfText(SqlTypeCode.VarChar, Width());
                return OfText(SqlTypeCode.Char, Width() ?? 1);
            case "VARCHAR" or "VARCHARACTER" or "NVARCHAR":
                return OfText(SqlTypeCode.VarChar, Width() ?? throw Unexpected("'('"));
            case "TINYTEXT": return OfText(SqlTypeCode.Clob, 255);
            case "TEXT": Width(); return OfText(SqlTypeCode.Clob, 65535);
            case "MEDIUMTEXT": return OfText(SqlTypeCode.Clob, 16777215);
            case "LONGTEXT": return OfText(SqlTypeCode.Clob, -1);
            case "LONG": if (Try("VARBINARY")) return new SqlType(SqlTypeCode.Blob, 16777215); Try("VARCHAR"); return OfText(SqlTypeCode.Clob, 16777215);
            case "BINARY": return new SqlType(SqlTypeCode.Binary, Width() ?? 1);
            case "VARBINARY": return new SqlType(SqlTypeCode.VarBinary, Width() ?? throw Unexpected("'('"));
            case "TINYBLOB": return new SqlType(SqlTypeCode.Blob, 255);
            case "BLOB": Width(); return new SqlType(SqlTypeCode.Blob, 65535);
            case "MEDIUMBLOB": return new SqlType(SqlTypeCode.Blob, 16777215);
            case "LONGBLOB": return SqlType.Blob;
            case "JSON": return SqlType.Jsonb;
            case "SERIAL": throw Err.Unsupported("SERIAL here", position);
            case "ENUM" or "SET":
            {
                ExpectSymbol("(");
                var labels = Separated(() => Current.Kind == TokenKind.String ? _tokens[_i++].Text.TrimEnd(' ') : throw Unexpected("a string"));
                ExpectSymbol(")");
                Collation(false);
                if (labels.Distinct(StringComparer.OrdinalIgnoreCase).Count() < labels.Count) throw Err.Make("HY000", $"The {word} has a value twice.", position).As(1291);
                return MySqlText.EnumOf(labels, word == "SET");
            }
            case "GEOMETRY" or "POINT" or "LINESTRING" or "POLYGON" or "VECTOR" or "MULTIPOINT" or "MULTILINESTRING" or "MULTIPOLYGON" or "GEOMETRYCOLLECTION": throw Err.Unsupported(word, position);
        }
        throw Err.Make("42000", $"Unknown type {word}.", position).As(1064);

        int? Width()
        {
            if (!TrySymbol("(")) return null;
            var n = Size();
            ExpectSymbol(")");
            return n;
        }

        int Fraction() => Width() switch { null => 0, { } n when n <= 6 => n, var n => throw Err.Make("42000", $"Seconds have at most 6 decimals, not {n}.", position).As(1426) };

        bool Signs()
        {
            var unsigned = false;
            while (true)
            {
                if (Try("UNSIGNED") || Try("ZEROFILL")) unsigned = true;
                else if (!Try("SIGNED")) return unsigned;
            }
        }

        SqlType Integer(SqlTypeCode code, Variant unsigned)
        {
            var width = Width();
            return Signs() ? new SqlType(code) { Variant = unsigned } : new SqlType(code, code == SqlTypeCode.TinyInt && width == 1 ? 1 : -1);
        }

        SqlType OfText(SqlTypeCode code, int? length)
        {
            var (variant, binary) = Collation(true);
            if (binary) return new SqlType(code == SqlTypeCode.Char ? SqlTypeCode.Binary : code == SqlTypeCode.VarChar ? SqlTypeCode.VarBinary : SqlTypeCode.Blob, length ?? -1);
            return new SqlType(code, length ?? -1) { Variant = variant };
        }
    }

    // CHARACTER SET x COLLATE y; the second says whether the text is one of bytes
    private bool _collated;
    private (Variant, bool) Collation(bool allowsBinary)
    {
        var (variant, binary) = (Variant.None, false);
        while (true)
        {
            if (Is("CHARACTER") || Is("CHARSET") || Is("COLLATE")) _collated = true;
            if (TryWords("CHARACTER", "SET") || Try("CHARSET"))
            {
                TrySymbol("=");
                var set = Current.Kind == TokenKind.String || Is("BINARY") ? _tokens[_i++].Text : Name("a character set");
                if (set.Equals("binary", StringComparison.OrdinalIgnoreCase)) binary = allowsBinary;
                else variant = MySqlText.OfCharset(set);
            }
            else if (Try("COLLATE")) variant = CollationName();
            else if (Is("BINARY") && !IsSymbolAt(1, "(")) { _i++; variant = Variant.Bin; }
            else return (variant, binary);
        }
    }

    private Variant CollationName()
    {
        TrySymbol("=");
        var position = Current.Start;
        var name = Current.Kind == TokenKind.String || Is("BINARY") ? _tokens[_i++].Text : Name("a collation");
        return MySqlText.Collation(name) ?? throw Err.Make("HY000", $"Unknown collation '{name}'.", position).As(1273);
    }

    // ---- Expressions, from the operators that bind least to those that bind most

    private Expr MyExpr()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var left = MyXor();
        while (Is("OR")) left = new BinaryExpr(BinOp.Or, left, MyXor(_i++)) { Pos = left.Pos };
        return left;
    }

    private Expr MyXor(int _ = 0)
    {
        var left = MyAnd();
        while (Is("XOR")) left = new FunctionExpr("XOR", [left, MyAnd(_i++)]) { Pos = left.Pos };
        return left;
    }

    private Expr MyAnd(int _ = 0)
    {
        var left = MyNot();
        while (Is("AND")) left = new BinaryExpr(BinOp.And, left, MyNot(_i++)) { Pos = left.Pos };
        return left;
    }

    private Expr MyNot(int _ = 0)
    {
        var position = Current.Start;
        if (Try("NOT")) return new NotExpr(MyNot()) { Pos = position };
        // @a := value
        if (Current is { Kind: TokenKind.Parameter, Text.Length: > 0 } variable && IsSymbolAt(1, ":="))
        {
            _i += 2;
            _assigns = true;
            return new FunctionExpr(":=", [Text(variable.Text), MyExpr()]) { Pos = position };
        }
        return MyComparison();
    }

    private Expr MyComparison()
    {
        var left = MyPredicate();
        while (true)
        {
            var position = Current.Start;
            if (Current.Kind == TokenKind.Symbol && IsComparison(Current.Text, out var op))
            {
                _i++;
                if ((Is("ALL") || Is("ANY") || Is("SOME")) && IsSymbolAt(1, "("))
                {
                    var all = _tokens[_i++].Text == "ALL";
                    left = new QuantifiedExpr(left, op, all, ParenthesizedQuery()) { Pos = position };
                }
                else left = new BinaryExpr(op, left, MyPredicate()) { Pos = position };
            }
            else if (TrySymbol("<=>")) left = new IsDistinctExpr(left, MyPredicate(), true) { Pos = position };
            else if (Try("IS"))
            {
                var not = Try("NOT");
                if (Try("NULL")) left = new IsNullExpr(left, not) { Pos = position };
                else if (Try("TRUE")) left = new IsTruthExpr(left, true, not) { Pos = position };
                else if (Try("FALSE")) left = new IsTruthExpr(left, false, not) { Pos = position };
                else if (Try("UNKNOWN")) left = new IsTruthExpr(left, null, not) { Pos = position };
                else throw Unexpected("NULL, TRUE, FALSE or UNKNOWN");
            }
            else return left;
        }
    }

    private Expr MyPredicate()
    {
        var left = MyBits();
        var position = Current.Start;
        if (Current.Kind != TokenKind.Word) return left;
        if (Is("MEMBER"))
        {
            _i++;
            Try("OF");
            ExpectSymbol("(");
            var array = MyExpr();
            ExpectSymbol(")");
            return new FunctionExpr("MEMBER OF", [left, array]) { Pos = position };
        }
        if (Is("SOUNDS") && IsAt(1, "LIKE")) { _i += 2; return new BinaryExpr(BinOp.Eq, Soundex(left), Soundex(MyBits())) { Pos = position }; }
        var not = Is("NOT") && Peek() is { Kind: TokenKind.Word, Text: "BETWEEN" or "IN" or "LIKE" or "REGEXP" or "RLIKE" };
        if (not) _i++;
        if (Try("BETWEEN"))
        {
            var low = MyBits();
            Expect("AND");
            return new BetweenExpr(left, low, MyPredicate(), false, not) { Pos = position };
        }
        if (Try("IN"))
        {
            if (IsSymbol("(") && StartsQuery(1) || StartsNestedQuery() && !ScalarList()) return new InQueryExpr(left, ParenthesizedQuery(), not) { Pos = position };
            ExpectSymbol("(");
            var items = Separated(MyExpr);
            ExpectSymbol(")");
            return new InListExpr(left, items, not) { Pos = position };
        }
        if (Try("LIKE"))
        {
            var pattern = MySimple();
            return new LikeExpr(left, pattern, Try("ESCAPE") ? MySimple() : null, not, false) { Pos = position };
        }
        if (Try("REGEXP") || Try("RLIKE"))
        {
            Expr like = new FunctionExpr("REGEXP_LIKE", [left, MyBits()]) { Pos = position };
            return not ? new NotExpr(like) { Pos = position } : like;
        }
        return left;

        static Expr Soundex(Expr e) => new FunctionExpr("SOUNDEX", [e]) { Pos = e.Pos };
    }

    /// <summary>What stands on one side of a comparison.</summary>
    private Expr MyBits()
    {
        var left = MyBitAnd();
        while (IsSymbol("|")) left = Operator("|", left, MyBitAnd(_i++));
        return left;
    }

    private static FunctionExpr Operator(string op, Expr l, Expr r) => new(op, [l, r]) { Pos = l.Pos };

    private Expr MyBitAnd(int _ = 0)
    {
        var left = MyShift();
        while (IsSymbol("&")) left = Operator("&", left, MyShift(_i++));
        return left;
    }

    private Expr MyShift(int _ = 0)
    {
        var left = MySum();
        while (IsSymbol("<<") || IsSymbol(">>")) { var op = _tokens[_i++].Text; left = Operator(op, left, MySum()); }
        return left;
    }

    private Expr MySum()
    {
        var position = Current.Start;
        Expr left;
        // INTERVAL 1 DAY + date
        if (Is("INTERVAL") && !IsIntervalCall())
        {
            _i++;
            var (amount, unit) = MyInterval();
            ExpectSymbol("+");
            left = new FunctionExpr("DATE_ADD", [MyProduct(), amount, unit]) { Pos = position };
        }
        else left = MyProduct();
        while (IsSymbol("+") || IsSymbol("-"))
        {
            var t = _tokens[_i++];
            if (Is("INTERVAL") && !IsIntervalCall())
            {
                _i++;
                var (amount, unit) = MyInterval();
                left = new FunctionExpr(t.Text == "+" ? "DATE_ADD" : "DATE_SUB", [left, amount, unit]) { Pos = position };
                continue;
            }
            left = new BinaryExpr(t.Text == "+" ? BinOp.Add : BinOp.Sub, left, MyProduct()) { Pos = t.Start };
        }
        return left;
    }

    // INTERVAL(5, 1, 10) is a function
    private bool IsIntervalCall()
    {
        if (!IsSymbolAt(1, "(")) return false;
        var depth = 0;
        for (var n = 1; Peek(n).Kind != TokenKind.End; n++)
        {
            if (IsSymbolAt(n, "(")) depth++;
            else if (IsSymbolAt(n, ")") && --depth == 0) return false;
            else if (depth == 1 && IsSymbolAt(n, ",")) return true;
        }
        return false;
    }

    private static HashSet<string> MyUnits => MyUnits_.All;
    private static class MyUnits_
    {
        public static readonly HashSet<string> All =
        [
            "MICROSECOND", "SECOND", "MINUTE", "HOUR", "DAY", "WEEK", "MONTH", "QUARTER", "YEAR", "SECOND_MICROSECOND", "MINUTE_MICROSECOND", "MINUTE_SECOND", "HOUR_MICROSECOND", "HOUR_SECOND", "HOUR_MINUTE",
            "DAY_MICROSECOND", "DAY_SECOND", "DAY_MINUTE", "DAY_HOUR", "YEAR_MONTH"
        ];
    }

    // What stands behind INTERVAL
    private (Expr Amount, Expr Unit) MyInterval()
    {
        var amount = MyExpr();
        return (amount, MyUnit());
    }

    private LiteralExpr MyUnit()
    {
        var t = Current;
        var word = t.Kind == TokenKind.Word && t.Text.StartsWith("SQL_TSI_") ? t.Text[8..] : t.Text;
        if (t.Kind != TokenKind.Word || !MyUnits.Contains(word)) throw Unexpected("a unit such as DAY");
        _i++;
        return Text(word, t.Start);
    }

    private Expr MyProduct()
    {
        var left = MyPower();
        while (IsSymbol("*") || IsSymbol("/") || IsSymbol("%") || Is("DIV") || Is("MOD"))
        {
            var t = _tokens[_i++];
            var right = MyPower();
            left = t.Text switch
            {
                "*" => new BinaryExpr(BinOp.Mul, left, right) { Pos = t.Start },
                "/" => new BinaryExpr(BinOp.Div, left, right) { Pos = t.Start },
                "DIV" => new FunctionExpr("DIV", [left, right]) { Pos = t.Start },
                _ => new FunctionExpr("%", [left, right]) { Pos = t.Start }
            };
        }
        return left;
    }

    private Expr MyPower()
    {
        var left = MyConcat();
        while (IsSymbol("^")) left = Operator("^", left, MyConcat(_i++));
        return left;
    }

    // || of PIPES_AS_CONCAT
    private Expr MyConcat(int _ = 0)
    {
        var left = MySimple();
        while (IsSymbol("||")) left = new FunctionExpr("CONCAT", [left, MySimple(_i++)]) { Pos = left.Pos };
        return left;
    }

    private Expr MySimple(int _ = 0)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var position = Current.Start;
        Expr e;
        if (TrySymbol("+")) return MySimple();
        if (TrySymbol("~")) return new FunctionExpr("~", [MySimple()]) { Pos = position };
        if (TrySymbol("!")) return new NotExpr(MySimple()) { Pos = position };
        if (Try("BINARY")) return new CastExpr(MySimple(), SqlType.VarBinary) { Pos = position };
        if (TrySymbol("-"))
        {
            e = MySimple();
            return e is LiteralExpr { Value: { Kind: Kind.Integer, Bits: > 0 } n } l ? new LiteralExpr(SqlValue.Int(-n.Bits), l.Type) { Pos = position }
                : e is LiteralExpr { Value.Kind: Kind.Decimal, Type.Variant: Variant.None } d ? new LiteralExpr(SqlValue.Dec(-d.Value.AsDecimal), d.Type) { Pos = position }
                : e is LiteralExpr { Value.Kind: Kind.Double } f ? new LiteralExpr(SqlValue.Dbl(-f.Value.AsDouble), f.Type) { Pos = position }
                : e is LiteralExpr { Type.Variant: Variant.Unsigned } u && u.Value.AsDecimal == 9223372036854775808m ? new LiteralExpr(SqlValue.Int(long.MinValue), SqlType.BigInt) { Pos = position }
                : new NegateExpr(e) { Pos = position };
        }
        e = MyPrimary();
        while (true)
        {
            if (Try("COLLATE")) e = new CollateExpr(e, false) { Pos = position, Collation = CollationName() };
            else if (IsSymbol("->") || IsSymbol("->>"))
            {
                var unquotes = _tokens[_i++].Text == "->>";
                if (Current.Kind != TokenKind.String) throw Unexpected("a path as a string");
                e = new FunctionExpr("JSON_EXTRACT", [e, Text(_tokens[_i++].Text, position)]) { Pos = position };
                if (unquotes) e = new FunctionExpr("JSON_UNQUOTE", [e]) { Pos = position };
            }
            else return e;
        }
    }

    private Expr MyPrimary()
    {
        var t = Current;
        switch (t.Kind)
        {
            case TokenKind.Number: _i++; return new LiteralExpr(t.Value, MySqlText.TypeOf(t.Value)) { Pos = t.Start };
            case TokenKind.String: _i++; return new LiteralExpr(SqlValue.Str(t.Text), new SqlType(SqlTypeCode.VarChar, t.Text.Length)) { Pos = t.Start };
            case TokenKind.Binary: _i++; return new LiteralExpr(t.Value, new SqlType(SqlTypeCode.VarBinary, t.Value.AsBytes.Length)) { Pos = t.Start };
            case TokenKind.Parameter:
                _i++;
                return new ParamExpr(MyParameter(t)) { Pos = t.Start, Name = t.Text };
            case TokenKind.Symbol when t.Text == "(": return ParseParenthesis();
            case TokenKind.Symbol when t.Text == "{":
                // {d '2024-01-31'} and {fn NOW()}
                _i++;
                var kind = Current.Kind == TokenKind.Word ? _tokens[_i++].Text : throw Unexpected("D, T, TS or FN");
                var inner = kind is "D" or "T" or "TS" && Current.Kind == TokenKind.String ? MyMoment(kind == "D" ? "DATE" : kind == "T" ? "TIME" : "TIMESTAMP", _tokens[_i++].Text, t.Start) : MyExpr();
                ExpectSymbol("}");
                return inner;
            case TokenKind.Quoted: return MyVariableValue() ?? (Expr?)MyOwnCall() ?? ParseNameOrCall();
            case TokenKind.Word: break;
            default: throw Unexpected("an expression");
        }
        if (t.Text.StartsWith("@@")) { _i++; return new FunctionExpr("@@", [Text(t.Text[2..])]) { Pos = t.Start }; }
        switch (t.Text)
        {
            case "NULL": _i++; return new LiteralExpr(SqlValue.Null, SqlType.Null) { Pos = t.Start };
            case "TRUE": _i++; return Number(1, t.Start) with { Type = SqlType.BigInt with { Length = 1 } };
            case "FALSE": _i++; return Number(0, t.Start) with { Type = SqlType.BigInt with { Length = 1 } };
            case "CASE": return ParseCase();
            case "EXISTS": _i++; return new ExistsExpr(ParenthesizedQuery()) { Pos = t.Start };
            case "ROW" when IsSymbolAt(1, "("):
                _i += 2;
                var items = Separated(MyExpr);
                ExpectSymbol(")");
                return new RowExpr(items) { Pos = t.Start };
            case "DEFAULT" when IsSymbolAt(1, "("):
                _i += 2;
                var column = ParseNameOrCall();
                ExpectSymbol(")");
                return new FunctionExpr("DEFAULT OF", [column]) { Pos = t.Start };
            case "DATE" or "TIME" or "TIMESTAMP" when Peek().Kind == TokenKind.String: _i += 2; return MyMoment(t.Text, Previous.Text, t.Start);
            case "CAST":
            {
                _i++;
                ExpectSymbol("(");
                var e = MyExpr();
                if (Try("AT")) throw Err.Unsupported("AT TIME ZONE in CAST", Previous.Start);
                Expect("AS");
                var type = MyCastType();
                if (Is("ARRAY")) throw Err.Unsupported("CAST ... AS ... ARRAY", Current.Start);
                ExpectSymbol(")");
                return new CastExpr(e, type) { Pos = t.Start };
            }
            case "CONVERT" when IsSymbolAt(1, "("):
            {
                _i += 2;
                var e = MyExpr();
                if (Try("USING"))
                {
                    var set = Is("BINARY") ? _tokens[_i++].Text : Name("a character set");
                    ExpectSymbol(")");
                    return new CastExpr(e, set.Equals("binary", StringComparison.OrdinalIgnoreCase) ? SqlType.VarBinary : SqlType.VarChar) { Pos = t.Start };
                }
                ExpectSymbol(",");
                var type = MyCastType();
                ExpectSymbol(")");
                return new CastExpr(e, type) { Pos = t.Start };
            }
            case "CURRENT_DATE" or "CURRENT_TIME" or "CURRENT_TIMESTAMP" or "LOCALTIME" or "LOCALTIMESTAMP" or "UTC_DATE" or "UTC_TIME" or "UTC_TIMESTAMP" or "CURRENT_USER":
                _i++;
                var args = new List<Expr>();
                if (TrySymbol("(")) { if (!IsSymbol(")")) args.Add(Number(Size())); ExpectSymbol(")"); }
                return new FunctionExpr(t.Text, args) { Pos = t.Start };
            case "MATCH": throw Err.Unsupported("MATCH ... AGAINST", t.Start);
        }
        if (MyVariableValue() is { } variable) return variable;
        if (MyOwnCall() is { } own) return own;
        if (IsReserved(t.Text) && !(MyCalls.Contains(t.Text) && IsSymbolAt(1, "("))) throw Unexpected("an expression");
        return ParseNameOrCall();
    }

    // shop.with_tax(price), and names of functions in quotes
    private FunctionExpr? MyOwnCall()
    {
        var first = Current;
        var n = IsSymbolAt(1, ".") && Peek(2).Kind is TokenKind.Word or TokenKind.Quoted ? 3 : 1;
        if (!IsSymbolAt(n, "(") || n == 1 && first.Kind == TokenKind.Word) return null;
        _i += n + 1;
        var name = NameOf(_tokens[_i - 2]);
        var args = new List<Expr>();
        if (!IsSymbol(")")) args = Separated(MyExpr);
        ExpectSymbol(")");
        var called = new ObjectName(n == 3 ? NameOf(first) : null, name);
        _making?.Called.Add((MyProgram.Function, called));
        return new FunctionExpr(n == 3 ? "." + name : name.ToUpperInvariant(), args) { Pos = first.Start, Called = called };
    }

    private int MyParameter(Token t)
    {
        if (_making is { } m)
        {
            if (t.Text.Length == 0) throw Err.Syntax("A program has no parameters of a command.", t.Start);
            var slot = m.Variables.FindIndex(v => string.Equals(v.Name, "@" + t.Text, StringComparison.OrdinalIgnoreCase));
            return slot >= 0 ? slot : m.Add("@" + t.Text, SqlType.VarChar);
        }
        var index = t.Text.Length == 0 ? -1 : _parameters.FindIndex(p => string.Equals(p, t.Text, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) return index;
        _parameters.Add(t.Text.Length == 0 ? null : t.Text);
        return _parameters.Count - 1;
    }

    private static LiteralExpr MyMoment(string kind, string text, int position)
    {
        var type = kind == "DATE" ? SqlType.Date : kind == "TIME" ? MySqlText.Time(MySqlText.Digits(text)) : new SqlType(SqlTypeCode.Timestamp, -1, MySqlText.Digits(text));
        return new LiteralExpr(MySqlText.Moment(text, type, kind == "DATE") ?? throw Err.Make("HY000", $"'{text}' is not a valid {kind}.", position).As(1525), type) { Pos = position };
    }

    private SqlType MyCastType()
    {
        var position = Current.Start;
        if (Try("SIGNED")) { if (!Try("INTEGER")) Try("INT"); return SqlType.BigInt; }
        if (Try("UNSIGNED")) { if (!Try("INTEGER")) Try("INT"); return MySqlText.UnsignedLong; }
        if (!(Current is { Kind: TokenKind.Word, Text: "CHAR" or "CHARACTER" or "NCHAR" or "BINARY" or "DATE" or "DATETIME" or "TIME" or "DECIMAL" or "DEC" or "DOUBLE" or "FLOAT" or "REAL" or "JSON" or "YEAR" }))
            throw Unexpected("a type that CAST knows, such as CHAR, SIGNED or DECIMAL");
        var open = !IsSymbolAt(1, "(");
        var type = MySqlType();
        if (type.Code == SqlTypeCode.Numeric && type.Length > SqlType.MaxPrecision) type = type with { Length = SqlType.MaxPrecision };
        return type.Code switch
        {
            SqlTypeCode.Char => type with { Code = SqlTypeCode.VarChar, Length = open ? -1 : type.Length },
            SqlTypeCode.Binary => open ? SqlType.VarBinary : type,
            _ => type
        };
    }

    // ---- Calls that are written in a way of their own

    private Expr MyCall(Token name)
    {
        var position = name.Start;
        switch (name.Text)
        {
            case "COUNT" when Is("DISTINCT"):
            {
                _i++;
                var values = Separated(MyExpr);
                ExpectSymbol(")");
                return ParseTail(new FunctionExpr("COUNT", values) { Pos = position, Distinct = true });
            }
            case "GROUP_CONCAT":
            {
                var distinct = Try("DISTINCT");
                var values = Separated(MyExpr);
                var order = Try("ORDER", "BY") ? ParseSortList() : null;
                var separator = Try("SEPARATOR") ? Current.Kind == TokenKind.String ? _tokens[_i++].Text : throw Unexpected("a string") : ",";
                ExpectSymbol(")");
                return ParseTail(new FunctionExpr("GROUP_CONCAT", values) { Pos = position, Distinct = distinct, WithinGroup = order, Options = new() { ["SEPARATOR"] = separator } });
            }
            case "DATE_ADD" or "DATE_SUB" or "ADDDATE" or "SUBDATE":
            {
                var date = MyExpr();
                ExpectSymbol(",");
                var called = name.Text is "DATE_ADD" or "ADDDATE" ? "DATE_ADD" : "DATE_SUB";
                Expr amount, unit;
                if (Try("INTERVAL")) (amount, unit) = MyInterval();
                else (amount, unit) = (MyExpr(), Text("DAY"));
                ExpectSymbol(")");
                return new FunctionExpr(called, [date, amount, unit]) { Pos = position };
            }
            case "TIMESTAMPDIFF" or "TIMESTAMPADD":
            {
                var unit = MyUnit();
                ExpectSymbol(",");
                var a = MyExpr();
                ExpectSymbol(",");
                var b = MyExpr();
                ExpectSymbol(")");
                return name.Text == "TIMESTAMPADD" ? new FunctionExpr("DATE_ADD", [b, a, unit]) { Pos = position } : new FunctionExpr("TIMESTAMPDIFF", [unit, a, b]) { Pos = position };
            }
            case "EXTRACT":
            {
                var unit = MyUnit();
                Expect("FROM");
                var e = MyExpr();
                ExpectSymbol(")");
                return new FunctionExpr("EXTRACT", [unit, e]) { Pos = position };
            }
            case "GET_FORMAT":
            {
                if (!(Is("DATE") || Is("TIME") || Is("DATETIME") || Is("TIMESTAMP"))) throw Unexpected("DATE, TIME or DATETIME");
                var kind = Text(_tokens[_i++].Text);
                ExpectSymbol(",");
                var place = MyExpr();
                ExpectSymbol(")");
                return new FunctionExpr("GET_FORMAT", [kind, place]) { Pos = position };
            }
            case "SUBSTRING" or "SUBSTR" or "MID":
            {
                var args = new List<Expr> { MyExpr() };
                if (!Try("FROM")) ExpectSymbol(",");
                args.Add(MyExpr());
                if (Try("FOR") || TrySymbol(",")) args.Add(MyExpr());
                ExpectSymbol(")");
                return new FunctionExpr("SUBSTRING", args) { Pos = position };
            }
            case "POSITION":
            {
                var what = MyBits();
                Expect("IN");
                var e = MyExpr();
                ExpectSymbol(")");
                return new FunctionExpr("LOCATE", [what, e]) { Pos = position };
            }
            case "TRIM":
            {
                var side = Try("LEADING") ? "LEADING" : Try("TRAILING") ? "TRAILING" : Try("BOTH") ? "BOTH" : "";
                var first = Is("FROM") ? null : MyExpr();
                Expr? text = Try("FROM") ? MyExpr() : null;
                ExpectSymbol(")");
                return new FunctionExpr("TRIM", [text ?? first!, text == null || first == null ? Text(" ") : first, Text(side)]) { Pos = position };
            }
            case "CHAR":
            {
                var args = Separated(MyExpr);
                var text = Try("USING");
                if (text) Name("a character set");
                ExpectSymbol(")");
                return new FunctionExpr(text ? "CHAR USING" : "CHAR", args) { Pos = position };
            }
            case "VALUES":
            {
                var column = ParseNameOrCall();
                ExpectSymbol(")");
                return new FunctionExpr("VALUES", [column]) { Pos = position };
            }
            case "WEIGHT_STRING": throw Err.Unsupported("WEIGHT_STRING", position);
            case "JSON_VALUE":
            {
                var args = new List<Expr> { MyExpr() };
                ExpectSymbol(",");
                args.Add(MyExpr());
                var options = new Dictionary<string, object?>();
                if (Try("RETURNING")) options["RETURNING"] = MyCastType();
                while (Is("NULL") || Is("ERROR") || Is("DEFAULT"))
                {
                    var choice = _tokens[_i++].Text;
                    if (choice == "DEFAULT") { args.Add(MyExpr()); choice = $"{args.Count - 1}"; }
                    Expect("ON");
                    var when = Try("EMPTY") ? "EMPTY" : Try("ERROR") ? "ERROR" : throw Unexpected("EMPTY or ERROR");
                    options[when] = choice;
                }
                ExpectSymbol(")");
                return new FunctionExpr("JSON_VALUE", args) { Pos = position, Options = options };
            }
        }
        // The other functions are plain ones, also those with a syntax of their own elsewhere
        var (star, some) = (false, new List<Expr>());
        var single = false;
        if (TrySymbol("*")) star = true;
        else if (!IsSymbol(")"))
        {
            single = Try("DISTINCT");
            if (!single) Try("ALL");
            some = Separated(MyExpr);
        }
        ExpectSymbol(")");
        var own = new ObjectName(null, NameOf(name));
        _making?.Called.Add((MyProgram.Function, own));
        return ParseTail(new FunctionExpr(name.Text, some) { Pos = position, Star = star, Distinct = single, Called = own });
    }
}
