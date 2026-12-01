using System.Collections.Frozen;
using Zenith.Event;
using Zenith.Gameplay.Replication;
using Zenith.Packets;
using Zenith.Reference;
using Zenith.Server;
using Zenith.Session.Handler;
using Zenith.World;

namespace Zenith.Session;

/// <summary>
/// What a joining client is sent, stage by stage, in the order a stock BDS 1.26.63.1 sends it (ADR §190;
/// <c>bds-reference/out/join/index.json</c>). This is the one place that says what a join sends; the handlers and systems only decide
/// when a stage runs:
/// <list type="number">
/// <item><see cref="LoginAccepted"/>: the login handler, once the identity is admitted.</item>
/// <item><see cref="PackStack"/>: the resource-pack handler, when the client has every pack (Zenith has none).</item>
/// <item><see cref="WorldEntry"/>: <see cref="JoinSystem"/> on the loop, the tick after the client completed the pack stage.</item>
/// <item><see cref="SpawnRelease"/>: <c>ChunkStreamSystem</c> on the loop, once the central chunks were delivered.</item>
/// <item><see cref="ClientReady"/>: <see cref="JoinSystem"/> on the loop, when the client says it is initialised. Nothing is re-sent.</item>
/// </list>
/// The network settings answer the client's request where it arrives, and the chunk radius answers the client's radius request
/// (<see cref="ChunkRadiusNegotiation"/>); both are part of the capture and placed by the client.
/// </summary>
static class JoinSequence
{
    /// <summary>BDS sends these during a join and Zenith does not, each on purpose (ADR §190); the golden test leaves them out of BDS's list.</summary>
    public static readonly FrozenSet<int> NotSentByZenith = new[]
    {
        (int)ProtocolInfo.SERVER_TO_CLIENT_HANDSHAKE_PACKET, // Zenith does not encrypt
        (int)ProtocolInfo.LEVEL_EVENT_GENERIC_PACKET,        // sleep state: Zenith has no sleeping to report
        (int)ProtocolInfo.PLAYER_LIST_PACKET,                // the player's own record: the client builds its actor without it (PlayerVisibility)
        (int)ProtocolInfo.CURRENT_STRUCTURE_FEATURE_PACKET,  // Zenith detects no structures
        (int)ProtocolInfo.RESPAWN_PACKET,                    // the client spawns from StartGame and the spawn signal; respawn is for deaths
    }.ToFrozenSet();

    /// <summary>
    /// BDS sends these twice during a join and Zenith once (ADR §190): the second update_abilities follows the player's own player-list
    /// entry, which Zenith does not send. The golden test keeps only BDS's first.
    /// </summary>
    public static readonly FrozenSet<int> RepeatedOnlyByBds = new[] { (int)ProtocolInfo.UPDATE_ABILITIES_PACKET }.ToFrozenSet();

    /// <summary>Zenith sends these during a join and BDS does not, each on purpose (ADR §190); the golden test leaves them out of Zenith's list.</summary>
    public static readonly FrozenSet<int> SentOnlyByZenith = new[]
    {
        (int)ProtocolInfo.SET_ACTOR_DATA_PACKET,                 // the local HUD seed (breathing, ADR §34)
        (int)ProtocolInfo.UPDATE_ATTRIBUTES_PACKET,              // the local attributes (health, hunger, experience)
        (int)ProtocolInfo.MOVE_PLAYER_PACKET,                    // pins the client to the server's spawn position
        (int)ProtocolInfo.LEVEL_EVENT_PACKET,                    // the weather
        (int)ProtocolInfo.NETWORK_CHUNK_PUBLISHER_UPDATE_PACKET, // the world itself (not compared: world-dependent)
        (int)ProtocolInfo.LEVEL_CHUNK_PACKET,
        (int)ProtocolInfo.RESOURCE_PACK_STACK_PACKET,            // answers the client's "have all packs"; the capture's client went straight to completed
    }.ToFrozenSet();

