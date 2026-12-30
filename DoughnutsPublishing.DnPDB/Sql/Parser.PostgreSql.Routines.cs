namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>CREATE FUNCTION, PROCEDURE and TRIGGER, DO and CALL.</summary>
internal sealed partial class Parser
{
    /// <summary>Reads a function out of the catalog.</summary>
    public static CreateRoutineStatement ParseRoutine(string sql, Dialect dialect)
    {
        var p = new Parser(sql, dialect, false);
        p.Expect("CREATE");
        p.Try("OR", "REPLACE");
        return p.PgCreateRoutine(0, false);
    }

    private CreateRoutineStatement PgCreateRoutine(int position, bool replace)
    {
        var first = _tokens.FindLastIndex(_i, t => t is { Kind: TokenKind.Word, Text: "CREATE" });
        var procedure = Try("PROCEDURE");
        if (!procedure) Expect("FUNCTION");
        var name = QualifiedName("a function name");
        ExpectSymbol("(");
        var parameters = IsSymbol(")") ? [] : Separated(PgParameter);
        ExpectSymbol(")");
        SqlType? returns = null;
        var set = false;
        if (!procedure && Try("RETURNS"))
        {
            if (Try("TABLE"))
            {
                set = true;
                ExpectSymbol("(");
                parameters.AddRange(Separated(() => new RoutineParameter(Name("a column name"), PostgresType(), ParameterMode.Table, null)));
                ExpectSymbol(")");
            }
            else
            {
                set = Try("SETOF");
                returns = PostgresType();
            }
        }
        string? language = null, body = null;
        var (strict, volatility) = (false, 'v');
        var settings = new List<(string, string?)>();
        while (Current.Kind != TokenKind.End && !IsSymbol(";"))
        {
            if (Try("LANGUAGE")) language = Current.Kind == TokenKind.String ? _tokens[_i++].Text.ToLowerInvariant() : Name("a language");
            else if (Try("IMMUTABLE")) volatility = 'i';
            else if (Try("STABLE")) volatility = 's';
            else if (Try("VOLATILE")) volatility = 'v';
            else if (Try("STRICT")) strict = true;
            else if (Try("CALLED", "ON")) { Expect("NULL"); Expect("INPUT"); strict = false; }
            else if (Try("RETURNS", "NULL")) { Expect("ON"); Expect("NULL"); Expect("INPUT"); strict = true; }
            else if (Try("LEAKPROOF") || Try("NOT", "LEAKPROOF") || Try("WINDOW")) { }
            else if (Is("SECURITY") || Is("EXTERNAL")) { Try("EXTERNAL"); Expect("SECURITY"); if (!Try("DEFINER")) Expect("INVOKER"); }
            else if (Try("PARALLEL") || Try("COST") || Try("ROWS")) _i++;
            else if (Try("SUPPORT")) QualifiedName();
            else if (Try("SET"))
            {
                if (PgSet() is SetStatement { What: "PARAMETER" } s && ((string, string?, bool))s.Value! is var (setting, value, _)) settings.Add((setting, value));
            }
            // ALTER FUNCTION puts this behind what was there
            else if (Try("RESET"))
            {
                var gone = _tokens[_i++].Text.ToLowerInvariant();
                settings.RemoveAll(x => gone == "all" || x.Item1 == gone);
            }
            else if (Try("AS"))
            {
                body = PgString("the body as a string");
                if (IsSymbol(",")) throw Err.Unsupported("A function in C", Current.Start);
            }
            else if (Try("RETURN"))
            {
                var from = _i;
                ParseExpr();
                body = "SELECT " + Slice(from);
            }
            else if (Try("BEGIN", "ATOMIC"))
            {
                var from = _i;
                while (!Is("END")) { ParseStatement(); ExpectSymbol(";"); }
                body = from == _i ? "" : Slice(from);
                _i++;
            }
            else throw Unexpected("an option of the function");
        }
        if (language == null && body == null || language == null && !_sql.AsSpan(position).Contains("RETURN", StringComparison.OrdinalIgnoreCase)) throw Err.Make("42P13", "The function has no LANGUAGE.", position);
        language ??= "sql";
        if (language is not ("sql" or "plpgsql")) throw Err.Make("42704", $"There is no language \"{language}\" here, only sql and plpgsql.", position);
        if (body == null) throw Err.Make("42P13", "The function has no body.", position);
        return new CreateRoutineStatement(name, procedure, parameters, returns, set, Slice(Math.Max(first, 0)))
        {
            Replace = replace, Language = language, Body = body, Strict = strict, Volatility = volatility, Settings = settings
        };
    }

    // [IN | OUT | INOUT | VARIADIC] [name] type [DEFAULT expression]
    private RoutineParameter PgParameter()
    {
        var mode = Try("OUT") ? ParameterMode.Out : Try("INOUT") ? ParameterMode.InOut : Try("VARIADIC") ? ParameterMode.Variadic : ParameterMode.In;
        if (mode == ParameterMode.In && Try("IN") && Try("OUT")) mode = ParameterMode.InOut;
        var name = StartsNameAndType ? NameOf(_tokens[_i++]) : null;
        var type = PostgresType();
        return new RoutineParameter(name, type, mode, Try("DEFAULT") || TrySymbol("=") || TrySymbol(":=") ? Source(ParseExpr) : null);
    }

