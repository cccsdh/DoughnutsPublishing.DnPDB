using System.Diagnostics;
using System.Text;

/// <summary>IBM's Db2 Community Edition in a container, asked through its own Java and JDBC driver.</summary>
internal sealed class Db2(string container, string database) : IDatabase
{
    // Whatever version the container has
    private const string Java = "$(ls -d /opt/ibm/db2/V*/java | tail -1)";

    private readonly Process _runner = Process.Start(new ProcessStartInfo("docker", ["exec", "-i", container, "su", "-", "db2inst1", "-c", $"{Java}/jdk64/bin/java -cp /tmp/runner:{Java}/db2jcc4.jar Db2Runner {database}"])
        { RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 })!;

    public static void Prepare(string container)
    {
        Docker("cp", Path.Combine(AppContext.BaseDirectory, "Db2Runner.java"), container + ":/tmp/Db2Runner.java");
        Docker("exec", container, "bash", "-c", $"mkdir -p /tmp/runner && {Java}/jdk64/bin/javac -encoding UTF-8 -d /tmp/runner /tmp/Db2Runner.java && chmod -R a+rX /tmp/runner");
    }

    private static void Docker(params string[] arguments)
    {
        using var p = Process.Start("docker", arguments);
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("docker " + arguments[0] + " failed.");
    }

    public void Reset()
    {
        var ready = Ask("");
        if (ready != "ok") throw new InvalidOperationException($"{database}: {ready}");
    }

    public string Run(string sql)
    {
        var actual = "ok";
        foreach (var statement in Statements(sql))
        {
            actual = Ask(Convert.ToBase64String(Encoding.UTF8.GetBytes(statement)));
            if (actual.StartsWith("error ")) break;
        }
        return actual;
    }

    private string Ask(string line)
    {
        _runner.StandardInput.Write(line + "\n");
        _runner.StandardInput.Flush();
        return Encoding.UTF8.GetString(Convert.FromBase64String(_runner.StandardOutput.ReadLine() ?? throw new EndOfStreamException("Db2 runner ended.")));
    }

    // As the db2 command line does it; its own commands are not SQL
    private static IEnumerable<string> Statements(string sql)
    {
        var end = sql.TrimEnd().EndsWith('@') ? '@' : ';';
        var b = new StringBuilder();
        foreach (var line in sql.Split('\n'))
        {
            if (line.StartsWith("--#SET TERMINATOR ")) { end = line[^1]; continue; }
            if (line.StartsWith("--")) continue;
            b.Append(line).Append('\n');
            if (line.TrimEnd().EndsWith(end)) { var s = b.ToString().TrimEnd()[..^1]; b.Clear(); if (!Command(s)) yield return s; }
        }
        if (b.ToString().Trim() is { Length: > 0 } last && !Command(last)) yield return last;
    }

    private static bool Command(string s) => s.TrimStart().StartsWith("CONNECT ") || s.Trim() == "TERMINATE";

    public void Dispose()
    {
        _runner.StandardInput.Close();
        _runner.WaitForExit();
        _runner.Dispose();
    }
}
