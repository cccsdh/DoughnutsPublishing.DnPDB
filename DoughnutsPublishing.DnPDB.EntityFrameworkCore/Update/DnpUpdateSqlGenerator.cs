using System.Text;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Update;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Update;

/// <summary>
/// INSERT, UPDATE and DELETE for SaveChanges. ISO SQL has no RETURNING; it selects from the change instead:
/// <c>SELECT ... FROM FINAL TABLE (INSERT ...)</c>.
/// </summary>
public sealed class DnpUpdateSqlGenerator(UpdateSqlGeneratorDependencies dependencies, DnpSingletonOptions options) : UpdateSqlGenerator(dependencies)
{
    public override ResultSetMapping AppendInsertOperation(StringBuilder sql, IReadOnlyModificationCommand command, int commandPosition, out bool requiresTransaction)
    {
        requiresTransaction = false;
        if (options.Firebird) return base.AppendInsertReturningOperation(sql, command, commandPosition, out requiresTransaction);
        var writes = command.ColumnModifications.Where(c => c.IsWrite).ToList();
        var reads = command.ColumnModifications.Where(c => c.IsRead).ToList();
        if (reads.Count > 0) AppendSelect(sql, reads, "FINAL");
        // Nor has Oracle, where one column gets its default by name
        if (writes.Count == 0 && options.Oracle && command.ColumnModifications is [var any, ..])
        {
            AppendInsertCommandHeader(sql, command.TableName, command.Schema, [any]);
            sql.Append(" VALUES (DEFAULT)");
            return End(sql, reads.Count > 0 ? ResultSetMapping.LastInResultSet : ResultSetMapping.NoResults);
        }
        AppendInsertCommandHeader(sql, command.TableName, command.Schema, writes);
        // MySQL has no DEFAULT VALUES
        if (writes.Count == 0 && options.MySql) sql.Append(" () VALUES ()");
        else
        {
            AppendValuesHeader(sql, writes);
            AppendValues(sql, command.TableName, command.Schema, writes);
        }
        return End(sql, reads.Count > 0 ? ResultSetMapping.LastInResultSet : ResultSetMapping.NoResults);
    }

    public override ResultSetMapping AppendUpdateOperation(StringBuilder sql, IReadOnlyModificationCommand command, int commandPosition, out bool requiresTransaction)
    {
        requiresTransaction = false;
        if (options.Firebird) return base.AppendUpdateReturningOperation(sql, command, commandPosition, out requiresTransaction);
        var reads = command.ColumnModifications.Where(c => c.IsRead).ToList();
        AppendSelect(sql, reads, "FINAL");
        AppendUpdateCommandHeader(sql, command.TableName, command.Schema, command.ColumnModifications.Where(c => c.IsWrite).ToList());
        AppendWhereClause(sql, command.ColumnModifications.Where(c => c.IsCondition).ToList());
        return End(sql, reads.Count > 0 ? ResultSetMapping.LastInResultSet : ResultSetMapping.LastInResultSet | ResultSetMapping.ResultSetWithRowsAffectedOnly);
    }

    public override ResultSetMapping AppendDeleteOperation(StringBuilder sql, IReadOnlyModificationCommand command, int commandPosition, out bool requiresTransaction)
    {
        requiresTransaction = false;
        if (options.Firebird) return base.AppendDeleteReturningOperation(sql, command, commandPosition, out requiresTransaction);
        AppendSelect(sql, [], "OLD");
        AppendDeleteCommandHeader(sql, command.TableName, command.Schema);
        AppendWhereClause(sql, command.ColumnModifications.Where(c => c.IsCondition).ToList());
        return End(sql, ResultSetMapping.LastInResultSet | ResultSetMapping.ResultSetWithRowsAffectedOnly);
    }

    public override void AppendNextSequenceValueOperation(StringBuilder sql, string name, string? schema)
    {
        if (options.Oracle) { sql.Append("SELECT "); AppendObtainNextSequenceValueOperation(sql, name, schema); sql.Append(" FROM DUAL"); return; }
        if (options.Firebird) { sql.Append("SELECT "); AppendObtainNextSequenceValueOperation(sql, name, schema); sql.Append(" FROM RDB$DATABASE"); return; }
        sql.Append("VALUES ");
        AppendObtainNextSequenceValueOperation(sql, name, schema);
    }

    public override void AppendObtainNextSequenceValueOperation(StringBuilder sql, string name, string? schema)
    {
        if (options.Oracle) { SqlGenerationHelper.DelimitIdentifier(sql, name, schema); sql.Append(".NEXTVAL"); }
        else base.AppendObtainNextSequenceValueOperation(sql, name, schema);
    }

    // Without columns to read, the number of changed rows
    private void AppendSelect(StringBuilder sql, IReadOnlyList<IColumnModification> reads, string rows) =>
        sql.Append("SELECT ")
            .Append(reads.Count == 0 ? "COUNT(*)" : string.Join(", ", reads.Select(r => SqlGenerationHelper.DelimitIdentifier(r.ColumnName))))
            .Append(" FROM ").Append(rows).Append(" TABLE (");

    // A result set means that the statement was wrapped
    private static ResultSetMapping End(StringBuilder sql, ResultSetMapping mapping)
    {
        if (mapping != ResultSetMapping.NoResults) sql.Append(')');
        sql.AppendLine(";");
        return mapping;
    }
}

/// <summary>
/// One command at a time. There is no round trip to save within a process, and the same text again finds its plan ready, which a longer
/// text with many commands would not.
/// </summary>
public sealed class DnpModificationCommandBatchFactory(ModificationCommandBatchFactoryDependencies dependencies) : IModificationCommandBatchFactory
{
    public ModificationCommandBatch Create() => new SingularModificationCommandBatch(dependencies);
}
