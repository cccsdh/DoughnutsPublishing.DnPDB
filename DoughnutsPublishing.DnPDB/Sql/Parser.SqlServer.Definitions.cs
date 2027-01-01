using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Definitions as SQL Server and its tools write them. Where and how something is stored says nothing about results, and is skipped.</summary>
internal sealed partial class Parser
{
    private static readonly SqlType Computed = SqlType.Null;

    private bool StartsConstraint => Current is { Kind: TokenKind.Word, Text: "CONSTRAINT" or "PRIMARY" or "UNIQUE" or "CHECK" or "FOREIGN" } || _dialect.TSql && Is("INDEX");

    // WITH (...), ON [PRIMARY], TEXTIMAGE_ON [PRIMARY], CLUSTERED and the like
    private void TSqlStorage()
    {
        while (true)
        {
            if (Try("CLUSTERED") || Try("NONCLUSTERED") || Try("NOT", "FOR")) { if (Previous.Text == "FOR") Expect("REPLICATION"); continue; }
            if (Is("WITH") && IsSymbolAt(1, "(")) { _i++; SkipParentheses(); continue; }
            if (Is("WITH") && IsAt(1, "FILLFACTOR")) { _i += 2; ExpectSymbol("="); Whole(); continue; }
            if (Is("ON") && Peek().Kind is TokenKind.Quoted or TokenKind.Word || Is("TEXTIMAGE_ON") || Is("FILESTREAM_ON"))
            {
                _i += 2;
                if (IsSymbol("(")) SkipParentheses();
                continue;
            }
            return;
        }
    }

    // Everything is stored in the order of the row id, so ASC and DESC change nothing
    private List<string> TSqlKeys()
    {
        TSqlStorage();
        ExpectSymbol("(");
        var names = Separated(() =>
        {
            var name = Name("a column name");
            if (!Try("DESC")) Try("ASC");
            return name;
        });
        ExpectSymbol(")");
        return names;
    }

    private ColumnSpec TSqlComputed(string name) => new(name, Computed) { Generated = Source(ParseAdditive) };

    private ColumnSpec? TSqlColumnOption(ColumnSpec c)
    {
        if (Try("IDENTITY"))
        {
            long start = 1, step = 1;
            if (TrySymbol("("))
            {
                start = Whole();
                ExpectSymbol(",");
                step = Whole();
                ExpectSymbol(")");
                if (step == 0) throw Err.Make("2200H", "The increment cannot be 0.", Previous.Start);
            }
            TSqlStorage();
            return c with { Identity = new SequenceOptions { Start = start, Increment = step, Full = true }, IdentityAlways = true, NotNull = true };
        }
        if (Try("ROWGUIDCOL") || Try("SPARSE") || Try("PERSISTED")) return c;
        if (Try("COLLATE")) { TSqlCollation(); return c; }
        if (Is("DEFAULT") || Is("CONSTRAINT") && IsAt(2, "DEFAULT"))
        {
            var name = Try("CONSTRAINT") ? Name() : null;
            Expect("DEFAULT");
            c = c with { Default = Source(ParseAdditive), DefaultName = name };
            return Try("WITH", "VALUES") ? c with { WithValues = true } : c;
        }
        if (Try("INDEX")) { c.Constraints.Add(TSqlIndex([c.Name])); return c; }
        return null;
    }

    private void TSqlCollation()
    {
        var position = Current.Start;
        if (IsExact(Name("a collation"), position)) throw Err.Unsupported("A column that compares with regard to case", position);
    }

    // INDEX name [UNIQUE] (columns), inside CREATE TABLE
    private IndexSpec TSqlIndex(List<string>? columns)
    {
        var name = Name("an index name");
        var unique = Try("UNIQUE");
        TSqlStorage();
        if (columns == null || IsSymbol("(")) columns = TSqlKeys();
        var (filter, nulls) = TSqlFilter(columns);
        TSqlStorage();
        return new IndexSpec(columns, unique, filter, nulls) { Name = name };
    }

    // WHERE x IS NOT NULL, which EF Core writes for each unique index, is the same as NULLs that differ from each other
    private (SourceExpr? Filter, bool Nulls) TSqlFilter(List<string> columns)
    {
        if (Try("INCLUDE")) NameList();
        if (!Try("WHERE")) return (null, false);
        var filter = Source(ParseExpr);
        var tested = new List<string>();
        return Tests(filter.E) && columns.TrueForAll(c => tested.Exists(t => _dialect.Same(t, c))) && tested.Count == columns.Count ? (null, true) : (filter, false);

        bool Tests(Expr e)
        {
            if (e is BinaryExpr { Op: BinOp.And } a) return Tests(a.L) && Tests(a.R);
            if (e is not IsNullExpr { Not: true, E: ColumnExpr { Parts: [var name] } }) return false;
            tested.Add(name);
            return true;
        }
    }

