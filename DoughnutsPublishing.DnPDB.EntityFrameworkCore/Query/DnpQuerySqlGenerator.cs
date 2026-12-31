using System.Linq.Expressions;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Query;

public sealed class DnpQuerySqlGeneratorFactory(QuerySqlGeneratorDependencies dependencies, DnpSingletonOptions options) : IQuerySqlGeneratorFactory
{
    public QuerySqlGenerator Create() => new DnpQuerySqlGenerator(dependencies, options);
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

public sealed class DnpQuerySqlGenerator(QuerySqlGeneratorDependencies dependencies, DnpSingletonOptions options) : QuerySqlGenerator(dependencies)
{
    protected override string GetOperator(SqlBinaryExpression binary) =>
        binary.OperatorType == ExpressionType.Add && binary.Type == typeof(string) ? " || " : base.GetOperator(binary);

    private readonly bool _mySql = options.MySql;

    private static bool IsBool(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(bool);

    protected override Expression VisitSqlFunction(SqlFunctionExpression function)
    {
        var name = _mySql ? MySqlForms.Of(function) : function.Name;
        if (!name.StartsWith(Form.Mark)) return base.VisitSqlFunction(name == function.Name ? function : new SqlFunctionExpression(name, function.Arguments ?? [], function.IsNullable, function.ArgumentsPropagateNullability ?? [], function.Type, function.TypeMapping));
        var form = name.AsSpan(1);
        while (form.IndexOf('{') is >= 0 and var i)
        {
            Sql.Append(form[..i].ToString());
            // The form can have operators around it
            var argument = function.Arguments![form[i + 1] - '0'];
            if (argument is SqlBinaryExpression) Sql.Append("(");
            Visit(argument);
            if (argument is SqlBinaryExpression) Sql.Append(")");
            form = form[(i + 3)..];
        }
        Sql.Append(form.ToString());
        return function;
    }

    protected override Expression VisitSqlBinary(SqlBinaryExpression binary)
    {
        var isBool = IsBool(binary.Type);
        if (_mySql && !isBool && MySqlBinary(binary)) return binary;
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

    // || means OR there, / gives a fraction, and operators on bits give a number without a sign
    private bool MySqlBinary(SqlBinaryExpression binary)
    {
        var type = Nullable.GetUnderlyingType(binary.Type) ?? binary.Type;
        switch (binary.OperatorType)
        {
            case ExpressionType.Add when type == typeof(string):
                Sql.Append("CONCAT(");
                Parts(binary, true);
                Sql.Append(")");
                return true;
            case ExpressionType.Divide when IsWhole(type): Write("(", " DIV ", ")"); return true;
            case ExpressionType.And: Bits(" & "); return true;
            case ExpressionType.Or: Bits(" | "); return true;
            case ExpressionType.ExclusiveOr: Bits(" ^ "); return true;
            default: return false;
        }

        void Parts(SqlExpression e, bool first)
        {
            if (e is SqlBinaryExpression { OperatorType: ExpressionType.Add } add && add.Type == typeof(string)) { Parts(add.Left, first); Parts(add.Right, false); return; }
            if (!first) Sql.Append(", ");
            Visit(e);
        }

        void Bits(string op) => Write("CAST((", op, $") AS {(IsUnsigned(type) ? "UNSIGNED" : "SIGNED")})");

        void Write(string start, string op, string end)
        {
            Sql.Append(start).Append("(");
            Visit(binary.Left);
            Sql.Append(")").Append(op).Append("(");
            Visit(binary.Right);
            Sql.Append(")").Append(end);
        }
    }

    private static bool IsUnsigned(Type t) => t == typeof(byte) || t == typeof(ushort) || t == typeof(uint) || t == typeof(ulong);
    private static bool IsWhole(Type t) => IsUnsigned(t) || t == typeof(sbyte) || t == typeof(short) || t == typeof(int) || t == typeof(long);

    private bool MySqlUnary(SqlUnaryExpression unary)
    {
        var (from, to) = (Nullable.GetUnderlyingType(unary.Operand.Type) ?? unary.Operand.Type, Nullable.GetUnderlyingType(unary.Type) ?? unary.Type);
        switch (unary.OperatorType)
        {
            case ExpressionType.Not or ExpressionType.OnesComplement when to != typeof(bool): return Write("CAST(~(", $") AS {(IsUnsigned(to) ? "UNSIGNED" : "SIGNED")})");
            case ExpressionType.Convert when to == typeof(bool): return Write("((", ") <> 0)");
            // CAST rounds there, which one in C# does not
            case ExpressionType.Convert when unary.TypeMapping != null && IsWhole(to) && (from == typeof(decimal) || from == typeof(double) || from == typeof(float)): return Write("CAST(TRUNCATE(", $", 0) AS {MySqlTypes.InCast(unary.TypeMapping)})");
            case ExpressionType.Convert when unary.TypeMapping != null: return Write("CAST(", $" AS {MySqlTypes.InCast(unary.TypeMapping)})");
            default: return false;
        }

        bool Write(string start, string end)
        {
            Sql.Append(start);
            Visit(unary.Operand);
            Sql.Append(end);
            return true;
        }
    }

    protected override Expression VisitSqlFragment(SqlFragmentExpression fragment) => base.VisitSqlFragment(_mySql ? new SqlFragmentExpression(MySqlForms.Of(fragment)) : fragment);

    protected override Expression VisitSqlUnary(SqlUnaryExpression unary)
    {
        if (_mySql && MySqlUnary(unary)) return unary;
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
        Sql.Append(" AS ").Append(_mySql ? MySqlTypes.InCast(parameter.TypeMapping!) : Target(parameter)).Append(")");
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

    private TableExpression? _target;

    protected override Expression VisitDelete(DeleteExpression delete)
    {
        _target = delete.Table;
        return base.VisitDelete(delete);
    }

    protected override Expression VisitTable(TableExpression table)
    {
        // MySQL changes no table that a subquery reads, but a query in FROM is made before
        if (!_mySql || _target == null || table.Alias == _target.Alias || table.Name != _target.Name || table.Schema != _target.Schema) return base.VisitTable(table);
        Sql.Append("(SELECT * FROM ").Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(table.Name, table.Schema)).Append(")").Append(AliasSeparator).Append(Dependencies.SqlGenerationHelper.DelimitIdentifier(table.Alias));
        return table;
    }

    protected override void GenerateLimitOffset(SelectExpression select)
    {
        if (!_mySql) { base.GenerateLimitOffset(select); return; }
        if (select.Limit == null && select.Offset == null) return;
        Sql.AppendLine().Append("LIMIT ");
        // OFFSET cannot stand alone
        if (select.Limit == null) Sql.Append("18446744073709551615");
        else Visit(select.Limit);
        if (select.Offset == null) return;
        Sql.Append(" OFFSET ");
        Visit(select.Offset);
    }

    protected override Expression VisitCollate(CollateExpression collate) => _mySql ? base.VisitCollate(collate) : throw new NotSupportedException("DnPDB has no collations. Strings compare by their characters; use ToUpper() on both sides to ignore case.");

    /// <summary>ISO SQL has no UPDATE ... FROM. With other tables involved, MERGE takes the keys and new values from the whole query.</summary>
    protected override Expression VisitUpdate(UpdateExpression update)
    {
        var select = update.SelectExpression;
        if (select is { Tables.Count: 1, Offset: null, Limit: null, Having: null, Orderings.Count: 0, GroupBy.Count: 0, IsDistinct: false })
        {
            _target = update.Table;
            return base.VisitUpdate(update);
        }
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
