using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Query;

public sealed class DnpQuerySqlGeneratorFactory(QuerySqlGeneratorDependencies dependencies) : IQuerySqlGeneratorFactory
{
    public QuerySqlGenerator Create() => new DnpQuerySqlGenerator(dependencies);
}

/// <summary>
/// What ISO SQL writes differently from a function call, as a function with a name that cannot be one. <c>{0}</c> stands for the first
/// argument and so on.
/// </summary>
internal static class Form
{
    public const string Mark = "$";

    public const string
        Position = "$POSITION({0} IN {1})", From = "$SUBSTRING({0} FROM {1})", FromFor = "$SUBSTRING({0} FROM {1} FOR {2})", Between = "$(({0} - {1}) DAY(8) TO SECOND(7))",
        Plus = "$({0} + {1})", Minus = "$({0} - {1})", Utc = "$({0} AT TIME ZONE INTERVAL '0:00' HOUR TO MINUTE)", Days = "$(({0} - DATE '0001-01-01') DAY(7))";

    /// <summary>TimeOnly subtraction goes around midnight.</summary>
    public const string TimeBetween = "$CAST(CASE WHEN {0} >= {1} THEN ({0} - {1}) HOUR TO SECOND(7) ELSE ({0} - {1}) HOUR TO SECOND(7) + INTERVAL '24' HOUR END AS INTERVAL DAY(8) TO SECOND(7))";

    public static string Extract(string field) => $"$EXTRACT({field} FROM {{0}})";
    public static string Add(string interval) => $"$({{0}} + {{1}} * INTERVAL {interval})";
    public static string Cast(string type) => $"$CAST({{0}} AS {type})";
}

public sealed class DnpQuerySqlGenerator(QuerySqlGeneratorDependencies dependencies) : QuerySqlGenerator(dependencies)
{
    protected override string GetOperator(SqlBinaryExpression binary) =>
        binary.OperatorType == ExpressionType.Add && binary.Type == typeof(string) ? " || " : base.GetOperator(binary);

    private static bool IsBool(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(bool);

    protected override Expression VisitSqlFunction(SqlFunctionExpression function)
    {
        if (!function.Name.StartsWith(Form.Mark)) return base.VisitSqlFunction(function);
        var form = function.Name.AsSpan(1);
        while (form.IndexOf('{') is >= 0 and var i)
        {
            Sql.Append(form[..i].ToString());
            Visit(function.Arguments![form[i + 1] - '0']);
            form = form[(i + 3)..];
        }
        Sql.Append(form.ToString());
        return function;
    }

    protected override Expression VisitSqlBinary(SqlBinaryExpression binary)
    {
        var isBool = IsBool(binary.Type);
        switch (binary.OperatorType)
        {
            case ExpressionType.Modulo: return Call("MOD");
            case ExpressionType.And when !isBool: return Call("BITAND");
            case ExpressionType.Or when !isBool: return Call("BITOR");
            case ExpressionType.ExclusiveOr when !isBool: return Call("BITXOR");
            case ExpressionType.And: return Infix(" AND ");
            case ExpressionType.Or: return Infix(" OR ");
            case ExpressionType.ExclusiveOr: return Infix(" <> ");
            default: return base.VisitSqlBinary(binary);
        }

        Expression Call(string function)
        {
            Sql.Append(function).Append("(");
            Visit(binary.Left);
            Sql.Append(", ");
            Visit(binary.Right);
            Sql.Append(")");
            return binary;
        }

        Expression Infix(string op)
        {
            Sql.Append("((");
            Visit(binary.Left);
            Sql.Append(")").Append(op).Append("(");
            Visit(binary.Right);
            Sql.Append("))");
            return binary;
        }
    }

    protected override Expression VisitSqlUnary(SqlUnaryExpression unary)
    {
        switch (unary.OperatorType)
        {
            case ExpressionType.Not or ExpressionType.OnesComplement when !IsBool(unary.Type):
                Sql.Append("BITNOT(");
                Visit(unary.Operand);
                Sql.Append(")");
                return unary;
            // ISO SQL has no cast between these
            case ExpressionType.Convert when IsBool(unary.Operand.Type) && !IsBool(unary.Type) && unary.Type != typeof(string) && unary.Type != typeof(object):
                Sql.Append("CAST(CASE ");
                Visit(unary.Operand);
                Sql.Append(" WHEN TRUE THEN 1 WHEN FALSE THEN 0 END AS ").Append(Target(unary)).Append(")");
                return unary;
            // The usual NUMERIC(18,2) would round, which a cast in C# does not
            case ExpressionType.Convert when Nullable.GetUnderlyingType(unary.Type) == typeof(decimal) || unary.Type == typeof(decimal):
                Sql.Append("CAST(");
                Visit(unary.Operand);
                Sql.Append(" AS ").Append(Target(unary)).Append(")");
                return unary;
            default: return base.VisitSqlUnary(unary);
        }
    }

    private static string Target(SqlExpression e) => e.TypeMapping!.ClrType == typeof(decimal) ? "DECFLOAT" : e.TypeMapping.StoreType;

    protected override Expression VisitProjection(ProjectionExpression projection)
    {
        // A parameter that is NULL has no type of its own
        if (projection.Expression is not SqlParameterExpression { TypeMapping: not null } parameter) return base.VisitProjection(projection);
        Sql.Append("CAST(");
        Visit(parameter);
        Sql.Append(" AS ").Append(Target(parameter)).Append(")");
        if (projection.Alias.Length > 0) Sql.Append(AliasSeparator).Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(projection.Alias));
        return projection;
    }

