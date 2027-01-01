using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What Oracle writes differently, turned into the same tree as ISO SQL.</summary>
internal sealed partial class Parser
{
    private static HashSet<string> OracleReserved => OracleReserved_.All;
    private static class OracleReserved_
    {
        public static readonly HashSet<string> All = new(
            ("ACCESS ADD ALL ALTER AND ANY AS ASC AUDIT BETWEEN BY CHAR CHECK CLUSTER COLUMN COMMENT COMPRESS CONNECT CREATE CURRENT DATE DECIMAL DEFAULT DELETE DESC DISTINCT DROP ELSE EXCLUSIVE EXISTS " +
             "FILE FLOAT FOR FROM GRANT GROUP HAVING IDENTIFIED IMMEDIATE IN INCREMENT INDEX INITIAL INSERT INTEGER INTERSECT INTO IS LEVEL LIKE LOCK LONG MAXEXTENTS MINUS MLSLABEL MODE MODIFY NESTED_TABLE_ID " +
             "NOAUDIT NOCOMPRESS NOT NOWAIT NULL NUMBER OF OFFLINE ON ONLINE OPTION OR ORDER PCTFREE PRIOR PUBLIC RAW RENAME RESOURCE REVOKE ROW ROWID ROWNUM ROWS SELECT SESSION SET SHARE SIZE SMALLINT START " +
             "SUCCESSFUL SYNONYM SYSDATE TABLE THEN TO TRIGGER UID UNION UNIQUE UPDATE USER VALIDATE VALUES VARCHAR VARCHAR2 VIEW WHENEVER WHERE WITH").Split(' '));
    }

    // Names of columns otherwise, but not aliases without AS
    private bool StartsOracleClause => Current.Kind == TokenKind.Word && (Current.Text == "BULK" && IsAt(1, "COLLECT") ||
        Current.Text is "JOIN" or "LEFT" or "RIGHT" or "FULL" or "INNER" or "CROSS" or "NATURAL" or "USING" or "FETCH" or "OFFSET" or "EXCEPT" or "RETURNING" or "RETURN" or "WHEN" or "END" or "PIVOT" or "UNPIVOT" or "MODEL" or "LOG" or "WINDOW" or "QUALIFY");

    /// <summary>The name of a column without an alias: its text, without blanks and in upper case.</summary>
    private string Unnamed(int first)
    {
        var sb = new StringBuilder();
        for (var i = first; i < _i; i++) sb.Append(_sql, _tokens[i].Start, _tokens[i].End - _tokens[i].Start);
        var text = _tokens[first..].Take(_i - first).Any(t => t.Kind == TokenKind.Quoted) ? sb.ToString() : sb.ToString().ToUpperInvariant();
        return new string([.. text.Where(c => !char.IsWhiteSpace(c))]);
    }

    // * stands alone, and FROM or the end follows
    private void CheckOracleItems(List<SelectItem> items)
    {
        if (items.Count > 1 && items.Find(i => i.Star && i.Qualifier == null) is { } star) throw Err.Syntax("* can only stand alone. Put the name of a table in front.", star.Pos).As(923);
        if (Current.Kind is TokenKind.Number or TokenKind.String or TokenKind.Quoted || Current.Kind == TokenKind.Word && !IsReserved(Current.Text) && !StartsOracleClause) throw Unexpected("FROM").As(923);
    }

    private static SqlType OracleNumberType(Token t) => t.Value.Kind == Kind.Double ? t.End > t.Start && t.Text[^1] is 'f' or 'F' ? SqlType.Real : SqlType.Double : SqlType.Number;

    // ---- Types

