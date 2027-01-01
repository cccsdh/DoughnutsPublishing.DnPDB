namespace DoughnutsPublishing.DnPDB.Engine;

// Procedures, functions, packages and triggers in the tables of Firebird.
internal static partial class FirebirdCatalog
{
    private sealed partial class Model
    {
        private sealed record Program(UnitDef Unit, FbProc Proc, string? Package, bool Private);
        private List<Program>? _programs;
        private readonly Dictionary<(Program, string?), (string Source, int How, string? Column, string? Relation)> _given = [];

        private List<UnitDef> Units => [.. _c.Units.OrderBy(u => u.Number)];
        private UnitDef? BodyOf(UnitDef package) => _c.Find(package.Schema, UnitDef.FbKey("PACKAGE BODY", package.Name)) as UnitDef;

        private List<Program> Programs()
        {
            if (_programs != null) return _programs;
            _programs = [];
            foreach (var u in Units)
            {
                if (u.Kind is not ("PROCEDURE" or "FUNCTION" or "PACKAGE")) continue;
                var code = _c.Library.Of(u);
                code.Ready(_root);
                if (code.Thing is FbProc p) _programs.Add(new(u, p, null, false));
                else if (code.Thing is PsScope s) foreach (var (key, thing) in s.Names) if (thing is FbProc own) _programs.Add(new(u, own, u.Name, s.Public?.Contains(key) == false));
            }
            return _programs;
        }

        // The domains of parameters, which have one each
        private void NumberPrograms(ref int last)
        {
            if (!_c.HasUnits) return;
            foreach (var p in Programs())
            {
                if (p.Proc.Head.Returns is { } returns) Put(null, returns, p.Proc.Returns!, ref last);
                foreach (var a in p.Proc.Head.Parameters) Put(a.Name, a.Type, Array.Find([.. p.Proc.Ins, .. p.Proc.Outs], x => x.Name == a.Name)!.Type, ref last);

                void Put(string? name, PsType written, SqlType type, ref int last)
                {
                    var (source, how, column, relation) = written.Known?.Wanted switch
                    {
                        { Column: { Length: > 0 } c } w => (_sources.GetValueOrDefault((w.Name.Name, c)) is { } s && !s.StartsWith("RDB$", StringComparison.Ordinal) ? s : null, 1, c, w.Name.Name),
                        { } w => (w.Name.Name, w.Column != null ? 1 : 0, null, null),
                        _ => ((string?)null, 0, (string?)null, (string?)null)
                    };
                    if (source == null) _fields.Add([.. Described(type, null, false), ("RDB$FIELD_NAME", source = $"RDB${++last}")]);
                    _given[(p, name)] = (source, how, column, relation);
                    // For views on a procedure
                    if (p.Package == null && name != null) _sources.TryAdd((p.Proc.Name, name), source);
                }
            }
        }

        private static string Named(Program p) => p.Package == null ? p.Proc.Name : $"{p.Package}.{p.Proc.Name}";

        private string? SourceOf(Program p)
        {
            if (p.Package != null) return null;
            var r = p.Unit.Parsed.Routine!;
            return p.Unit.Sql[(r.BodyAt + 2)..r.BodyEnd].TrimStart();
        }

        private bool IsReady(Program p) => p.Package == null || BodyOf(p.Unit) != null;

        private IEnumerable<(string, object?)[]> OfProcedures() => Programs().Where(p => !p.Proc.Head.IsFunction).Select((p, i) => new (string, object?)[]
        {
            ("RDB$PROCEDURE_NAME", p.Proc.Name), ("RDB$PROCEDURE_ID", 11 + i), ("RDB$PROCEDURE_INPUTS", p.Proc.Ins.Length), ("RDB$PROCEDURE_OUTPUTS", p.Proc.Outs.Length), ("RDB$DESCRIPTION", Said("PROCEDURE", Named(p))),
            ("RDB$PROCEDURE_SOURCE", SourceOf(p)), ("RDB$PROCEDURE_BLR", IsReady(p) ? Compiled : null), ("RDB$OWNER_NAME", Owner), ("RDB$SYSTEM_FLAG", 0), ("RDB$PROCEDURE_TYPE", IsReady(p) ? p.Proc.Suspends ? 1 : 2 : null),
            ("RDB$VALID_BLR", IsReady(p) ? 1 : null), ("RDB$PACKAGE_NAME", p.Package), ("RDB$PRIVATE_FLAG", p.Package == null ? null : p.Private ? 1 : 0), ("RDB$SQL_SECURITY", p.Proc.Head.Definer)
        });

