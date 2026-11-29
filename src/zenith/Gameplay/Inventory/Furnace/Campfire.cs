using Zenith.Gameplay.Replication;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// The campfire and the soul campfire (ADR §188): a block with four cooking places and no window. Food a player puts on a lit campfire
/// cooks for <see cref="CookTicks"/> and drops beside it; a shovel puts it out, flint and steel lights it again, a water splash puts it
/// out, and a body standing in a lit one is set alight. Recipes are the BDS packs' furnace recipes tagged for the campfire station.
/// </summary>
sealed record CampfireType(string Block, string Station)
{
    public static readonly CampfireType Campfire = new("minecraft:campfire", "campfire");
    public static readonly CampfireType SoulCampfire = new("minecraft:soul_campfire", "soul_campfire");

    /// <summary>Thirty seconds, for every recipe and both campfires (Dragonfly; minecraft.wiki, Campfire).</summary>
    public const short CookTicks = 600;

    private static readonly CampfireType[] All = [Campfire, SoulCampfire];

    public static bool TryOf(int runtimeId, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out CampfireType? type)
    {
        type = null;
        if (!Blocks.TryGetName(runtimeId, out var name)) return false;
        foreach (var candidate in All)
            if (name == candidate.Block) { type = candidate; return true; }
        return false;
    }

    public static bool IsCampfire(int runtimeId) => TryOf(runtimeId, out _);

    /// <summary>A campfire that burns (not put out).</summary>
    public static bool IsLit(int runtimeId) =>
        IsCampfire(runtimeId) && Blocks.Catalog.States.TryGet(runtimeId, StateKeys.Extinguished, out var extinguished) && !extinguished;

    /// <summary>The same campfire, lit or put out, facing kept.</summary>
    public static int WithExtinguished(int runtimeId, bool extinguished)
    {
        var next = runtimeId;
        return Blocks.Catalog.States.TrySet(ref next, StateKeys.Extinguished, extinguished) ? next : runtimeId;
    }
}

/// <summary>The campfire operations several systems share: what a held item does to one, and what it holds when it breaks.</summary>
static class Campfires
{
    /// <summary>What a right click with <paramref name="held"/> does to the campfire <paramref name="block"/>.</summary>
    public enum Use : byte { None, Cook, Extinguish }

    public static Use UseOf(int block, StackId held, FurnaceRecipes recipes)
    {
        if (!CampfireType.TryOf(block, out var type) || held.IsEmpty) return Use.None;
        if (Tools.IsShovel(held)) return CampfireType.IsLit(block) ? Use.Extinguish : Use.None;
        return recipes.TryMatch(held, type.Station, out _, out _) ? Use.Cook : Use.None;
    }

    /// <summary>Puts one <paramref name="food"/> on the first free place; false when all four are taken.</summary>
    public static bool TryAddFood(World.World world, int x, int y, int z, StackId food)
    {
        var campfire = world.Campfires.Ensure(x, y, z);
        for (var i = 0; i < CampfireEntity.SlotCount; i++)
        {
            if (!campfire.Slots[i].IsEmpty) continue;
            campfire.Slots[i] = new InventorySlot(food, 1);
            campfire.CookTicks[i] = CampfireType.CookTicks;
            world.MarkBlockEntityDirty(x, z);
            return true;
        }
        return false;
    }

    /// <summary>What a campfire that is being broken holds (it falls out); null when the block is not a campfire.</summary>
    public static IReadOnlyList<InventorySlot>? BrokenContents(World.World world, int x, int y, int z, int previous) =>
        !CampfireType.IsCampfire(previous) ? null
        : world.Campfires.TryGet(x, y, z, out var campfire) ? campfire.CaptureSnapshot() : [];

    /// <summary>The campfire went: its block entity goes too, and the clients forget its items with the block.</summary>
    public static void Remove(World.World world, int x, int y, int z) => _ = world.Campfires.TryRemove(x, y, z, out _);
}

/// <summary>
/// Cooks the food on every loaded lit campfire: each item counts down on its own and drops beside the campfire, cooked, when done. A
/// campfire that is put out keeps its food, uncooked, until it is lit again.
/// </summary>
[Zenith.Gameplay.Runtime.GameSystem("campfires")]
sealed class CampfireSystem : Zenith.Gameplay.Runtime.IGameSystem
{
    private readonly World.World _world;
    private readonly PlayerManager _players;
    private readonly FurnaceRecipes _recipes;
    private readonly List<(int X, int Y, int Z, CampfireEntity Campfire)> _scratch = new();

    public CampfireSystem(World.World world, PlayerManager players, FurnaceRecipes recipes)
    {
        _world = world;
        _players = players;
        _recipes = recipes;
    }

    public void Tick(Zenith.Gameplay.Runtime.GameClock clock, IReadOnlyList<Player.Player> online)
    {
        _scratch.Clear();
        _world.ForEachLoadedColumn(column =>
        {
            if (column.EntityCount == 0) return;
            var baseX = column.Coord.X << 4;
            var baseZ = column.Coord.Z << 4;
            column.ForEachEntity((lx, y, lz, entity) =>
            {
                if (entity is CampfireEntity campfire) _scratch.Add((baseX | lx, y, baseZ | lz, campfire));
            });
        });

        foreach (var (x, y, z, campfire) in _scratch)
            if (_world.TryGetBlock(x, y, z, out var block) && CampfireType.TryOf(block, out var type) && CampfireType.IsLit(block))
                Cook(x, y, z, type, campfire, online);
    }

    private void Cook(int x, int y, int z, CampfireType type, CampfireEntity campfire, IReadOnlyList<Player.Player> online)
    {
        var changed = false;
        var cooking = false;
        for (var i = 0; i < CampfireEntity.SlotCount; i++)
        {
            var food = campfire.Slots[i];
            if (food.IsEmpty) continue;
            cooking = true;
            if (campfire.CookTicks[i] > 0)
            {
                campfire.CookTicks[i]--;
                continue;
            }

            // Done: the cooked item drops beside the campfire. Food that no longer cooks here (a changed table) drops as it is.
            var drop = _recipes.TryMatch(food.Id, type.Station, out var cooked, out var count) ? (cooked, count) : (food.Id, food.Count);
            if (!FloorDropFanout.TryDeposit(_world, _players, online, x, y, z, drop.Item1, drop.Item2)) continue; // no room yet: next tick
            campfire.Slots[i] = InventorySlot.Empty;
            campfire.CookTicks[i] = 0;
            changed = true;
        }

        if (cooking) _world.MarkBlockEntityDirty(x, z);
        if (changed) CampfireActorFanout.Publish(online, _world, x, y, z);
    }
}