    private SqlType OracleType()
    {
        var position = Current.Start;
        if (Current.Kind != TokenKind.Word) throw Unexpected("a type");
        var word = _tokens[_i++].Text;
        switch (word)
        {
            case "NUMBER" or "NUMERIC" or "DECIMAL" or "DEC":
            {
                if (!TrySymbol("(")) return word == "NUMBER" ? SqlType.Number : OracleText.Whole;
                var precision = 38;
                var any = TrySymbol("*");
                if (!any) precision = Size();
                int? scale = TrySymbol(",") ? (int)Whole() : null;
                ExpectSymbol(")");
                if (any && scale is null or 0) return OracleText.Whole;
                if (precision is < 1 or > 38) throw Err.Make("42611", "numeric precision specifier is out of range (1 to 38)", position).As(1727);
                if (scale is < -84 or > 127) throw Err.Make("42611", "numeric scale specifier is out of range (-84 to 127)", position).As(1728);
                return SqlType.Number with { Length = precision, Scale = scale ?? 0 };
            }
            case "INTEGER" or "INT" or "SMALLINT": return OracleText.Whole;
            case "FLOAT":
            {
                var bits = 126;
                if (TrySymbol("(")) { bits = Size(); ExpectSymbol(")"); }
                if (bits is < 1 or > 126) throw Err.Make("42611", "floating point precision is out of range (1 to 126)", position).As(1724);
                return SqlType.Number with { Scale = bits };
            }
            case "REAL": return SqlType.Number with { Scale = 63 };
            case "DOUBLE": Expect("PRECISION"); return SqlType.Number with { Scale = 126 };
            case "BINARY_FLOAT": return SqlType.Real;
            case "BINARY_DOUBLE": return SqlType.Double;
            case "CHAR" or "CHARACTER" or "NCHAR" or "NATIONAL":
            {
                var national = word is "NCHAR" or "NATIONAL";
                if (word == "NATIONAL" && !Try("CHARACTER")) Expect("CHAR");
                return Text(Try("VARYING") ? SqlTypeCode.VarChar : SqlTypeCode.Char, national);
            }
            case "VARCHAR2" or "VARCHAR" or "NVARCHAR2": return Text(SqlTypeCode.VarChar, word[0] == 'N');
            case "LONG": return Try("RAW") ? SqlType.Blob : SqlType.Clob;
            case "CLOB": return SqlType.Clob;
            case "NCLOB": return SqlType.Clob with { Variant = Variant.National };
            case "BLOB": return SqlType.Blob;
            case "RAW":
            {
                if (!TrySymbol("(")) { if (IsIn("CAST")) return SqlType.VarBinary; throw Err.Make("42611", "missing left parenthesis", position).As(906); }
                var n = Size();
                ExpectSymbol(")");
                return n is >= 1 and <= 32767 ? new SqlType(SqlTypeCode.VarBinary, n) : throw Err.Make("42611", "specified length too long for its datatype", position).As(910);
            }
            case "DATE": return SqlType.OracleDate;
            case "TIMESTAMP":
            {
                var digits = Fraction(6);
                if (!Try("WITH")) return new SqlType(SqlTypeCode.Timestamp, -1, digits);
                var local = Try("LOCAL");
                Expect("TIME");
                Expect("ZONE");
                return new SqlType(SqlTypeCode.TimestampTz, -1, digits) { Variant = local ? Variant.LocalZone : Variant.None };
            }
            case "INTERVAL":
            {
                if (Try("YEAR"))
                {
                    var years = Fraction(2);
                    Expect("TO");
                    Expect("MONTH");
                    return new SqlType(SqlTypeCode.IntervalYM, years, 0, IntervalField.Year, IntervalField.Month);
                }
                Expect("DAY");
                var days = Fraction(2);
                Expect("TO");
                Expect("SECOND");
                return new SqlType(SqlTypeCode.IntervalDT, days, Fraction(6), IntervalField.Day, IntervalField.Second);
            }
            case "BOOLEAN" or "BOOL": return SqlType.Boolean;
            case "JSON": return SqlType.Json;
            case "XMLTYPE" or "SDO_GEOMETRY" or "VECTOR" or "BFILE": throw Err.Unsupported($"The type {word}", position);
        }
        throw Err.Make("42704", $"Unknown type {word}. Columns cannot have types of objects or collections here.", position).As(902);

        int Fraction(int normal)
        {
            if (!TrySymbol("(")) return normal;
            var n = Size();
            ExpectSymbol(")");
            return n <= 9 ? n : throw Err.Make("42611", "datetime/interval precision is out of range (0 to 9)", position).As(30088);
        }

        bool IsIn(string _) => IsSymbol(")");

        SqlType Text(SqlTypeCode code, bool national)
        {
            if (!TrySymbol("("))
            {
                if (code == SqlTypeCode.VarChar && !IsSymbol(")")) throw Err.Make("42611", "missing left parenthesis", position).As(906);
                return new SqlType(code, code == SqlTypeCode.Char ? 1 : 4000) { Variant = national ? Variant.National : Variant.None };
            }
            var n = Size();
            var chars = Try("CHAR");
            if (!chars) Try("BYTE");
            ExpectSymbol(")");
            if (n == 0) throw Err.Make("42611", "zero-length columns are not allowed", position).As(1723);
            if (n > (code == SqlTypeCode.Char ? 2000 : 32767)) throw Err.Make("42611", "specified length too long for its datatype", position).As(910);
            return new SqlType(code, n) { Variant = national ? Variant.National : chars ? Variant.Characters : Variant.None };
        }
    }

