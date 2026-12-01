using Zenith.Binary;
using Zenith.Nbt;
using Zenith.Rulebook;

namespace Zenith.Packets;

/// <summary>
/// StartGame (0x0b) for protocol 2225, every field modelled in wire order (ADR §195). The defaults are what Zenith sends. The decoder
/// reads the same fields back, so a BDS capture decodes and re-encodes to its own bytes (<c>StartGameBdsGoldenTests</c>).
/// Cross-checked against gophertunnel's <c>StartGame.Marshal</c> and Falcon's <c>StartGamePacket.cpp</c>.
/// </summary>
class StartGamePacket : DataPacket, IEncodable, IDecodable
{
    public const int GeneratorInfinite = 1;
    public const short SpawnBiomeTypeDefault = 0;
    public const short SpawnBiomeTypeUserDefined = 1;
    public const int EducationEditionOfferNone = 0;
    public const int XblBroadcastModeDefault = 0;
    public const int PlatformBroadcastModeDefault = 0;
    public const int ChatRestrictionNone = 0;
    public const int ServerEditorConnectionPolicyNone = 0;
    public const int DefaultServerChunkTickRadius = 4;
    public const int DefaultDifficulty = 2;
    public const bool DefaultCommandsEnabled = true;

    public override int Id => (int)ProtocolInfo.START_GAME_PACKET;

    /// <summary>One experiment toggle in the level settings.</summary>
    public readonly record struct Experiment(string Name, bool Enabled);

    /// <summary>A data-driven block the server defines for the client: its identifier and its component properties.</summary>
    public sealed record BlockDefinition(string Name, NbtCompound Properties);

    /// <summary>A UUID as the level settings write it: the most significant half, then the least, each a little-endian int64.</summary>
    public readonly record struct WireUuid(long MostSignificant, long LeastSignificant);

    /// <summary>The Gatherings experience a server belongs to.</summary>
    public sealed record GatheringsJoinInfo(
        WireUuid ExperienceId, string ExperienceName, WireUuid? WorldId, string? WorldName, string CreatorId, WireUuid? TargetId,
        string? ScenarioId, string? ServerId);

    /// <summary>The store entry point a server offers.</summary>
    public sealed record StoreEntrypoint(string StoreId, string StoreName);

    /// <summary>Rich-presence configuration; present with no id is distinct from absent.</summary>
    public sealed record PresenceConfiguration(string? RichPresenceId);

    /// <summary>ServerConfigurationJoinInfo: three optional parts (Falcon's <c>StartGameTypes.cpp</c>).</summary>
    public sealed record ServerJoinInformation(GatheringsJoinInfo? Gatherings, StoreEntrypoint? Store, PresenceConfiguration? Presence);

    // Actor
    public long EntityId;
    private ulong? _entityRuntimeId;
    /// <summary>The player's runtime id; Zenith uses its unique id for both unless a decoded packet says otherwise.</summary>
    public ulong EntityRuntimeId { get => _entityRuntimeId ?? (ulong)EntityId; set => _entityRuntimeId = value; }
    public int GameMode = AbilityBits.WireGameModeSurvival;
    public float PositionX;
    public float PositionY = -60f; // flat spawn; the real value comes from SendStartGame(player.PositionY)
    public float PositionZ;
    public float Pitch;
    public float Yaw;

