import java.io.*;
import java.math.BigDecimal;
import java.nio.charset.StandardCharsets;
import java.sql.*;
import java.util.*;

/** Runs in the Db2 container: reads one statement per line, in Base64, and answers each with a line. An empty line starts anew. */
public class Db2Runner {
    public static void main(String[] args) throws Exception {
        PrintStream out = new PrintStream(new FileOutputStream(FileDescriptor.out), true, "UTF-8");
        BufferedReader in = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.UTF_8));
        Connection c = null;
        for (String line; (line = in.readLine()) != null; ) {
            String answer;
            try {
                if (line.isEmpty()) {
                    if (c != null) c.close();
                    c = DriverManager.getConnection("jdbc:db2:" + args[0]);
                    clean(c);
                    answer = "ok";
                }
                else answer = run(c, new String(Base64.getDecoder().decode(line), StandardCharsets.UTF_8));
            }
            catch (SQLException ex) { answer = "error " + ex.getSQLState() + " " + ex.getMessage(); }
            out.println(Base64.getEncoder().encodeToString(answer.getBytes(StandardCharsets.UTF_8)));
        }
    }

    static String run(Connection c, String sql) throws SQLException {
        try (Statement s = c.createStatement()) {
            if (!s.execute(sql)) return "count " + s.getUpdateCount();
            StringBuilder b = new StringBuilder("rows");
            try (ResultSet r = s.getResultSet()) {
                int n = r.getMetaData().getColumnCount();
                while (r.next()) {
                    b.append('\n');
                    for (int i = 1; i <= n; i++) b.append(i == 1 ? "" : " | ").append(text(r, i));
                }
            }
            return b.toString();
        }
    }

    static String text(ResultSet r, int i) throws SQLException {
        Object o = r.getObject(i);
        if (o == null) return "NULL";
        if (o instanceof Boolean) return (Boolean) o ? "TRUE" : "FALSE";
        if (o instanceof BigDecimal) return ((BigDecimal) o).toPlainString();
        if (o instanceof Double || o instanceof Float) { String s = o.toString(); return s.endsWith(".0") ? s.substring(0, s.length() - 2) : s; }
        if (o instanceof Timestamp) { String s = r.getTimestamp(i).toString(); return s.endsWith(".0") ? s.substring(0, s.length() - 2) : s; }
        if (o instanceof byte[]) { StringBuilder b = new StringBuilder("X'"); for (byte x : (byte[]) o) b.append(String.format("%02X", x)); return b.append('\'').toString(); }
        if (o instanceof Clob) return r.getString(i);
        return o.toString();
    }

    static void tablespace(Connection c, String name) throws SQLException {
        try (Statement s = c.createStatement()) { s.execute("CREATE TABLESPACE " + name); }
        catch (SQLException ex) { if (!"42710".equals(ex.getSQLState())) throw ex; }
    }

    /** Drops what earlier statements made. Several rounds, because objects depend on each other. */
    static void clean(Connection c) throws SQLException {
        String mine = " NOT LIKE 'SYS%' AND %s NOT IN ('NULLID', 'SQLJ', 'ERRORSCHEMA')";
        String[] lists = {
            "SELECT 'DROP VIEW \"' || RTRIM(VIEWSCHEMA) || '\".\"' || VIEWNAME || '\"' FROM SYSCAT.VIEWS WHERE VIEWSCHEMA" + mine.replace("%s", "VIEWSCHEMA"),
            "SELECT 'DROP TABLE \"' || RTRIM(TABSCHEMA) || '\".\"' || TABNAME || '\"' FROM SYSCAT.TABLES WHERE TYPE = 'T' AND TABSCHEMA" + mine.replace("%s", "TABSCHEMA"),
            "SELECT 'DROP SEQUENCE \"' || RTRIM(SEQSCHEMA) || '\".\"' || SEQNAME || '\"' FROM SYSCAT.SEQUENCES WHERE SEQTYPE = 'S' AND SEQSCHEMA" + mine.replace("%s", "SEQSCHEMA"),
            "SELECT 'DROP SCHEMA \"' || RTRIM(SCHEMANAME) || '\" RESTRICT' FROM SYSCAT.SCHEMATA WHERE SCHEMANAME" + mine.replace("%s", "SCHEMANAME")
        };
        tablespace(c, "IDXSPACE");
        tablespace(c, "LOBSPACE");
        for (int round = 0; round < 3; round++)
            for (String list : lists) {
                List<String> drops = new ArrayList<>();
                try (Statement s = c.createStatement(); ResultSet r = s.executeQuery(list)) { while (r.next()) drops.add(r.getString(1)); }
                for (String d : drops) try (Statement s = c.createStatement()) { s.execute(d); } catch (SQLException ex) { if (round == 2) throw ex; }
            }
        try (Statement s = c.createStatement()) { s.execute("SET CURRENT SCHEMA = 'TEST'"); }
    }
}