    // ---- Expressions

    private Expr? OraclePrimary(Token t)
    {
        switch (t.Text)
        {
            case "SYSDATE" or "SYSTIMESTAMP" or "USER" or "UID" or "SESSIONTIMEZONE" or "DBTIMEZONE" or "CURRENT_DATE" when !IsSymbolAt(1, ".") && !IsSymbolAt(1, "("):
                _i++;
                return new FunctionExpr(t.Text, []) { Pos = t.Start };
            case "ROWNUM" or "LEVEL" or "CONNECT_BY_ISLEAF" or "CONNECT_BY_ISCYCLE" when !IsSymbolAt(1, "."):
                _i++;
                return new FunctionExpr(t.Text, []) { Pos = t.Start };
            case "ROWID": _i++; return new ColumnExpr(["ROWID"]) { Pos = t.Start };
            case "PRIOR" or "CONNECT_BY_ROOT" when !IsSymbolAt(1, "."):
                _i++;
                return new FunctionExpr(t.Text, [ParsePrimary()]) { Pos = t.Start };
            case "SYSTIMESTAMP" when IsSymbolAt(1, "("):
                _i += 2;
                Size();
                ExpectSymbol(")");
                return new FunctionExpr(t.Text, []) { Pos = t.Start };
            case "DATE" when Peek().Kind == TokenKind.String:
                _i += 2;
                return Convert.TryDate(Previous.Text, out var date) ? new LiteralExpr(SqlValue.Timestamp(date.Bits * TimeSpan.TicksPerDay), SqlType.OracleDate) { Pos = t.Start }
                    : throw Err.Make("22007", $"'{Previous.Text}' is not a valid DATE.", t.Start).As(1861);
            case "TIMESTAMP" when Peek().Kind == TokenKind.String:
            {
                _i += 2;
                var text = Previous.Text;
                if (!Convert.TryTimestamp(text, out var ticks, out var offset)) throw Err.Make("22007", $"'{text}' is not a valid TIMESTAMP.", t.Start).As(1861);
                return offset is { } o ? new LiteralExpr(SqlValue.TimestampTz(ticks - o * TimeSpan.TicksPerMinute, o), new SqlType(SqlTypeCode.TimestampTz, -1, 9)) { Pos = t.Start }
                    : new LiteralExpr(SqlValue.Timestamp(ticks), new SqlType(SqlTypeCode.Timestamp, -1, 9)) { Pos = t.Start };
            }
        }
        return null;
    }

    private bool IsPlus => IsSymbol("(") && IsSymbolAt(1, "+") && IsSymbolAt(2, ")");

    // KEEP (DENSE_RANK LAST ORDER BY ...)
    private (List<SortItem>, bool) OracleKeep()
    {
        _i += 2;
        Expect("DENSE_RANK");
        var last = Try("LAST");
        if (!last) Expect("FIRST");
        Expect("ORDER");
        Expect("BY");
        var order = ParseSortList();
        ExpectSymbol(")");
        return (order, last);
    }

    // x = ANY (1, 2), and x > ALL (1, 2)
    private Expr OracleAny(Expr left, BinOp op, bool all, int position)
    {
        ExpectSymbol("(");
        var items = Separated(ParseExpr);
        ExpectSymbol(")");
        return items.Select(i => (Expr)new BinaryExpr(op, left, i) { Pos = position }).Aggregate((a, b) => new BinaryExpr(all ? BinOp.And : BinOp.Or, a, b) { Pos = position });
    }

    // ---- Queries