    // Level settings
    public long Seed;
    public short BiomeType = SpawnBiomeTypeDefault;
    public string BiomeName = "";
    public int Dimension = DimensionId.Overworld;
    public int Generator = GeneratorInfinite;
    public int GameType = AbilityBits.WireGameModeSurvival;
    public bool Hardcore;
    public int Difficulty = DefaultDifficulty;
    public int SpawnBlockX;
    public int SpawnBlockY;
    public int SpawnBlockZ;
    public bool AchievementsDisabled;
    public int EditorType;
    public bool CreatedInEditor;
    public bool ExportedFromEditor;
    public byte EditorLevelMigrationVersion; // Legacy
    public int StopTime; // DayCycleLockTime
    // EducationEditionOffer's underlying type is uint32, so its wire is an unsigned varint (ADR §93).
    public int EducationEditionOffer = EducationEditionOfferNone;
    public bool EducationFeaturesEnabled;
    public string EducationProductId = "";
    public float RainLevel;
    public float LightningLevel;
    public bool ConfirmedPlatformLockedContent = true;
    public bool MultiPlayerGame = true;
    public bool LanBroadcastEnabled = true;
    public int XblBroadcastMode = XblBroadcastModeDefault;
    public int PlatformBroadcastMode = PlatformBroadcastModeDefault;
    public bool CommandsEnabled = DefaultCommandsEnabled;
    public bool TexturePackRequired;
    public IReadOnlyList<GameRule> GameRules = [];
    public IReadOnlyList<Experiment> Experiments = [];
    public bool ExperimentsPreviouslyToggled;
    public bool BonusChestEnabled;
    public bool StartWithMapEnabled;
    // PlayerPermissionLevel's underlying type is int8: one raw byte, not a varint (ADR §93). Member unless the principal is an operator,
    // and the abilities say the same (ADR §211); BDS's capture says member for an ordinary player.
    public byte PlayerPermissions = AbilityBits.PlayerPermissionMember;
    public int ServerChunkTickRadius = DefaultServerChunkTickRadius;
    public bool HasLockedBehaviourPack;
    public bool HasLockedTexturePack;
    public bool FromLockedWorldTemplate;
    public bool MsaGamerTagsOnly = true;
    public bool FromWorldTemplate;
    public bool WorldTemplateSettingsLocked;
    public bool OnlySpawnV1Villagers;
    public bool PersonaDisabled;
    public bool CustomSkinsDisabled;
    public bool EmoteChatMuted;
    /// <summary>Filled by Protocol from server identity (Packets must not reference Server).</summary>
    public string BaseGameVersion { get; set; } = "";
    public int LimitedWorldWidth;
    public int LimitedWorldDepth;
    public bool NewNether;
    public string EducationButtonName = "";
    public string EducationLinkUri = "";
    public bool? ForceExperimentalGameplay;
    public byte ChatRestrictionLevel = ChatRestrictionNone;
    public bool DisablePlayerInteractions;
    public int ServerEditorConnectionPolicy = ServerEditorConnectionPolicyNone;
    public bool AllowAnonymousBlockDropsInEditorWorlds;

    // World
    public string LevelId = "";
    public string LevelName = "";
    public string TemplateContentIdentity = "";
    public bool Trial;

    // Player movement settings
    public int RewindHistorySize;
    public bool ServerAuthoritativeBlockBreaking = true; // AuthInput BlockActions

    public long Time;
    public int EnchantmentSeed;
    public IReadOnlyList<BlockDefinition> Blocks = [];
    public string MultiPlayerCorrelationId = "";
    public bool ServerAuthoritativeInventory = true;
    public string GameVersion { get; set; } = "";
    public NbtCompound PropertyData = new();
    public ulong ServerBlockStateChecksum;
    public long WorldTemplateIdHigh;
    public long WorldTemplateIdLow;
    public bool ClientSideGeneration;
    /// <summary>Must be true when chunk palettes use FNV network_id hashes (not legacy runtime ids).</summary>
    public bool UseBlockNetworkIdHashes { get; set; } = true;
    public bool ServerAuthoritativeSound; // NetworkPermissions.server_auth_sound_enabled
    // No IsLoggingChat: that field existed only before 2168 (ADR §93).
    public ServerJoinInformation? JoinInformation;
    public string ServerId = "";
    public string ScenarioId = "";
    public string WorldId = "";
    public string OwnerId = "";