    private Statement? TSqlDefinition(int position)
    {
        switch (Current.Text)
        {
            case "CREATE" when IsAt(1, "OR") && IsAt(2, "ALTER") && Peek(3).Text == "VIEW": _i += 4; _writes = true; return TSqlView(true, false);
            case "CREATE" when IsAt(1, "VIEW"): _i += 2; _writes = true; return TSqlView(false, false);
            case "CREATE" when IsAt(1, "STATISTICS"): return Skipped();
            case "UPDATE" when IsAt(1, "STATISTICS"): return Skipped();
            case "ALTER" when IsAt(1, "VIEW"): _i += 2; _writes = true; return TSqlView(true, true);
            // EF Core and tools that know DnPDB write ISO SQL
            case "ALTER" when IsAt(1, "TABLE") && !IsIsoAlter(): _i += 2; _writes = true; return TSqlAlterTable();
            case "ALTER" when IsAt(1, "DATABASE"): return Skipped();
            case "ALTER" when IsAt(1, "INDEX") && !IsIsoAlter():
                _i += 2;
                if (!Try("ALL")) Name("an index name");
                Expect("ON");
                QualifiedName("a table name");
                if (!Is("REBUILD") && !Is("REORGANIZE") && !Is("SET")) throw Err.Unsupported("ALTER INDEX " + Current.Text, position);
                return Skipped();
            case "ALTER" when IsAt(1, "SCHEMA"):
                _i += 2;
                _writes = true;
                var schema = Name("a schema name");
                Expect("TRANSFER");
                if (Try("OBJECT")) { ExpectSymbol(":"); ExpectSymbol(":"); }
                return new MoveStatement("TABLE", QualifiedName(), schema);
            case "DROP" when Peek() is { Kind: TokenKind.Word, Text: "TABLE" or "VIEW" or "INDEX" or "SEQUENCE" or "SCHEMA" }:
            {
                _i++;
                _writes = true;
                var kind = _tokens[_i++].Text;
                var exists = IfExists();
                var drops = Separated<Statement>(() =>
                {
                    var name = QualifiedName();
                    if (kind != "INDEX") return new DropStatement(kind, name, exists, false);
                    // Also table.index
                    if (!Try("ON")) return new DropStatement(kind, new ObjectName(null, name.Name), exists, false) { On = name.Schema == null ? throw Unexpected("ON") : new ObjectName(null, name.Schema) };
                    var on = QualifiedName("a table name");
                    TSqlStorage();
                    return new DropStatement(kind, name, exists, false) { On = on };
                });
                return drops.Count == 1 ? drops[0] : new SeveralStatement(drops);
            }
            case "USE": _i++; Name("a database name"); return new NoStatement();
            case "GRANT" or "REVOKE" or "DENY":
                // There are no users
                while (!Is("TO") && !Is("FROM")) { if (Current.Kind == TokenKind.End || IsSymbol(";") || IsSymbol("GO")) throw Unexpected("TO"); _i++; }
                _i++;
                Separated(() => Current.Kind is TokenKind.Word or TokenKind.Quoted ? _i++ : throw Unexpected("a name"));
                if (Try("WITH")) { Expect("GRANT"); Expect("OPTION"); }
                Try("CASCADE");
                if (Try("AS")) Name();
                return new NoStatement();
            case "CHECKPOINT": _i++; return new NoStatement();
            case "DBCC": _i++; return TSqlDbcc(position);
            case "SET" when Peek().Kind != TokenKind.Parameter: _i++; return TSqlSet(position);
        }
        return null;
    }

    private bool IsIsoAlter()
    {
        var first = _i;
        _i += 2;
        if (!Try("ALL")) QualifiedName();
        if (Try("ON")) QualifiedName();
        var iso = Is("RENAME") || Try("SET", "SCHEMA") || Is("ADD") && IsAt(1, "COLUMN");
        if (Try("ALTER"))
        {
            Try("COLUMN");
            Name("a column name");
            iso = Is("SET") || Is("DROP") || Is("RESTART") || Is("ADD") && IsAt(1, "GENERATED");
        }
        _i = first;
        return iso;
    }