    // START WITH and CONNECT BY, in any order
    private ConnectClause? Connection()
    {
        if (!(Is("START") && IsAt(1, "WITH")) && !(Is("CONNECT") && IsAt(1, "BY"))) return null;
        var position = Current.Start;
        var start = Try("START", "WITH") ? ParseExpr() : null;
        Expect("CONNECT");
        Expect("BY");
        var noCycle = Try("NOCYCLE");
        var by = ParseExpr();
        if (start == null && Try("START", "WITH")) start = ParseExpr();
        return new ConnectClause(start, by, noCycle, null, position);
    }

    private List<SortItem>? Siblings()
    {
        if (!Is("ORDER") || !IsAt(1, "SIBLINGS")) return null;
        _i += 2;
        Expect("BY");
        return ParseSortList();
    }

    // Locks are taken for the whole database, so that FOR UPDATE has nothing to do
    private void OracleQueryEnd()
    {
        if (!Is("FOR") || !IsAt(1, "UPDATE")) return;
        _i += 2;
        _forUpdate = true;
        if (Try("OF")) Separated(() => { ParseNameOrCall(); return 0; });
        if (Try("NOWAIT")) return;
        if (Try("WAIT")) Size();
        else if (Try("SKIP")) Expect("LOCKED");
    }

    // Every row belongs to the sample
    private void OracleSample()
    {
        if (Is("PARTITION") && IsSymbolAt(1, "(") || Is("SUBPARTITION") && IsSymbolAt(1, "(")) throw Err.Unsupported("Reading one partition", Current.Start);
        if (Is("AS") && IsAt(1, "OF") || Is("VERSIONS") && IsAt(1, "BETWEEN")) throw Err.Unsupported("Flashback", Current.Start);
        if (!Is("SAMPLE") || !IsSymbolAt(1, "(") && !IsAt(1, "BLOCK")) return;
        _i++;
        Try("BLOCK");
        ExpectSymbol("(");
        ParseAdditive();
        ExpectSymbol(")");
        if (Try("SEED")) { ExpectSymbol("("); ParseAdditive(); ExpectSymbol(")"); }
    }

    private TableRef? OracleTable(TableRef left, int position)
    {
        if (Try("CROSS", "APPLY")) return new JoinTable(JoinKind.Inner, left, ParseTablePrimary(StartsQuery(1)), null, null, false) { Pos = position };
        if (Try("OUTER", "APPLY")) return new JoinTable(JoinKind.Left, left, ParseTablePrimary(StartsQuery(1)), new LiteralExpr(SqlValue.True, SqlType.Boolean), null, false) { Pos = position };
        if (Is("MODEL") || Is("MATCH_RECOGNIZE")) throw Err.Unsupported(Current.Text, position);
        if (Is("PIVOT") && (IsSymbolAt(1, "(") || IsAt(1, "XML"))) return Pivot();
        if (Is("UNPIVOT") && (IsSymbolAt(1, "(") || IsAt(2, "NULLS"))) return Unpivot();
        return null;

        OraclePivot Pivot()
        {
            _i++;
            if (Is("XML")) throw Err.Unsupported("PIVOT XML", position);
            ExpectSymbol("(");
            var calls = Separated(() =>
            {
                if (ParsePrimary() is not FunctionExpr call) throw Err.Make("42601", "expect aggregate function inside pivot operation", position).As(56902);
                return (call, Try("AS") || Current.Kind == TokenKind.Quoted || Current.Kind == TokenKind.Word && !Is("FOR") ? Name() : null);
            });
            Expect("FOR");
            var by = Columns().ConvertAll(n => new ColumnExpr([n]) { Pos = position });
            Expect("IN");
            ExpectSymbol("(");
            if (StartsQuery() || Is("ANY")) throw Err.Unsupported("PIVOT without a list of values", Current.Start);
            var values = Separated(() =>
            {
                var first = _i;
                var e = ParseExpr();
                // Unlike in SELECT, strings keep their case
                var name = string.Concat(_tokens[first.._i].Select(t => t.Kind == TokenKind.Word ? t.Text : _sql[t.Start..t.End]));
                if (Try("AS") || Current.Kind is TokenKind.Quoted or TokenKind.Word) name = Name();
                return (e is RowExpr row ? row.Items : [e], name);
            });
            ExpectSymbol(")");
            ExpectSymbol(")");
            return new OraclePivot(left, calls, by, values, Correlation().Item1) { Pos = position };
        }

        OracleUnpivot Unpivot()
        {
            _i++;
            var nulls = Try("INCLUDE");
            if (nulls || Try("EXCLUDE")) Expect("NULLS");
            ExpectSymbol("(");
            var values = Columns();
            Expect("FOR");
            var by = Columns();
            Expect("IN");
            ExpectSymbol("(");
            var rows = Separated(() =>
            {
                var columns = Columns();
                List<Expr>? named = null;
                if (Try("AS")) named = ParsePrimary() is var e && e is RowExpr row ? row.Items : [e];
                return (columns, named);
            });
            ExpectSymbol(")");
            ExpectSymbol(")");
            return new OracleUnpivot(left, nulls, values, by, rows, Correlation().Item1) { Pos = position };
        }

        List<string> Columns() => IsSymbol("(") ? NameList() : [Name("a column name")];
    }

