using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Query;

public sealed class DnpMethodCallTranslatorProvider : RelationalMethodCallTranslatorProvider
{
    public DnpMethodCallTranslatorProvider(RelationalMethodCallTranslatorProviderDependencies dependencies) : base(dependencies) =>
        AddTranslators([
            new DnpStringMethodTranslator(dependencies.SqlExpressionFactory),
            new DnpMathTranslator(dependencies.SqlExpressionFactory),
            new DnpConvertTranslator(dependencies.SqlExpressionFactory),
            new DnpDateMethodTranslator(dependencies.SqlExpressionFactory),
            new DnpBinaryTranslator(dependencies.SqlExpressionFactory)
        ]);
}

public sealed class DnpMemberTranslatorProvider : RelationalMemberTranslatorProvider
{
    public DnpMemberTranslatorProvider(RelationalMemberTranslatorProviderDependencies dependencies) : base(dependencies) =>
        AddTranslators([new DnpMemberTranslator(dependencies.SqlExpressionFactory)]);
}

public sealed class DnpAggregateMethodCallTranslatorProvider : RelationalAggregateMethodCallTranslatorProvider
{
    public DnpAggregateMethodCallTranslatorProvider(RelationalAggregateMethodCallTranslatorProviderDependencies dependencies) : base(dependencies) =>
        AddTranslators([new DnpStringJoinTranslator(dependencies.SqlExpressionFactory)]);
}

internal static class SqlFactoryExtensions
{
    /// <summary>A function that is NULL when any argument is.</summary>
    public static SqlExpression Call(this ISqlExpressionFactory sql, string name, Type type, RelationalTypeMapping? mapping, params SqlExpression[] args) =>
        sql.Function(name, args, nullable: true, argumentsPropagateNullability: args.Select(a => a is not SqlFragmentExpression), type, mapping);

    /// <summary>The text .NET would give, which is empty for null.</summary>
    public static SqlExpression Print(this ISqlExpressionFactory sql, SqlExpression value)
    {
        var text = value.Type.Plain() == typeof(bool)
            ? sql.Case(value, [new CaseWhenClause(sql.Constant(true), sql.Constant("True")), new CaseWhenClause(sql.Constant(false), sql.Constant("False"))], null)
            : value.Type == typeof(string) ? value : sql.Convert(value, typeof(string));
        return value is ColumnExpression { IsNullable: false } or SqlConstantExpression ? text : sql.Coalesce(text, sql.Constant(""));
    }

    public static Type Plain(this Type type) => Nullable.GetUnderlyingType(type) ?? type;
}

