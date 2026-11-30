using System.Text;
using Xunit;
using Zenith.LevelDB;

namespace leveldb.Tests;

/// <summary>
/// ADR §202: ZLDB never deletes, replays or rewrites what it cannot identify as its own, and never starts empty over existing tables.
/// Each test reproduces one way the store used to lose data and checks that nothing is lost now.
/// </summary>
public sealed class NoDataLossTests
{
    private static string NewDir() => Path.Combine(Path.GetTempPath(), "zenith-leveldb-loss-" + Guid.NewGuid().ToString("N"));

    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    /// <summary>A database with <paramref name="count"/> keys in tables (a tiny write buffer flushes as it goes) and nothing left in the log.</summary>
    private static void WriteTables(string dir, int count)
    {
        using var db = new DB(new Options { CreateIfMissing = true, WriteBufferSize = 256, BackgroundCompaction = false }, dir);
        for (var i = 0; i < count; i++)
            db.Put(B($"key{i:D4}"), B(new string('v', 64)));
    }

    private static Dictionary<string, byte[]> Snapshot(string dir) =>
        Directory.EnumerateFiles(dir).Where(f => Path.GetFileName(f) != "LOCK")
            .ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);

    [Fact]
    public void A_BDS_LevelDB_is_refused_and_left_exactly_as_it_was()
    {
        var dir = NewDir();
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "CURRENT"), "MANIFEST-000043\n");
            File.WriteAllBytes(Path.Combine(dir, "MANIFEST-000043"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(dir, "000046.ldb"), new byte[200]);
            File.WriteAllBytes(Path.Combine(dir, "000045.log"), new byte[64]);
            var before = Snapshot(dir);

            Assert.Throws<InvalidOperationException>(() => new DB(new Options { CreateIfMissing = true }, dir));
            Assert.Throws<InvalidOperationException>(() => DB.Repair(dir, new Options()));

            var after = Snapshot(dir);
            Assert.Equal(before.Keys.Order(), after.Keys.Order());
            foreach (var (name, bytes) in before) Assert.Equal(bytes, after[name]);
        }
        finally { TryDelete(dir); }
    }

    [Fact]
    public void An_empty_CURRENT_over_existing_tables_is_refused_and_repair_adopts_the_tables()
    {
        var dir = NewDir();
        try
        {
            WriteTables(dir, 200);
            var tables = Directory.GetFiles(dir, "*.ldb");
            Assert.NotEmpty(tables);
            File.WriteAllText(Path.Combine(dir, "CURRENT"), ""); // what an unsynced rename can leave after a power loss

            Assert.Throws<InvalidDataException>(() => new DB(new Options { CreateIfMissing = true }, dir));
            Assert.All(tables, t => Assert.True(File.Exists(t), $"{Path.GetFileName(t)} was deleted"));

            DB.Repair(dir, new Options());
            using var db = new DB(new Options(), dir);
            for (var i = 0; i < 200; i++)
                Assert.True(db.TryGet(B($"key{i:D4}"), out _), $"key{i:D4} lost");
        }
        finally { TryDelete(dir); }
    }

    [Fact]
    public void A_missing_CURRENT_over_existing_tables_is_refused_too()
    {
        var dir = NewDir();
        try
        {
            WriteTables(dir, 120);
            File.Delete(Path.Combine(dir, "CURRENT"));
            var tables = Directory.GetFiles(dir, "*.ldb");

            Assert.Throws<InvalidDataException>(() => new DB(new Options { CreateIfMissing = true }, dir));
            Assert.All(tables, t => Assert.True(File.Exists(t)));
        }
        finally { TryDelete(dir); }
    }

    [Fact]
    public void A_listed_table_that_no_longer_reads_as_ZLDB_is_an_error_not_residue()
    {
        var dir = NewDir();
        try
        {
            WriteTables(dir, 120);
            var victim = Path.Combine(dir, File.ReadAllLines(Path.Combine(dir, "CURRENT")).First(l => l.Length > 0));
            var bytes = File.ReadAllBytes(victim);
            bytes[^44] ^= 0xFF; // one flipped byte in the footer's magic
            File.WriteAllBytes(victim, bytes);

            Assert.Throws<InvalidDataException>(() => new DB(new Options(), dir));
            Assert.True(File.Exists(victim), "the damaged table was deleted");
        }
        finally { TryDelete(dir); }
    }

    [Fact]
    public void An_unlisted_file_that_is_not_a_ZLDB_table_is_never_deleted()
    {
        var dir = NewDir();
        try
        {
            WriteTables(dir, 50);
            var stranger = Path.Combine(dir, "999999.ldb");
            File.WriteAllBytes(stranger, new byte[300]);

            using (new DB(new Options(), dir)) { }

            Assert.True(File.Exists(stranger));
        }
        finally { TryDelete(dir); }
    }

    [Fact]
    public void A_log_that_shows_corruption_is_reported_and_kept()
    {
        var dir = NewDir();
        try
        {
            // A crash leaves the log full: copy it while the database is open (writes synced), then put the copy back as if the
            // process had died, with its last record's body damaged.
            string log;
            byte[] crashed;
            using (var db = new DB(new Options { CreateIfMissing = true, BackgroundCompaction = false }, dir))
            {
                db.Put(new WriteOptions { Sync = true }, B("a"), B("1"));
                db.Put(new WriteOptions { Sync = true }, B("b"), B("2"));
                log = Directory.GetFiles(dir, "*.log").OrderBy(f => f).Last();
                using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                crashed = new byte[stream.Length];
                stream.ReadExactly(crashed);
            }

            Assert.True(crashed.Length > 12, "the log held no record to damage");
            crashed[^1] ^= 0xFF;
            log = Path.Combine(dir, "999990.log");
            File.WriteAllBytes(log, crashed);

            var reports = new List<string>();
            using (new DB(new Options { OnCorruption = reports.Add }, dir)) { }

            Assert.NotEmpty(reports);
            Assert.True(File.Exists(log + ".corrupt"), "the corrupt log was deleted instead of kept");
        }
        finally { TryDelete(dir); }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }
}
