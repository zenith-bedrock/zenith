namespace Zenith.Player;

/// <summary>
/// What the client says a stack is, as the wire's item descriptor numbers (network id, count, meta, block runtime id, stack network
/// id). A claim is never trusted: the game loop compares it with the authoritative slot through the inventory port (ADR §183).
/// </summary>
readonly record struct StackClaim(int NetworkId, int Count, int Meta, int BlockRuntimeId, int StackNetworkId)
{
    public bool IsEmpty => NetworkId == 0 || Count == 0;

    /// <summary>The wire's empty descriptor: every number zero.</summary>
    public bool IsWireEmpty => NetworkId == 0 && Count == 0 && Meta == 0 && BlockRuntimeId == 0;
}

/// <summary>The Bedrock use-item kinds Zenith acts on, decoded from the wire action type.</summary>
enum UseItemAction : byte
{
    ClickBlock,
    ClickAir,
    DestroyBlock,
    /// <summary>The attack-style item use that launches the first projectile slice.</summary>
    AsAttack
}

/// <summary>A raw use-item request: where the client clicked and with what. Interpreted on the game loop, never by the handler.</summary>
readonly record struct UseItemRequest(UseItemAction Action, int X, int Y, int Z, byte Face, int ClickedBlockRuntimeId, float ClickY);

enum HeldActionKind : byte
{
    /// <summary>MobEquipment: select the claimed hotbar slot.</summary>
    Select,
    /// <summary>ItemUseOnActor attack.</summary>
    Attack,
    /// <summary>ItemUseOnActor interact.</summary>
    Interact,
    /// <summary>ItemRelease: cancels food use.</summary>
    Release,
    /// <summary>UseItem (from AuthInput or an inventory transaction).</summary>
    Use
}

/// <summary>
/// An action the client took with the item in a hotbar slot, carrying its claim about that slot. The game loop checks the claim,
/// selects the slot and only then turns the action into the intent its system consumes (ADR §183).
/// </summary>
readonly record struct HeldAction(HeldActionKind Kind, int HotbarSlot, StackClaim Claim, long TargetActorRuntimeId = 0, UseItemRequest Use = default)
{
    public static HeldAction Select(int slot, in StackClaim claim) => new(HeldActionKind.Select, slot, claim);
    public static HeldAction Attack(int slot, in StackClaim claim, long target) => new(HeldActionKind.Attack, slot, claim, target);
    public static HeldAction Interact(int slot, in StackClaim claim, long target) => new(HeldActionKind.Interact, slot, claim, target);
    public static HeldAction Release(int slot, in StackClaim claim) => new(HeldActionKind.Release, slot, claim);
    public static HeldAction UseItem(int slot, in StackClaim claim, in UseItemRequest use) => new(HeldActionKind.Use, slot, claim, Use: use);
}

/// <summary>
/// The legacy drop-outside-the-menu transaction, as the client described it: the slot, what it said was there, what it said is left,
/// and the stack it said went to the world. Checked and baked into a <c>Drop</c> action on the loop (ADR §183).
/// </summary>
readonly record struct LegacyDropClaim(int Slot, StackClaim Old, StackClaim Remainder, StackClaim Dropped);