internal sealed class DnpStringMethodTranslator(ISqlExpressionFactory sql) : IMethodCallTranslator
{
    private static readonly HashSet<Type> PrintedAlike =
        [typeof(sbyte), typeof(byte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(decimal), typeof(double), typeof(float), typeof(Guid), typeof(bool)];

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (method.Name == nameof(ToString) && arguments.Count == 0 && instance != null && PrintedAlike.Contains(instance.Type.Plain()))
            return sql.Print(instance);
        if (method.DeclaringType == typeof(Guid) && method.Name == nameof(Guid.NewGuid)) return sql.Function("RANDOM_UUID", [], false, [], typeof(Guid));
        if (method.DeclaringType == typeof(Regex) && method.Name == nameof(Regex.IsMatch) && arguments.Count is 2 or 3)
        {
            if (arguments.Count == 2) return sql.Call("$({0} LIKE_REGEX {1})", typeof(bool), null, sql.ApplyDefaultTypeMapping(arguments[0])!, sql.ApplyDefaultTypeMapping(arguments[1])!);
            return arguments[2] is SqlConstantExpression { Value: RegexOptions options } && (options & ~(RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) == 0
                ? sql.Call($"$({{0}} LIKE_REGEX {{1}} FLAG '{(options.HasFlag(RegexOptions.IgnoreCase) ? "i" : "")}')", typeof(bool), null, sql.ApplyDefaultTypeMapping(arguments[0])!, sql.ApplyDefaultTypeMapping(arguments[1])!)
                : null;
        }
        if (method.DeclaringType == typeof(Enumerable) && arguments is [{ } chars] && chars.Type == typeof(string) && method.Name is nameof(Enumerable.FirstOrDefault) or nameof(Enumerable.LastOrDefault))
        {
            var first = method.Name == nameof(Enumerable.FirstOrDefault) ? sql.Constant(1) : sql.Call("CHAR_LENGTH", typeof(int), null, arguments[0]);
            return sql.Call(Form.FromFor, typeof(char), null, arguments[0], first, sql.Constant(1));
        }
        if (method.DeclaringType != typeof(string)) return null;

        if (instance == null)
        {
            return method.Name == nameof(string.IsNullOrWhiteSpace)
                ? sql.OrElse(sql.IsNull(arguments[0]), sql.Equal(sql.Call("TRIM", typeof(string), arguments[0].TypeMapping, arguments[0]), sql.Constant("")))
                : null;
        }

        var mapping = instance.TypeMapping;
        switch (method.Name)
        {
            case nameof(string.ToUpper) or nameof(string.ToUpperInvariant) when arguments.Count == 0: return Same("UPPER");
            case nameof(string.ToLower) or nameof(string.ToLowerInvariant) when arguments.Count == 0: return Same("LOWER");
            case nameof(string.Trim) when arguments.Count == 0: return Same("TRIM");
            case nameof(string.TrimStart) when arguments.Count == 0: return Same("LTRIM");
            case nameof(string.TrimEnd) when arguments.Count == 0: return Same("RTRIM");
            case nameof(string.Trim) or nameof(string.TrimStart) or nameof(string.TrimEnd) when arguments.Count == 1 && Set(arguments[0]) is { } set:
                return Same(method.Name switch { nameof(string.Trim) => "BTRIM", nameof(string.TrimStart) => "LTRIM", _ => "RTRIM" }, set);
            case nameof(string.PadLeft) or nameof(string.PadRight) when arguments[0].Type == typeof(int):
                // LPAD would cut a string that is longer already
                var padded = Same(method.Name == nameof(string.PadLeft) ? "LPAD" : "RPAD", [arguments[0], .. arguments.Skip(1).Select(Text)]);
                return sql.Case([new CaseWhenClause(sql.LessThan(Length(instance), arguments[0]), padded)], instance);
            case nameof(string.Substring):
                var start = sql.Add(arguments[0], sql.Constant(1));
                return arguments.Count == 1 ? Same(Form.From, start) : Same(Form.FromFor, start, arguments[1]);
            case nameof(string.Replace) when arguments.Count == 2:
                return Same("REPLACE", Text(arguments[0]), Text(arguments[1]));
            case nameof(string.IndexOf) when arguments.Count == 1:
                return sql.Subtract(Position(Text(arguments[0])), sql.Constant(1));
            case nameof(string.IndexOf) when arguments.Count == 2 && arguments[1].Type == typeof(int):
                var after = sql.Call(Form.Position, typeof(int), null, Text(arguments[0]), Same(Form.From, sql.Add(arguments[1], sql.Constant(1))));
                return sql.Case([new CaseWhenClause(sql.GreaterThan(after, sql.Constant(0)), sql.Subtract(sql.Add(after, arguments[1]), sql.Constant(1)))], sql.Constant(-1));
            case nameof(string.Contains) or nameof(string.StartsWith) or nameof(string.EndsWith) when arguments.Count == 1 && (arguments[0].Type == typeof(string) || arguments[0].Type == typeof(char)):
                return Match(method.Name, Text(arguments[0]));
            default: return null;
        }

        SqlExpression Same(string function, params SqlExpression[] more) => sql.Call(function, typeof(string), mapping, [instance, .. more]);
        SqlExpression? Set(SqlExpression e) => e is SqlConstantExpression { Value: char[] all } ? all.Length == 0 ? null : sql.Constant(new string(all), mapping) : e.Type == typeof(char) ? Text(e) : null;
        SqlExpression Text(SqlExpression e) => e is SqlConstantExpression { Value: char c } ? sql.Constant(c.ToString(), mapping) : e.Type == typeof(char) ? sql.ApplyDefaultTypeMapping(e)! : sql.ApplyTypeMapping(e, mapping)!;
        SqlExpression Position(SqlExpression pattern) => sql.Call(Form.Position, typeof(int), null, pattern, instance);
        SqlExpression Length(SqlExpression e) => sql.Call("CHAR_LENGTH", typeof(int), null, e);

        SqlExpression Match(string kind, SqlExpression pattern)
        {
            // LIKE with a known pattern can use an index for StartsWith
            if (pattern is SqlConstantExpression { Value: string text })
            {
                var escaped = text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
                var like = sql.Constant((kind == nameof(string.StartsWith) ? "" : "%") + escaped + (kind == nameof(string.EndsWith) ? "" : "%"), mapping);
                return escaped == text ? sql.Like(instance, like) : sql.Like(instance, like, sql.Constant("\\"));
            }
            // Nothing contains null
            var test = kind switch
            {
                nameof(string.Contains) => sql.GreaterThan(Position(pattern), sql.Constant(0)),
                nameof(string.StartsWith) => sql.Equal(Same(Form.FromFor, sql.Constant(1), Length(pattern)), pattern),
                // Before the start, SUBSTRING gives the whole string, which is shorter than the pattern then
                _ => sql.Equal(Same(Form.From, sql.Add(sql.Subtract(Length(instance), Length(pattern)), sql.Constant(1))), pattern)
            };
            return sql.AndAlso(sql.AndAlso(sql.IsNotNull(instance), sql.IsNotNull(pattern)), test);
        }
    }
}

/// <summary>string.Join and string.Concat over the rows of a group.</summary>
internal sealed class DnpStringJoinTranslator(ISqlExpressionFactory sql) : IAggregateMethodCallTranslator
{
    public SqlExpression? Translate(MethodInfo method, EnumerableExpression source, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (method.DeclaringType != typeof(string) || method.Name is not (nameof(string.Join) or nameof(string.Concat)) || source.Selector is not SqlExpression value || value.Type != typeof(string)) return null;
        if (method.Name == nameof(string.Join) && (arguments.Count == 0 || arguments[0].Type != typeof(string))) return null;
        value = sql.ApplyDefaultTypeMapping(value)!;
        var separator = method.Name == nameof(string.Join) ? sql.ApplyTypeMapping(arguments[0], value.TypeMapping)! : sql.Constant("", value.TypeMapping);
        // Join writes nothing for null, while LISTAGG leaves the row out
        value = sql.Coalesce(value, sql.Constant("", value.TypeMapping));
        if (source.Predicate != null) value = sql.Case([new CaseWhenClause(source.Predicate, value)], null);
        if (source.Orderings.Count > 7) return null;
        var order = string.Join(", ", source.Orderings.Select((o, i) => $"{{{i + 2}}}{(o.IsAscending ? "" : " DESC")}"));
        var list = sql.Function($"$LISTAGG({(source.IsDistinct ? "DISTINCT " : "")}{{0}}, {{1}}) WITHIN GROUP (ORDER BY {(order.Length > 0 ? order : "{0}")})",
            [value, separator, .. source.Orderings.Select(o => o.Expression)], true, Enumerable.Repeat(false, source.Orderings.Count + 2), typeof(string), value.TypeMapping);
        return sql.Coalesce(list, sql.Constant("", value.TypeMapping));
    }
}

internal sealed class DnpMathTranslator(ISqlExpressionFactory sql) : IMethodCallTranslator
{
    private static readonly Dictionary<string, string> Functions = new()
    {
        [nameof(Math.Abs)] = "ABS", [nameof(Math.Ceiling)] = "CEILING", [nameof(Math.Floor)] = "FLOOR", [nameof(Math.Sqrt)] = "SQRT", [nameof(Math.Pow)] = "POWER",
        [nameof(Math.Exp)] = "EXP", [nameof(Math.Log10)] = "LOG10", [nameof(Math.Log)] = "LN", [nameof(Math.Truncate)] = "TRUNC", [nameof(Math.Max)] = "GREATEST", [nameof(Math.Min)] = "LEAST",
        [nameof(Math.Sign)] = "SIGN", [nameof(Math.Round)] = "ROUND_HALF_EVEN", [nameof(Math.Sin)] = "SIN", [nameof(Math.Cos)] = "COS", [nameof(Math.Tan)] = "TAN", [nameof(Math.Asin)] = "ASIN",
        [nameof(Math.Sinh)] = "SINH", [nameof(Math.Cosh)] = "COSH", [nameof(Math.Tanh)] = "TANH", [nameof(Math.Log2)] = "$LOG(2, {0})", [nameof(Math.Acos)] = "ACOS", [nameof(Math.Atan)] = "ATAN", [nameof(Math.Atan2)] = "ATAN2"
    };

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (method.Name is nameof(double.DegreesToRadians) or nameof(double.RadiansToDegrees) && (method.DeclaringType == typeof(double) || method.DeclaringType == typeof(float)))
        {
            var factor = method.Name == nameof(double.DegreesToRadians) ? "0.017453292519943295E0" : "57.29577951308232E0";
            return sql.Call(method.ReturnType == typeof(float) ? $"$CAST({{0}} * {factor} AS REAL)" : $"$({{0}} * {factor})", method.ReturnType, null, sql.ApplyDefaultTypeMapping(arguments[0])!);
        }
        if (method.DeclaringType != typeof(Math) && method.DeclaringType != typeof(MathF) && method.DeclaringType != typeof(decimal) || instance != null) return null;
        if (!Functions.TryGetValue(method.Name, out var function)) return null;
        if (method.Name == nameof(Math.Log) && arguments.Count == 2) return sql.Divide(One("LN", arguments[0]), One("LN", arguments[1]));
        if (method.Name == nameof(Math.Round))
        {
            var rest = arguments.Skip(1).ToList();
            if (rest.LastOrDefault() is { } last && last.Type == typeof(MidpointRounding))
            {
                if (last is not SqlConstantExpression { Value: MidpointRounding.ToEven or MidpointRounding.AwayFromZero } mode) return null;
                if (mode.Value is MidpointRounding.AwayFromZero) function = "ROUND";
                rest.RemoveAt(rest.Count - 1);
            }
            var value = sql.ApplyDefaultTypeMapping(arguments[0])!;
            return sql.Call(function, method.ReturnType, value.TypeMapping, [value, .. rest.Select(r => sql.ApplyDefaultTypeMapping(r)!)]);
        }
        var mapping = ExpressionExtensions.InferTypeMapping(arguments.ToArray());
        var args = arguments.Select(a => sql.ApplyTypeMapping(a, mapping)!).ToArray();
        return sql.Call(function, method.ReturnType, method.ReturnType == args[0].Type ? mapping : null, args);

