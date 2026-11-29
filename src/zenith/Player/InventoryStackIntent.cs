namespace Zenith.Player;

enum InventoryStackActionKind : byte
{
    Transfer = 0,
    Swap = 1,
    Drop = 2,
    CraftRecipe = 3,
    Create = 4,
    NoOp = 5,
    CraftCreative = 6,
    Destroy = 7,
    Mine = 8,
    CraftAuto = 9
}

/// <summary>Wire container + slot from client ISR — echoed in ItemStackResponse.</summary>
/// <param name="StackNetworkId">
/// Client-advertised stack net id (0 / negative = soft-skip match; positive must match
/// last InventoryProtocol advertisement — ADR §54).
/// </param>
readonly record struct WireSlot(byte ContainerId, byte Slot, int StackNetworkId = 0);

/// <summary>Resolved domain location plus ISR coordinates used only for the OK echo.</summary>
readonly record struct WireTouch(InventorySlotReference Reference, byte ContainerId, byte Slot);

/// <summary>Ação bakeada (referências de slot de domínio, nunca container IDs Bedrock).</summary>
readonly struct InventoryStackAction
{
    public InventoryStackActionKind Kind { get; init; }
    public InventorySlotReference From { get; init; }
    public InventorySlotReference To { get; init; }
    public int Count { get; init; }
    public WireSlot FromWire { get; init; }
    public WireSlot ToWire { get; init; }
    public uint RecipeNetId { get; init; }
    public byte CraftTimes { get; init; }
    public uint CreativeNetId { get; init; }
    public byte ResultIndex { get; init; }
    public InventorySlot? ExpectedSourceStack { get; init; }

    public static InventoryStackAction Transfer(InventorySlotReference from, InventorySlotReference to, int count, WireSlot fromWire, WireSlot toWire) => new()
    {
        Kind = InventoryStackActionKind.Transfer,
        From = from,
        To = to,
        Count = count,
        FromWire = fromWire,
        ToWire = toWire
    };

    /// <summary>Test helper — wire coords filled from a domain reference at apply time if zero.</summary>
    public static InventoryStackAction Transfer(InventorySlotReference from, InventorySlotReference to, int count) =>
        Transfer(from, to, count, default, default);

    public static InventoryStackAction Swap(InventorySlotReference a, InventorySlotReference b, WireSlot wireA, WireSlot wireB) => new()
    {
        Kind = InventoryStackActionKind.Swap,
        From = a,
        To = b,
        FromWire = wireA,
        ToWire = wireB
    };

    public static InventoryStackAction Swap(InventorySlotReference a, InventorySlotReference b) =>
        Swap(a, b, default, default);

    public static InventoryStackAction Drop(InventorySlotReference from, int count, WireSlot fromWire) => new()
    {
        Kind = InventoryStackActionKind.Drop,
        From = from,
        Count = count,
        FromWire = fromWire
    };

    /// <summary>Test helper — wire coordinates are derived from the domain reference at apply time.</summary>
    public static InventoryStackAction Drop(InventorySlotReference from, int count) =>
        Drop(from, count, default);

    /// <summary>Creative-only delete from a source slot; never becomes a world drop.</summary>
    public static InventoryStackAction Destroy(InventorySlotReference from, int count, WireSlot fromWire) => new()
    {
        Kind = InventoryStackActionKind.Destroy,
        From = from,
        Count = count,
        FromWire = fromWire
    };

    /// <summary>Durability reconciliation after a mined block; no item mutation without a durability model.</summary>
    public static InventoryStackAction Mine(InventorySlotReference from, WireSlot fromWire) => new()
    {
        Kind = InventoryStackActionKind.Mine,
        From = from,
        FromWire = fromWire
    };

    public static InventoryStackAction Craft(uint recipeNetId, byte craftTimes = 1) => new()
    {
        Kind = InventoryStackActionKind.CraftRecipe,
        RecipeNetId = recipeNetId,
        CraftTimes = craftTimes == 0 ? (byte)1 : craftTimes
    };

    /// <summary>
    /// Recipe-book craft: ingredients come from the open grid and then the inventory (hotbar first), chosen by the
    /// server — the client's own ingredient list and Consume actions are not trusted.
    /// </summary>
    public static InventoryStackAction CraftAuto(uint recipeNetId, byte craftTimes = 1) => new()
    {
        Kind = InventoryStackActionKind.CraftAuto,
        RecipeNetId = recipeNetId,
        CraftTimes = craftTimes == 0 ? (byte)1 : craftTimes
    };

    /// <summary>Palette pick — NumberOfCrafts on wire is protocol boilerplate (ignored).</summary>
    public static InventoryStackAction CraftCreative(uint creativeNetId) => new()
    {
        Kind = InventoryStackActionKind.CraftCreative,
        CreativeNetId = creativeNetId
    };

    public static InventoryStackAction CreateOutput(byte resultIndex = 0) => new()
    {
        Kind = InventoryStackActionKind.Create,
        ResultIndex = resultIndex
    };

    public static InventoryStackAction ConsumeNoOp() => new()
    {
        Kind = InventoryStackActionKind.NoOp
    };
}

