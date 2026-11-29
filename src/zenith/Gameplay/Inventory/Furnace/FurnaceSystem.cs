using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Ticks every loaded furnace, blast furnace and smoker (ADR §188), the way PocketMine's furnace tile does: fuel is taken when there is
/// something to smelt, the item cooks for its kind's cook time while the fuel burns, a finished item moves to the output, and the block
/// shows its lit form while fuel burns. Viewers get the progress and the slots as they change.
/// </summary>
[GameSystem("furnaces")]
sealed class FurnaceSystem : IGameSystem
{
    private readonly World.World _world;
    private readonly FurnaceRecipes _recipes;
    private readonly FurnaceFuels _fuels;
    private readonly Zenith.Gameplay.Policy.EnvironmentChangePolicies _environment;
    private readonly List<(int X, int Y, int Z, FurnaceEntity Furnace)> _scratch = new();
    private ulong _tick;

    public FurnaceSystem(World.World world, FurnaceRecipes recipes, FurnaceFuels fuels, Zenith.Gameplay.Policy.EnvironmentChangePolicies environment)
    {
        _world = world;
        _recipes = recipes;
        _fuels = fuels;
        _environment = environment;
    }

    public void Tick(GameClock clock, IReadOnlyList<Player.Player> online)
    {
        _tick = clock.CurrentTick;
        _scratch.Clear();
        _world.ForEachLoadedColumn(column =>
        {
            if (column.EntityCount == 0) return;
            var baseX = column.Coord.X << 4;
            var baseZ = column.Coord.Z << 4;
            column.ForEachEntity((lx, y, lz, entity) =>
            {
                if (entity is FurnaceEntity furnace) _scratch.Add((baseX | lx, y, baseZ | lz, furnace));
            });
        });

        foreach (var (x, y, z, furnace) in _scratch)
            if (_world.TryGetBlock(x, y, z, out var block) && FurnaceType.TryOf(block, out var type, out var lit))
                TickFurnace(x, y, z, block, type, lit, furnace, online);
    }

    private void TickFurnace(int x, int y, int z, int block, FurnaceType type, bool lit, FurnaceEntity furnace, IReadOnlyList<Player.Player> online)
    {
        var (cook, burn, duration) = (furnace.CookTime, furnace.BurnTime, furnace.BurnDuration);
        var slotsChanged = false;

        var ingredient = furnace.Slots[FurnaceEntity.IngredientSlot];
        var output = furnace.Slots[FurnaceEntity.OutputSlot];
        var canSmelt = _recipes.TryMatch(ingredient.Id, type.Station, out var product, out var productCount) &&
                       (output.IsEmpty || (output.Id == product && output.Count + productCount <= ItemStackLimits.For(product)));

        if (furnace.BurnTime <= 0 && canSmelt && TryTakeFuel(furnace)) slotsChanged = true;

        if (furnace.BurnTime > 0)
        {
            furnace.BurnTime--;
            if (canSmelt)
            {
                furnace.CookTime++;
                if (furnace.CookTime >= type.CookTicks)
                {
                    furnace.Slots[FurnaceEntity.OutputSlot] = new InventorySlot(product, (output.IsEmpty ? 0 : output.Count) + productCount);
                    furnace.Slots[FurnaceEntity.IngredientSlot] = ingredient.Count > 1 ? ingredient with { Count = ingredient.Count - 1 } : InventorySlot.Empty;
                    furnace.CookTime -= type.CookTicks;
                    furnace.StoredExperience += _recipes.ExperienceOf(product) * productCount;
                    slotsChanged = true;
                }
            }
            else furnace.CookTime = 0;
            if (furnace.BurnTime <= 0 && !canSmelt) furnace.BurnDuration = 0;
        }
        else
        {
            furnace.CookTime = 0;
            furnace.BurnDuration = 0;
        }

        var dataChanged = cook != furnace.CookTime || burn != furnace.BurnTime || duration != furnace.BurnDuration;
        if (dataChanged || slotsChanged) _world.MarkBlockEntityDirty(x, z);
        UpdateLit(x, y, z, block, type, lit, furnace.BurnTime > 0, online);
        if (dataChanged || slotsChanged) SendToViewers(x, y, z, furnace, slotsChanged, online);
    }

    private bool TryTakeFuel(FurnaceEntity furnace)
    {
        var fuel = furnace.Slots[FurnaceEntity.FuelSlot];
        var ticks = fuel.IsEmpty ? (short)0 : _fuels.TicksOf(fuel.Id);
        if (ticks <= 0) return false;
        var remainder = _fuels.RemainderOf(fuel.Id);
        furnace.Slots[FurnaceEntity.FuelSlot] = fuel.Count > 1 ? fuel with { Count = fuel.Count - 1 }
            : remainder.IsEmpty ? InventorySlot.Empty : new InventorySlot(remainder, 1);
        furnace.BurnTime = ticks;
        furnace.BurnDuration = ticks;
        return true;
    }

    /// <summary>The block shows its lit form while fuel burns; the facing is kept.</summary>
    private void UpdateLit(int x, int y, int z, int block, FurnaceType type, bool lit, bool burning, IReadOnlyList<Player.Player> online)
    {
        if (lit == burning || !Blocks.TryGetDefaultRuntimeId(burning ? type.LitBlock : type.Block, out var next)) return;
        var states = Blocks.Catalog.States;
        if (states.TryGet(block, StateKeys.CardinalDirection, out var facing)) states.TrySet(ref next, StateKeys.CardinalDirection, facing);
        // No player is behind it: the environment policies judge it (a protected area may keep a furnace looking unlit; it still smelts).
        if (!_environment.Allows(Zenith.Gameplay.Policy.EnvironmentCause.Smelting, _tick, x, y, z, block, next)) return;
        if (!_world.TrySetBlock(x, y, z, next, SetBlockFlags.None)) return;
        var cx = PlayerChunkTracker.BlockToChunk(x);
        var cz = PlayerChunkTracker.BlockToChunk(z);
        foreach (var peer in online)
            if (peer.IsInGame || peer.Chunks.Knows(cx, cz)) // the rule BlockEditSystem fans block updates by
                peer.Client.World.SendUpdateBlock(x, y, z, next);
    }

    private static void SendToViewers(int x, int y, int z, FurnaceEntity furnace, bool slots, IReadOnlyList<Player.Player> online)
    {
        foreach (var viewer in online)
        {
            if (!viewer.IsInGame || viewer.Windows.OpenContainer is not { Container: FurnaceContainer open } window || open.Cell != (x, y, z))
                continue;
            if (slots) viewer.Client.Inventory.SendContainerContent(window.WindowId, furnace.CaptureSnapshot());
            FurnaceContainer.SendData(viewer.Client.Inventory, window.WindowId, furnace);
        }
    }
}
