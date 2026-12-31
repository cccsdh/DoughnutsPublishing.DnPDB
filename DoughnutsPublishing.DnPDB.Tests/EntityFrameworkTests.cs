using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

#pragma warning disable EF1002, EF1003 // the interpolated parts are names made up here

namespace DoughnutsPublishing.DnPDB.Tests;

public enum Status { New, Claimed, Done }

[Flags] public enum Marks { None = 0, A = 1, B = 2 }

public class Batch
{
    public int Id { get; set; }
    [MaxLength(50)] public string Name { get; set; } = "";
    public Status Status { get; set; }
    public List<Item> Items { get; set; } = [];
}

public class Item
{
    public long Id { get; set; }
    public int BatchId { get; set; }
    public Batch? Batch { get; set; }
    [MaxLength(100)] public string? Code { get; set; }
    public decimal Amount { get; set; }
    public decimal? Fee { get; set; }
    public bool Active { get; set; }
    public Marks Marks { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTime? Local { get; set; }
    public byte[]? Image { get; set; }
    public string? Notes { get; set; }
    public Status Status { get; set; }
}

public class Everything
{
    public Guid Id { get; set; }
    public byte Byte { get; set; }
    public sbyte SByte { get; set; }
    public short Short { get; set; }
    public ushort UShort { get; set; }
    public uint UInt { get; set; }
    public ulong ULong { get; set; }
    public float Float { get; set; }
    public double Double { get; set; }
    public char Char { get; set; }
    public DateOnly Date { get; set; }
    public TimeOnly Time { get; set; }
    public TimeSpan Span { get; set; }
    public DateTime Local { get; set; }
    public DateTimeOffset Zoned { get; set; }
    [Precision(28, 10)] public decimal Precise { get; set; }
    public int? Missing { get; set; }
    public List<string> Tags { get; set; } = [];
}

public class Account
{
    [MaxLength(20)] public string Key { get; set; } = "";
    [ConcurrencyCheck] public Guid Stamp { get; set; }
    public int Value { get; set; }
}

public class TestContext(string connectionString, string schema, bool retry = false, List<string>? log = null) : DbContext
{
    public string Schema => schema;
    public DbSet<Batch> Batches => Set<Batch>();
    public DbSet<Item> Items => Set<Item>();
    public DbSet<Everything> Everythings => Set<Everything>();
    public DbSet<Account> Accounts => Set<Account>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        options.UseDnPDB(connectionString, o => { if (retry) o.EnableRetryOnFailure(10, TimeSpan.FromMilliseconds(200)); })
            .ReplaceService<IModelCacheKeyFactory, PerSchema>();
        if (log != null) options.LogTo(log.Add, (id, _) => id.Name!.EndsWith("CommandExecuting"));
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(schema);
        model.Entity<Batch>().HasIndex(b => b.Name).IsUnique();
        model.Entity<Item>().Property(i => i.Status).HasConversion<string>().HasMaxLength(20);
        model.Entity<Account>().HasKey(a => a.Key);
        // Without a length, it takes 2000 characters there
        if (new DnpDbConnectionStringBuilder(connectionString).Dialect == DnpDialect.Oracle) model.Entity<Item>().Property(i => i.Notes).HasColumnType("NCLOB");
    }

    private sealed class PerSchema : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (((TestContext)context).Schema, designTime);
    }
}

[TestClass]
public class EntityFrameworkTests
{
    private static readonly DateTimeOffset Noon = new(2024, 2, 29, 12, 0, 0, TimeSpan.Zero);

    private const string Schema = "App";

    // Every test starts with a copy of this
    private static readonly ConcurrentDictionary<DnpDialect, Lazy<DnpDatabase>> Templates = [];

    private static DnpDatabase NewTemplate(DnpDialect dialect)
    {
        var database = new DnpDatabase(null, dialect);
        using var db = new TestContext(database.ConnectionString, Schema);
        db.Database.EnsureCreated();
        return database;
    }

