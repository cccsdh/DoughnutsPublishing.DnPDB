using System.Data.Common;

namespace DoughnutsPublishing.DnPDB;

/// <summary>An error in a statement or its execution, with the ISO SQLSTATE that says which.</summary>
public sealed class DnpDbException : DbException
{
    internal DnpDbException(string sqlState, string message, int position = -1, Exception? inner = null) : base(message, inner)
    {
        SqlState = sqlState;
        Position = position;
    }

    private bool _located;

    public override string SqlState { get; }

    /// <summary>Where in the command text the error is, counted from 0, or -1 when it has no place.</summary>
    public int Position { get; }

    /// <summary>Whether the same work may succeed when it is tried again: after waiting for another writer, a conflict with one, or losing the server.</summary>
    public override bool IsTransient => SqlState is "HYT00" or "40001" or "08001" or "08003" or "08006";

    /// <summary>The same error with the line and column in its message.</summary>
    internal DnpDbException Locate(string sql)
    {
        if (_located || Position < 0 || Position > sql.Length) return this;
        var before = sql.AsSpan(0, Position);
        var line = before.Count('\n') + 1;
        var column = Position - before.LastIndexOf('\n');
        return new DnpDbException(SqlState, $"{Message} (line {line}, column {column})", Position, this) { _located = true };
    }
}
