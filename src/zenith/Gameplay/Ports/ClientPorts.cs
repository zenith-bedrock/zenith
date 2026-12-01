using Zenith.Player;
using Zenith.Rulebook;
using Zenith.World;

namespace Zenith.Gameplay.Ports;

/// <summary>
/// What gameplay may ask of one connected client. Gameplay owns this contract; the Bedrock protocol layer implements it
/// (dependency inversion), so no gameplay type names a packet, a session or a protocol class, and a test can stand in a
/// recording fake. The members are what gameplay needs to say ("this actor appeared", "this container opened"), not how the
/// wire says it.
/// </summary>
interface IClientChannel
{
    IEntityChannel Entity { get; }
    IInventoryChannel Inventory { get; }
    IWorldChannel World { get; }
    IChatChannel Chat { get; }
    IUiChannel Ui { get; }

    /// <summary>True once the connection is gone; sends to a closed client are dropped.</summary>
    bool IsClosed { get; }

    /// <summary>The client's Xbox user id (empty for an offline login).</summary>
    string Xuid { get; }
}

/// <summary>The kinds of mob a client can be told about; each maps to one Bedrock actor type in the protocol layer.</summary>
enum MobKind { Zombie, Villager, Spider, Skeleton, Minecart, Golem, Fish, Enderman, Creeper, Cow, Bat, Husk, Stray }

/// <summary>Pose for a batched absolute move (gameplay fills it, the protocol layer serializes it).</summary>
readonly struct AbsoluteActorPose
{
    public ulong ActorRuntimeId { get; init; }
    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
    public float Pitch { get; init; }
    public float Yaw { get; init; }
    public float HeadYaw { get; init; }
    public bool OnGround { get; init; }
}

/// <summary>
/// Raw non-player actor pose; the domain Y is already the actor base position. Yaw/HeadYaw default to 0 for callers that
/// genuinely have no orientation (falling blocks, projectiles). Every mob system must pass its actual current yaw, or every
/// post-spawn movement update silently resets the actor to face +Z.
/// </summary>
readonly struct RawActorPose
{
    public ulong ActorRuntimeId { get; init; }
    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
    public float Pitch { get; init; }
    public float Yaw { get; init; }
    public float HeadYaw { get; init; }
    public bool OnGround { get; init; }
}

interface IEntityChannel
{
    void SendAddMob(MobKind kind, long entityUniqueId, ulong entityRuntimeId, float x, float y, float z, float yaw, MobForm form = default);

    /// <summary>A mob changed form (a baby grew up, ADR §233): its baby flag, scale and box.</summary>
    void SendMobForm(ulong actorRuntimeId, MobForm form);
    void SendAddProjectile(long entityUniqueId, ulong entityRuntimeId, float x, float y, float z, float velocityX, float velocityY, float velocityZ, ProjectileKind kind = ProjectileKind.Snowball);
    void SendAddTransientActor(TransientActorKind kind, long entityUniqueId, ulong entityRuntimeId, float x, float y, float z);
    void SendAddFallingBlock(long entityUniqueId, ulong entityRuntimeId, int blockRuntimeId, float x, float y, float z);
    /// <summary>An experience orb worth <paramref name="points"/>; the client draws its size from the value.</summary>
    void SendAddExperienceOrb(long entityId, int points, float x, float y, float z, float velocityX, float velocityY, float velocityZ);
    void SendRemoveActor(long actorUniqueId);

    void SendMoveActorAbsoluteRaw(ulong actorRuntimeId, float x, float y, float z, bool onGround = false, float pitch = 0f, float yaw = 0f, float headYaw = 0f);
    void SendMoveActorAbsoluteRaws(IReadOnlyList<RawActorPose> poses);
    void SendMoveAbsolutes(IReadOnlyList<AbsoluteActorPose> poses);
    void SendMovePlayerTeleport(ulong entityRuntimeId, float x, float y, float z, float pitch, float yaw, float headYaw, ulong tick = 0, bool onGround = true);

    void SendSetActorLink(long riderUniqueId, long riddenUniqueId, ActorLinkKind link, bool immediate = true, bool causedByRider = true);
    void SendActorFlags(ulong actorRuntimeId, bool sneaking, bool sprinting, bool usingItem = false, bool swimming = false, bool burning = false);

