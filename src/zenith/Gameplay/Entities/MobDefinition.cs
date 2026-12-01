using System.Reflection;
using System.Text.Json;

using Zenith.Gameplay.Filters;
using Zenith.Gameplay.Loot;
using Zenith.Gameplay.Ports;
using Zenith.Gameplay.Survival;
using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// One <c>minecraft:damage_sensor</c> trigger in BDS terms: an optional cause gate (<c>"all"</c> or null matches every cause),
/// whether the hit still deals health damage, and the <c>on_damage</c> filter and event name.
/// </summary>
sealed record DamageSensorTrigger(string? Cause, bool DealsDamage, Filter Filter, string? Event = null)
{
    public bool MatchesCause(DamageCause cause) =>
        Cause is null or "all" || string.Equals(Cause, cause.BdsName(), StringComparison.Ordinal);
}

/// <summary>
/// What distinguishes one ECS actor species from another as plain data: its name (used in logs and loot messages; also the
/// <see cref="MobKind"/> clients are told it is), its
/// health, the loot table it rolls and the experience a kill gives. Target choice (ADR §228), movement (ADR §229) and the attacks
/// (ADR §224, §230) are pack data.
/// </summary>
sealed record MobDefinition(
    string Name, MobKind Kind, float MaxHealth, string LootTable, int KillExperience,
    int DeathAnimationTicks = MobDefinitions.DefaultDeathAnimationTicks,
    MeleeProfile? Melee = null,
    KnockbackProfile? Knockback = null,
    int KillExperienceMax = -1,
    IReadOnlySet<string>? Families = null,
    IReadOnlyList<DamageSensorTrigger>? DamageSensors = null,
    (float Width, float Height) CollisionBox = default,
    BreathProfile? Breathable = null,
    RangedAttackProfile? Ranged = null,
    TargetingProfile? Targeting = null,
    MovementProfile? Movement = null,
    HitKnockback? KnockbackRules = null,
    SwellProfile? Swell = null,
    NavigationProfile? Navigation = null,
    string Id = "",
    BabyForm? Baby = null,
    bool BurnsInDaylight = false)
{
    private static readonly IReadOnlySet<string> EmptyFamilies = new HashSet<string>(StringComparer.Ordinal);
    private static readonly IReadOnlyList<DamageSensorTrigger> EmptySensors = [];

    public IReadOnlySet<string> TypeFamilies => Families ?? EmptyFamilies;
    public IReadOnlyList<DamageSensorTrigger> Sensors => DamageSensors ?? EmptySensors;

    /// <summary>Points a kill gives: <see cref="KillExperience"/> alone, or a roll in [KillExperience, KillExperienceMax] (the pack rolls 1 to 3 for animals).</summary>
    public int RollKillExperience(Random random) =>
        KillExperienceMax > KillExperience ? random.Next(KillExperience, KillExperienceMax + 1) : KillExperience;

    /// <summary>The species' collision box (<c>collisionBox</c> in <c>mobs.json</c>, from the BDS entity's minecraft:collision_box, ADR §193).</summary>
    public (float Width, float Height) Dimensions => CollisionBox;

    /// <summary>
    /// What the species breathes (<c>breathable</c> in <c>mobs.json</c>, from minecraft:breathable, ADR §220); null when its entity has no
    /// such component, which means it does not breathe and never drowns (the iron golem).
    /// </summary>
    public BreathProfile? Breath => Breathable;
}

