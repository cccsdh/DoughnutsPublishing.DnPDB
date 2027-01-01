using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What DuckDB adds to types, expressions and statements. Most operators are read as those of PostgreSQL are.</summary>
internal sealed partial class Parser
{
    private static HashSet<string> DuckReserved => DuckReserved_.All;
    private static class DuckReserved_
    {
        public static readonly HashSet<string> All = new(
            ("ALL ANALYSE ANALYZE AND ANTI ANY ARRAY AS ASC ASOF ASYMMETRIC AUTHORIZATION BINARY BOTH CASE CAST CHECK COLLATE COLLATION COLUMN CONCURRENTLY CONSTRAINT CREATE CROSS DEFAULT DEFERRABLE DESC DESCRIBE DISTINCT " +
             "DO ELSE END EXCEPT FALSE FETCH FOR FOREIGN FREEZE FROM FULL GENERATED GLOB GROUP HAVING ILIKE IN INITIALLY INNER INTERSECT INTO IS ISNULL JOIN LAMBDA LATERAL LEADING LEFT LIKE LIMIT NATURAL NOT NOTNULL " +
             "NULL OFFSET ON ONLY OR ORDER OUTER OVERLAPS PIVOT PIVOT_LONGER PIVOT_WIDER PLACING POSITIONAL PRIMARY QUALIFY REFERENCES RETURNING RIGHT SELECT SEMI SHOW SIMILAR SOME SUMMARIZE SYMMETRIC TABLE " +
             "TABLESAMPLE THEN TO TRAILING TRUE TRY_CAST UNION UNIQUE UNPIVOT USING VARIADIC VERBOSE WHEN WHERE WINDOW WITH").Split(' '));
    }

    // These can be the name of a function
    private static HashSet<string> DuckCallable => DuckCallable_.All;
    private static class DuckCallable_
    {
        public static readonly HashSet<string> All = ["LEFT", "RIGHT", "GLOB", "ANTI", "SEMI", "ASOF", "POSITIONAL", "GENERATED", "COLLATION", "BINARY", "OVERLAPS", "ANY", "SOME"];
    }

    public static bool IsDuckReserved(string word) => DuckReserved.Contains(word.ToUpperInvariant());

    // ---- Types

    /// <summary>-5 is one literal. It keeps the type of the number without its sign, except for the smallest BIGINT.</summary>
    private static LiteralExpr DuckNegated(LiteralExpr n, int position)
    {
        var was = n.Text ?? "";
        var text = was.StartsWith('-') ? was[1..] : "-" + was;
        if (n.Value is { Kind: Kind.Decimal, AsDecimal: 9223372036854775808m } && n.Type.Variant == Variant.Hugeint) return new LiteralExpr(SqlValue.Int(long.MinValue), SqlType.BigInt) { Text = text, Pos = position };
        var v = n.Value.Kind switch { Kind.Integer => SqlValue.Int(-n.Value.Bits), Kind.Double => SqlValue.Dbl(-n.Value.AsDouble), Kind.Null => n.Value, _ => SqlValue.Dec(-n.Value.AsDecimal) };
        return n with { Value = v, Text = text, Pos = position };
    }