/// <summary>Intenção ISR pendente — escrita no handler; mutação no InventorySystem.</summary>
readonly struct InventoryStackIntent
{
    public int RequestId { get; init; }
    public bool UncorrelatedLegacyDrop { get; init; }
    public InventoryStackAction[] Actions { get; init; }
    /// <summary>
    /// Authoritative open-container session captured while decoding a wire request that touches
    /// <see cref="InventorySlotArea.OpenContainer"/>. Zero means the intent does not depend on
    /// an open container (or is a direct characterization-test intent).
    /// </summary>
    public uint ExpectedOpenContainerGeneration { get; init; }
    /// <summary>
    /// True when this request needs an active UI/container even if it arrived just after an
    /// <see cref="InventoryWindowIntent"/> that has not reached the GameLoop yet. The optional
    /// target is revalidated by <c>InventorySystem</c> before any slot is resolved.
    /// </summary>
    public bool RequiresOpenContainer { get; init; }
    public OpenContainerSession.TargetKind? RequiredOpenContainerTarget { get; init; }
    /// <summary>
    /// Set when the handler refused the request: the loop answers it with an error (unless uncorrelated) and a resync, in request
    /// order, and applies nothing (ADR §183).
    /// </summary>
    public string? Refusal { get; init; }
    /// <summary>The legacy drop as the client described it; checked and baked into a <c>Drop</c> action on the loop.</summary>
    public LegacyDropClaim? LegacyDrop { get; init; }

    /// <summary>A refused request. <paramref name="respond"/> is false when the client sent no correlatable id (only a resync goes out).</summary>
    public static InventoryStackIntent Refused(int requestId, string reason, bool respond = true) => new()
    {
        RequestId = requestId,
        Actions = [],
        Refusal = reason,
        UncorrelatedLegacyDrop = !respond
    };

    /// <summary>The legacy drop-outside-the-menu transaction, checked on the loop.</summary>
    public static InventoryStackIntent LegacyDropRequest(int legacyRequestId, in LegacyDropClaim claim) => new()
    {
        RequestId = legacyRequestId,
        Actions = [],
        LegacyDrop = claim,
        UncorrelatedLegacyDrop = legacyRequestId == 0
    };

    public static InventoryStackIntent Create(
        int requestId,
        InventoryStackAction[] actions,
        uint expectedOpenContainerGeneration = 0,
        bool requiresOpenContainer = false,
        OpenContainerSession.TargetKind? requiredOpenContainerTarget = null) => new()
    {
        RequestId = requestId,
        Actions = actions,
        ExpectedOpenContainerGeneration = expectedOpenContainerGeneration,
        RequiresOpenContainer = requiresOpenContainer,
        RequiredOpenContainerTarget = requiredOpenContainerTarget
    };
}