    // Whether a name stands before the type
    private bool StartsNameAndType
    {
        get
        {
            var next = Peek();
            if (next.Kind == TokenKind.Quoted) return true;
            return next.Kind == TokenKind.Word && next.Text is not ("DEFAULT" or "PRECISION" or "VARYING" or "ARRAY")
                && !(Current.Text is "TIME" or "TIMESTAMP" && next.Text is "WITH" or "WITHOUT") && !(Is("NATIONAL") && next.Text is "CHARACTER" or "CHAR") && !(Is("INTERVAL") && next.Text is "YEAR" or "MONTH" or "DAY" or "HOUR" or "MINUTE" or "SECOND");
        }
    }

    private CreateTriggerStatement PgCreateTrigger(int position, bool replace)
    {
        var constraint = Try("CONSTRAINT");
        Expect("TRIGGER");
        var name = Name("a trigger name");
        var time = Try("BEFORE") ? TriggerTime.Before : Try("AFTER") ? TriggerTime.After : TriggerTime.InsteadOf;
        if (time == TriggerTime.InsteadOf) { Expect("INSTEAD"); Expect("OF"); }
        var events = TriggerEvent.None;
        var columns = new List<string>();
        do
        {
            var one = Try("INSERT") ? TriggerEvent.Insert : Try("DELETE") ? TriggerEvent.Delete : Try("TRUNCATE") ? TriggerEvent.Truncate : TriggerEvent.Update;
            if (one == TriggerEvent.Update) { Expect("UPDATE"); if (Try("OF")) columns.AddRange(Separated(() => Name("a column name"))); }
            events |= one;
        } while (Try("OR"));
        Expect("ON");
        var table = QualifiedName("a table name");
        if (Try("FROM")) QualifiedName("a table name");
        var timing = new KeySpec(false, [], true);
        PgTiming(timing);
        string? old = null, fresh = null;
        if (Try("REFERENCING"))
            while (Is("OLD") || Is("NEW"))
            {
                var isOld = Try("OLD");
                if (!isOld) _i++;
                if (!Try("TABLE")) throw Err.Unsupported("REFERENCING ... ROW", Current.Start);
                Try("AS");
                if (isOld) old = Name(); else fresh = Name();
            }
        var row = false;
        if (Try("FOR")) { Try("EACH"); row = Try("ROW"); if (!row) Expect("STATEMENT"); }
        SourceExpr? when = null;
        if (Try("WHEN")) { ExpectSymbol("("); when = Source(ParseExpr); ExpectSymbol(")"); }
        Expect("EXECUTE");
        if (!Try("FUNCTION")) Expect("PROCEDURE");
        var function = QualifiedName("a function name");
        ExpectSymbol("(");
        // Whatever stands here reaches the function as text
        var arguments = IsSymbol(")") ? [] : Separated(() => Current.Kind is TokenKind.End or TokenKind.Symbol ? throw Unexpected("an argument") : _tokens[_i++] is var t && t.Kind == TokenKind.Word ? NameOf(t) : t.Text);
        ExpectSymbol(")");
        if (constraint && (time != TriggerTime.After || !row)) throw Err.Syntax("A CONSTRAINT TRIGGER comes AFTER, FOR EACH ROW.", position);
        return new CreateTriggerStatement(table, new TriggerDef(name, time, events, row, function.Schema ?? "", function.Name)
        {
            Arguments = [.. arguments], Columns = [.. columns], When = when?.Sql, OldTable = old, NewTable = fresh, Constraint = constraint, Deferrable = timing.Deferrable, Deferred = timing.Deferred
        }, replace);
    }

    // DO [LANGUAGE plpgsql] $$ ... $$
    private DoStatement PgDo(int position)
    {
        string? body = null;
        while (body == null || Is("LANGUAGE"))
        {
            if (Try("LANGUAGE")) { if ((Current.Kind == TokenKind.String ? _tokens[_i++].Text : Name("a language")) is not "plpgsql") throw Err.Make("0A000", "DO only takes plpgsql.", position); }
            else body = PgString("the statements as a string");
        }
        var routine = new CreateRoutineStatement(new ObjectName(null, "DO"), true, [], null, false, "") { Language = "plpgsql", Body = body };
        if (ParseBody(routine, _dialect).Writes) _writes = true;
        return new DoStatement(routine);
    }

    private CallRoutineStatement PgCall()
    {
        var position = Current.Start;
        if (PgNameOrCall() is not FunctionExpr call) throw Err.Syntax("CALL takes the name of a procedure and its arguments in parentheses.", position);
        return new CallRoutineStatement(call with { Called = call.Called ?? new ObjectName(null, call.Name.ToLowerInvariant()) });
    }
}
