using Zenith.Gameplay.Inventory;
using Zenith.World;

namespace Zenith.Gameplay.WorldInteraction.Fluids;

/// <summary>
/// A bucket holding a block (and optionally a live mob): what the item is, the block it pours out, the liquid that block is
/// (if any), whether scooping that block yields this bucket, and which species (if any) pouring releases.
/// </summary>
readonly record struct FilledBucket(StackId Item, int Block, FluidType Fluid, bool Scoopable = true, string? SpawnSpecies = null);

/// <summary>The bucket items the server knows how to use, resolved once against the item palette and block catalog.</summary>
sealed class BucketItems
{
    private readonly FilledBucket[] _filled;
    private readonly StackId _flintAndSteel;

    public BucketItems(ItemPalette palette)
    {
        Empty = StackId.FromItem(palette.Require(ItemNames.Bucket));
        _flintAndSteel = StackId.FromItem(palette.Require("minecraft:flint_and_steel"));

        Water = new FilledBucket(StackId.FromItem(palette.Require(ItemNames.WaterBucket)), Blocks.Water, FluidType.Water);
        Cod = new FilledBucket(StackId.FromItem(palette.Require(ItemNames.CodBucket)), Blocks.Water, FluidType.Water, Scoopable: false, SpawnSpecies: "fish");
        _filled =
        [
            Water,
            new FilledBucket(StackId.FromItem(palette.Require(ItemNames.LavaBucket)), Blocks.Lava, FluidType.Lava),
            new FilledBucket(StackId.FromItem(palette.Require(ItemNames.PowderSnowBucket)), Blocks.PowderSnow, FluidType.None),
            Cod
        ];
    }

    public StackId Empty { get; }

    /// <summary>The water bucket, which other systems (fish, scooping) treat specially.</summary>
    public FilledBucket Water { get; }

    /// <summary>The cod bucket: pours water and spawns a live fish, never yielded when scooping plain water.</summary>
    public FilledBucket Cod { get; }

    /// <summary>Flint and steel rides the same use-on-block path as the buckets; any wear on the stack is still the item.</summary>
    public bool IsFlintAndSteel(StackId id) => id.IsItem && id.Value == _flintAndSteel.Value;

    public bool IsBucket(StackId id) => id == Empty || TryGetFilled(id, out _);

    /// <summary>The filled bucket an item is.</summary>
    public bool TryGetFilled(StackId item, out FilledBucket bucket)
    {
        foreach (var filled in _filled)
            if (filled.Item == item)
            {
                bucket = filled;
                return true;
            }

        bucket = default;
        return false;
    }

    /// <summary>The filled bucket an empty one becomes on scooping this block (water and lava only at depth 0: sources).</summary>
    public bool TryGetScooped(int block, out FilledBucket bucket)
    {
        foreach (var filled in _filled)
            if (filled.Scoopable && filled.Block == block)
            {
                bucket = filled;
                return true;
            }

        bucket = default;
        return false;
    }
}
