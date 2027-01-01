using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>An expression with resolved names and types, ready to run. Never changed once made, so plans can be shared.</summary>
internal abstract class X
{
    public SqlType Type { get; protected init; } = SqlType.Null;
    /// <summary>The slots it reads, in subqueries only those outside of them.</summary>
    public SlotSet Slots { get; protected init; }
    /// <summary>Whether it can differ from one evaluation to the next with the same rows.</summary>
    public bool Volatile { get; protected init; }
    public bool HasSubquery { get; protected init; }

    public abstract SqlValue Eval(Ctx c);
    /// <summary>For EXPLAIN. Two expressions with the same text are the same.</summary>
    public abstract override string ToString();

    protected static SlotSet Union(IEnumerable<X> all)
    {
        var s = SlotSet.Empty;
        foreach (var x in all) s |= x.Slots;
        return s;
    }

    public bool IsConstant => Slots.IsEmpty && !Volatile && !HasSubquery;
}

internal sealed class XConst : X
{
    public readonly SqlValue Value;
    public XConst(SqlValue value, SqlType type) { Value = value; Type = type; }
    public override SqlValue Eval(Ctx c) => Value;
    public override string ToString() => Value.Kind == Kind.Array ? $"{Type}[{string.Join(", ", Value.AsArray.Select(v => new XConst(v, Type.Element ?? Type)))}]" : Value.Kind == Kind.String ? $"'{Value.AsString}'" : Value.Kind is Kind.Null or Kind.Boolean or Kind.Integer or Kind.Decimal ? Value.ToString() : $"{Type} '{Value}'";
}

internal sealed class XParam : X
{
    private readonly int _index;
    public int Index => _index;
    public XParam(int index, SqlType type) { _index = index; Type = type; }
    public override SqlValue Eval(Ctx c) => c.Params[_index];
    public override string ToString() => $"?{_index + 1}";
}

internal sealed class XCol : X
{
    public readonly int Slot, Ordinal;
    public readonly string Name;
    public XCol(int slot, int ordinal, SqlType type, string name) { Slot = slot; Ordinal = ordinal; Type = type; Name = name; Slots = SlotSet.Of(slot); }
    public override SqlValue Eval(Ctx c) => c.Rows[Slot] is { } row ? row[Ordinal] : SqlValue.Null;
    public override string ToString() => $"#{Slot}.{Name}";
}

internal sealed class XArith : X
{
    private readonly BinOp _op;
    private readonly X _l, _r;
    private readonly SqlTypeCode _code;
    private readonly bool _short;

    public XArith(BinOp op, X l, X r, SqlType type)
    {
        (_op, _l, _r, Type) = (op, l, r, type);
        Slots = l.Slots | r.Slots;
        Volatile = l.Volatile || r.Volatile;
        HasSubquery = l.HasSubquery || r.HasSubquery;
        _code = type.Code;
        _short = type.Variant == Variant.Number;
    }

    public override SqlValue Eval(Ctx c)
    {
        var a = _l.Eval(c);
        if (a.IsNull) return a;
        var b = _r.Eval(c);
        if (b.IsNull) return b;
        try
        {
            switch (_code)
            {
                case SqlTypeCode.Integer or SqlTypeCode.BigInt:
                    long x = a.Bits, y = b.Bits;
                    if (_op == BinOp.Div && y == 0) throw Zero();
                    var n = _op switch { BinOp.Add => checked(x + y), BinOp.Sub => checked(x - y), BinOp.Mul => checked(x * y), _ => checked(x / y) };
                    if (_code == SqlTypeCode.Integer && n != (int)n) throw new OverflowException();
                    return SqlValue.Int(n);
                case SqlTypeCode.Real or SqlTypeCode.Double:
                    double d = a.AsDouble, e = b.AsDouble;
                    if (_op == BinOp.Div && e == 0) throw Zero();
                    var f = _op switch { BinOp.Add => d + e, BinOp.Sub => d - e, BinOp.Mul => d * e, _ => d / e };
                    return SqlValue.Dbl(_code == SqlTypeCode.Real ? (float)f : f);
                default:
                    decimal p = a.AsDecimal, q = b.AsDecimal;
                    if (_op == BinOp.Div && q == 0) throw Zero();
                    var n2 = _op switch { BinOp.Add => p + q, BinOp.Sub => p - q, BinOp.Mul => p * q, _ => p / q };
                    return SqlValue.Dec(_short ? OracleText.Strip(n2) : n2);
            }
        }
        catch (OverflowException) { throw Err.Make("22003", $"The result of {a} {Symbol(_op)} {b} is out of range for {Type}."); }
    }

