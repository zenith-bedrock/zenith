using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Wire map inventário: container IDs Bedrock → domain slot references.
/// Sem lógica de gameplay — só o vocabulário compartilhado entre o inventário e os ids de janela do cliente (SSOT; ADR §54 Phase 5).
/// Lives with the inventory domain (not in Protocol) because the inventory system names wire containers when it records which slots a request touched.
/// </summary>
static class InventoryContainerMap
{
    public const byte CombinedHotbarAndInventory = 12;
    /// <summary>Bedrock crafting input (2×2 / 3×3 UI).</summary>
    public const byte CraftingInput = 13;
    /// <summary>Bedrock crafting output preview.</summary>
    public const byte CraftingOutputPreview = 14;
    public const byte Hotbar = 28;
    public const byte Inventory = 29;
    public const byte Cursor = 59;
    /// <summary>Bedrock created-output (craft result pickup).</summary>
    public const byte CreatedOutput = 60;
    public const byte Chest = 7;
    public const byte BrewingStandInput = 9;
    public const byte BrewingStandResult = 10;
    public const byte BrewingStandFuel = 11;
    /// <summary>Bedrock FullContainerName container id for the 4 armor slots (Phase XI.2).</summary>
    public const byte Armor = 6;
    /// <summary>Bedrock FullContainerName container id of the offhand; its only slot is <see cref="OffhandWireSlot"/> (1, not 0).</summary>
    public const byte Offhand = 34;
    public const byte OffhandWireSlot = 1;

    /// <summary>Wire window ids — Gameplay must not reference <c>InventoryContentPacket</c> (ADR §56 hygiene).</summary>
    public const int WindowInventory = 0;
    public const int WindowChest = 2;
    /// <summary>ADR §139 — distinct window id from <see cref="WindowChest"/>, arbitrary but stable within one session.</summary>
    public const int WindowCraftingTable = 3;
    public const int WindowBrewingStand = 4;
    public const int WindowUI = 124;
    /// <summary>Legacy fixed window id for the armor InventoryContentPacket (Phase XI.2).</summary>
    public const int WindowArmor = 120;
    /// <summary>Legacy fixed window id for the offhand InventoryContentPacket (slot 0 of that window).</summary>
    public const int WindowOffhand = 119;
    public const byte WindowTypeChest = 0;
    /// <summary>gophertunnel <c>ContainerTypeWorkbench</c> = 1 (ADR §139).</summary>
    public const byte WindowTypeWorkbench = 1;
    public const byte WindowTypeBrewingStand = 4;
    public const byte WindowTypeInventory = 0xff;

    public const int CraftingGridWireOffset = 28;
    /// <summary>
    /// ADR §139 — the crafting table's 3×3 grid, verified against Dragonfly's
    /// <c>craftingGridLargeOffset</c>/pmmp's <c>UIInventorySlotOffset::CRAFTING3X3_INPUT</c> (both
    /// reverse-engineered from the client's own <c>PlayerUISlot</c> enum): wire slots 32-40, a
    /// separate range from the 2×2 grid's 28-31, not a continuation of it.
    /// </summary>
    public const int CraftingTableGridWireOffset = 32;
    public const byte CraftingResultWireSlot = 50;
    public const int UiInventorySlotCount = 54;

    /// <summary>Mojang PlayerUISlot::CURSOR — window 124 slot 0 (ISR container 59).</summary>
    public const int UiCursorSlot = 0;

    public static byte CraftGridWireSlot(int gridIndex) =>
        (byte)(CraftingGridWireOffset + gridIndex);

    public static byte TableCraftGridWireSlot(int gridIndex) =>
        (byte)(CraftingTableGridWireOffset + gridIndex);