        private IEnumerable<(string, object?)[]> OfParameters() => Programs().Where(p => !p.Proc.Head.IsFunction).SelectMany(p => new[] { ParameterMode.In, ParameterMode.Out }.SelectMany(mode =>
            p.Proc.Head.Parameters.Where(a => a.Mode == mode).Select((a, i) =>
            {
                var (source, how, column, relation) = _given[(p, a.Name)];
                return new (string, object?)[]
                {
                    ("RDB$PARAMETER_NAME", a.Name), ("RDB$PROCEDURE_NAME", p.Proc.Name), ("RDB$PARAMETER_NUMBER", i), ("RDB$PARAMETER_TYPE", mode == ParameterMode.In ? 0 : 1), ("RDB$FIELD_SOURCE", source),
                    ("RDB$DESCRIPTION", Said("PROCEDURE PARAMETER", $"{Named(p)}.{a.Name}")), ("RDB$SYSTEM_FLAG", 0), ("RDB$DEFAULT_SOURCE", a.Source), ("RDB$DEFAULT_VALUE", a.Source == null ? null : Compiled),
                    ("RDB$NULL_FLAG", a.NotNull ? 1 : null), ("RDB$PARAMETER_MECHANISM", how), ("RDB$FIELD_NAME", column), ("RDB$RELATION_NAME", relation), ("RDB$PACKAGE_NAME", p.Package)
                };
            })));

        private IEnumerable<(string, object?)[]> OfFunctions() => Programs().Where(p => p.Proc.Head.IsFunction).Select((p, i) => new (string, object?)[]
        {
            ("RDB$FUNCTION_NAME", p.Proc.Name), ("RDB$DESCRIPTION", Said("FUNCTION", Named(p))), ("RDB$RETURN_ARGUMENT", 0), ("RDB$SYSTEM_FLAG", 0), ("RDB$PACKAGE_NAME", p.Package),
            ("RDB$PRIVATE_FLAG", p.Package == null ? null : p.Private ? 1 : 0), ("RDB$FUNCTION_SOURCE", SourceOf(p)), ("RDB$FUNCTION_ID", 1 + i), ("RDB$FUNCTION_BLR", IsReady(p) ? Compiled : null),
            ("RDB$VALID_BLR", IsReady(p) ? 1 : null), ("RDB$OWNER_NAME", Owner), ("RDB$LEGACY_FLAG", 0), ("RDB$DETERMINISTIC_FLAG", p.Proc.Head.Deterministic ? 1 : 0), ("RDB$SQL_SECURITY", p.Proc.Head.Definer)
        });

        private IEnumerable<(string, object?)[]> OfArguments() => Programs().Where(p => p.Proc.Head.IsFunction).SelectMany(p =>
            p.Proc.Head.Parameters.Select(a => ((string?)a.Name, a.Source, a.NotNull)).Prepend((null, null, false)).Select((a, i) =>
            {
                var (source, how, column, relation) = _given[(p, a.Item1)];
                return new (string, object?)[]
                {
                    ("RDB$FUNCTION_NAME", p.Proc.Name), ("RDB$ARGUMENT_POSITION", i), ("RDB$ARGUMENT_NAME", a.Item1), ("RDB$FIELD_SOURCE", source), ("RDB$DEFAULT_SOURCE", a.Item2),
                    ("RDB$DEFAULT_VALUE", a.Item2 == null ? null : Compiled), ("RDB$NULL_FLAG", a.Item3 ? 1 : null), ("RDB$ARGUMENT_MECHANISM", how), ("RDB$FIELD_NAME", column), ("RDB$RELATION_NAME", relation),
                    ("RDB$SYSTEM_FLAG", 0), ("RDB$DESCRIPTION", a.Item1 == null ? null : Said("FUNCTION PARAMETER", $"{Named(p)}.{a.Item1}")), ("RDB$PACKAGE_NAME", p.Package)
                };
            }));

        private IEnumerable<(string, object?)[]> OfPackages() => Units.Where(u => u.Kind == "PACKAGE").Select(u =>
        {
            var body = BodyOf(u);
            return new (string, object?)[]
            {
                ("RDB$PACKAGE_NAME", u.Name), ("RDB$PACKAGE_HEADER_SOURCE", u.Sql[u.Parsed.Package!.At..]), ("RDB$PACKAGE_BODY_SOURCE", body?.Sql[body.Parsed.Package!.At..]), ("RDB$VALID_BODY_FLAG", body == null ? null : 1),
                ("RDB$OWNER_NAME", Owner), ("RDB$SYSTEM_FLAG", 0), ("RDB$DESCRIPTION", Said("PACKAGE", u.Name)), ("RDB$SQL_SECURITY", u.Parsed.Package!.Definer)
            };
        });

