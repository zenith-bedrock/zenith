using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spectre.Console;
using Spectre.Console.Cli;
using Zenith.Nbt;
using Zenith.Packets;

namespace Zenith.BedrockData.Commands;

/// <summary>
/// Builds the join data files (<c>data/join/*</c> and the jigsaw NBT) from a BDS join capture by decoding each packet body with the
/// server's own typed packets (ADR §185). Every body must decode completely; packets Zenith models as fixed (the empty fog stack and
/// camera splines) must match that model. The server re-encodes these files and a test compares the bytes with the capture.
/// </summary>
internal sealed class JoinDataCommand : Command<JoinDataCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<capture>")]
        [Description("Directory with index.json and one payload .bin per captured packet (header stripped), e.g. bds-reference/out/join.")]
        public required string Capture { get; init; }

        [CommandArgument(1, "<data>")]
        [Description("src/zenith/data")]
        public required string Data { get; init; }
    }

    public override int Execute(CommandContext context, Settings s)
    {
        var index = JsonNode.Parse(File.ReadAllText(Path.Combine(s.Capture, "index.json")))!.AsArray();
        byte[][] Bodies(string name) => index.Where(e => (string)e!["name"]! == name)
            .Select(e => File.ReadAllBytes(Path.Combine(s.Capture, (string)e!["file"]!))).ToArray();
        byte[] Body(string name) => Bodies(name) is [var only] ? only : throw new InvalidDataException($"expected one {name} packet");

        Directory.CreateDirectory(Path.Combine(s.Data, "join"));
        void Json(string file, object value) =>
            File.WriteAllText(Path.Combine(s.Data, file), JsonSerializer.Serialize(value, JoinData.JsonOptions) + "\n");

        var voxel = JoinData.DecodeBody<VoxelShapesPacket>(Body("voxel_shapes"));
        Json(JoinData.VoxelShapesFile, new JoinData.VoxelShapesData(voxel.Shapes, voxel.Names, voxel.CustomShapeCount));

        var trim = JoinData.DecodeBody<TrimDataPacket>(Body("trim_data"));
        Json(JoinData.TrimDataFile, new JoinData.TrimDataData(trim.Patterns, trim.Materials));

        Json(JoinData.CameraPresetsFile, JoinData.DecodeBody<CameraPresetsPacket>(Body("camera_presets")).Presets);

        var aim = JoinData.DecodeBody<CameraAimAssistPresetsPacket>(Body("camera_aim_assist_presets"));
        Json(JoinData.CameraAimAssistPresetsFile, new JoinData.AimAssistData(aim.Categories, aim.Presets, aim.Operation));

        var biomes = JoinData.DecodeBody<BiomeDefinitionListPacket>(Body("biome_definition_list"));
        Json(JoinData.BiomeDefinitionsFile, new JoinData.BiomeData(biomes.Biomes, biomes.Strings));

        // NBT bodies are kept as the network NBT BDS sent; each must decode completely as one compound.
        var properties = Bodies("sync_entity_property");
        foreach (var p in properties) JoinData.DecodeBody<SyncActorPropertyPacket>(p);
        File.WriteAllBytes(Path.Combine(s.Data, JoinData.EntityPropertiesFile), properties.SelectMany(p => p).ToArray());
        var identifiers = Body("available_entity_identifiers");
        JoinData.DecodeBody<AvailableActorIdentifiersPacket>(identifiers);
        File.WriteAllBytes(Path.Combine(s.Data, JoinData.EntityIdentifiersFile), identifiers);
        var jigsaw = Body("jigsaw_structure_data");
        JoinData.DecodeBody<JigsawStructureDataPacket>(jigsaw);
        File.WriteAllBytes(Path.Combine(s.Data, JoinData.JigsawStructuresFile), jigsaw);

        // StartGame's data-driven block definitions (ADR §201): the only part of StartGame that is the same for every player.
        var startGame = JoinData.DecodeBody<StartGamePacket>(Body("start_game"));
        File.WriteAllBytes(Path.Combine(s.Data, JoinData.StartGameBlocksFile), NbtCodec.Encode(
            new NbtNamedTag("", NbtTag.Compound(JoinData.WriteStartGameBlocks(startGame.Blocks))), NbtEncoding.Network));

        JoinData.DecodeBody<PlayerFogPacket>(Body("player_fog")).FogStack.ToList().ForEach(f =>
            throw new InvalidDataException($"BDS sent fog '{f}'; Zenith models the empty vanilla stack."));
        JoinData.DecodeBody<CameraSplinePacket>(Body("camera_spline"));

        AnsiConsole.MarkupLineInterpolated(System.Globalization.CultureInfo.InvariantCulture,
            $"voxel shapes {voxel.Shapes.Length}, entity properties {properties.Length}, trim {trim.Patterns.Length}/{trim.Materials.Length}, biomes {biomes.Biomes.Length}, StartGame blocks {startGame.Blocks.Count}. Run `bedrock-data manifest` next.");
        return 0;
    }
}
