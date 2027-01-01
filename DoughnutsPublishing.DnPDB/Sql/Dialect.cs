using DoughnutsPublishing.DnPDB.Engine;

namespace DoughnutsPublishing.DnPDB
{
    /// <summary>Whose SQL a database understands besides ISO SQL, and whose behaviour it takes over where the two differ.</summary>
    public enum DnpDialect
    {
        /// <summary>ISO SQL only.</summary>
        Iso,
        /// <summary>IBM Db2 for Linux, UNIX and Windows.</summary>
        Db2,
        /// <summary>Microsoft SQL Server.</summary>
        SqlServer,
        /// <summary>PostgreSQL.</summary>
        PostgreSql,
        /// <summary>MySQL.</summary>
        MySql,
        /// <summary>Oracle Database.</summary>
        Oracle,
        /// <summary>DuckDB.</summary>
        DuckDb,
        /// <summary>Firebird, with its SQL dialect 3.</summary>
        Firebird
    }
}

namespace DoughnutsPublishing.DnPDB.Engine
{
    [Flags]
    internal enum LexModes : byte
    {
        None,
        /// <summary>"name" is a name, not a string.</summary>
        AnsiQuotes = 1,
        /// <summary>|| joins strings, and is not OR.</summary>
        PipesAsConcat = 2,
        /// <summary>A backslash in a string is a character like any other.</summary>
        NoBackslashEscapes = 4
    }

    /// <summary>
    /// What differs from ISO SQL. It belongs to a database rather than to a connection, because defaults, checks and views are kept as
    /// text, and because the order of an index depends on how strings compare.
    /// </summary>
    internal sealed class Dialect
    {
        // Each is made when first asked for, as most programs use one
        public static readonly Dialect Iso = new(DnpDialect.Iso, "ISO");

        public static Dialect Db2 => Db2_.Value;
        private static class Db2_ { public static readonly Dialect Value = new(DnpDialect.Db2, "DB2")
            {
                Db2Syntax = true, NullsHigh = true, Strings = SqlValue.Padded, ConvertsImplicitly = true, TruncatesDecimals = true, DecimalDurations = true, ImplicitSchemas = true, ReadsText = Db2Text.Read, WritesText = Db2Text.Write,
                UniqueNulls = true, DropsReferences = true, IdentityStays = true, WholeAggregates = true, RemembersNumbers = true, Functions = Db2Functions.Bind, Views = Db2Catalog.Find
            }; }

        public static Dialect SqlServer => SqlServer_.Value;
        private static class SqlServer_ { public static readonly Dialect Value = new(DnpDialect.SqlServer, "SQLSERVER")
            {
                TSql = true, Names = StringComparer.OrdinalIgnoreCase, DefaultSchema = "dbo", Strings = SqlValue.Padded | SqlValue.NoCase | SqlValue.Guids, Functions = SqlServerFunctions.Bind, Views = SqlServerCatalog.Find, ConvertsImplicitly = true, UniqueNulls = true, WholeAggregates = true, RemembersNumbers = true
            }; }

        public static Dialect PostgreSql => PostgreSql_.Value;
        private static class PostgreSql_ { public static readonly Dialect Value = new(DnpDialect.PostgreSql, "POSTGRESQL")
            {
                Postgres = true, LowerNames = true, DefaultSchema = "public", NullsHigh = true, Strings = SqlValue.Linguistic, RemembersNumbers = true, IdentityStays = true, Views = PostgreSqlCatalog.Find
            }; }

        public static Dialect MySqlServer => MySqlServer_.Value;
        private static class MySqlServer_ { public static readonly Dialect Value = OfMySql(LexModes.None); }

        private static Dialect[] MySqlModes => MySqlModes_.Value;
        private static class MySqlModes_ { public static readonly Dialect[] Value = [MySqlServer, .. Enumerable.Range(1, 7).Select(m => OfMySql((LexModes)m))]; }

