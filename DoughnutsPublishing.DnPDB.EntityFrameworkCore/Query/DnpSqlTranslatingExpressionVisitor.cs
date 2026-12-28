using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Query;

public sealed class DnpSqlTranslatingExpressionVisitorFactory(RelationalSqlTranslatingExpressionVisitorDependencies dependencies)
    : IRelationalSqlTranslatingExpressionVisitorFactory
{
    public RelationalSqlTranslatingExpressionVisitor Create(QueryCompilationContext context, QueryableMethodTranslatingExpressionVisitor visitor) =>
        new DnpSqlTranslatingExpressionVisitor(dependencies, context, visitor);
}

public sealed class DnpSqlTranslatingExpressionVisitor(RelationalSqlTranslatingExpressionVisitorDependencies dependencies, QueryCompilationContext context,
    QueryableMethodTranslatingExpressionVisitor visitor) : RelationalSqlTranslatingExpressionVisitor(dependencies, context, visitor)
{
    protected override Expression VisitBinary(BinaryExpression binary)
    {
        if (binary.NodeType is ExpressionType.LeftShift or ExpressionType.RightShift)
        {
            if (Visit(binary.Left) is not SqlExpression number || Visit(binary.Right) is not SqlExpression bits) return QueryCompilationContext.NotTranslatedExpression;
            var type = Plain(binary.Type) == typeof(long) ? "BIGINT" : Plain(binary.Type) == typeof(int) ? "INTEGER" : null;
            if (type == null) return QueryCompilationContext.NotTranslatedExpression;
            var form = binary.NodeType == ExpressionType.LeftShift ? $"$CAST({{0}} * CAST(POWER(2, {{1}}) AS BIGINT) AS {type})" : $"$CAST(FLOOR(CAST({{0}} AS DECFLOAT) / CAST(POWER(2, {{1}}) AS BIGINT)) AS {type})";
            return Dependencies.SqlExpressionFactory.Call(form, binary.Type, null, Dependencies.SqlExpressionFactory.ApplyDefaultTypeMapping(number)!, Dependencies.SqlExpressionFactory.ApplyDefaultTypeMapping(bits)!);
        }
        // EF gives arithmetic the type of its left side, which is wrong for date - date
        if (binary.NodeType is not (ExpressionType.Add or ExpressionType.Subtract) || !IsTime(binary.Left.Type)) return base.VisitBinary(binary);
        if (Visit(binary.Left) is not SqlExpression left || Visit(binary.Right) is not SqlExpression right) return QueryCompilationContext.NotTranslatedExpression;
        var sql = Dependencies.SqlExpressionFactory;
        var types = Dependencies.TypeMappingSource;
        var difference = Plain(binary.Type) == typeof(TimeSpan) && Plain(binary.Left.Type) != typeof(TimeSpan);
        if (difference)
        {
            var mapping = ExpressionExtensions.InferTypeMapping(left, right) ?? types.FindMapping(Plain(binary.Left.Type));
            return sql.Call(Plain(binary.Left.Type) == typeof(TimeOnly) ? Form.TimeBetween : Form.Between, binary.Type, types.FindMapping(typeof(TimeSpan)), sql.ApplyTypeMapping(left, mapping)!, sql.ApplyTypeMapping(right, mapping)!);
        }
        left = sql.ApplyDefaultTypeMapping(left)!;
        right = sql.ApplyTypeMapping(right, right.TypeMapping ?? types.FindMapping(typeof(TimeSpan)))!;
        return sql.Call(binary.NodeType == ExpressionType.Add ? Form.Plus : Form.Minus, binary.Type, left.TypeMapping, left, right);
    }

    protected override Expression VisitUnary(UnaryExpression unary) =>
        unary.NodeType == ExpressionType.ArrayLength && unary.Operand.Type == typeof(byte[]) && Visit(unary.Operand) is SqlExpression bytes
            ? Dependencies.SqlExpressionFactory.Call("OCTET_LENGTH", typeof(int), null, bytes)
            : base.VisitUnary(unary);

    protected override Expression VisitMethodCall(MethodCallExpression call)
    {
        // string.Join(", ", a, b)
        if (call.Method.DeclaringType != typeof(string) || call.Method.Name != nameof(string.Join) || call.Arguments is not [{ } first, NewArrayExpression { Expressions: { Count: > 0 } values }]
            || first.Type != typeof(string) || values.Any(v => v.Type != typeof(string))) return base.VisitMethodCall(call);
        var sql = Dependencies.SqlExpressionFactory;
        if (Visit(first) is not SqlExpression separator) return QueryCompilationContext.NotTranslatedExpression;
        SqlExpression? result = null;
        foreach (var value in values)
        {
            if (Visit(value) is not SqlExpression part) return QueryCompilationContext.NotTranslatedExpression;
            part = sql.Coalesce(sql.ApplyDefaultTypeMapping(part)!, sql.Constant(""));
            result = result == null ? part : sql.Add(sql.Add(result, sql.Coalesce(sql.ApplyDefaultTypeMapping(separator)!, sql.Constant(""))), part);
        }
        return result!;
    }

    public override SqlExpression? GenerateGreatest(IReadOnlyList<SqlExpression> expressions, Type resultType) => Extreme("GREATEST", expressions, resultType);
    public override SqlExpression? GenerateLeast(IReadOnlyList<SqlExpression> expressions, Type resultType) => Extreme("LEAST", expressions, resultType);

    // With NULL among them the result is NULL, while .NET leaves nulls out
    private SqlExpression? Extreme(string function, IReadOnlyList<SqlExpression> all, Type type)
    {
        if (Nullable.GetUnderlyingType(type) != null || !type.IsValueType) return null;
        var mapping = ExpressionExtensions.InferTypeMapping([.. all]) ?? Dependencies.TypeMappingSource.FindMapping(type);
        return Dependencies.SqlExpressionFactory.Call(function, type, mapping, [.. all.Select(e => Dependencies.SqlExpressionFactory.ApplyTypeMapping(e, mapping)!)]);
    }

    private static Type Plain(Type type) => Nullable.GetUnderlyingType(type) ?? type;
    private static bool IsTime(Type type) => Plain(type) is var t && (t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeOnly) || t == typeof(TimeSpan));
}
