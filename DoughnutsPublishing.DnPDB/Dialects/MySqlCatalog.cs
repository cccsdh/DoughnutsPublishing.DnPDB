using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What MySQL tells of a database: INFORMATION_SCHEMA with its columns, SHOW, and definitions as SHOW CREATE writes them.</summary>
internal static class MySqlCatalog
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    // When something was made is not known
    private static readonly SqlValue Made = SqlValue.Timestamp(new DateTime(2000, 1, 1).Ticks);
    private static readonly SqlValue None = SqlValue.Null, Def = SqlValue.Str("def");
    private const string Utf8 = "utf8mb4", General = "utf8mb4_0900_ai_ci", Privileges = "select,insert,update,references", Root = "root@%";

    private static SqlValue S(string? s) => Information.S(s);
    private static SqlValue N(long? n) => Information.N(n);
    private static SqlValue YesNo(bool b) => SqlValue.Str(b ? "YES" : "NO");
    private static string Q(string name) => MySqlText.Quoted(name);
    private static string Text(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "''").Replace("\n", "\\n") + "'";

    // Names ending in # are numbers, in @ moments
    private static Col[] Cols(string names) => [.. names.Split(' ').Select(c => c[^1] switch
    {
        '#' => new Col(c[..^1], SqlType.BigInt), '@' => new Col(c[..^1], new SqlType(SqlTypeCode.Timestamp, -1, 0)), _ => new Col(c.Replace('~', ' '), SqlType.VarChar)
    })];

    private static Information View(string name, string cols, Func<Ctx, IEnumerable<SqlValue[]>> rows) => new(name, Cols(cols), rows);
    private static Func<Ctx, IEnumerable<SqlValue[]>> Nothing => _ => [];

    // ---- Columns

    /// <summary>What a column has without a value: a text, and whether an expression makes it.</summary>
    private static (string? Text, bool Made) DefaultOf(TableDef t, ColumnDef c)
    {
        if (c.Default == null) return (null, false);
        var sql = c.Default;
        try
        {
            var e = Parser.ParseExpression(sql, t.Dialect);
            if (e is LiteralExpr { Value.IsNull: true }) return (null, false);
            if (e is FunctionExpr { Name: "CURRENT_TIMESTAMP" or "NOW" or "LOCALTIME" or "LOCALTIMESTAMP" }) return ("CURRENT_TIMESTAMP" + MySqlText.Fraction(c.Type), true);
            var negative = e is NegateExpr;
            if (!sql.StartsWith('(') && (e as LiteralExpr ?? (e as NegateExpr)?.E as LiteralExpr) is { } literal)
            {
                if (c.Type.Variant == Variant.Bits)
                {
                    var bits = (ulong)MySqlText.To(literal.Value, literal.Type, c.Type, Fit.Loose).AsDecimal;
                    return ($"b'{(bits == 0 ? "0" : bits.ToString("B", Inv))}'", false);
                }
                var value = MySqlText.To(literal.Value, literal.Type, c.Type, Fit.Loose);
                return ((negative ? "-" : "") + MySqlText.Text(value, c.Type), false);
            }
        }
        catch (DnpDbException) { }
        return (sql.StartsWith('(') && sql.EndsWith(')') ? sql[1..^1] : sql, true);
    }

    private static string Extra(TableDef t, ColumnDef c)
    {
        if (c.Generated != null) return c.Stored ? "STORED GENERATED" : "VIRTUAL GENERATED";
        var words = new List<string>();
        if (c.Identity != null) words.Add("auto_increment");
        if (DefaultOf(t, c).Made) words.Add("DEFAULT_GENERATED");
        if (c.OnUpdate != null) words.Add("on update CURRENT_TIMESTAMP" + MySqlText.Fraction(c.Type));
        return string.Join(' ', words);
    }

    private static string KeyOf(TableDef t, int column)
    {
        var first = t.PrimaryKey ?? Array.Find(t.Indexes, i => i.Unique && Array.TrueForAll(i.Columns, c => !t.Columns[c].Nullable && !t.Columns[c].Hidden));
        if (first != null && first.Columns.Contains(column)) return "PRI";
        if (Array.Exists(t.Indexes, i => i.Unique && i.Columns.Length == 1 && i.Columns[0] == column)) return "UNI";
        return Array.Exists(t.Indexes, i => i.Columns[0] == column || Part(t, i, 0).Name is { } name && Same(name, t.Columns[column].Name)) ? "MUL" : "";
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A part of an index: a column, with how many characters of it, or an expression.</summary>
    private static (string? Name, int Length, bool Descending, string? Expression, bool Nullable) Part(TableDef t, IndexDef i, int n)
    {
        var c = t.Columns[i.Columns[n]];
        var options = i.Options?[n] ?? "";
        var length = options.StartsWith('(') ? int.Parse(options[1..options.IndexOf(')')], Inv) : 0;
        var descending = options.EndsWith("DESC", StringComparison.Ordinal);
        if (!c.Hidden) return (c.Name, length, descending, null, c.Nullable);
        // The beginning of a column in a unique index is an expression for DnPDB
        if (length > 0) return (c.Generated!["LEFT(`".Length..c.Generated!.LastIndexOf('`')].Replace("``", "`"), length, descending, null, true);
        return (null, 0, descending, c.Generated, true);
    }

    private static string DataType(SqlType t)
    {
        var name = MySqlText.NameOf(t);
        var end = name.IndexOfAny(['(', ' ']);
        return end < 0 ? name : name[..end];
    }

    // What describes a type: characters, bytes, digits, decimals, decimals of seconds, character set, collation and the whole type
    private static SqlValue[] Described(SqlType t)
    {
        var text = t.IsString || t.Code == SqlTypeCode.Enum;
        long? length = t.Code == SqlTypeCode.Enum ? t.Variant == Variant.Set ? t.Enum!.Values.Sum(v => v.Label.Length) + t.Enum.Values.Length - 1 : t.Enum!.Values.Max(v => v.Label.Length)
            : text || t.IsBinary ? t.Length < 0 ? 4294967295 : t.Length : null;
        long? precision = t.Code switch
        {
            SqlTypeCode.TinyInt => 3, SqlTypeCode.SmallInt => t.Variant == Variant.Year ? null : 5, SqlTypeCode.Integer => t.Variant is Variant.Medium or Variant.MediumUnsigned ? 7 : 10, SqlTypeCode.BigInt => 19, SqlTypeCode.Real => 12,
            SqlTypeCode.Double => 22, _ => t.IsDecimal ? t.Length < 0 ? 65 : t.Length : null
        };
        long? scale = t.Variant is Variant.Year or Variant.Bits || t.IsFloat ? null : t.IsInteger ? 0 : t.IsDecimal ? t.Scale : null;
        return
        [
            N(length), N(length * (text && t.Code is SqlTypeCode.Char or SqlTypeCode.VarChar or SqlTypeCode.Enum ? 4 : 1)), N(precision), N(scale), N(t.Code is SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz or SqlTypeCode.IntervalDT ? Math.Max(0, t.Scale) : null),
            S(text ? Utf8 : null), S(text ? MySqlText.CollationName(t) : null), S(MySqlText.NameOf(t))
        ];
    }

    private static IEnumerable<(TableDef Table, ColumnDef Column, int At, bool View)> AllColumns(Ctx c)
    {
        foreach (var t in c.Root.Catalog.Tables)
            for (var i = 0; i < t.Columns.Length; i++) if (!t.Columns[i].Hidden) yield return (t, t.Columns[i], i, false);
        foreach (var v in c.Root.Catalog.Views)
        {
            var t = OfView(c, v);
            for (var i = 0; i < t.Columns.Length; i++) yield return (t, t.Columns[i], i, true);
        }
    }

    // A view as if it were a table
    private static TableDef OfView(Ctx c, ViewDef v) => OfView(new Binder(c.Root, v.Schema, [], false), v);
    private static TableDef OfView(Binder b, ViewDef v)
    {
        Col[] cols;
        try { cols = b.Query(v.Query(b.Dialect), null, null).Cols; }
        catch (DnpDbException) { cols = []; }
        return new TableDef(0, v.Schema, v.Name, [.. cols.Select((x, i) => new ColumnDef(v.Columns?[i] ?? x.Name, x.Type) { Nullable = x.Nullable, Default = x.Origin is { } o && b.Root.Catalog.Find(o.Schema, o.Table) is TableDef t && t.Find(o.Column) is >= 0 and var at ? t.Columns[at].Default : null })]) { Dialect = b.Dialect };
    }

    // ---- SHOW CREATE

    public static string Written(Ctx c, TableDef t)
    {
        var sb = new StringBuilder(t.Id < 0 ? "CREATE TEMPORARY TABLE " : "CREATE TABLE ").Append(Q(t.Name)).Append(" (");
        var parts = new List<string>();
        foreach (var x in t.Shown)
        {
            var s = $"{Q(x.Name)} {MySqlText.NameOf(x.Type)}";
            if (MySqlText.MarkOf(x.Type) != MySqlText.MarkOf(SqlType.VarChar with { Variant = t.Collation }) && (x.Type.IsString || x.Type.Code == SqlTypeCode.Enum)) s += $" CHARACTER SET utf8mb4 COLLATE {MySqlText.CollationName(x.Type)}";
            if (x.Generated != null) s += $" GENERATED ALWAYS AS ({x.Generated}) {(x.Stored ? "STORED" : "VIRTUAL")}";
            if (!x.Nullable) s += " NOT NULL";
            else if (x.Type.Code == SqlTypeCode.TimestampTz) s += " NULL";
            if (x.Identity != null) s += " AUTO_INCREMENT";
            else if (x.Generated == null)
            {
                var (value, made) = DefaultOf(t, x);
                if (value != null) s += $" DEFAULT {(made ? value.StartsWith("CURRENT_TIMESTAMP") ? value : $"({value})" : x.Type.Variant == Variant.Bits ? value : Text(value))}";
                else if (x.Nullable && !(x.Type.Code is SqlTypeCode.Clob or SqlTypeCode.Blob)) s += " DEFAULT NULL";
            }
            if (x.OnUpdate != null) s += " ON UPDATE CURRENT_TIMESTAMP" + MySqlText.Fraction(x.Type);
            if (x.Comment != null) s += " COMMENT " + Text(x.Comment);
            parts.Add(s);
        }
        foreach (var i in t.Indexes.OrderBy(i => i.Primary ? 0 : i.Unique ? 1 : 2))
        {
            var keys = string.Join(',', Enumerable.Range(0, i.Columns.Length).Select(n => Part(t, i, n)).Select(p => (p.Expression != null ? $"({p.Expression})" : Q(p.Name!) + (p.Length > 0 ? $"({p.Length})" : "")) + (p.Descending ? " DESC" : "")));
            parts.Add(i.Primary ? $"PRIMARY KEY ({keys})" : $"{(i.Unique ? "UNIQUE " : i.Method == "fulltext" ? "FULLTEXT " : "")}KEY {Q(i.Name)} ({keys})");
        }
        foreach (var f in t.Foreign)
        {
            var (schema, name, columns) = Target(c, f);
            parts.Add($"CONSTRAINT {Q(f.Name)} FOREIGN KEY ({string.Join(", ", f.Columns.Select(k => Q(t.Columns[k].Name)))}) REFERENCES {(Same(schema, t.Schema) ? "" : Q(c.Root.Catalog.Shown(schema)) + ".")}{Q(name)} ({string.Join(", ", columns.Select(Q))}){On("DELETE", f.OnDelete)}{On("UPDATE", f.OnUpdate)}");
        }
        foreach (var k in t.Checks) parts.Add($"CONSTRAINT {Q(k.Name)} CHECK ({(IsWrapped(k.Sql) ? k.Sql : $"({k.Sql})")}){(k.Disabled ? " /*!80016 NOT ENFORCED */" : "")}");
        sb.Append("\n  ").AppendJoin(",\n  ", parts).Append("\n) ENGINE=InnoDB");
        if (t.IdentityColumn >= 0 && c.Root.Table(t.Id).Identity is { Next: > 1 } next) sb.Append(" AUTO_INCREMENT=").Append(next.Next.ToString(Inv));
        sb.Append(" DEFAULT CHARSET=utf8mb4 COLLATE=").Append(MySqlText.CollationName(SqlType.VarChar with { Variant = t.Collation }));
        if (!string.IsNullOrEmpty(t.Comment)) sb.Append(" COMMENT=").Append(Text(t.Comment));
        return sb.ToString();

        static string On(string what, RefAction a) => a switch { RefAction.Cascade => $" ON {what} CASCADE", RefAction.SetNull => $" ON {what} SET NULL", RefAction.Restrict => $" ON {what} RESTRICT", _ => "" };
        static bool IsWrapped(string s) => s.StartsWith('(') && s.EndsWith(')') && s.IndexOf(')') == s.Length - 1;
    }

    private static (string Schema, string Name, string[] Columns) Target(Ctx c, ForeignDef f)
    {
        if (f.Missing is { } gone) return (gone.Schema, gone.Name, gone.Columns);
        var t = c.Root.Catalog.Table(f.Target);
        return (t.Schema, t.Name, Array.ConvertAll(f.TargetColumns, k => t.Columns[k].Name));
    }

    private static string Written(ViewDef v) => $"CREATE ALGORITHM=UNDEFINED DEFINER=`root`@`%` SQL SECURITY DEFINER VIEW {Q(v.Name)}{(v.Columns == null ? "" : $" ({string.Join(", ", v.Columns.Select(Q))})")} AS {v.Sql}";

    private static string Written(ProgramDef p)
    {
        var made = p.Parsed;
        var sb = new StringBuilder($"CREATE DEFINER=`root`@`%` {made.KindName} {Q(p.Name)}");
        if (p.Kind == MyProgram.Trigger) return sb.Append($" {EventOf(p.AsTrigger(), false)} ON {Q(made.Table!.Name)} FOR EACH ROW {made.BodyText}").ToString();
        sb.Append('(').Append(made.ParameterText).Append(')');
        if (made.Returns is { } r) sb.Append(" RETURNS ").Append(MySqlText.NameOf(r)).Append(r.IsString || r.Code == SqlTypeCode.Enum ? " CHARSET utf8mb4" : "");
        if (p.Access != "CONTAINS SQL") sb.Append("\n    ").Append(p.Access);
        if (made.Deterministic) sb.Append("\n    DETERMINISTIC");
        if (p.AsInvoker) sb.Append("\n    SQL SECURITY INVOKER");
        if (p.Comment.Length > 0) sb.Append("\n    COMMENT ").Append(Text(p.Comment));
        return sb.Append('\n').Append(made.BodyText).ToString();
    }

    private static string EventOf(TriggerDef g, bool only) => (only ? "" : g.Time.ToString().ToUpperInvariant() + " ") + g.Events.ToString().ToUpperInvariant();
    private static IEnumerable<(TableDef Table, TriggerDef Trigger, int Order)> Triggers(Ctx c) => c.Root.Catalog.Tables.SelectMany(t => t.Triggers.GroupBy(g => (g.Events, g.Time)).SelectMany(s => s.Select((g, i) => (t, g, i + 1))));

    // ---- INFORMATION_SCHEMA

    private static SqlValue Db(Ctx c, string schema) => S(c.Root.Catalog.Shown(schema));
    private static string Rule(RefAction a) => a switch { RefAction.NoAction => "NO ACTION", RefAction.SetNull => "SET NULL", RefAction.SetDefault => "SET DEFAULT", _ => a.ToString().ToUpperInvariant() };
    private static SqlValue Next(Ctx c, TableDef t) => t.IdentityColumn >= 0 && c.Root.Table(t.Id).Identity is { Next: > 1 } next ? N(next.Next) : None;

    private static readonly Information[] All =
    [
        View("SCHEMATA", "CATALOG_NAME SCHEMA_NAME DEFAULT_CHARACTER_SET_NAME DEFAULT_COLLATION_NAME SQL_PATH DEFAULT_ENCRYPTION", c => Schemas(c).Select(s => new[] { Def, S(s), S(Same(s, "information_schema") ? "utf8mb3" : Utf8), S(Same(s, "information_schema") ? "utf8mb3_general_ci" : General), None, S("NO") })),
        View("TABLES", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME TABLE_TYPE ENGINE VERSION# ROW_FORMAT TABLE_ROWS# AVG_ROW_LENGTH# DATA_LENGTH# MAX_DATA_LENGTH# INDEX_LENGTH# DATA_FREE# AUTO_INCREMENT# CREATE_TIME@ UPDATE_TIME@ CHECK_TIME@ TABLE_COLLATION CHECKSUM# CREATE_OPTIONS TABLE_COMMENT", c =>
            c.Root.Catalog.Tables.Select(t => new[]
                {
                    Def, Db(c, t.Schema), S(t.Name), S("BASE TABLE"), S("InnoDB"), N(10), S("Dynamic"), N(c.Root.Table(t.Id).Rows.Count), N(0), N(16384), N(0), N(0), N(0), Next(c, t), Made, None, None,
                    S(MySqlText.CollationName(SqlType.VarChar with { Variant = t.Collation })), None, S(""), S(t.Comment ?? "")
                })
                .Concat(c.Root.Catalog.Views.Select(v => new[] { Def, Db(c, v.Schema), S(v.Name), S("VIEW"), None, None, None, None, None, None, None, None, None, None, Made, None, None, None, None, None, S("VIEW") }))
                .Concat(All!.Select(v => new[] { Def, S("information_schema"), S(v.Name), S("SYSTEM VIEW"), None, N(10), None, N(0), N(0), N(0), N(0), N(0), N(0), None, Made, None, None, None, None, S(""), S("") }))),
        View("VIEWS", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME VIEW_DEFINITION CHECK_OPTION IS_UPDATABLE DEFINER SECURITY_TYPE CHARACTER_SET_CLIENT COLLATION_CONNECTION", c =>
            c.Root.Catalog.Views.Select(v => new[] { Def, Db(c, v.Schema), S(v.Name), S(v.Sql), S("NONE"), S("NO"), S(Root), S("DEFINER"), S(Utf8), S(General) })),
        View("COLUMNS", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME COLUMN_NAME ORDINAL_POSITION# COLUMN_DEFAULT IS_NULLABLE DATA_TYPE CHARACTER_MAXIMUM_LENGTH# CHARACTER_OCTET_LENGTH# NUMERIC_PRECISION# NUMERIC_SCALE# DATETIME_PRECISION# CHARACTER_SET_NAME COLLATION_NAME " +
            "COLUMN_TYPE COLUMN_KEY EXTRA PRIVILEGES COLUMN_COMMENT GENERATION_EXPRESSION SRS_ID#", c => AllColumns(c).Select(x => (SqlValue[])
            [
                Def, Db(c, x.Table.Schema), S(x.Table.Name), S(x.Column.Name), N(x.At + 1), S(DefaultOf(x.Table, x.Column).Text), YesNo(x.Column.Nullable), S(DataType(x.Column.Type)), .. Described(x.Column.Type),
                S(x.View ? "" : KeyOf(x.Table, x.At)), S(Extra(x.Table, x.Column)), S(Privileges), S(x.Column.Comment ?? ""), S(x.Column.Generated ?? ""), None
            ])),
        View("STATISTICS", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME NON_UNIQUE# INDEX_SCHEMA INDEX_NAME SEQ_IN_INDEX# COLUMN_NAME COLLATION CARDINALITY# SUB_PART# PACKED NULLABLE INDEX_TYPE COMMENT INDEX_COMMENT IS_VISIBLE EXPRESSION", c =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.SelectMany(i => i.Columns.Select((_, n) =>
            {
                var p = Part(t, i, n);
                return new[]
                {
                    Def, Db(c, t.Schema), S(t.Name), N(i.Unique ? 0 : 1), Db(c, t.Schema), S(i.Name), N(n + 1), S(p.Name), S(p.Descending ? "D" : "A"), N(c.Root.Table(t.Id).Rows.Count), N(p.Length > 0 ? p.Length : null), None,
                    S(p.Nullable ? "YES" : ""), S(i.Method == "fulltext" ? "FULLTEXT" : "BTREE"), S(""), S(""), S("YES"), S(p.Expression)
                };
            })))),
        View("TABLE_CONSTRAINTS", "CONSTRAINT_CATALOG CONSTRAINT_SCHEMA CONSTRAINT_NAME TABLE_SCHEMA TABLE_NAME CONSTRAINT_TYPE ENFORCED", c =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.Where(i => i.Unique).Select(i => (i.Name, Type: i.Primary ? "PRIMARY KEY" : "UNIQUE", On: true)).Concat(t.Foreign.Select(f => (f.Name, Type: "FOREIGN KEY", On: true))).Concat(t.Checks.Select(k => (k.Name, Type: "CHECK", On: !k.Disabled)))
                .Select(k => new[] { Def, Db(c, t.Schema), S(k.Name), Db(c, t.Schema), S(t.Name), S(k.Type), YesNo(k.On) }))),
        View("KEY_COLUMN_USAGE", "CONSTRAINT_CATALOG CONSTRAINT_SCHEMA CONSTRAINT_NAME TABLE_CATALOG TABLE_SCHEMA TABLE_NAME COLUMN_NAME ORDINAL_POSITION# POSITION_IN_UNIQUE_CONSTRAINT# REFERENCED_TABLE_SCHEMA REFERENCED_TABLE_NAME REFERENCED_COLUMN_NAME", c =>
            c.Root.Catalog.Tables.SelectMany(t => t.Indexes.Where(i => i.Unique).SelectMany(i => i.Columns.Select((_, n) => new[] { Def, Db(c, t.Schema), S(i.Name), Def, Db(c, t.Schema), S(t.Name), S(Part(t, i, n).Name), N(n + 1), None, None, None, None }))
                .Concat(t.Foreign.SelectMany(f =>
                {
                    var (schema, name, columns) = Target(c, f);
                    return f.Columns.Select((k, n) => new[] { Def, Db(c, t.Schema), S(f.Name), Def, Db(c, t.Schema), S(t.Name), S(t.Columns[k].Name), N(n + 1), N(n + 1), Db(c, schema), S(name), S(columns[n]) });
                })))),
        View("REFERENTIAL_CONSTRAINTS", "CONSTRAINT_CATALOG CONSTRAINT_SCHEMA CONSTRAINT_NAME UNIQUE_CONSTRAINT_CATALOG UNIQUE_CONSTRAINT_SCHEMA UNIQUE_CONSTRAINT_NAME MATCH_OPTION UPDATE_RULE DELETE_RULE TABLE_NAME REFERENCED_TABLE_NAME", c =>
            c.Root.Catalog.Tables.SelectMany(t => t.Foreign.Select(f =>
            {
                var (schema, name, _) = Target(c, f);
                return new[] { Def, Db(c, t.Schema), S(f.Name), Def, Db(c, schema), S(f.Missing != null ? null : Information.KeyOf(c, f)?.Name), S("NONE"), S(Rule(f.OnUpdate)), S(Rule(f.OnDelete)), S(t.Name), S(name) };
            }))),
        View("CHECK_CONSTRAINTS", "CONSTRAINT_CATALOG CONSTRAINT_SCHEMA CONSTRAINT_NAME CHECK_CLAUSE", c => c.Root.Catalog.Tables.SelectMany(t => t.Checks.Select(k => new[] { Def, Db(c, t.Schema), S(k.Name), S($"({k.Sql})") }))),
        View("ROUTINES", "SPECIFIC_NAME ROUTINE_CATALOG ROUTINE_SCHEMA ROUTINE_NAME ROUTINE_TYPE DATA_TYPE CHARACTER_MAXIMUM_LENGTH# CHARACTER_OCTET_LENGTH# NUMERIC_PRECISION# NUMERIC_SCALE# DATETIME_PRECISION# CHARACTER_SET_NAME COLLATION_NAME DTD_IDENTIFIER " +
            "ROUTINE_BODY ROUTINE_DEFINITION EXTERNAL_NAME EXTERNAL_LANGUAGE PARAMETER_STYLE IS_DETERMINISTIC SQL_DATA_ACCESS SQL_PATH SECURITY_TYPE CREATED@ LAST_ALTERED@ SQL_MODE ROUTINE_COMMENT DEFINER CHARACTER_SET_CLIENT COLLATION_CONNECTION DATABASE_COLLATION", c =>
            c.Root.Catalog.Programs.Select(p => (SqlValue[])
            [
                S(p.Name), Def, Db(c, p.Schema), S(p.Name), S(p.Parsed.KindName), .. p.Parsed.Returns is { } r ? [S(DataType(r)), .. Described(r)] : new[] { S(""), None, None, None, None, None, None, None, None },
                S("SQL"), S(p.Parsed.BodyText), None, S("SQL"), S("SQL"), YesNo(p.Parsed.Deterministic), S(p.Access), None, S(p.AsInvoker ? "INVOKER" : "DEFINER"), Made, Made, S(p.Mode), S(p.Comment), S(Root), S(Utf8), S(General), S(General)
            ])),
        View("PARAMETERS", "SPECIFIC_CATALOG SPECIFIC_SCHEMA SPECIFIC_NAME ORDINAL_POSITION# PARAMETER_MODE PARAMETER_NAME DATA_TYPE CHARACTER_MAXIMUM_LENGTH# CHARACTER_OCTET_LENGTH# NUMERIC_PRECISION# NUMERIC_SCALE# DATETIME_PRECISION# CHARACTER_SET_NAME COLLATION_NAME DTD_IDENTIFIER ROUTINE_TYPE", c =>
            c.Root.Catalog.Programs.SelectMany(p => (p.Parsed.Returns is { } r ? new[] { (At: 0, Mode: (string?)null, Name: (string?)null, Type: r) } : []).Concat(p.Parsed.Parameters.Select((x, i) => (At: i + 1, Mode: (string?)x.Mode.ToString().ToUpperInvariant(), Name: (string?)x.Name, x.Type)))
                .Select(x => (SqlValue[])[Def, Db(c, p.Schema), S(p.Name), N(x.At), S(x.Mode), S(x.Name), S(DataType(x.Type)), .. Described(x.Type), S(p.Parsed.KindName)]))),
        View("TRIGGERS", "TRIGGER_CATALOG TRIGGER_SCHEMA TRIGGER_NAME EVENT_MANIPULATION EVENT_OBJECT_CATALOG EVENT_OBJECT_SCHEMA EVENT_OBJECT_TABLE ACTION_ORDER# ACTION_CONDITION ACTION_STATEMENT ACTION_ORIENTATION ACTION_TIMING ACTION_REFERENCE_OLD_TABLE ACTION_REFERENCE_NEW_TABLE " +
            "ACTION_REFERENCE_OLD_ROW ACTION_REFERENCE_NEW_ROW CREATED@ SQL_MODE DEFINER CHARACTER_SET_CLIENT COLLATION_CONNECTION DATABASE_COLLATION", c => Triggers(c).Select(x => new[]
            {
                Def, Db(c, x.Table.Schema), S(x.Trigger.Name), S(EventOf(x.Trigger, true)), Def, Db(c, x.Table.Schema), S(x.Table.Name), N(x.Order), None, S(x.Trigger.Program!.Parsed.BodyText), S("ROW"), S(x.Trigger.Time.ToString().ToUpperInvariant()),
                None, None, S("OLD"), S("NEW"), Made, S(x.Trigger.Program.Mode), S(Root), S(Utf8), S(General), S(General)
            })),
        View("ENGINES", "ENGINE SUPPORT COMMENT TRANSACTIONS XA SAVEPOINTS", _ => Engines!),
        View("CHARACTER_SETS", "CHARACTER_SET_NAME DEFAULT_COLLATE_NAME DESCRIPTION MAXLEN#", _ => [[S(Utf8), S(General), S("UTF-8 Unicode"), N(4)]]),
        View("COLLATIONS", "COLLATION_NAME CHARACTER_SET_NAME ID# IS_DEFAULT IS_COMPILED SORTLEN# PAD_ATTRIBUTE", _ => Collations!.Select(x => new[] { S(x.Name), S(Utf8), N(x.Id), S(x.Name == General ? "Yes" : ""), S("Yes"), N(1), S(x.Name.Contains("0900") ? "NO PAD" : "PAD SPACE") })),
        View("EVENTS", "EVENT_CATALOG EVENT_SCHEMA EVENT_NAME DEFINER TIME_ZONE EVENT_BODY EVENT_DEFINITION EVENT_TYPE EXECUTE_AT@ INTERVAL_VALUE INTERVAL_FIELD SQL_MODE STARTS@ ENDS@ STATUS ON_COMPLETION CREATED@ LAST_ALTERED@ LAST_EXECUTED@ EVENT_COMMENT ORIGINATOR# CHARACTER_SET_CLIENT COLLATION_CONNECTION DATABASE_COLLATION", Nothing),
        View("PARTITIONS", "TABLE_CATALOG TABLE_SCHEMA TABLE_NAME PARTITION_NAME SUBPARTITION_NAME PARTITION_ORDINAL_POSITION# PARTITION_METHOD PARTITION_EXPRESSION PARTITION_DESCRIPTION TABLE_ROWS#", Nothing)
    ];

    private static readonly SqlValue[][] Engines = [[S("InnoDB"), S("DEFAULT"), S("Supports transactions, row-level locking, and foreign keys"), S("YES"), S("YES"), S("YES")]];
    private static readonly (string Name, int Id)[] Collations = [(General, 255), ("utf8mb4_bin", 46), ("utf8mb4_general_ci", 45), ("utf8mb4_unicode_ci", 224), ("utf8mb4_0900_as_cs", 278), ("utf8mb4_0900_as_ci", 305), ("utf8mb4_0900_bin", 309), ("utf8mb4_unicode_520_ci", 246)];

    private static IEnumerable<string> Schemas(Ctx c) => c.Root.Catalog.Schemas.Select(c.Root.Catalog.Shown).Append("information_schema").Order(StringComparer.OrdinalIgnoreCase);

    public static Information? Find(string name) => Array.Find(All, v => Same(v.Name, name));

    // ---- SHOW

    public static Information Show(Binder b, Catalog catalog, string schema, ShowTable s)
    {
        if (s.Db != null)
        {
            if (Same(s.Db, "information_schema")) schema = "information_schema";
            else schema = catalog.Schema(s.Db) ?? throw Err.Make("42000", $"Unknown database '{s.Db}'.", s.Pos).As(1049);
        }
        var name = s.Of ?? new ObjectName(null, "");
        if (name.Schema == null && s.Db != null) name = name with { Schema = schema };
        var like = s.Like == null ? "" : $" ({s.Like})";
        var info = s.Kind switch
        {
            "TABLES" => new Information("SHOW", [new Col($"Tables_in_{catalog.Shown(schema)}{like}", SqlType.VarChar)], c => Names(c).Select(n => new[] { n[0] })),
            "FULL TABLES" => new Information("SHOW", [new Col($"Tables_in_{catalog.Shown(schema)}{like}", SqlType.VarChar), new Col("Table_type", SqlType.VarChar)], Names),
            "DATABASES" => new Information("SHOW", [new Col("Database" + like, SqlType.VarChar)], c => Schemas(c).Select(n => new[] { S(n) })),
            "COLUMNS" => Fields(false),
            "FULL COLUMNS" => Fields(true),
            "INDEX" => Indexes(Table()),
            "CREATE TABLE" => b.Find<ViewDef>(name) is { } v ? ViewOf(v) : Table() is var t ? View("SHOW", "Table Create~Table", c => [[S(t.Name), S(Written(c, t))]]) : null!,
            "CREATE VIEW" => ViewOf(b.Find<ViewDef>(name) ?? (b.Find<TableDef>(name) != null ? throw Err.Make("HY000", $"'{name}' is not VIEW.", s.Pos).As(1347) : throw NoTable())),
            "CREATE DATABASE" => Made(catalog.Schema(name.Name) ?? throw Err.Make("42000", $"Unknown database '{name.Name}'.", s.Pos).As(1049)),
            "VARIABLES" => View("SHOW", "Variable_name Value", c => c.Session.SettingsMy().Select(x => new[] { S(x.Name), S(x.Value) })),
            "STATUS" => View("SHOW", "Variable_name Value", _ => [[S("Threads_connected"), S("1")], [S("Threads_running"), S("1")], [S("Uptime"), S((Environment.TickCount64 / 1000).ToString(Inv))]]),
            "TABLE STATUS" => View("SHOW", "Name Engine Version# Row_format Rows# Avg_row_length# Data_length# Max_data_length# Index_length# Data_free# Auto_increment# Create_time@ Update_time@ Check_time@ Collation Checksum# Create_options Comment",
                c => Find("TABLES")!.Rows(c).Where(r => Same(r[1].AsString, catalog.Shown(schema))).Select(r => (SqlValue[])[r[2], .. r[4..]])),
            "WARNINGS" or "ERRORS" => View("SHOW", "Level Code# Message", c => c.Session.FailedMy is { } e ? [[S("Error"), N(e.Number), S(e.Message)]] : []),
            "COUNT WARNINGS" or "COUNT ERRORS" => View("SHOW", $"@@session.{s.Kind[6..^1].ToLowerInvariant()}_count#", c => [[N(c.Session.FailedMy == null ? 0 : 1)]]),
            "ENGINES" => View("SHOW", "Engine Support Comment Transactions XA Savepoints", _ => Engines),
            "COLLATION" => View("SHOW", "Collation Charset Id# Default Compiled Sortlen# Pad_attribute", c => Find("COLLATIONS")!.Rows(c)),
            "CHARACTER SET" => View("SHOW", "Charset Description Default~collation Maxlen#", _ => [[S(Utf8), S("UTF-8 Unicode"), S(General), N(4)]]),
            "GRANTS" => View("SHOW", "Grants~for~root@%", _ => [[S("GRANT ALL PRIVILEGES ON *.* TO `root`@`%` WITH GRANT OPTION")]]),
            "PROCESSLIST" => View("SHOW", "Id# User Host db Command Time# State Info", c => [[N(c.Session.ConnectionId), S("root"), S("localhost"), Db(c, c.Session.Schema), S("Query"), N(0), S("init"), None]]),
            "CREATE PROCEDURE" or "CREATE FUNCTION" => Program(s.Kind == "CREATE FUNCTION" ? MyProgram.Function : MyProgram.Procedure),
            "CREATE TRIGGER" => TriggerOf(),
            "PROCEDURE STATUS" or "FUNCTION STATUS" => View("SHOW", "Db Name Type Language Definer Modified@ Created@ Security_type Comment character_set_client collation_connection Database~Collation", c =>
                c.Root.Catalog.Programs.Where(p => s.Kind.StartsWith(p.Parsed.KindName)).Select(p => new[] { Db(c, p.Schema), S(p.Name), S(p.Parsed.KindName), S("SQL"), S(Root), MySqlCatalog.Made, MySqlCatalog.Made, S(p.AsInvoker ? "INVOKER" : "DEFINER"), S(p.Comment), S(Utf8), S(General), S(General) })),
            "TRIGGERS" => View("SHOW", "Trigger Event Table Statement Timing Created@ sql_mode Definer character_set_client collation_connection Database~Collation", c => Triggers(c).Where(x => x.Table.Schema == schema)
                .Select(x => new[] { S(x.Trigger.Name), S(EventOf(x.Trigger, true)), S(x.Table.Name), S(x.Trigger.Program!.Parsed.BodyText), S(x.Trigger.Time.ToString().ToUpperInvariant()), MySqlCatalog.Made, S(x.Trigger.Program.Mode), S(Root), S(Utf8), S(General), S(General) })),
            "EVENTS" => View("SHOW", "Db Name Definer Time~zone Type Execute~at@ Interval~value Interval~field Starts@ Ends@ Status Originator# character_set_client collation_connection Database~Collation", Nothing),
            // Nothing is analyzed, repaired or optimized
            "ANALYZE" or "OPTIMIZE" or "CHECK" or "REPAIR" => Table() is var t ? View("SHOW", "Table Op Msg_type Msg_text", c => [[S($"{catalog.Shown(t.Schema)}.{t.Name}"), S(s.Kind.ToLowerInvariant()), S("status"), S("OK")]]) : null!,
            _ => throw Err.Unsupported("SHOW " + s.Kind, s.Pos)
        };
        if (s.Like == null) return info;
        var test = MySqlText.Like(s.Like, null, SqlValue.MySql);
        var tested = s.Kind == "TRIGGERS" ? 2 : s.Kind is "PROCEDURE STATUS" or "FUNCTION STATUS" ? 1 : 0;
        return info with { Rows = c => info.Rows(c).Where(r => test(r[tested].AsString)) };

        Information Program(char kind)
        {
            var word = kind == MyProgram.Function ? "Function" : "Procedure";
            var p = catalog.Program(name.Schema ?? schema, name.Name, kind) ?? throw Err.Make("42000", $"{word.ToUpperInvariant()} {name.Name} does not exist.", s.Pos).As(1305);
            return View("SHOW", $"{word} sql_mode Create~{word} character_set_client collation_connection Database~Collation", _ => [[S(p.Name), S(p.Mode), S(Written(p)), S(Utf8), S(General), S(General)]]);
        }

        Information TriggerOf()
        {
            var own = name.Schema == null ? schema : catalog.Schema(name.Schema);
            var g = catalog.Tables.Where(t => t.Schema == own).SelectMany(t => t.Triggers).FirstOrDefault(g => Same(g.Name, name.Name)) ?? throw Err.Make("HY000", "Trigger does not exist.", s.Pos).As(1360);
            return View("SHOW", "Trigger sql_mode SQL~Original~Statement character_set_client collation_connection Database~Collation Created@", _ => [[S(g.Name), S(g.Program!.Mode), S(Written(g.Program)), S(Utf8), S(General), S(General), MySqlCatalog.Made]]);
        }

        DnpDbException NoTable() => Err.Make("42S02", $"Table '{catalog.Shown(name.Schema ?? schema)}.{name.Name}' doesn't exist.", s.Pos).As(1146);
        TableDef Table() => b.Find<TableDef>(name) ?? (b.Find<ViewDef>(name) is { } v ? OfView(new Binder(b.Root, v.Schema, [], false), v) : name.Schema is { } own && Same(own, "information_schema") && Find(name.Name) is { } i
            ? new TableDef(0, own, i.Name, [.. i.Cols.Select(c => new ColumnDef(c.Name, c.Type))]) { Dialect = b.Dialect } : throw NoTable());

        IEnumerable<SqlValue[]> Names(Ctx c) => Same(schema, "information_schema") ? All.Select(v => new[] { S(v.Name), S("SYSTEM VIEW") })
            : c.Root.Catalog.Tables.Where(t => t.Schema == schema).Select(t => (t.Name, "BASE TABLE")).Concat(c.Root.Catalog.Views.Where(v => v.Schema == schema).Select(v => (v.Name, "VIEW")))
                .OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => new[] { S(n.Name), S(n.Item2) });

        Information Fields(bool full)
        {
            var t = Table();
            return View("SHOW", full ? "Field Type Collation Null Key Default Extra Privileges Comment" : "Field Type Null Key Default Extra", _ => t.Columns.Select((x, i) => (x, i)).Where(p => !p.x.Hidden).Select(p =>
            {
                var (x, i) = p;
                SqlValue type = S(MySqlText.NameOf(x.Type)), nullable = YesNo(x.Nullable), key = S(KeyOf(t, i)), value = S(DefaultOf(t, x).Text), extra = S(Extra(t, x));
                return full ? new[] { S(x.Name), type, Described(x.Type)[6], nullable, key, value, extra, S(Privileges), S(x.Comment ?? "") } : [S(x.Name), type, nullable, key, value, extra];
            }));
        }

        static Information Indexes(TableDef t) => View("SHOW", "Table Non_unique# Key_name Seq_in_index# Column_name Collation Cardinality# Sub_part# Packed Null Index_type Comment Index_comment Visible Expression", c =>
            t.Indexes.OrderBy(i => i.Primary ? 0 : i.Unique ? 1 : 2).SelectMany(i => i.Columns.Select((_, n) =>
            {
                var p = Part(t, i, n);
                return new[]
                {
                    S(t.Name), N(i.Unique ? 0 : 1), S(i.Name), N(n + 1), S(p.Name), S(p.Descending ? "D" : "A"), N(c.Root.Table(t.Id).Rows.Count), N(p.Length > 0 ? p.Length : null), None, S(p.Nullable ? "YES" : ""),
                    S(i.Method == "fulltext" ? "FULLTEXT" : "BTREE"), S(""), S(""), S("YES"), S(p.Expression)
                };
            })));

        static Information ViewOf(ViewDef v) => View("SHOW", "View Create~View character_set_client collation_connection", _ => [[S(v.Name), S(Written(v)), S(Utf8), S(General)]]);
        Information Made(string known) => View("SHOW", "Database Create~Database", _ => [[S(catalog.Shown(known)), S($"CREATE DATABASE {Q(catalog.Shown(known))} /*!40100 DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci */ /*!80016 DEFAULT ENCRYPTION='N' */")]]);
    }
}