    /// <summary>Lets the same tests run on databases with another dialect.</summary>
    protected virtual DnpDialect Dialect => DnpDialect.Iso;
    protected virtual sbyte SmallestByte => sbyte.MinValue;
    /// <summary>The decimals of 10.0 / 3.</summary>
    protected virtual int QuotientScale => 10;
    /// <summary>How many ticks the last decimal of a second has.</summary>
    protected virtual int SmallestTicks => 1;
    /// <summary>Whether a time keeps the offset that it came with.</summary>
    protected virtual bool KeepsOffsets => true;
    /// <summary>Whether LIKE without ESCAPE takes a backslash as one.</summary>
    protected virtual bool BackslashEscapes => false;
    protected virtual string DuplicateKey => "23505";
    /// <summary>Whether an empty string is NULL.</summary>
    protected virtual bool EmptyIsNull => false;
    /// <summary>Names as the dialect writes them.</summary>
    private string Sql(string text) => Dialect == DnpDialect.MySql ? text.Replace('"', '`') : text;

    /// <summary>Lets the same tests run through a server.</summary>
    protected virtual string Through(string text) => text;

    private DnpDatabase _database = null!;
    private string _connection = "";
    private readonly string _schema = Schema;

    private TestContext Open(bool retry = false, List<string>? log = null) => new(_connection, _schema, retry, log);

    [TestInitialize]
    public void Create()
    {
        _database = Templates.GetOrAdd(Dialect, d => new(() => NewTemplate(d))).Value.Clone();
        _connection = Through(_database.ConnectionString);
    }

    [TestCleanup] public void Remove() => _database.Dispose();

