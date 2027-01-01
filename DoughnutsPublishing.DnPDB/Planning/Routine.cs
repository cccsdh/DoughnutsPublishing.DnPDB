namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>A function or procedure with its types as one version of the catalog knows them.</summary>
internal sealed class Routine
{
    // What a call has to fill in: any type, or an array of it. The compatible ones may differ, if one type holds all.
    private static readonly SqlType Any = new(SqlTypeCode.Null) { Domain = "anyelement" }, AnyArray = new(SqlTypeCode.Null) { Domain = "anyarray" },
        Compatible = new(SqlTypeCode.Null) { Domain = "anycompatible" }, CompatibleArray = new(SqlTypeCode.Null) { Domain = "anycompatiblearray" };
    private static readonly SqlType Record = new(SqlTypeCode.Array) { Variant = Variant.Row };

    public RoutineDef? Def { get; }
    public Catalog Catalog { get; }
    private readonly Catalog? _temporary;
    public CreateRoutineStatement Head { get; }
    private readonly RoutineBody? _body;
    public RoutineBody Body => _body ?? Def!.Body;
    /// <summary>What comes in, and what goes out, in their order.</summary>
    public RoutineParameter[] Inputs { get; }
    public RoutineParameter[] Outputs { get; }
    /// <summary>What a call names: for a procedure, OUT parameters as well.</summary>
    public RoutineParameter[] Called { get; }
    private readonly SqlType[] _called, _outputs;
    public SqlType[] InputTypes { get; }
    private readonly SqlType _result;
    /// <summary>The name of the only column that goes out.</summary>
    public string? ColumnName { get; }
    /// <summary>Whether it gives rows whose columns only the call says.</summary>
    public bool IsRecord { get; }
    public bool IsVoid { get; }
    public string Name => Head.Name.Name;

    public Routine(RoutineDef def, Root root) : this(def, def.Head, null, root, def.Path) { }
    /// <summary>The statements of DO.</summary>
    public Routine(CreateRoutineStatement head, Root root, string path) : this(null, head, Parser.ParseBody(head, Dialect.PostgreSql), root, path) { }

    private Routine(RoutineDef? def, CreateRoutineStatement head, RoutineBody? body, Root root, string path)
    {
        (Def, Head, _body, Catalog, _temporary) = (def, head, body, root.Catalog, root.Temporary?.Catalog);
        var b = new Binder(root, path, [], false);
        Inputs = [.. head.Parameters.Where(p => p.IsInput)];
        Outputs = [.. head.Parameters.Where(p => !p.IsInput || p.Mode == ParameterMode.InOut)];
        Called = head.IsProcedure ? [.. head.Parameters] : Inputs;
        _called = Array.ConvertAll(Called, p => Plain(Known(b, p.Type)));
        _outputs = Array.ConvertAll(Outputs, p => Plain(Known(b, p.Type)));
        InputTypes = head.IsProcedure ? Array.ConvertAll(Inputs, p => Plain(Known(b, p.Type))) : _called;
        var given = head.Returns == null || head.IsVoid || head.IsTrigger ? null : Plain(Known(b, head.Returns));
        if (Outputs.Length == 1) ColumnName = Outputs[0].Name;
        if (Outputs.Length > 0 && (given == null || given.Variant == Variant.Row && given.Fields == null))
            _result = Outputs.Length == 1 && !head.IsProcedure ? _outputs[0] : Record with { Fields = [.. Outputs.Select((p, i) => new Col(p.Name ?? $"column{i + 1}", _outputs[i]))] };
        else
        {
            _result = given ?? SqlType.Null;
            IsRecord = given is { Variant: Variant.Row, Fields: null };
            IsVoid = given == null && !head.IsTrigger;
        }
        _names = b;
    }

    private readonly Binder _names;
    private Tuple<string, SqlType[]>? _variables;

    // What the head names was looked for when it was created, and what the body names, when it runs
    private SqlType[] VariablesFor(string path)
    {
        if (_variables is { } known && known.Item1 == path) return known.Item2;
        var b = new Binder(_names.Root, path, [], false);
        // The parameters come first
        SqlType[] types = [.. Body.Variables.Select((v, i) => i < Head.Parameters.Count ? Plain(Known(_names, v.Type)) : Known(b, v.Type))];
        _variables = new(path, types);
        return types;
    }

    private static SqlType Known(Binder b, SqlType t)
    {
        if ((t.Element ?? t).Wanted is { Column: null, Name: { Schema: null or "pg_catalog", Name: var name } })
        {
            var special = name switch
            {
                "anyelement" or "anynonarray" or "anyenum" => Any, "anyarray" => AnyArray, "anycompatible" or "anycompatiblenonarray" => Compatible, "anycompatiblearray" => CompatibleArray,
                "refcursor" => SqlType.Clob, "record" => Record, _ => null
            };
            if (special != null) return t.Element == null ? special : SqlType.ArrayOf(special);
        }
        return b.Known(t);
    }

