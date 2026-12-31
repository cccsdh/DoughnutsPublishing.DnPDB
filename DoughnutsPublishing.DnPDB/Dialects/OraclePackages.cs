using System.Security.Cryptography;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The packages that come with Oracle, as far as programs under test are likely to need them.</summary>
internal static class OraclePackages
{
    private delegate SqlValue Run(PsRun run, SqlValue[] v);

    private static readonly Dictionary<string, Dictionary<string, object>> Known = [];
    // Those that exist, but not here
    private static readonly HashSet<string> Missing =
    [
        "DBMS_SCHEDULER", "DBMS_JOB", "UTL_FILE", "UTL_HTTP", "UTL_SMTP", "UTL_TCP", "UTL_MAIL", "UTL_INADDR", "DBMS_METADATA", "DBMS_AQ", "DBMS_AQADM", "DBMS_PIPE", "DBMS_ALERT", "DBMS_XMLGEN", "DBMS_XMLDOM", "DBMS_XMLPARSER",
        "DBMS_REDEFINITION", "DBMS_FLASHBACK", "DBMS_RLS", "DBMS_XPLAN", "DBMS_PARALLEL_EXECUTE", "DBMS_SPACE", "DBMS_ERRLOG", "DBMS_HPROF", "DBMS_PROFILER", "DBMS_DATAPUMP", "DBMS_LOGMNR", "DBMS_XDB", "DBMS_CLOUD"
    ];

    /// <summary>What a member of a package is: procedures, a constant or a type. Null if there is no such package.</summary>
    public static object? Find(string package, string member)
    {
        if (package == "DBMS_SNAPSHOT") package = "DBMS_MVIEW";
        if (Known.TryGetValue(package, out var all))
            return all.TryGetValue(member, out var found) ? found : package is "DBMS_SQL" or "DBMS_CRYPTO" ? throw Err.Unsupported($"{package}.{member}")
                : throw Err.Make("42601", $"PLS-00302: component '{member}' must be declared", -1).As(6550);
        return Missing.Contains(package) ? throw Err.Unsupported($"The package {package}") : null;
    }

    private static readonly Dictionary<string, SqlType> Lists = new()
    {
        ["ODCINUMBERLIST"] = List("ODCINUMBERLIST", SqlType.Number), ["ODCIVARCHAR2LIST"] = List("ODCIVARCHAR2LIST", SqlType.VarChar with { Length = 4000 }), ["ODCIDATELIST"] = List("ODCIDATELIST", SqlType.OracleDate),
        ["ODCIRAWLIST"] = List("ODCIRAWLIST", SqlType.VarBinary with { Length = 2000 })
    };
    /// <summary>Types of collections that every database has.</summary>
    public static SqlType? TypeOf(string name) => Lists.GetValueOrDefault(name);
    private static SqlType List(string name, SqlType element) =>
        new(SqlTypeCode.Array) { Variant = Variant.Collection, Element = element, Shape = new PsShape("SYS." + name, PsKind.Varray) { Element = element, Limit = 32767, Key = OracleText.Whole } };

