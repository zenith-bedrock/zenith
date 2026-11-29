using Zenith.Gameplay.Inventory;
using Zenith.Gameplay.Ports;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Replication;

/// <summary>
/// Tells clients what lies on a campfire (ADR §188): its tile carries the four items, which the client draws on the fire. Sent when an
/// item is put on or drops off, to every in-game player who knows the column; columns streamed later carry theirs via
/// <see cref="Describe"/>.
/// </summary>
static class CampfireActorFanout
{
    public static void Publish(IReadOnlyList<Player.Player> online, World.World world, int x, int y, int z)
    {
        if (!CampfireType.IsCampfire(world.GetBlock(x, y, z))) return;
        var chunkX = PlayerChunkTracker.BlockToChunk(x);
        var chunkZ = PlayerChunkTracker.BlockToChunk(z);
        foreach (var peer in online)
            if (peer.IsInGame && peer.Chunks.Knows(chunkX, chunkZ))
                Describe(peer.Client.World, world, x, y, z);
    }

    public static void Describe(IWorldChannel channel, World.World world, int x, int y, int z)
    {
        var palette = ItemPalette.Current;
        var items = new CampfireItem?[CampfireEntity.SlotCount];
        if (world.Campfires.TryGet(x, y, z, out var campfire))
            for (var i = 0; i < CampfireEntity.SlotCount; i++)
            {
                var slot = campfire.Slots[i];
                if (!slot.IsEmpty && FurnaceRecipes.TryNameOf(slot.Id, palette, out var name))
                    items[i] = new CampfireItem(name, (short)slot.Id.Aux, campfire.CookTicks[i]);
            }
        channel.SendCampfireActor(x, y, z, items);
    }
}