    private static DnpDbException Zero() => Err.Make("22012", "Division by zero.");
    public static string Symbol(BinOp op) => op switch
    {
        BinOp.Add => "+", BinOp.Sub => "-", BinOp.Mul => "*", BinOp.Div => "/", BinOp.Concat => "||", BinOp.Eq => "=", BinOp.Ne => "<>",
        BinOp.Lt => "<", BinOp.Le => "<=", BinOp.Gt => ">", BinOp.Ge => ">=", BinOp.And => "AND", _ => "OR"
    };
    public override string ToString() => $"({_l} {Symbol(_op)} {_r})";
}

internal sealed class XCmp : X
{
    public readonly BinOp Op;
    public readonly X L, R;

    public XCmp(BinOp op, X l, X r)
    {
        (Op, L, R, Type) = (op, l, r, SqlType.Boolean);
        Slots = l.Slots | r.Slots;
        Volatile = l.Volatile || r.Volatile;
        HasSubquery = l.HasSubquery || r.HasSubquery;
    }

    public static bool Test(BinOp op, int c) => op switch { BinOp.Eq => c == 0, BinOp.Ne => c != 0, BinOp.Lt => c < 0, BinOp.Le => c <= 0, BinOp.Gt => c > 0, _ => c >= 0 };
    public static BinOp Flip(BinOp op) => op switch { BinOp.Lt => BinOp.Gt, BinOp.Le => BinOp.Ge, BinOp.Gt => BinOp.Lt, BinOp.Ge => BinOp.Le, _ => op };

    public override SqlValue Eval(Ctx c)
    {
        var a = L.Eval(c);
        if (a.IsNull) return SqlValue.Null;
        var b = R.Eval(c);
        if (b.IsNull) return SqlValue.Null;
        if (Op == BinOp.Eq) return SqlValue.Bool(SqlValue.Same(a, b));
        return SqlValue.Bool(Test(Op, SqlValue.Compare(a, b)));
    }

    public override string ToString() => $"({L} {XArith.Symbol(Op)} {R})";
}

/// <summary>IS NOT DISTINCT FROM: equal, or both NULL.</summary>
internal sealed class XSame : X
{
    public readonly X L, R;

    public XSame(X l, X r)
    {
        (L, R, Type) = (l, r, SqlType.Boolean);
        Slots = l.Slots | r.Slots;
        Volatile = l.Volatile || r.Volatile;
        HasSubquery = l.HasSubquery || r.HasSubquery;
    }

    public override SqlValue Eval(Ctx c) => SqlValue.Bool(SqlValue.Same(L.Eval(c), R.Eval(c)));
    public override string ToString() => $"({L} IS NOT DISTINCT FROM {R})";
}

/// <summary>AND and OR.</summary>
internal sealed class XLogic : X
{
    public readonly bool And;
    public readonly X L, R;

    public XLogic(bool and, X l, X r)
    {
        (And, L, R, Type) = (and, l, r, SqlType.Boolean);
        Slots = l.Slots | r.Slots;
        Volatile = l.Volatile || r.Volatile;
        HasSubquery = l.HasSubquery || r.HasSubquery;
    }

    public override SqlValue Eval(Ctx c)
    {
        var a = L.Eval(c);
        if (And ? a.IsFalse : a.IsTrue) return a;
        var b = R.Eval(c);
        if (And ? b.IsFalse : b.IsTrue) return b;
        return a.IsNull ? a : b;
    }

    public override string ToString() => $"({L} {(And ? "AND" : "OR")} {R})";
}

/// <summary>A function of its arguments. Most give NULL as soon as one argument is NULL.</summary>
internal sealed class XCall : X
{
    private readonly string _name;
    public readonly X[] Args;
    private readonly Func<Ctx, SqlValue[], SqlValue> _f;
    private readonly bool _strict;

