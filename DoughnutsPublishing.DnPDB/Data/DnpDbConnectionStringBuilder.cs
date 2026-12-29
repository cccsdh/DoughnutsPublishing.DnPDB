using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace DoughnutsPublishing.DnPDB;

/// <summary>
/// The settings of a connection. <c>Database=name</c> is shared by name within the process, <c>Database=:memory:</c> belongs to one
/// connection, and <c>File=path</c> survives the process and can be open in several at once. <c>Server=host;Database=name</c> is a database of a <see cref="DnpServer"/>.
/// </summary>
public sealed class DnpDbConnectionStringBuilder : DbConnectionStringBuilder
{
    /// <summary>The name of a database that belongs to one connection.</summary>
    public const string Memory = ":memory:";

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Database"] = "Database", ["Initial Catalog"] = "Database", ["File"] = "File", ["Data Source"] = "File", ["DataSource"] = "File", ["Filename"] = "File",
        ["Keep Alive"] = "Keep Alive", ["KeepAlive"] = "Keep Alive", ["Lock Timeout"] = "Lock Timeout", ["LockTimeout"] = "Lock Timeout",
        ["Command Timeout"] = "Command Timeout", ["CommandTimeout"] = "Command Timeout", ["Strict"] = "Strict", ["Dialect"] = "Dialect", ["Create"] = "Create", ["Sync"] = "Sync",
        ["Close Delay"] = "Close Delay", ["CloseDelay"] = "Close Delay",
        ["Server"] = "Server", ["Host"] = "Server", ["Port"] = "Port", ["Password"] = "Password", ["Pwd"] = "Password",
        ["Connect Timeout"] = "Connect Timeout", ["ConnectTimeout"] = "Connect Timeout", ["Connection Timeout"] = "Connect Timeout"
    };

    public DnpDbConnectionStringBuilder() { }
    public DnpDbConnectionStringBuilder(string? connectionString) => ConnectionString = connectionString ?? "";

    private static string Name(string keyword) => Names.TryGetValue(keyword, out var name) ? name
        : throw new ArgumentException($"Unknown connection setting '{keyword}'. Known are {string.Join(", ", Names.Values.Distinct())}.", nameof(keyword));

    [AllowNull]
    public override object this[string keyword]
    {
        get => base.TryGetValue(Name(keyword), out var value) ? value : "";
        set
        {
            var name = Name(keyword);
            if (value is string s) Check(name, s);
            if (value is DnpDialect d) value = Engine.Dialect.Of(d).Name;
            base[name] = value is bool b ? (b ? "true" : "false") : value;
        }
    }

    // So that a mistake shows where it is made
    private static void Check(string name, string value)
    {
        if (name is "Keep Alive" or "Strict" or "Create" or "Sync") ToBool(name, value);
        if (name is "Lock Timeout" or "Command Timeout" or "Close Delay" or "Connect Timeout") ToInt(name, value);
        if (name == "Dialect") ToDialect(value);
        if (name == "Port" && ToInt(name, value) is < 1 or > 65535) throw new ArgumentException("Port is a number from 1 to 65535.");
    }

    private static bool ToBool(string name, string s) => s.ToLowerInvariant() switch
    {
        "true" or "yes" or "1" => true,
        "false" or "no" or "0" => false,
        _ => throw new ArgumentException($"{name} is true or false, not '{s}'.")
    };

    private static DnpDialect ToDialect(string s) => Engine.Dialect.Find(s)?.Id ?? throw new ArgumentException($"Dialect is one of {Engine.Dialect.Names}, not '{s}'.");

    private static int ToInt(string name, string s) =>
        int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n >= -1 ? n : throw new ArgumentException($"{name} is a number of seconds, not '{s}'.");

    private string? Text(string name) => base.TryGetValue(name, out var v) && v.ToString() is { Length: > 0 } s ? s : null;
    private bool Flag(string name, bool otherwise) => Text(name) is { } s ? ToBool(name, s) : otherwise;
    private int Number(string name, int otherwise) => Text(name) is { } s ? ToInt(name, s) : otherwise;

    /// <summary>The name of a database in memory. With neither this nor <see cref="File"/>, the database belongs to the connection.</summary>
    [DefaultValue(Memory)] public string Database { get => Text("Database") ?? (File == null ? Memory : Path.GetFileNameWithoutExtension(File)); set => this["Database"] = value; }
    /// <summary>The path of a database file, relative to the working directory of the process.</summary>
    public string? File { get => Text("File"); set => this["File"] = value; }
    /// <summary>Whether a named database stays when its last connection closes. Default false.</summary>
    public bool KeepAlive { get => Flag("Keep Alive", false); set => this["Keep Alive"] = value; }
    /// <summary>How many seconds to wait for another writer; -1 is without end. Default 15.</summary>
    public int LockTimeout { get => Number("Lock Timeout", 15); set => this["Lock Timeout"] = value; }
    /// <summary>The timeout of new commands in seconds; 0 is none. Default 30.</summary>
    public int CommandTimeout { get => Number("Command Timeout", 30); set => this["Command Timeout"] = value; }
    /// <summary>Whether to reject everything that is not in the ISO standard. Default false.</summary>
    public bool Strict { get => Flag("Strict", false); set => this["Strict"] = value; }
    /// <summary>
    /// Whose SQL the database understands besides ISO SQL. It is set by the connection that creates the database, which keeps it. Others
    /// can leave it out; naming another one is an error. Without it, a new database is <see cref="DnpDialect.Iso"/>.
    /// </summary>
    public DnpDialect? Dialect { get => Text("Dialect") is { } s ? ToDialect(s) : null; set { if (value is { } d) this["Dialect"] = d; else Remove("Dialect"); } }
    /// <summary>Whether opening may create a file. Default true.</summary>
    public bool Create { get => Flag("Create", true); set => this["Create"] = value; }
    /// <summary>Whether each commit waits for the disk, so that it also survives a power failure. Default false, which survives the end of the process.</summary>
    public bool Sync { get => Flag("Sync", false); set => this["Sync"] = value; }
    /// <summary>How many seconds a database file stays open after its last connection closes, which makes opening it again fast. Default 2.</summary>
    public int CloseDelay { get => Number("Close Delay", 2); set => this["Close Delay"] = value; }

    /// <summary>The computer with a <see cref="DnpServer"/>. Without one, the database is in this process.</summary>
    public string? Server { get => Text("Server"); set => this["Server"] = value; }
    /// <summary>The port of the server. Default 9193.</summary>
    public int Port { get => Number("Port", Engine.Wire.DefaultPort); set => this["Port"] = value; }
    /// <summary>The password of the server.</summary>
    [PasswordPropertyText(true)] public string Password { get => Text("Password") ?? ""; set => this["Password"] = value; }
    /// <summary>How many seconds to wait for the server when connecting. Default 15.</summary>
    public int ConnectTimeout { get => Number("Connect Timeout", 15); set => this["Connect Timeout"] = value; }

    /// <summary>Settings that contradict each other are a mistake that would otherwise use the wrong database.</summary>
    internal DnpDbConnectionStringBuilder Validated()
    {
        if (Server != null && File != null) throw new ArgumentException("With Server, a database has a name rather than a path: Database=name. The server decides where its files are.");
        if (Server == null && (ContainsKey("Port") || ContainsKey("Password"))) throw new ArgumentException("Port and Password belong to a Server, and the connection string has none.");
        if (Strict && Dialect is not (null or DnpDialect.Iso)) throw new ArgumentException("Strict allows only ISO SQL, so it does not go together with another Dialect.");
        return this;
    }

    public override bool ContainsKey(string keyword) => Names.TryGetValue(keyword, out var name) && base.ContainsKey(name);
    public override bool Remove(string keyword) => Names.TryGetValue(keyword, out var name) && base.Remove(name);
    public override bool TryGetValue(string keyword, [NotNullWhen(true)] out object? value)
    {
        value = null;
        return Names.TryGetValue(keyword, out var name) && base.TryGetValue(name, out value);
    }
}
