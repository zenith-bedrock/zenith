using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Synchronises the visual bottle-slot block states (<c>brewing_stand_slot_a/b/c_bit</c>) of a placed
/// <c>minecraft:brewing_stand</c> with its authoritative <see cref="BrewingStandEntity"/> slots <c>1..3</c>.
/// </summary>
static class BrewingStandBottleSync
{
    public static void Sync(
        World.World world,
        int x,
        int y,
        int z,
        BrewingStandEntity stand,
        IReadOnlyList<Player.Player> online)
    {
        if (!world.TryGetBlock(x, y, z, out var current) || !Blocks.IsBrewingStand(current))
            return;

        var next = Blocks.BrewingStandWithBottles(
            !stand.Slots[1].IsEmpty,
            !stand.Slots[2].IsEmpty,
            !stand.Slots[3].IsEmpty);
        if (next == current)
            return;

        if (!world.TrySetBlock(x, y, z, next, SetBlockFlags.None))
            return;

        var cx = PlayerChunkTracker.BlockToChunk(x);
        var cz = PlayerChunkTracker.BlockToChunk(z);
        for (var i = 0; i < online.Count; i++)
        {
            var peer = online[i];
            if (peer.IsInGame || peer.Chunks.Knows(cx, cz))
                peer.Client.World.SendUpdateBlock(x, y, z, next);
        }
    }
}

/// <summary>
/// Tick-authoritative brewing stand processor (plan 005 phase H): ticks loaded <see cref="BrewingStandEntity"/> instances,
/// consumes blaze-powder fuel (<c>20</c> brews per powder), counts down <c>400</c> ticks (<c>20</c> s), transforms matching
/// bottles via <see cref="BrewingRecipeRegistry"/>, marks modified columns dirty for persistence, and streams
/// <c>ContainerSetData</c> / <c>InventoryContent</c> updates to open viewers.
/// </summary>
[GameSystem("brewing")]
sealed class BrewingStandSystem : IGameSystem
{
    private readonly World.World _world;
    private readonly BrewingRecipeRegistry _recipes;
    private readonly List<(int X, int Y, int Z, BrewingStandEntity Stand)> _activeScratch = new();

    public BrewingStandSystem(World.World world, BrewingRecipeRegistry recipes)
    {
        _world = world;
        _recipes = recipes;
    }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        _activeScratch.Clear();
        _world.ForEachLoadedColumn(column =>
        {
            if (column.EntityCount == 0) return;
            var baseX = column.Coord.X << 4;
            var baseZ = column.Coord.Z << 4;
            column.ForEachEntity((lx, y, lz, entity) =>
            {
                if (entity is BrewingStandEntity stand)
                    _activeScratch.Add((baseX | lx, y, baseZ | lz, stand));
            });
        });

        for (var i = 0; i < _activeScratch.Count; i++)
        {
            var (x, y, z, stand) = _activeScratch[i];
            TickStand(x, y, z, stand, online);
        }
    }

    private void TickStand(int x, int y, int z, BrewingStandEntity stand, IReadOnlyList<Player.Player> online)
    {
        var canBrew = CanBrew(stand);

        if (stand.FuelAmount == 0 && _recipes.IsFuel(stand.Slots[BrewingStandEntity.FuelSlot].Id) &&
            !stand.Slots[BrewingStandEntity.FuelSlot].IsEmpty)
        {
            var fuelSlot = stand.Slots[BrewingStandEntity.FuelSlot];
            var left = fuelSlot.Count - 1;
            stand.Slots[BrewingStandEntity.FuelSlot] = left <= 0 ? InventorySlot.Empty : fuelSlot with { Count = left };
            stand.FuelAmount = BrewingStandEntity.MaxFuel;
            stand.FuelTotal = BrewingStandEntity.MaxFuel;
            _world.MarkBlockEntityDirty(x, z);
            BroadcastViewers(stand, online, sendContent: true, sendData: true);
        }

        if (!canBrew || stand.FuelAmount <= 0)
        {
            if (stand.BrewTime != 0)
            {
                stand.BrewTime = 0;
                _world.MarkBlockEntityDirty(x, z);
                BroadcastViewers(stand, online, sendContent: false, sendData: true);
            }
            return;
        }

        if (stand.BrewTime <= 0)
        {
            stand.BrewTime = BrewingStandEntity.MaxBrewTime;
            _world.MarkBlockEntityDirty(x, z);
            BroadcastViewers(stand, online, sendContent: false, sendData: true);
            return;
        }

        stand.BrewTime--;
        if (stand.BrewTime > 0)
        {
            // Marking is a flag, not a write: the residency sweep (every 1200 ticks) and eviction encode the column at most once,
            // and the flag is what lets an evicted column keep its brew progress instead of restarting from the last transition.
            _world.MarkBlockEntityDirty(x, z);
            BroadcastViewers(stand, online, sendContent: false, sendData: true);
            return;
        }

        // Brew completed! Transform every matching bottle in slots 1..3, consume 1 reagent and 1 fuel charge.
        var reagent = stand.Slots[BrewingStandEntity.ReagentSlot];
        for (var slot = BrewingStandEntity.FirstBottleSlot; slot <= BrewingStandEntity.LastBottleSlot; slot++)
        {
            if (_recipes.TryBrew(stand.Slots[slot], reagent, out var brewed))
                stand.Slots[slot] = brewed;
        }

        var reagentLeft = reagent.Count - 1;
        stand.Slots[BrewingStandEntity.ReagentSlot] = reagentLeft <= 0 ? InventorySlot.Empty : reagent with { Count = reagentLeft };
        stand.FuelAmount = (short)Math.Max(0, stand.FuelAmount - 1);
        _world.MarkBlockEntityDirty(x, z);
        BroadcastViewers(stand, online, sendContent: true, sendData: true);
    }

    private bool CanBrew(BrewingStandEntity stand)
    {
        var reagent = stand.Slots[BrewingStandEntity.ReagentSlot];
        if (reagent.IsEmpty)
            return false;

        for (var slot = BrewingStandEntity.FirstBottleSlot; slot <= BrewingStandEntity.LastBottleSlot; slot++)
        {
            if (_recipes.TryBrew(stand.Slots[slot], reagent, out _))
                return true;
        }

        return false;
    }

    private static void BroadcastViewers(
        BrewingStandEntity stand,
        IReadOnlyList<Player.Player> online,
        bool sendContent,
        bool sendData)
    {
        if (stand.Openers.Count == 0)
            return;

        for (var i = 0; i < online.Count; i++)
        {
            var viewer = online[i];
            if (!viewer.IsInGame || !stand.Openers.Contains(viewer.RuntimeId) || viewer.Windows.OpenContainer is not { } window)
                continue;
            // Each viewer in the window id its own open got (ADR §188).
            if (sendContent)
                viewer.Client.Inventory.SendContainerContent(window.WindowId, stand.CaptureSnapshot());
            if (sendData)
                BrewingStandContainer.SendData(viewer.Client.Inventory, window.WindowId, stand);
        }
    }
}
