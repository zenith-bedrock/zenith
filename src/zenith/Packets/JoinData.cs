using System.Reflection;
using System.Text.Json;
using Zenith.Binary;
using Zenith.Nbt;

namespace Zenith.Packets;

/// <summary>
/// The vanilla data the join sends that is the same for every player (ADR §185): typed packets loaded from <c>data/join/</c> and the
/// jigsaw NBT, decoded from a BDS 1.26.63.1 capture by <c>bedrock-data join-data</c>. Each packet's encoding is checked byte for byte
/// against the capture by a test. Built once at boot; the packets are read-only afterwards.
/// </summary>
sealed class JoinData
{
    public required VoxelShapesPacket VoxelShapes { get; init; }
    public required SyncActorPropertyPacket[] EntityProperties { get; init; }
    public required AvailableActorIdentifiersPacket EntityIdentifiers { get; init; }
    public required TrimDataPacket TrimData { get; init; }
    public required CameraPresetsPacket CameraPresets { get; init; }
    public required CameraAimAssistPresetsPacket CameraAimAssistPresets { get; init; }
    public required BiomeDefinitionListPacket BiomeDefinitions { get; init; }
    public required JigsawStructureDataPacket JigsawStructures { get; init; }
    /// <summary>The data-driven block definitions BDS sends in StartGame (ADR §201): each block's name and component properties.</summary>
    public required IReadOnlyList<StartGamePacket.BlockDefinition> StartGameBlocks { get; init; }
    /// <summary>Vanilla sends an empty fog stack and no camera splines; both are built here, not loaded.</summary>
    public PlayerFogPacket PlayerFog { get; } = new();
    public CameraSplinePacket CameraSpline { get; } = new();

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        NewLine = "\n",
        IncludeFields = false,
    };

    /// <summary>Data files, by their path under <c>data/</c> (= embedded resource name).</summary>
    public const string VoxelShapesFile = "join/voxel_shapes.json";
    public const string EntityPropertiesFile = "join/entity_properties.nbt";
    public const string EntityIdentifiersFile = "join/entity_identifiers.nbt";
    public const string TrimDataFile = "join/trim_data.json";
    public const string CameraPresetsFile = "join/camera_presets.json";
    public const string CameraAimAssistPresetsFile = "join/camera_aim_assist_presets.json";
    public const string BiomeDefinitionsFile = "join/biome_definitions.json";
    public const string JigsawStructuresFile = "jigsaw_structures_data.nbt";
    public const string StartGameBlocksFile = "join/start_game_blocks.nbt";

    public static JoinData LoadEmbedded(Assembly? assembly = null)
    {
        assembly ??= typeof(JoinData).Assembly;
        byte[] Bytes(string name)
        {
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Embedded resource '{name}' is missing.");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        T Json<T>(string name) => JsonSerializer.Deserialize<T>(Bytes(name), JsonOptions)
            ?? throw new InvalidOperationException($"{name} is empty.");

        var voxel = Json<VoxelShapesData>(VoxelShapesFile);
        var trim = Json<TrimDataData>(TrimDataFile);
        var aim = Json<AimAssistData>(CameraAimAssistPresetsFile);
        var biomes = Json<BiomeData>(BiomeDefinitionsFile);
        return new JoinData
        {
            VoxelShapes = new VoxelShapesPacket { Shapes = voxel.Shapes, Names = voxel.Names, CustomShapeCount = voxel.CustomShapeCount },
            EntityProperties = NbtCodec.DecodeAll(Bytes(EntityPropertiesFile), NbtEncoding.Network)
                .Select(root => new SyncActorPropertyPacket { Body = root.Tag.AsCompound() }).ToArray(),
            EntityIdentifiers = new AvailableActorIdentifiersPacket { Body = SingleCompound(Bytes(EntityIdentifiersFile), EntityIdentifiersFile) },
            TrimData = new TrimDataPacket { Patterns = trim.Patterns, Materials = trim.Materials },
            CameraPresets = new CameraPresetsPacket { Presets = Json<CameraPreset[]>(CameraPresetsFile) },
            CameraAimAssistPresets = new CameraAimAssistPresetsPacket { Categories = aim.Categories, Presets = aim.Presets, Operation = aim.Operation },
            BiomeDefinitions = new BiomeDefinitionListPacket { Biomes = biomes.Biomes, Strings = biomes.Strings },
            JigsawStructures = new JigsawStructureDataPacket { Body = SingleCompound(Bytes(JigsawStructuresFile), JigsawStructuresFile) },
            StartGameBlocks = ReadStartGameBlocks(SingleCompound(Bytes(StartGameBlocksFile), StartGameBlocksFile)),
        };
    }

    /// <summary>
    /// The StartGame block definitions as stored: one network-NBT compound <c>{blocks: [{name, properties}]}</c>, in BDS's order. The
    /// properties are kept as the NBT BDS sent, so StartGame re-encodes them byte for byte.
    /// </summary>
    internal static NbtCompound WriteStartGameBlocks(IReadOnlyList<StartGamePacket.BlockDefinition> blocks)
    {
        var list = new NbtList(NbtType.Compound);
        foreach (var block in blocks)
        {
            var entry = new NbtCompound();
            entry.Set("name", NbtTag.String(block.Name));
            entry.Set("properties", NbtTag.Compound(block.Properties));
            list.Add(NbtTag.Compound(entry));
        }

        var root = new NbtCompound();
        root.Set("blocks", NbtTag.List(list));
        return root;
    }

    private static IReadOnlyList<StartGamePacket.BlockDefinition> ReadStartGameBlocks(NbtCompound root)
    {
        if (!root.TryGetList("blocks", out var list))
            throw new InvalidOperationException($"{StartGameBlocksFile} has no blocks list.");
        var blocks = new List<StartGamePacket.BlockDefinition>(list.Count);
        foreach (var tag in list.Items)
        {
            var entry = tag.AsCompound();
            if (!entry.TryGetString("name", out var name) || !entry.TryGetCompound("properties", out var properties))
                throw new InvalidOperationException($"{StartGameBlocksFile}: a block needs a name and properties.");
            blocks.Add(new StartGamePacket.BlockDefinition(name, properties));
        }

        return blocks;
    }

    private static NbtCompound SingleCompound(byte[] bytes, string name)
    {
        var decoded = NbtCodec.Decode(bytes, NbtEncoding.Network);
        if (decoded.BytesConsumed != bytes.Length || !decoded.Root.Tag.TryGetCompound(out var body))
            throw new InvalidOperationException($"{name} is not exactly one network-NBT compound.");
        return body;
    }

    /// <summary>The JSON shapes of the data files (the packets' own fields, nothing else).</summary>
    internal sealed record VoxelShapesData(VoxelShape[] Shapes, VoxelShapeName[] Names, ushort CustomShapeCount);
    internal sealed record TrimDataData(TrimPattern[] Patterns, TrimMaterial[] Materials);
    internal sealed record AimAssistData(CameraAimAssistCategory[] Categories, CameraAimAssistPreset[] Presets, byte Operation);
    internal sealed record BiomeData(BiomeDefinition[] Biomes, string[] Strings);

    /// <summary>Decodes one captured packet body (header stripped) into <typeparamref name="T"/> and checks every byte was read.</summary>
    internal static T DecodeBody<T>(byte[] body) where T : DataPacket, IDecodable, new()
    {
        var packet = new T();
        var stream = new BinaryStream(body);
        packet.Decode(ref stream);
        if (stream.Offset != stream.Length)
            throw new InvalidDataException($"{typeof(T).Name}: {stream.Length - stream.Offset} bytes left after decoding.");
        return packet;
    }
}