    public XCall(string name, SqlType type, X[] args, Func<Ctx, SqlValue[], SqlValue> f, bool strict = true, bool isVolatile = false)
    {
        (_name, Type, Args, _f, _strict) = (name, type, args, f, strict);
        Slots = Union(args);
        Volatile = isVolatile || Array.Exists(args, a => a.Volatile);
        HasSubquery = Array.Exists(args, a => a.HasSubquery);
    }

    public override SqlValue Eval(Ctx c)
    {
        var values = new SqlValue[Args.Length];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = Args[i].Eval(c);
            if (_strict && values[i].IsNull) return SqlValue.Null;
        }
        return _f(c, values);
    }

    public override string ToString() => $"{_name}({string.Join(", ", (object[])Args)})";
}

/// <summary>A function of one argument that sees NULL.</summary>
internal sealed class XUnary : X
{
    private readonly string _name;
    public string Name => _name;
    public readonly X E;
    private readonly Func<SqlValue, SqlValue> _f;

    public XUnary(string name, SqlType type, X e, Func<SqlValue, SqlValue> f)
    {
        (_name, Type, E, _f) = (name, type, e, f);
        (Slots, Volatile, HasSubquery) = (e.Slots, e.Volatile, e.HasSubquery);
    }

    public override SqlValue Eval(Ctx c) => _f(E.Eval(c));
    public override string ToString() => $"{_name}({E})";

    public static XUnary Not(X e) => new("NOT", SqlType.Boolean, e, v => v.IsNull ? v : SqlValue.Bool(!v.IsTrue));
    public static XUnary IsNull(X e, bool not) => new(not ? "IS NOT NULL" : "IS NULL", SqlType.Boolean, e, not ? v => SqlValue.Bool(!v.IsNull) : v => SqlValue.Bool(v.IsNull));
}

internal sealed class XCast : X
{
    public readonly X E;
    public XCast(X e, SqlType type)
    {
        (E, Type) = (e, type);
        (Slots, Volatile, HasSubquery) = (e.Slots, e.Volatile, e.HasSubquery);
    }
    public override SqlValue Eval(Ctx c)
    {
        var v = E.Eval(c);
        return v.IsNull ? v : Convert.Cast(v, Type, E.Type, c.Zone);
    }
    public override string ToString() => $"CAST({E} AS {Type})";
}

internal sealed class XCase : X
{
    private readonly (X When, X Then)[] _branches;
    private readonly X? _else;

    public XCase((X, X)[] branches, X? otherwise, SqlType type)
    {
        (_branches, _else, Type) = (branches, otherwise, type);
        var all = branches.SelectMany(b => new[] { b.Item1, b.Item2 }).Concat(otherwise == null ? [] : [otherwise]).ToList();
        Slots = Union(all);
        Volatile = all.Exists(x => x.Volatile);
        HasSubquery = all.Exists(x => x.HasSubquery);
    }

    public override SqlValue Eval(Ctx c)
    {
        foreach (var (when, then) in _branches)
            if (when.Eval(c).IsTrue) return then.Eval(c);
        return _else?.Eval(c) ?? SqlValue.Null;
    }

    public override string ToString() => $"CASE {string.Join(' ', _branches.Select(b => $"WHEN {b.When} THEN {b.Then}"))}{(_else == null ? "" : $" ELSE {_else}")} END";
}

/// <summary>A string that compares as if the shorter of two had blanks at its end. Its text is that of the string, since the two are the same.</summary>
internal sealed class XMarked : X
{
    private readonly X _e;
    private readonly short _how;
    /// <summary>With another collation in its type.</summary>
    public XMarked(X e, short how, SqlType type) : this(e, how) => Type = type;
    /// <summary>Whether COLLATE of MySQL made it, which counts more than what a column has.</summary>
    public bool Explicit { get; init; }
    public XMarked(X e, short how) => (_e, _how, Type, Slots, Volatile, HasSubquery) = (e, how, e.Type, e.Slots, e.Volatile, e.HasSubquery);
    /// <summary>Whether COLLATE asked for another comparison than the dialect's.</summary>
    public bool Exact => (_how & SqlValue.Exact) != 0;
    public short Mark => _how;
    public X Inner => _e;
    public override SqlValue Eval(Ctx c) => _e.Eval(c).Marked(_how);
    public override string ToString() => Exact ? $"{_e} COLLATE exact" : Type.Variant >= Variant.Unicode ? $"{_e} COLLATE {Type.Variant}" : Type.Variant != _e.Type.Variant || Explicit ? $"{_e} COLLATE {MySqlText.CollationName(Type)}" : _e.ToString();
}

