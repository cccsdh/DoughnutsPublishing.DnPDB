namespace DoughnutsPublishing.DnPDB.Engine;

internal enum FbMode : byte { Create, CreateOrAlter, Alter, Recreate }

/// <summary>Something that is kept as its text: an exception (X) with its message, or a collation (L) with what it is like.</summary>
internal sealed record FbObjectStatement(char Kind, string Name, string Sql, FbMode Mode) : Statement;
internal sealed record FbCommentStatement(string Kind, string Name, string? Column, string? Comment) : Statement;
internal sealed record FbIndexStatement(string Name, ObjectName Table, List<string>? Columns, SourceExpr? E, bool Unique, bool Descending, SourceExpr? Filter) : Statement;
/// <summary>ALTER INDEX ... ACTIVE or INACTIVE. SET STATISTICS INDEX says neither.</summary>
internal sealed record FbSwitchStatement(string Index, bool? On) : Statement;
internal sealed record FbDomainStatement(string Name, List<FbDomainStep> Steps) : Statement;
/// <summary>What: TO, TYPE, CHECK, DROP CHECK, DEFAULT, DROP DEFAULT, NOT NULL or DROP NOT NULL.</summary>
internal sealed record FbDomainStep(string What, SourceExpr? E = null, SqlType? Type = null, string? To = null);

internal sealed record PlaceColumn(string Name, int Position) : AlterAction;
internal sealed record ComputeColumn(string Name, SqlType? Type, SourceExpr E) : AlterAction;
internal sealed record NumberColumn(string Name, bool? Always, long? Increment, bool Restart, long? With) : AlterAction;