    private SqlType DuckType()
    {
        var position = Current.Start;
        if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted)) throw Unexpected("a type");
        SqlType type;
        if (IsSymbolAt(1, ".") && Peek(2).Kind is TokenKind.Word or TokenKind.Quoted)
        {
            var schema = NameOf(Current);
            _i += 3;
            var wanted = new ObjectName(schema, NameOf(Previous));
            if (TrySymbol(".")) wanted = new ObjectName(wanted.Name, Name("a type")) { Database = schema };
            type = SqlType.Null with { Wanted = new WantedType(wanted, null, position) };
        }
        else
        {
            var t = _tokens[_i++];
            type = DuckType(t.Text.ToUpperInvariant(), position) ?? SqlType.Null with { Wanted = new WantedType(new ObjectName(null, NameOf(t)), null, position) };
        }
        while (true)
        {
            if (TrySymbol("["))
            {
                if (!IsSymbol("]") && !(Current.Kind == TokenKind.Number && IsSymbolAt(1, "]")))
                    throw Err.Syntax("Parser Error: Subscript/slice cannot be applied directly after a cast operator (e.g. x::TYPE[1:3] is not allowed). Wrap the cast in parentheses: (x::TYPE)[1:3]", position);
                var size = IsSymbol("]") ? -1 : Size();
                ExpectSymbol("]");
                type = SqlType.ArrayOf(type) with { Length = size };
            }
            else if (Try("ARRAY")) { var size = -1; if (TrySymbol("[")) { size = Size(); ExpectSymbol("]"); } type = SqlType.ArrayOf(type) with { Length = size }; }
            else return type;
        }
    }

    private SqlType? DuckType(string name, int position)
    {
        switch (name)
        {
            case "BOOLEAN" or "BOOL" or "LOGICAL": return SqlType.Boolean;
            case "TINYINT" or "INT1": return SqlType.TinyInt;
            case "SMALLINT" or "INT2" or "INT16" or "SHORT": return SqlType.SmallInt;
            case "INTEGER" or "INT" or "INT4" or "INT32" or "SIGNED" or "INTEGRAL": return SqlType.Integer;
            case "BIGINT" or "INT8" or "INT64" or "LONG" or "OID": return SqlType.BigInt;
            case "HUGEINT" or "INT128": return DuckDbText.Hugeint;
            case "UHUGEINT" or "UINT128": return DuckDbText.Uhugeint;
            case "UTINYINT" or "UINT8": return DuckDbText.Utinyint;
            case "USMALLINT" or "UINT16": return DuckDbText.Usmallint;
            case "UINTEGER" or "UINT32": return DuckDbText.Uinteger;
            case "UBIGINT" or "UINT64": return DuckDbText.Ubigint;
            case "REAL" or "FLOAT4" or "FLOAT":
                if (TrySymbol("(")) { var bits = Size(); ExpectSymbol(")"); if (bits > 24) return SqlType.Double; }
                return SqlType.Real;
            case "DOUBLE" or "FLOAT8": Try("PRECISION"); return SqlType.Double;
            case "DECIMAL" or "NUMERIC" or "DEC":
            {
                if (!TrySymbol("(")) return DuckDbText.Decimal(18, 3);
                int width = Size(), scale = 0;
                if (TrySymbol(",")) scale = Size();
                ExpectSymbol(")");
                if (width is < 1 or > 38) throw Err.Make("42611", "Binder Error: DECIMAL type width must be between 1 and 38", position);
                if (scale > width) throw Err.Make("42611", "Binder Error: DECIMAL type scale cannot be greater than width", position);
                return DuckDbText.Decimal(width, scale);
            }
            case "VARCHAR" or "TEXT" or "STRING" or "CHAR" or "CHARACTER" or "BPCHAR" or "NVARCHAR" or "NCHAR" or "NATIONAL" or "CLOB":
                if (name == "NATIONAL" && !Try("CHARACTER")) Expect("CHAR");
                if (!Try("VARYING") && Try("LARGE")) Expect("OBJECT");
                // The length is read, and means nothing
                Skip();
                if (Try("COLLATE")) _collation = DuckCollationName();
                return SqlType.VarChar;
            case "BLOB" or "BYTEA" or "VARBINARY" or "BINARY":
                if (!Try("VARYING") && Try("LARGE")) Expect("OBJECT");
                Skip();
                return SqlType.Blob;
            case "BIT" or "BITSTRING": Skip(); return DuckDbText.Bit;
            case "DATE": return SqlType.Date;
            case "TIME" or "TIMETZ":
                Skip();
                if (name == "TIMETZ" | Zoned()) throw Err.Unsupported("TIME WITH TIME ZONE", position);
                return DuckDbText.Time;
            case "TIMESTAMP" or "DATETIME" or "TIMESTAMPTZ":
            {
                var digits = 6;
                if (TrySymbol("(")) { digits = Size(); ExpectSymbol(")"); }
                if (name == "TIMESTAMPTZ" | Zoned()) return DuckDbText.TimestampTz;
                return DuckDbText.TimestampOf(digits switch { 0 => 0, <= 3 => 3, <= 6 => 6, _ => 7 });
            }
            case "TIMESTAMP_S": return DuckDbText.TimestampOf(0);
            case "TIMESTAMP_MS": return DuckDbText.TimestampOf(3);
            case "TIMESTAMP_US": return DuckDbText.TimestampOf(6);
            case "TIMESTAMP_NS": return DuckDbText.TimestampOf(7);
            case "INTERVAL":
                // What ISO SQL writes behind it, and so EF Core
                if (IsIntervalField()) IntervalQualifier();
                return SqlType.Interval;
            case "UUID" or "GUID": return SqlType.Uuid;
            case "JSON": return SqlType.Json;
            case "DECFLOAT": return SqlType.Double;
            case "VARIANT": return DuckDbText.Dynamic;
            case "NULL": return SqlType.Null;
            case "MAP" when TrySymbol("("):
            {
                var key = ParseType();
                ExpectSymbol(",");
                var value = ParseType();
                ExpectSymbol(")");
                return DuckDbText.MapOf(key, value);
            }
            case "TUPLE" when TrySymbol("("):
            {
                var types = Separated(ParseType);
                ExpectSymbol(")");
                return DuckDbText.TupleOf(types);
            }
            case "STRUCT" or "ROW" when TrySymbol("("):
            {
                var named = !(IsSymbolAt(1, ",") || IsSymbolAt(1, ")") || IsSymbolAt(1, "(") || IsSymbolAt(1, "["));
                var fields = Separated(() => new Col(named ? Name("the name of a field") : "", ParseType()));
                ExpectSymbol(")");
                return named ? DuckDbText.StructOf(Once(fields, "struct")) : DuckDbText.TupleOf(fields.Select(f => f.Type));
            }
            case "UNION" when TrySymbol("("):
            {
                var members = Separated(() => new Col(Name("the name of a member"), ParseType()));
                ExpectSymbol(")");
                return DuckDbText.UnionOf(Once(members, "union"));
            }
            case "ENUM" when IsSymbol("(") && Peek().Kind == TokenKind.String:
            {
                _i++;
                var labels = Separated(() => Current.Kind == TokenKind.String ? _tokens[_i++].Text : throw DuckUnexpected());
                ExpectSymbol(")");
                return DuckDbText.EnumOf(labels);
            }
            case "GEOMETRY" or "BIGNUM" or "VARINT": throw Err.Unsupported("The type " + name, position);
            default: return null;
        }

        List<Col> Once(List<Col> fields, string what) => fields.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice
            ? throw Err.Make("42701", $"Parser Error: Duplicate {what} entry name \"{twice.Key}\"", position) : fields;

        void Skip() { if (TrySymbol("(")) { Size(); ExpectSymbol(")"); } }

        bool Zoned()
        {
            if (!(Is("WITH") || Is("WITHOUT")) || !IsAt(1, "TIME")) return false;
            var with = Is("WITH");
            _i += 2;
            Expect("ZONE");
            return with;
        }
    }

    // ---- Expressions

    private Expr? DuckPrimary()
    {
        var t = Current;
        switch (t.Kind)
        {
            case TokenKind.Number:
                _i++;
                return new LiteralExpr(t.Value, DuckDbText.OfLiteral(t.Text, t.Value)) { Pos = t.Start, Text = _sql[t.Start..t.End] };
            case TokenKind.Binary when t.Text.StartsWith('B') && t.Value.IsNull:
                _i++;
                return new LiteralExpr(DuckDbText.Read(t.Text[1..], DuckDbText.Bit, null), DuckDbText.Bit) { Pos = t.Start, Text = $"B'{t.Text[1..]}'" };
            case TokenKind.Binary:
                _i++;
                return new LiteralExpr(t.Value, SqlType.Blob) { Pos = t.Start, Text = $"X'{t.Text}'" };
            case TokenKind.Symbol when t.Text == "[":
                _i++;
                return DuckList(t.Start);
            case TokenKind.Symbol when t.Text == "*" && IsAt(1, "COLUMNS") && IsSymbolAt(2, "("):
                _i++;
                return DuckColumns(true);
            case TokenKind.Symbol when t.Text == "{":
            {
                _i++;
                var (names, values) = (new List<string?>(), new List<Expr>());
                while (!IsSymbol("}"))
                {
                    if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted or TokenKind.String)) throw DuckUnexpected();
                    var key = _tokens[_i++];
                    names.Add(key.Kind == TokenKind.String ? key.Text : NameOf(key));
                    ExpectSymbol(":");
                    values.Add(ParseExpr());
                    if (!TrySymbol(",")) break;
                }
                ExpectSymbol("}");
                return new FunctionExpr("STRUCT_PACK", values) { Pos = t.Start, Names = names, Called = new ObjectName(null, "struct_pack") };
            }
            case TokenKind.Word: break;
            default: return null;
        }
        switch (t.Text)
        {
            case "ARRAY" when IsSymbolAt(1, "["):
                _i += 2;
                return new ArrayExpr(DuckItems()) { Pos = t.Start, Spelled = true };
            case "MAP" when IsSymbolAt(1, "{"):
            {
                _i += 2;
                var (keys, values) = (new List<Expr>(), new List<Expr>());
                while (!IsSymbol("}"))
                {
                    keys.Add(ParseExpr());
                    ExpectSymbol(":");
                    values.Add(ParseExpr());
                    if (!TrySymbol(",")) break;
                }
                ExpectSymbol("}");
                return new FunctionExpr("MAP", [new ArrayExpr(keys) { Pos = t.Start }, new ArrayExpr(values) { Pos = t.Start }]) { Pos = t.Start, Called = new ObjectName(null, "map") };
            }
            case "TRY_CAST" when IsSymbolAt(1, "("):
            {
                _i += 2;
                var e = ParseExpr();
                Expect("AS");
                var type = ParseType();
                ExpectSymbol(")");
                return new ConvertExpr(e, type, null, true) { Pos = t.Start };
            }
            case "COLUMNS" when IsSymbolAt(1, "("): return DuckColumns(false);
            case "LAMBDA":
            {
                _i++;
                var names = Separated(() => Name("the name of a parameter"));
                ExpectSymbol(":");
                // Its own parameters come before those of a macro
                var given = _given;
                if (given != null && names.Exists(given.ContainsKey))
                {
                    _given = new(given, given.Comparer);
                    foreach (var n in names) _given.Remove(n);
                }
                var body = ParseExpr();
                _given = given;
                return new LambdaExpr(names, body) { Pos = t.Start };
            }
            case "INTERVAL" when Peek().Kind is TokenKind.Number or TokenKind.Parameter || IsSymbolAt(1, "("):
            {
                // INTERVAL 1 DAY, INTERVAL (n + 1) DAY
                _i++;
                var n = PgPrimary();
                if (DuckUnit() is not { } unit) throw Unexpected("a unit such as DAY");
                return Unit(n, unit);
            }
            case "INTERVAL" when Peek().Kind == TokenKind.String:
            {
                _i += 2;
                var text = Previous;
                if (IsIntervalField() && (IsSymbolAt(1, "(") || IsAt(1, "TO")))
                {
                    // The fields of ISO SQL, which DuckDB does not know and EF Core writes
                    var iso = text.Text.StartsWith('-');
                    Expr whole = new CastExpr(new LiteralExpr(SqlValue.Str(iso ? text.Text[1..] : text.Text), SqlType.Unknown) { Pos = text.Start }, PostgresInterval()) { Pos = t.Start };
                    return iso ? new NegateExpr(whole) { Pos = t.Start } : whole;
                }
                Expr literal = new LiteralExpr(SqlValue.Str(text.Text), SqlType.Unknown) { Pos = text.Start };
                return DuckUnit() is { } unit ? Unit(literal, unit) : new CastExpr(literal, SqlType.Interval) { Pos = t.Start };
            }
        }
        if (IsReserved(t.Text) && DuckCallable.Contains(t.Text) && IsSymbolAt(1, "(")) return PgNameOrCall();
        return null;

        Expr Unit(Expr n, string unit) => new FunctionExpr("TO_" + unit, [n]) { Pos = t.Start, Unit = true };
    }

    private string? DuckUnit()
    {
        if (Current.Kind != TokenKind.Word) return null;
        var unit = Current.Text switch
        {
            "YEAR" or "YEARS" => "YEARS", "MONTH" or "MONTHS" => "MONTHS", "DAY" or "DAYS" => "DAYS", "HOUR" or "HOURS" => "HOURS", "MINUTE" or "MINUTES" => "MINUTES", "SECOND" or "SECONDS" => "SECONDS",
            "MILLISECOND" or "MILLISECONDS" => "MILLISECONDS", "MICROSECOND" or "MICROSECONDS" => "MICROSECONDS", "WEEK" or "WEEKS" => "WEEKS", "QUARTER" or "QUARTERS" => "QUARTERS", "DECADE" or "DECADES" => "DECADES",
            "CENTURY" or "CENTURIES" => "CENTURIES", "MILLENNIUM" or "MILLENNIA" => "MILLENNIA", _ => null
        };
        if (unit != null) _i++;
        return unit;
    }

    // value.name, and value.function(...)
    private Expr DuckMember(Expr e, int position)
    {
        var name = NameOf(_tokens[_i++]);
        if (!IsSymbol("(")) return e is ColumnExpr { Parts: [var table] } ? new ColumnExpr([table, name]) { Pos = position } : new FieldExpr(e, name) { Pos = position };
        var called = new ObjectName(null, name);
        if (IsSymbolAt(1, ")")) { _i += 2; return new FunctionExpr(name.ToUpperInvariant(), [e]) { Pos = position, Called = called }; }
        return PgCall(called, position) is FunctionExpr f ? f with { Args = [e, .. f.Args], Names = f.Names == null ? null : [null, .. f.Names] } : throw DuckUnexpected();
    }

    // [1, 2], or [x + 1 FOR x IN list IF x > 2]
    private Expr DuckList(int position)
    {
        var start = _i;
        if (IsSymbol("]")) return new ArrayExpr(DuckItems()) { Pos = position };
        var first = ParseExpr();
        if (!Try("FOR")) { _i = start; return new ArrayExpr(DuckItems()) { Pos = position }; }
        var names = Separated(() => Name("the name of a parameter"));
        Expect("IN");
        var list = ParseExpr();
        var condition = Try("IF") ? ParseExpr() : null;
        ExpectSymbol("]");
        if (condition == null) return Call("list_apply", list, Each(names, first));
        var both = new FunctionExpr("STRUCT_PACK", [condition, first]) { Pos = position, Names = ["filter", "result"], Called = new ObjectName(null, "struct_pack") };
        return Call("list_apply", Call("list_filter", Call("list_apply", list, Each(names, both)), Part("filter")), Part("result"));

        FunctionExpr Call(string name, params Expr[] args) => new(name.ToUpperInvariant(), [.. args]) { Pos = position, Called = new ObjectName(null, name) };
        LambdaExpr Each(List<string> of, Expr body) => new(of, body) { Pos = position };
        LambdaExpr Part(string name) => Each(["elem"], Call("struct_extract", new ColumnExpr(["elem"]) { Pos = position }, new LiteralExpr(SqlValue.Str(name), SqlType.Unknown) { Pos = position }));
    }

    private List<Expr> DuckItems()
    {
        var items = new List<Expr>();
        while (!IsSymbol("]"))
        {
            items.Add(ParseExpr());
            if (!TrySymbol(",")) break;
        }
        ExpectSymbol("]");
        return items;
    }

    // LIKE and its kind are operators, whose names show up as names of columns
    private Expr DuckLike(Expr left, string how, bool not, Expr pattern, Expr? escape, int position) => escape != null
        ? new FunctionExpr((not ? "NOT_" : "") + (how == "ILIKE" ? "ILIKE_ESCAPE" : "LIKE_ESCAPE"), [left, pattern, escape]) { Pos = position }
        : how == "SIMILAR" ? not ? new NotExpr(new FunctionExpr("REGEXP_FULL_MATCH", [left, pattern]) { Pos = position }) { Pos = position } : new FunctionExpr("REGEXP_FULL_MATCH", [left, pattern]) { Pos = position }
        : how == "GLOB" ? not ? new NotExpr(new FunctionExpr("~~~", [left, pattern]) { Pos = position }) { Pos = position } : new FunctionExpr("~~~", [left, pattern]) { Pos = position }
        : new FunctionExpr((not ? "!" : "") + (how == "ILIKE" ? "~~*" : "~~"), [left, pattern]) { Pos = position };

    // The words of EXTRACT are written in capitals, and any other name as it came
    private string DuckField(Token t) => t.Kind != TokenKind.Word ? t.Text : t.Text switch
    {
        "YEAR" or "YEARS" => "YEAR", "MONTH" or "MONTHS" => "MONTH", "DAY" or "DAYS" => "DAY", "HOUR" or "HOURS" => "HOUR", "MINUTE" or "MINUTES" => "MINUTE", "SECOND" or "SECONDS" => "SECOND",
        "MILLISECOND" or "MILLISECONDS" => "MILLISECOND", "MICROSECOND" or "MICROSECONDS" => "MICROSECOND", "WEEK" or "WEEKS" => "WEEK", "QUARTER" or "QUARTERS" => "QUARTER", "DECADE" or "DECADES" => "DECADE",
        "CENTURY" or "CENTURIES" => "CENTURY", "MILLENNIUM" or "MILLENNIA" => "MILLENNIUM", _ => _sql[t.Start..t.End]
    };

    // ---- Statements

    private Statement? DuckStatement()
    {
        if (Current.Kind != TokenKind.Word) return null;
        var t = Current;
        if (StartsChange || Is("TRUNCATE")) return DuckChange(null);
        if (Is("WITH"))
        {
            var q = ParseQueryExpression();
            return q.Body is ValuesBody { Rows.Count: 0 } ? StartsChange ? DuckChange(q.With) : throw DuckUnexpected() : OfQuery(q);
        }
        if (DuckDefinition() is { } definition) return definition;
        switch (t.Text)
        {
            case "BEGIN" or "START":
            {
                _i++;
                if (t.Text == "START") Expect("TRANSACTION");
                else if (!Try("TRANSACTION")) Try("WORK");
                var (_, readOnly) = PgModes();
                return new SetStatement("BEGIN", readOnly);
            }
            case "COMMIT" or "END" or "ROLLBACK" or "ABORT":
                _i++;
                if (!Try("WORK")) Try("TRANSACTION");
                // EF Core makes savepoints, which DuckDB does not have
                if (t.Text == "ROLLBACK" && Try("TO")) { Try("SAVEPOINT"); return new TransactionStatement(TxAction.RollbackTo, Name(), null); }
                return new TransactionStatement(t.Text is "COMMIT" or "END" ? TxAction.Commit : TxAction.Rollback, null, null);
            case "SET":
            {
                _i++;
                if (Try("VARIABLE"))
                {
                    var variable = Name("a variable");
                    if (!TrySymbol("=")) Expect("TO");
                    return new VariableDuckStatement(variable, ParseExpr());
                }
                if (Is("LOCAL") && !IsSymbolAt(1, "=")) throw Err.Make("0A000", "Not implemented Error: SET LOCAL is not implemented.", Current.Start);
                var local = Try("SESSION");
                if (!local) Try("GLOBAL");
                if (Try("SCHEMA")) { TrySymbol("="); return new SetStatement("SETTING", ("schema", (SqlValue?)DuckSetting())); }
                var name = Setting();
                if (local && name is "threads" or "worker_threads" or "memory_limit" or "max_memory" or "access_mode" && local) throw Err.Make("42704", $"Catalog Error: option \"{name}\" cannot be set locally", t.Start);
                if (name != "timezone" || IsSymbol("=") || Is("TO")) { if (!TrySymbol("=")) Expect("TO"); }
                return new SetStatement("SETTING", (name, Try("DEFAULT") ? null : (SqlValue?)DuckSetting()));
            }
            case "RESET":
                _i++;
                if (Try("VARIABLE")) return new VariableDuckStatement(Name("a variable"), null);
                if (!Try("SESSION")) Try("GLOBAL");
                return new SetStatement("SETTING", (Setting(), (SqlValue?)null));
            case "PRAGMA":
            {
                _i++;
                var position = Current.Start;
                var name = Name("the name of a pragma");
                if (TrySymbol("=")) return new SetStatement("SETTING", (name.ToLowerInvariant(), (SqlValue?)DuckSetting()));
                return DuckPragma(name, position);
            }
            case "CHECKPOINT" or "FORCE":
                while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++;
                return new QueryStatement(ParseQuery("SELECT true AS \"Success\" WHERE false", _dialect));
            case "EXPLAIN":
                _i++;
                Try("ANALYZE");
                return new ExplainStatement(ParseStatement());
            case "VACUUM" or "ANALYZE" or "INSTALL" or "LOAD":
                // Nothing of it changes a result here
                while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++;
                return new NoStatement();
        }
        return DuckStep();
    }

    private SqlValue DuckSetting()
    {
        var minus = TrySymbol("-");
        if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted or TokenKind.String or TokenKind.Number)) throw Unexpected("a value");
        var v = _tokens[_i++];
        return v.Kind == TokenKind.Number ? SqlValue.Str((minus ? "-" : "") + v.Text) : SqlValue.Str(v.Kind == TokenKind.Word ? _sql[v.Start..v.End] : v.Text);
    }

    private Statement DuckPragma(string name, int position)
    {
        var call = name.ToUpperInvariant();
        switch (call)
        {
            case "VERSION":
                return new QueryStatement(new Query(new SelectBody { Items = [Item("v2.0.1", "library_version"), Item("DnPDB", "source_id"), Item("Cyanoptera", "codename")] }));
            case "ENABLE_CHECKPOINT_ON_SHUTDOWN" or "DISABLE_CHECKPOINT_ON_SHUTDOWN" or "ENABLE_PROGRESS_BAR" or "DISABLE_PROGRESS_BAR" or "ENABLE_PROFILING" or "DISABLE_PROFILING" or "ENABLE_VERIFICATION" or "DISABLE_VERIFICATION" or "ENABLE_OBJECT_CACHE" or "FORCE_CHECKPOINT"
                or "ENABLE_OPTIMIZER" or "DISABLE_OPTIMIZER" or "ENABLE_PRINT_PROGRESS_BAR" or "DISABLE_PRINT_PROGRESS_BAR":
                return new NoStatement();
        }
        if (DuckDbCatalog.Pragma(call.ToLowerInvariant()) != null)
        {
            var given = new List<Expr>();
            if (TrySymbol("(")) { if (!IsSymbol(")")) given = Separated(ParseExpr); ExpectSymbol(")"); }
            var f = new FunctionExpr("PRAGMA_" + call, given) { Pos = position, Called = new ObjectName(null, "pragma_" + call.ToLowerInvariant()) };
            return OfQuery(new Query(new SelectBody { Items = [new SelectItem(null, null, true, null, position)], From = [new FunctionTable(f.Called.Name, [], null, null, null) { Call = f, Pos = position }] }));
        }
        throw Err.Make("42704", $"Catalog Error: Pragma Function with name {name.ToLowerInvariant()} does not exist!", position);

        SelectItem Item(string value, string alias) => new(new LiteralExpr(SqlValue.Str(value), SqlType.VarChar) { Pos = position }, alias, false, null, position);
    }

    // syntax error at or near "x"
    private DnpDbException DuckUnexpected()
    {
        var t = Current.Kind == TokenKind.End && _i > 0 ? Previous : Current;
        return Err.Make("42601", $"Parser Error: syntax error at or near \"{_sql[t.Start..t.End]}\"", t.Start);
    }
}
