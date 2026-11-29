using Zenith.Gameplay.Policy;
using Zenith.Gameplay.Ports;
using System.Collections.Generic;
using Zenith.Gameplay.Runtime;
using Zenith.Player;
using Zenith.World;
using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// The slot primitives every inventory action is built from: read, write, transfer, swap, drop and destroy a slot addressed by an
/// <see cref="InventorySlotReference"/>, and decide who may reach which slot. It owns no policy about requests; that is
/// <see cref="StackRequestApplier"/>.
/// </summary>
sealed class InventorySlots
{
    private readonly World.World _world;

    private readonly ContainerAccessGuard _access;

    public InventorySlots(World.World world, ContainerAccessGuard access)
    {
        _world = world;
        _access = access;
    }

    public InventorySlot GetSlot(global::Zenith.Player.Player player, in InventorySlotReference reference) =>
        InventorySlotResolver.GetSlot(player, _world, reference);

    public bool TrySetSlot(global::Zenith.Player.Player player, in InventorySlotReference reference, InventorySlot value) =>
        InventorySlotResolver.TrySetSlot(player, _world, reference, value);

    public bool TryTransfer(global::Zenith.Player.Player player, in InventorySlotReference from, in InventorySlotReference to, int count)
    {
        if (from == to) return false;
        if (!IsValidReference(player, from) || !IsValidReference(player, to)) return false;
        if (count <= 0 || !PlayerInventory.IsValidStackCount(count)) return false;

        var src = GetSlot(player, from);
        if (src.IsEmpty || count > src.Count) return false;
        if (!CanPlace(player, to, src with { Count = count })) return false;

        var dst = GetSlot(player, to);
        if (!dst.IsEmpty && dst.Id != src.Id) return false;

        var limit = Capacity(player, to, src.Id);
        var space = limit - (dst.IsEmpty ? 0 : dst.Count);
        if (count > space) return false;

        var newDstCount = (dst.IsEmpty ? 0 : dst.Count) + count;
        var newSrcCount = src.Count - count;

        if (!TrySetSlot(player, to, new InventorySlot(src.Id, newDstCount))) return false;
        if (!TrySetSlot(player, from, newSrcCount == 0 ? InventorySlot.Empty : src with { Count = newSrcCount }))
            return false;
        return true;
    }

    public bool TryRemoveForDrop(
        global::Zenith.Player.Player player,
        in InventorySlotReference from,
        int count,
        List<FloorDropFanout.DepositRequest> pendingDrops)
    {
        if (!IsValidReference(player, from)) return false;
        if (count <= 0 || !PlayerInventory.IsValidStackCount(count)) return false;

        var src = GetSlot(player, from);
        if (src.IsEmpty || count > src.Count) return false;

        var left = src.Count - count;
        if (!TrySetSlot(player, from, left == 0 ? InventorySlot.Empty : src with { Count = left }))
            return false;

        pendingDrops.Add(new FloorDropFanout.DepositRequest(src.Id, count));
        return true;
    }

    public bool TryDestroy(
        global::Zenith.Player.Player player,
        in InventorySlotReference from,
        int count)
    {
        if (!IsValidReference(player, from)) return false;
        if (count <= 0 || !PlayerInventory.IsValidStackCount(count)) return false;

        var src = GetSlot(player, from);
        if (src.IsEmpty || count > src.Count) return false;

        var left = src.Count - count;
        return TrySetSlot(player, from, left == 0 ? InventorySlot.Empty : src with { Count = left });
    }

    public bool TrySwap(global::Zenith.Player.Player player, in InventorySlotReference a, in InventorySlotReference b)
    {
        if (a == b) return false;
        if (!IsValidReference(player, a) || !IsValidReference(player, b)) return false;

        var sa = GetSlot(player, a);
        var sb = GetSlot(player, b);
        if (!CanPlace(player, a, sb) || !CanPlace(player, b, sa)) return false;
        if ((!sb.IsEmpty && sb.Count > Capacity(player, a, sb.Id)) || (!sa.IsEmpty && sa.Count > Capacity(player, b, sa.Id))) return false;
        if (!TrySetSlot(player, a, sb)) return false;
        if (!TrySetSlot(player, b, sa)) return false;
        return true;
    }

    /// <summary>
    /// Whether a player may put <paramref name="value"/> into the slot (an empty value always may): an armor piece only into the armor
    /// slot of its kind (Phase XI.2), nothing into a result (ADR §188), and into a block container only what that slot accepts.
    /// </summary>
    private static bool CanPlace(global::Zenith.Player.Player player, in InventorySlotReference reference, InventorySlot value)
    {
        if (value.IsEmpty) return true;
        return reference.Area switch
        {
            InventorySlotArea.Armor => ArmorItems.TryGet(player.ItemPalette, value.Id, out var slot, out _) && slot == reference.Index,
            InventorySlotArea.CraftResult => false,
            InventorySlotArea.OpenContainer => player.Windows.OpenBlockContainer is { } open &&
                !open.IsTakeOnly(reference.Index) && open.Accepts(reference.Index, value, player.ItemPalette),
            _ => true
        };
    }

    private static int Capacity(global::Zenith.Player.Player player, in InventorySlotReference reference, StackId id) =>
        reference.Area == InventorySlotArea.OpenContainer && player.Windows.OpenBlockContainer is { } open
            ? open.Capacity(reference.Index, id)
            : ItemStackLimits.For(id);

    public bool IsValidReference(global::Zenith.Player.Player player, in InventorySlotReference reference)
    {
        return reference.Area switch
        {
            // The block must still be there and within reach, and the player still allowed in (ADR §188).
            InventorySlotArea.OpenContainer => player.Windows.OpenBlockContainer is { } open &&
                (uint)reference.Index < (uint)open.SlotCount && open.IsStillThere(_world) && open.InReach(player) &&
                open.CheckAccess(_access, player, ContainerAccessKind.Transfer).IsAllowed,
            InventorySlotArea.CraftGrid => reference.Index >= 0 && reference.Index < PlayerCraftUi.GridSize,
            InventorySlotArea.TableCraftGrid => player.Windows.IsAtCraftingTable &&
                reference.Index >= 0 && reference.Index < PlayerTableCraftUi.GridSize,
            InventorySlotArea.CraftResult => reference.Index == 0,
            InventorySlotArea.Cursor => reference.Index == 0,
            InventorySlotArea.PlayerInventory => PlayerInventory.IsValidInventorySlot(reference.Index),
            InventorySlotArea.Armor => PlayerInventory.IsValidArmorSlot(reference.Index),
            InventorySlotArea.Offhand => reference.Index == 0,
            _ => false
        };
    }

}