    // Parameters have no lengths
    private static SqlType Plain(SqlType t) => t.IsDecimal && t.Variant == Variant.None ? SqlType.Numeric with { Domain = t.Domain } : t.IsString && t.Code != SqlTypeCode.Char ? t with { Length = -1 } : t;

    private static bool IsOpen(SqlType t) => t.IsNull && t.Domain != null;
    private static SqlType Filled(SqlType t, SqlType element) => !IsOpen(t) ? t : t == AnyArray || t == CompatibleArray ? SqlType.ArrayOf(element) : element;

    /// <summary>Whether it still belongs to a version of the database.</summary>
    public bool IsOf(Root root) => ReferenceEquals(Catalog, root.Catalog) && ReferenceEquals(_temporary, root.Temporary?.Catalog);

    /// <summary>The same function as it is now.</summary>
    public Routine Now(Root root)
    {
        if (Def == null || IsOf(root)) return this;
        foreach (var d in root.Catalog.Routines(Def.Schema, Def.Name))
            if (ReferenceEquals(d, Def) || d.In(root).Takes(InputTypes)) return d.In(root);
        throw Err.Make("42883", $"The function {Name} is gone.");
    }

    /// <summary>Whether these are the types of what comes in.</summary>
    public bool Takes(IReadOnlyList<SqlType> types) => types.Count == InputTypes.Length && types.Select((t, i) => Same(t, InputTypes[i])).All(x => x);
    private static bool Same(SqlType a, SqlType b) => IsOpen(a) || IsOpen(b) ? a == b : a.Variant == Variant.Row && b.Variant == Variant.Row ? SameRow(a, b) : a.IsString && b.IsString ? a.Code == b.Code : PostgreSqlFunctions.Same(a, b) && a.Enum == b.Enum;
    /// <summary>With the pseudo-types of functions, which only they know.</summary>
    public static SqlType Resolved(Binder b, SqlType t) => Plain(Known(b, t));

    public static bool SameRow(SqlType a, SqlType b) => a.Fields == null || b.Fields == null || a.Fields.Length == b.Fields.Length && a.Fields.Zip(b.Fields).All(p => p.First.Name == p.Second.Name && p.First.Type.Kind == p.Second.Type.Kind);

    public SqlType Result(SqlType element) => _result.Fields is { } f && Array.Exists(f, c => IsOpen(c.Type)) ? _result with { Fields = Array.ConvertAll(f, c => c with { Type = Filled(c.Type, element) }) } : Filled(_result, element);
    public SqlType[] Outgoing(SqlType element) => Array.ConvertAll(_outputs, t => Filled(t, element));
    public SqlType[] Variables(SqlType element, string path) => Array.ConvertAll(VariablesFor(path), t => Filled(t, element));

    /// <summary>The type of one of its parameters, whichever way it goes.</summary>
    public SqlType TypeOf(RoutineParameter p) => Array.IndexOf(Outputs, p) is >= 0 and var i ? _outputs[i] : InputTypes[Array.IndexOf(Inputs, p)];

    private bool? _writes;
    /// <summary>Whether a call can change data, by itself or through others.</summary>
    public bool Writes(Root root) => _writes ??= Look(root, []);

    private bool Look(Root root, HashSet<Routine> seen)
    {
        if (!seen.Add(this)) return false;
        if (_writes is { } known) return known;
        if (Head.Volatility == 'v' && Body.Writes) return true;
        if (!root.Catalog.HasRoutines) return false;
        var names = new HashSet<string>();
        var tokens = Lexer.Read(Head.Body, Dialect.PostgreSql);
        for (var i = 0; i < tokens.Count - 1; i++)
            if (tokens[i].Kind is TokenKind.Word or TokenKind.Quoted && tokens[i + 1] is { Kind: TokenKind.Symbol, Text: "(" }) names.Add(tokens[i].Kind == TokenKind.Quoted ? tokens[i].Text : tokens[i].Text.ToLowerInvariant());
        return root.Catalog.AllRoutines.Any(r => names.Contains(r.Name) && !r.Head.IsTrigger && r.In(root).Look(root, seen));
    }

    // ---- Choosing among functions with the same name

    /// <summary>How a call meets a function: for each parameter the argument, or -1 for its default.</summary>
    public sealed record Match(Routine Routine, int[] From, bool Spread, SqlType[] Types, SqlType Element)
    {
        public int Defaults => From.Count(i => i < 0);
        /// <summary>The type that an argument becomes.</summary>
        public SqlType TypeAt(int argument)
        {
            var at = Array.IndexOf(From, argument);
            return at < 0 || Spread && at == From.Length - 1 ? Types[^1].Element ?? Types[^1] : Types[at];
        }
    }