        SqlExpression One(string name, SqlExpression x) => sql.Call(name, typeof(double), null, sql.ApplyDefaultTypeMapping(x)!);
    }
}

internal sealed class DnpConvertTranslator(ISqlExpressionFactory sql) : IMethodCallTranslator
{
    private static readonly HashSet<string> Whole = [nameof(Convert.ToByte), nameof(Convert.ToInt16), nameof(Convert.ToInt32), nameof(Convert.ToInt64)];

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        if (method.DeclaringType != typeof(Convert) || arguments.Count != 1) return null;
        // Convert.ToInt32(object) boxes its argument
        if (arguments[0] is SqlUnaryExpression { OperatorType: System.Linq.Expressions.ExpressionType.Convert } boxed && boxed.Type == typeof(object)) arguments = [boxed.Operand];
        var type = arguments[0].Type.Plain();
        var number = type == typeof(string) || type == typeof(bool) || type.IsPrimitive && type != typeof(char) || type == typeof(decimal);
        if (!number) return null;
        if (Whole.Contains(method.Name))
        {
            // Convert rounds, where CAST would cut off
            var value = type == typeof(decimal) || type == typeof(double) || type == typeof(float) ? sql.Call("ROUND_HALF_EVEN", arguments[0].Type, arguments[0].TypeMapping, arguments[0]) : arguments[0];
            return sql.Convert(value, method.ReturnType);
        }
        return method.Name switch
        {
            nameof(Convert.ToDouble) or nameof(Convert.ToDecimal) => sql.Convert(arguments[0], method.ReturnType),
            nameof(Convert.ToBoolean) when type == typeof(bool) => arguments[0],
            nameof(Convert.ToBoolean) when type != typeof(string) => sql.NotEqual(arguments[0], sql.Constant(System.Convert.ChangeType(0, type))),
            nameof(Convert.ToString) => sql.Print(arguments[0]),
            _ => null
        };
    }
}

