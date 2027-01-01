namespace DoughnutsPublishing.DnPDB.Engine;

// PSQL of Firebird. Blocks, IF, loops and routines use the tree of PL/SQL; these are the parts that only PSQL has.

/// <summary>FOR SELECT ... INTO ... AS CURSOR c DO, and FOR EXECUTE STATEMENT.</summary>
internal sealed record FbForRows(string? Label, PsNode Source, List<Expr>? Into, string? Cursor, List<PsNode> Body, int Pos) : PsNode(Pos);
internal sealed record FbSuspend(int Pos) : PsNode(Pos);
/// <summary>EXCEPTION e, with another text or with values for it. Without a name, the error that is being handled.</summary>
internal sealed record FbRaise(string? Name, Expr? Message, List<Expr> Using, int Pos) : PsNode(Pos);
/// <summary>EXECUTE PROCEDURE.</summary>
internal sealed record FbCall(string? Package, string Name, List<Expr> Args, List<Expr>? Into, int Pos) : PsNode(Pos);
internal sealed record FbExecute(Expr Text, List<(string? Name, Expr Value)> Using, List<Expr>? Into, bool Alone, int Pos) : PsNode(Pos);
/// <summary>IN AUTONOMOUS TRANSACTION DO.</summary>
internal sealed record FbAlone(PsNode Body, int Pos) : PsNode(Pos);
/// <summary>OPEN and CLOSE.</summary>
internal sealed record FbOpen(string Cursor, bool Opens, int Pos) : PsNode(Pos);
internal sealed record FbFetch(string Cursor, string Direction, Expr? By, List<Expr>? Into, int Pos) : PsNode(Pos);

/// <summary>EXECUTE BLOCK, whose parameters have their values as defaults, or EXECUTE PROCEDURE.</summary>
internal sealed record FbRunStatement(PsRoutine? Block, FbCall? Call, string Sql, int Start) : Statement
{
    // One object, so that other threads see all of it or nothing
    private Tuple<Catalog, Catalog?, string, FbProgram>? _made;

    /// <summary>Ready to run, with the catalog and the types of the parameters that there are now.</summary>
    public FbProgram Program(Root root, SqlType[] types)
    {
        var key = Database.KeyOf(types);
        if (_made is { } known && known.Item1 == root.Catalog && known.Item2 == root.Temporary?.Catalog && known.Item3 == key) return known.Item4;
        var made = PsCompiler.Program(this, root, types);
        _made = Tuple.Create(root.Catalog, root.Temporary?.Catalog, key, made);
        return made;
    }

    public bool Equals(FbRunStatement? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>CREATE, ALTER or RECREATE of a procedure, function, trigger, package or the body of one, with its whole text.</summary>
internal sealed record FbUnitStatement(string Kind, string Name, string Sql, FbMode Mode, PsUnit Unit) : Statement;
/// <summary>Fires what belongs to CONNECT, DISCONNECT, TRANSACTION START, COMMIT or ROLLBACK. Only the session makes it.</summary>
internal sealed record FbFireStatement(string What) : Statement;
/// <summary>ALTER TRIGGER with only some of its parts.</summary>
internal sealed record FbTriggerStatement(string Name, bool? Active, string? Event, long? Position, string? Body) : Statement;