/// <summary>
/// The pack's <c>minecraft:behavior.ranged_attack</c> (ADR §224): ticks between shots, chosen within [min, max] by the target's distance
/// over the attack range, the same on the species' Hard form, and the range in blocks. The goal's movement (ADR §229): it backs away
/// from a target nearer than <see cref="RangeMin"/>, and holds its ground only with the target within <see cref="Range"/> and in sight
/// for at least <see cref="InSightTicks"/> ticks.
/// </summary>
sealed record RangedAttackProfile(
    int IntervalMinTicks, int IntervalMaxTicks, int HardIntervalMinTicks, int HardIntervalMaxTicks, float Range,
    float RangeMin = 0f, int InSightTicks = RangedAttackProfile.DefaultInSightTicks)
{
    /// <summary><c>target_in_sight_time</c>'s default, 1 s.</summary>
    public const int DefaultInSightTicks = 20;

    /// <summary>The interval for a target <paramref name="distance"/> away, as Falcon's RangedAttackGoal: lerped over the range, floored.</summary>
    public int IntervalTicks(float distance, bool hard)
    {
        var (min, max) = hard ? (HardIntervalMinTicks, HardIntervalMaxTicks) : (IntervalMinTicks, IntervalMaxTicks);
        var scale = Range > 0f ? distance / Range : 0f;
        return (int)MathF.Floor(min + (max - min) * scale);
    }
}

/// <summary>
/// The pack's <c>minecraft:behavior.nearest_attackable_target</c> as it applies to players (ADR §228), read as Falcon's
/// <c>NearestAttackableTargetGoal</c> reads it:
/// <list type="bullet">
/// <item><see cref="Range"/>: how far a chosen target is kept (<c>within_radius</c>, else <c>minecraft:follow_range</c>, 16 without one);</item>
/// <item><see cref="PlayerRange"/>: how far a player is chosen (the player entry's <c>max_dist</c>, else the range);</item>
/// <item><see cref="MustSee"/>: a player must be in sight to be chosen, and one unseen for more than <see cref="ForgetTicks"/> is dropped;</item>
/// <item><see cref="Reselect"/>: a mob with a target looks for a nearer one every <see cref="ScanInterval"/> ticks;</item>
/// <item><see cref="ScanInterval"/>: a mob without a target looks for one with a 1 in <see cref="ScanInterval"/> chance each tick.</item>
/// </list>
/// </summary>
sealed record TargetingProfile(float Range, float PlayerRange, bool MustSee, int ForgetTicks, bool Reselect, int ScanInterval)
{
    /// <summary>The farthest a target can be: a chosen one is within <see cref="PlayerRange"/>, a kept one within <see cref="Range"/>.</summary>
    public float MaxRange => MathF.Max(Range, PlayerRange);
}

/// <summary>
/// How a species walks (ADR §229): the pack's <c>minecraft:movement</c> (<see cref="Speed"/>), the <c>speed_multiplier</c> of the goal
/// that moves it (its chase, or a passive species' stroll), and <c>minecraft:follow_range</c> (how far a melee chaser follows its target,
/// as Falcon's <c>MeleeAttackGoal::canUse</c>).
/// </summary>
sealed record MovementProfile(float Speed, float SpeedMultiplier, float FollowRange)
{
    /// <summary>Blocks a tick on level ground: the goal's speed walked as Falcon's controls walk it (<see cref="GroundMobMovement.WalkStepPerTick"/>).</summary>
    public float StepPerTick => GroundMobMovement.WalkStepPerTick(Speed * SpeedMultiplier);
}

/// <summary>
/// The pack's <c>minecraft:breathable</c> (ADR §220): whether the body breathes air and water, and how many seconds its breath lasts.
/// A body that breathes water never drowns (zombies, skeletons); one that does not breathe air lives in water (fish).
/// </summary>
sealed record BreathProfile(bool BreathesAir, bool BreathesWater, int TotalSupplySeconds)
{
    /// <summary>The component's defaults, and a player's breath: air, not water, 15 seconds.</summary>
    public static readonly BreathProfile Default = new(true, false, 15);

    /// <summary>The breath in ticks.</summary>
    public int TotalSupplyTicks => TotalSupplySeconds * 20;
}

