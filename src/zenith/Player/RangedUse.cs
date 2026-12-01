namespace Zenith.Player;

/// <summary>
/// A request about the held bow or crossbow (ADR §401): start drawing or loading the stack in <see cref="Slot"/>, or release it. The
/// game loop's held-action step submits it; the ranged-weapon step consumes it on the same tick.
/// </summary>
readonly record struct RangedUseIntent(bool Release, int Slot, InventorySlot Stack)
{
    public static RangedUseIntent Start(int slot, InventorySlot stack) => new(false, slot, stack);
    public static RangedUseIntent Stop => new(true, -1, InventorySlot.Empty);
}

/// <summary>
/// The bow being drawn or the crossbow being loaded (ADR §401): which hotbar slot, the stack it held when the use began and the
/// tick it began. Written only by <c>RangedWeaponSystem</c>; everyone else reads it.
/// </summary>
sealed class RangedDrawState
{
    public bool Active { get; private set; }
    public int Slot { get; private set; } = -1;
    public InventorySlot Stack { get; private set; }
    public ulong StartedTick { get; private set; }

    internal void Begin(int slot, InventorySlot stack, ulong tick)
    {
        Active = true;
        Slot = slot;
        Stack = stack;
        StartedTick = tick;
    }

    /// <summary>The held stack changed during the use (a crossbow took its arrow): the use goes on with the new stack.</summary>
    internal void Follow(InventorySlot stack) => Stack = stack;

    internal void End()
    {
        Active = false;
        Slot = -1;
        Stack = InventorySlot.Empty;
        StartedTick = 0;
    }
}
