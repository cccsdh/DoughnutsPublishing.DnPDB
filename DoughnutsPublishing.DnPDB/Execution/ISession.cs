using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a connection works with: a database in this process, or one behind a server.</summary>
internal interface ISession : IDisposable
{
    bool Strict { get; }
    Dialect Dialect { get; }
    bool InTransaction { get; }
    /// <summary>Whether the way to the database is gone, so that nothing more can be done.</summary>
    bool Broken { get; }

    void Begin(IsolationLevel? level);
    void Commit();
    void Rollback();
    void Save(string name);
    void RollbackTo(string name);
    void ReleaseSavepoint(string name);
    /// <summary>Tells the transaction of a statement that could not even be read.</summary>
    void Fail();

    /// <summary>Does what can be waited for without blocking a thread, before <see cref="Execute"/> with the same arguments.</summary>
    Task PrepareAsync(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel);
    /// <summary>Runs one statement of a script.</summary>
    StatementResult Execute(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel);

    /// <summary>Waits for a lock that has nothing to do with the data; see <see cref="DnpDbConnection.AcquireLock"/>.</summary>
    void Lock(string name, CancellationToken cancel);
    Task LockAsync(string name, CancellationToken cancel);
    void Unlock(string name);
}