    public Span<byte> Encode()
    {
        var writer = new BinaryStream();
        writer.WriteUnsignedVarInt(Id);

        writer.WriteVarLong(EntityId);
        writer.WriteUnsignedVarLong((long)EntityRuntimeId);
        writer.WriteVarInt(GameMode);
        writer.WriteFloat(PositionX, BinaryStream.Endianess.Little);
        writer.WriteFloat(PositionY, BinaryStream.Endianess.Little);
        writer.WriteFloat(PositionZ, BinaryStream.Endianess.Little);
        writer.WriteFloat(Pitch, BinaryStream.Endianess.Little);
        writer.WriteFloat(Yaw, BinaryStream.Endianess.Little);

        writer.WriteLong(Seed, BinaryStream.Endianess.Little);
        writer.WriteShort(BiomeType, BinaryStream.Endianess.Little);
        writer.WriteVarString(BiomeName);
        writer.WriteVarInt(Dimension);
        writer.WriteVarInt(Generator);
        writer.WriteVarInt(GameType);
        writer.WriteBool(Hardcore);
        writer.WriteVarInt(Difficulty);
        writer.WriteVarInt(SpawnBlockX);
        writer.WriteVarInt(SpawnBlockY);
        writer.WriteVarInt(SpawnBlockZ);
        writer.WriteBool(AchievementsDisabled);
        writer.WriteVarInt(EditorType);
        writer.WriteBool(CreatedInEditor);
        writer.WriteBool(ExportedFromEditor);
        writer.WriteByte(EditorLevelMigrationVersion);
        writer.WriteVarInt(StopTime);
        writer.WriteUnsignedVarInt(EducationEditionOffer);
        writer.WriteBool(EducationFeaturesEnabled);
        writer.WriteVarString(EducationProductId);
        writer.WriteFloat(RainLevel, BinaryStream.Endianess.Little);
        writer.WriteFloat(LightningLevel, BinaryStream.Endianess.Little);
        writer.WriteBool(ConfirmedPlatformLockedContent);
        writer.WriteBool(MultiPlayerGame);
        writer.WriteBool(LanBroadcastEnabled);
        writer.WriteVarInt(XblBroadcastMode);
        writer.WriteVarInt(PlatformBroadcastMode);
        writer.WriteBool(CommandsEnabled);
        writer.WriteBool(TexturePackRequired);
        GameRuleCodec.Write(ref writer, GameRules);
        writer.WriteUInt((uint)Experiments.Count, BinaryStream.Endianess.Little);
        foreach (var experiment in Experiments)
        {
            writer.WriteVarString(experiment.Name);
            writer.WriteBool(experiment.Enabled);
        }
        writer.WriteBool(ExperimentsPreviouslyToggled);
        writer.WriteBool(BonusChestEnabled);
        writer.WriteBool(StartWithMapEnabled);
        writer.WriteByte(PlayerPermissions);
        writer.WriteInt(ServerChunkTickRadius, BinaryStream.Endianess.Little);
        writer.WriteBool(HasLockedBehaviourPack);
        writer.WriteBool(HasLockedTexturePack);
        writer.WriteBool(FromLockedWorldTemplate);
        writer.WriteBool(MsaGamerTagsOnly);
        writer.WriteBool(FromWorldTemplate);
        writer.WriteBool(WorldTemplateSettingsLocked);
        writer.WriteBool(OnlySpawnV1Villagers);
        writer.WriteBool(PersonaDisabled);
        writer.WriteBool(CustomSkinsDisabled);
        writer.WriteBool(EmoteChatMuted);
        writer.WriteVarString(BaseGameVersion);
        writer.WriteInt(LimitedWorldWidth, BinaryStream.Endianess.Little);
        writer.WriteInt(LimitedWorldDepth, BinaryStream.Endianess.Little);
        writer.WriteBool(NewNether);
        writer.WriteVarString(EducationButtonName);
        writer.WriteVarString(EducationLinkUri);
        writer.WriteBool(ForceExperimentalGameplay.HasValue);
        if (ForceExperimentalGameplay is { } force) writer.WriteBool(force);
        writer.WriteByte(ChatRestrictionLevel);
        writer.WriteBool(DisablePlayerInteractions);
        writer.WriteVarInt(ServerEditorConnectionPolicy);
        writer.WriteBool(AllowAnonymousBlockDropsInEditorWorlds);

        writer.WriteVarString(LevelId);
        writer.WriteVarString(LevelName);
        writer.WriteVarString(TemplateContentIdentity);
        writer.WriteBool(Trial);

        writer.WriteVarInt(RewindHistorySize);
        writer.WriteBool(ServerAuthoritativeBlockBreaking);

        writer.WriteLong(Time, BinaryStream.Endianess.Little);
        writer.WriteVarInt(EnchantmentSeed);
        writer.WriteUnsignedVarInt(Blocks.Count);
        foreach (var block in Blocks)
        {
            writer.WriteVarString(block.Name);
            writer.Write(NbtCodec.Encode(new NbtNamedTag("", NbtTag.Compound(block.Properties)), NbtEncoding.Network));
        }
        writer.WriteVarString(MultiPlayerCorrelationId);
        writer.WriteBool(ServerAuthoritativeInventory);
        writer.WriteVarString(GameVersion);
        writer.Write(NbtCodec.Encode(new NbtNamedTag("", NbtTag.Compound(PropertyData)), NbtEncoding.Network));
        writer.WriteULong(ServerBlockStateChecksum, BinaryStream.Endianess.Little);
        writer.WriteLong(WorldTemplateIdHigh, BinaryStream.Endianess.Little);
        writer.WriteLong(WorldTemplateIdLow, BinaryStream.Endianess.Little);
        writer.WriteBool(ClientSideGeneration);
        writer.WriteBool(UseBlockNetworkIdHashes);
        writer.WriteBool(ServerAuthoritativeSound);
        writer.WriteBool(JoinInformation is not null);
        if (JoinInformation is not null) WriteJoinInformation(ref writer, JoinInformation);
        writer.WriteVarString(ServerId);
        writer.WriteVarString(ScenarioId);
        writer.WriteVarString(WorldId);
        writer.WriteVarString(OwnerId);

        return writer.GetBufferDisposing();
    }