    public Match? Meets(SqlType[] types, List<string?>? names, bool variadic)
    {
        var from = new int[Called.Length];
        Array.Fill(from, -1);
        var spread = !variadic && names == null && Called is [.., { Mode: ParameterMode.Variadic }];
        if (variadic && Called is not [.., { Mode: ParameterMode.Variadic }]) return null;
        if (spread ? types.Length < Called.Length : types.Length > Called.Length) return null;
        for (var i = 0; i < types.Length; i++)
        {
            var at = names?[i] is { } name ? Array.FindIndex(Called, p => p.Name == name) : spread ? Math.Min(i, Called.Length - 1) : i;
            if (at < 0 || from[at] >= 0 && !spread) return null;
            if (from[at] < 0) from[at] = i;
        }
        for (var i = 0; i < from.Length; i++) if (from[i] < 0 && Called[i].Default == null) return null;
        // The type that stands for anyelement
        var element = SqlType.Null;
        var open = Array.Exists(_called, IsOpen);
        for (var i = 0; i < types.Length && open; i++)
        {
            var at = spread ? Math.Min(i, Called.Length - 1) : Array.IndexOf(from, i);
            var wanted = _called[at];
            if (!IsOpen(wanted) || Free(types[i])) continue;
            var array = (wanted == AnyArray || wanted == CompatibleArray) && !(spread && at == Called.Length - 1);
            if (array && types[i].Element == null) return null;
            var one = array ? types[i].Element! : types[i];
            if (element.IsNull) element = one;
            else if (wanted == Compatible || wanted == CompatibleArray) { if (PostgreSqlText.Common(element, one) is not { } both) return null; element = both; }
            else if (!PostgreSqlFunctions.Same(element, one)) return null;
        }
        if (open && element.IsNull) element = SqlType.Clob;
        if (element.IsString) element = element with { Length = -1 };
        var match = new Match(this, from, spread, Array.ConvertAll(_called, t => Filled(t, element)), element);
        for (var i = 0; i < types.Length; i++)
        {
            if (Called[spread ? Math.Min(i, Called.Length - 1) : Array.IndexOf(from, i)].Mode == ParameterMode.Out) continue;
            var to = match.TypeAt(i);
            if (PostgreSqlText.Conversion(types[i], to) != 0 || types[i].Variant == Variant.Row && !SameRow(types[i], to)) return null;
        }
        return match;
    }

    private static bool Free(SqlType t) => t.IsNull || PostgreSqlText.IsUnknown(t);

    /// <summary>The best of those that fit; null if none does.</summary>
    public static Match? Choose(List<Match> fit, SqlType[] types, string name, int position)
    {
        if (fit.Count > 1) Keep(m => types.Where((t, i) => !Free(t) && PostgreSqlFunctions.Same(t, m.TypeAt(i))).Count());
        if (fit.Count > 1) Keep(m => types.Where((t, i) => !Free(t) && (PostgreSqlFunctions.Same(t, m.TypeAt(i)) || PostgreSqlFunctions.Preferred(m.TypeAt(i)))).Count());
        for (var i = 0; i < types.Length && fit.Count > 1; i++)
        {
            var at = i;
            if (Free(types[i]) && fit.Exists(m => m.TypeAt(at).IsString)) fit = fit.FindAll(m => m.TypeAt(at).IsString);
        }
        if (fit.Count > 1 && Array.Find(types, t => !Free(t)) is { } known && fit.FindAll(m => types.Select((_, i) => PostgreSqlFunctions.Same(m.TypeAt(i), known)).All(x => x)) is { Count: > 0 } like) fit = like;
        if (fit.Count > 1) Keep(m => m.Spread ? 0 : 1);
        if (fit.Count > 1) Keep(m => -m.Defaults);
        return fit.Count switch
        {
            0 => null, 1 => fit[0],
            _ => throw Err.Make("42725", $"The function {name} with {string.Join(", ", types.Select(t => PostgreSqlText.NameOf(t)))} could be several. Add casts.", position)
        };

        void Keep(Func<Match, int> score) { var best = fit.Max(score); fit = fit.FindAll(m => score(m) == best); }
    }

    public override string ToString() => $"{Name}({string.Join(", ", InputTypes.Select(t => IsOpen(t) ? t.Domain : PostgreSqlText.NameOf(t)))})";
    /// <summary>The name of a type as the head of a function shows it.</summary>
    public static string NameOf(SqlType t) => IsOpen(t) ? t.Domain! : PostgreSqlText.NameOf(t);
}