/// <summary>
/// A species' melee attack, the pack's <c>minecraft:behavior.melee_box_attack</c> with its <c>minecraft:attack</c> (ADR §230): damage
/// per hit (a roll up to <see cref="DamageMax"/> for a range), how far beyond its own box it reaches sideways, ticks between hits, and
/// the cone (degrees from where it looks) the target must be in.
/// </summary>
sealed record MeleeProfile(float Damage, float HorizontalReach, int CooldownTicks, float FieldOfView, float DamageMax = 0f, AttackEffect? Effect = null)
{
    /// <summary>One hit's damage: fixed, or a roll in [Damage, DamageMax] (the iron golem hits for 7 to 21).</summary>
    public float Roll(Random random) => DamageMax > Damage ? Damage + random.NextSingle() * (DamageMax - Damage) : Damage;
}

/// <summary>
/// The status effect a species' landed melee hit gives (ADR §234): <c>minecraft:attack</c>'s <c>effect_name</c>, its duration in ticks and
/// its amplifier (the husk's hunger).
/// </summary>
sealed record AttackEffect(Survival.EffectType Type, int DurationTicks, int Amplifier);

/// <summary>
/// The push a species' landed melee hit gives a player, the first preset of the pack's <c>minecraft:apply_knockback_rules</c> (ADR §230):
/// horizontal and vertical power, and the cap on the vertical speed.
/// </summary>
sealed record HitKnockback(float HorizontalPower, float VerticalPower, float VerticalCap)
{
    /// <summary>The upward speed it gives a body at rest: the vertical power, at most the cap (Falcon's <c>Actor::knockBack</c>).</summary>
    public float Lift => MathF.Min(VerticalPower, VerticalCap);
}

/// <summary>
/// The creeper's fuse (ADR §230): <c>minecraft:behavior.swell</c> starts it with the target nearer than <see cref="StartDistance"/> and
/// lets it run down with the target farther than <see cref="StopDistance"/> or out of sight; the <c>minecraft:explode</c> of its
/// exploding groups gives the fuse in ticks and the blast's power, plain and charged.
/// </summary>
sealed record SwellProfile(float StartDistance, float StopDistance, int FuseTicks, float Power, float ChargedPower);

/// <summary>
/// A species' baby form (ADR §233), from the component groups its spawn event adds: how often a new mob is one
/// (<see cref="Chance"/>, from <c>minecraft:entity_spawned</c>'s weights), its <c>minecraft:movement</c>, its collision box (already
/// scaled), its <c>minecraft:scale</c>, the experience its death gives, whether it drops the species' loot, and the ticks until it grows
/// up (<c>minecraft:ageable</c>; -1 when it never does).
/// </summary>
sealed record BabyForm(
    float Chance, float Speed, (float Width, float Height) CollisionBox, float Scale, int KillExperience, int KillExperienceMax, bool Drops,
    int GrowTicks)
{
    /// <summary>Whether the baby grows up into the adult.</summary>
    public bool GrowsUp => GrowTicks > 0;

    /// <summary>Points its death gives: fixed, or a roll in [KillExperience, KillExperienceMax].</summary>
    public int RollKillExperience(Random random) =>
        KillExperienceMax > KillExperience ? random.Next(KillExperience, KillExperienceMax + 1) : KillExperience;
}

/// <summary>
/// How a walking species finds its way (ADR §231), the pack's navigation component as Falcon's <c>PathOptions</c> reads it: whether it
/// climbs walls (<c>navigation.climb</c>), what it keeps away from (water, the sun, damaging blocks), whether it paths over water or
/// swims, what it may do with doors, whether it may step up, the deepest drop it takes, and its <c>preferred_path</c> costs.
/// </summary>
sealed record NavigationProfile(
    bool Climbs, bool AvoidWater, bool AvoidSun, bool AvoidDamageBlocks, bool CanPathOverWater, bool SwimsThroughWater,
    bool CanPassDoors, bool CanOpenDoors, bool CanBreakDoors, bool CanJump, int MaxFallBlocks, PreferredPath? Preferred = null)
{
    /// <summary>A plain walker: Falcon's defaults (doors passable, steps allowed, drops of up to three blocks).</summary>
    public static readonly NavigationProfile Walker = new(false, false, false, false, false, false, true, false, false, true, 3);
}