    public void Decode(ref BinaryStream stream)
    {
        EntityId = stream.ReadVarLong();
        EntityRuntimeId = (ulong)stream.ReadUnsignedVarLong();
        GameMode = stream.ReadVarInt();
        PositionX = stream.ReadFloat(BinaryStream.Endianess.Little);
        PositionY = stream.ReadFloat(BinaryStream.Endianess.Little);
        PositionZ = stream.ReadFloat(BinaryStream.Endianess.Little);
        Pitch = stream.ReadFloat(BinaryStream.Endianess.Little);
        Yaw = stream.ReadFloat(BinaryStream.Endianess.Little);

        Seed = stream.ReadLong(BinaryStream.Endianess.Little);
        BiomeType = stream.ReadShort(BinaryStream.Endianess.Little);
        BiomeName = stream.ReadVarString();
        Dimension = stream.ReadVarInt();
        Generator = stream.ReadVarInt();
        GameType = stream.ReadVarInt();
        Hardcore = stream.ReadBool();
        Difficulty = stream.ReadVarInt();
        SpawnBlockX = stream.ReadVarInt();
        SpawnBlockY = stream.ReadVarInt();
        SpawnBlockZ = stream.ReadVarInt();
        AchievementsDisabled = stream.ReadBool();
        EditorType = stream.ReadVarInt();
        CreatedInEditor = stream.ReadBool();
        ExportedFromEditor = stream.ReadBool();
        EditorLevelMigrationVersion = stream.ReadByte();
        StopTime = stream.ReadVarInt();
        EducationEditionOffer = stream.ReadUnsignedVarInt();
        EducationFeaturesEnabled = stream.ReadBool();
        EducationProductId = stream.ReadVarString();
        RainLevel = stream.ReadFloat(BinaryStream.Endianess.Little);
        LightningLevel = stream.ReadFloat(BinaryStream.Endianess.Little);
        ConfirmedPlatformLockedContent = stream.ReadBool();
        MultiPlayerGame = stream.ReadBool();
        LanBroadcastEnabled = stream.ReadBool();
        XblBroadcastMode = stream.ReadVarInt();
        PlatformBroadcastMode = stream.ReadVarInt();
        CommandsEnabled = stream.ReadBool();
        TexturePackRequired = stream.ReadBool();
        GameRules = GameRuleCodec.Read(ref stream);
        var experimentCount = stream.ReadUInt(BinaryStream.Endianess.Little);
        var experiments = new List<Experiment>((int)Math.Min(experimentCount, 64));
        for (var i = 0u; i < experimentCount; i++)
            experiments.Add(new Experiment(stream.ReadVarString(), stream.ReadBool()));
        Experiments = experiments;
        ExperimentsPreviouslyToggled = stream.ReadBool();
        BonusChestEnabled = stream.ReadBool();
        StartWithMapEnabled = stream.ReadBool();
        PlayerPermissions = stream.ReadByte();
        ServerChunkTickRadius = stream.ReadInt(BinaryStream.Endianess.Little);
        HasLockedBehaviourPack = stream.ReadBool();
        HasLockedTexturePack = stream.ReadBool();
        FromLockedWorldTemplate = stream.ReadBool();
        MsaGamerTagsOnly = stream.ReadBool();
        FromWorldTemplate = stream.ReadBool();
        WorldTemplateSettingsLocked = stream.ReadBool();
        OnlySpawnV1Villagers = stream.ReadBool();
        PersonaDisabled = stream.ReadBool();
        CustomSkinsDisabled = stream.ReadBool();
        EmoteChatMuted = stream.ReadBool();
        BaseGameVersion = stream.ReadVarString();
        LimitedWorldWidth = stream.ReadInt(BinaryStream.Endianess.Little);
        LimitedWorldDepth = stream.ReadInt(BinaryStream.Endianess.Little);
        NewNether = stream.ReadBool();
        EducationButtonName = stream.ReadVarString();
        EducationLinkUri = stream.ReadVarString();
        ForceExperimentalGameplay = stream.ReadBool() ? stream.ReadBool() : null;
        ChatRestrictionLevel = stream.ReadByte();
        DisablePlayerInteractions = stream.ReadBool();
        ServerEditorConnectionPolicy = stream.ReadVarInt();
        AllowAnonymousBlockDropsInEditorWorlds = stream.ReadBool();

        LevelId = stream.ReadVarString();
        LevelName = stream.ReadVarString();
        TemplateContentIdentity = stream.ReadVarString();
        Trial = stream.ReadBool();

        RewindHistorySize = stream.ReadVarInt();
        ServerAuthoritativeBlockBreaking = stream.ReadBool();

        Time = stream.ReadLong(BinaryStream.Endianess.Little);
        EnchantmentSeed = stream.ReadVarInt();
        var blockCount = stream.ReadUnsignedVarInt();
        var blocks = new List<BlockDefinition>(Math.Min(blockCount, 4096));
        for (var i = 0; i < blockCount; i++)
            blocks.Add(new BlockDefinition(stream.ReadVarString(), ReadCompound(ref stream, "block properties")));
        Blocks = blocks;
        MultiPlayerCorrelationId = stream.ReadVarString();
        ServerAuthoritativeInventory = stream.ReadBool();
        GameVersion = stream.ReadVarString();
        PropertyData = ReadCompound(ref stream, "property data");
        ServerBlockStateChecksum = stream.ReadULong(BinaryStream.Endianess.Little);
        WorldTemplateIdHigh = stream.ReadLong(BinaryStream.Endianess.Little);
        WorldTemplateIdLow = stream.ReadLong(BinaryStream.Endianess.Little);
        ClientSideGeneration = stream.ReadBool();
        UseBlockNetworkIdHashes = stream.ReadBool();
        ServerAuthoritativeSound = stream.ReadBool();
        JoinInformation = stream.ReadBool() ? ReadJoinInformation(ref stream) : null;
        ServerId = stream.ReadVarString();
        ScenarioId = stream.ReadVarString();
        WorldId = stream.ReadVarString();
        OwnerId = stream.ReadVarString();
    }