internal sealed class DnpDateMethodTranslator(ISqlExpressionFactory sql) : IMethodCallTranslator
{
    private static readonly Dictionary<string, string> Units = new()
    {
        [nameof(DateTime.AddYears)] = "'1' YEAR", [nameof(DateTime.AddMonths)] = "'1' MONTH", [nameof(DateTime.AddDays)] = "'1' DAY", [nameof(DateTime.AddHours)] = "'1' HOUR",
        [nameof(DateTime.AddMinutes)] = "'1' MINUTE", [nameof(DateTime.AddSeconds)] = "'1' SECOND", [nameof(DateTime.AddMilliseconds)] = "'0.001' SECOND", [nameof(DateTime.AddMicroseconds)] = "'0.000001' SECOND"
    };

    private static readonly Dictionary<string, string> Spans = new()
    {
        [nameof(TimeSpan.FromDays)] = "'1' DAY", [nameof(TimeSpan.FromHours)] = "'1' HOUR", [nameof(TimeSpan.FromMinutes)] = "'1' MINUTE", [nameof(TimeSpan.FromSeconds)] = "'1' SECOND",
        [nameof(TimeSpan.FromMilliseconds)] = "'0.001' SECOND"
    };

    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        var type = method.DeclaringType;
        if (instance == null)
        {
            return arguments.Count == 1 ? method.Name switch
            {
                nameof(DateOnly.FromDateTime) when type == typeof(DateOnly) => sql.Call(Form.Cast("DATE"), typeof(DateOnly), null, arguments[0]),
                nameof(TimeOnly.FromDateTime) when type == typeof(TimeOnly) => sql.Call(Form.Cast("TIME(7)"), typeof(TimeOnly), null, arguments[0]),
                nameof(TimeOnly.FromTimeSpan) when type == typeof(TimeOnly) => sql.Call("$CAST(TIME '00:00:00' + {0} AS TIME(7))", typeof(TimeOnly), null, sql.ApplyDefaultTypeMapping(arguments[0])!),
                _ when type == typeof(TimeSpan) && Spans.TryGetValue(method.Name, out var span) => sql.Call($"$({{0}} * INTERVAL {span})", typeof(TimeSpan), null, sql.ApplyDefaultTypeMapping(arguments[0])!),
                _ => null
            } : null;
        }
        if (type == typeof(TimeOnly))
        {
            // ISO SQL goes around midnight here too
            switch (method.Name)
            {
                case nameof(TimeOnly.Add) when arguments.Count == 1: return sql.Call(Form.Plus, instance.Type, instance.TypeMapping, instance, sql.ApplyDefaultTypeMapping(arguments[0])!);
                case nameof(TimeOnly.AddHours) or nameof(TimeOnly.AddMinutes) when arguments.Count == 1: break;
                case nameof(TimeOnly.ToTimeSpan): return sql.Call("$(({0} - TIME '00:00:00') DAY(8) TO SECOND(7))", typeof(TimeSpan), null, instance);
                case nameof(TimeOnly.IsBetween):
                    var time = instance;
                    var (start, end) = (sql.ApplyTypeMapping(arguments[0], instance.TypeMapping)!, sql.ApplyTypeMapping(arguments[1], instance.TypeMapping)!);
                    SqlExpression from = sql.GreaterThanOrEqual(time, start), to = sql.LessThan(time, end);
                    return sql.Case([new CaseWhenClause(sql.LessThanOrEqual(start, end), sql.AndAlso(from, to))], sql.OrElse(from, to));
                default: return null;
            }
        }
        if (type != typeof(DateTime) && type != typeof(DateTimeOffset) && type != typeof(DateOnly) && type != typeof(TimeOnly)) return null;
        if (type == typeof(DateTimeOffset) && arguments.Count == 0 && method.Name is nameof(DateTimeOffset.ToUnixTimeSeconds) or nameof(DateTimeOffset.ToUnixTimeMilliseconds))
        {
            var factor = method.Name == nameof(DateTimeOffset.ToUnixTimeSeconds) ? "" : " * 1000";
            return sql.Call($"$CAST(FLOOR(EXTRACT(SECOND FROM CAST(({{0}} - TIMESTAMP '1970-01-01 00:00:00+00:00') DAY(8) TO SECOND(7) AS INTERVAL SECOND(18, 7))){factor}) AS BIGINT)", typeof(long), null, instance);
        }
        if (arguments.Count == 0 && method.Name == nameof(DateTimeOffset.ToUniversalTime) && type == typeof(DateTimeOffset)) return sql.Call(Form.Utc, instance.Type, instance.TypeMapping, instance);
        if (method.Name == nameof(DateOnly.ToDateTime) && arguments.Count == 1)
            return sql.Call("$(CAST({0} AS TIMESTAMP(7)) + ({1} - TIME '00:00:00') HOUR TO SECOND(7))", typeof(DateTime), null, instance, sql.ApplyDefaultTypeMapping(arguments[0])!);
        if (arguments.Count != 1 || !Units.TryGetValue(method.Name, out var unit)) return null;
        return sql.Call(Form.Add(unit), instance.Type, instance.TypeMapping, instance, sql.ApplyDefaultTypeMapping(arguments[0])!);
    }
}