    private NoStatement Skipped()
    {
        _i++;
        while (Current.Kind != TokenKind.End && !IsSymbol(";") && !IsSymbol("GO"))
        {
            if (IsSymbol("(")) { SkipParentheses(); continue; }
            if (!Is("SET") && !Is("WITH") && StartsTSqlStatement) break;
            _i++;
        }
        return new NoStatement();
    }

    private CreateViewStatement TSqlView(bool replace, bool exists)
    {
        var position = Current.Start;
        var name = QualifiedName("a view name");
        var columns = IsSymbol("(") ? NameList() : null;
        if (Try("WITH")) Separated(() => Try("SCHEMABINDING") || Try("ENCRYPTION") || Try("VIEW_METADATA") ? true : throw Unexpected("SCHEMABINDING"));
        Expect("AS");
        var (first, count) = (_i, _parameters.Count);
        var query = ParseQueryExpression();
        if (_parameters.Count > count) throw Err.Make("42P02", "A view cannot have parameters.", position);
        var sql = Slice(first);
        if (Is("WITH")) throw Err.Unsupported("WITH CHECK OPTION", Current.Start);
        return new CreateViewStatement(name, columns, query, sql, replace) { MustExist = exists };
    }

    private Statement TSqlAlterTable()
    {
        var table = QualifiedName("a table name");
        var actions = new List<AlterAction>();
        bool? check = null;
        if (Try("WITH")) { check = !Try("NOCHECK"); if (check == true) Expect("CHECK"); }
        if (Try("ADD"))
        {
            do
            {
                if (Is("DEFAULT") || Is("CONSTRAINT") && IsAt(2, "DEFAULT"))
                {
                    var name = Try("CONSTRAINT") ? Name() : null;
                    Expect("DEFAULT");
                    var value = Source(ParseAdditive);
                    Expect("FOR");
                    actions.Add(new AlterColumn(Name("a column name"), ColumnChange.SetDefault) { Default = value, ConstraintName = name });
                    Try("WITH", "VALUES");
                }
                else if (StartsConstraint) actions.Add(new AddConstraint(ParseTableConstraint()) { NoCheck = check == false });
                else actions.Add(new AddColumn(ParseColumn(), false));
            } while (TrySymbol(","));
        }
        else if (Try("DROP"))
        {
            do
            {
                var column = Try("COLUMN");
                if (!column) Try("CONSTRAINT");
                var exists = IfExists();
                do actions.Add(column ? new DropColumn(Name("a column name"), exists, false) : new DropConstraint(Name("a constraint name"), exists, false));
                while (IsSymbol(",") && !IsAt(1, "COLUMN") && !IsAt(1, "CONSTRAINT") && TrySymbol(","));
                TSqlStorage();
            } while (TrySymbol(","));
        }
        else if (Try("ALTER", "COLUMN"))
        {
            var column = Name("a column name");
            if (Is("ADD") || Is("DROP")) throw Err.Unsupported("ALTER COLUMN ... " + Current.Text, Current.Start);
            var type = ParseType();
            if (Try("COLLATE")) TSqlCollation();
            var strict = Try("NOT", "NULL");
            if (!strict) Try("NULL");
            actions.Add(new AlterColumn(column, ColumnChange.Type) { Type = type, Nullable = !strict });
        }
        else if (Is("CHECK") || Is("NOCHECK"))
        {
            var on = _tokens[_i++].Text == "CHECK";
            Expect("CONSTRAINT");
            actions.Add(new EnableConstraints(Try("ALL") ? null : Separated(() => Name("a constraint name")), on, check == true));
        }
        else if ((Try("ENABLE") || Try("DISABLE")) && Is("TRIGGER") || Is("SET") || Is("REBUILD")) return Skipped();
        else throw Unexpected("ADD, DROP, ALTER COLUMN, CHECK or NOCHECK");
        return new AlterTableStatement(table, actions);
    }

