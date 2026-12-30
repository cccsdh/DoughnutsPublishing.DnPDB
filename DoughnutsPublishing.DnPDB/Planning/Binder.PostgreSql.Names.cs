namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Finds tables along the search path, and types by name.</summary>
internal sealed partial class Binder
{
    private string[]? _path;
    /// <summary>The schemas to look in. A single one comes from a definition, where public is looked in as well.</summary>
    public string[] Path => _path ??= schema.Contains('\0') ? schema.Split('\0', StringSplitOptions.RemoveEmptyEntries) : [schema, _dialect.DefaultSchema];

    /// <summary>Another catalog that can know types, for temporary tables.</summary>
    public Catalog? AlsoTypes { get; init; }
    /// <summary>A table whose columns can know types, where there is no catalog.</summary>
    public TableDef? Hints { get; init; }
    public Root Root => root;

    private object? FindPg(ObjectName name)
    {
        if (name.Schema is null or "pg_temp" && root.Temporary != null)
        {
            UsesTemporary = true;
            if (root.Temporary.Catalog.Find("public", name.Name) is { } own) return own;
        }
        if (name.Schema != null) return root.Catalog.Find(name.Schema, name.Name);
        foreach (var s in Path) if (root.Catalog.Find(s, name.Name) is { } found) return found;
        return null;
    }

    private object? FindTypePg(ObjectName name)
    {
        foreach (var catalog in AlsoTypes == null ? [root.Catalog] : new[] { root.Catalog, AlsoTypes })
            foreach (var s in name.Schema != null ? [name.Schema] : Path) if (catalog.FindType(s, name.Name) is { } found) return found;
        return null;
    }

    /// <summary>The type that a name stands for.</summary>
    public SqlType Known(SqlType t)
    {
        if (t.Element is { } e) return Known(e) is var known && ReferenceEquals(known, e) ? t : SqlType.ArrayOf(known with { Domain = null });
        if (t.Wanted is not { } w) return t;
        if (w.Column is { Length: > 0 } column)
        {
            if (FindPg(w.Name) is TableDef from) return from.Find(column) is >= 0 and var i ? from.Columns[i].Type : throw Err.Make("42703", $"Table {w.Name} has no column {column}.", w.Pos);
            if (FindPg(w.Name) is ViewDef view) return Array.Find(ColumnsOf(view), c => c.Name == column)?.Type ?? throw Err.Make("42703", $"View {w.Name} has no column {column}.", w.Pos);
            throw NoTable(root.Catalog, w.Name, w.Pos);
        }
        switch (FindTypePg(w.Name))
        {
            case EnumDef d: return new SqlType(SqlTypeCode.Enum) { Enum = d };
            case DomainDef d: return d.Type with { Domain = $"{d.Schema}.{d.Name}" };
        }
        if (Hints != null && Array.Find(Hints.Columns, c => (c.Type.Element ?? c.Type).Enum is { } x && x.Name == w.Name.Name && (w.Name.Schema ?? x.Schema) == x.Schema) is { } hint) return hint.Type.Element ?? hint.Type;
        if (w.Name.Schema is null or "pg_catalog" && PostgreSqlCatalog.TypeNamed(w.Name.Name) is { } builtIn) return builtIn;
        if (w.Name.Name is ['_', ..] && FindTypePg(w.Name with { Name = w.Name.Name[1..] }) is EnumDef inside) return SqlType.ArrayOf(new SqlType(SqlTypeCode.Enum) { Enum = inside });
        // Every table and view is a type too
        if (FindPg(w.Name) is { } relation and (TableDef or ViewDef)) return RowType(relation);
        throw Err.Make("42704", $"There is no type {w.Name}.", w.Pos);
    }

    public SqlType RowType(object relation) => new(SqlTypeCode.Array) { Variant = Variant.Row, Fields = relation is TableDef t ? [.. t.Shown.Select(c => new Col(c.Name, c.Type))] : ColumnsOf((ViewDef)relation) };

    private Col[] ColumnsOf(ViewDef v)
    {
        var cols = new Binder(root, v.Path ?? v.Schema, [], false).Query(v.Query(_dialect), null, null).Cols;
        return [.. cols.Select((c, i) => c with { Name = v.Columns?[i] ?? c.Name })];
    }

    // ---- Names as values: 'orders'::regclass

    private X Registered(X x, SqlType to)
    {
        if (x.Type.Variant == to.Variant) return x;
        if (x.Type.IsInteger) return new XCall("::" + PostgreSqlText.NameOf(to), to, [x], (c, v) => PostgreSqlCatalog.Named(c, v[0].Bits, to.Variant));
        if (x is XConst { Value: { IsNull: false } text }) return new XConst(PostgreSqlCatalog.Look(this, text.AsString, to.Variant), to);
        return new XCall("::" + PostgreSqlText.NameOf(to), to, [ToPg(x, SqlType.Clob)], (c, v) => PostgreSqlCatalog.Look(new Binder(c.Root, c.Session.SearchPath, [], false), v[0].AsString, to.Variant));
    }

    /// <summary>What has a name among tables: a table, view, sequence or index, or the sequence of an identity column.</summary>
    public PostgreSqlCatalog.Thing? Relation(ObjectName name)
    {
        if (name.Schema is null or "pg_temp" && root.Temporary != null && PostgreSqlCatalog.Of(root.Temporary.Catalog).Relation("public", name.Name) is { } own) { UsesTemporary = true; return own; }
        var things = PostgreSqlCatalog.Of(root.Catalog);
        foreach (var s in name.Schema != null ? [name.Schema] : Path) if (things.Relation(s, name.Name) is { } found) return found;
        return name.Schema is null or "pg_catalog" ? things.Relation("pg_catalog", name.Name) : null;
    }
}