    /// <summary>The owning client's air supply, in ticks, out of <paramref name="max"/> (drives the bubble row).</summary>
    void SendAirSupply(ulong actorRuntimeId, short air, short max);
    /// <summary>Powder-snow freezing intensity (0..1) driving the frost vignette and shiver animation.</summary>
    void SendFreezingEffect(ulong actorRuntimeId, float strength);

    /// <summary>The player's shield is up (<paramref name="blocking"/>) and/or going up or down (<paramref name="transitioning"/>) (ADR §227).</summary>
    void SendBlocking(ulong actorRuntimeId, bool blocking, bool transitioning);
    /// <summary>The owning client's shield is disabled for <paramref name="durationTicks"/>: its item cooldown (ADR §227).</summary>
    void SendShieldDisabled(int durationTicks);

    /// <summary>The actor used a totem of undying (ADR §222).</summary>
    void SendTotemUsed(ulong actorRuntimeId);
    /// <summary>An arrow stuck in a block quivers for <paramref name="shakeTicks"/> ticks (ADR §402).</summary>
    void SendArrowShake(ulong actorRuntimeId, int shakeTicks);
    void SendActorBurning(ulong actorRuntimeId, bool burning, bool baby = false);
    void SendActorIgnited(ulong actorRuntimeId, bool ignited);
    void SendActorPowered(ulong actorRuntimeId, bool powered, bool ignited = false);

    void SendHealth(ulong actorRuntimeId, float health, float maximum);
    void SendHurt(ulong actorRuntimeId);
    void SendDeath(ulong actorRuntimeId);
    void SendAttackSwing(ulong actorRuntimeId);
    void SendKnockback(ulong actorRuntimeId, float velocityX, float velocityY, float velocityZ);
    void SendAnimateSwingArm(ulong actorRuntimeId, ArmSwing swing = ArmSwing.Attack);
    void SendTakeItemActor(ulong itemEntityRuntimeId, ulong takerEntityRuntimeId);
    void SendMobEffect(ulong actorRuntimeId, EffectChange change, Zenith.Gameplay.Survival.EffectType type, int amplifier, bool showParticles, int durationTicks);

    void SendFloorDropActor(long entityRuntimeId, StackId stackId, int count, float x, float y, float z, float velocityX = 0f, float velocityY = 0f, float velocityZ = 0f);

    void SendPlayerAttributes(Player.Player player);
    void SendSelectedHotbarSlot(int slot);
    void SendPlayerGameType(int wireGameMode);
    void SendLocalAbilities(long uniqueId, int wireGameMode, bool flying = true);
    void SendAdventureSettings();

    void SendDeathInfo(string cause, params string[] messages);
    void SendRespawnSearching(float eyeX, float eyeY, float eyeZ, ulong entityRuntimeId);
    void SendRespawnReady(float eyeX, float eyeY, float eyeZ, ulong entityRuntimeId);

    /// <summary>Equipment of <paramref name="actorRuntimeId"/>: the held stack of <paramref name="inventory"/> at <paramref name="hotbarSlot"/>.</summary>
    void SendMobEquipment(ulong actorRuntimeId, PlayerInventory inventory, int hotbarSlot);
    void SendMobArmorEquipment(ulong actorRuntimeId, PlayerInventory inventory);
    void SendMobOffhandEquipment(ulong actorRuntimeId, PlayerInventory inventory);

    /// <summary>Tells this client that <paramref name="subject"/> exists in the player list (identity, skin, platform).</summary>
    void SendPlayerListEntryOf(Player.Player subject);
    void SendPlayerListRemove(Guid uuid);
    /// <summary>Spawns <paramref name="subject"/> as a peer actor for this client, with its held item and equipment.</summary>
    void SendPlayerActorOf(Player.Player subject);
}

interface IInventoryChannel
{
    void SendInventoryContent(PlayerInventory inventory);
    void SendUiInventoryContent(Player.Player player);
    void SendArmorContent(PlayerInventory inventory);
    void SendOffhandContent(PlayerInventory inventory);
    void SendCreativeContent();
    /// <summary>The slots of the block container open in <paramref name="windowId"/>, in its own index order (ADR §188).</summary>
    void SendContainerContent(byte windowId, IReadOnlyList<InventorySlot> slots);