        private static Dialect OfMySql(LexModes modes) => new(DnpDialect.MySql, "MYSQL")
        {
            MySql = true, Modes = modes, Names = StringComparer.OrdinalIgnoreCase, DefaultSchema = "main", Strings = SqlValue.MySql, RemembersNumbers = true, Functions = MySqlFunctions.Bind
        };

        public static Dialect OracleServer => OracleServer_.Value;
        private static class OracleServer_ { public static readonly Dialect Value = new(DnpDialect.Oracle, "ORACLE")
            {
                Oracle = true, DefaultSchema = "MAIN", NullsHigh = true, EmptyIsNull = true, RemembersNumbers = true, IdentityStays = true, Functions = OracleFunctions.Bind, Views = OracleCatalog.Find
            }; }

        public static Dialect DuckDbServer => DuckDbServer_.Value;
        private static class DuckDbServer_ { public static readonly Dialect Value = new(DnpDialect.DuckDb, "DUCKDB")
            {
                Duck = true, Names = StringComparer.OrdinalIgnoreCase, DefaultSchema = "main", RemembersNumbers = true, IdentityStays = true, Functions = DuckDbFunctions.Bind
            }; }

        public static Dialect FirebirdServer => FirebirdServer_.Value;
        private static class FirebirdServer_ { public static readonly Dialect Value = new(DnpDialect.Firebird, "FIREBIRD")
            {
                Firebird = true, Strings = SqlValue.Padded, RemembersNumbers = true, IdentityStays = true, Functions = FirebirdFunctions.Bind, Views = FirebirdCatalog.Find
            }; }

        private static Dialect[] All => All_.Value;
        private static class All_ { public static readonly Dialect[] Value = [Iso, Db2, SqlServer, PostgreSql, MySqlServer, OracleServer, DuckDbServer, FirebirdServer]; }

        private Dialect(DnpDialect id, string name) => (Id, Name) = (id, name);

        public DnpDialect Id { get; }
        public string Name { get; }

        // ---- Syntax

        /// <summary>Special registers, labeled durations, isolation clauses, storage clauses and the like.</summary>
        public bool Db2Syntax { get; private init; }
        /// <summary>Names in brackets, TOP, statements without semicolons, batches with variables and the like.</summary>
        public bool TSql { get; private init; }
        /// <summary>Casts with ::, strings in dollars, operators such as @> and ->>, LIMIT and the like.</summary>
        public bool Postgres { get; private init; }
        /// <summary>Names in backticks, strings in double quotes, conditions as numbers, LIMIT and the like.</summary>
        public bool MySql { get; private init; }
        /// <summary>DUAL, ROWNUM, (+), PL/SQL and the like.</summary>
        public bool Oracle { get; private init; }
        /// <summary>Lists in brackets, names of columns that are the text of their expression, and much of what PostgreSQL has.</summary>
        public bool Duck { get; private init; }
        /// <summary>RDB$DATABASE, FIRST and SKIP, CONTAINING, PSQL and the like.</summary>
        public bool Firebird { get; private init; }
        /// <summary>What sql_mode of MySQL says about reading text. Definitions keep it with their text.</summary>
        public LexModes Modes { get; private init; }
        /// <summary>The same dialect that reads text in another way.</summary>
        public Dialect With(LexModes modes) => modes == Modes ? this : MySqlModes[(int)modes];

        // ---- Names

        /// <summary>How names compare. If they do without regard to case, a name that is not quoted keeps the case it was written in; otherwise it gets upper case, or lower case with <see cref="LowerNames"/>.</summary>
        public StringComparer Names { get; private init; } = StringComparer.Ordinal;
        public bool KeepsCase => Names != StringComparer.Ordinal;
        public bool LowerNames { get; private init; }
        public bool Same(string? a, string? b) => Names.Equals(a, b);
        /// <summary>The schema of names without one.</summary>
        public string DefaultSchema { get; private init; } = "PUBLIC";

        // ---- Behaviour