internal sealed class DnpMemberTranslator(ISqlExpressionFactory sql) : IMemberTranslator
{
    private static readonly Dictionary<string, string> Parts = new()
    {
        [nameof(DateTime.Year)] = "YEAR", [nameof(DateTime.Month)] = "MONTH", [nameof(DateTime.Day)] = "DAY", [nameof(DateTime.Hour)] = "HOUR", [nameof(DateTime.Minute)] = "MINUTE",
        [nameof(DateTime.DayOfYear)] = "DAY_OF_YEAR"
    };

    private static readonly Dictionary<string, string> SpanParts = new()
    {
        [nameof(TimeSpan.Days)] = "DAY", [nameof(TimeSpan.Hours)] = "HOUR", [nameof(TimeSpan.Minutes)] = "MINUTE"
    };

    private static readonly Dictionary<string, double> Totals = new()
    {
        [nameof(TimeSpan.TotalDays)] = 86_400, [nameof(TimeSpan.TotalHours)] = 3_600, [nameof(TimeSpan.TotalMinutes)] = 60, [nameof(TimeSpan.TotalSeconds)] = 1, [nameof(TimeSpan.TotalMilliseconds)] = 0.001
    };

    private const string Midnight = "CAST(CAST({0} AS DATE) AS TIMESTAMP(7))";

