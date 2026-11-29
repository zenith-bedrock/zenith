using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// The faces a machine (a hopper, a dropper) reaches a container through (ADR §189): which of its slots an item coming in through a face
/// may go to, and which slots a machine on a face may take from. The per-slot rules stay the window's (<see cref="IBlockContainer.Accepts"/>,
/// <see cref="IBlockContainer.Capacity"/>); a port only says where. A container without a port is closed to machines (a crafting table).
/// </summary>
interface IItemPort
{
    /// <summary>The slots, in the order tried, that an item coming in through <paramref name="from"/> may go to.</summary>
    ReadOnlySpan<int> InsertSlots(Face from, InventorySlot item);

    /// <summary>The slots, in the order tried, that a machine on <paramref name="to"/> may take from.</summary>
    ReadOnlySpan<int> ExtractSlots(Face to);
}

/// <summary>
/// Moves items between a machine and a container through its <see cref="IItemPort"/> (ADR §189), with the window's per-slot rules. A
/// change is shown to every player looking into the container and persisted, exactly as a player's would be. Nothing is paid for it: a
/// furnace's stored experience stays for the next player who takes output.
/// </summary>
static class MachineTransfer
{
    /// <summary>
    /// Puts as much of <paramref name="item"/> as fits into the container through <paramref name="from"/>, merging into matching stacks
    /// first, then into empty slots. <paramref name="accepted"/> is how many went in; false when none did.
    /// </summary>
    public static bool TryInsert(World.World world, IBlockContainer container, Face from, InventorySlot item, IReadOnlyList<Player.Player> online,
        out int accepted)
    {
        accepted = 0;
        if (item.IsEmpty || container is not IItemPort port) return false;
        var palette = ItemPalette.Current;
        var slots = port.InsertSlots(from, item);
        var left = item.Count;

        // Into stacks of the same item first, then into empty slots: the order a hopper fills in.
        for (var pass = 0; pass < 2 && left > 0; pass++)
            foreach (var index in slots)
            {
                if (left == 0) break;
                var current = container.Get(index);
                if (pass == 0 ? current.IsEmpty || current.Id != item.Id : !current.IsEmpty) continue;
                var room = container.Capacity(index, item.Id) - current.Count;
                var moved = Math.Min(room, left);
                if (moved <= 0) continue;
                var next = new InventorySlot(item.Id, current.Count + moved);
                if (!container.Accepts(index, next, palette) || !container.TrySet(index, next)) continue;
                left -= moved;
            }

        accepted = item.Count - left;
        if (accepted > 0) Published(world, container, online);
        return accepted > 0;
    }

    /// <summary>
    /// Takes up to <paramref name="max"/> items of one stack out of the container through <paramref name="to"/>, from the first slot that
    /// holds anything. False when there was nothing to take.
    /// </summary>
    public static bool TryExtract(World.World world, IBlockContainer container, Face to, int max, IReadOnlyList<Player.Player> online,
        out InventorySlot taken)
    {
        taken = InventorySlot.Empty;
        if (max <= 0 || container is not IItemPort port) return false;
        foreach (var index in port.ExtractSlots(to))
        {
            var current = container.Get(index);
            if (current.IsEmpty) continue;
            var count = Math.Min(max, current.Count);
            var rest = current.Count == count ? InventorySlot.Empty : current with { Count = current.Count - count };
            if (!container.TrySet(index, rest)) continue;
            taken = current with { Count = count };
            Published(world, container, online);
            return true;
        }
        return false;
    }

    private static void Published(World.World world, IBlockContainer container, IReadOnlyList<Player.Player> online)
    {
        foreach (var peer in online)
            if (peer.IsInGame && peer.Windows.OpenContainer is { Container: { } open } session && open.SharesStorageWith(container))
                open.SendContent(peer.Client.Inventory, session.WindowId);
        container.Changed(world, online);
    }
}

/// <summary>The vanilla faces of each container (ADR §189), shared so a slot list is built once.</summary>
static class ItemPortFaces
{
    /// <summary>Furnace, blast furnace, smoker: the top feeds the ingredient, the sides the fuel, the bottom takes the output.</summary>
    public static ReadOnlySpan<int> FurnaceInsert(Face from) => from switch
    {
        Face.Up => FurnaceIngredient,
        Face.Down => [],
        _ => FurnaceFuel
    };

    public static ReadOnlySpan<int> FurnaceExtract(Face to) => to == Face.Down ? FurnaceOutput : [];

    /// <summary>Brewing stand: the top feeds the reagent; the sides feed blaze powder to the fuel slot and bottles to the bottle slots; the bottom takes the bottles.</summary>
    public static ReadOnlySpan<int> BrewingInsert(Face from, bool isFuel) => from switch
    {
        Face.Up => BrewingReagent,
        Face.Down => [],
        _ => isFuel ? BrewingFuel : BrewingBottles
    };

    public static ReadOnlySpan<int> BrewingExtract(Face to) => to == Face.Down ? BrewingBottles : [];

    private static readonly int[] FurnaceIngredient = [FurnaceEntity.IngredientSlot];
    private static readonly int[] FurnaceFuel = [FurnaceEntity.FuelSlot];
    private static readonly int[] FurnaceOutput = [FurnaceEntity.OutputSlot];
    private static readonly int[] BrewingReagent = [BrewingStandEntity.ReagentSlot];
    private static readonly int[] BrewingFuel = [BrewingStandEntity.FuelSlot];
    private static readonly int[] BrewingBottles = [BrewingStandEntity.FirstBottleSlot, BrewingStandEntity.FirstBottleSlot + 1, BrewingStandEntity.LastBottleSlot];
}
