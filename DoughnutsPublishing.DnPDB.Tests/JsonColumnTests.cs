using Microsoft.EntityFrameworkCore;

namespace DoughnutsPublishing.DnPDB.Tests;

[TestClass]
public class JsonColumnTests
{
    private sealed class Note
    {
        public int Id { get; set; }
        public string? Json { get; set; }
    }

    private sealed class Notes(string connection) : DbContext
    {
        public DbSet<Note> All => Set<Note>();
        protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseDnPDB(connection);
        protected override void OnModelCreating(ModelBuilder m) => m.Entity<Note>().Property(n => n.Json).HasColumnType("JSON");
    }

    [TestMethod]
    public void A_string_can_be_a_JSON_column()
    {
        using var database = new DnpDatabase();
        using (var db = new Notes(database.ConnectionString))
        {
            db.Database.EnsureCreated();
            db.AddRange(new Note { Json = """{"a":1}""" }, new Note());
            db.SaveChanges();
            db.All.First(n => n.Json != null).Json = """{"a":2}""";
            db.SaveChanges();
            db.Add(new Note { Json = "not json" });
            Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        }
        using (var db = new Notes(database.ConnectionString))
        {
            CollectionAssert.AreEqual(new[] { """{"a":2}""", null }, db.All.OrderBy(n => n.Id).Select(n => n.Json).ToArray());
            Assert.AreEqual(2, db.Database.SqlQuery<int>($"""SELECT JSON_VALUE("Json", '$.a' RETURNING INTEGER) AS "Value" FROM "All" WHERE "Id" = 1""").Single());
        }
    }
}