    public SqlExpression? Translate(SqlExpression? instance, MemberInfo member, Type returnType, IDiagnosticsLogger<DbLoggerCategory.Query> logger)
    {
        var type = member.DeclaringType;
        if (type == typeof(string) && member.Name == nameof(string.Length) && instance != null) return sql.Call("CHAR_LENGTH", returnType, null, instance);
        if (type == typeof(TimeSpan) && instance != null)
        {
            if (SpanParts.TryGetValue(member.Name, out var field)) return sql.Call(Form.Extract(field), returnType, null, instance);
            // As one field, the interval is a number of seconds
            const string seconds = "EXTRACT(SECOND FROM CAST({0} AS INTERVAL SECOND(18, 7)))";
            if (Totals.TryGetValue(member.Name, out var factor)) return sql.Divide(sql.Call($"$CAST({seconds} AS DOUBLE PRECISION)", typeof(double), null, instance), sql.Constant(factor));
            return member.Name == nameof(TimeSpan.Seconds) ? sql.Call("$CAST(EXTRACT(SECOND FROM {0}) AS INTEGER)", returnType, null, instance) : Fraction(member.Name, returnType, instance);
        }
        if (type != typeof(DateTime) && type != typeof(DateTimeOffset) && type != typeof(DateOnly) && type != typeof(TimeOnly)) return null;

        if (instance == null)
        {
            return member.Name switch
            {
                nameof(DateTime.UtcNow) => sql.Fragment(type == typeof(DateTime) ? "CAST(CURRENT_TIMESTAMP(7) AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE AS TIMESTAMP(7))" : "(CURRENT_TIMESTAMP(7) AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE)", returnType),
                nameof(DateTime.Now) => sql.Fragment(type == typeof(DateTime) ? "LOCALTIMESTAMP(7)" : "(CURRENT_TIMESTAMP(7) AT LOCAL)", returnType),
                nameof(DateTime.Today) => sql.Fragment("CAST(CURRENT_DATE AS TIMESTAMP(7))", returnType),
                _ => null
            };
        }
        if (Parts.TryGetValue(member.Name, out var part)) return sql.Call(Form.Extract(part), returnType, null, instance);
        return member.Name switch
        {
            nameof(DateTime.Second) => sql.Call("$CAST(EXTRACT(SECOND FROM {0}) AS INTEGER)", returnType, null, instance),
            nameof(DateTime.DayOfWeek) => sql.Convert(sql.Modulo(sql.Call(Form.Extract("ISO_DAY_OF_WEEK"), typeof(int), null, instance), sql.Constant(7)), returnType),
            nameof(DateTime.Date) => sql.Call("$" + Midnight, returnType, null, instance),
            nameof(DateTime.TimeOfDay) => sql.Call($"$((CAST({{0}} AS TIMESTAMP(7)) - {Midnight}) DAY(8) TO SECOND(7))", returnType, null, instance),
            nameof(DateOnly.DayNumber) when type == typeof(DateOnly) => sql.Call("$EXTRACT(DAY FROM ({0} - DATE '0001-01-01') DAY(7))", returnType, null, instance),
            nameof(DateTimeOffset.DateTime) when type == typeof(DateTimeOffset) => sql.Call(Form.Cast("TIMESTAMP(7)"), returnType, null, instance),
            nameof(DateTimeOffset.UtcDateTime) => sql.Call(Form.Cast("TIMESTAMP(7)"), returnType, null, sql.Call(Form.Utc, instance.Type, instance.TypeMapping, instance)),
            _ => Fraction(member.Name, returnType, instance)
        };
    }