    /// <summary>The client's identity is admitted: the login status, then what packs the server has (none, optional, as BDS says).</summary>
    public static void LoginAccepted(NetworkSession session)
    {
        session.Protocol.Login.SendLoginSuccess();
        session.Protocol.ResourcePacks.SendInfo(mustAccept: false, hasAddons: false, hasScripts: false, worldTemplateVersion: "0.0.0");
    }

    /// <summary>The client has every pack (or refused the optional ones): the pack stack.</summary>
    public static void PackStack(NetworkSession session) =>
        session.Protocol.ResourcePacks.SendStack(
            mustAccept: false,
            gameVersion: ServerIdentity.VersionName,
            experimentsPreviouslyToggled: false,
            hasEditorPacks: false);

    /// <summary>
    /// The world as the client needs it before any chunk: StartGame and everything around it, the catalogs, the player's own state and
    /// inventory, in BDS's order. Runs on the loop; the immutable packets go as the bytes encoded at boot.
    /// </summary>
    public static void WorldEntry(global::Zenith.Player.Player player)
    {
        var session = player.Session;
        var context = session.Context;
        var join = context.JoinPackets;
        var world = session.Protocol.World;
        var entity = session.Protocol.Entity;
        var inventory = session.Protocol.Inventory;
        // StartGame's spawn is the world's, not where this player stands (ADR §219): a returning player was told their own position.
        // The world spawn is the overworld's, whichever dimension the player joins in (ADR §303).
        var (spawnX, spawnY, spawnZ) = player.Level.Overworld.SpawnBlock;

        world.SendWorldClockState(context.Clock.WorldTime);
        world.SendJoinData(join.JigsawStructures);
        world.SendJoinData(join.VoxelShapes);
        // StartGame position is eye-space (feet + PlayerEyeHeight). SpawnBiomeType is a StartGame enum, not a biome id: Default, and the
        // chunks carry the biomes.
        world.SendStartGame(
            levelName: context.Config.World.Name,
            entityRuntimeId: player.RuntimeId,
            x: player.PositionX,
            y: player.PositionY + Blocks.PlayerEyeHeight,
            z: player.PositionZ,
            pitch: player.Pitch,
            yaw: player.Yaw,
            spawnBlockX: spawnX,
            spawnBlockY: spawnY,
            spawnBlockZ: spawnZ,
            useBlockNetworkIdHashes: true,
            gameMode: (int)player.GameMode,
            biomeType: StartGamePacket.SpawnBiomeTypeDefault,
            biomeName: "",
            gameRules: context.Level.Rules.Snapshot,
            difficulty: (int)context.Level.Difficulty.Value,
            blocks: context.JoinData.StartGameBlocks,
            dimension: player.World.Dimension.WireId);
        world.SendJoinData(join.EntityProperties);
        world.SendJoinData(join.ItemRegistry);
        world.SendNoPlayerSpawnPoint(); // as BDS does at join (capture 024); the world spawn is in StartGame
        world.SendWorldClockRegistry(context.Clock.WorldTime);
        world.SendDifficulty((int)context.Level.Difficulty.Value);
        world.SendCommandsEnabled(StartGamePacket.DefaultCommandsEnabled);
        entity.SendAdventureSettings();
        entity.SendLocalAbilities(player.RuntimeId, (int)player.GameMode);
        world.SendGameRules(context.Level.Rules.Snapshot);
        // Zenith's local HUD seed (§34): breathing metadata and the attributes, before any chunk.
        entity.SendLocalActorData((ulong)player.RuntimeId, player.Username);
        entity.SendPlayerAttributes(player);
        world.SendJoinData(join.BiomeDefinitions);
        world.SendJoinData(join.EntityIdentifiers);
        world.SendJoinData(join.PlayerFog);
        world.SendJoinData(join.CameraPresets);
        world.SendJoinData(join.CameraAimAssistPresets);
        world.SendJoinData(join.CameraSpline);
        // The creative catalog seeds every mode; the client gates its UI by game mode (ADR §31, §52).
        world.SendJoinData(join.CreativeContent);
        world.SendJoinData(join.TrimData);
        inventory.SendInventoryContent(player.Inventory);
        inventory.SendUiInventoryContent(player);
        inventory.SendArmorContent(player.Inventory);
        inventory.SendOffhandContent(player.Inventory);
        entity.SendSelectedHotbarSlot(player.SelectedHotbarSlot);
        world.SendJoinData(join.CraftingData);
        session.Protocol.Commands.SendAvailableCommands();
    }

