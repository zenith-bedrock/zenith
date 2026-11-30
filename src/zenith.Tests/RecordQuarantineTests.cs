using System.Text;
using Xunit;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>
/// ADR §203: a stored record the server cannot read in full is never overwritten. Its bytes are quarantined first, and what can be
/// read is kept: a column keeps every block but the unknown ones, an inventory every slot but the unknown item's. The write-behind
/// worker survives a failing store.
/// </summary>
public sealed class RecordQuarantineTests
{
    public RecordQuarantineTests() => Blocks.EnsureLoaded();

    /// <summary>The same bytes with one name swapped for another of equal length, so the layout around it is untouched.</summary>
    private static byte[] Rename(byte[] blob, string from, string to)
    {
        Assert.Equal(from.Length, to.Length);
        var source = Encoding.UTF8.GetBytes(from);
        var target = Encoding.UTF8.GetBytes(to);
        var index = blob.AsSpan().IndexOf(source);
        Assert.True(index >= 0, $"'{from}' is not in the blob");
        var copy = (byte[])blob.Clone();
        target.CopyTo(copy, index);
        return copy;
    }

    private static byte[] Quarantined(IChunkStorage storage, RecordKey original)
    {
        var packed = storage.GetAsync(RecordKey.Quarantine(original)).AsTask().GetAwaiter().GetResult();
        Assert.NotNull(packed);
        Assert.True(RecordQuarantine.TryUnpack(packed, out var key, out var blob));
        Assert.Equal(original.ToBytes(), key);
        return blob;
    }

    [Fact]
    public async Task A_column_with_an_unknown_block_keeps_the_rest_and_quarantines_the_original()
    {
        var coord = new ChunkCoord(3, 4);
        var column = new WorldColumn(coord, 0, 24);
        var (stoneX, emeraldX, y, z) = (coord.X * 16 + 1, coord.X * 16 + 2, 10, coord.Z * 16 + 1);
        var emerald = Blocks.Palette.Require("minecraft:emerald_block");
        column.Set(stoneX, y, z, Blocks.Stone);
        column.Set(emeraldX, y, z, emerald);
        var stored = Rename(ColumnCodec.Encode(column, Blocks.Palette), "minecraft:emerald_block", "minecraft:emerald_blocx");

        var storage = new InMemoryChunkStorage();
        await storage.PutColumnAsync(coord, stored);
        var world = new World.World(storage);
        var loaded = await world.GetOrCreateColumnAsync(coord.X, coord.Z);

        Assert.Equal(Blocks.Stone, loaded.Get(stoneX, y, z));                                     // the build is kept
        Assert.Equal(Blocks.Palette.Require(ColumnCodec.UnknownBlockKey), loaded.Get(emeraldX, y, z)); // the unknown block shows as unknown
        Assert.Equal(stored, Quarantined(storage, RecordKey.Column(coord)));                          // and the original bytes are kept aside
    }

    [Fact]
    public async Task An_unreadable_column_is_quarantined_before_it_is_regenerated()
    {
        var coord = new ChunkCoord(-2, 7);
        var garbage = new byte[] { (byte)'Z', (byte)'C', 3, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F };
        var storage = new InMemoryChunkStorage();
        await storage.PutColumnAsync(coord, garbage);

        await new World.World(storage).GetOrCreateColumnAsync(coord.X, coord.Z);

        Assert.Equal(garbage, Quarantined(storage, RecordKey.Column(coord)));
    }

    [Fact]
    public async Task An_inventory_with_an_unknown_item_keeps_its_other_slots_and_quarantines_the_original()
    {
        var fx = new IntentTestFixture();
        var palette = fx.Context.ItemPalette;
        var saved = new PlayerInventory(seedStarterHotbar: false);
        Assert.True(saved.TrySet(0, StackId.FromItem(palette.Require("minecraft:diamond")), 5));
        Assert.True(saved.TrySet(1, StackId.FromItem(palette.Require("minecraft:emerald")), 7));
        var stored = Rename(saved.PackMainBlob(), "minecraft:diamond", "minecraft:diamonx");

        var uuid = Guid.NewGuid();
        var storage = new InMemoryChunkStorage();
        await storage.PutInventoryAsync(uuid, stored);
        var world = new World.World(storage);
        var loaded = new PlayerInventory(seedStarterHotbar: false);

        Assert.True(world.Persistence.TryLoadInventory(uuid, loaded));
        Assert.True(loaded.Get(0).IsEmpty);                       // only the unknown item's slot is lost to this build
        Assert.Equal(7, loaded.Get(1).Count);                     // the rest of the inventory is the player's
        Assert.Equal(stored, Quarantined(storage, RecordKey.Player(RecordKind.Inventory, uuid)));
    }

    [Fact]
    public async Task A_record_that_loads_exactly_is_not_quarantined()
    {
        var fx = new IntentTestFixture();
        var saved = new PlayerInventory(seedStarterHotbar: false);
        Assert.True(saved.TrySet(0, StackId.FromItem(fx.Context.ItemPalette.Require("minecraft:diamond")), 5));
        var uuid = Guid.NewGuid();
        var storage = new InMemoryChunkStorage();
        await storage.PutInventoryAsync(uuid, saved.PackMainBlob());

        Assert.True(new World.World(storage).Persistence.TryLoadInventory(uuid, new PlayerInventory(seedStarterHotbar: false)));

        var key = RecordKey.Quarantine(RecordKey.Player(RecordKind.Inventory, uuid));
        Assert.Null(await storage.GetAsync(key));
    }

    private sealed class FailingStore(int failures) : IRecordStore
    {
        private int _failuresLeft = failures;
        public readonly Dictionary<RecordKey, byte[]> Written = [];

        public byte[]? Get(RecordKey key) => Written.TryGetValue(key, out var v) ? v : null;

        public void Write(ReadOnlySpan<KeyValuePair<RecordKey, byte[]>> entries, bool durable)
        {
            if (Interlocked.Decrement(ref _failuresLeft) >= 0) throw new IOException("disk full");
            lock (Written) foreach (var (key, value) in entries) Written[key] = value;
        }

        public bool TryGetProperty(string property, out string value) { value = ""; return false; }
        public void Dispose() { }
    }

    [Fact]
    public async Task The_write_behind_worker_survives_a_failing_store_and_writes_once_it_recovers()
    {
        var store = new FailingStore(failures: 2);
        var reports = new List<string>();
        using var storage = new WriteBehindStorage(store, TimeSpan.FromMilliseconds(10), report: message => { lock (reports) reports.Add(message); });
        var key = RecordKey.Column(new ChunkCoord(1, 1));

        await storage.PutAsync(key, [1, 2, 3]);
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            lock (store.Written) if (store.Written.ContainsKey(key)) break;
            await Task.Delay(20);
        }

        lock (store.Written) Assert.True(store.Written.ContainsKey(key), "the record was never written after the store recovered");
        Assert.Equal(2, storage.WriteFailures);
        lock (reports) Assert.Equal(2, reports.Count);
    }
}
