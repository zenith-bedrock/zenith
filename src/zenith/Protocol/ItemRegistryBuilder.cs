using Zenith.Packets;
using Zenith.World;

namespace Zenith.Protocol;

/// <summary>Builds the ItemRegistry packet from the item palette (ADR §185: its encoding equals the one BDS sent).</summary>
static class ItemRegistryBuilder
{
    public static ItemRegistryPacket Build(ItemPalette palette)
    {
        var entries = palette.Entries;
        var wire = new ItemRegistryWireEntry[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            wire[i] = new ItemRegistryWireEntry(e.Name, e.NetworkId, e.Version, e.ComponentBased, e.Components);
        }
        return new ItemRegistryPacket { Entries = wire };
    }
}
