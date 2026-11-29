using System.Collections.Generic;
using Zenith.World;

namespace Zenith.Gameplay.Inventory;

/// <summary>
/// Creative palette SSOT (ADR §38/§142). Net ids reminted via CreativeContentPacket.
/// Blocks use block runtime ids; items retain their network id, aux and user data.
///
/// Backing data is the real vanilla catalog (<see cref="CreativeItemsLoader"/>, ADR §142) — every
/// entry is retained with its real identity and category (ADR §156). Catalog visibility is
/// independent of the server's support for each item's special interactions.
///
/// Creative ids are the ones BDS assigns, in BDS order (ADR §185), so the encoded CreativeContent equals the capture byte for byte. The
/// 25 <c>const uint</c> below name the BDS id of the first entry of a few common items, for tests that exercise CraftCreative.
/// </summary>
sealed class CreativeCatalog
{
    public const uint Stone = 604;
    public const uint GrassBlock = 575;
    public const uint Dirt = 579;
    public const uint OakPlanks = 1;
    public const uint OakLog = 629;
    public const uint Sand = 626;
    public const uint Chest = 1476;
    public const uint Gravel = 625;
    public const uint Torch = 1408;
    public const uint OakFence = 47;
    public const uint StoneBricks = 362;
    public const uint CobblestoneWall = 15;
    public const uint CraftingTable = 1439;

    public const uint WoodenPickaxe = 1056;
    public const uint WoodenAxe = 1049;
    public const uint WoodenShovel = 1063;
    public const uint StonePickaxe = 1057;
    public const uint StoneAxe = 1050;
    public const uint StoneShovel = 1064;
    public const uint IronPickaxe = 1059;
    public const uint IronAxe = 1052;
    public const uint IronShovel = 1066;
    public const uint DiamondPickaxe = 1061;
    public const uint DiamondAxe = 1054;
    public const uint DiamondShovel = 1068;


    private readonly Dictionary<uint, Entry> _byNetId = new();
    private readonly List<GroupSnapshot> _groups = new();
    private bool _frozen;

    readonly record struct Entry(uint NetId, StackId Id, int BaseCount, int GroupIndex, int WireBlockRuntimeId);

    /// <param name="WireBlockRuntimeId">The block state the creative packet lists (as BDS does); taking the entry gives <see cref="Id"/>,
    /// its normalised stack (ADR §188).</param>
    public readonly record struct CatalogSnapshot(uint NetId, StackId Id, int BaseCount, int GroupIndex, int WireBlockRuntimeId = 0)
    {
        public int StackTypeId => Id.Value;
        public bool IsBlock => Id.IsBlock;
    }

    public readonly record struct GroupSnapshot(int Category, string Name, StackId Icon, int IconWireBlockRuntimeId = 0);

    public IReadOnlyList<GroupSnapshot> Groups => _groups;

    public static CreativeCatalog CreateDefault(ItemPalette itemPalette)
    {
        Blocks.EnsureLoaded();

        // The catalog is the one BDS sent: its groups in order and every item with the creative id BDS assigned (ADR §185).
        var data = CreativeItemsLoader.FromEmbeddedResource(itemPalette);
        var catalog = new CreativeCatalog();
        foreach (var g in data.Groups)
            catalog._groups.Add(new GroupSnapshot(g.Category, g.Name, g.Icon, g.IconWireBlockRuntimeId));
        foreach (var item in data.Items)
            catalog.Register(item.NetId, item.Id, item.GroupIndex, item.WireBlockRuntimeId);

        return catalog;
    }

    private void Register(uint netId, StackId id, int groupIndex, int wireBlockRuntimeId = 0)
    {
        if (_frozen)
            throw new InvalidOperationException("CreativeCatalog is frozen; register before Freeze().");
        if (_byNetId.ContainsKey(netId))
            throw new InvalidOperationException($"Duplicate creative net id {netId}.");
        _byNetId[netId] = new Entry(netId, id, 1, groupIndex, wireBlockRuntimeId == 0 && id.IsBlock ? id.Value : wireBlockRuntimeId);
    }

    /// <summary>
    /// Marks composition complete — no further registration is accepted afterward. Called once by
    /// the composition root right after <see cref="CreateDefault(ItemPalette)"/>, before GameLoop
    /// starts ticking. Compose → freeze → gameplay reads only.
    /// </summary>
    internal void Freeze() => _frozen = true;

    public IReadOnlyList<CatalogSnapshot> SnapshotEntries()
    {
        var list = new List<CatalogSnapshot>(_byNetId.Count);
        foreach (var e in _byNetId.Values)
            list.Add(new CatalogSnapshot(e.NetId, e.Id, e.BaseCount, e.GroupIndex, e.WireBlockRuntimeId));
        list.Sort((a, b) => a.NetId.CompareTo(b.NetId));
        return list;
    }

    public bool TryGet(uint creativeNetId, out StackId id, out int baseCount)
    {
        if (!_byNetId.TryGetValue(creativeNetId, out var e))
        {
            id = default;
            baseCount = 0;
            return false;
        }

        id = e.Id;
        baseCount = e.BaseCount;
        return true;
    }
}
