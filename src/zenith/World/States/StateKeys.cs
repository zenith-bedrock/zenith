namespace Zenith.World;

enum Axis : byte { X, Y, Z }

enum VerticalHalf : byte { Bottom, Top }

enum TorchFacing : byte { Unknown, West, East, North, South, Top }

enum WallConnection : byte { None, Short, Tall }

/// <summary>Which way a nether portal block faces: along x or along z (ADR §303).</summary>
enum PortalAxis : byte { Unknown, X, Z }

/// <summary>Where a lever is mounted and which way it lies (ADR §407): on a floor or ceiling along an axis, or on a wall facing out.</summary>
enum LeverDirection : byte { DownEastWest, East, West, South, North, UpNorthSouth, UpEastWest, DownNorthSouth }

/// <summary>
/// Every block-state property the server reads or writes, with the Bedrock wire spelling of its values. This is the
/// single place that knows property names; shapes use the typed fields.
/// </summary>
static class StateKeys
{
    // Facings. Stairs and trapdoors encode a direction as an int: east 0, west 1, south 2, north 3 (enum order N,E,S,W).
    public static readonly EnumKey<Cardinal> CardinalDirection = new("minecraft:cardinal_direction", "north", "east", "south", "west");
    public static readonly EnumKey<Cardinal> StairFacing = new("weirdo_direction", "3", "0", "2", "1");
    public static readonly EnumKey<Cardinal> TrapdoorFacing = new("direction", "3", "0", "2", "1");
    public static readonly EnumKey<TorchFacing> TorchFacing = new("torch_facing_direction", "unknown", "west", "east", "north", "south", "top");
    public static readonly EnumKey<Axis> PillarAxis = new("pillar_axis", "x", "y", "z");
    public static readonly EnumKey<VerticalHalf> VerticalHalf = new("minecraft:vertical_half", "bottom", "top");

    // Walls: one connection per side, indexed by <see cref="Cardinal"/>.
    public static readonly EnumKey<WallConnection>[] WallConnections =
    [
        new("wall_connection_type_north", "none", "short", "tall"),
        new("wall_connection_type_east", "none", "short", "tall"),
        new("wall_connection_type_south", "none", "short", "tall"),
        new("wall_connection_type_west", "none", "short", "tall")
    ];

    public static readonly BitKey WallPost = new("wall_post_bit");
    public static readonly BitKey Open = new("open_bit");
    public static readonly BitKey UpperBlock = new("upper_block_bit");
    public static readonly BitKey DoorHinge = new("door_hinge_bit");
    public static readonly BitKey UpsideDown = new("upside_down_bit");
    public static readonly BitKey InWall = new("in_wall_bit");
    public static readonly BitKey Age = new("age_bit");
    /// <summary>Water level: 0 is a source, 1..7 flows thinner with distance, +8 marks water that is falling.</summary>
    public static readonly IntKey LiquidDepth = new("liquid_depth", 16);
    /// <summary>Fire's age, 0..15: it burns out as it ages.</summary>
    public static readonly IntKey FireAge = new("age", 16);
    public static readonly BitKey Persistent = new("persistent_bit");
    /// <summary>Farmland moisture, 0 (dry) to 7 (saturated).</summary>
    public static readonly IntKey MoisturizedAmount = new("moisturized_amount", 8);
    /// <summary>Crop growth stage, 0 (freshly planted) to 7 (mature).</summary>
    public static readonly IntKey CropGrowth = new("growth", 8);
    /// <summary>Snow layer thickness, 0 (1 layer) to 7 (full 8 layers).</summary>
    public static readonly IntKey SnowHeight = new("height", 8);
    public static readonly BitKey SnowCovered = new("covered_bit");
    /// <summary>A campfire that was put out (ADR §188).</summary>
    public static readonly BitKey Extinguished = new("extinguished");
    /// <summary>A rail's shape, 0..9 (ADR §404): straight, ascending toward a side, or curved; the powered rails use 0..5.</summary>
    public static readonly IntKey RailDirection = new("rail_direction", 10);
    /// <summary>A powered, detector or activator rail's power (ADR §404).</summary>
    public static readonly BitKey RailData = new("rail_data_bit");

    // Redstone (ADR §407).
    /// <summary>Redstone dust's signal, 0..15.</summary>
    public static readonly IntKey RedstoneSignal = new("redstone_signal", 16);
    public static readonly EnumKey<LeverDirection> LeverDirection = new("lever_direction",
        "down_east_west", "east", "west", "south", "north", "up_north_south", "up_east_west", "down_north_south");
    /// <summary>The way a button faces out of its support: 0 down, 1 up, 2 north, 3 south, 4 west, 5 east (Bedrock's facing_direction).</summary>
    public static readonly IntKey FacingDirection = new("facing_direction", 6);
    public static readonly BitKey ButtonPressed = new("button_pressed_bit");
    public static readonly BitKey BrewingStandSlotA = new("brewing_stand_slot_a_bit");
    public static readonly BitKey BrewingStandSlotB = new("brewing_stand_slot_b_bit");
    public static readonly BitKey BrewingStandSlotC = new("brewing_stand_slot_c_bit");
    /// <summary>Bedrock that keeps a fire burning on it: the End spikes' crystal bases (ADR §302).</summary>
    public static readonly BitKey Infiniburn = new("infiniburn_bit");
    public static readonly EnumKey<PortalAxis> PortalAxis = new("portal_axis", "unknown", "x", "z");

    // Recognised for classification only.
    public static readonly PresenceKey StairCorner = new("minecraft:corner");
    public static readonly PresenceKey Deprecated = new("deprecated");
}