    private static void WriteJoinInformation(ref BinaryStream writer, ServerJoinInformation info)
    {
        writer.WriteBool(info.Gatherings is not null);
        if (info.Gatherings is { } g)
        {
            WriteUuid(ref writer, g.ExperienceId);
            writer.WriteVarString(g.ExperienceName);
            WriteOptionalUuid(ref writer, g.WorldId);
            WriteOptionalString(ref writer, g.WorldName);
            writer.WriteVarString(g.CreatorId);
            WriteOptionalUuid(ref writer, g.TargetId);
            WriteOptionalString(ref writer, g.ScenarioId);
            WriteOptionalString(ref writer, g.ServerId);
        }
        writer.WriteBool(info.Store is not null);
        if (info.Store is { } store)
        {
            writer.WriteVarString(store.StoreId);
            writer.WriteVarString(store.StoreName);
        }
        writer.WriteBool(info.Presence is not null);
        if (info.Presence is { } presence) WriteOptionalString(ref writer, presence.RichPresenceId);
    }

    private static ServerJoinInformation ReadJoinInformation(ref BinaryStream stream)
    {
        GatheringsJoinInfo? gatherings = null;
        if (stream.ReadBool())
        {
            var experienceId = ReadUuid(ref stream);
            var experienceName = stream.ReadVarString();
            var worldId = ReadOptionalUuid(ref stream);
            var worldName = ReadOptionalString(ref stream);
            var creatorId = stream.ReadVarString();
            var targetId = ReadOptionalUuid(ref stream);
            var scenarioId = ReadOptionalString(ref stream);
            var serverId = ReadOptionalString(ref stream);
            gatherings = new GatheringsJoinInfo(experienceId, experienceName, worldId, worldName, creatorId, targetId, scenarioId, serverId);
        }
        var store = stream.ReadBool() ? new StoreEntrypoint(stream.ReadVarString(), stream.ReadVarString()) : null;
        var presence = stream.ReadBool() ? new PresenceConfiguration(ReadOptionalString(ref stream)) : null;
        return new ServerJoinInformation(gatherings, store, presence);
    }