/// <summary>CASE with an operand, which is evaluated once and compared with each WHEN; also COALESCE's way of stopping early.</summary>
internal sealed class XCoalesce : X
{
    private readonly X[] _args;
    public XCoalesce(X[] args, SqlType type)
    {
        (_args, Type) = (args, type);
        Slots = Union(args);
        Volatile = Array.Exists(args, a => a.Volatile);
        HasSubquery = Array.Exists(args, a => a.HasSubquery);
    }
    public override SqlValue Eval(Ctx c)
    {
        foreach (var a in _args)
        {
            var v = a.Eval(c);
            if (!v.IsNull) return v;
        }
        return SqlValue.Null;
    }
    public override string ToString() => $"COALESCE({string.Join(", ", (object[])_args)})";
}

internal sealed class XLike : X
{
    public readonly X E, Pattern;
    private readonly X? _escape;
    private readonly bool _regex;
    private readonly Dialect _dialect;
    private Compiled? _last;

    private sealed record Compiled(string Pattern, string? Escape, Func<string, bool> Test);

    public XLike(X e, X pattern, X? escape, bool regex, Dialect dialect)
    {
        (E, Pattern, _escape, _regex, _dialect, Type) = (e, pattern, escape, regex, dialect, SqlType.Boolean);
        var all = new[] { e, pattern }.Concat(escape == null ? [] : [escape]).ToList();
        Slots = Union(all);
        Volatile = all.Exists(x => x.Volatile);
        HasSubquery = all.Exists(x => x.HasSubquery);
    }

    /// <summary>For LIKE 'abc%', the text every match starts with.</summary>
    public string? Prefix
    {
        get
        {
            if (_regex || _dialect.IgnoresCase || _dialect.MySql || Pattern is not XConst { Value.Kind: Kind.String } p || _escape is not (null or XConst { Value.Kind: Kind.String })) return null;
            var (text, any) = Pieces(p.Value.AsString, (_escape as XConst)?.Value.AsString, _dialect.Postgres);
            var n = 0;
            while (n < text.Length && !any[n]) n++;
            return n == 0 ? null : text[..n];
        }
    }

    public override SqlValue Eval(Ctx c)
    {
        var v = E.Eval(c);
        if (v.IsNull) return v;
        var p = Pattern.Eval(c);
        if (p.IsNull) return p;
        string? escape = null;
        if (_escape != null)
        {
            var e = _escape.Eval(c);
            if (e.IsNull) return e;
            escape = e.AsString;
        }
        var last = _last;
        if (last == null || last.Pattern != p.AsString || last.Escape != escape) _last = last = new Compiled(p.AsString, escape, _regex ? Regex(p.AsString, escape) : _dialect.IgnoresCase ? Classes(p.AsString, escape) : Like(p.AsString, escape));
        return SqlValue.Bool(last.Test(v.AsString));
    }

    private static Func<string, bool> Regex(string pattern, string? flags)
    {
        var r = Expression(pattern, flags);
        return s =>
        {
            try { return r.IsMatch(s); }
            catch (RegexMatchTimeoutException) { throw Err.Make("2201B", "The regular expression takes too long."); }
        };
    }

    public static Regex Expression(string pattern, string? flags)
    {
        var options = RegexOptions.CultureInvariant;
        foreach (var f in flags ?? "")
            options |= f switch { 'i' => RegexOptions.IgnoreCase, 's' => RegexOptions.Singleline, 'm' => RegexOptions.Multiline, 'x' => RegexOptions.IgnorePatternWhitespace, _ => throw Err.Make("2201S", $"Unknown regular expression flag '{f}'.") };
        try { return new Regex(pattern, options, TimeSpan.FromSeconds(5)); }
        catch (ArgumentException ex) { throw Err.Make("2201B", $"Invalid regular expression: {ex.Message}"); }
    }

