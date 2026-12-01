namespace Zenith.Gameplay.Inventory;

/// <summary>
/// The item names that code outside a data table needs to refer to. A name used in one place still lives here, so a typo
/// cannot hide in a system: <c>ItemNamesTests</c> checks every constant (and every name in the food, armour and tool
/// tables) against the item palette.
/// </summary>
static class ItemNames
{
    public const string Namespace = "minecraft:";

    public const string Air = "minecraft:air";
    public const string Wheat = "minecraft:wheat";
    public const string WheatSeeds = "minecraft:wheat_seeds";
    public const string Snowball = "minecraft:snowball";
    public const string Emerald = "minecraft:emerald";
    public const string Trident = "minecraft:trident";

    public const string Bucket = "minecraft:bucket";
    public const string WaterBucket = "minecraft:water_bucket";
    public const string LavaBucket = "minecraft:lava_bucket";
    public const string PowderSnowBucket = "minecraft:powder_snow_bucket";
    public const string MilkBucket = "minecraft:milk_bucket";
    public const string CodBucket = "minecraft:cod_bucket";

    public const string GlassBottle = "minecraft:glass_bottle";
    public const string Potion = "minecraft:potion";
    public const string SplashPotion = "minecraft:splash_potion";
    public const string LingeringPotion = "minecraft:lingering_potion";
    public const string Arrow = "minecraft:arrow";
    public const string Minecart = "minecraft:minecart";
    public const string Redstone = "minecraft:redstone";
    public const string RedstoneWire = "minecraft:redstone_wire";
    public const string BrewingStand = "minecraft:brewing_stand";
    public const string BlazePowder = "minecraft:blaze_powder";
    public const string NetherWart = "minecraft:nether_wart";
    public const string Gunpowder = "minecraft:gunpowder";
    public const string DragonBreath = "minecraft:dragon_breath";
    public const string GlisteringMelonSlice = "minecraft:glistering_melon_slice";

    /// <summary>The name without its namespace, or the name unchanged when it has none.</summary>
    public static ReadOnlySpan<char> Bare(string name) =>
        name.StartsWith(Namespace, StringComparison.Ordinal) ? name.AsSpan(Namespace.Length) : name;
}