    // ---- Changes

    private ChangeStatement OracleChange()
    {
        _writes = true;
        var position = Current.Start;
        switch (_tokens[_i++].Text)
        {
            case "INSERT":
            {
                if (Is("ALL") || Is("FIRST")) return InsertAll();
                Expect("INTO");
                var (table, of, alias) = Target();
                if (of != null) throw Err.Unsupported("INSERT into a query", position);
                var columns = IsSymbol("(") && !StartsNestedQuery() ? NamesOfColumns() : null;
                return Returning(new InsertStatement(table, columns, ParseQueryExpression(), null) { Pos = position, As = alias });
            }
            case "UPDATE":
            {
                var (table, of, alias) = Target();
                Expect("SET");
                var set = ParseAssignments();
                return Returning(new UpdateStatement(table, alias, set, Try("WHERE") ? PsCurrent() ?? ParseExpr() : null) { Pos = position, From = of });
            }
            case "DELETE":
            {
                Try("FROM");
                var (table, of, alias) = Target();
                return Returning(new DeleteStatement(table, alias, Try("WHERE") ? PsCurrent() ?? ParseExpr() : null) { Pos = position, From = of });
            }
            default: return Merge();
        }

        // A table, or a query in parentheses that shows its rows
        (ObjectName, List<TableRef>?, string?) Target()
        {
            var only = Try("ONLY");
            var at = Current.Start;
            if (IsSymbol("(") && StartsQuery(1))
            {
                _i++;
                var q = ParseQueryExpression();
                ExpectSymbol(")");
                var name = Alias();
                return (new ObjectName(null, name ?? ""), [new DerivedTable(q, false, name, null) { Pos = at }], name);
            }
            if (only) ExpectSymbol("(");
            var table = QualifiedName("a table name");
            if (only) ExpectSymbol(")");
            return (table, null, IsAlias && !Is("SET") && !Is("LOG") ? Name() : null);
        }

        List<string> NamesOfColumns()
        {
            ExpectSymbol("(");
            // Some write the name of the table in front
            var names = Separated(() => { var n = Name("a column name"); while (TrySymbol(".")) n = Name("a column name"); return n; });
            ExpectSymbol(")");
            return names;
        }

        ChangeStatement Returning(ChangeStatement s)
        {
            if (Is("LOG") && IsAt(1, "ERRORS")) throw Err.Unsupported("LOG ERRORS", Current.Start);
            if (!Try("RETURNING") && !Try("RETURN")) return s;
            var items = Separated(ParseSelectItem);
            if (_ps != null) { PsInto(); return s with { Output = new OutputClause(items, null, null) }; }
            if (Is("BULK")) throw Err.Unsupported("BULK COLLECT outside PL/SQL", Current.Start);
            Expect("INTO");
            var into = Separated(() => ParsePrimary() is ParamExpr p ? p.Index : throw Err.Syntax("RETURNING ... INTO takes parameters.", Previous.Start));
            if (into.Count != items.Count) throw Err.Make("42601", $"RETURNING gives {items.Count} value(s) for {into.Count} parameter(s).", position).As(into.Count < items.Count ? 947 : 913);
            return s with { Output = new OutputClause(items, null, null), ReturnsInto = [.. into] };
        }

        InsertAllStatement InsertAll()
        {
            var first = _tokens[_i++].Text == "FIRST";
            var branches = new List<InsertBranch>();
            if (Is("INTO")) branches.Add(new InsertBranch(null, false, Into()));
            else
            {
                while (Try("WHEN"))
                {
                    var when = ParseExpr();
                    Expect("THEN");
                    branches.Add(new InsertBranch(when, false, Into()));
                }
                if (branches.Count == 0) throw Unexpected("INTO");
                if (Try("ELSE")) branches.Add(new InsertBranch(null, true, Into()));
            }
            return new InsertAllStatement(first, branches, ParseQueryExpression()) { Pos = position };

            List<(ObjectName, List<string>?, List<Expr>?, int)> Into()
            {
                var all = new List<(ObjectName, List<string>?, List<Expr>?, int)>();
                while (Try("INTO"))
                {
                    var at = Current.Start;
                    var table = QualifiedName("a table name");
                    var columns = IsSymbol("(") && !StartsNestedQuery() ? NamesOfColumns() : null;
                    List<Expr>? values = null;
                    if (Try("VALUES")) { ExpectSymbol("("); values = Separated(ParseExprOrDefault); ExpectSymbol(")"); }
                    all.Add((table, columns, values, at));
                }
                return all.Count > 0 ? all : throw Unexpected("INTO");
            }
        }

        ChangeStatement Merge()
        {
            Expect("INTO");
            var table = QualifiedName("a table name");
            var alias = IsName && !Is("USING") ? Name() : null;
            Expect("USING");
            var source = ParseTableRef();
            Expect("ON");
            if (!IsSymbol("(")) throw Unexpected("'('").As(969);
            var on = ParseExpr();
            var clauses = new List<MergeClause>();
            while (Try("WHEN"))
            {
                var matched = !Try("NOT");
                Expect("MATCHED");
                Expect("THEN");
                if (matched)
                {
                    Expect("UPDATE");
                    Expect("SET");
                    var set = ParseAssignments();
                    var where = Try("WHERE") ? ParseExpr() : null;
                    Expr? gone = null;
                    if (Try("DELETE")) { Expect("WHERE"); gone = ParseExpr(); }
                    clauses.Add(new MergeClause(true, where, set, null, null) { Gone = gone });
                    continue;
                }
                Expect("INSERT");
                var columns = IsSymbol("(") ? NamesOfColumns() : null;
                Expect("VALUES");
                ExpectSymbol("(");
                var values = Separated(ParseExprOrDefault);
                ExpectSymbol(")");
                clauses.Add(new MergeClause(false, Try("WHERE") ? ParseExpr() : null, null, columns, values));
            }
            if (clauses.Count == 0) throw Unexpected("WHEN");
            return Returning(new MergeStatement(table, alias, source, on, clauses) { Pos = position });
        }
    }