    // The characters of the pattern, and which of them are % (true) or _ (true, kept as such in the text)
    private static (string Text, bool[] Wild) Pieces(string pattern, string? escape, bool any)
    {
        if (escape is { Length: not 1 }) throw Err.Make("22019", "The escape of LIKE must be one character.");
        var text = new System.Text.StringBuilder();
        var wild = new List<bool>();
        for (var i = 0; i < pattern.Length; i++)
        {
            var ch = pattern[i];
            if (escape != null && ch == escape[0])
            {
                if (++i == pattern.Length || !any && pattern[i] is not ('%' or '_') && pattern[i] != escape[0]) throw Err.Make("22025", "In LIKE, the escape character must stand before %, _ or itself.");
                text.Append(pattern[i]);
                wild.Add(false);
            }
            else
            {
                text.Append(ch);
                wild.Add(ch is '%' or '_');
            }
        }
        return (text.ToString(), [.. wild]);
    }

    // SQL Server's LIKE: without regard to case and to blanks at the end of the string, and with [a-z] and [^a-z]
    private Func<string, bool> Classes(string pattern, string? escape)
    {
        if (escape is { Length: not 1 }) throw Err.Make("22019", "The escape of LIKE must be one character.");
        var exact = E is XMarked { Exact: true } || Pattern is XMarked { Exact: true };
        // The blanks at the end of an NVARCHAR count
        var blank = E.Type.Variant == Variant.None && Pattern.Type.Variant == Variant.None;
        // A pattern of only text and % needs no regular expression
        if (escape == null && pattern.AsSpan().IndexOfAny('_', '[') < 0 && pattern.Trim('%') is { Length: > 0 } text && !text.Contains('%') && !text.EndsWith(' '))
        {
            var how = exact ? StringComparison.Ordinal : StringComparison.InvariantCultureIgnoreCase;
            var (leading, trailing) = (pattern[0] == '%', pattern[^1] == '%');
            if (leading && trailing) return s => s.Contains(text, how);
            if (trailing) return s => s.StartsWith(text, how);
            if (leading) return s => (blank ? s.TrimEnd(' ') : s).EndsWith(text, how);
            return s => (blank ? s.TrimEnd(' ') : s).Equals(text, how);
        }
        var r = Pattern_(pattern, escape, blank, exact);
        return s =>
        {
            try { return r?.IsMatch(s) ?? false; }
            catch (RegexMatchTimeoutException) { throw Err.Make("2201B", "The pattern of LIKE takes too long."); }
        };
    }

    /// <summary>Where a pattern of SQL Server is found, counted from 1.</summary>
    public static int Position(string pattern, string s)
    {
        // What comes before the first % must be at the start
        var free = pattern.StartsWith('%');
        var m = Pattern_(pattern.TrimStart('%'), null, true, false, free ? "" : "^")?.Match(s);
        return m is { Success: true } ? m.Index + 1 : 0;
    }

    private static Regex? Pattern_(string pattern, string? escape, bool blank, bool exact, string start = "^")
    {
        var regex = new System.Text.StringBuilder(start);
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (escape != null && c == escape[0] && i + 1 < pattern.Length) regex.Append(Escaped(pattern[++i]));
            else if (c == '%') regex.Append(".*");
            else if (c == '_') regex.Append('.');
            else if (c != '[') regex.Append(Escaped(c));
            else
            {
                var close = pattern.IndexOf(']', i + 1);
                // Without an end it matches nothing, and neither does an empty one
                if (close <= i + 1) return null;
                var not = pattern[i + 1] == '^' && close > i + 2;
                var inside = pattern[(i + (not ? 2 : 1))..close];
                regex.Append(not ? "[^" : "[");
                for (var k = 0; k < inside.Length; k++)
                {
                    if (k > 0 && k + 1 < inside.Length && inside[k] == '-') regex.Append('-');
                    else regex.Append($"\\u{(int)inside[k]:x4}");
                }
                regex.Append(']');
                i = close;
            }
        }
        return Expression(regex + (blank ? " *\\z" : "\\z"), exact ? "s" : "si");