/// <summary>
/// The pack's <c>minecraft:preferred_path</c> (ADR §231): what stepping onto each listed block costs, in blocks of walk, the cost of
/// any other block, and of a step up.
/// </summary>
sealed record PreferredPath(float DefaultBlockCost, float JumpCost, IReadOnlyDictionary<string, float> BlockCosts);

/// <summary>
/// The horizontal push a landed hit gives a species: initial speed in blocks/tick (scaled down by <paramref name="Resistance"/>),
/// the per-tick multiplier it fades by, and the resistance (0 none, 1 immune).
/// </summary>
sealed record KnockbackProfile(float Strength, float DecayPerTick, float Resistance)
{
    /// <summary>Initial push speed after resistance; zero means the hit does not move the actor.</summary>
    public float EffectiveStrength => Strength * (1f - Resistance);
}

/// <summary>
/// The species definitions, loaded from the embedded <c>data/mobs.json</c> so a balance change is an edit to a data file
/// and not to a system. The file is hand-authored (vanilla parity as the original systems documented it), not generated
/// from a BDS capture. Loading validates every entry and fails loudly, so a typo cannot become a silent zero.
/// </summary>
static class MobDefinitions
{
    public const string ResourceName = "mobs.json";

    /// <summary>The client's death animation (tip over, red tint, then the poof) runs 20 ticks; the corpse must outlive it.</summary>
    public const int DefaultDeathAnimationTicks = 20;

    private static readonly string KnownKinds = string.Join(", ", Enum.GetNames<MobKind>());

    private static readonly Lazy<IReadOnlyDictionary<string, MobDefinition>> Loaded = new(Load);

    public static IReadOnlyCollection<MobDefinition> All => Loaded.Value.Values.ToArray();

    /// <summary>Boot validation against the same item palette the species constructors will receive.</summary>
    public static void ValidateLoot(ItemPalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        foreach (var definition in Loaded.Value.Values)
            if (!LootTables.Contains(definition.LootTable))
                throw new InvalidDataException($"{ResourceName}: '{definition.Name}' references unknown loot table '{definition.LootTable}'.");
        LootTables.ValidateItems(palette);
    }

    public static MobDefinition Get(string name) =>
        Loaded.Value.TryGetValue(name, out var definition)
            ? definition
            : throw new KeyNotFoundException($"No mob definition named '{name}' in {ResourceName}.");

    public static MobDefinition Zombie => Get("Zombie");
    public static MobDefinition Cow => Get("Cow");
    public static MobDefinition Creeper => Get("Creeper");
    public static MobDefinition Spider => Get("Spider");
    public static MobDefinition Skeleton => Get("Skeleton");
    public static MobDefinition Golem => Get("Golem");
    public static MobDefinition Enderman => Get("Enderman");
    public static MobDefinition Fish => Get("Fish");
    public static MobDefinition Minecart => Get("Minecart");
    public static MobDefinition Bat => Get("Bat");
    public static MobDefinition Villager => Get("Villager");
    public static MobDefinition Husk => Get("Husk");
    public static MobDefinition Stray => Get("Stray");