    // ---- Definitions

    private bool OracleSequenceOption(bool identity, HashSet<string> given, ref SequenceOptions o)
    {
        if (Try("NOCACHE") || Try("NOORDER") || Try("ORDER") || Try("NOKEEP") || Try("KEEP") || Try("NOSCALE") || Try("GLOBAL") || Try("NOPARTITION")) return true;
        if (Try("NOCYCLE")) { o = o with { Cycle = false }; given.Add("CYCLE"); return true; }
        if (Try("NOMINVALUE")) { given.Add("MIN"); return true; }
        if (Try("NOMAXVALUE")) { given.Add("MAX"); return true; }
        // Exported scripts say MAXVALUE 9999999999999999999999999999
        if ((Is("MAXVALUE") || Is("MINVALUE")) && (Peek().Kind == TokenKind.Number && Peek().Value.Kind == Kind.Decimal || IsSymbolAt(1, "-") && Peek(2).Value.Kind == Kind.Decimal))
        {
            given.Add(_tokens[_i++].Text[..3]);
            TrySymbol("-");
            _i++;
            return true;
        }
        if (identity && Try("LIMIT")) { Expect("VALUE"); return true; }
        return false;
    }

    private ColumnSpec? OracleColumnOption(ColumnSpec column)
    {
        if (Is("DEFAULT") && IsAt(1, "ON") && IsAt(2, "NULL"))
        {
            _i += 3;
            if (Try("FOR", "INSERT") && !Try("ONLY")) throw Err.Unsupported("DEFAULT ON NULL FOR INSERT AND UPDATE", Previous.Start);
            return column with { Default = Source(ParseAdditive), Stored = true, NotNull = true };
        }
        if (Is("GENERATED") || Is("AS") && IsSymbolAt(1, "("))
        {
            var always = false;
            var onNull = false;
            if (Try("GENERATED"))
            {
                always = Try("ALWAYS");
                if (!always && Is("AS")) always = true;
                if (!always)
                {
                    Expect("BY");
                    Expect("DEFAULT");
                    if (Try("ON")) { Expect("NULL"); onNull = true; }
                }
            }
            Expect("AS");
            if (Try("IDENTITY")) return column with { Identity = OracleIdentity(), IdentityAlways = always, Stored = onNull, NotNull = true };
            column = column with { Generated = InParentheses() };
            Try("VIRTUAL");
            return column;
        }
        if (Is("CONSTRAINT") && IsAt(2, "NOT") && IsAt(3, "NULL"))
        {
            _i++;
            var name = Name("a constraint name");
            _i += 2;
            OracleTiming(null);
            return column with { NotNull = true, NotNullName = name };
        }
        if (Try("NOT", "NULL")) { OracleTiming(null); return column with { NotNull = true }; }
        if (Try("NULL")) return column with { SaysNull = true };
        if (Try("VISIBLE")) return column with { Invisible = false };
        if (Try("INVISIBLE")) return column with { Invisible = true };
        if (Try("SORT") || Try("USAGE")) return column;
        if (Is("ENCRYPT")) throw Err.Unsupported("ENCRYPT", Current.Start);
        return null;
    }

