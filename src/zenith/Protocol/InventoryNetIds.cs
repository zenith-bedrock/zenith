using Zenith.Gameplay.Inventory;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Protocol;

/// <summary>
/// Per-session stack network ids for ISR (wire map SSOT: <see cref="InventoryContainerMap"/>), following the stack the way vanilla does
/// (ADR §188): a slot's id is minted when it gets a new kind of stack, kept while only its count changes, and cleared when it empties;
/// each change remembers the request that made it, because a client that has not seen the answer yet names the slot by that request's
/// id. Callers use <see cref="InventoryProtocol.DescribeForWire"/> / <see cref="InventoryProtocol.MatchesAdvertisedStackNetId"/>.
/// </summary>
sealed class InventoryNetIds
{
    private readonly record struct Advertised(int NetId, StackId Id, int Count, int RequestId);

    private readonly Dictionary<InventorySlotReference, Advertised> _slots = new();
    private int _nextNetId = 1;

    public int Allocate() => _nextNetId++;

    /// <summary>Last advertised id for <paramref name="reference"/> (0 when empty or never advertised).</summary>
    public int Peek(in InventorySlotReference reference) => _slots.TryGetValue(reference, out var a) ? a.NetId : 0;

    /// <summary>The request whose answer last changed the slot (0 when no request did).</summary>
    public int LastRequestOf(in InventorySlotReference reference) => _slots.TryGetValue(reference, out var a) ? a.RequestId : 0;

    /// <summary>
    /// The id to advertise for <paramref name="slot"/> now. <paramref name="requestId"/> is the request being answered, when this is an
    /// ItemStackResponse; it is recorded only when the slot actually changed.
    /// </summary>
    public int Refresh(in InventorySlotReference reference, InventorySlot slot, int requestId = 0)
    {
        WorldThread.AssertOwnedByLoop("The per-session stack network ids");
        var known = _slots.TryGetValue(reference, out var previous);
        if (slot.IsEmpty)
        {
            if (!known || previous.NetId != 0) _slots[reference] = new Advertised(0, default, 0, requestId);
            return 0;
        }

        if (known && previous.NetId != 0 && previous.Id == slot.Id)
        {
            // Same stack, more or fewer items: the id stays (the client pipelines requests on it).
            if (previous.Count != slot.Count) _slots[reference] = previous with { Count = slot.Count, RequestId = requestId };
            return previous.NetId;
        }

        var id = Allocate();
        _slots[reference] = new Advertised(id, slot.Id, slot.Count, requestId);
        return id;
    }

    /// <summary>
    /// Drops wire identity for the per-player open-container namespace when its authoritative
    /// session changes. Player/cursor/craft references deliberately retain their own identities.
    /// </summary>
    public void ClearOpenContainer()
    {
        var stale = _slots.Keys.Where(r => r.Area == InventorySlotArea.OpenContainer).ToList();
        foreach (var reference in stale) _slots.Remove(reference);
    }
}
