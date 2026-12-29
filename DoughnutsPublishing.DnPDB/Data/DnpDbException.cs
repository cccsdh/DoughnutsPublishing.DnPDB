using System.Data.Common;
using DoughnutsPublishing.DnPDB.Engine;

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
    private int _number;

    /// <summary>The number that SQL Server has for this error, or the one that THROW gave.</summary>
    public int Number => _number != 0 ? _number : SqlServerErrors.NumberOf(this);
    internal int Severity { get; private init; } = 16;
    /// <summary>What ERROR_STATE gives, which has nothing to do with <see cref="SqlState"/>.</summary>
    internal int Condition { get; private init; } = 1;
    /// <summary>Whether RAISERROR made it, which does not end a batch.</summary>
    internal bool IsRaised { get; private init; }
    /// <summary>Whether the statements after the one that failed are not to run.</summary>
    internal bool EndsBatch { get; set; }
    /// <summary>Where a batch or procedure failed.</summary>
    internal int Line { get; private set; }
    internal string? Procedure { get; private set; }
    /// <summary>In which level of procedures a statement could not be compiled, because TRY at the same level does not catch that.</summary>
    internal int Depth { get; set; } = -1;

    internal static DnpDbException Raised(int number, string message, int severity, int condition, bool goesOn) => new("42000", message) { _number = number, Severity = severity, Condition = condition, IsRaised = goesOn };
    internal DnpDbException As(int number) { _number = number; return this; }
    internal DnpDbException With(string message) => Copy(message, false);
    internal static DnpDbException Remote(string state, string message, int position, int number, bool ends) => new(state, message, position) { _number = number, EndsBatch = ends };
    /// <summary>For THROW, which ends the batch whatever the error did.</summary>
    internal DnpDbException Again() => Copy(Message, false);
    private DnpDbException Copy(string message, bool raised) => new(SqlState, message, -1, this) { _number = Number, Severity = Severity, Condition = Condition, Line = Line, Procedure = Procedure, IsRaised = raised, EndsBatch = true };
    /// <summary>Remembers the line. In a procedure or a string the position is not one of the command.</summary>
    internal void Locate(int line, string? procedure, bool inside)
    {
        if (Line == 0) (Line, Procedure) = (line, procedure);
        if (inside) _located = true;
    }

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
        return new DnpDbException(SqlState, $"{Message} (line {line}, column {column})", Position, this) { _located = true, _number = _number, Severity = Severity, Condition = Condition, IsRaised = IsRaised, EndsBatch = EndsBatch, Line = Line, Procedure = Procedure };
    }
}