    private static void WriteUuid(ref BinaryStream writer, WireUuid id)
    {
        writer.WriteLong(id.MostSignificant, BinaryStream.Endianess.Little);
        writer.WriteLong(id.LeastSignificant, BinaryStream.Endianess.Little);
    }

    private static WireUuid ReadUuid(ref BinaryStream stream) =>
        new(stream.ReadLong(BinaryStream.Endianess.Little), stream.ReadLong(BinaryStream.Endianess.Little));

    private static void WriteOptionalUuid(ref BinaryStream writer, WireUuid? id)
    {
        writer.WriteBool(id.HasValue);
        if (id is { } value) WriteUuid(ref writer, value);
    }

    private static WireUuid? ReadOptionalUuid(ref BinaryStream stream) => stream.ReadBool() ? ReadUuid(ref stream) : null;

    private static void WriteOptionalString(ref BinaryStream writer, string? value)
    {
        writer.WriteBool(value is not null);
        if (value is not null) writer.WriteVarString(value);
    }

    private static string? ReadOptionalString(ref BinaryStream stream) => stream.ReadBool() ? stream.ReadVarString() : null;

    private static NbtCompound ReadCompound(ref BinaryStream stream, string what)
    {
        var rest = stream.Buffer.AsSpan(stream.Offset, stream.Length - stream.Offset);
        var decoded = NbtCodec.Decode(rest, NbtEncoding.Network);
        if (!decoded.Root.Tag.TryGetCompound(out var compound))
            throw new InvalidDataException($"StartGame: {what} is not an NBT compound.");
        stream.Offset += decoded.BytesConsumed;
        return compound;
    }
}