        static string Escaped(char c) => $"\\u{(int)c:x4}";
    }

    private Func<string, bool> Like(string pattern, string? escape)
    {
        var (p, wild) = Pieces(pattern, escape, _dialect.Postgres);
        var count = wild.Count(w => w);
        if (count == 0) return s => s == p;
        bool leading = wild[0] && p[0] == '%', trailing = wild[^1] && p[^1] == '%';
        if (count == 1 && trailing) { var t = p[..^1]; return s => s.StartsWith(t, StringComparison.Ordinal); }
        if (count == 1 && leading) { var t = p[1..]; return s => s.EndsWith(t, StringComparison.Ordinal); }
        if (count == 2 && leading && trailing && p.Length > 1) { var t = p[1..^1]; return s => s.Contains(t, StringComparison.Ordinal); }
        return s =>
        {
            int i = 0, j = 0, star = -1, mark = 0;
            while (i < s.Length)
            {
                if (j < p.Length && wild[j] && p[j] == '%') { star = j++; mark = i; }
                else if (j < p.Length && (wild[j] ? p[j] == '_' : p[j] == s[i])) { i++; j++; }
                else if (star >= 0) { j = star + 1; i = ++mark; }
                else return false;
            }
            while (j < p.Length && wild[j] && p[j] == '%') j++;
            return j == p.Length;
        };
    }

    public override string ToString() => $"({E} {(_regex ? "LIKE_REGEX" : "LIKE")} {Pattern}{(_escape == null ? "" : $" ESCAPE {_escape}")})";
}

internal sealed class XInList : X
{
    public readonly X E;
    public readonly X[] Items;
    private readonly int _cache;

    public XInList(X e, X[] items, int cache)
    {
        (E, Items, _cache, Type) = (e, items, cache, SqlType.Boolean);
        Slots = e.Slots | Union(items);
        Volatile = e.Volatile || Array.Exists(items, i => i.Volatile);
        HasSubquery = e.HasSubquery || Array.Exists(items, i => i.HasSubquery);
        _hashed = items.Length > 6 && Array.TrueForAll(items, i => i.IsConstant);
    }
    private readonly bool _hashed;

    public override SqlValue Eval(Ctx c)
    {
        var v = E.Eval(c);
        if (_hashed)
        {
            if (v.IsNull) return v;
            var set = (ValueSet)(c.Cache[_cache] ??= new ValueSet(Items.Select(i => new[] { i.Eval(c) })));
            return set.Contains([v]);
        }
        if (v.IsNull) return Items.Length == 0 ? SqlValue.False : v;
        var unknown = false;
        foreach (var item in Items)
        {
            var i = item.Eval(c);
            if (i.IsNull) unknown = true;
            else if (SqlValue.Same(v, i)) return SqlValue.True;
        }
        return unknown ? SqlValue.Null : SqlValue.False;
    }

    public override string ToString() => $"({E} IN ({string.Join(", ", (object[])Items)}))";
}

/// <summary>The rows IN compares with. NULLs make the answer unknown when nothing else matches.</summary>
internal sealed class ValueSet
{
    private readonly HashSet<SqlValue[]> _rows = new(RowComparer.Whole);
    private readonly List<SqlValue[]> _partial = [];
    private readonly bool _any;

    public ValueSet(IEnumerable<SqlValue[]> rows)
    {
        foreach (var r in rows)
        {
            _any = true;
            if (Array.Exists(r, v => v.IsNull)) _partial.Add(r);
            else _rows.Add(r);
        }
    }

    public SqlValue Contains(SqlValue[] row)
    {
        if (!_any) return SqlValue.False;
        if (!Array.Exists(row, v => v.IsNull))
        {
            if (_rows.Contains(row)) return SqlValue.True;
            return _partial.Exists(p => MayEqual(p, row)) ? SqlValue.Null : SqlValue.False;
        }
        return _partial.Exists(p => MayEqual(p, row)) || _rows.Any(p => MayEqual(p, row)) ? SqlValue.Null : SqlValue.False;
    }

    private static bool MayEqual(SqlValue[] a, SqlValue[] b)
    {
        for (var i = 0; i < a.Length; i++)
            if (!a[i].IsNull && !b[i].IsNull && !SqlValue.Same(a[i], b[i])) return false;
        return true;
    }
}

