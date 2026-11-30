using Zenith.Packets;
using Zenith.Reference;
using Zenith.Binary;
using Zenith.Server;
using Zenith.World;

namespace Zenith.Session.Handler;

/// <summary>
/// The resource-pack stage of the join (ADR §190). The server offers no packs: "have all packs" or "refused" gets the pack stack once,
/// "send packs" is told there are none, and "completed" hands the world entry to the loop (<see cref="JoinSystem"/>), which then switches
/// to <see cref="PreSpawnSessionHandler"/>.
/// </summary>
class ResourcePacksSessionHandler : ISessionHandler
{
    private bool _stackSent;
    private bool _completed;

    public bool HandleDataPacket(NetworkSession session, DataPacket.HeaderInfo header, ref BinaryStream stream)
    {
        if (header.Id == (int)ProtocolInfo.CLIENT_CACHE_STATUS_PACKET) return true;

        if (header.Id == (int)ProtocolInfo.REQUEST_CHUNK_RADIUS_PACKET)
        {
            // Sent before StartGame by clients that do not wait for it (Cinnabar). Answering now would put ChunkRadiusUpdated before
            // StartGame; dropping it left the join waiting forever. It is held for the world entry, which applies it on the loop.
            session.HoldEarlyChunkRadius(DataPacket.From<RequestChunkRadiusPacket>(ref stream).Radius);
            // The world entry may have switched handlers while this packet was in flight: then it has already looked, so apply here.
            if (!session.IsHandledBy(this) && session.TryTakeEarlyChunkRadius(out var late))
                ChunkRadiusNegotiation.Apply(session, late, startPreSpawn: true);
            return true;
        }

        if (header.Id != (int)ProtocolInfo.RESOURCE_PACK_CLIENT_RESPONSE_PACKET) return false;

        ResourcePackClientResponsePacket response;
        try
        {
            response = DataPacket.From<ResourcePackClientResponsePacket>(ref stream);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            session.Context.Logger.Debug($"Resource pack response rejected: {ex.Message}");
            session.Disconnect();
            return true;
        }
        session.Context.Logger.Debug($"ResourcePackClientResponsePacket: {response.Status}");

        switch (response.Status)
        {
            // Zenith offers no packs, and none must be accepted (ADR §190): a client that refuses them goes on as one that has them.
            case ResourcePackClientResponsePacket.STATUS_HAVE_ALL_PACKS:
            case ResourcePackClientResponsePacket.STATUS_REFUSED:
                if (_stackSent) break;
                _stackSent = true;
                JoinSequence.PackStack(session);
                break;
            case ResourcePackClientResponsePacket.STATUS_SEND_PACKS:
                // Any pack it asks for is one this server does not have: say so rather than leave it waiting.
                session.Context.Logger.Info($"Resource pack request for packs this server does not have; disconnecting.");
                session.DisconnectWithMessage("This server has no resource packs to send.");
                break;
            case ResourcePackClientResponsePacket.STATUS_COMPLETED:
                // The world entry is the loop's (JoinSystem, ADR §190): it reads the world, the clock and the player. Only the fact is
                // recorded here, once.
                if (_completed) break;
                _completed = true;
                session.Player!.Intents.SubmitWorldEntry();
                break;
        }

        return true;
    }
}