    // DBCC CHECKIDENT('table', RESEED, number) is the only one that changes results
    private Statement TSqlDbcc(int position)
    {
        if (!Is("CHECKIDENT")) { Skipped(); return new NoStatement(); }
        _i++;
        ExpectSymbol("(");
        var table = Current.Kind == TokenKind.String ? NameIn(_tokens[_i++].Text) : QualifiedName("a table name");
        long? number = null;
        var reseed = false;
        if (TrySymbol(",") && !Try("NORESEED")) { Expect("RESEED"); reseed = true; if (TrySymbol(",")) number = Whole(); }
        ExpectSymbol(")");
        if (Try("WITH")) Expect("NO_INFOMSGS");
        if (!reseed || number == null) return new NoStatement();
        _writes = true;
        return new AlterTableStatement(table, [new AlterColumn("", ColumnChange.Reseed) { Identity = new SequenceOptions { RestartWith = number } }]);
    }

    /// <summary>Reads a name out of a string, such as '[dbo].[T]'.</summary>
    public static ObjectName? TryName(string text, Dialect dialect)
    {
        try
        {
            var p = new Parser(text, dialect, false);
            var name = p.QualifiedName();
            return p.Current.Kind == TokenKind.End ? name : null;
        }
        catch (DnpDbException) { return null; }
    }

    private ObjectName NameIn(string text) => TryName(text, _dialect) ?? throw Err.Syntax($"'{text}' is no name.", Previous.Start);

    // ---- SET

    // What these say is always so here, or says nothing about results
    private static HashSet<string> OnOnly => OnOnly_.All;
    private static class OnOnly_
    {
        public static readonly HashSet<string> All = ["ANSI_NULLS", "QUOTED_IDENTIFIER", "ANSI_PADDING", "ANSI_WARNINGS", "ARITHABORT", "CONCAT_NULL_YIELDS_NULL", "ANSI_NULL_DFLT_ON", "ANSI_DEFAULTS"];
    }
    private static HashSet<string> OffOnly => OffOnly_.All;
    private static class OffOnly_
    {
        public static readonly HashSet<string> All = ["NUMERIC_ROUNDABORT", "IMPLICIT_TRANSACTIONS", "ANSI_NULL_DFLT_OFF", "PARSEONLY", "NOEXEC", "FMTONLY", "SHOWPLAN_ALL", "SHOWPLAN_TEXT", "SHOWPLAN_XML", "ARITHIGNORE"];
    }

    private Statement TSqlSet(int position)
    {
        if (Try("IDENTITY_INSERT"))
        {
            var table = QualifiedName("a table name");
            return new SetStatement("IDENTITY_INSERT", (table, On()));
        }
        if (Try("TRANSACTION")) return new SetStatement("ISOLATION", TransactionModes());
        if (Try("STATISTICS")) { _i++; On(); return new NoStatement(); }
        if (Try("LOCK_TIMEOUT") || Try("TEXTSIZE") || Try("DEADLOCK_PRIORITY") || Try("QUERY_GOVERNOR_COST_LIMIT")) { TrySymbol("-"); _i++; return new NoStatement(); }
        if (Try("LANGUAGE")) return Only("US_ENGLISH", "ENGLISH");
        if (Try("DATEFORMAT")) return Only("MDY");
        if (Try("DATEFIRST")) return Only("7");
        if (Try("ROWCOUNT")) return Only("0");
        // SET ANSI_NULLS, QUOTED_IDENTIFIER ON
        var names = Separated(() =>
        {
            if (Is("NOCOUNT") || Is("XACT_ABORT")) return _tokens[_i++].Text;
            if (!OnOnly.Contains(Current.Text) && !OffOnly.Contains(Current.Text)) throw Err.Unsupported("SET " + Current.Text, position);
            return _tokens[_i++].Text;
        });
        var on = On();
        var own = names.FindAll(n => n is "NOCOUNT" or "XACT_ABORT").ConvertAll<Statement>(n => new SetStatement(n, on));
        names.RemoveAll(n => n is "NOCOUNT" or "XACT_ABORT");
        if (names.Find(n => (on ? OffOnly : OnOnly).Contains(n)) is { } wrong && wrong != "ANSI_NULL_DFLT_OFF") throw Err.Unsupported($"SET {wrong} {(on ? "ON" : "OFF")}", position);
        if (own.Count > 1) _procedural = true;
        return own.Count == 0 ? new NoStatement() : own.Count == 1 ? own[0] : new BlockStatement(own);

        bool On()
        {
            if (Try("ON")) return true;
            Expect("OFF");
            return false;
        }

        NoStatement Only(params string[] known)
        {
            var what = Previous.Text;
            var value = _tokens[_i++].Text;
            return known.Contains(value.ToUpperInvariant()) ? new NoStatement() : throw Err.Unsupported($"SET {what} {value}", position);
        }
    }
}