    protected override Expression VisitCrossApply(CrossApplyExpression apply)
    {
        Sql.Append(apply.Table is not TableExpression ? "CROSS JOIN LATERAL " : "CROSS JOIN ");
        Visit(apply.Table);
        return apply;
    }

    protected override Expression VisitOuterApply(OuterApplyExpression apply)
    {
        Sql.Append(apply.Table is not TableExpression ? "LEFT JOIN LATERAL " : "LEFT JOIN ");
        Visit(apply.Table);
        Sql.Append(" ON TRUE");
        return apply;
    }

    protected override Expression VisitCollate(CollateExpression collate) => throw new NotSupportedException("DnPDB has no collations. Strings compare by their characters; use ToUpper() on both sides to ignore case.");

    /// <summary>ISO SQL has no UPDATE ... FROM. With other tables involved, MERGE takes the keys and new values from the whole query.</summary>
    protected override Expression VisitUpdate(UpdateExpression update)
    {
        var select = update.SelectExpression;
        if (select is { Tables.Count: 1, Offset: null, Limit: null, Having: null, Orderings.Count: 0, GroupBy.Count: 0, IsDistinct: false }) return base.VisitUpdate(update);
        var keys = (update.Table.Table as Microsoft.EntityFrameworkCore.Metadata.ITable)?.PrimaryKey?.Columns
            ?? throw new InvalidOperationException($"ExecuteUpdate with other tables needs a primary key on {update.Table.Name}.");
        var name = Dependencies.SqlGenerationHelper;
        string Quote(string s) => name.DelimitIdentifier(s);

        // The query may find a row several times, which is fine as long as the new values are the same
        var projections = keys.Select((k, i) => new ProjectionExpression(new ColumnExpression(k.Name, update.Table.Alias!, k.ProviderClrType, k.StoreTypeMapping, k.IsNullable), "k" + i))
            .Concat(update.ColumnValueSetters.Select((s, i) => new ProjectionExpression(s.Value, "v" + i))).ToList();
        Sql.Append("MERGE INTO ");
        Visit(update.Table);
        Sql.AppendLine().Append("USING (SELECT DISTINCT * FROM (");
        using (Sql.Indent())
        {
            Sql.AppendLine();
            Visit(select.Update(select.Tables, select.Predicate, select.GroupBy, select.Having, projections, select.Orderings, select.Offset, select.Limit));
        }
        Sql.AppendLine().Append(") AS ").Append(Quote("rows")).Append(") AS ").Append(Quote("new")).AppendLine().Append("ON ")
            .Append(string.Join(" AND ", keys.Select((k, i) => $"{Quote(update.Table.Alias!)}.{Quote(k.Name)} = {Quote("new")}.{Quote("k" + i)}")))
            .AppendLine().Append("WHEN MATCHED THEN UPDATE SET ")
            .Append(string.Join(", ", update.ColumnValueSetters.Select((s, i) => $"{Quote(s.Column.Name)} = {Quote("new")}.{Quote("v" + i)}")));
        return update;
    }
}