    private async Task SeedAsync()
    {
        await using var db = Open();
        db.Add(new Batch { Name = "one", Items =
        [
            new() { Code = "A-1", Amount = 10.50m, Active = true, Marks = Marks.A, Created = Noon, Local = new DateTime(2024, 2, 29, 23, 0, 0), Notes = "a%b" },
            new() { Code = "A-2", Amount = 20m, Fee = 3m, Marks = Marks.A | Marks.B, Created = Noon.AddDays(1), Notes = "a\\b" },
            new() { Code = null, Amount = 5m, Active = true, Created = Noon.AddDays(2) }
        ] });
        db.Add(new Batch { Name = "two", Status = Status.Done, Items = [new() { Code = " b_3 ", Amount = 1m, Created = Noon.AddHours(1) }] });
        db.Add(new Batch { Name = "empty" });
        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task Crud_WithGeneratedKeys()
    {
        var image = Enumerable.Range(0, 2_000_000).Select(i => (byte)(i * 7)).ToArray();
        var notes = new string('é', 1_500_000);
        await using (var db = Open())
        {
            var batch = new Batch { Name = "b", Items = [new() { Image = image, Notes = notes, Created = Noon }, new() { Created = Noon }] };
            db.Add(batch);
            Assert.AreEqual(3, await db.SaveChangesAsync());
            Assert.IsTrue(batch.Id > 0 && batch.Items.All(i => i.Id > 0 && i.BatchId == batch.Id));
        }
        await using (var db = Open())
        {
            var batch = await db.Batches.Include(b => b.Items).SingleAsync();
            var item = batch.Items.Single(i => i.Image != null);
            CollectionAssert.AreEqual(image, item.Image);
            Assert.AreEqual(notes, item.Notes);
            item.Amount = 7.25m;
            item.Image = null;
            db.Remove(batch.Items.Single(i => i != item));
            Assert.AreEqual(2, await db.SaveChangesAsync());
        }
        await using (var db = Open())
        {
            Assert.AreEqual(7.25m, (await db.Items.SingleAsync()).Amount);
            db.Remove(await db.Batches.SingleAsync());
            await db.SaveChangesAsync();
            Assert.AreEqual(0, await db.Items.CountAsync(), "the database cascades the delete");
        }
    }

    [TestMethod]
    public async Task EveryType_RoundTrips_AsParameterAndLiteral()
    {
        var e = new Everything
        {
            Id = Guid.NewGuid(), Byte = 255, SByte = SmallestByte, Short = -5, UShort = ushort.MaxValue, UInt = uint.MaxValue, ULong = ulong.MaxValue, Float = 1.5f,
            Double = -2.25e10, Char = 'é', Date = new(2024, 2, 29), Time = new TimeOnly(1, 2, 3).Add(TimeSpan.FromTicks(1234567 / SmallestTicks * SmallestTicks)),
            Span = new TimeSpan(-1, 2, 3, 4, 5), Local = new DateTime(2024, 2, 29, 1, 2, 3).AddTicks(7654321 / SmallestTicks * SmallestTicks),
            Zoned = new DateTimeOffset(2024, 2, 29, 1, 2, 3, TimeSpan.FromHours(KeepsOffsets ? -5 : 0)).AddTicks(7654321 / SmallestTicks * SmallestTicks), Precise = 123456789012345678.0123456789m, Tags = ["a", "b'c"]
        };
        await using (var db = Open())
        {
            db.Add(e);
            await db.SaveChangesAsync();
        }
        await using (var db = Open())
        {
            var r = await db.Everythings.SingleAsync();
            Assert.AreEqual(System.Text.Json.JsonSerializer.Serialize(e), System.Text.Json.JsonSerializer.Serialize(r));
            foreach (var property in db.Model.FindEntityType(typeof(Everything))!.GetProperties().Where(p => p.Name != nameof(Everything.Tags)))
            {
                var value = property.PropertyInfo!.GetValue(e);
                if (value == null) continue;
                var literal = property.GetRelationalTypeMapping().GenerateSqlLiteral(value);
                var count = (await db.Database.SqlQueryRaw<int>(Sql($"SELECT COUNT(*) AS \"Value\" FROM \"{_schema}\".\"Everythings\" WHERE \"{property.Name}\" = ") + literal).ToListAsync()).Single();
                Assert.AreEqual(1, count, $"{property.Name} = {literal}");
            }
            Assert.IsTrue(await db.Everythings.AnyAsync(x => x.Id == e.Id && x.Zoned == e.Zoned.ToUniversalTime() && x.Span == e.Span && x.Precise == e.Precise && x.Time == e.Time));
        }
    }

    [TestMethod]
    public async Task Queries_FilterGroupJoinAndPage()
    {
        await SeedAsync();
        await using var db = Open();
        string? none = null;
        var codes = new List<string> { "A-1", "A-2" };
        var ids = new[] { Status.New, Status.Done };
        var min = 5m;
        Assert.AreEqual(2, await db.Items.CountAsync(i => i.Active));
        Assert.AreEqual(2, await db.Items.CountAsync(i => !i.Active));
        Assert.AreEqual(1, await db.Items.CountAsync(i => i.Code == none));
        Assert.AreEqual(3, await db.Items.CountAsync(i => i.Code != "A-1"));
        Assert.AreEqual(2, await db.Items.CountAsync(i => codes.Contains(i.Code!)));
        Assert.AreEqual(3, await db.Batches.CountAsync(b => ids.Contains(b.Status)));
        Assert.AreEqual(0, await db.Items.CountAsync(i => new List<string>().Contains(i.Code!)));
        Assert.AreEqual(2, await db.Items.CountAsync(i => i.Marks.HasFlag(Marks.A)));
        Assert.AreEqual(1, await db.Items.CountAsync(i => (i.Marks & Marks.B) != 0));
        Assert.AreEqual(1, await db.Items.CountAsync(i => i.Status == Status.New && i.Batch!.Status == Status.Done));
        Assert.AreEqual(2, await db.Items.CountAsync(i => i.Created > Noon.AddHours(1)));
        Assert.AreEqual(36.5m, await db.Items.SumAsync(i => i.Amount));
        Assert.AreEqual(0m, await db.Items.Where(i => i.Id < 0).SumAsync(i => i.Amount));
        Assert.AreEqual(9.125m, await db.Items.AverageAsync(i => i.Amount));
        Assert.AreEqual(20m, await db.Items.MaxAsync(i => i.Amount));
        Assert.AreEqual(3m, await db.Items.SumAsync(i => i.Fee));
        Assert.AreEqual(Math.Round(3.3333333333m, QuotientScale), Math.Round(await db.Items.Where(i => i.Amount == 10.5m).Select(i => (i.Amount - 0.5m) / 3m).SingleAsync(), QuotientScale));
        Assert.IsTrue(await db.Batches.AllAsync(b => b.Name != ""));

        var groups = await db.Items.GroupBy(i => i.Batch!.Name).Select(g => new { g.Key, N = g.Count(), Sum = g.Sum(i => i.Amount), Active = g.Count(i => i.Active), Last = g.Max(i => i.Created) })
            .OrderBy(g => g.Key).ToListAsync();
        Assert.AreEqual("one 3 35.50 2|two 1 1.00 0", string.Join('|', groups.Select(g => FormattableString.Invariant($"{g.Key} {g.N} {g.Sum:0.00} {g.Active}"))));
        Assert.AreEqual(Noon.AddDays(2), groups[0].Last);

        var page = await db.Items.OrderByDescending(i => i.Amount).ThenBy(i => i.Id).Skip(1).Take(2).Select(i => i.Amount).ToListAsync();
        CollectionAssert.AreEqual(new[] { 10.5m, 5m }, page);
        var latest = await db.Batches.OrderBy(b => b.Name).Select(b => new { b.Name, N = b.Items.Count, First = b.Items.OrderBy(i => i.Created).Select(i => i.Code).FirstOrDefault(), min }).ToListAsync();
        Assert.AreEqual("empty:0:|one:3:A-1|two:1: b_3 ", string.Join('|', latest.Select(b => $"{b.Name}:{b.N}:{b.First}")));
        Assert.IsTrue(latest.All(b => b.min == 5m));
        var left = await (from b in db.Batches join i in db.Items on b.Id equals i.BatchId into g from i in g.DefaultIfEmpty() orderby b.Id, i!.Id select new { b.Name, Code = i == null ? "none" : i.Code }).ToListAsync();
        Assert.HasCount(5, left);
        Assert.AreEqual("none", left[^1].Code);
        Assert.HasCount(3, await db.Batches.Include(b => b.Items.Where(i => i.Active)).AsSplitQuery().ToListAsync());
        Assert.HasCount(3, await db.Batches.Include(b => b.Items).OrderBy(b => b.Id).Take(5).ToListAsync());
        Assert.AreEqual(3, await db.Items.Select(i => i.Batch!.Name).Union(db.Batches.Select(b => b.Name)).CountAsync());
        Assert.HasCount(2, await db.Items.GroupBy(i => i.BatchId).Select(g => g.OrderByDescending(i => i.Amount).First()).ToListAsync());
        Assert.HasCount(1, await db.Batches.FromSqlRaw(Sql($"SELECT * FROM \"{_schema}\".\"Batches\" WHERE \"Name\" = {{0}}"), "two").Where(b => b.Id > 0).ToListAsync());
    }

    [TestMethod]
    public async Task Strings_Translate()
    {
        await SeedAsync();
        await using var db = Open();
        string percent = "%", under = "_", a = "A-", two = "2", lower = "a-1", empty = "";
        async Task Is(int expected, System.Linq.Expressions.Expression<Func<Item, bool>> filter) => Assert.AreEqual(expected, await db.Items.CountAsync(filter), filter.ToString());
        await Is(1, i => i.Notes!.Contains(percent));
        await Is(1, i => i.Notes!.Contains("%"));
        await Is(1, i => i.Notes!.Contains("\\"));
        await Is(1, i => i.Code!.Contains("_"));
        await Is(1, i => i.Code!.Contains(under));
        await Is(EmptyIsNull ? 0 : 3, i => i.Code!.Contains(empty));
        await Is(2, i => i.Code!.StartsWith(a));
        await Is(2, i => i.Code!.StartsWith("A-"));
        await Is(1, i => i.Code!.EndsWith(two));
        await Is(1, i => i.Code!.EndsWith("2"));
        await Is(2, i => !i.Code!.StartsWith(a));
        await Is(1, i => i.Code!.ToLower() == lower);
        await Is(1, i => i.Code!.Trim().ToUpper() == "B_3");
        await Is(1, i => i.Code!.Length == 5);
        await Is(2, i => i.Code!.Substring(0, 2) == "A-");
        await Is(1, i => i.Code!.Substring(2) == "2");
        await Is(2, i => i.Code!.IndexOf("-") == 1);
        await Is(1, i => i.Code!.Replace("A-", "x") == "x1");
        await Is(1, i => string.IsNullOrWhiteSpace(i.Code));
        await Is(1, i => string.IsNullOrEmpty(i.Code));
        await Is(1, i => i.Code + "!" == "A-1!");
        await Is(BackslashEscapes ? 0 : 1, i => EF.Functions.Like(i.Notes, "a\\b"));
        await Is(1, i => string.Compare(i.Code, "A-1") > 0 && i.Amount == 20);
        await Is(4, i => i.Id.ToString() != "");
        CollectionAssert.AreEquivalent(new[] { "one/A-1", "one/A-2", "one/", "two/ b_3 " }, await db.Items.Select(i => i.Batch!.Name + "/" + i.Code).ToListAsync());
    }

    [TestMethod]
    public async Task DatesAndMath_Translate()
    {
        await SeedAsync();
        await using var db = Open();
        var first = db.Items.Where(i => i.Code == "A-1");
        var days = 1.5;
        var r = await first.Select(i => new
        {
            i.Created.Year, i.Created.Month, i.Created.Day, i.Created.Hour, i.Local!.Value.Date, i.Local.Value.DayOfWeek, Later = i.Created.AddDays(days), Constant = i.Created.AddHours(0.5),
            NextYear = i.Created.AddMonths(12), Abs = Math.Abs(-i.Amount), Max = Math.Max(i.Amount, 11m), Floor = Math.Floor(i.Amount), Mod = i.Id % 1, Not = ~i.BatchId, Id = i.BatchId
        }).SingleAsync();
        Assert.AreEqual((2024, 2, 29, 12), (r.Year, r.Month, r.Day, r.Hour));
        Assert.AreEqual(new DateTime(2024, 2, 29), r.Date);
        Assert.AreEqual(DayOfWeek.Thursday, r.DayOfWeek);
        Assert.AreEqual(Noon.AddDays(1.5), r.Later);
        Assert.AreEqual(Noon.AddHours(0.5), r.Constant);
        Assert.AreEqual(Noon.AddMonths(12), r.NextYear);
        Assert.AreEqual((10.5m, 11m, 10m), (r.Abs, r.Max, r.Floor));
        Assert.AreEqual(~r.Id, r.Not);
        var now = await first.Select(i => new { Offset = DateTimeOffset.UtcNow, Utc = DateTime.UtcNow, Local = DateTime.Now }).SingleAsync();
        Assert.IsLessThan(60, Math.Abs((now.Offset - DateTimeOffset.UtcNow).TotalSeconds), $"{now.Offset}");
        Assert.IsLessThan(60, Math.Abs((now.Utc - DateTime.UtcNow).TotalSeconds), $"{now.Utc}");
        Assert.IsLessThan(60, Math.Abs((now.Local - DateTime.Now).TotalSeconds), $"{now.Local}");
        Assert.AreEqual(2, await db.Items.CountAsync(i => i.Created - Noon >= TimeSpan.FromDays(1)));
    }

    [TestMethod]
    public async Task Arguments_CanBeCalculated()
    {
        await SeedAsync();
        await using var db = Open();
        var (one, two) = (1, 2);
        var r = await db.Items.Where(i => i.Code == "A-1").Select(i => new
        {
            Days = i.Created.AddDays(i.Code!.Length - one), Months = i.Created.AddMonths(i.Code.Length + one), Span = i.Created - i.Created.AddHours(-(i.Code.Length + one)),
            Cut = i.Code.Substring(i.Code.Length - two, one), Left = (i.Code.Length + one) << (one + one), Right = -(i.Code.Length + two) >> one, Whole = (i.Code.Length + two) / two,
            Far = (i.Created - new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalDays
        }).SingleAsync();
        Assert.AreEqual((Noon.AddDays(2), Noon.AddMonths(4), TimeSpan.FromHours(4)), (r.Days, r.Months, r.Span));
        Assert.AreEqual(("-", 16, -5 >> 1, 2, 8825.5), (r.Cut, r.Left, r.Right, r.Whole, r.Far));
        Assert.AreEqual(1, await db.Items.CountAsync(i => i.Created - new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero) > TimeSpan.FromDays(8827)));
    }

    [TestMethod]
    public async Task ExecuteUpdateAndDelete()
    {
        await SeedAsync();
        await using var db = Open();
        var note = "changed";
        Assert.AreEqual(2, await db.Items.Where(i => i.Active).ExecuteUpdateAsync(s => s.SetProperty(i => i.Active, false).SetProperty(i => i.Notes, note).SetProperty(i => i.Amount, i => i.Amount + 1)));
        Assert.AreEqual(38.5m, await db.Items.SumAsync(i => i.Amount));
        // Through a relationship, in the filter and in the value
        Assert.AreEqual(1, await db.Items.Where(i => i.Batch!.Status == Status.Done).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, Status.Done)));
        Assert.AreEqual(Status.Done, (await db.Items.AsNoTracking().SingleAsync(i => i.Batch!.Name == "two")).Status);
        Assert.AreEqual(3, await db.Items.Join(db.Batches, i => i.BatchId, b => b.Id, (i, b) => new { i, b }).Where(x => x.b.Name == "one")
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.i.Code, x => x.b.Name)));
        Assert.AreEqual(3, await db.Items.CountAsync(i => i.Code == "one"));
        Assert.AreEqual(1, await db.Batches.Where(b => !b.Items.Any()).ExecuteDeleteAsync());
        Assert.AreEqual(1, await db.Items.OrderBy(i => i.Id).Take(1).ExecuteUpdateAsync(s => s.SetProperty(i => i.Code, (string?)null)));
        Assert.AreEqual(3, await db.Items.Where(i => i.Batch!.Name == "one").ExecuteDeleteAsync());
        Assert.AreEqual(1, await db.Items.CountAsync());
    }

    [TestMethod]
    public async Task Conflicts_AreReported()
    {
        await using var db = Open();
        db.Add(new Account { Key = "k", Stamp = Guid.NewGuid() });
        await db.SaveChangesAsync();
        await using (var other = Open())
        {
            var account = await other.Accounts.SingleAsync();
            (account.Stamp, account.Value) = (Guid.NewGuid(), 1);
            await other.SaveChangesAsync();
        }
        var stale = await db.Accounts.SingleAsync();
        (stale.Stamp, stale.Value) = (Guid.NewGuid(), 2);
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.Remove(stale);
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.Add(new Account { Key = "k" });
        var error = await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.AreEqual(DuplicateKey, ((DnpDbException)error.InnerException!).SqlState);
    }

    [TestMethod]
    public async Task Transactions_RollBackTogether()
    {
        await using var db = Open();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.Add(new Batch { Name = "x" });
            await db.SaveChangesAsync();
            db.Add(new Batch { Name = "x" });
            await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();
            Assert.AreEqual(1, await db.Batches.CountAsync(), "only the failed save is undone");
            await tx.RollbackAsync();
        }
        Assert.AreEqual(0, await db.Batches.CountAsync());
        db.AddRange(new Batch { Name = "y" }, new Batch { Name = "z" }, new Batch { Name = "y" });
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.AreEqual(0, await db.Batches.CountAsync(), "a save is all or nothing");
    }

    /// <summary>Workers claim rows and rewrite large values while others read them, as the workflow engine does.</summary>
    [TestMethod]
    public async Task Claims_AreExclusive_AndLargeValuesIntact_UnderLoad()
    {
        const int rows = 200;
        static byte[] Image(long seed, int size) => Enumerable.Range(0, size).Select(i => (byte)(seed * 31 + i)).ToArray();
        await using (var db = Open())
        {
            db.Add(new Batch { Name = "load", Items = Enumerable.Range(0, rows).Select(i => new Item { Created = Noon, Code = i.ToString(), Image = Image(i, 20_000), Notes = new string((char)('a' + i % 26), 5_000) }).ToList() });
            await db.SaveChangesAsync();
        }
        var claims = 0;
        var reads = 0;
        using var stop = new CancellationTokenSource();
        var workers = Enumerable.Range(0, 6).Select(w => Task.Run(async () =>
        {
            while (true)
            {
                await using var db = Open(retry: true);
                var free = await db.Items.Where(i => i.Status == Status.New).OrderBy(i => i.Id).Select(i => (long?)i.Id).FirstOrDefaultAsync();
                if (free == null) return;
                if (await db.Items.Where(i => i.Id == free && i.Status == Status.New).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, Status.Claimed)) == 0) continue;
                Interlocked.Increment(ref claims);
                var item = await db.Items.SingleAsync(i => i.Id == free);
                item.Notes = new string((char)('A' + w), 6_000);
                item.Image = Image(long.Parse(item.Code!), 30_000);
                await db.SaveChangesAsync();
            }
        })).ToArray();
        var readers = Enumerable.Range(0, 4).Select(r => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await using var db = Open(retry: true);
                foreach (var item in await db.Items.AsNoTracking().OrderBy(i => i.Id).Skip(Random.Shared.Next(rows - 20)).Take(20).ToListAsync())
                {
                    Assert.IsTrue(item.Notes!.Distinct().Count() == 1 && item.Notes!.Length is 5_000 or 6_000);
                    CollectionAssert.AreEqual(Image(long.Parse(item.Code!), item.Image!.Length), item.Image);
                    Interlocked.Increment(ref reads);
                }
            }
        })).ToArray();
        await Task.WhenAll(workers);
        await stop.CancelAsync();
        await Task.WhenAll(readers);
        Assert.AreEqual(rows, claims);
        Assert.IsGreaterThan(100, reads);
    }

    [TestMethod]
    [DataRow("Database=")]
    [DataRow("File=")]
    public async Task EnsureCreated_AndDeleted(string kind)
    {
        var text = kind + (kind == "File=" ? Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db") : Guid.NewGuid().ToString());
        await using var db = new TestContext(text, "Own");
        Assert.IsFalse(await db.Database.CanConnectAsync());
        Assert.IsTrue(await db.Database.EnsureCreatedAsync());
        Assert.IsFalse(await db.Database.EnsureCreatedAsync());
        db.Add(new Batch { Name = "b" });
        db.SaveChanges();
        await using (var other = new TestContext(text, "Own")) Assert.AreEqual(1, other.Batches.Count());
        Assert.IsTrue(db.Database.EnsureDeleted());
        Assert.IsFalse(db.Database.EnsureDeleted());
        Assert.IsTrue(db.Database.EnsureCreated());
        Assert.AreEqual(0, db.Batches.Count());
        db.Database.EnsureDeleted();
    }

    [TestMethod]
    public void OpenConnection_ToAPrivateDatabase_IsShared()
    {
        using var connection = new DnpDbConnection("Database=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<Blogs>().UseDnPDB(connection).Options;
        for (var i = 0; i < 2; i++)
        {
            using (var db = new Blogs(options))
            {
                Assert.IsTrue(db.Database.EnsureCreated());
                db.Add(new Blog { Name = "x" });
                db.SaveChanges();
            }
            using (var db = new Blogs(options))
            {
                Assert.AreEqual(1, db.Set<Blog>().Count());
                Assert.IsTrue(db.Database.EnsureDeleted());
            }
        }
    }

    [TestMethod]
    public async Task LateralJoins_Translate()
    {
        await SeedAsync();
        await using var db = Open();
        // CROSS APPLY and OUTER APPLY elsewhere
        var top = await db.Batches.OrderBy(b => b.Name).SelectMany(b => b.Items.OrderByDescending(i => i.Amount).Take(2), (b, i) => new { b.Name, i.Amount }).ToListAsync();
        Assert.AreEqual("one 20,one 10.5,two 1", string.Join(',', top.OrderBy(t => t.Name).ThenByDescending(t => t.Amount).Select(t => FormattableString.Invariant($"{t.Name} {t.Amount:0.#}"))));
        var outer = await db.Batches.OrderBy(b => b.Name).SelectMany(b => db.Items.Where(i => i.BatchId == b.Id && i.Amount > 5).OrderBy(i => i.Id).Take(1).DefaultIfEmpty(), (b, i) => new { b.Name, Code = i!.Code }).ToListAsync();
        Assert.AreEqual("empty:,one:A-1,two:", string.Join(',', outer.Select(o => $"{o.Name}:{o.Code}")));
        var nested = await db.Batches.OrderBy(b => b.Name).Select(b => new { b.Name, Top = b.Items.OrderByDescending(i => i.Amount).Select(i => i.Amount).Take(2).ToList() }).ToListAsync();
        Assert.AreEqual("0,2,1", string.Join(',', nested.Select(n => n.Top.Count)));
    }

    [TestMethod]
    public async Task MoreTranslations()
    {
        await SeedAsync();
        await using var db = Open();
        var first = db.Items.Where(i => i.Code == "A-1");
        var r = await first.Select(i => new
        {
            Days = (i.Local!.Value - new DateTime(2024, 2, 1)).TotalDays, Hours = (i.Created - Noon.AddDays(-2)).TotalHours, Whole = (i.Created - Noon.AddHours(-50)).Days, Plus = i.Created + TimeSpan.FromMinutes(5),
            Day = DateOnly.FromDateTime(i.Local.Value), Time = TimeOnly.FromDateTime(i.Local.Value), i.Local.Value.TimeOfDay, i.Local.Value.DayOfYear, i.Created.UtcDateTime,
            Round = Math.Round(i.Amount), Round1 = Math.Round(i.Amount + 0.05m, 1), Up = Math.Round(i.Amount, MidpointRounding.AwayFromZero), Pow = Math.Pow((double)i.Amount, 2), Bool = Convert.ToInt32(i.Active),
            Pad = i.Code!.PadLeft(6, '*'), Cut = i.Code.PadLeft(2), New = Guid.NewGuid(), Half = i.Amount / 4, Number = Convert.ToInt32(i.Code.Substring(2))
        }).SingleAsync();
        Assert.AreEqual(28 + 23 / 24.0, r.Days, 1e-9);
        Assert.AreEqual(48, r.Hours, 1e-9);
        Assert.AreEqual(2, r.Whole);
        Assert.AreEqual(Noon.AddMinutes(5), r.Plus);
        Assert.AreEqual((new DateOnly(2024, 2, 29), new TimeOnly(23, 0), TimeSpan.FromHours(23), 60, Noon.UtcDateTime), (r.Day, r.Time, r.TimeOfDay, r.DayOfYear, r.UtcDateTime));
        Assert.AreEqual((10m, 10.6m, 11m, 110.25, 1), (r.Round, r.Round1, r.Up, r.Pow, r.Bool));
        Assert.AreEqual(("***A-1", "A-1", 2.625m, 1), (r.Pad, r.Cut, r.Half, r.Number));
        Assert.AreNotEqual(Guid.Empty, r.New);
        var joined = await db.Items.GroupBy(i => i.Batch!.Name).OrderBy(g => g.Key).Select(g => string.Join("; ", g.OrderByDescending(i => i.Amount).Select(i => i.Code))).ToListAsync();
        Assert.AreEqual(EmptyIsNull ? "A-2; A-1| b_3 " : "A-2; A-1; | b_3 ", string.Join('|', joined));
        Assert.AreEqual(1, await db.Items.CountAsync(i => i.Amount % 4 == 2.5m));
        var recent = await db.Items.Where(i => EF.Functions.Like(i.Code!, "A-_")).Select(i => i.Id).ToListAsync();
        Assert.HasCount(2, recent);
        Assert.AreEqual(2, await db.Items.Where(i => i.Amount > 1).Select(i => i.BatchId).Except(db.Items.Where(i => i.Amount > 100).Select(i => i.BatchId)).CountAsync() + await db.Items.Where(i => i.Active).Select(i => i.BatchId).Distinct().CountAsync());
    }

    [TestMethod]
    public async Task ExecuteUpdate_ThroughOptionalRelationsAndPages()
    {
        await SeedAsync();
        await using var db = Open();
        Assert.AreEqual(4, await (from i in db.Items join b in db.Batches.Where(b => b.Name == "one") on i.BatchId equals b.Id into g from b in g.DefaultIfEmpty() select new { i, b })
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.i.Code, x => x.b == null ? "none" : x.b.Name)));
        Assert.AreEqual("none,one,one,one", string.Join(',', await db.Items.Select(i => i.Code).OrderBy(c => c).ToListAsync()));
        Assert.AreEqual(2, await db.Items.OrderByDescending(i => i.Amount).Take(2).ExecuteDeleteAsync());
        Assert.AreEqual(6m, await db.Items.SumAsync(i => i.Amount));
    }

    [TestMethod]
    public async Task SameSave_ReusesPlans_ForManyRows()
    {
        await using var db = Open();
        db.AddRange(Enumerable.Range(0, 3000).Select(i => new Batch { Name = "b" + i }));
        Assert.AreEqual(3000, await db.SaveChangesAsync());
        foreach (var b in db.Batches.Local) b.Status = Status.Done;
        Assert.AreEqual(3000, await db.SaveChangesAsync());
        Assert.AreEqual(3000, await db.Batches.CountAsync(b => b.Status == Status.Done));
    }

    public class Blog { public int Id { get; set; } public string Name { get; set; } = ""; }
    private class Blogs(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder model) => model.Entity<Blog>();
    }

    private sealed class WithJson(DbContextOptions options) : DbContext(options)
    {
        public class Owner { public int Id { get; set; } public Part Part { get; set; } = new(); }
        public class Part { public string Name { get; set; } = ""; }
        protected override void OnModelCreating(ModelBuilder model) => model.Entity<Owner>().OwnsOne(o => o.Part, p => p.ToJson());
    }

    private sealed class WithVersion(DbContextOptions options) : DbContext(options)
    {
        public class Row { public int Id { get; set; } [Timestamp] public byte[] Version { get; set; } = []; }
        protected override void OnModelCreating(ModelBuilder model) => model.Entity<Row>();
    }

    [TestMethod]
    public void Unsupported_IsSaidClearly()
    {
        var options = new DbContextOptionsBuilder().UseDnPDB("Database=:memory:").Options;
        StringAssert.Contains(Assert.ThrowsExactly<NotSupportedException>(() => new WithJson(options).Model).Message, "ToJson");
        StringAssert.Contains(Assert.ThrowsExactly<NotSupportedException>(() => new WithVersion(options).Model).Message, "row version");
    }
}