    /// <summary>The player's own inventory window (window 0) at their position.</summary>
    void SendContainerOpen(int blockX, int blockY, int blockZ);
    /// <summary>A block container's window, with the id this open was allocated and the container's wire type (ADR §188).</summary>
    void SendBlockContainerOpen(byte windowId, WindowKind kind, int blockX, int blockY, int blockZ);
    /// <summary>One window property (a brewing stand's progress or fuel).</summary>
    void SendContainerData(byte windowId, int property, int value);
    void SendContainerClose(byte windowId, WindowKind kind);
    void BeginOpenContainerSession(uint generation);
    void EndOpenContainerSession();

    void SendItemStackResponseOk(int requestId, Player.Player player, IReadOnlyList<WireTouch> wireTouches);
    void SendItemStackResponseError(int requestId);
    /// <summary>
    /// True when the stack network id the client sent for a slot is one this session advertised (positive), the request that last
    /// changed the slot or the one being run (negative), or an empty slot (0). ADR §188.
    /// </summary>
    bool MatchesAdvertisedStackNetId(in InventorySlotReference reference, int clientStackNetId, int requestId);
    /// <summary>
    /// True when the wire description of <paramref name="actual"/> has the claimed item, meta and block runtime id, and the claimed
    /// count when <paramref name="compareCount"/> is set. Game loop only (ADR §183).
    /// </summary>
    bool MatchesClaim(InventorySlot actual, in StackClaim claim, bool compareCount);
}

interface IWorldChannel
{
    void SendChunkPublisher(int blockX, int blockY, int blockZ, int radiusBlocks);

    /// <summary>
    /// The player moves to dimension <paramref name="dimensionId"/> (a <c>DimensionId</c>), standing at the feet position given: the client drops
    /// its terrain and actors and loads the new dimension (ADR §303). <paramref name="respawn"/> when the move is a respawn.
    /// </summary>
    void SendChangeDimension(int dimensionId, float x, float y, float z, bool respawn);
    /// <summary>The player has no spawn point of their own (no bed or anchor); the world spawn travels in StartGame (ADR §209).</summary>
    void SendNoPlayerSpawnPoint();
    void SendSpawnComplete();
    void SendTime(int worldTime);
    void SendGameRules(IReadOnlyList<GameRule> rules);
    void SendDifficulty(int difficulty);
    void SendWeather(bool raining, bool thundering);

    void SendUpdateBlock(int x, int y, int z, int blockRuntimeId);
    /// <summary>One layer of a cell (ADR §189): <see cref="BlockLayer.Liquid"/> is the water a block holds.</summary>
    void SendUpdateBlock(int x, int y, int z, int blockRuntimeId, BlockLayer layer);
    void PublishUpdateBlocks(IReadOnlyList<(int X, int Y, int Z, int BlockRuntimeId)> updates);

    void SendLevelSoundEvent(string sound, float x, float y, float z, int extraData = -1, bool isGlobal = false);
    /// <summary>The chest tile at this cell; <paramref name="link"/> is set when it is one half of a double chest.</summary>
    void SendChestActor(int x, int y, int z, ChestLink? link);
    /// <summary>The campfire tile at this cell: what lies on each of its four places (null for a free one).</summary>
    void SendCampfireActor(int x, int y, int z, IReadOnlyList<CampfireItem?> items);
    void SendSoundCue(SoundCue cue, float x, float y, float z);
    void SendExplosionParticles(float x, float y, float z);
    void SendChestLidOpen(int blockX, int blockY, int blockZ);
    void SendChestLidClose(int blockX, int blockY, int blockZ);
    void SendBlockStartCrack(int blockX, int blockY, int blockZ, int breakTicks);
    void SendBlockStopCrack(int blockX, int blockY, int blockZ);
    void SendBlockBreakSpeed(int blockX, int blockY, int blockZ, int breakTicks);
}

interface IChatChannel
{
    void SendSystem(string message);

    /// <summary>The command list for this player's current permissions, so it matches what the player may run (ADR §215).</summary>
    void SendAvailableCommands();

    void SendChat(string sourceName, string message, string xboxUserId = "");

    /// <summary>The answer to a CommandRequest, echoing its origin (ADR §211).</summary>
    void SendCommandOutput(Zenith.Player.CommandRequestOrigin origin, bool success, string message);
}

interface IUiChannel
{
    void SendToast(string title, string content);
}
