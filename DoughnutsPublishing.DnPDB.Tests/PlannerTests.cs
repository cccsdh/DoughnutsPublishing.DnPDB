using System.Text;

namespace DoughnutsPublishing.DnPDB.Tests;

/// <summary>Plans may differ, results may not: generated queries on tables with indexes and on the same tables without.</summary>
[TestClass]
public class PlannerTests
{
    private static readonly string[] Columns = ["ID", "A", "B", "S"];

    private static void Fill(DnpDbConnection db, bool indexes, int seed)
    {
        var random = new Random(seed);
        foreach (var t in new[] { "T", "U", "V" })
        {
            db.Execute($"CREATE TABLE {t}(ID INT NOT NULL{(indexes ? " PRIMARY KEY" : "")}, A INT, B NUMERIC(5,1), S VARCHAR(5))");
            if (indexes) db.Execute($"CREATE INDEX I1 ON {t}(A, B); CREATE INDEX I2 ON {t}(S); CREATE INDEX I3 ON {t}(B)");
            var sb = new StringBuilder($"INSERT INTO {t} VALUES ");
            for (var i = 0; i < 40; i++)
                sb.Append(i == 0 ? "" : ", ").Append($"({i}, {(random.Next(6) == 0 ? "NULL" : random.Next(8))}, {(random.Next(6) == 0 ? "NULL" : random.Next(80) / 10.0)}, {(random.Next(6) == 0 ? "NULL" : $"'{(char)('a' + random.Next(6))}'")})");
            db.Execute(sb.ToString());
        }
    }

    private sealed class Generator(Random random)
    {
        private int Next(int n) => random.Next(n);
        private T One<T>(params T[] items) => items[Next(items.Length)];

        private string Number(List<string> tables) => Next(4) switch
        {
            0 => Next(8).ToString(),
            1 => $"{Next(70) / 10.0}",
            _ => $"{tables[Next(tables.Count)]}.{One("ID", "A", "B")}"
        };

        public string Condition(List<string> tables, int depth)
        {
            var t = tables[Next(tables.Count)];
            switch (Next(depth > 0 ? 14 : 9))
            {
                case 0 or 1 or 2: return $"{t}.{One("ID", "A", "B")} {One("=", "=", "=", "<", ">", "<=", ">=", "<>")} {Number(tables)}";
                case 3: return $"{t}.S {One("=", "<", ">=")} '{(char)('a' + Next(6))}'";
                case 4: return $"{t}.{One(Columns)} IS {One("", "NOT ")}NULL";
                case 5: return $"{t}.A {One("", "NOT ")}IN ({Next(8)}, {Next(8)}{One("", ", NULL")})";
                case 6: return $"{t}.{One("ID", "A", "B")} BETWEEN {Next(5)} AND {Next(9)}";
                case 7: return $"{t}.S LIKE '{One("a", "b", "c")}%'";
                case 8: return $"{t}.{One("ID", "A", "B")} IS {One("", "NOT ")}DISTINCT FROM {Number(tables)}";
                case 9: return $"({Condition(tables, depth - 1)} OR {Condition(tables, depth - 1)})";
                case 10: return $"({Condition(tables, depth - 1)} AND {Condition(tables, depth - 1)})";
                case 11: return $"NOT ({Condition(tables, depth - 1)})";
                case 12:
                {
                    var name = "S" + Next(100000);
                    return $"{One("", "NOT ")}EXISTS (SELECT * FROM {One("T", "U", "V")} {name} WHERE {Condition([.. tables, name], depth - 1)} AND {name}.{One("ID", "A")} = {t}.{One("ID", "A")})";
                }
                default:
                {
                    var name = "S" + Next(100000);
                    return $"{t}.A {One("", "NOT ")}IN (SELECT {name}.{One("ID", "A")} FROM {One("T", "U", "V")} {name} WHERE {Condition([.. tables, name], depth - 1)})";
                }
            }
        }

        public string Query()
        {
            var n = 1 + Next(3);
            var tables = new List<string> { "X0" };
            var from = $"{One("T", "U", "V")} X0";
            for (var i = 1; i < n; i++)
            {
                tables.Add("X" + i);
                from += $" {One("JOIN", "JOIN", "LEFT JOIN", "RIGHT JOIN", "FULL JOIN")} {One("T", "U", "V")} X{i} ON X{i}.{One("ID", "A")} = X{Next(i)}.{One("ID", "A")}{(Next(3) == 0 ? " AND " + Condition(tables, 1) : "")}";
            }
            var where = Next(5) == 0 ? "" : " WHERE " + Condition(tables, 2);
            var key = $"{tables[Next(n)]}.{One("A", "S")}";
            return Next(4) switch
            {
                0 => $"SELECT {key}, COUNT(*), SUM({tables[Next(n)]}.B), MIN({tables[Next(n)]}.S), COUNT(DISTINCT {tables[Next(n)]}.A) FROM {from}{where} GROUP BY {key} ORDER BY 1, 2",
                1 => $"SELECT DISTINCT {key} FROM {from}{where} ORDER BY 1 {One("ASC", "DESC")} FETCH FIRST {1 + Next(9)} ROWS ONLY",
                _ => $"SELECT {string.Join(", ", tables.Select(t => $"{t}.ID"))}, {key} FROM {from}{where} ORDER BY {string.Join(", ", tables.Select(t => $"{t}.ID {One("", "DESC")}"))} {One("", "OFFSET 3 ROWS FETCH NEXT 20 ROWS ONLY")}"
            };
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    public void Indexes_DoNotChangeResults(int seed)
    {
        using var plain = new DnpDbConnection();
        using var indexed = new DnpDbConnection();
        plain.Open();
        indexed.Open();
        Fill(plain, false, seed);
        Fill(indexed, true, seed);
        var generator = new Generator(new Random(seed));
        var withRows = 0;
        for (var i = 0; i < 500; i++)
        {
            var sql = generator.Query();
            var expected = SqlScriptTests.Run(plain, sql);
            Assert.IsFalse(expected.StartsWith("error"), $"{sql}\n{expected}");
            Assert.AreEqual(expected, SqlScriptTests.Run(indexed, sql), sql);
            if (expected != "none") withRows++;
        }
        Assert.IsGreaterThan(250, withRows);
    }
}