        private IEnumerable<(string, object?)[]> OfTriggers() => Units.Where(u => u.Kind == "TRIGGER").Select(u =>
        {
            var g = u.Parsed.Trigger!;
            return new (string, object?)[]
            {
                ("RDB$TRIGGER_NAME", u.Name), ("RDB$RELATION_NAME", u.On?.Name), ("RDB$TRIGGER_SEQUENCE", (int)g.Position), ("RDB$TRIGGER_TYPE", TypeOf(g)), ("RDB$TRIGGER_SOURCE", u.Sql[g.BodyAt..g.BodyEnd]),
                ("RDB$TRIGGER_BLR", Compiled), ("RDB$DESCRIPTION", Said("TRIGGER", u.Name)), ("RDB$TRIGGER_INACTIVE", u.Disabled ? 1 : 0), ("RDB$SYSTEM_FLAG", 0), ("RDB$FLAGS", 1), ("RDB$VALID_BLR", 1),
                ("RDB$SQL_SECURITY", g.Definer)
            };
        });

        // The definitions that a trigger can be for, in the order of their bits
        private static readonly string[] Definitions =
        [
            "", "CREATE TABLE", "ALTER TABLE", "DROP TABLE", "CREATE PROCEDURE", "ALTER PROCEDURE", "DROP PROCEDURE", "CREATE FUNCTION", "ALTER FUNCTION", "DROP FUNCTION", "CREATE TRIGGER", "ALTER TRIGGER", "DROP TRIGGER",
            "", "", "", "CREATE EXCEPTION", "ALTER EXCEPTION", "DROP EXCEPTION", "CREATE VIEW", "ALTER VIEW", "DROP VIEW", "CREATE DOMAIN", "ALTER DOMAIN", "DROP DOMAIN", "CREATE ROLE", "ALTER ROLE", "DROP ROLE",
            "CREATE INDEX", "ALTER INDEX", "DROP INDEX", "CREATE SEQUENCE", "ALTER SEQUENCE", "DROP SEQUENCE", "CREATE USER", "ALTER USER", "DROP USER", "CREATE COLLATION", "DROP COLLATION", "CREATE PACKAGE", "ALTER PACKAGE",
            "DROP PACKAGE", "CREATE PACKAGE BODY", "DROP PACKAGE BODY", "CREATE MAPPING", "ALTER MAPPING", "DROP MAPPING"
        ];

        private static long TypeOf(PsTrigger g)
        {
            switch (g.On)
            {
                case "CONNECT": return 8192;
                case "DISCONNECT": return 8193;
                case "TRANSACTION START": return 8194;
                case "TRANSACTION COMMIT": return 8195;
                case "TRANSACTION ROLLBACK": return 8196;
                case "DDL":
                    var all = g.Ddl!.Contains("ANY") ? long.MaxValue - 8193 : 16384;
                    foreach (var d in g.Ddl) if (Array.IndexOf(Definitions, d) is > 0 and var bit) all |= 1L << bit;
                    return all + (g.Time == TriggerTime.After ? 1 : 0);
            }
            var (type, shift) = (0L, 0);
            foreach (var (e, n) in new[] { (TriggerEvent.Insert, 1), (TriggerEvent.Update, 3), (TriggerEvent.Delete, 5) })
            {
                if ((g.Events & e) == 0) continue;
                type += shift == 0 ? n : (long)(n + 1) / 2 << shift;
                shift = shift == 0 ? 3 : shift + 2;
            }
            return type + (g.Time == TriggerTime.After ? 1 : 0);
        }

        // The tables, programs, exceptions and sequences whose names stand in a program
        private IEnumerable<(string, object?)[]> OfUnits()
        {
            foreach (var u in Units)
            {
                var (sql, kind) = (u.Sql, u.Kind switch { "TRIGGER" => 2, "PROCEDURE" => 5, "FUNCTION" => 15, "PACKAGE" => 18, _ => 19 });
                var words = Lexer.Read(sql, _c.Dialect).Where(k => k.Kind is TokenKind.Word or TokenKind.Quoted).Select(k => k.Text).ToHashSet();
                foreach (var name in _tables.Select(t => t.Name).Concat(_views.Select(v => v.Def.Name)).Where(words.Contains))
                {
                    if (u.On?.Name != name) yield return One(u.Name, name, null, kind);
                    foreach (var x in Named(sql, name)) yield return One(u.Name, name, x, kind);
                }
                foreach (var o in Units.Where(o => o != u && o.Name != u.Name && words.Contains(o.Name)))
                    if (o.Kind switch { "PROCEDURE" => 5, "FUNCTION" => 15, "PACKAGE" => 18, _ => 0 } is > 0 and var used) yield return Other(u.Name, o.Name, kind, used);
                foreach (var d in _c.Ducks('X').Where(d => words.Contains(d.Name))) yield return Other(u.Name, d.Name, kind, 7);
                foreach (var s in _c.Sequences.Where(s => words.Contains(s.Name))) yield return Other(u.Name, s.Name, kind, 14);
            }

            static (string, object?)[] Other(string user, string used, int kind, int what) =>
                [("RDB$DEPENDENT_NAME", user), ("RDB$DEPENDED_ON_NAME", used), ("RDB$DEPENDENT_TYPE", kind), ("RDB$DEPENDED_ON_TYPE", what)];
        }
    }
}
