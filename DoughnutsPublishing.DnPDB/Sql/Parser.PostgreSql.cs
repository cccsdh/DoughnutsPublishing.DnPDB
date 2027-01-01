using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What PostgreSQL adds to types, expressions, queries and changes.</summary>
internal sealed partial class Parser
{
    private static HashSet<string> PostgresReserved => PostgresReserved_.All;
    private static class PostgresReserved_
    {
        public static readonly HashSet<string> All = new(
            ("ALL ANALYSE ANALYZE AND ANY ARRAY AS ASC ASYMMETRIC AUTHORIZATION BINARY BOTH CASE CAST CHECK COLLATE COLLATION COLUMN CONCURRENTLY CONSTRAINT CREATE CROSS " +
             "CURRENT_CATALOG CURRENT_DATE CURRENT_ROLE CURRENT_SCHEMA CURRENT_TIME CURRENT_TIMESTAMP CURRENT_USER DEFAULT DEFERRABLE DESC DISTINCT DO ELSE END EXCEPT FALSE " +
             "FETCH FOR FOREIGN FREEZE FROM FULL GRANT GROUP HAVING ILIKE IN INITIALLY INNER INTERSECT INTO IS ISNULL JOIN LATERAL LEADING LEFT LIKE LIMIT LOCALTIME LOCALTIMESTAMP " +
             "NATURAL NOT NOTNULL NULL OFFSET ON ONLY OR ORDER OUTER OVERLAPS PLACING PRIMARY REFERENCES RETURNING RIGHT SELECT SESSION_USER SIMILAR SOME SYMMETRIC SYSTEM_USER TABLE " +
             "TABLESAMPLE THEN TO TRAILING TRUE UNION UNIQUE USER USING VARIADIC VERBOSE WHEN WHERE WINDOW WITH").Split(' '));
    }

    public static bool IsPostgresReserved(string word) => PostgresReserved.Contains(word.ToUpperInvariant());

    // ---- Types

