namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What names of PSQL mean, and calls of procedures and functions.</summary>
internal sealed partial class Binder
{
    // ---- Finding

    private object? SeenFb(string key)
    {
        for (var s = Program; s != null; s = s.Parent) if (s.Names.TryGetValue(key, out var thing)) return thing;
        return null;
    }

    public PsVar? VariableFb(string name) => SeenFb(name) as PsVar;
    public FbCursor? FindCursorFb(string name) => SeenFb("\0c:" + name) as FbCursor;
    public PsPlace PlaceFb(PsVar v) => PlaceFb(v.Level, v.Slot);
    public PsPlace PlaceFb(PsLevel level, int slot) => PlaceOf(level, slot)!.Value;

    /// <summary>A procedure or function: of the program around, its package, the database, or a package that is named.</summary>
    public FbProc? FindFb(bool function, string? package, string name)
    {
        var key = PsCompiler.KeyFb(function, name);
        if (package == null)
        {
            if (SeenFb(key) is FbProc own) return own;
            return root.Catalog.HasUnits && root.Catalog.Find(_dialect.DefaultSchema, UnitDef.FbKey(function ? "FUNCTION" : "PROCEDURE", name)) is UnitDef u && u.Kind == (function ? "FUNCTION" : "PROCEDURE") ? Ready(u).Thing as FbProc : null;
        }
        if (root.Catalog.Find(_dialect.DefaultSchema, UnitDef.FbKey("PACKAGE", package)) is not UnitDef p) return null;
        var code = Ready(p);
        if (code.Thing is not PsScope scope || scope.Names.GetValueOrDefault(key) is not FbProc found) return null;
        // What only the body has is private
        for (var s = Program; !scope.Public!.Contains(key); s = s.Parent) if (s == null) throw Err.Make("42000", $"{(function ? "Function" : "Procedure")} {name} is private to package {package}").As(335545018); else if (s == scope) break;
        return found;

        PsUnitCode Ready(UnitDef d)
        {
            var made = root.Catalog.Library.Of(d);
            made.Ready(root);
            return made.Error is { } ex ? throw ex.Again() : made.BodyError is { } inside ? throw inside.Again() : made;
        }
    }

    // ---- Values

    /// <summary>A value on its way into a variable or parameter, which its domain or NOT NULL can refuse.</summary>
    public X AssignedFb(X x, SqlType to, bool notNull, string name)
    {
        var plain = to with { Domain = null };
        X made;
        try { made = ToFb(x, plain); }
        // What does not fit is only found when it runs
        catch (DnpDbException ex) when (x is XConst && ex.SqlState.StartsWith("22", StringComparison.Ordinal)) { return new XFails(ex, plain); }
        var rules = to.Domain == null ? null : DomainRules.Of(to.Domain, root);
        if (rules == null && !notNull) return made;
        return new XCall("INTO " + name, plain, [made], (c, v) =>
        {
            if (notNull && v[0].IsNull) throw Refused(v[0]);
            try { rules?.Check(c, v[0]); }
            catch (DnpDbException ex) when (ex.SqlState is "23502" or "23514") { throw Refused(v[0]); }
            return v[0];
        }, strict: false, isVolatile: true);

        DnpDbException Refused(in SqlValue v) => Err.Make("42000", $"validation error for variable {name}, value \"{(v.IsNull ? "*** null ***" : FirebirdText.Write(v, plain))}\"").As(335544879);
    }

    // :name, or in an expression of the program itself also a name alone
    private X? OfProgramFb(ColumnExpr e)
    {
        if (Program == null) return null;
        var first = e.Parts[0].TrimStart(':');
        if (e.Parts.Length == 1) return VariableFb(first) is { Type.Variant: not Variant.Row } v ? new XVar(PlaceFb(v), v.Type with { Domain = null }, v.Name) : null;
        if (e.Parts.Length != 2) return null;
        if (VariableFb(first) is { Type: { Variant: Variant.Row, Fields: { } fields } } row)
        {
            var i = Array.FindIndex(fields, f => f.Name == e.Name);
            return i < 0 ? null : new XCall($"{first}.{e.Name}", fields[i].Type with { Domain = null }, [new XVar(PlaceFb(row), row.Type, first)], (_, v) => v[0].AsArray[i], isVolatile: true);
        }
        if (FindCursorFb(first) is { } cursor)
        {
            var i = Array.FindIndex(cursor.Cols, f => f.Name == e.Name);
            return i < 0 ? null : new XCall($"{first}.{e.Name}", cursor.Cols[i].Type, [new XVar(PlaceFb(cursor.Level, cursor.Slot), SqlType.Null, first)], (_, v) => PsCompiler.Opened(v[0], cursor.Name).Current[i], strict: false, isVolatile: true);
        }
        return null;
    }