    static OraclePackages()
    {
        // ---- Output
        var lines = Table("DBMS_OUTPUT.CHARARR", SqlType.VarChar with { Length = 32767 });
        Constant("DBMS_OUTPUT.CHARARR", lines);
        Constant("DBMS_OUTPUT.DBMSOUTPUT_LINESARRAY", lines);
        Add("DBMS_OUTPUT", "procedure put_line(a varchar2)", (r, v) => { r.Session.Put(Text(v[0])); r.Session.NewLine(); return default; });
        Add("DBMS_OUTPUT", "procedure put(a varchar2)", (r, v) => { r.Session.Put(Text(v[0])); return default; });
        Add("DBMS_OUTPUT", "procedure new_line", (r, _) => { r.Session.NewLine(); return default; });
        Add("DBMS_OUTPUT", "procedure enable(buffer_size integer default 20000)", (r, _) => { r.Session.Output(true); return default; });
        Add("DBMS_OUTPUT", "procedure disable", (r, _) => { r.Session.Output(false); return default; });
        Add("DBMS_OUTPUT", "procedure get_line(line out varchar2, status out integer)", (r, v) =>
        {
            var line = r.Session.NextLine();
            (v[0], v[1]) = (Str(line), SqlValue.Int(line == null ? 1 : 0));
            return default;
        });
        Add("DBMS_OUTPUT", "procedure get_lines(lines out dbms_output.chararr, numlines in out integer)", (r, v) =>
        {
            var (made, most) = (new PsTable(lines.Shape!), Long(v[1], 0));
            while (made.Items.Count < most && r.Session.NextLine() is { } line) made.Items.Add(SqlValue.Int(made.Items.Count + 1), Str(line));
            (v[0], v[1]) = (SqlValue.Object(made), SqlValue.Int(made.Items.Count));
            return default;
        });

        // ---- Random numbers
        Add("DBMS_RANDOM", "function value return number", (r, _) => SqlValue.Dec((decimal)r.Session.Random.NextDouble()));
        Add("DBMS_RANDOM", "function value(low number, high number) return number", (r, v) => v[0].IsNull || v[1].IsNull ? default : SqlValue.Dec(v[0].AsDecimal + (v[1].AsDecimal - v[0].AsDecimal) * (decimal)r.Session.Random.NextDouble()));
        Add("DBMS_RANDOM", "function normal return number", (r, _) => SqlValue.Dec((decimal)(Math.Sqrt(-2 * Math.Log(1 - r.Session.Random.NextDouble())) * Math.Cos(2 * Math.PI * r.Session.Random.NextDouble()))));
        Add("DBMS_RANDOM", "function random return pls_integer", (r, _) => SqlValue.Int(r.Session.Random.NextInt64(int.MinValue, int.MaxValue)));
        Add("DBMS_RANDOM", "function string(opt char, len number) return varchar2", (r, v) =>
        {
            const string upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ", digits = "0123456789";
            var from = (Text(v[0]) ?? "U").ToUpperInvariant() switch
            {
                "L" => upper.ToLowerInvariant(), "A" => upper + upper.ToLowerInvariant(), "X" => upper + digits, "P" => string.Concat(Enumerable.Range(32, 95).Select(i => (char)i)), _ => upper
            };
            return Str(string.Concat(Enumerable.Range(0, (int)Math.Clamp(Long(v[1], 0), 0, 4000)).Select(_ => from[r.Session.Random.Next(from.Length)])));
        });
        Add("DBMS_RANDOM", "procedure seed(val binary_integer)", (r, v) => { r.Session.Random = new Random((int)Long(v[0], 0)); return default; });
        Add("DBMS_RANDOM", "procedure seed(val varchar2)", (r, v) => { r.Session.Random = new Random(BitConverter.ToInt32(MD5.HashData(Encoding.UTF8.GetBytes(Text(v[0]) ?? "")))); return default; });
        Add("DBMS_RANDOM", "procedure initialize(val binary_integer)", (r, v) => { r.Session.Random = new Random((int)Long(v[0], 0)); return default; });
        Add("DBMS_RANDOM", "procedure terminate", Nothing);

        // ---- Large values
        foreach (var (name, n) in new[] { ("LOBMAXSIZE", 18446744073709551615m), ("LOB_READONLY", 0), ("LOB_READWRITE", 1), ("FILE_READONLY", 0), ("CALL", 12), ("SESSION", 10), ("DEFAULT_CSID", 0), ("DEFAULT_LANG_CTX", 0), ("NO_WARNING", 0) })
            Constant("DBMS_LOB." + name, new XConst(SqlValue.Dec(n), SqlType.Number));
        foreach (var (lob, piece) in new[] { ("clob", "varchar2"), ("blob", "raw") })
        {
            var text = lob == "clob";
            Add("DBMS_LOB", $"function getlength(lob_loc {lob}) return integer", (_, v) => v[0].IsNull ? default : SqlValue.Int(Size(v[0])));
            Add("DBMS_LOB", $"function substr(lob_loc {lob}, amount integer default 32767, offset integer default 1) return {piece}", (_, v) => Part(v[0], Long(v[2], 0), Long(v[1], 0)));
            Add("DBMS_LOB", $"function instr(lob_loc {lob}, pattern {piece}, offset integer default 1, nth integer default 1) return integer", (_, v) =>
            {
                if (v[0].IsNull || v[1].IsNull || Long(v[2], 0) < 1 || Long(v[3], 0) < 1) return default;
                var (all, part, at) = (Chars(v[0]), Chars(v[1]), (int)Long(v[2], 1) - 2);
                for (var n = Long(v[3], 1); n > 0; n--)
                {
                    if (at + 1 >= all.Length) return SqlValue.Int(0);
                    at = all.IndexOf(part, at + 1, StringComparison.Ordinal);
                    if (at < 0) return SqlValue.Int(0);
                }
                return SqlValue.Int(at + 1);
            });
            Add("DBMS_LOB", $"function compare(lob_1 {lob}, lob_2 {lob}, amount integer default null, offset_1 integer default 1, offset_2 integer default 1) return integer", (_, v) =>
            {
                if (v[0].IsNull || v[1].IsNull) return default;
                var most = Long(v[2], int.MaxValue);
                return SqlValue.Int(Math.Sign(string.CompareOrdinal(Chars(Part(v[0], Long(v[3], 1), most)), Chars(Part(v[1], Long(v[4], 1), most)))));
            });
            Add("DBMS_LOB", $"procedure append(dest_lob in out nocopy {lob}, src_lob {lob})", (_, v) => { v[0] = Of(Chars(Given(v[0])) + Chars(v[1]), text); return default; });
            Add("DBMS_LOB", $"procedure writeappend(lob_loc in out nocopy {lob}, amount integer, buffer {piece})", (_, v) => { v[0] = Of(Chars(Given(v[0])) + Buffer(v[2], v[1]), text); return default; });
            Add("DBMS_LOB", $"procedure write(lob_loc in out nocopy {lob}, amount integer, offset integer, buffer {piece})", (_, v) => { v[0] = Of(Over(Chars(Given(v[0])), Buffer(v[3], v[1]), Long(v[2], 1), text), text); return default; });
            Add("DBMS_LOB", $"procedure copy(dest_lob in out nocopy {lob}, src_lob {lob}, amount integer, dest_offset integer default 1, src_offset integer default 1)", (_, v) =>
            {
                v[0] = Of(Over(Chars(Given(v[0])), Chars(Part(v[1], Long(v[4], 1), Long(v[2], 0))), Long(v[3], 1), text), text);
                return default;
            });
            Add("DBMS_LOB", $"procedure read(lob_loc {lob}, amount in out nocopy integer, offset integer, buffer out {piece})", (_, v) =>
            {
                var part = Part(Given(v[0]), Long(v[2], 1), Long(v[1], 0));
                if (part.IsNull || Size(part) == 0) throw Ps.Error(1403);
                (v[1], v[3]) = (SqlValue.Int(Size(part)), part);
                return default;
            });
            Add("DBMS_LOB", $"procedure trim(lob_loc in out nocopy {lob}, newlen integer)", (_, v) =>
            {
                var (all, n) = (Chars(Given(v[0])), Long(v[1], 0));
                if (n < 0 || n > all.Length) throw Ps.Error(22926, "specified trim length is greater than current LOB value's length");
                v[0] = Of(all[..(int)n], text);
                return default;
            });
            Add("DBMS_LOB", $"procedure createtemporary(lob_loc in out nocopy {lob}, cache boolean, dur pls_integer default 10)", (_, v) => { v[0] = Of("", text); return default; });
            Add("DBMS_LOB", $"procedure freetemporary(lob_loc in out nocopy {lob})", (_, v) => { v[0] = default; return default; });
            Add("DBMS_LOB", $"function istemporary(lob_loc {lob}) return integer", (_, v) => v[0].IsNull ? default : SqlValue.Int(1));
            Add("DBMS_LOB", $"procedure open(lob_loc in out nocopy {lob}, open_mode binary_integer)", Nothing);
            Add("DBMS_LOB", $"procedure close(lob_loc in out nocopy {lob})", Nothing);
            Add("DBMS_LOB", $"function isopen(lob_loc {lob}) return integer", (_, _) => SqlValue.Int(0));
            Add("DBMS_LOB", $"function getchunksize(lob_loc {lob}) return integer", (_, _) => SqlValue.Int(8132));
        }

        // ---- Bytes
        Add("UTL_RAW", "function cast_to_raw(c varchar2) return raw", (_, v) => v[0].IsNull ? default : SqlValue.Bytes(Encoding.UTF8.GetBytes(v[0].AsString)));
        foreach (var name in new[] { "cast_to_varchar2", "cast_to_nvarchar2" }) Add("UTL_RAW", $"function {name}(r raw) return varchar2", (_, v) => v[0].IsNull ? default : Str(Encoding.UTF8.GetString(v[0].AsBytes)));
        Add("UTL_RAW", "function length(r raw) return number", (_, v) => v[0].IsNull ? default : SqlValue.Int(v[0].AsBytes.Length));
        Add("UTL_RAW", $"function concat({string.Join(", ", Enumerable.Range(1, 12).Select(i => $"r{i} raw default null"))}) return raw", (_, v) => Bytes([.. v.Where(x => !x.IsNull).SelectMany(x => x.AsBytes)]));
        Add("UTL_RAW", "function substr(r raw, pos binary_integer, len binary_integer default null) return raw", (_, v) =>
        {
            if (v[0].IsNull) return default;
            var (all, pos) = (v[0].AsBytes, Long(v[1], 1));
            var from = pos < 0 ? all.Length + pos : Math.Max(pos, 1) - 1;
            var n = Long(v[2], all.Length - from);
            if (from < 0 || n < 1 || from + n > all.Length) throw Ps.Error(6502, "PL/SQL: value or conversion error");
            return SqlValue.Bytes(all[(int)from..(int)(from + n)]);
        });
        Bits("bit_and", (a, b) => (byte)(a & b));
        Bits("bit_or", (a, b) => (byte)(a | b));
        Bits("bit_xor", (a, b) => (byte)(a ^ b));
        Add("UTL_RAW", "function bit_complement(r raw) return raw", (_, v) => v[0].IsNull ? default : SqlValue.Bytes(Array.ConvertAll(v[0].AsBytes, b => (byte)~b)));
        Add("UTL_RAW", "function reverse(r raw) return raw", (_, v) => v[0].IsNull ? default : SqlValue.Bytes([.. v[0].AsBytes.Reverse()]));
        Add("UTL_RAW", "function copies(r raw, n number) return raw", (_, v) => v[0].IsNull ? default : Bytes([.. Enumerable.Repeat(v[0].AsBytes, (int)Long(v[1], 1)).SelectMany(x => x)]));
        Add("UTL_RAW", "function compare(r1 raw, r2 raw, pad raw default null) return number", (_, v) =>
        {
            var (a, b, pad) = (Own(v[0]), Own(v[1]), v[2].IsNull ? (byte)0 : v[2].AsBytes[0]);
            for (var i = 0; i < Math.Max(a.Length, b.Length); i++) if ((i < a.Length ? a[i] : pad) != (i < b.Length ? b[i] : pad)) return SqlValue.Int(i + 1);
            return SqlValue.Int(0);
        });
        foreach (var (name, n) in new[] { ("BIG_ENDIAN", 1), ("LITTLE_ENDIAN", 2), ("MACHINE_ENDIAN", 3) }) Constant("UTL_RAW." + name, new XConst(SqlValue.Int(n), OracleText.Whole));
        Add("UTL_RAW", "function cast_from_binary_integer(n binary_integer, endianess pls_integer default 1) return raw", (_, v) =>
        {
            if (v[0].IsNull) return default;
            var made = BitConverter.GetBytes((int)Long(v[0], 0));
            return SqlValue.Bytes(Long(v[1], 1) == 1 ? [.. made.Reverse()] : made);
        });
        Add("UTL_RAW", "function cast_to_binary_integer(r raw, endianess pls_integer default 1) return binary_integer", (_, v) =>
        {
            if (v[0].IsNull) return default;
            if (v[0].AsBytes.Length > 4) throw Ps.Error(6502, "PL/SQL: value or conversion error");
            var n = 0;
            foreach (var b in Long(v[1], 1) == 1 ? v[0].AsBytes : v[0].AsBytes.Reverse()) n = n << 8 | b;
            return SqlValue.Int(n);
        });
        Add("UTL_I18N", "function string_to_raw(data varchar2, dst_charset varchar2 default null) return raw", (_, v) => v[0].IsNull ? default : SqlValue.Bytes(CharacterSet(v[1]).GetBytes(v[0].AsString)));
        Add("UTL_I18N", "function raw_to_char(data raw, src_charset varchar2 default null) return varchar2", (_, v) => v[0].IsNull ? default : Str(CharacterSet(v[1]).GetString(v[0].AsBytes)));
        Add("UTL_ENCODE", "function base64_encode(r raw) return raw", (_, v) =>
            v[0].IsNull ? default : SqlValue.Bytes(Encoding.ASCII.GetBytes(string.Join("\r\n", System.Convert.ToBase64String(v[0].AsBytes).Chunk(64).Select(c => new string(c))))));
        Add("UTL_ENCODE", "function base64_decode(r raw) return raw", (_, v) =>
        {
            if (v[0].IsNull) return default;
            try { return Bytes(System.Convert.FromBase64String(Encoding.ASCII.GetString(v[0].AsBytes))); }
            catch (FormatException) { throw Ps.Error(6502, "PL/SQL: value or conversion error"); }
        });
        foreach (var (name, n) in new[] { ("HASH_MD4", 1), ("HASH_MD5", 2), ("HASH_SH1", 3), ("HASH_SH256", 4), ("HASH_SH384", 5), ("HASH_SH512", 6) }) Constant("DBMS_CRYPTO." + name, new XConst(SqlValue.Int(n), OracleText.Whole));
        foreach (var type in new[] { "raw", "blob", "clob" })
            Add("DBMS_CRYPTO", $"function hash(src {type}, typ pls_integer) return raw", (_, v) => v[0].IsNull ? default : SqlValue.Bytes(Long(v[1], 0) switch
            {
                2 => MD5.HashData(Own(v[0])), 3 => SHA1.HashData(Own(v[0])), 4 => SHA256.HashData(Own(v[0])), 5 => SHA384.HashData(Own(v[0])), 6 => SHA512.HashData(Own(v[0])),
                _ => throw Ps.Error(28817, "PL/SQL function returned an error.")
            }));
        Add("DBMS_CRYPTO", "function randombytes(number_bytes pls_integer) return raw", (_, v) => Bytes(RandomNumberGenerator.GetBytes((int)Math.Clamp(Long(v[0], 0), 0, 2000))));

        // ---- The session and what is around it
        Add("DBMS_UTILITY", "function get_time return number", (_, _) => SqlValue.Int((int)(Environment.TickCount64 / 10)));
        Add("DBMS_UTILITY", "function get_cpu_time return number", (_, _) => SqlValue.Int((int)(Environment.TickCount64 / 10)));
        // The values are others than in Oracle, but in the same range
        Add("DBMS_UTILITY", "function get_hash_value(name varchar2, base number, hash_size number) return number", (_, v) =>
            v[1].IsNull || v[2].IsNull ? default : SqlValue.Int(Long(v[1], 0) + BitConverter.ToUInt32(MD5.HashData(Encoding.UTF8.GetBytes(Text(v[0]) ?? ""))) % Math.Max(1, Long(v[2], 1))));
        Add("DBMS_UTILITY", "function format_error_stack return varchar2", (r, _) => r.Failed is { } ex ? Str(Ps.Message(ex) + "\n") : default);
        Add("DBMS_UTILITY", "function format_error_backtrace return varchar2", (r, _) => r.Failed is { } ex ? Str(string.Concat(ex.Traces.Select(t => $"ORA-06512: at {(t.Program.Length == 0 ? "" : $"\"{t.Program}\", ")}line {t.Position}\n"))) : default);
        Add("DBMS_UTILITY", "function format_call_stack return varchar2", (_, _) => Str("----- PL/SQL Call Stack -----\n"));
        Add("DBMS_UTILITY", "procedure exec_ddl_statement(parse_string varchar2)", (r, v) => { r.Session.Dynamic(Text(v[0]) ?? throw Ps.Error(900), [], 0, new PsFrame(Empty, null, r), 0); return default; });
        Add("DBMS_UTILITY", "procedure compile_schema(schema varchar2, compile_all boolean default true, reuse_settings boolean default false)", Nothing);
        Add("DBMS_SESSION", "procedure set_nls(param varchar2, value varchar2)", (r, v) => { r.Session.SetNls(Text(v[0]) ?? "", (Text(v[1]) ?? "").Trim('\'')); return default; });
        foreach (var package in new[] { "DBMS_SESSION", "DBMS_LOCK" })
            Add(package, "procedure sleep(seconds number)", (r, v) =>
            {
                for (var left = (int)(v[0].IsNull ? 0 : v[0].AsDecimal * 1000); left > 0; left -= 50)
                {
                    if (r.Cancel.WaitHandle.WaitOne(Math.Min(left, 50)) || r.Deadline != 0 && Environment.TickCount64 > r.Deadline) throw Ctx.Cancelled();
                }
                return default;
            });
        Add("DBMS_SESSION", "procedure reset_package", (r, _) => { r.Session.ForgetPackages(); return default; });
        Add("DBMS_SESSION", "procedure modify_package_state(action_flags pls_integer)", (r, _) => { r.Session.ForgetPackages(); return default; });
        Add("DBMS_SESSION", "function unique_session_id return varchar2", (r, _) => Str($"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(r.Session):X12}"));
        Add("DBMS_SESSION", "procedure set_identifier(client_id varchar2)", (r, v) => Note(r, "CLIENT_IDENTIFIER", v[0]));
        Add("DBMS_SESSION", "procedure clear_identifier", (r, _) => Note(r, "CLIENT_IDENTIFIER", default));
        Add("DBMS_SESSION", "procedure set_role(role_cmd varchar2)", Nothing);
        Add("DBMS_APPLICATION_INFO", "procedure set_module(module_name varchar2, action_name varchar2)", (r, v) => { Note(r, "MODULE", v[0]); return Note(r, "ACTION", v[1]); });
        Add("DBMS_APPLICATION_INFO", "procedure set_action(action_name varchar2)", (r, v) => Note(r, "ACTION", v[0]));
        Add("DBMS_APPLICATION_INFO", "procedure set_client_info(client_info varchar2)", (r, v) => Note(r, "CLIENT_INFO", v[0]));
        Add("DBMS_APPLICATION_INFO", "procedure read_module(module_name out varchar2, action_name out varchar2)", (r, v) => { (v[0], v[1]) = (Noted(r, "MODULE"), Noted(r, "ACTION")); return default; });
        Add("DBMS_APPLICATION_INFO", "procedure read_client_info(client_info out varchar2)", (r, v) => { v[0] = Noted(r, "CLIENT_INFO"); return default; });
        Add("DBMS_SQL", "procedure return_result(rc in out sys_refcursor, to_client boolean default true)", (r, v) =>
        {
            if (v[0].IsNull) throw Ps.Error(1001);
            r.Session.Return((PsCursor)v[0].AsObject);
            return default;
        });
        Constant("DBMS_SQL.NATIVE", new XConst(SqlValue.Int(1), OracleText.Whole));
        Constant("DBMS_SQL.VARCHAR2_TABLE", Table("DBMS_SQL.VARCHAR2_TABLE", SqlType.VarChar with { Length = 4000 }));
        Constant("DBMS_SQL.VARCHAR2A", Table("DBMS_SQL.VARCHAR2A", SqlType.VarChar with { Length = 32767 }));
        Constant("DBMS_SQL.NUMBER_TABLE", Table("DBMS_SQL.NUMBER_TABLE", SqlType.Number));
        Constant("DBMS_SQL.DATE_TABLE", Table("DBMS_SQL.DATE_TABLE", SqlType.OracleDate));

        // ---- Tables
        const string options = "estimate_percent number default null, block_sample boolean default null, method_opt varchar2 default null, degree number default null, granularity varchar2 default null, cascade boolean default null, "
            + "stattab varchar2 default null, statid varchar2 default null, options varchar2 default null, statown varchar2 default null, no_invalidate boolean default null, stattype varchar2 default null, force boolean default null";
        Constant("DBMS_STATS.AUTO_SAMPLE_SIZE", new XConst(SqlValue.Int(0), SqlType.Number));
        Constant("DBMS_STATS.AUTO_CASCADE", new XConst(SqlValue.Null, SqlType.Boolean));
        Constant("DBMS_STATS.AUTO_DEGREE", new XConst(SqlValue.Int(32768), SqlType.Number));
        Constant("DBMS_STATS.DEFAULT_DEGREE", new XConst(SqlValue.Int(32767), SqlType.Number));
        Add("DBMS_STATS", $"procedure gather_table_stats(ownname varchar2, tabname varchar2, partname varchar2 default null, {options})", (r, v) =>
        {
            var (owner, table) = ((Text(v[0]) ?? r.Session.Schema).ToUpperInvariant(), (Text(v[1]) ?? "").Trim('"'));
            var catalog = r.Session.Seen.Catalog;
            if (catalog.Find(owner, table) is not TableDef && catalog.Find(owner, table.ToUpperInvariant()) is not TableDef)
                throw Ps.Error(20000, $"ORA-20000: Unable to analyze TABLE \"{owner}\".\"{table}\", insufficient privileges or does not exist");
            return default;
        });
        Add("DBMS_STATS", $"procedure gather_index_stats(ownname varchar2, indname varchar2, partname varchar2 default null, {options})", Nothing);
        Add("DBMS_STATS", $"procedure gather_schema_stats(ownname varchar2, {options})", Nothing);
        Add("DBMS_STATS", $"procedure gather_database_stats({options})", Nothing);
        Add("DBMS_STATS", "procedure delete_table_stats(ownname varchar2, tabname varchar2)", Nothing);
        Add("DBMS_STATS", "procedure lock_table_stats(ownname varchar2, tabname varchar2)", Nothing);
        Add("DBMS_STATS", "procedure unlock_table_stats(ownname varchar2, tabname varchar2)", Nothing);
        Add("DBMS_STATS", "procedure set_table_prefs(ownname varchar2, tabname varchar2, pname varchar2, pvalue varchar2)", Nothing);
        Add("DBMS_MVIEW", "procedure refresh(list varchar2, method varchar2 default null, rollback_seg varchar2 default null, push_deferred_rpc boolean default true, refresh_after_errors boolean default false, "
            + "purge_option binary_integer default 1, parallelism binary_integer default 0, heap_size binary_integer default 0, atomic_refresh boolean default true, nested boolean default false, out_of_place boolean default false)", (r, v) =>
        {
            foreach (var one in (Text(v[0]) ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = Array.ConvertAll(one.Split('.'), p => p.StartsWith('"') ? p.Trim('"') : p.ToUpperInvariant());
                var name = new ObjectName(parts.Length > 1 ? parts[0] : null, parts[^1]);
                if (r.Session.Seen.Catalog.Find(name.Schema ?? r.Session.Schema, name.Name) is not TableDef { Materialized: not null })
                    throw Ps.Error(23401, $"materialized view \"{name.Schema ?? r.Session.Schema}\".\"{name.Name}\" does not exist");
                r.Session.Step(new RefreshStatement(name, true) { Writes = true }, new PsFrame(Empty, null, r), 0);
            }
            return default;
        });

        // ---- Names in texts
        Add("DBMS_ASSERT", "function noop(str varchar2) return varchar2", (_, v) => v[0]);
        Add("DBMS_ASSERT", "function enquote_literal(str varchar2) return varchar2", (_, v) =>
        {
            var s = Text(v[0]) ?? "";
            if (s is ['\'', .., '\'']) s = s[1..^1];
            return s.Replace("''", "").Contains('\'') ? throw Ps.Error(6502, "PL/SQL: value or conversion error") : Str($"'{s}'");
        });
        Add("DBMS_ASSERT", "function enquote_name(str varchar2, capitalize boolean default true) return varchar2", (_, v) =>
        {
            var s = Text(v[0]) ?? "";
            if (s is ['"', .., '"']) return v[0];
            return s.Length == 0 || s.Contains('"') ? throw Ps.Error(44003, "invalid SQL name") : Str($"\"{(v[1].IsTrue ? s.ToUpperInvariant() : s)}\"");
        });
        Add("DBMS_ASSERT", "function simple_sql_name(str varchar2) return varchar2", (_, v) => Text(v[0]) is { } s && IsName(s.Trim()) ? Str(s.Trim()) : throw Ps.Error(44003, "invalid SQL name"));
        Add("DBMS_ASSERT", "function qualified_sql_name(str varchar2) return varchar2", (_, v) => Text(v[0]) is { } s && s.Trim().Split('.').All(IsName) ? Str(s.Trim()) : throw Ps.Error(44004, "invalid qualified SQL name"));
        Add("DBMS_ASSERT", "function schema_name(str varchar2) return varchar2", (r, v) => Text(v[0]) is { } s && r.Session.Seen.Catalog.Schema(s) != null ? v[0] : throw Ps.Error(44001, "invalid schema"));
        Add("DBMS_ASSERT", "function sql_object_name(str varchar2) return varchar2", (r, v) =>
        {
            var parts = Array.ConvertAll((Text(v[0]) ?? "").Trim().Split('.'), p => p.StartsWith('"') ? p.Trim('"') : p.ToUpperInvariant());
            return parts.Length <= 2 && r.Session.Seen.Catalog.Find(parts.Length > 1 ? parts[0] : r.Session.Schema, parts[^1]) != null ? v[0] : throw Ps.Error(44002, "invalid object name");
        });
        Add("UTL_MATCH", "function edit_distance(s1 varchar2, s2 varchar2) return pls_integer", (_, v) => v[0].IsNull || v[1].IsNull ? SqlValue.Int(-1) : SqlValue.Int(Distance(v[0].AsString, v[1].AsString)));
        Add("UTL_MATCH", "function edit_distance_similarity(s1 varchar2, s2 varchar2) return pls_integer", (_, v) =>
            v[0].IsNull || v[1].IsNull ? SqlValue.Int(0) : SqlValue.Int((long)Math.Round(100 - 100m * Distance(v[0].AsString, v[1].AsString) / Math.Max(v[0].AsString.Length, v[1].AsString.Length), MidpointRounding.AwayFromZero)));
    }

    // ---- What they are made of

    /// <summary>A level for programs that have no variables.</summary>
    private static readonly PsLevel Empty = new(null, null) { Binder = new Binder(Root.Empty(Dialect.OracleServer), "MAIN", [], false) };

    private static void Add(string package, string head, Run run)
    {
        var made = PsCompiler.Native(package, Parser.ParseHead(head), (r, v) => run(r, v));
        if (!Known.TryGetValue(package, out var all)) Known[package] = all = [];
        if (all.TryGetValue(made.Name, out var known)) ((List<PsProc>)known).Add(made);
        else all[made.Name] = new List<PsProc> { made };
    }

    private static void Constant(string path, object value)
    {
        var (package, name) = (path[..path.IndexOf('.')], path[(path.IndexOf('.') + 1)..]);
        if (!Known.TryGetValue(package, out var all)) Known[package] = all = [];
        all[name] = value;
    }

    private static void Bits(string name, Func<byte, byte, byte> one) => Add("UTL_RAW", $"function {name}(r1 raw, r2 raw) return raw", (_, v) =>
    {
        if (v[0].IsNull || v[1].IsNull) return default;
        var (a, b) = (v[0].AsBytes, v[1].AsBytes);
        if (a.Length < b.Length) (a, b) = (b, a);
        return SqlValue.Bytes([.. a.Select((x, i) => i < b.Length ? one(x, b[i]) : x)]);
    });

    private static SqlType Table(string name, SqlType element) => new(SqlTypeCode.Array) { Variant = Variant.Collection, Element = element, Shape = new PsShape(name, PsKind.Indexed) { Element = element, Key = OracleText.Whole } };

    private static SqlValue Nothing(PsRun run, SqlValue[] v) => default;
    private static string? Text(in SqlValue v) => v.IsNull ? null : v.AsString;
    private static SqlValue Str(string? s) => string.IsNullOrEmpty(s) ? SqlValue.Null : SqlValue.Str(s);
    private static SqlValue Bytes(byte[] b) => b.Length == 0 ? SqlValue.Null : SqlValue.Bytes(b);
    private static long Long(in SqlValue v, long without) => v.IsNull ? without : (long)Math.Clamp(v.AsDecimal, long.MinValue, long.MaxValue);
    private static byte[] Own(in SqlValue v) => v.IsNull ? [] : v.Kind == Kind.Binary ? v.AsBytes : Encoding.UTF8.GetBytes(v.AsString);

    // Both kinds of large values as text, where bytes are characters below 256
    private static string Chars(in SqlValue v) => v.IsNull ? "" : v.Kind == Kind.Binary ? Encoding.Latin1.GetString(v.AsBytes) : v.AsString;
    private static SqlValue Of(string s, bool text) => text ? SqlValue.Str(s) : SqlValue.Bytes(Encoding.Latin1.GetBytes(s));
    private static int Size(in SqlValue v) => v.Kind == Kind.Binary ? v.AsBytes.Length : v.AsString.Length;
    private static SqlValue Given(in SqlValue v) => v.IsNull ? throw Ps.Error(6502, "PL/SQL: value or conversion error: invalid LOB locator specified: ORA-22275") : v;

    private static SqlValue Part(in SqlValue v, long offset, long amount)
    {
        if (v.IsNull || offset < 1 || amount < 1 || offset > Size(v)) return SqlValue.Null;
        var all = Chars(v);
        return Of(all.Substring((int)offset - 1, (int)Math.Min(amount, all.Length - offset + 1)), v.Kind != Kind.Binary);
    }

    private static string Buffer(in SqlValue buffer, in SqlValue amount)
    {
        var all = Chars(buffer);
        var n = Long(amount, 0);
        if (n < 1 || n > 32767) throw Ps.Error(21560, "argument AMOUNT is null, invalid, or out of range");
        return n > all.Length ? throw Ps.Error(21560, "argument AMOUNT is null, invalid, or out of range") : all[..(int)n];
    }

    private static string Over(string all, string part, long offset, bool text)
    {
        if (offset < 1) throw Ps.Error(21560, "argument OFFSET is null, invalid, or out of range");
        var at = (int)offset - 1;
        if (at > all.Length) all = all.PadRight(at, text ? ' ' : '\0');
        return all[..at] + part + (at + part.Length < all.Length ? all[(at + part.Length)..] : "");
    }

    private static Encoding CharacterSet(in SqlValue name) => (Text(name) ?? "AL32UTF8").ToUpperInvariant() switch
    {
        "AL32UTF8" or "UTF8" or "UTF-8" => Encoding.UTF8, "AL16UTF16" => Encoding.BigEndianUnicode, "AL16UTF16LE" => Encoding.Unicode, "US7ASCII" => Encoding.ASCII, "WE8ISO8859P1" or "WE8MSWIN1252" => Encoding.Latin1,
        _ => throw Err.Unsupported($"The character set {name}")
    };

    private static SqlValue Note(PsRun r, string name, in SqlValue v) { r.Session.Notes[name] = v; return default; }
    private static SqlValue Noted(PsRun r, string name) => r.Session.Notes.GetValueOrDefault(name);

    private static bool IsName(string s) => s is ['"', _, .., '"'] ? !s[1..^1].Contains('"') : s.Length > 0 && char.IsLetter(s[0]) && s.All(c => char.IsLetterOrDigit(c) || c is '_' or '$' or '#');

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++) (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }
}