    // CAST cuts off what is smaller
    private SqlExpression? Fraction(string name, Type type, SqlExpression instance)
    {
        var factor = name.TrimEnd('s') switch { nameof(DateTime.Millisecond) => "1000", nameof(DateTime.Microsecond) => "1000000", nameof(DateTime.Nanosecond) => "1000000000", _ => null };
        return factor == null ? null : sql.Call($"$CAST(MOD(EXTRACT(SECOND FROM {{0}}) * {factor}, 1000) AS INTEGER)", type, null, instance);
    }
}

/// <summary>Contains with a known byte. ISO SQL has nothing that turns a number into a byte.</summary>
internal sealed class DnpBinaryTranslator(ISqlExpressionFactory sql) : IMethodCallTranslator
{
    public SqlExpression? Translate(SqlExpression? instance, MethodInfo method, IReadOnlyList<SqlExpression> arguments, IDiagnosticsLogger<DbLoggerCategory.Query> logger) =>
        method.DeclaringType == typeof(Enumerable) && method.Name == nameof(Enumerable.Contains) && arguments.Count == 2 && arguments[0].Type == typeof(byte[]) && arguments[1] is SqlConstantExpression { Value: byte b }
            ? sql.GreaterThan(sql.Call(Form.Position, typeof(int), null, sql.Constant(new[] { b }), arguments[0]), sql.Constant(0))
            : null;
}