internal enum SubqueryUse : byte { Scalar, Exists, In, Any, All, Rows }

/// <summary>A subquery inside an expression. When it looks at nothing outside, its answer is kept.</summary>
internal sealed class XSubquery : X
{
    /// <summary>The name of the only column of a query that stands for a value.</summary>
    public string? Called { get; init; }
    private readonly SubqueryUse _use;
    public readonly Op Plan;
    private readonly int _slot, _cache;
    private readonly X[] _left;
    private readonly BinOp _op;
    private readonly bool _keep;

    public XSubquery(SubqueryUse use, Op plan, int slot, int cache, X[] left, BinOp op, SqlType type)
    {
        (_use, Plan, _slot, _cache, _left, _op, Type) = (use, plan, slot, cache, left, op, type);
        Slots = plan.Free | Union(left);
        Volatile = plan.Volatile;
        HasSubquery = true;
        _keep = plan.Free.IsEmpty && !plan.Volatile;
    }

    public override SqlValue Eval(Ctx c)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        switch (_use)
        {
            case SubqueryUse.Scalar:
                if (_keep && c.Cache[_cache] is SqlValue known) return known;
                var v = Scalar(c);
                if (_keep) c.Cache[_cache] = v;
                return v;
            case SubqueryUse.Rows:
                if (_keep && c.Cache[_cache] is SqlValue made) return made;
                var array = SqlValue.Array([.. Materialize(c).Select(r => r[0])]);
                if (_keep) c.Cache[_cache] = array;
                return array;
            case SubqueryUse.Exists:
                if (_keep && c.Cache[_cache] is bool b) return SqlValue.Bool(b);
                var any = false;
                foreach (var _ in Plan.Run(c)) { any = true; break; }
                if (_keep) c.Cache[_cache] = any;
                return SqlValue.Bool(any);
            case SubqueryUse.In:
                var left = Array.ConvertAll(_left, x => x.Eval(c));
                if (_keep) return ((ValueSet)(c.Cache[_cache] ??= new ValueSet(Materialize(c)))).Contains(left);
                var unknown = false;
                foreach (var _ in Plan.Run(c))
                {
                    var row = c.Rows[_slot]!;
                    var match = SqlValue.True;
                    for (var i = 0; i < left.Length && !match.IsFalse; i++)
                    {
                        if (left[i].IsNull || row[i].IsNull) match = SqlValue.Null;
                        else if (!SqlValue.Same(left[i], row[i])) match = SqlValue.False;
                    }
                    if (match.IsTrue) return match;
                    unknown |= match.IsNull;
                }
                return unknown ? SqlValue.Null : SqlValue.False;
            default:
                var x = _left[0].Eval(c);
                var rows = _keep ? (List<SqlValue[]>)(c.Cache[_cache] ??= Materialize(c)) : Materialize(c);
                var all = _use == SubqueryUse.All;
                var missing = false;
                foreach (var row in rows)
                {
                    if (x.IsNull || row[0].IsNull) { missing = true; continue; }
                    if (XCmp.Test(_op, SqlValue.Compare(x, row[0])) != all) return SqlValue.Bool(!all);
                }
                return missing ? SqlValue.Null : SqlValue.Bool(all);
        }
    }

    private List<SqlValue[]> Materialize(Ctx c)
    {
        var list = new List<SqlValue[]>();
        foreach (var _ in Plan.Run(c)) list.Add(c.Rows[_slot]!);
        return list;
    }

    private SqlValue Scalar(Ctx c)
    {
        var found = false;
        var v = SqlValue.Null;
        foreach (var _ in Plan.Run(c))
        {
            if (found) throw Err.Make("21000", c.Session.Dialect.Duck ? "Invalid Input Error: More than one row returned by a subquery used as an expression - scalar subqueries can only return a single row." : "A subquery used as a value returned more than one row.");
            found = true;
            v = c.Rows[_slot]![0];
        }
        return v;
    }

    public override string ToString() => $"{(_left.Length == 0 ? "" : string.Join(", ", (object[])_left) + " ")}{_use.ToString().ToUpperInvariant()}(subquery {_cache})";
}