    internal static IReadOnlyDictionary<string, MobDefinition> Parse(Stream json, FilterRegistry? filterRegistry = null)
    {
        using var doc = JsonDocument.Parse(json);
        var filterParser = new FilterParser(filterRegistry ?? FilterRegistry.Default);
        var byName = new Dictionary<string, MobDefinition>(StringComparer.Ordinal);
        foreach (var entry in doc.RootElement.GetProperty("mobs").EnumerateArray())
        {
            var name = entry.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException($"{ResourceName}: a mob has no name.");
            // The species name is also its wire kind: a name with no MobKind cannot be announced to clients, so it is a data error now.
            if (!Enum.TryParse<MobKind>(name, out var kind)) throw new InvalidDataException($"{ResourceName}: '{name}' is not a known mob kind ({KnownKinds}).");
            var health = entry.GetProperty("maxHealth").GetSingle();
            if (!float.IsFinite(health) || health <= 0f) throw new InvalidDataException($"{ResourceName}: '{name}' has maxHealth {health}; it must be positive.");
            var loot = entry.GetProperty("lootTable").GetString();
            if (string.IsNullOrWhiteSpace(loot)) throw new InvalidDataException($"{ResourceName}: '{name}' has no lootTable.");
            var xp = entry.GetProperty("killExperience").GetInt32();
            if (xp < 0) throw new InvalidDataException($"{ResourceName}: '{name}' has negative killExperience {xp}.");
            var xpMax = entry.TryGetProperty("killExperienceMax", out var xpMaxElement) ? xpMaxElement.GetInt32() : -1;
            if (xpMax != -1 && xpMax < xp) throw new InvalidDataException($"{ResourceName}: '{name}' killExperienceMax {xpMax} is below killExperience {xp}.");
            var deathTicks = entry.TryGetProperty("deathAnimationTicks", out var deathElement) ? deathElement.GetInt32() : DefaultDeathAnimationTicks;
            if (deathTicks < 0) throw new InvalidDataException($"{ResourceName}: '{name}' has negative deathAnimationTicks {deathTicks}.");
            var melee = entry.TryGetProperty("melee", out var meleeElement) ? ParseMelee(name, meleeElement) : null;
            var knockback = entry.TryGetProperty("knockback", out var knockbackElement) ? ParseKnockback(name, knockbackElement) : null;
            var families = entry.TryGetProperty("families", out var familiesElement) ? ParseFamilies(name, familiesElement) : null;
            var sensors = entry.TryGetProperty("damageSensor", out var sensorElement) ? ParseDamageSensors(name, sensorElement, filterParser) : null;
            var box = ParseCollisionBox(name, entry);
            var breath = ParseBreathable(name, entry);
            var ranged = entry.TryGetProperty("rangedAttack", out var rangedElement) ? ParseRanged(name, rangedElement) : null;
            var targeting = entry.TryGetProperty("targeting", out var targetingElement) ? ParseTargeting(name, targetingElement) : null;
            var movement = entry.TryGetProperty("movement", out var movementElement) ? ParseMovement(name, movementElement) : null;
            var rules = entry.TryGetProperty("knockbackRules", out var rulesElement) ? ParseKnockbackRules(name, rulesElement) : null;
            var swell = entry.TryGetProperty("swell", out var swellElement) ? ParseSwell(name, swellElement) : null;
            var navigation = entry.TryGetProperty("navigation", out var navigationElement) ? ParseNavigation(name, navigationElement) : null;
            // The name /summon and the type= selector use (ADR §232); a row without one goes by its name in lower case.
            var id = entry.TryGetProperty("id", out var idElement) ? idElement.GetString() : name.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(id) || id != id.ToLowerInvariant())
                throw new InvalidDataException($"{ResourceName}: '{name}' needs a lower-case id (the name /summon uses).");
            if (byName.Values.Any(other => other.Id == id)) throw new InvalidDataException($"{ResourceName}: the id '{id}' is used twice.");
            var baby = entry.TryGetProperty("baby", out var babyElement) ? ParseBaby(name, babyElement) : null;
            var burns = entry.TryGetProperty("burnsInDaylight", out var burnsElement) && burnsElement.GetBoolean();
            if (!byName.TryAdd(name, new MobDefinition(name, kind, health, loot, xp, deathTicks, melee, knockback, xpMax, families, sensors, box, breath,
                    ranged, targeting, movement, rules, swell, navigation, id, baby, burns)))
                throw new InvalidDataException($"{ResourceName}: '{name}' is defined twice.");
        }

