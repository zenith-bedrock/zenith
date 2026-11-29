using Zenith.Packets;
using Zenith.Reference;
using Zenith.Binary;
using Zenith.Server;
using Zenith.World;

namespace Zenith.Session.Handler;

/// <summary>
/// Negociação de resource packs. Ao receber STATUS_COMPLETED, manda StartGame via Protocol
/// e troca pra <see cref="PreSpawnSessionHandler"/>.
/// </summary>
class ResourcePacksSessionHandler : ISessionHandler
{
    public bool HandleDataPacket(NetworkSession session, DataPacket.HeaderInfo header, ref BinaryStream stream)
    {
        if (header.Id == (int)ProtocolInfo.CLIENT_CACHE_STATUS_PACKET) return true;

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
            case ResourcePackClientResponsePacket.STATUS_HAVE_ALL_PACKS:
                session.Protocol.ResourcePacks.SendStack(
                    mustAccept: false,
                    gameVersion: ServerIdentity.VersionName,
                    experimentsPreviouslyToggled: false,
                    hasEditorPacks: false);
                break;
            case ResourcePackClientResponsePacket.STATUS_COMPLETED:
                // PlayStatus(PLAYER_SPAWN) não é mandado aqui de propósito: PreSpawn manda
                // esse status só depois de publicar chunks.
                var player = session.Player!;
                // Current Bedrock clients require the vanilla jigsaw rule compound before StartGame.
                session.Protocol.World.SendWorldClockState(session.Context.Clock.WorldTime);
                session.Protocol.World.SendJigsawStructureData();
                // BDS order: jigsaw data, voxel shapes, StartGame, entity properties, ... (see docs/bds-differential-join.md).
                session.Protocol.World.SendJoinStatic(JoinStaticNames.VoxelShapes);
                // StartGame position is eye-space (feet + PlayerEyeHeight), not domain feet.
                // SpawnBiomeType is a StartGame enum, not a Bedrock biome network ID. Zenith only
                // uses vanilla biome definitions, so send Default and let chunks carry the biome.
                session.Protocol.World.SendStartGame(
                    levelName: session.Context.Config.World.Name,
                    entityRuntimeId: player.RuntimeId,
                    x: player.PositionX,
                    y: player.PositionY + Blocks.PlayerEyeHeight,
                    z: player.PositionZ,
                    pitch: player.Pitch,
                    yaw: player.Yaw,
                    spawnBlockX: (int)MathF.Floor(player.PositionX),
                    spawnBlockY: (int)MathF.Floor(player.PositionY),
                    spawnBlockZ: (int)MathF.Floor(player.PositionZ),
                    useBlockNetworkIdHashes: true,
                    gameMode: (int)player.GameMode,
                    biomeType: StartGamePacket.SpawnBiomeTypeDefault,
                    biomeName: "",
                    gameRules: session.Context.World.Rules.Snapshot,
                    difficulty: (int)session.Context.World.Difficulty.Value);
                session.Protocol.World.SendJoinStatic(JoinStaticNames.EntityProperties);
                session.Protocol.Inventory.SendItemRegistry();
                session.Protocol.World.SendWorldClockRegistry(session.Context.Clock.WorldTime);
                session.Protocol.World.SendDifficulty((int)session.Context.World.Difficulty.Value);
                session.Protocol.World.SendCommandsEnabled(StartGamePacket.DefaultCommandsEnabled);
                // Catalog seed for all modes (PM/DF/Serenity). UI gated by gamemode — ADR §31/§52.
                session.Protocol.Inventory.SendCreativeContent();
                session.Protocol.World.SendJoinStatic(JoinStaticNames.TrimData);
                session.Protocol.Inventory.SendCraftingData();
                session.Protocol.Inventory.SendInitiallyUnlockedRecipes();
                session.Protocol.Commands.SendAvailableCommands(
                    BedrockCommandAdapter.CreateMetadata(session.Context.Commands.Catalog, node => session.Context.Permissions.Has(player.Principal, node)));
                // Vanilla BiomeDefinitionList — required once by modern clients after CraftingData (ADR §70).
                session.Protocol.World.SendBiomeDefinitionList();
                session.Protocol.World.SendJoinStatic(JoinStaticNames.EntityIdentifiers);
                session.Protocol.World.SendJoinStatic(JoinStaticNames.PlayerFog);
                session.Protocol.World.SendJoinStatic(JoinStaticNames.CameraPresets);
                session.Protocol.World.SendJoinStatic(JoinStaticNames.CameraAimAssistPresets);
                session.Protocol.World.SendJoinStatic(JoinStaticNames.CameraSpline);
                // Local HUD seed (§34): Breathing metadata + frozen attributes (before PreSpawn chunks).
                session.Protocol.Entity.SendLocalActorData((ulong)player.RuntimeId, player.Username);
                session.Protocol.Entity.SendPlayerAttributes(player);
                session.Protocol.Entity.SendLocalHealth(player.Health);
                // Abilities / adventure seed (§37) — after §34, before PreSpawn.
                session.Protocol.Entity.SendLocalAbilities(player.RuntimeId, (int)player.GameMode);
                session.Protocol.Entity.SendAdventureSettings();
                session.Protocol.World.SendGameRules(session.Context.World.Rules.Snapshot);
                session.SetHandler(new PreSpawnSessionHandler());
                session.Context.Logger.Info($"{player.Username} entered pre-spawn stage, waiting for chunk radius request.");
                break;
        }

        return true;
    }
}
