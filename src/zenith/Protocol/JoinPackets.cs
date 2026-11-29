using Zenith.Gameplay.Inventory;
using Zenith.Packets;
using Zenith.World;

namespace Zenith.Protocol;

/// <summary>
/// What every joining client is sent unchanged, encoded once at boot by <c>ServerResources</c> (ADR §190): the catalogs (item registry,
/// creative content, crafting data, initially unlocked recipes) and the vanilla join data (jigsaw, voxel shapes, entity properties,
/// biomes, entity identifiers, fog, cameras, trims). <see cref="JoinSequence"/> sends these bytes.
/// </summary>
sealed class JoinPackets
{
    public required EncodedPacket JigsawStructures { get; init; }
    public required EncodedPacket VoxelShapes { get; init; }
    public required EncodedPacket[] EntityProperties { get; init; }
    public required EncodedPacket ItemRegistry { get; init; }
    public required EncodedPacket BiomeDefinitions { get; init; }
    public required EncodedPacket EntityIdentifiers { get; init; }
    public required EncodedPacket PlayerFog { get; init; }
    public required EncodedPacket CameraPresets { get; init; }
    public required EncodedPacket CameraAimAssistPresets { get; init; }
    public required EncodedPacket CameraSpline { get; init; }
    public required EncodedPacket CreativeContent { get; init; }
    public required EncodedPacket TrimData { get; init; }
    public required EncodedPacket CraftingData { get; init; }
    public required EncodedPacket UnlockedRecipes { get; init; }

    public static JoinPackets Build(JoinData join, ItemPalette items, CreativeCatalog creative, RecipeRegistry recipes, BrewingRecipeRegistry brewing) => new()
    {
        JigsawStructures = EncodedPacket.Of(join.JigsawStructures),
        VoxelShapes = EncodedPacket.Of(join.VoxelShapes),
        EntityProperties = [.. join.EntityProperties.Select(EncodedPacket.Of)],
        ItemRegistry = EncodedPacket.Of(ItemRegistryBuilder.Build(items)),
        BiomeDefinitions = EncodedPacket.Of(join.BiomeDefinitions),
        EntityIdentifiers = EncodedPacket.Of(join.EntityIdentifiers),
        PlayerFog = EncodedPacket.Of(join.PlayerFog),
        CameraPresets = EncodedPacket.Of(join.CameraPresets),
        CameraAimAssistPresets = EncodedPacket.Of(join.CameraAimAssistPresets),
        CameraSpline = EncodedPacket.Of(join.CameraSpline),
        CreativeContent = EncodedPacket.Of(CreativeContentBuilder.Build(creative, items)),
        TrimData = EncodedPacket.Of(join.TrimData),
        CraftingData = EncodedPacket.Of(CraftingDataBuilder.Build(recipes, items, brewing)),
        UnlockedRecipes = EncodedPacket.Of(InventoryProtocol.BuildInitiallyUnlockedRecipes(recipes)),
    };
}
