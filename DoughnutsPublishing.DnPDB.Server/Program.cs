using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using DoughnutsPublishing.DnPDB;

const string Help = """
    Lets programs share DnPDB databases. They connect with Server=localhost;Database=name.

    dnpdb [--directory PATH] [--port NUMBER] [--listen ADDRESS] [--sync] [--files]

      --directory PATH   Keep each database in a file in this directory. Without it they are in memory, until the server stops.
      --port NUMBER      Default 9193.
      --listen ADDRESS   Default 127.0.0.1, which only this computer can reach. 0.0.0.0 is all addresses, and needs a password.
      --sync             Wait for the disk at each commit, to survive a power failure.
      --files            Let clients read and write files of this computer, with COPY, read_csv and the like of the DuckDB dialect.

    Set the environment variable DNPDB_PASSWORD to ask clients for a password.
    """;

var options = new DnpServerOptions { Password = Environment.GetEnvironmentVariable("DNPDB_PASSWORD") };
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--help" or "-h" or "-?": Console.WriteLine(Help); return 0;
        case "--sync": options.Sync = true; break;
        case "--files": options.AllowFiles = true; break;
        case "--directory" when i + 1 < args.Length: options.Directory = args[++i]; break;
        case "--port" when i + 1 < args.Length && ushort.TryParse(args[i + 1], out var port): options.Port = port; i++; break;
        case "--listen" when i + 1 < args.Length && IPAddress.TryParse(args[i + 1], out var address): options.Address = address; i++; break;
        default:
            Console.Error.WriteLine($"'{args[i]}' is unknown, or has no valid value.\n\n{Help}");
            return 2;
    }
}

DnpServer server;
try { server = DnpServer.Start(options); }
catch (Exception ex) when (ex is SocketException or ArgumentException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(ex is SocketException ? $"Cannot listen on {options.Address}:{options.Port}: {ex.Message}" : ex.Message);
    return 1;
}

using var stopped = new ManualResetEventSlim();
void Stop(PosixSignalContext c) { c.Cancel = true; stopped.Set(); }
// Ctrl+C, a request to end, a closed console window, and Ctrl+Break
var signals = new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT }.Select(s => PosixSignalRegistration.Create(s, Stop)).ToList();
Console.WriteLine($"DnPDB listens on {options.Address}:{server.Port}. Databases are {(options.Directory is { } d ? "in " + Path.GetFullPath(d) : "in memory")}. Press Ctrl+C to stop.");
stopped.Wait();
server.Dispose();
signals.ForEach(s => s.Dispose());
Console.WriteLine("Stopped.");
return 0;