    private SequenceOptions OracleIdentity()
    {
        if (!TrySymbol("(")) return ParseSequenceOptions(false, []);
        var o = ParseSequenceOptions(true, []);
        ExpectSymbol(")");
        return o;
    }

    // ---- Statements

    private Statement? OracleStatement()
    {
        if (OracleDefinition() is { } definition) return definition;
        if (Current.Kind == TokenKind.Word && Current.Text is "INSERT" or "UPDATE" or "DELETE" or "MERGE") return OracleChange();
        if (Try("LOCK", "TABLE"))
        {
            Separated(() => QualifiedName("a table name"));
            Expect("IN");
            while (Current.Kind == TokenKind.Word && !Is("MODE")) _i++;
            Expect("MODE");
            if (Try("WAIT")) Size(); else Try("NOWAIT");
            return new NoStatement();
        }
        if (Is("ALTER") && IsAt(1, "SESSION"))
        {
            _i += 2;
            if (Try("ENABLE") || Try("DISABLE") || Try("ADVISE") || Try("CLOSE"))
            {
                // PARALLEL DML, RESUMABLE, COMMIT IN PROCEDURE and the like
                while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++;
                return new NoStatement();
            }
            Expect("SET");
            var settings = new List<(string, string)>();
            do
            {
                var name = Current.Kind == TokenKind.Word ? _tokens[_i++].Text : throw Unexpected("a setting");
                if (name == "EVENTS") { _i++; continue; }
                ExpectSymbol("=");
                var t = _tokens[_i++];
                if (t.Kind is not (TokenKind.Word or TokenKind.Quoted or TokenKind.String or TokenKind.Number)) { _i--; throw Unexpected("a value"); }
                settings.Add((name, t.Kind == TokenKind.Number ? _sql[t.Start..t.End] : t.Text));
            } while (Current.Kind == TokenKind.Word);
            return new SetStatement("ORACLE", settings.ToArray());
        }
        if (Is("COMMIT") || Is("ROLLBACK") && !IsAt(1, "TO") && !IsAt(2, "TO"))
        {
            var commit = Is("COMMIT");
            _i++;
            Try("WORK");
            if (commit && Try("COMMENT")) _i++;
            if (commit && Try("WRITE")) while (Current is { Kind: TokenKind.Word, Text: "WAIT" or "NOWAIT" or "IMMEDIATE" or "BATCH" }) _i++;
            return new TransactionStatement(commit ? TxAction.Commit : TxAction.Rollback, null, null);
        }
        if (Is("WITH") && (IsAt(1, "FUNCTION") || IsAt(1, "PROCEDURE"))) return PsWith();
        return _ps == null ? PsStatementOf() : null;
    }
}