        /// <summary>Whether NULL sorts above all values, rather than below.</summary>
        public bool NullsHigh { get; private init; }
        /// <summary>Whether a string without characters is NULL.</summary>
        public bool EmptyIsNull { get; private init; }
        /// <summary>How strings compare, as in <see cref="SqlValue.Marked"/>.</summary>
        public short Strings { get; private init; }
        /// <summary>Whether strings compare as if the shorter one had blanks at its end.</summary>
        public bool PadsStrings => (Strings & SqlValue.Padded) != 0;
        /// <summary>Whether strings carry a mark that says how they compare.</summary>
        public bool MarksStrings => Strings != 0;
        public bool IgnoresCase => (Strings & SqlValue.NoCase) != 0;
        /// <summary>Whether strings become numbers, dates and times, and the other way round, without a CAST.</summary>
        public bool ConvertsImplicitly { get; private init; }
        /// <summary>Whether decimals that do not fit are cut off, rather than rounded.</summary>
        public bool TruncatesDecimals { get; private init; }
        /// <summary>Whether the difference of two dates is a number such as 10203, for 1 year, 2 months and 3 days.</summary>
        public bool DecimalDurations { get; private init; }
        /// <summary>Whether a schema comes into being when something is created in it.</summary>
        public bool ImplicitSchemas { get; private init; }
        /// <summary>Whether NULL can be in a unique index only once.</summary>
        public bool UniqueNulls { get; private init; }
        /// <summary>Whether DROP TABLE takes the foreign keys that refer to the table with it.</summary>
        public bool DropsReferences { get; private init; }
        /// <summary>Whether an identity column goes on counting from its own last number after a value that was given.</summary>
        public bool IdentityStays { get; private init; }
        /// <summary>Whether COUNT, SUM and AVG of whole numbers have the type of a whole number.</summary>
        public bool WholeAggregates { get; private init; }
        /// <summary>Whether a session can ask for the number it was given last.</summary>
        public bool RemembersNumbers { get; private init; }

        /// <summary>Reads a string as a date, time or timestamp; null when it is none. Without this, as ISO SQL does.</summary>
        public Func<string, SqlType, SqlValue?>? ReadsText { get; private init; }
        /// <summary>The text of a value that is not a string. Without this, as ISO SQL does.</summary>
        public Func<SqlValue, SqlType, string>? WritesText { get; private init; }

        /// <summary>Functions that ISO SQL does not have, or that do something else there; null for others.</summary>
        public Func<Binder, FunctionExpr, X[], X?>? Functions { get; private init; }
        /// <summary>Finds a system view by schema and name.</summary>
        public Func<string, string, Information?>? Views { get; private init; }

        public static Dialect Of(DnpDialect id) => id == DnpDialect.Iso ? Iso : Array.Find(All, d => d.Id == id) ?? throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown dialect.");
        public static Dialect? Find(string name) => Array.Find(All, d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        public static string Known => string.Join(", ", All.Select(d => d.Name));

        public SqlValue String(string text) => SqlValue.Str(text).Marked(Strings);

        public SqlValue Own(in SqlValue v) => MarksStrings ? v.Marked(Strings) : EmptyIsNull && v.Kind == Kind.String && v.AsString.Length == 0 ? SqlValue.Null : Duck && v.Kind == Kind.Double ? SqlValue.DblHigh(v.AsDouble) : v;
        /// <summary>Marks the strings of a row that comes from a file, so that they compare as the dialect wants.</summary>
        public SqlValue[] Own(SqlValue[] row)
        {
            if (MarksStrings) for (var i = 0; i < row.Length; i++) row[i] = row[i].Marked(Strings);
            else if (EmptyIsNull || Duck) for (var i = 0; i < row.Length; i++) row[i] = Own(row[i]);
            return row;
        }

        /// <summary>A connection that names another dialect than the database has would get answers that it does not expect.</summary>
        public void Check(DnpDialect? wanted, string database)
        {
            if (wanted is { } w && w != Id) throw Err.Make("08004", $"The database {database} has the dialect {Name}, not {Of(w).Name}. A database keeps the dialect it was created with.");
        }
    }
}
