namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed partial class Parser
{
    private Expr ParseExprOrDefault() => Is("DEFAULT") ? new DefaultExpr { Pos = _tokens[_i++].Start } : ParseExpr();

    private Expr ParseExpr()
    {
        if (_dialect.MySql) return MyExpr();
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var left = ParseAnd();
        while (Is("OR")) left = new BinaryExpr(BinOp.Or, left, ParseAnd(_i++)) { Pos = left.Pos };
        return left;
    }

    // The unused arguments make "consume, then parse" one expression
    private Expr ParseAnd(int _ = 0)
    {
        var left = ParseNot();
        while (Is("AND")) left = new BinaryExpr(BinOp.And, left, ParseNot(_i++)) { Pos = left.Pos };
        return left;
    }

    private Expr ParseNot(int _ = 0)
    {
        var position = Current.Start;
        return Try("NOT") ? new NotExpr(ParseNot()) { Pos = position } : ParsePredicate();
    }

    private static bool IsComparison(string symbol, out BinOp op)
    {
        (var known, op) = symbol switch
        {
            "=" => (true, BinOp.Eq),
            "<>" => (true, BinOp.Ne),
            "<" => (true, BinOp.Lt),
            "<=" => (true, BinOp.Le),
            ">" => (true, BinOp.Gt),
            ">=" => (true, BinOp.Ge),
            _ => (false, default)
        };
        return known;
    }

    private Expr ParsePredicate()
    {
        if (LikePg) return PgPredicate();
        var left = ParseAdditive();
        while (true)
        {
            var position = Current.Start;
            if (Current.Kind == TokenKind.Symbol && IsComparison(Current.Text, out var op))
            {
                _i++;
                if ((Is("ALL") || Is("ANY") || Is("SOME")) && IsSymbolAt(1, "("))
                {
                    var all = _tokens[_i++].Text == "ALL";
                    left = _dialect.Oracle && !StartsQuery(1) && !StartsNestedQuery() ? OracleAny(left, op, all, position) : new QuantifiedExpr(left, op, all, ParenthesizedQuery()) { Pos = position };
                }
                else left = new BinaryExpr(op, left, ParseAdditive()) { Pos = position };
                continue;
            }
            if (Current.Kind != TokenKind.Word) return left;
            if (_dialect.Firebird && FirebirdPredicate(left) is { } fire) { left = fire; continue; }
            if (_dialect.Oracle && PsMembers(left) is { } member) { left = member; continue; }
            if (Try("IS"))
            {
                var not = Try("NOT");
                if (Try("NULL")) left = new IsNullExpr(left, not) { Pos = position };
                else if (Try("TRUE")) left = new IsTruthExpr(left, true, not) { Pos = position };
                else if (Try("FALSE")) left = new IsTruthExpr(left, false, not) { Pos = position };
                else if (Try("UNKNOWN")) left = new IsTruthExpr(left, null, not) { Pos = position };
                else if (Try("DISTINCT", "FROM")) left = new IsDistinctExpr(left, ParseAdditive(), not) { Pos = position };
                else if (Try("JSON"))
                {
                    if (_dialect.Oracle) { left = new IsJsonExpr(left, OracleIsJson(), not) { Pos = position }; continue; }
                    var item = Is("VALUE") || Is("OBJECT") || Is("ARRAY") || Is("SCALAR") ? _tokens[_i++].Text : "VALUE";
                    left = new IsJsonExpr(left, item, not) { Pos = position };
                }
                else throw Unexpected("NULL, TRUE, FALSE, UNKNOWN, DISTINCT FROM or JSON");
                continue;
            }
            var negated = Is("NOT") && Peek() is { Kind: TokenKind.Word, Text: "BETWEEN" or "IN" or "LIKE" or "LIKE_REGEX" or "SIMILAR" };
            if (negated) _i++;
            if (Try("BETWEEN"))
            {
                var symmetric = !_dialect.Firebird && Try("SYMMETRIC");
                if (!symmetric && !_dialect.Firebird) Try("ASYMMETRIC");
                var low = ParseAdditive();
                Expect("AND");
                left = new BetweenExpr(left, low, ParseAdditive(), symmetric, negated) { Pos = position };
            }
            else if (Try("IN"))
            {
                if (IsSymbol("(") && StartsQuery(1) || StartsNestedQuery() && !ScalarList()) left = new InQueryExpr(left, ParenthesizedQuery(), negated) { Pos = position };
                else
                {
                    ExpectSymbol("(");
                    var items = Separated(ParseExpr);
                    ExpectSymbol(")");
                    left = new InListExpr(left, items, negated) { Pos = position };
                }
            }
            else if (Is("LIKE") || Is("LIKE_REGEX"))
            {
                var regex = _tokens[_i++].Text == "LIKE_REGEX";
                var pattern = ParseAdditive();
                var escape = Try(regex ? "FLAG" : "ESCAPE") ? ParseAdditive() : null;
                left = new LikeExpr(left, pattern, escape, negated, regex) { Pos = position };
            }
            else if (Is("SIMILAR")) throw Err.Unsupported("SIMILAR TO", position);
            else if (Try("OVERLAPS"))
            {
                if (left is not RowExpr { Items.Count: 2 } a || ParseAdditive() is not RowExpr { Items.Count: 2 } b) throw Err.Syntax("OVERLAPS compares two periods: (start, end) OVERLAPS (start, end).", position);
                left = new OverlapsExpr(a, b) { Pos = position };
            }
            else return left;
        }
    }

    // IN ((SELECT ..), 2): the first parenthesis closes before a comma
    private bool ScalarList()
    {
        var depth = 0;
        for (var n = 1; Peek(n).Kind != TokenKind.End; n++)
        {
            if (IsSymbolAt(n, "(")) depth++;
            else if (IsSymbolAt(n, ")") && --depth <= 0) return depth < 0 || IsSymbolAt(n + 1, ",");
        }
        return false;
    }

    private Query ParenthesizedQuery()
    {
        ExpectSymbol("(");
        var q = ParseQueryExpression();
        ExpectSymbol(")");
        return q;
    }

    private Expr ParseAdditive()
    {
        if (_dialect.MySql) return MyBits();
        if (LikePg) return PgOther();
        var left = ParseMultiplicative();
        // 1 DAY + d; without the +, DAY would be a name
        if (_dialect.Db2Syntax && IsSymbolAt(1, "+") && Db2Duration(left) is { } first) left = first;
        while (IsSymbol("+") || IsSymbol("-") || IsSymbol("||") || _dialect.TSql && (IsSymbol("&") || IsSymbol("^") || IsSymbol("|")) || _dialect.Db2Syntax && Is("CONCAT"))
        {
            var t = _tokens[_i++];
            var right = ParseMultiplicative();
            if (_dialect.Db2Syntax && t.Text is "+" or "-" && Db2Duration(right) is { } duration) right = duration;
            if (t.Text is "&" or "^" or "|") { left = new FunctionExpr(t.Text, [left, right]) { Pos = t.Start }; continue; }
            left = new BinaryExpr(t.Text switch { "+" => BinOp.Add, "-" => BinOp.Sub, _ => BinOp.Concat }, left, right) { Pos = t.Start };
        }
        if (_dialect.Oracle) while (PsMultiset(left) is { } both) left = both;
        return left;
    }

    private Expr ParseMultiplicative()
    {
        var left = ParseUnary();
        while (IsSymbol("*") || IsSymbol("/") || _dialect.TSql && IsSymbol("%"))
        {
            var t = _tokens[_i++];
            if (t.Text == "%") { left = new FunctionExpr("%", [left, ParseUnary()]) { Pos = t.Start }; continue; }
            left = new BinaryExpr(t.Text == "*" ? BinOp.Mul : BinOp.Div, left, ParseUnary()) { Pos = t.Start };
        }
        return left;
    }

    private Expr ParseUnary()
    {
        var position = Current.Start;
        if (TrySymbol("+")) return ParseUnary();
        if (_dialect.TSql && TrySymbol("~")) return new FunctionExpr("~", [ParseUnary()]) { Pos = position };
        if (TrySymbol("-"))
        {
            // -9223372036854775808 has no positive counterpart
            if (Current is { Kind: TokenKind.Number, Text: "9223372036854775808" }) { _i++; return new LiteralExpr(SqlValue.Int(long.MinValue), SqlType.BigInt) { Pos = position }; }
            var e = ParseUnary();
            if (e is LiteralExpr { Type.IsNumber: true } n)
            {
                var v = n.Value.Kind switch { Kind.Integer => SqlValue.Int(-n.Value.Bits), Kind.Decimal => SqlValue.Dec(-n.Value.AsDecimal), _ => SqlValue.Dbl(-n.Value.AsDouble) };
                return new LiteralExpr(v, v.Kind == Kind.Integer && v.Bits == int.MinValue ? SqlType.Integer : n.Type) { Pos = position };
            }
            return new NegateExpr(e) { Pos = position };
        }
        var result = ParsePrimary();
        // (SELECT ... FOR XML PATH(''), TYPE).value('.', 'NVARCHAR(MAX)')
        if (_dialect.TSql && result is SubqueryExpr && IsSymbol(".") && IsAt(1, "VALUE") && IsSymbolAt(2, "("))
        {
            _i += 3;
            if (Current is not { Kind: TokenKind.String, Text: "." or "./text()[1]" or "text()[1]" or "(./text())[1]" }) throw Err.Unsupported("An XQuery other than '.'", Current.Start);
            _i++;
            ExpectSymbol(",");
            if (Current.Kind != TokenKind.String) throw Unexpected("a type as a string");
            var type = ((CastExpr)ParseExpression($"CAST(NULL AS {_tokens[_i++].Text})", _dialect)).Type;
            ExpectSymbol(")");
            result = new CastExpr(new FunctionExpr("XMLTEXT", [result]) { Pos = position }, type) { Pos = position };
        }
        if (_dialect.TSql) while (Try("COLLATE")) result = new CollateExpr(result, IsExact(Name("a collation"), Previous.Start)) { Pos = position };
        if (_dialect.Firebird) while (Try("COLLATE")) result = FirebirdCollate(result);
        while (Is("AT") && (IsAt(1, "TIME") || IsAt(1, "LOCAL")))
        {
            _i++;
            if (Try("LOCAL")) { result = new AtZoneExpr(result, null) { Pos = position }; continue; }
            _i++;
            Expect("ZONE");
            result = new AtZoneExpr(result, ParsePrimary()) { Pos = position };
        }
        return result;
    }

    private Expr ParsePrimary() => LikePg ? PgPostfix() : _dialect.Oracle ? PsSuffix(PrimaryOf()) : PrimaryOf();

    private Expr PrimaryOf()
    {
        var t = Current;
        switch (t.Kind)
        {
            case TokenKind.Number:
                _i++;
                return new LiteralExpr(t.Value, _dialect.TSql ? TSqlNumberType(t) : _dialect.Oracle ? OracleNumberType(t) : _dialect.Firebird ? FirebirdNumberType(t) : NumberType(t.Value)) { Pos = t.Start };
            case TokenKind.String:
                _i++;
                return new LiteralExpr(SqlValue.Str(t.Text), new SqlType(_dialect.Oracle || _dialect.Firebird ? SqlTypeCode.Char : SqlTypeCode.VarChar, t.Text.Length) { Variant = (_dialect.TSql || _dialect.Oracle) && _sql[t.Start] is 'N' or 'n' ? Variant.National : Variant.None }) { Pos = t.Start };
            case TokenKind.Binary:
                _i++;
                return new LiteralExpr(t.Value, new SqlType(_dialect.Firebird ? SqlTypeCode.Binary : SqlTypeCode.VarBinary, t.Value.AsBytes.Length)) { Pos = t.Start };
            case TokenKind.Parameter:
                _i++;
                if (_dialect.TSql && t.Text.Length > 0 && t.Value.IsTrue) return new ParamExpr(TSqlVariable(t)) { Pos = t.Start };
                if (t.Text.Length > 0 && t.Value.IsTrue) Extension("A parameter with @", t.Start);
                if (_ps?.Rows != null && PsRow(t) is { } field) return field;
                if (_fb != null) return _sql[t.Start] == ':' ? FbVariable(t) : throw Unexpected("an expression");
                var index = t.Text.Length == 0 ? -1 : _parameters.FindIndex(p => string.Equals(p, t.Text, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    index = _parameters.Count;
                    _parameters.Add(t.Text.Length == 0 ? null : t.Text);
                }
                return new ParamExpr(index) { Pos = t.Start };
            case TokenKind.Symbol when t.Text == "(": return ParseParenthesis();
            case TokenKind.Quoted: return ParseNameOrCall();
            case TokenKind.Word: break;
            default: throw Unexpected("an expression");
        }

        if ((_dialect.Db2Syntax ? Db2Primary(t) : _dialect.TSql ? TSqlPrimary(t) : _dialect.Oracle ? OraclePrimary(t) : _dialect.Firebird ? FirebirdPrimary(t) : null) is { } special) return special;
        switch (t.Text)
        {
            case "NULL": _i++; return new LiteralExpr(SqlValue.Null, SqlType.Null) { Pos = t.Start };
            case "TRUE": _i++; return new LiteralExpr(SqlValue.True, SqlType.Boolean) { Pos = t.Start };
            case "FALSE": _i++; return new LiteralExpr(SqlValue.False, SqlType.Boolean) { Pos = t.Start };
            case "UNKNOWN": _i++; return new LiteralExpr(SqlValue.Null, SqlType.Boolean) { Pos = t.Start };
            case "CASE": return ParseCase();
            case "CAST":
                _i++;
                ExpectSymbol("(");
                if (_dialect.Oracle) return OracleCast(t.Start);
                var operand = ParseExpr();
                Expect("AS");
                var type = _dialect.TSql ? TSqlCastType() : ParseType();
                ExpectSymbol(")");
                return new CastExpr(operand, type) { Pos = t.Start };
            case "EXISTS": _i++; return new ExistsExpr(ParenthesizedQuery()) { Pos = t.Start };
            case "UNIQUE": throw Err.Unsupported("The UNIQUE predicate", t.Start);
            case "ROW" when IsSymbolAt(1, "("):
                _i += 2;
                var items = Separated(ParseExpr);
                ExpectSymbol(")");
                return new RowExpr(items) { Pos = t.Start };
            case "DATE" or "TIME" or "TIMESTAMP" or "UUID" when Peek().Kind == TokenKind.String || t.Text == "TIMESTAMP" && IsAt(1, "WITH") && Peek(4).Kind == TokenKind.String:
                return ParseTypedLiteral();
            case "INTERVAL" when Peek().Kind == TokenKind.String || Peek() is { Kind: TokenKind.Symbol, Text: "-" or "+" } && Peek(2).Kind == TokenKind.String:
                _i++;
                var sign = TrySymbol("-");
                if (!sign) TrySymbol("+");
                var text = _tokens[_i++].Text;
                var interval = IntervalQualifier();
                // The digits of the literal are those written
                var value = Convert.Interval((sign ? "-" : "") + text, interval with { Length = 18, Scale = 7 }) ?? throw Err.Make("22007", $"'{text}' is not a valid {interval}.", t.Start);
                return new LiteralExpr(value, interval) { Pos = t.Start };
            case "NEXT" when IsAt(1, "VALUE"):
                _i += 2;
                Expect("FOR");
                _writes = true;
                return new NextValueExpr(QualifiedName("a sequence name")) { Pos = t.Start };
            case "CURRENT_DATE" or "CURRENT_TIME" or "CURRENT_TIMESTAMP" or "LOCALTIME" or "LOCALTIMESTAMP":
                _i++;
                var args = new List<Expr>();
                if (TrySymbol("("))
                {
                    args.Add(new LiteralExpr(SqlValue.Int(Size()), SqlType.Integer));
                    ExpectSymbol(")");
                }
                return new FunctionExpr(t.Text, args) { Pos = t.Start };
            case "CURRENT_USER" or "SESSION_USER" or "SYSTEM_USER" or "CURRENT_ROLE" or "CURRENT_SCHEMA" or "CURRENT_CATALOG" when !IsSymbolAt(1, "."):
                _i++;
                return new FunctionExpr(t.Text, []) { Pos = t.Start };
            case "LEFT" or "RIGHT" when IsSymbolAt(1, "("): return ParseNameOrCall();
            case "ANY" or "SOME" when IsSymbolAt(1, "("): return ParseNameOrCall();
        }
        return IsReserved(t.Text) ? throw Unexpected("an expression") : ParseNameOrCall();
    }

    private static SqlType NumberType(SqlValue v)
    {
        if (v.Kind == Kind.Double) return SqlType.Double;
        if (v.Kind == Kind.Integer) return v.Bits <= int.MaxValue ? SqlType.Integer : SqlType.BigInt;
        var d = v.AsDecimal;
        var digits = Math.Max(d.Scale, Math.Abs(decimal.Truncate(d)).ToString(System.Globalization.CultureInfo.InvariantCulture).Length + d.Scale);
        return new SqlType(SqlTypeCode.Numeric, Math.Min(digits, SqlType.MaxPrecision), Math.Min((int)d.Scale, SqlType.MaxPrecision));
    }

    private LiteralExpr ParseTypedLiteral()
    {
        var t = _tokens[_i++];
        if (t.Text == "TIMESTAMP" && Is("WITH")) { Extension("TIMESTAMP WITH TIME ZONE before a literal", t.Start); _i++; Expect("TIME"); Expect("ZONE"); }
        var text = _tokens[_i++].Text;
        switch (t.Text)
        {
            case "DATE" when (_dialect.Db2Syntax ? Db2Text.TryDate(text, out var date) : Convert.TryDate(text, out date)): return new LiteralExpr(date, SqlType.Date) { Pos = t.Start };
            case "TIME" when (_dialect.Db2Syntax ? Db2Text.TryTime(text, out var time) : Convert.TryTime(text, out time)): return new LiteralExpr(SqlValue.Time(time), new SqlType(SqlTypeCode.Time, -1, Digits())) { Pos = t.Start };
            case "TIMESTAMP" when text.Contains(':') && Convert.TryTimestamp(text, out var ticks, out var offset):
                return offset is { } o
                    ? new LiteralExpr(SqlValue.TimestampTz(ticks - o * TimeSpan.TicksPerMinute, o), new SqlType(SqlTypeCode.TimestampTz, -1, Digits())) { Pos = t.Start }
                    : new LiteralExpr(SqlValue.Timestamp(ticks), new SqlType(SqlTypeCode.Timestamp, -1, Digits())) { Pos = t.Start };
            case "TIMESTAMP" when _dialect.Db2Syntax && Db2Text.TryTimestamp(text, out var stamp): return new LiteralExpr(SqlValue.Timestamp(stamp), new SqlType(SqlTypeCode.Timestamp, -1, 6)) { Pos = t.Start };
            case "UUID" when Guid.TryParse(text, out var guid):
                Extension("UUID", t.Start);
                return new LiteralExpr(SqlValue.Uuid(guid), SqlType.Uuid) { Pos = t.Start };
        }
        throw Err.Make(t.Text == "UUID" ? "22018" : "22007", $"'{text}' is not a valid {t.Text}.", t.Start);

        int Digits()
        {
            var dot = text.IndexOf('.');
            return dot < 0 ? 0 : Math.Min(7, text.Skip(dot + 1).TakeWhile(char.IsAsciiDigit).Count());
        }
    }

    private Expr ParseParenthesis()
    {
        var position = Current.Start;
        if (StartsQuery(1)) return new SubqueryExpr(ParenthesizedQuery()) { Pos = position };
        if (StartsNestedQuery())
        {
            var (mark, count) = (_i, _parameters.Count);
            try { return new SubqueryExpr(ParenthesizedQuery()) { Pos = position }; }
            catch (DnpDbException)
            {
                _i = mark;
                _parameters.RemoveRange(count, _parameters.Count - count);
            }
        }
        _i++;
        var items = Separated(ParseExpr);
        ExpectSymbol(")");
        if (items.Count > 1 && _dialect.Firebird) throw Err.Syntax("Token unknown: Firebird compares single values, not rows.", position);
        if (items.Count > 1) return new RowExpr(items) { Pos = position };
        // Without more of ISO SQL, it is the name of a column
        if (_dialect.Duck && !(IsIntervalField() && (IsSymbolAt(1, "(") || IsAt(1, "TO")))) return items[0];
        if (IsIntervalField() && LikePg) { PostgresInterval(); return _dialect.Duck && items[0] is BinaryExpr { Op: BinOp.Sub } minus ? new FunctionExpr("ISO_INTERVAL", [minus.L, minus.R]) { Pos = position } : new FunctionExpr("ISO_INTERVAL", items) { Pos = position }; }
        return IsIntervalField() && !_dialect.MySql ? new IntervalOfExpr(items[0], IntervalQualifier()) { Pos = position } : items[0];
    }

    private CaseExpr ParseCase()
    {
        var position = _tokens[_i++].Start;
        var operand = Is("WHEN") ? null : ParseExpr();
        var branches = new List<(Expr, Expr)>();
        while (Try("WHEN"))
        {
            var whens = Separated(ParseExpr);
            Expect("THEN");
            var then = ParseExpr();
            if (operand == null && whens.Count > 1) throw Err.Syntax("Only CASE with an operand takes several values after WHEN.", position);
            foreach (var w in whens) branches.Add((w, then));
        }
        if (branches.Count == 0) throw Unexpected("WHEN");
        var otherwise = Try("ELSE") ? ParseExpr() : null;
        Expect("END");
        return new CaseExpr(operand, branches, otherwise) { Pos = position };
    }

    private Expr ParseNameOrCall()
    {
        var first = _tokens[_i++];
        if (first.Kind == TokenKind.Word && IsSymbol("(") && !(_dialect.Oracle && IsPlus)) return ParseCall(first);
        var parts = new List<string> { NameOf(first) };
        while (IsSymbol(".") && parts.Count < (_dialect.TSql ? 4 : 3))
        {
            _i++;
            if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted)) throw Unexpected("a column name");
            parts.Add(NameOf(_tokens[_i++]));
        }
        // The name of the database says nothing here: a connection has one
        if (parts.Count == 4) parts.RemoveAt(0);
        // SYSIBM.LENGTH(x)
        if (_dialect.Db2Syntax && parts is ["SYSIBM" or "SYSFUN", _] && IsSymbol("(")) return ParseCall(Previous);
        if (_dialect.Oracle && PsPathCall(parts, first) is { } path) return path;
        if (_dialect.Firebird && (parts.Count == 2 || first.Kind == TokenKind.Quoted) && TrySymbol("("))
        {
            List<Expr> given = IsSymbol(")") ? [] : Separated(ParseExpr);
            ExpectSymbol(")");
            return new FunctionExpr(parts[^1], given) { Path = parts.Count == 1 ? null : [.. parts], Pos = first.Start, Shown = parts[^1] };
        }
        if ((_dialect.Db2Syntax || _dialect.Oracle) && parts.Count > 1 && Previous is { Kind: TokenKind.Word, Text: "NEXTVAL" or "CURRVAL" })
        {
            var sequence = new ObjectName(parts.Count > 2 ? parts[0] : null, parts[^2]);
            if (parts[^1] == "CURRVAL") return new PreviousValueExpr(sequence) { Pos = first.Start };
            _writes = true;
            return new NextValueExpr(sequence) { Pos = first.Start };
        }
        // What LENGTH, LOCATE and others count in
        if (_dialect.Db2Syntax && parts is ["CODEUNITS16" or "CODEUNITS32" or "OCTETS"] && IsSymbol(")")) return new LiteralExpr(SqlValue.Str(parts[0]), SqlType.VarChar) { Pos = first.Start };
        if (_dialect.Oracle && IsPlus) { _i += 3; return new ColumnExpr([.. parts]) { Pos = first.Start, Outer = true }; }
        if (_dialect.Oracle && (parts.Count == 3 || parts.Count == 2 && IsSymbol("[")))
        {
            var (at, read) = (_tokens.IndexOf(first), _i);
            var tail = JsonTail(at);
            return new ColumnExpr([.. parts.Count == 3 && _i == read ? parts : parts[..2]]) { Pos = first.Start, Json = tail };
        }
        return new ColumnExpr([.. parts]) { Pos = first.Start };
    }

    private Expr ParseCall(Token name)
    {
        ExpectSymbol("(");
        if (_dialect.MySql) return MyCall(name);
        if (_dialect.Oracle && OracleCall(name) is { } own) return own;
        var position = name.Start;
        FunctionExpr call;
        switch (name.Text)
        {
            case "EXTRACT":
            {
                if (Current.Kind != TokenKind.Word) throw Unexpected("a field");
                var field = _tokens[_i++].Text;
                Expect("FROM");
                var source = ParseExpr();
                ExpectSymbol(")");
                return new ExtractExpr(field, source) { Pos = position };
            }
            case "TRIM":
            {
                var side = Try("LEADING") ? "LTRIM" : Try("TRAILING") ? "RTRIM" : "TRIM";
                if (side == "TRIM") Try("BOTH");
                var first = Is("FROM") ? null : ParseExpr();
                List<Expr> args = Try("FROM") ? first == null ? [ParseExpr()] : [ParseExpr(), first] : [first!];
                call = new FunctionExpr(side, args) { Pos = position };
                break;
            }
            case "SUBSTRING":
            {
                var args = new List<Expr> { ParseExpr() };
                if (Try("FROM") || TrySymbol(",")) args.Add(ParseExpr());
                if (Try("FOR") || TrySymbol(",")) args.Add(ParseExpr());
                if (args.Count == 1) throw Unexpected("FROM");
                if (Try("USING") || _dialect.Db2Syntax && TrySymbol(",")) Unit();
                call = new FunctionExpr("SUBSTRING", args) { Pos = position };
                break;
            }
            case "POSITION":
            {
                var what = ParseAdditive();
                if (!_dialect.Db2Syntax || !TrySymbol(",")) Expect("IN");
                call = new FunctionExpr("POSITION", [what, ParseExpr()]) { Pos = position };
                if (Try("USING") || _dialect.Db2Syntax && TrySymbol(",")) Unit();
                break;
            }
            case "CHAR_LENGTH" or "CHARACTER_LENGTH":
                call = new FunctionExpr("CHAR_LENGTH", [ParseExpr()]) { Pos = position };
                if (Try("USING")) Unit();
                break;
            case "OVERLAY":
            {
                var args = new List<Expr> { ParseExpr() };
                Expect("PLACING");
                args.Add(ParseExpr());
                Expect("FROM");
                args.Add(ParseExpr());
                if (Try("FOR")) args.Add(ParseExpr());
                call = new FunctionExpr("OVERLAY", args) { Pos = position };
                break;
            }
            case "JSON_VALUE" or "JSON_QUERY" or "JSON_EXISTS" or "JSON_OBJECT" or "JSON_ARRAY" or "JSON_OBJECTAGG" or "JSON_ARRAYAGG":
                return ParseTail(ParseJsonCall(name));
            default:
            {
                var (star, distinct) = (false, false);
                var args = new List<Expr>();
                List<SortItem>? order = null;
                List<string?>? names = null;
                if (TrySymbol("*")) star = true;
                else if (!IsSymbol(")"))
                {
                    distinct = Try("DISTINCT");
                    if (!distinct) Try("ALL");
                    args = _dialect.TSql && TakesDatePart(name.Text) ? DatePartArguments() : _dialect.Oracle ? PsNamed(out names) : Separated(ParseExpr);
                    if (_dialect.Oracle && name.Text == "COLLECT" && Try("ORDER")) { Expect("BY"); order = ParseSortList(); }
                    if (Is("ORDER")) throw Unexpected("')'");
                    // LISTAGG(x, ',' ON OVERFLOW ERROR)
                    if (Try("ON")) { Expect("OVERFLOW"); if (Is("TRUNCATE")) throw Err.Unsupported("ON OVERFLOW TRUNCATE", Current.Start); Expect("ERROR"); }
                }
                var called = _dialect.Db2Syntax ? Db2Aggregate(name.Text, args.Count, distinct) : _dialect.TSql ? TSqlAggregate(name.Text) : name.Text;
                call = new FunctionExpr(called, args) { Pos = position, Star = star, Distinct = distinct, WithinGroup = order, Names = names, Keys = args.Count > 0 ? _keys : null };
                _keys = null;
                break;
            }
        }
        ExpectSymbol(")");
        return _dialect.Db2Syntax ? Db2Tail(call) : _dialect.TSql ? TSqlTail(call, name.Text) : ParseTail(call);

        void Unit()
        {
            if (Is("OCTETS")) throw Err.Unsupported("USING OCTETS", Current.Start);
            if (_dialect.Db2Syntax && (Try("CODEUNITS32") || Try("CODEUNITS16"))) return;
            Expect("CHARACTERS");
        }
    }

    // FILTER, WITHIN GROUP, IGNORE NULLS and OVER
    private FunctionExpr ParseTail(FunctionExpr call)
    {
        if (Try("WITHIN", "GROUP"))
        {
            ExpectSymbol("(");
            Expect("ORDER");
            Expect("BY");
            call = call with { WithinGroup = ParseSortList() };
            ExpectSymbol(")");
        }
        if (_dialect.Oracle && call is { WithinGroup: not null, Name: "RANK" or "DENSE_RANK" or "PERCENT_RANK" or "CUME_DIST" }) call = call with { Name = "PLACE " + call.Name };
        if (_dialect.Oracle && Is("KEEP") && IsSymbolAt(1, "(")) call = call with { Keep = OracleKeep() };
        if (Is("FILTER") && IsSymbolAt(1, "("))
        {
            _i += 2;
            if (!_dialect.Duck) Expect("WHERE");
            else Try("WHERE");
            call = call with { Filter = ParseExpr() };
            ExpectSymbol(")");
        }
        if (_dialect.Duck) { }
        else if (Is("RESPECT") && IsAt(1, "NULLS")) _i += 2;
        else if (Is("IGNORE") && IsAt(1, "NULLS")) { _i += 2; call = call with { IgnoreNulls = true }; }
        if (Try("OVER")) call = call with { Over = IsSymbol("(") ? ParseWindow() : new WindowSpec(Name("a window"), null, null, FrameUnit.Range, null, null, FrameExclusion.NoOthers) };
        return call;
    }

    private FunctionExpr ParseJsonCall(Token name)
    {
        var args = new List<Expr>();
        var options = new Dictionary<string, object?>();
        switch (name.Text)
        {
            case "JSON_VALUE" or "JSON_QUERY" or "JSON_EXISTS":
                args.Add(ParseExpr());
                if (Try("FORMAT")) Expect("JSON");
                if (_dialect.TSql && IsSymbol(")")) break;
                ExpectSymbol(",");
                args.Add(ParseExpr());
                if (Is("PASSING")) throw Err.Unsupported("PASSING", Current.Start);
                if (Try("RETURNING")) options["RETURNING"] = ParseType();
                if (Is("WITH") || Is("WITHOUT"))
                {
                    var with = _tokens[_i++].Text == "WITH";
                    var conditional = Try("CONDITIONAL");
                    if (!conditional) Try("UNCONDITIONAL");
                    Try("ARRAY");
                    Expect("WRAPPER");
                    options["WRAPPER"] = with ? conditional ? "CONDITIONAL" : "WITH" : "WITHOUT";
                }
                while (Is("NULL") || Is("ERROR") || Is("DEFAULT") || Is("EMPTY") || Is("TRUE") || Is("FALSE") || Is("UNKNOWN"))
                {
                    object choice = _tokens[_i++].Text;
                    if (choice is "DEFAULT") { args.Add(ParseExpr()); choice = args.Count - 1; }
                    else if (choice is "EMPTY") choice = Try("OBJECT") ? "{}" : Try("ARRAY") || true ? "[]" : "";
                    Expect("ON");
                    if (Try("EMPTY")) options["EMPTY"] = choice;
                    else { Expect("ERROR"); options["ERROR"] = choice; }
                }
                break;
            case "JSON_OBJECT" or "JSON_OBJECTAGG":
                while (!IsSymbol(")") && !IsNullClause() && !Is("RETURNING") && !(Is("WITH") || Is("WITHOUT")))
                {
                    if (args.Count > 0) ExpectSymbol(",");
                    if (Is("KEY") && !IsSymbolAt(1, ":") && !IsAt(1, "VALUE")) _i++;
                    args.Add(ParseAdditive());
                    if (!TrySymbol(":")) Expect("VALUE");
                    args.Add(ParseExpr());
                    if (Try("FORMAT")) { Expect("JSON"); args[^1] = new CastExpr(args[^1], SqlType.Json); }
                }
                NullClause("NULL");
                if ((Is("WITH") || Is("WITHOUT")) && IsAt(1, "UNIQUE")) { options["UNIQUE"] = Is("WITH"); _i += 2; Try("KEYS"); }
                break;
            default:
                if (StartsQuery()) throw Err.Unsupported("JSON_ARRAY with a query", Current.Start);
                List<SortItem>? order = null;
                while (!IsSymbol(")") && !IsNullClause() && !Is("RETURNING") && !Is("ORDER"))
                {
                    if (args.Count > 0) ExpectSymbol(",");
                    args.Add(ParseExpr());
                    if (Try("FORMAT")) { Expect("JSON"); args[^1] = new CastExpr(args[^1], SqlType.Json); }
                }
                if (Try("ORDER", "BY")) order = ParseSortList();
                NullClause("ABSENT");
                if (Try("RETURNING")) options["RETURNING"] = ParseType();
                ExpectSymbol(")");
                return new FunctionExpr(name.Text, args) { Pos = name.Start, Options = options, WithinGroup = order };
        }
        if (Try("RETURNING")) options["RETURNING"] = ParseType();
        ExpectSymbol(")");
        return new FunctionExpr(name.Text, args) { Pos = name.Start, Options = options };

        bool IsNullClause() => (Is("NULL") || Is("ABSENT")) && IsAt(1, "ON");
        void NullClause(string normal)
        {
            options["NULLS"] = normal;
            if (!IsNullClause()) return;
            options["NULLS"] = Current.Text;
            _i += 2;
            Expect("NULL");
        }
    }
}