        return byName;
    }

    private static (float Width, float Height) ParseCollisionBox(string name, JsonElement entry)
    {
        if (!entry.TryGetProperty("collisionBox", out var box)) throw new InvalidDataException($"{ResourceName}: '{name}' has no collisionBox.");
        var width = box.GetProperty("width").GetSingle();
        var height = box.GetProperty("height").GetSingle();
        if (!(width > 0f) || !(height > 0f)) throw new InvalidDataException($"{ResourceName}: '{name}' collisionBox must be positive.");
        return (width, height);
    }

    private static RangedAttackProfile ParseRanged(string name, JsonElement element)
    {
        int Ticks(string field) => element.GetProperty(field).GetInt32();
        var profile = new RangedAttackProfile(Ticks("intervalMinTicks"), Ticks("intervalMaxTicks"), Ticks("hardIntervalMinTicks"),
            Ticks("hardIntervalMaxTicks"), element.GetProperty("range").GetSingle(), element.GetProperty("rangeMin").GetSingle(), Ticks("inSightTicks"));
        if (profile.IntervalMinTicks <= 0 || profile.IntervalMaxTicks < profile.IntervalMinTicks || profile.HardIntervalMinTicks <= 0 ||
            profile.HardIntervalMaxTicks < profile.HardIntervalMinTicks || !(profile.Range > 0f) || !(profile.RangeMin >= 0f) ||
            profile.RangeMin > profile.Range || profile.InSightTicks < 0)
            throw new InvalidDataException($"{ResourceName}: '{name}' has an impossible rangedAttack {profile}.");
        return profile;
    }

    private static MovementProfile ParseMovement(string name, JsonElement element)
    {
        var profile = new MovementProfile(element.GetProperty("speed").GetSingle(), element.GetProperty("speedMultiplier").GetSingle(),
            element.GetProperty("followRange").GetSingle());
        if (!(profile.Speed > 0f) || !float.IsFinite(profile.Speed) || !(profile.SpeedMultiplier > 0f) || !float.IsFinite(profile.SpeedMultiplier) ||
            !(profile.FollowRange > 0f) || !float.IsFinite(profile.FollowRange))
            throw new InvalidDataException($"{ResourceName}: '{name}' has an impossible movement {profile}.");
        return profile;
    }

    private static TargetingProfile ParseTargeting(string name, JsonElement element)
    {
        var profile = new TargetingProfile(element.GetProperty("range").GetSingle(), element.GetProperty("playerRange").GetSingle(),
            element.GetProperty("mustSee").GetBoolean(), element.GetProperty("forgetTicks").GetInt32(), element.GetProperty("reselect").GetBoolean(),
            element.GetProperty("scanInterval").GetInt32());
        if (!(profile.Range > 0f) || !(profile.PlayerRange > 0f) || !float.IsFinite(profile.MaxRange) || profile.ForgetTicks < 0 || profile.ScanInterval < 0)
            throw new InvalidDataException($"{ResourceName}: '{name}' has an impossible targeting {profile}.");
        return profile;
    }

    private static BreathProfile? ParseBreathable(string name, JsonElement entry)
    {
        if (!entry.TryGetProperty("breathable", out var breath)) return null; // the entity does not breathe
        var supply = breath.GetProperty("totalSupply").GetInt32();
        if (supply <= 0) throw new InvalidDataException($"{ResourceName}: '{name}' breathable totalSupply {supply} must be positive.");
        return new BreathProfile(breath.GetProperty("breathesAir").GetBoolean(), breath.GetProperty("breathesWater").GetBoolean(), supply);
    }

    private static IReadOnlySet<string> ParseFamilies(string name, JsonElement element)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in element.EnumerateArray())
        {
            var tag = item.GetString();
            if (string.IsNullOrWhiteSpace(tag)) throw new InvalidDataException($"{ResourceName}: '{name}' has an empty family tag.");
            set.Add(tag);
        }

        return set;
    }

    private static IReadOnlyList<DamageSensorTrigger> ParseDamageSensors(string name, JsonElement element, FilterParser parser)
    {
        var list = new List<DamageSensorTrigger>();
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            var where = $"{ResourceName}: {name}.damageSensor[{index++}]";
            var cause = item.TryGetProperty("cause", out var causeNode) ? causeNode.GetString() : null;
            var dealsDamage = !item.TryGetProperty("dealsDamage", out var dealsNode) || ParseDealsDamage(where, dealsNode);
            var filter = Filter.Always;
            string? eventName = null;
            if (item.TryGetProperty("onDamage", out var onDamage))
            {
                if (onDamage.TryGetProperty("filters", out var filtersNode))
                    filter = parser.Parse(filtersNode, $"{where}.onDamage.filters");
                if (onDamage.TryGetProperty("event", out var eventNode))
                    eventName = eventNode.GetString();
            }

            list.Add(new DamageSensorTrigger(cause, dealsDamage, filter, eventName));
        }

        return list;
    }

    private static bool ParseDealsDamage(string where, JsonElement node) => node.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => node.GetString() switch
        {
            "yes" => true,
            "no" => false,
            var other => throw new InvalidDataException($"{where}: dealsDamage '{other}' must be true, false, 'yes', or 'no'.")
        },
        _ => throw new InvalidDataException($"{where}: dealsDamage must be a boolean or 'yes'/'no'.")
    };

    private static MeleeProfile ParseMelee(string name, JsonElement element)
    {
        var damage = element.GetProperty("damage").GetSingle();
        var reach = element.GetProperty("horizontalReach").GetSingle();
        var cooldown = element.GetProperty("cooldownTicks").GetInt32();
        var fov = element.GetProperty("fieldOfView").GetSingle();
        if (!float.IsFinite(damage) || damage <= 0f) throw new InvalidDataException($"{ResourceName}: '{name}' melee damage {damage} must be positive.");
        if (!float.IsFinite(reach) || reach < 0f) throw new InvalidDataException($"{ResourceName}: '{name}' melee horizontalReach {reach} must not be negative.");
        if (cooldown <= 0) throw new InvalidDataException($"{ResourceName}: '{name}' melee cooldownTicks {cooldown} must be positive.");
        if (!(fov > 0f) || fov > 360f) throw new InvalidDataException($"{ResourceName}: '{name}' melee fieldOfView {fov} must be in (0, 360].");
        var max = element.TryGetProperty("damageMax", out var maxElement) ? maxElement.GetSingle() : 0f;
        if (max != 0f && (!float.IsFinite(max) || max < damage)) throw new InvalidDataException($"{ResourceName}: '{name}' melee damageMax {max} is below damage {damage}.");
        AttackEffect? effect = null;
        if (element.TryGetProperty("effect", out var effectElement))
        {
            var effectName = effectElement.GetProperty("name").GetString() ?? "";
            if (!Enum.TryParse<Survival.EffectType>(effectName.Replace("_", ""), ignoreCase: true, out var type))
                throw new InvalidDataException($"{ResourceName}: '{name}' melee effect '{effectName}' is not an effect Zenith knows.");
            effect = new AttackEffect(type, effectElement.GetProperty("durationTicks").GetInt32(), effectElement.GetProperty("amplifier").GetInt32());
            if (effect.DurationTicks <= 0 || effect.Amplifier < 0) throw new InvalidDataException($"{ResourceName}: '{name}' has an impossible melee effect {effect}.");
        }
        return new MeleeProfile(damage, reach, cooldown, fov, max, effect);
    }

    private static HitKnockback ParseKnockbackRules(string name, JsonElement element)
    {
        var rules = new HitKnockback(element.GetProperty("horizontalPower").GetSingle(), element.GetProperty("verticalPower").GetSingle(),
            element.GetProperty("verticalCap").GetSingle());
        if (!(rules.HorizontalPower >= 0f) || !(rules.VerticalPower >= 0f) || !(rules.VerticalCap >= 0f) ||
            !float.IsFinite(rules.HorizontalPower + rules.VerticalPower + rules.VerticalCap))
            throw new InvalidDataException($"{ResourceName}: '{name}' has an impossible knockbackRules {rules}.");
        return rules;
    }

    private static BabyForm ParseBaby(string name, JsonElement element)
    {
        var box = element.GetProperty("collisionBox");
        var baby = new BabyForm(element.GetProperty("chance").GetSingle(), element.GetProperty("speed").GetSingle(),
            (box.GetProperty("width").GetSingle(), box.GetProperty("height").GetSingle()), element.GetProperty("scale").GetSingle(),
            element.GetProperty("killExperience").GetInt32(),
            element.TryGetProperty("killExperienceMax", out var max) ? max.GetInt32() : -1,
            element.GetProperty("drops").GetBoolean(), element.GetProperty("growTicks").GetInt32());
        if (!(baby.Chance is > 0f and <= 1f) || !(baby.Speed > 0f) || !(baby.CollisionBox.Width > 0f) || !(baby.CollisionBox.Height > 0f) ||
            !(baby.Scale > 0f) || baby.KillExperience < 0 || baby.GrowTicks < -1 || baby.GrowTicks == 0)
            throw new InvalidDataException($"{ResourceName}: '{name}' has an impossible baby {baby}.");
        return baby;
    }

    private static NavigationProfile ParseNavigation(string name, JsonElement element)
    {
        bool Flag(string field) => element.GetProperty(field).GetBoolean();
        PreferredPath? preferred = null;
        if (element.TryGetProperty("preferredPath", out var path))
        {
            var costs = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var block in path.GetProperty("blockCosts").EnumerateObject()) costs[block.Name] = block.Value.GetSingle();
            preferred = new PreferredPath(path.GetProperty("defaultBlockCost").GetSingle(), path.GetProperty("jumpCost").GetSingle(), costs);
            if (preferred.DefaultBlockCost < 0f || preferred.JumpCost < 0f || costs.Values.Any(c => c < 0f))
                throw new InvalidDataException($"{ResourceName}: '{name}' has a negative preferredPath cost.");
        }

        var profile = new NavigationProfile(Flag("climbs"), Flag("avoidWater"), Flag("avoidSun"), Flag("avoidDamageBlocks"), Flag("canPathOverWater"),
            Flag("swims"), Flag("canPassDoors"), Flag("canOpenDoors"), Flag("canBreakDoors"), Flag("canJump"),
            element.GetProperty("maxFallBlocks").GetInt32(), preferred);
        if (profile.MaxFallBlocks < 0) throw new InvalidDataException($"{ResourceName}: '{name}' navigation maxFallBlocks must not be negative.");
        return profile;
    }

    private static SwellProfile ParseSwell(string name, JsonElement element)
    {
        var swell = new SwellProfile(element.GetProperty("startDistance").GetSingle(), element.GetProperty("stopDistance").GetSingle(),
            element.GetProperty("fuseTicks").GetInt32(), element.GetProperty("power").GetSingle(), element.GetProperty("chargedPower").GetSingle());
        if (!(swell.StartDistance > 0f) || swell.StopDistance < swell.StartDistance || swell.FuseTicks <= 0 || !(swell.Power > 0f) || !(swell.ChargedPower > 0f))
            throw new InvalidDataException($"{ResourceName}: '{name}' has an impossible swell {swell}.");
        return swell;
    }

    private static KnockbackProfile ParseKnockback(string name, JsonElement element)
    {
        var strength = element.GetProperty("strength").GetSingle();
        var decay = element.GetProperty("decayPerTick").GetSingle();
        var resistance = element.GetProperty("resistance").GetSingle();
        if (!float.IsFinite(strength) || strength <= 0f) throw new InvalidDataException($"{ResourceName}: '{name}' knockback strength {strength} must be positive.");
        if (!float.IsFinite(decay) || decay <= 0f || decay >= 1f) throw new InvalidDataException($"{ResourceName}: '{name}' knockback decayPerTick {decay} must be in (0, 1).");
        if (!float.IsFinite(resistance) || resistance < 0f || resistance > 1f) throw new InvalidDataException($"{ResourceName}: '{name}' knockback resistance {resistance} must be in [0, 1].");
        return new KnockbackProfile(strength, decay, resistance);
    }

    private static IReadOnlyDictionary<string, MobDefinition> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' not found.");
        return Parse(stream);
    }
}
