using DoughnutsPublishing.DnPDB.Engine;

namespace DoughnutsPublishing.DnPDB
{
    /// <summary>Whose SQL a database understands besides ISO SQL, and whose behaviour it takes over where the two differ.</summary>
    public enum DnpDialect
    {
        /// <summary>ISO SQL only.</summary>
        Iso,
        /// <summary>IBM Db2 for Linux, UNIX and Windows.</summary>
        Db2
    }
}

namespace DoughnutsPublishing.DnPDB.Engine
{
    /// <summary>
    /// What differs from ISO SQL. It belongs to a database rather than to a connection, because defaults, checks and views are kept as
    /// text, and because the order of an index depends on how strings compare.
    /// </summary>
    internal sealed class Dialect
    {
        public static readonly Dialect Iso = new(DnpDialect.Iso, "ISO");

        public static readonly Dialect Db2 = new(DnpDialect.Db2, "DB2")
        {
            Db2Syntax = true, NullsHigh = true, PadsStrings = true, ConvertsImplicitly = true, TruncatesDecimals = true, DecimalDurations = true, ImplicitSchemas = true, ReadsText = Db2Text.Read, WritesText = Db2Text.Write,
            UniqueNulls = true, DropsReferences = true, IdentityStays = true, WholeAggregates = true, RemembersNumbers = true, Functions = Db2Functions.Bind, Views = Db2Catalog.Find
        };

        private static readonly Dialect[] All = [Iso, Db2];

        private Dialect(DnpDialect id, string name) => (Id, Name) = (id, name);

        public DnpDialect Id { get; }
        public string Name { get; }

        // ---- Syntax

        /// <summary>Special registers, labeled durations, isolation clauses, storage clauses and the like.</summary>
        public bool Db2Syntax { get; private init; }

        // ---- Behaviour

        /// <summary>Whether NULL sorts above all values, rather than below.</summary>
        public bool NullsHigh { get; private init; }
        /// <summary>Whether strings compare as if the shorter one had blanks at its end.</summary>
        public bool PadsStrings { get; private init; }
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

        public static Dialect Of(DnpDialect id) => Array.Find(All, d => d.Id == id) ?? throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown dialect.");
        public static Dialect? Find(string name) => Array.Find(All, d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        public static string Names => string.Join(", ", All.Select(d => d.Name));

        public SqlValue String(string text) => PadsStrings ? SqlValue.Str(text).Padded() : SqlValue.Str(text);

        /// <summary>Marks the strings of a row that comes from a file, so that they compare as the dialect wants.</summary>
        public SqlValue[] Own(SqlValue[] row)
        {
            if (PadsStrings) for (var i = 0; i < row.Length; i++) row[i] = row[i].Padded();
            return row;
        }

        /// <summary>A connection that names another dialect than the database has would get answers that it does not expect.</summary>
        public void Check(DnpDialect? wanted, string database)
        {
            if (wanted is { } w && w != Id) throw Err.Make("08004", $"The database {database} has the dialect {Name}, not {Of(w).Name}. A database keeps the dialect it was created with.");
        }
    }
}