    private X? CallFb(FunctionExpr f, Scope scope)
    {
        if (Program != null)
        {
            switch (f.Name)
            {
                case "ROW_COUNT" when f.Args.Count == 0: return new XCall(f.Name, SqlType.BigInt, [], (c, _) => SqlValue.Int(c.Frame!.Touched), false, true);
                case "GDSCODE" or "SQLCODE" or "SQLSTATE" when f.Args.Count == 0: return Failed(f.Name);
                case "RDB$ERROR": return Failed(((LiteralExpr)f.Args[0]).Value.AsString);
                case "INSERTING" or "UPDATING" or "DELETING" when f.Args.Count == 0:
                    return VariableFb("\0" + f.Name) is { } v ? new XVar(PlaceFb(v), SqlType.Boolean, f.Name) : throw FirebirdErrors.Wrong($"{f.Name} can only stand in a trigger", f.Pos);
                case "RESETTING" when f.Args.Count == 0: return new XConst(SqlValue.False, SqlType.Boolean);
                case "CURRENT OF":
                {
                    var name = ((LiteralExpr)f.Args[0]).Value.AsString;
                    var cursor = FindCursorFb(name) ?? throw FirebirdErrors.Wrong($"Cursor {name} is not found in the current context", f.Pos);
                    if (!cursor.IsKeyed) throw FirebirdErrors.Wrong($"Cursor {name} is not updatable", f.Pos);
                    return new XCall("CURRENT OF", new SqlType(SqlTypeCode.Binary, 8), [new XVar(PlaceFb(cursor.Level, cursor.Slot), SqlType.Null, name)], (_, w) => PsCompiler.Opened(w[0], name).Current[^1], strict: false);
                }
            }
        }
        if (f.Over != null || f.Star || Program == null && !root.Catalog.HasUnits) return null;
        if (FindFb(true, f.Path?[0], f.Name) is not { } p) return f.Path == null ? null : throw Err.Make("42883", $"Function unknown {string.Join('.', f.Path)}", f.Pos);
        var args = GivenFb(p, f.Args.ConvertAll(a => Bind(a, scope)), f.Pos);
        Calls = true;
        return new XFunctionFb(p, p.Parent == null ? null : PlaceFb(p.Parent, 0), args);

        static XCall Failed(string what) => new(what, what switch { "GDSCODE" or "SQLCODE" => SqlType.Integer, "SQLSTATE" => new SqlType(SqlTypeCode.Char, 5), "EXCEPTION" => SqlType.VarChar with { Length = 63 }, _ => SqlType.VarChar with { Length = 1024 } }, [], (c, _) =>
        {
            var ex = c.Frame?.Run.Failed;
            var (code, sql, state) = ex == null ? (0, 0, "00000") : FirebirdErrors.InPsql(ex);
            return what switch
            {
                "GDSCODE" => SqlValue.Int(code), "SQLCODE" => SqlValue.Int(sql), "SQLSTATE" => SqlValue.Str(state), "EXCEPTION" => ex?.Thrown is { } own ? SqlValue.Str(own.Name) : SqlValue.Null,
                _ => ex == null ? SqlValue.Null : SqlValue.Str((ex.Thrown is { } thrown ? $"exception {thrown.Number}\n" : "") + FirebirdErrors.WithPlaces(ex))
            };
        }, false, true);
    }

    /// <summary>The values for a call. Those that are missing have defaults.</summary>
    public X[] GivenFb(FbProc p, List<X> args, int position)
    {
        if (args.Count > p.Ins.Length || args.Count < p.Ins.Length && p.Head.Parameters.Where(a => a.Mode == ParameterMode.In).Skip(args.Count).Any(a => a.Default == null && p.Ins[args.Count].Default == null))
            throw FirebirdErrors.Wrong($"Input parameter mismatch for {(p.Returns == null ? "procedure" : "function")} {p.Name}", position);
        return [.. args.Select((x, i) => AssignedFb(x, p.Ins[i].Type, p.Ins[i].NotNull, p.Ins[i].Name))];
    }

    // ---- FROM

    // Any trigger for an event takes the place of what a view would do by itself
    private bool IsInsteadFb(ViewDef v, TriggerEvent e) => root.Catalog.HasUnits && Array.Exists(root.Catalog.Library.TriggersOn(v.Schema, v.Name), u => (u.Def.Parsed.Trigger!.Events & e) != 0);

    private From? ProcedureFb(ObjectName name, List<X> args, string? alias, List<string>? columns, int position)
    {
        if (FindFb(false, name.Schema, name.Name) is not { } p) return null;
        if (!p.Suspends) throw Err.Make("HY000", $"Procedure {p.Name} is not selectable (it does not contain a SUSPEND statement)", position).As(335544343);
        var given = GivenFb(p, args, position);
        Calls = true;
        var slot = NewSlot();
        var shown = alias ?? p.Name;
        return new From(new LeafRel(slot, null, new ProcedureRows(slot, p, p.Parent == null ? null : PlaceFb(p.Parent, 0), given)), [new Source(shown, null, slot, Rename(p.Parent != null ? p.Cols : Array.ConvertAll(p.Cols, x => x with { Origin = (_dialect.DefaultSchema, p.Name, x.Name) }), columns, shown))], []);
    }
}