    public static bool TryMap(byte containerId, byte slot, out InventorySlotReference reference)
    {
        switch (containerId)
        {
            case Hotbar:
                if (slot >= PlayerInventory.HotbarSize)
                {
                    reference = default;
                    return false;
                }

                reference = InventorySlotReference.Player(slot);
                return true;

            case CombinedHotbarAndInventory:
            case Inventory:
                // Containers 12 and 29: slot is absolute bag index 0–35 (not “first inventory = 0”).
                if (slot >= PlayerInventory.FullInventorySize)
                {
                    reference = default;
                    return false;
                }

                reference = InventorySlotReference.Player(slot);
                return true;

            case Cursor:
                reference = InventorySlotReference.Cursor;
                return true;

            case Chest:
                if (slot >= ChestStore.DoubleSize)
                {
                    reference = default;
                    return false;
                }

                reference = InventorySlotReference.OpenContainer(slot);
                return true;

            case BrewingStandInput:
                if (slot != BrewingStandEntity.ReagentSlot)
                {
                    reference = default;
                    return false;
                }

                reference = InventorySlotReference.BrewingStand(BrewingStandEntity.ReagentSlot);
                return true;

            case BrewingStandResult:
                if (slot is < BrewingStandEntity.FirstBottleSlot or > BrewingStandEntity.LastBottleSlot)
                {
                    reference = default;
                    return false;
                }

                reference = InventorySlotReference.BrewingStand(slot);
                return true;

            case BrewingStandFuel:
                if (slot != BrewingStandEntity.FuelSlot)
                {
                    reference = default;
                    return false;
                }

                reference = InventorySlotReference.BrewingStand(BrewingStandEntity.FuelSlot);
                return true;

            case Armor:
                if (slot >= PlayerInventory.ArmorSize)
                {
                    reference = default;
                    return false;
                }

                reference = InventorySlotReference.Armor(slot);
                return true;

            case Offhand:
                if (slot != OffhandWireSlot)
                {
                    reference = default;
                    return false;
                }

                reference = InventorySlotReference.Offhand;
                return true;

            case CraftingInput:
                // Both grids share container id 13 on the wire (real Bedrock protocol) — decode
                // structurally maps either range; InventorySlotResolver gates the table range on
                // whether a crafting table is actually the open container (ADR §139).
                if (slot is >= CraftingGridWireOffset and < CraftingGridWireOffset + PlayerCraftUi.GridSize)
                {
                    reference = InventorySlotReference.CraftGrid(slot - CraftingGridWireOffset);
                    return true;
                }

                if (slot is >= CraftingTableGridWireOffset and < CraftingTableGridWireOffset + PlayerTableCraftUi.GridSize)
                {
                    reference = InventorySlotReference.TableCraftGrid(slot - CraftingTableGridWireOffset);
                    return true;
                }

                reference = default;
                return false;

            case CraftingOutputPreview:
            case CreatedOutput:
                if (slot == CraftingResultWireSlot)
                {
                    reference = InventorySlotReference.CraftResult;
                    return true;
                }

                reference = default;
                return false;

            default:
                reference = default;
                return false;
        }
    }

    public static bool TryToWire(in InventorySlotReference reference, out byte containerId, out byte wireSlot)
    {
        switch (reference.Area)
        {
            case InventorySlotArea.Cursor when reference.Index == 0:
                containerId = Cursor;
                wireSlot = 0;
                return true;
            case InventorySlotArea.OpenContainer when reference.Index is >= 0 and < ChestStore.DoubleSize:
                containerId = Chest;
                wireSlot = (byte)reference.Index;
                return true;
            case InventorySlotArea.BrewingStand when reference.Index == BrewingStandEntity.ReagentSlot:
                containerId = BrewingStandInput;
                wireSlot = BrewingStandEntity.ReagentSlot;
                return true;
            case InventorySlotArea.BrewingStand when reference.Index is >= BrewingStandEntity.FirstBottleSlot and <= BrewingStandEntity.LastBottleSlot:
                containerId = BrewingStandResult;
                wireSlot = (byte)reference.Index;
                return true;
            case InventorySlotArea.BrewingStand when reference.Index == BrewingStandEntity.FuelSlot:
                containerId = BrewingStandFuel;
                wireSlot = BrewingStandEntity.FuelSlot;
                return true;
            case InventorySlotArea.Armor when reference.Index is >= 0 and < PlayerInventory.ArmorSize:
                containerId = Armor;
                wireSlot = (byte)reference.Index;
                return true;
            case InventorySlotArea.Offhand when reference.Index == 0:
                containerId = Offhand;
                wireSlot = OffhandWireSlot;
                return true;
            case InventorySlotArea.CraftGrid when reference.Index is >= 0 and < PlayerCraftUi.GridSize:
                containerId = CraftingInput;
                wireSlot = CraftGridWireSlot(reference.Index);
                return true;
            case InventorySlotArea.TableCraftGrid when reference.Index is >= 0 and < PlayerTableCraftUi.GridSize:
                containerId = CraftingInput;
                wireSlot = TableCraftGridWireSlot(reference.Index);
                return true;
            case InventorySlotArea.CraftResult when reference.Index == 0:
                containerId = CreatedOutput;
                wireSlot = CraftingResultWireSlot;
                return true;
            case InventorySlotArea.PlayerInventory when reference.Index is >= 0 and < PlayerInventory.HotbarSize:
                containerId = Hotbar;
                wireSlot = (byte)reference.Index;
                return true;
            case InventorySlotArea.PlayerInventory when PlayerInventory.IsValidInventorySlot(reference.Index):
                // Container 29 slot = absolute bag index (0–35), not hotbar-relative 0–8.
                containerId = Inventory;
                wireSlot = (byte)reference.Index;
                return true;
            default:
                containerId = 0;
                wireSlot = 0;
                return false;
        }
    }
}