    /// <summary>
    /// The central chunks were delivered: the player's health, its position pinned, the spawn signal, then the recipe book and the weather.
    /// Runs on the loop.
    /// </summary>
    public static void SpawnRelease(global::Zenith.Player.Player player)
    {
        var session = player.Session;
        session.Protocol.Entity.SendLocalHealth(player.Health);
        session.Protocol.Entity.SendMovePlayerTeleport(
            (ulong)player.RuntimeId, player.PositionX, player.PositionY, player.PositionZ, player.Pitch, player.Yaw, player.HeadYaw);
        session.Protocol.World.SendSpawnComplete();
        session.Protocol.World.SendJoinData(session.Context.JoinPackets.UnlockedRecipes);
        session.Protocol.World.SendWeather(session.Context.Level.Weather.Raining, session.Context.Level.Weather.Thunder);
    }

    /// <summary>
    /// The client is initialised: the player enters the world, its peers learn of it once, and observers hear it as a value. The client
    /// already has its inventory (world entry); nothing is re-sent.
    /// </summary>
    public static void ClientReady(global::Zenith.Player.Player player, IReadOnlyList<global::Zenith.Player.Player> online, ulong tick)
    {
        var session = player.Session;
        session.Context.Logger.Info($"{player.Username} finished spawning; entering in-game phase.");
        PlayerVisibility.AnnounceJoin(player, online);
        // The loop owns the player's place in the world (ADR §183).
        player.IsSpawning = false;
        player.IsInGame = true;
        // Catch-up overlays placed while we were PreSpawn/SpawnResponse (§14).
        player.Chunks.NeedsColumnResync = true;
        session.SetHandler(new InGameSessionHandler());
        session.Context.Logger.Info($"{player.Username} is now in-game.");
        session.Context.EventBus.Publish(new PlayerEnteredWorld(player.Uuid, player.Username, player.RuntimeId, tick));
    }
}

/// <summary>
/// Runs the join stages that belong to the loop (ADR §190): the world entry, the tick after the client completed the pack stage, and the
/// client-ready step when it says it is initialised. The spawn release between them is <c>ChunkStreamSystem</c>'s, which knows when
/// the central chunks were delivered.
/// </summary>
[Zenith.Gameplay.Runtime.GameSystem("join")]
sealed class JoinSystem : Zenith.Gameplay.Runtime.IGameSystem
{
    public void Tick(Zenith.Gameplay.Runtime.GameClock clock, IReadOnlyList<global::Zenith.Player.Player> online)
    {
        foreach (var player in online)
        {
            if (player.Intents.TryConsumeWorldEntry() && !player.Session.IsClosed && !player.IsInGame && !player.IsSpawning)
            {
                JoinSequence.WorldEntry(player);
                player.Session.SetHandler(new PreSpawnSessionHandler());
                if (player.Session.TryTakeEarlyChunkRadius(out var radius))
                    ChunkRadiusNegotiation.Apply(player.Session, radius, startPreSpawn: true); // asked for before StartGame
                else
                    player.Session.Context.Logger.Info($"{player.Username} entered pre-spawn stage, waiting for chunk radius request.");
            }

            if (player.Intents.TryConsumeSpawnReady() && player.IsSpawning && !player.IsInGame && !player.Session.IsClosed)
                JoinSequence.ClientReady(player, online, clock.CurrentTick);
        }
    }
}
