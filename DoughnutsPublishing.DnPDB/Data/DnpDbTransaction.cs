using System.Data;
using System.Data.Common;
using DoughnutsPublishing.DnPDB.Engine;

namespace DoughnutsPublishing.DnPDB;

public sealed class DnpDbTransaction : DbTransaction
{
    private DnpDbConnection? _connection;

    internal DnpDbTransaction(DnpDbConnection connection, IsolationLevel level)
    {
        _connection = connection;
        IsolationLevel = level;
    }

    public override IsolationLevel IsolationLevel { get; }
    protected override DbConnection? DbConnection => _connection;
    public override bool SupportsSavepoints => true;

    private ISession Session => _connection?.Session ?? throw new InvalidOperationException("The transaction has ended.");

    public override void Commit()
    {
        var session = Session;
        // In MySQL, a change of a definition commits, and the program goes on as if nothing were
        if (!session.InTransaction && !session.Dialect.MySql && !session.Dialect.Oracle) throw new InvalidOperationException("The transaction was ended by an SQL statement.");
        try { session.Commit(); }
        // A trigger of Firebird can refuse, and the transaction goes on
        catch (Exception) when (session.Dialect.Firebird && session.InTransaction) { throw; }
        catch { End(); throw; }
        End();
    }

    public override void Rollback()
    {
        var session = Session;
        End();
        session.Rollback();
    }

    public override void Save(string savepointName) => Session.Save(savepointName);
    public override void Rollback(string savepointName) => Session.RollbackTo(savepointName);
    public override void Release(string savepointName) => Session.ReleaseSavepoint(savepointName);

    internal void End()
    {
        if (_connection != null) _connection.Transaction = null;
        _connection = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _connection != null)
        {
            var session = _connection.Session;
            End();
            session?.Rollback();
        }
        base.Dispose(disposing);
    }
}