    private SqlType PostgresType()
    {
        var position = Current.Start;
        if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted)) throw Unexpected("a type");
        string? schema = null, column = null;
        if (IsSymbolAt(1, ".") && Peek(2).Kind is TokenKind.Word or TokenKind.Quoted)
        {
            schema = NameOf(Current);
            _i += 2;
            if (IsSymbol(".") || IsSymbolAt(1, ".") && Peek(2).Kind is TokenKind.Word or TokenKind.Quoted) { column = NameOf(_tokens[_i]); _i += 2; }
        }
        var t = _tokens[_i++];
        var type = schema is null or "pg_catalog" || column == null && t.Kind == TokenKind.Word && !IsSymbol("%") ? PostgresType(t.Kind == TokenKind.Quoted && t.Text == "char" ? "\"char\"" : t.Text.ToUpperInvariant(), position) : null;
        if (type == null)
        {
            // An enum, a domain, or the type of something else: table.column%TYPE
            var name = column != null ? new WantedType(new ObjectName(schema, column), NameOf(t), position) : new WantedType(new ObjectName(schema, NameOf(t)), null, position);
            if (IsSymbol("%") && Peek() is { Kind: TokenKind.Word, Text: "TYPE" or "ROWTYPE" } what)
            {
                _i += 2;
                if (what.Text == "ROWTYPE") name = name with { IsRow = true };
                else name = column != null ? name : schema == null ? name with { Column = "" } : new WantedType(new ObjectName(null, schema), NameOf(t), position);
                name = name with { End = _tokens[_i - 1].End };
            }
            type = SqlType.Null with { Wanted = name };
        }
        while (true)
        {
            if (TrySymbol("[")) { if (Current.Kind == TokenKind.Number) _i++; ExpectSymbol("]"); }
            else if (Try("ARRAY")) { if (TrySymbol("[")) { Size(); ExpectSymbol("]"); } }
            else return type;
            // Any number of dimensions is the same type
            if (type.Code != SqlTypeCode.Array) type = SqlType.ArrayOf(type);
        }
    }

    private SqlType? PostgresType(string name, int position)
    {
        switch (name)
        {
            case "BOOLEAN" or "BOOL": return SqlType.Boolean;
            case "SMALLINT" or "INT2": return SqlType.SmallInt;
            case "INTEGER" or "INT" or "INT4": return SqlType.Integer;
            case "BIGINT" or "INT8" or "OID": return SqlType.BigInt;
            case "REAL" or "FLOAT4": return SqlType.Real;
            case "FLOAT8": return SqlType.Double;
            case "DOUBLE": Expect("PRECISION"); return SqlType.Double;
            case "FLOAT":
                var bits = One(53);
                if (bits is < 1 or > 53) throw Err.Make("22023", "The precision of FLOAT is 1 to 53.", position);
                return bits <= 24 ? SqlType.Real : SqlType.Double;
            case "NUMERIC" or "DECIMAL" or "DEC":
                if (!TrySymbol("(")) return SqlType.Numeric;
                int precision = Size(), scale = 0;
                if (TrySymbol(",")) scale = Size();
                ExpectSymbol(")");
                if (precision is < 1 or > 1000) throw Err.Make("22023", $"NUMERIC has 1 to 1000 digits, not {precision}.", position);
                return new SqlType(SqlTypeCode.Numeric, precision, scale);
            case "MONEY": return new SqlType(SqlTypeCode.Numeric, 19, 2) { Variant = Variant.Money };
            case "CHAR" or "CHARACTER" or "BPCHAR" or "NCHAR" or "NATIONAL":
                if (name == "NATIONAL" && !Try("CHARACTER")) Expect("CHAR");
                if (Try("VARYING")) return Text(SqlTypeCode.VarChar, -1);
                if (Try("LARGE", "OBJECT")) return SqlType.Clob;
                return name == "BPCHAR" && !IsSymbol("(") ? SqlType.Clob : Text(SqlTypeCode.Char, 1);
            case "VARCHAR": return Text(SqlTypeCode.VarChar, -1);
            case "TEXT" or "NAME" or "CIDR" or "MACADDR": return SqlType.Clob;
            case "REGCLASS": return new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegClass };
            case "REGTYPE": return new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegType };
            case "REGPROC": return new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegProc };
            case "REGNAMESPACE": return new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegNamespace };
            case "REGPROCEDURE": return new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegProcedure };
            case "\"char\"": return SqlType.Clob;
            case "INET": return SqlType.Clob with { Variant = Variant.Inet };
            case "CITEXT": return SqlType.VarChar with { Variant = Variant.Citext };
            case "BYTEA": return SqlType.VarBinary;
            // Those of ISO SQL, which EF Core writes
            case "VARBINARY" or "BLOB" or "BINARY":
                if (name == "BINARY" && !Try("VARYING")) Try("LARGE", "OBJECT");
                One(0);
                return SqlType.VarBinary;
            case "CLOB" or "NCLOB": return SqlType.Clob;
            case "DECFLOAT": return SqlType.Numeric;
            case "TINYINT": return SqlType.SmallInt;
            case "UUID": return SqlType.Uuid;
            case "JSON": return SqlType.Json;
            case "JSONB": return SqlType.Jsonb;
            case "DATE": return SqlType.Date;
            case "TIME" or "TIMETZ":
                var digits = One(6);
                if (name == "TIMETZ" || Zoned()) throw Err.Unsupported("TIME WITH TIME ZONE", position);
                return new SqlType(SqlTypeCode.Time, -1, Math.Min(digits, 6));
            case "TIMESTAMP" or "TIMESTAMPTZ":
                var fraction = One(6);
                return new SqlType(name == "TIMESTAMPTZ" || Zoned() ? SqlTypeCode.TimestampTz : SqlTypeCode.Timestamp, -1, Math.Min(fraction, 6));
            case "INTERVAL": return PostgresInterval();
            case "XML" or "TSVECTOR" or "TSQUERY" or "INT4RANGE" or "INT8RANGE" or "NUMRANGE" or "TSRANGE" or "TSTZRANGE" or "DATERANGE" or "BIT" or "POINT" or "LINE" or "BOX" or "PATH" or "POLYGON" or "CIRCLE" or "HSTORE": throw Err.Unsupported("The type " + name, position);
            default: return null;
        }

        int One(int normal)
        {
            if (!TrySymbol("(")) return normal;
            var n = Size();
            ExpectSymbol(")");
            return n;
        }

        SqlType Text(SqlTypeCode code, int normal)
        {
            var n = One(normal);
            return n is -1 or >= 1 and <= 10485760 ? new SqlType(code, n) : throw Err.Make("22023", $"The length of a string is 1 to 10485760, not {n}.", position);
        }

        bool Zoned()
        {
            if (!(Is("WITH") || Is("WITHOUT")) || !IsAt(1, "TIME")) return false;
            var with = Is("WITH");
            _i += 2;
            Expect("ZONE");
            return with;
        }
    }

    private SqlType PostgresInterval()
    {
        var digits = 6;
        if (TrySymbol("(")) { digits = Size(); ExpectSymbol(")"); return SqlType.Interval with { Scale = Math.Min(digits, 6) }; }
        if (!IsIntervalField()) return SqlType.Interval;
        var from = Enum.Parse<IntervalField>(_tokens[_i++].Text, ignoreCase: true);
        var to = from;
        // ISO SQL, and so EF Core, writes DAY(8) TO SECOND(7)
        if (from != IntervalField.Second && TrySymbol("(")) { Size(); ExpectSymbol(")"); }
        if (Is("TO") && IsIntervalField(1)) { _i++; to = Enum.Parse<IntervalField>(_tokens[_i++].Text, ignoreCase: true); }
        if (to == IntervalField.Second && TrySymbol("("))
        {
            digits = Size();
            // Another one from ISO SQL, where SECOND(18, 7) counts beyond 59
            if (TrySymbol(",")) { Size(); ExpectSymbol(")"); return SqlType.Interval with { Scale = 7 }; }
            ExpectSymbol(")");
        }
        return PostgreSqlDates.IntervalOf(from, to, digits);
    }

    // ---- Expressions, from the loosest operators to the tightest

    private Expr PgPredicate()
    {
        var left = PgCompare();
        while (true)
        {
            var position = Current.Start;
            if (Try("ISNULL")) { left = new IsNullExpr(left, false) { Pos = position }; continue; }
            if (Try("NOTNULL")) { left = new IsNullExpr(left, true) { Pos = position }; continue; }
            if (!Try("IS")) return left;
            var not = Try("NOT");
            if (Try("NULL")) left = new IsNullExpr(left, not) { Pos = position };
            else if (Try("TRUE")) left = new IsTruthExpr(left, true, not) { Pos = position };
            else if (Try("FALSE")) left = new IsTruthExpr(left, false, not) { Pos = position };
            else if (Try("UNKNOWN")) left = new IsTruthExpr(left, null, not) { Pos = position };
            else if (Try("DISTINCT", "FROM")) left = new IsDistinctExpr(left, PgCompare(), not) { Pos = position };
            else if (Try("JSON"))
            {
                var item = Is("VALUE") || Is("OBJECT") || Is("ARRAY") || Is("SCALAR") ? _tokens[_i++].Text : "VALUE";
                left = new IsJsonExpr(left, item, not) { Pos = position };
            }
            else throw Unexpected("NULL, TRUE, FALSE, UNKNOWN, DISTINCT FROM or JSON");
        }
    }

    private Expr PgCompare()
    {
        var left = PgRange();
        // Comparisons cannot be chained
        if (Current.Kind != TokenKind.Symbol || !IsComparison(Current.Text, out var op)) return left;
        var position = _tokens[_i++].Start;
        var compared = PgAnyAll(left, XArith.Symbol(op), false, position) ?? new BinaryExpr(op, left, PgRange()) { Pos = position };
        if (_dialect.Duck && Current.Kind == TokenKind.Symbol && IsComparison(Current.Text, out _)) throw Err.Syntax("Chained comparisons are not supported, use AND to combine comparisons", Current.Start);
        return compared;
    }

    // = ANY (array) and = ANY (SELECT ...)
    private Expr? PgAnyAll(Expr left, string op, bool not, int position)
    {
        if (!(Is("ALL") || Is("ANY") || Is("SOME")) || !IsSymbolAt(1, "(")) return null;
        var all = _tokens[_i++].Text == "ALL";
        if (StartsQuery(1) || StartsNestedQuery())
        {
            var query = ParenthesizedQuery();
            return IsComparison(op, out var known) ? new QuantifiedExpr(left, known, all, query) { Pos = position } : new AnyArrayExpr(left, op, all, not, new ArrayQueryExpr(query) { Pos = position }) { Pos = position };
        }
        ExpectSymbol("(");
        var inside = IsSymbol("(");
        var array = ParseExpr();
        // Dapper writes a list for a connection that it does not know: = ANY((@ids1, @ids2))
        if (array is RowExpr list && list.Items.TrueForAll(i => i is ParamExpr)) array = new ArrayExpr(list.Items) { Pos = position };
        ExpectSymbol(")");
        return new AnyArrayExpr(left, op, all, not, array) { Pos = position, One = inside && array is ParamExpr };
    }

    private Expr PgRange()
    {
        var left = PgOther();
        while (true)
        {
            var position = Current.Start;
            var not = Is("NOT") && Peek() is { Kind: TokenKind.Word, Text: "BETWEEN" or "IN" or "LIKE" or "ILIKE" or "LIKE_REGEX" or "SIMILAR" or "GLOB" } && (_dialect.Duck || !IsAt(1, "GLOB"));
            if (not) _i++;
            if (Try("LIKE_REGEX"))
            {
                var pattern = PgOther();
                left = new LikeExpr(left, pattern, Try("FLAG") ? PgOther() : null, not, true) { Pos = position };
                continue;
            }
            if (Try("BETWEEN"))
            {
                var symmetric = Try("SYMMETRIC");
                if (!symmetric) Try("ASYMMETRIC");
                var low = PgOther();
                Expect("AND");
                left = new BetweenExpr(left, low, PgOther(), symmetric, not) { Pos = position };
            }
            else if (Try("IN"))
            {
                if (IsSymbol("(") && StartsQuery(1) || StartsNestedQuery() && !ScalarList()) { left = new InQueryExpr(left, ParenthesizedQuery(), not) { Pos = position }; continue; }
                // IN a list: x IN [1, 2], x IN names
                if (_dialect.Duck && !IsSymbol("(")) { left = new AnyArrayExpr(left, not ? "<>" : "=", not, false, PgOther()) { Pos = position, In = true }; continue; }
                ExpectSymbol("(");
                var items = Separated(ParseExpr);
                ExpectSymbol(")");
                left = new InListExpr(left, items, not) { Pos = position };
            }
            // substring(a SIMILAR b ESCAPE c) has no TO
            else if (Is("LIKE") || Is("ILIKE") || Is("SIMILAR") && IsAt(1, "TO") || _dialect.Duck && Is("GLOB"))
            {
                var how = _tokens[_i++].Text;
                if (how == "SIMILAR") Expect("TO");
                if (PgAnyAll(left, how, not, position) is { } any) { left = any; continue; }
                var pattern = PgOther();
                if (_dialect.Duck) { left = DuckLike(left, how, not, pattern, Try("ESCAPE") ? PgOther() : null, position); continue; }
                List<Expr> args = Try("ESCAPE") ? [left, pattern, PgOther()] : [left, pattern];
                left = new FunctionExpr(how, args) { Pos = position };
                if (not) left = new NotExpr(left) { Pos = position };
            }
            else if (Try("OVERLAPS"))
            {
                if (left is not RowExpr { Items.Count: 2 } a || PgOther() is not RowExpr { Items.Count: 2 } b) throw Err.Syntax("OVERLAPS compares two periods: (start, end) OVERLAPS (start, end).", position);
                left = new OverlapsExpr(a, b) { Pos = position };
            }
            else return left;
        }
    }

    // Symbols that are not operators of this level
    private bool IsOtherOperator => Current.Kind == TokenKind.Symbol && Current.Text is not ("+" or "-" or "*" or "/" or "%" or "^" or "<" or ">" or "=" or "<=" or ">=" or "<>" or "=>" or ":=" or "::" or ":" or "(" or ")" or "[" or "]" or "," or "." or ".." or ";" or "{" or "}") && !(_dialect.Duck && Current.Text is "//" or "**" or "!");

    // An operator, also as OPERATOR(pg_catalog.~)
    private string? PgOperator()
    {
        if (IsOtherOperator) return _tokens[_i++].Text;
        if (!Is("OPERATOR") || !IsSymbolAt(1, "(")) return null;
        _i += 2;
        if (IsSymbolAt(1, ".")) _i += 2;
        if (Current.Kind != TokenKind.Symbol) throw Unexpected("an operator");
        var op = _tokens[_i++].Text;
        ExpectSymbol(")");
        return op;
    }

    private Expr PgOther()
    {
        var position = Current.Start;
        var left = PgOperator() is { } prefix ? new FunctionExpr(prefix, [PgOther()]) { Pos = position } : PgAdditive();
        while (true)
        {
            position = Current.Start;
            if (PgOperator() is not { } op) return left;
            if (_dialect.Duck && op == "->")
            {
                // What follows the arrow is all of an expression, unless the next thing is another arrow
                var (at, known) = (_i, _parameters.Count);
                var right = PgAdditive();
                if (!IsSymbol("->") && !IsSymbol("->>"))
                {
                    _i = at;
                    _parameters.RemoveRange(known, _parameters.Count - known);
                    right = ParseExpr();
                }
                left = new FunctionExpr(op, [left, right]) { Pos = position };
                continue;
            }
            left = PgAnyAll(left, op, false, position) ?? Applied(op, left, PgAdditive(), position);
        }

        static Expr Applied(string op, Expr l, Expr r, int position) => op switch
        {
            "||" => new BinaryExpr(BinOp.Concat, l, r) { Pos = position },
            _ when IsComparison(op, out var compare) => new BinaryExpr(compare, l, r) { Pos = position },
            "+" or "-" or "*" or "/" => new BinaryExpr(op switch { "+" => BinOp.Add, "-" => BinOp.Sub, "*" => BinOp.Mul, _ => BinOp.Div }, l, r) { Pos = position },
            _ => new FunctionExpr(op, [l, r]) { Pos = position }
        };
    }

    private Expr PgAdditive()
    {
        var left = PgMultiplicative();
        while (IsSymbol("+") || IsSymbol("-"))
        {
            var t = _tokens[_i++];
            left = new BinaryExpr(t.Text == "+" ? BinOp.Add : BinOp.Sub, left, PgMultiplicative()) { Pos = t.Start };
        }
        return left;
    }

    private Expr PgMultiplicative()
    {
        var left = PgPower();
        while (IsSymbol("*") || IsSymbol("/") || IsSymbol("%") || _dialect.Duck && IsSymbol("//"))
        {
            var t = _tokens[_i++];
            var right = PgPower();
            left = t.Text is "%" or "//" ? new FunctionExpr(t.Text, [left, right]) { Pos = t.Start } : new BinaryExpr(t.Text == "*" ? BinOp.Mul : BinOp.Div, left, right) { Pos = t.Start };
        }
        return left;
    }

    private Expr PgPower()
    {
        var left = PgZone();
        while (IsSymbol("^") || _dialect.Duck && IsSymbol("**"))
        {
            var t = _tokens[_i++];
            left = new FunctionExpr(t.Text, [left, PgZone()]) { Pos = t.Start };
        }
        return left;
    }

    private Expr PgZone()
    {
        var left = PgSigned();
        while (true)
        {
            var position = Current.Start;
            if (Is("AT") && IsAt(1, "TIME")) { _i += 2; Expect("ZONE"); left = new AtZoneExpr(left, PgSigned()) { Pos = position }; }
            else if (Try("AT", "LOCAL")) left = new AtZoneExpr(left, null) { Pos = position };
            else if (Try("COLLATE"))
            {
                var name = QualifiedName("a collation").Name;
                left = _dialect.Duck ? new CollateExpr(left, !DuckCollation().Contains("NOCASE")) { Pos = position, Called = DuckCollation() } : new CollateExpr(left, name.ToUpperInvariant() is "C" or "POSIX" or "UCS_BASIC" or "C.UTF-8" or "PG_C_UTF8") { Pos = position };
            }
            else return left;

            // de.nocase
            string DuckCollation() => (_tokens[_i - 2] is { Kind: TokenKind.Symbol, Text: "." } ? NameOf(_tokens[_i - 3]) + "." : "") + NameOf(Previous).ToUpperInvariant();
        }
    }

    private Expr PgSigned()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var position = Current.Start;
        if (TrySymbol("+")) return _dialect.Duck ? new FunctionExpr("+", [PgSigned()]) { Pos = position } : PgSigned();
        if (!TrySymbol("-")) return PgPostfix();
        if (!_dialect.Duck && Current is { Kind: TokenKind.Number, Text: "9223372036854775808" } && !IsSymbolAt(1, "::")) { _i++; return new LiteralExpr(SqlValue.Int(long.MinValue), SqlType.BigInt) { Pos = position }; }
        var e = PgSigned();
        if (e is not LiteralExpr { Type.IsNumber: true } n) return new NegateExpr(e) { Pos = position };
        if (_dialect.Duck) return DuckNegated(n, position);
        var v = n.Value.Kind == Kind.Integer ? SqlValue.Int(-n.Value.Bits) : SqlValue.Dec(-n.Value.AsDecimal);
        return new LiteralExpr(v, v.Kind == Kind.Integer && v.Bits == int.MinValue ? SqlType.Integer : n.Type) { Pos = position };
    }

    private Expr PgPostfix()
    {
        var first = Current;
        var e = PgPrimary();
        while (true)
        {
            var position = Current.Start;
            if (TrySymbol("::")) { e = new CastExpr(e, ParseType()) { Pos = position }; continue; }
            // A value that is made here must stand in parentheses to be taken apart
            if (_dialect.Duck && TrySymbol("!")) { e = new FunctionExpr("FACTORIAL", [e]) { Pos = position }; continue; }
            if (IsSymbol("[") && (_dialect.Duck || e is ColumnExpr or ParamExpr or IndexExpr || first is { Kind: TokenKind.Symbol, Text: "(" }))
            {
                _i++;
                var from = IsSymbol(":") ? null : ParseExpr();
                var slice = TrySymbol(":");
                // A dash stands for an open end: [:-:2]
                var open = _dialect.Duck && slice && IsSymbol("-") && (IsSymbolAt(1, ":") || IsSymbolAt(1, "]")) && TrySymbol("-");
                var to = slice && !open && !IsSymbol("]") && !IsSymbol(":") ? ParseExpr() : null;
                var step = _dialect.Duck && slice && TrySymbol(":") ? ParseExpr() : null;
                ExpectSymbol("]");
                // The arguments of a trigger count from 0
                if (_routine is { IsTrigger: true } && e is ColumnExpr { Parts: ["tg_argv"] } && from != null) from = new BinaryExpr(BinOp.Add, from, new LiteralExpr(SqlValue.Int(1), SqlType.Integer)) { Pos = position };
                e = new IndexExpr(e, from, to, slice) { Pos = position, Step = step };
                continue;
            }
            if (_dialect.Duck && IsSymbol(".") && Peek().Kind is TokenKind.Word or TokenKind.Quoted) { _i++; e = DuckMember(e, position); continue; }
            // (t).name, and (f(x)).name
            if (first is { Kind: TokenKind.Symbol, Text: "(" } && TrySymbol("."))
            {
                if (TrySymbol("*")) { e = e is ColumnExpr whole ? whole with { Star = true } : new FieldExpr(e, "*") { Pos = position }; continue; }
                e = e is ColumnExpr { Parts: [var table] } ? new ColumnExpr([table, Name()]) { Pos = position } : new FieldExpr(e, Name()) { Pos = position };
                continue;
            }
            return e;
        }
    }

    // Whether a type and a string follow, as in DATE '2024-12-31' or TIMESTAMP(3) WITH TIME ZONE '...'
    private bool StartsTypedLiteral
    {
        get
        {
            if (Current.Kind != TokenKind.Word) return false;
            if (Peek().Kind == TokenKind.String) return true;
            if (Is("DOUBLE") && IsAt(1, "PRECISION")) return Peek(2).Kind == TokenKind.String;
            if (!(Is("TIME") || Is("TIMESTAMP") || Is("INTERVAL") || Is("TIMESTAMPTZ") || Is("NUMERIC") || Is("VARCHAR") || Is("CHAR"))) return false;
            var n = 1;
            if (IsSymbolAt(n, "(")) { while (Peek(n).Kind != TokenKind.End && !IsSymbolAt(n, ")")) n++; n++; }
            if (IsAt(n, "WITH") || IsAt(n, "WITHOUT")) n += 3;
            return Peek(n).Kind == TokenKind.String;
        }
    }

    private Expr PgPrimary()
    {
        var t = Current;
        if (_dialect.Duck && DuckPrimary() is { } special) return special;
        switch (t.Kind)
        {
            case TokenKind.Number:
                _i++;
                return new LiteralExpr(t.Value, t.Value.Kind == Kind.Integer ? t.Value.Bits <= int.MaxValue ? SqlType.Integer : SqlType.BigInt : SqlType.Numeric) { Pos = t.Start };
            case TokenKind.String:
                _i++;
                return new LiteralExpr(SqlValue.Str(t.Text), SqlType.Unknown) { Pos = t.Start };
            case TokenKind.Parameter when t.Value.Kind == Kind.Integer:
                _i++;
                while (_parameters.Count < t.Value.Bits) _parameters.Add(null);
                return new ParamExpr((int)t.Value.Bits - 1) { Pos = t.Start };
            case TokenKind.Parameter:
                _i++;
                var index = t.Text.Length == 0 ? -1 : _parameters.FindIndex(p => string.Equals(p, t.Text, StringComparison.OrdinalIgnoreCase));
                if (index < 0) { index = _parameters.Count; _parameters.Add(t.Text.Length == 0 ? null : t.Text); }
                return new ParamExpr(index) { Pos = t.Start };
            case TokenKind.Symbol when t.Text == "(": return ParseParenthesis();
            case TokenKind.Quoted: return PgNameOrCall();
            case TokenKind.Word: break;
            default: throw Unexpected("an expression");
        }
        if (StartsTypedLiteral)
        {
            if (Is("INTERVAL") && Peek().Kind == TokenKind.String)
            {
                // The fields come after the string
                _i++;
                var text = _tokens[_i++].Text;
                // In ISO SQL, which gives DAY a number of digits, the sign is for all fields
                var iso = text.StartsWith('-') && IsIntervalField() && IsSymbolAt(1, "(") && !Is("SECOND");
                var literal = Typed(iso ? text[1..] : text, PostgresInterval());
                return iso ? new NegateExpr(literal) { Pos = t.Start } : literal;
            }
            var type = ParseType();
            return Typed(_tokens[_i++].Text, type);
        }
        switch (t.Text)
        {
            case "NULL": _i++; return new LiteralExpr(SqlValue.Null, SqlType.Null) { Pos = t.Start };
            case "TRUE": _i++; return new LiteralExpr(SqlValue.True, SqlType.Boolean) { Pos = t.Start };
            case "FALSE": _i++; return new LiteralExpr(SqlValue.False, SqlType.Boolean) { Pos = t.Start };
            case "CASE": return ParseCase();
            case "CAST":
            {
                _i++;
                ExpectSymbol("(");
                var operand = ParseExpr();
                Expect("AS");
                var type = ParseType();
                ExpectSymbol(")");
                return new CastExpr(operand, type) { Pos = t.Start };
            }
            case "EXISTS" when IsSymbolAt(1, "("): _i++; return new ExistsExpr(ParenthesizedQuery()) { Pos = t.Start };
            case "ROW" when IsSymbolAt(1, "("):
                _i += 2;
                var items = IsSymbol(")") ? [] : Separated(ParseExpr);
                ExpectSymbol(")");
                return new RowExpr(items) { Pos = t.Start };
            case "ARRAY":
                _i++;
                if (IsSymbol("(")) return new ArrayQueryExpr(ParenthesizedQuery()) { Pos = t.Start };
                ExpectSymbol("[");
                var elements = IsSymbol("]") ? [] : Separated(() => IsSymbol("[") ? throw Err.Unsupported("An array with more than one dimension", Current.Start) : ParseExpr());
                ExpectSymbol("]");
                return new ArrayExpr(elements) { Pos = t.Start };
            case "CURRENT_DATE" or "CURRENT_TIME" or "CURRENT_TIMESTAMP" or "LOCALTIME" or "LOCALTIMESTAMP" when !_dialect.Duck:
            {
                _i++;
                var args = new List<Expr>();
                if (TrySymbol("("))
                {
                    args.Add(new LiteralExpr(SqlValue.Int(Size()), SqlType.Integer));
                    ExpectSymbol(")");
                }
                return new FunctionExpr(t.Text, args) { Pos = t.Start };
            }
            case "CURRENT_USER" or "SESSION_USER" or "SYSTEM_USER" or "CURRENT_ROLE" or "USER" or "CURRENT_CATALOG" when !_dialect.Duck:
                _i++;
                return new FunctionExpr(t.Text, []) { Pos = t.Start };
            case "CURRENT_SCHEMA" when !_dialect.Duck:
                _i++;
                if (TrySymbol("(")) ExpectSymbol(")");
                return new FunctionExpr(t.Text, []) { Pos = t.Start };
            case "LEFT" or "RIGHT" or "ANY" or "SOME" when IsSymbolAt(1, "("): return PgNameOrCall();
        }
        return IsReserved(t.Text) ? throw Unexpected("an expression") : PgNameOrCall();

        CastExpr Typed(string text, SqlType type) => new(new LiteralExpr(SqlValue.Str(text), SqlType.Unknown) { Pos = t.Start }, type) { Pos = t.Start };
    }

    // generate_series(1, 5) WITH ORDINALITY AS t(n, i), or json_to_recordset(..) AS t(id integer, name text)
    private FunctionTable? PgTableFunction()
    {
        if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted) || !(IsSymbolAt(1, "(") || IsSymbolAt(1, ".") && IsSymbolAt(3, "("))) return null;
        var position = Current.Start;
        if (Is("ROWS")) throw Err.Unsupported("ROWS FROM", position);
        var call = PgNameOrCall();
        var name = call is FunctionExpr f ? f.Called?.Name ?? f.Name.ToLowerInvariant() : "value";
        var numbered = Try("WITH", "ORDINALITY");
        string? alias = null;
        if (Try("AS")) { if (!IsSymbol("(")) alias = Name(); }
        else if (IsAlias && !Is("CROSS")) alias = Name();
        List<string>? names = null;
        List<(string, SqlType, string?, bool)>? with = null;
        if (IsSymbol("("))
        {
            if (IsSymbolAt(2, ",") || IsSymbolAt(2, ")")) names = NameList();
            else
            {
                _i++;
                with = Separated(() => (Name("a column name"), PostgresType(), (string?)null, false));
                ExpectSymbol(")");
            }
        }
        return new FunctionTable(name, [], with, alias, names) { Pos = position, Call = call, Ordinality = numbered };
    }

    private Expr PgNameOrCall()
    {
        var first = _tokens[_i++];
        var parts = new List<string> { NameOf(first) };
        while (IsSymbol(".") && parts.Count < 4)
        {
            // t.* as an argument is the whole row
            if (IsSymbolAt(1, "*")) { _i += 2; return new ColumnExpr([parts[^1]]) { Pos = first.Start, Star = true }; }
            _i++;
            if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted)) throw Unexpected("a name");
            parts.Add(NameOf(_tokens[_i++]));
        }
        if (_given != null && DuckGiven(parts, first.Start) is { } given) return given;
        if (IsSymbol("(")) return PgCall(new ObjectName(parts.Count > 1 ? parts[^2] : null, parts[^1]), first.Start);
        if (parts.Count == 4 && !_dialect.Duck) parts.RemoveAt(0);
        return new ColumnExpr([.. parts]) { Pos = first.Start };
    }

    private Expr PgCall(ObjectName called, int position)
    {
        var name = called.Schema is null or "pg_catalog" ? called.Name.ToUpperInvariant() : "";
        if (name is "NEXTVAL" or "SETVAL") _writes = true;
        ExpectSymbol("(");
        FunctionExpr call;
        switch (name)
        {
            case "EXTRACT":
            {
                if (Current.Kind is not (TokenKind.Word or TokenKind.String) && !(_dialect.Duck && Current.Kind == TokenKind.Quoted)) throw Unexpected("a field");
                var field = _dialect.Duck ? DuckField(_tokens[_i++]) : _tokens[_i++].Text.ToLowerInvariant();
                Expect("FROM");
                var from = ParseExpr();
                field = field switch { "iso_day_of_week" => "isodow", "day_of_week" => "dow", "day_of_year" => "doy", _ => field };
                if (!_dialect.Duck && from is CastExpr { Type: { Code: SqlTypeCode.Interval, Scale: 7 } }) field = "epoch";
                call = new FunctionExpr("EXTRACT", [new LiteralExpr(SqlValue.Str(field), SqlType.Clob), from]) { Pos = position };
                break;
            }
            case "TRIM":
            {
                var side = Try("LEADING") ? "LTRIM" : Try("TRAILING") ? "RTRIM" : _dialect.Duck ? "TRIM" : "BTRIM";
                if (side is "BTRIM" or "TRIM") Try("BOTH");
                List<Expr> args;
                if (Try("FROM")) args = Separated(ParseExpr);
                else
                {
                    var what = ParseExpr();
                    args = Try("FROM") ? [ParseExpr(), what] : TrySymbol(",") ? [what, ParseExpr()] : [what];
                }
                call = new FunctionExpr(side, args) { Pos = position };
                break;
            }
            case "SUBSTRING":
            {
                var args = new List<Expr> { ParseExpr() };
                if (Try("SIMILAR"))
                {
                    args.Add(ParseExpr());
                    Expect("ESCAPE");
                    args.Add(ParseExpr());
                    call = new FunctionExpr("SUBSTRING_SIMILAR", args) { Pos = position };
                    break;
                }
                if (Try("FROM")) { args.Add(ParseExpr()); if (Try("FOR")) args.Add(ParseExpr()); }
                else if (Try("FOR"))
                {
                    var length = ParseExpr();
                    args.Add(Try("FROM") ? ParseExpr() : new LiteralExpr(SqlValue.Int(1), SqlType.Integer));
                    args.Add(length);
                }
                else while (TrySymbol(",")) args.Add(ParseExpr());
                call = new FunctionExpr("SUBSTRING", args) { Pos = position };
                break;
            }
            case "POSITION":
            {
                var what = PgOther();
                Expect("IN");
                call = new FunctionExpr("POSITION", _dialect.Duck ? [ParseExpr(), what] : [what, ParseExpr()]) { Pos = position };
                break;
            }
            case "OVERLAY":
            {
                var args = new List<Expr> { ParseExpr() };
                if (Try("PLACING"))
                {
                    args.Add(ParseExpr());
                    Expect("FROM");
                    args.Add(ParseExpr());
                    if (Try("FOR")) args.Add(ParseExpr());
                }
                else while (TrySymbol(",")) args.Add(ParseExpr());
                call = new FunctionExpr("OVERLAY", args) { Pos = position };
                break;
            }
            case "JSON_VALUE" or "JSON_QUERY" or "JSON_EXISTS" or "JSON_OBJECTAGG" or "JSON_ARRAYAGG" or "JSON_ARRAY" when !_dialect.Duck || name.EndsWith("AGG"):
                return ParseTail(ParseJsonCall(new Token(TokenKind.Word, name, position, position)));
            default:
            {
                var (star, distinct) = (false, false);
                var args = new List<Expr>();
                List<string?>? names = null;
                List<SortItem>? order = null;
                var (variadic, ignore) = (false, false);
                if (!(_dialect.Duck && IsAt(1, "COLUMNS") && IsSymbolAt(2, "(")) && TrySymbol("*")) star = true;
                else if (!IsSymbol(")"))
                {
                    distinct = Try("DISTINCT");
                    if (!distinct) Try("ALL");
                    do
                    {
                        if (variadic) throw Unexpected("')'");
                        variadic = Try("VARIADIC");
                        string? given = null;
                        if (Current.Kind is TokenKind.Word or TokenKind.Quoted && (IsSymbolAt(1, "=>") || IsSymbolAt(1, ":="))) { given = NameOf(_tokens[_i]); _i += 2; }
                        if (given != null) (names ??= [.. args.Select(_ => (string?)null)]).Add(given);
                        else if (names != null) throw Err.Syntax("After an argument with a name, all need one.", Current.Start);
                        args.Add(ParseExpr());
                    } while (TrySymbol(","));
                    if (Try("ORDER", "BY")) order = ParseSortList();
                    if (_dialect.Duck && (Is("IGNORE") || Is("RESPECT")) && IsAt(1, "NULLS")) { ignore = Is("IGNORE"); _i += 2; }
                }
                if (name == "NEXTVAL" || name == "SETVAL") _writes = true;
                if (_dialect.Duck && name == "DATE" && args is [var day]) { ExpectSymbol(")"); return new CastExpr(day, SqlType.Date) { Pos = position }; }
                call = new FunctionExpr(name == "LISTAGG" ? "STRING_AGG" : name, args) { Pos = position, Star = star, Distinct = distinct, WithinGroup = order, Called = called, Names = names, Variadic = variadic, IgnoreNulls = ignore };
                break;
            }
        }
        ExpectSymbol(")");
        return ParseTail(call);
    }

    // ---- Queries

    // LIMIT and OFFSET in any order, FETCH, and locks, which nothing here needs
    private (Expr? Offset, Expr? Fetch, bool Ties) PgQueryEnd()
    {
        Expr? offset = null, fetch = null;
        var ties = false;
        while (true)
        {
            if (offset == null && Try("OFFSET"))
            {
                offset = ParseExpr();
                if (!Try("ROWS")) Try("ROW");
            }
            else if (fetch == null && Try("LIMIT"))
            {
                fetch = Try("ALL") ? new LiteralExpr(SqlValue.Null, SqlType.Null) : _dialect.Duck && DuckPercent() is { } part ? part : ParseExpr();
                if (_dialect.Duck) _percent = Previous.Text == "%" || Try("PERCENT");
            }
            else if (fetch == null && Try("FETCH"))
            {
                if (!Try("FIRST")) Expect("NEXT");
                fetch = Is("ROW") || Is("ROWS") ? new LiteralExpr(SqlValue.Int(1), SqlType.Integer) : PgSigned();
                if (!Try("ROWS")) Expect("ROW");
                if (Try("WITH")) { Expect("TIES"); ties = true; }
                else Expect("ONLY");
            }
            else if (Is("FOR") && Peek() is { Kind: TokenKind.Word, Text: "UPDATE" or "SHARE" or "NO" or "KEY" })
            {
                _i++;
                if (Try("NO")) { Expect("KEY"); Expect("UPDATE"); }
                else if (Try("KEY")) Expect("SHARE");
                else _i++;
                if (Try("OF")) Separated(() => QualifiedName("a table name"));
                if (!Try("NOWAIT") && Try("SKIP")) Expect("LOCKED");
            }
            else return (offset, fetch, ties);
        }
    }

    // ---- Statements

    private Statement? PgStatement()
    {
        if (Current.Kind != TokenKind.Word) return null;
        var t = Current;
        if (StartsChange) return PgChange(null);
        if (PgDefinition() is { } definition) return definition;
        if (Is("WITH"))
        {
            var q = ParseQueryExpression();
            return q.Body is ValuesBody { Rows.Count: 0 } ? StartsChange ? PgChange(q.With) : throw Unexpected("a statement") : OfQuery(q);
        }
        switch (t.Text)
        {
            case "BEGIN" or "START":
                _i++;
                if (t.Text == "START") Expect("TRANSACTION");
                else if (!Try("TRANSACTION")) Try("WORK");
                return PgBegin();
            case "COMMIT" or "END" or "ROLLBACK" or "ABORT":
            {
                _i++;
                if (!Try("WORK")) Try("TRANSACTION");
                if (t.Text == "ROLLBACK" && Try("TO")) { Try("SAVEPOINT"); return new TransactionStatement(TxAction.RollbackTo, Name(), null); }
                if (Is("PREPARED")) throw Err.Unsupported("A prepared transaction", Current.Start);
                if (Try("AND")) { if (!Try("NO")) throw Err.Unsupported("AND CHAIN", Current.Start); Expect("CHAIN"); }
                return new TransactionStatement(t.Text is "COMMIT" or "END" ? TxAction.Commit : TxAction.Rollback, null, null);
            }
            case "SAVEPOINT": _i++; return new TransactionStatement(TxAction.Savepoint, Name(), null);
            case "RELEASE": _i++; Try("SAVEPOINT"); return new TransactionStatement(TxAction.Release, Name(), null);
            case "SET": _i++; return PgSet();
            case "RESET": _i++; return Try("ALL") ? new SetStatement("RESET ALL", null) : new SetStatement("PARAMETER", (Setting(), (string?)null, false));
            case "SHOW": _i++; return PgShow();
        }
        return null;
    }

    private SetStatement PgBegin()
    {
        var (level, readOnly) = PgModes();
        return new SetStatement("BEGIN", (level, readOnly));
    }

    private (IsolationLevel?, bool?) PgModes()
    {
        IsolationLevel? level = null;
        bool? readOnly = null;
        while (true)
        {
            if (Try("ISOLATION", "LEVEL"))
            {
                if (Try("READ", "COMMITTED")) level = IsolationLevel.ReadCommitted;
                else if (Try("READ", "UNCOMMITTED")) level = IsolationLevel.ReadUncommitted;
                else if (Try("REPEATABLE", "READ")) level = IsolationLevel.RepeatableRead;
                else { Expect("SERIALIZABLE"); level = IsolationLevel.Serializable; }
            }
            else if (Try("READ", "WRITE")) readOnly = false;
            else if (Try("READ", "ONLY")) readOnly = true;
            else if (Try("NOT", "DEFERRABLE") || Try("DEFERRABLE")) { }
            else return (level, readOnly);
            TrySymbol(",");
        }
    }

    // The name of a setting: TimeZone, or myapp.user
    private string Setting()
    {
        if (Try("TIME", "ZONE")) return "timezone";
        if (Try("TRANSACTION", "ISOLATION")) { Expect("LEVEL"); return "transaction_isolation"; }
        if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted)) throw Unexpected("the name of a setting");
        var name = _tokens[_i++].Text.ToLowerInvariant();
        while (TrySymbol(".")) name += "." + _tokens[_i++].Text.ToLowerInvariant();
        return name;
    }

    private Statement PgSet()
    {
        if (Is("CONSTRAINTS"))
        {
            _i++;
            var names = Try("ALL") ? null : Separated(() => QualifiedName("a constraint name").Name);
            var deferred = Try("DEFERRED");
            if (!deferred) Expect("IMMEDIATE");
            return new SetStatement("CONSTRAINTS", (names, deferred));
        }
        if (Is("SESSION") && IsAt(1, "CHARACTERISTICS")) { _i += 2; Expect("AS"); Expect("TRANSACTION"); return new SetStatement("CHARACTERISTICS", PgModes()); }
        if (Is("TRANSACTION") && !IsAt(1, "ISOLATION") || Is("TRANSACTION") && IsAt(2, "LEVEL")) { _i++; return new SetStatement("TRANSACTION", PgModes()); }
        var local = Try("LOCAL");
        if (!local) Try("SESSION");
        // SET ROLE and SET SESSION AUTHORIZATION: there is one user
        if (Try("ROLE") || Try("AUTHORIZATION")) { _i++; return new NoStatement(); }
        var name = Setting();
        if (name != "timezone" || IsSymbol("=") || Is("TO")) { if (!TrySymbol("=")) Expect("TO"); }
        if (Try("DEFAULT") || name == "timezone" && Try("LOCAL")) return new SetStatement("PARAMETER", (name, (string?)null, local));
        var values = Separated(() =>
        {
            var minus = TrySymbol("-");
            if (Is("INTERVAL") && Peek().Kind == TokenKind.String) _i++;
            if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted or TokenKind.String or TokenKind.Number)) throw Unexpected("a value");
            var v = _tokens[_i++];
            if (v.Kind == TokenKind.String && IsIntervalField()) IntervalQualifier();
            // Offsets such as -5 are hours
            return name == "timezone" && v.Kind == TokenKind.Number ? (minus ? "-" : "+") + v.Text : (minus ? "-" : "") + NameOf(v);
        });
        return new SetStatement("PARAMETER", (name, (string?)string.Join(", ", values), local));
    }

    private QueryStatement PgShow()
    {
        var position = Current.Start;
        if (Is("ALL")) throw Err.Unsupported("SHOW ALL", position);
        var name = Setting();
        var call = new FunctionExpr("CURRENT_SETTING", [new LiteralExpr(SqlValue.Str(name), SqlType.Clob)]) { Pos = position };
        return new QueryStatement(new Query(new SelectBody { Items = [new SelectItem(call, name == "timezone" ? "TimeZone" : name, false, null, position)] }));
    }
}
