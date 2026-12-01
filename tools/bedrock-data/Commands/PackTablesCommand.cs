using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Spectre.Console;
using Spectre.Console.Cli;
using Zenith.BedrockData.Recipes;
using Zenith.Gameplay.Entities;

namespace Zenith.BedrockData.Commands;

/// <summary>
/// Regenerates the pack-owned parts of <c>mobs.json</c>, <c>loot_tables.json</c>, <c>spawns.json</c> and <c>biome_tags.json</c> from a
/// stock BDS install's behaviour packs (ADR §187). What the server decides stays in those files and is read back: which species exist and
/// which BDS entity and component groups each one is, which goals and groups their behaviour comes from, knockback push and death animation, which species spawn
/// naturally and the spawn categories, which biomes Zenith generates. Everything the pack states is rewritten from the pack, with the
/// rewrites listed in each file's note, so <c>refresh --check</c> fails when a hand edit or a new BDS version makes them differ.
/// </summary>
internal sealed partial class PackTablesCommand : Command<PackTablesCommand.Settings>
{
    public const string MobsFile = "mobs.json";
    public const string LootFile = "loot_tables.json";
    public const string SpawnsFile = "spawns.json";
    public const string BiomesFile = "biome_tags.json";

    private static readonly JsonDocumentOptions PackJson = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<bds-root>")]
        [Description("The stock BDS install (bds-reference/bds).")]
        public required string BdsRoot { get; init; }

        [CommandArgument(1, "<data>")]
        [Description("src/zenith/data")]
        public required string Data { get; init; }
    }

    public override int Execute(CommandContext context, Settings s)
    {
        var entities = Load(s.BdsRoot, "entities");
        var loot = Load(s.BdsRoot, "loot_tables/entities");
        var spawnRules = Load(s.BdsRoot, "spawn_rules");
        var biomeFiles = Load(s.BdsRoot, "biomes");
        var report = new List<string>();

        var biomes = Biomes(Read(s.Data, BiomesFile), biomeFiles);
        var (mobs, tableSources) = Mobs(Read(s.Data, MobsFile), entities, report);
        var projectiles = Projectiles(Read(s.Data, ProjectilesFile), entities);
        var tables = LootTables(Read(s.Data, LootFile), tableSources, loot, report);
        var spawns = Spawns(Read(s.Data, SpawnsFile), spawnRules, biomes, report);

        WriteRows(Path.Combine(s.Data, BiomesFile), BiomesNote, "biomes", biomes, null);
        WriteRows(Path.Combine(s.Data, MobsFile), MobsNote, "mobs", mobs, null);
        WriteRows(Path.Combine(s.Data, ProjectilesFile), ProjectilesNote, "projectiles", projectiles, null);
        WriteLoot(Path.Combine(s.Data, LootFile), tables);
        WriteRows(Path.Combine(s.Data, SpawnsFile), SpawnsNote, "spawns", spawns.Rows, ("categories", spawns.Categories));

        foreach (var line in report) AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"  {line}");
        AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture,
            $"{mobs.Count} species, {projectiles.Count} projectiles, {tables.Count} loot tables, {spawns.Rows.Count} spawn rows, {biomes.Count} biomes. Run `bedrock-data manifest` next.");
        return 0;
    }

    // ---- biomes ------------------------------------------------------------------------------------------------------------------

    private const string BiomesNote =
        "The biomes Zenith generates (kind, id: Zenith's choice; Zenith's 'Hills' is the pack's extreme_hills) with their tags and climate " +
        "from the BDS behaviour packs (minecraft:tags; minecraft:climate temperature, downfall, snow_accumulation as [min, max]). " +
        "Built by `bedrock-data pack-tables` (ADR 187).";

    private static List<JsonObject> Biomes(JsonObject current, Dictionary<string, JsonObject> files)
    {
        var rows = new List<JsonObject>();
        foreach (var row in current["biomes"]!.AsArray().Select(r => r!.AsObject()))
        {
            var id = (string)row["id"]!;
            var components = Require(files, id + ".biome.json")["minecraft:biome"]!["components"]!;
            var climate = components["minecraft:climate"]!;
            rows.Add(new JsonObject
            {
                ["kind"] = (string)row["kind"]!,
                ["id"] = id,
                ["tags"] = components["minecraft:tags"]!["tags"]!.DeepClone(),
                ["temperature"] = (double)climate["temperature"]!,
                ["downfall"] = (double)climate["downfall"]!,
                ["snowAccumulation"] = climate["snow_accumulation"]!.DeepClone(),
            });
        }
        return rows;
    }

    // ---- mobs --------------------------------------------------------------------------------------------------------------------

    private const string MobsNote =
        "Species data. Zenith's choices: name, id (the name /summon, the type= selector and spawns.json use, ADR 232), entity and groups (the BDS entity file and the component groups that make the species' " +
        "default form, merged over its components in that order), whether it has a melee attack, its goal and the group it lives in, " +
        "the knockback push (strength in blocks/tick, decayPerTick), deathAnimationTicks (how long the corpse stays so the client " +
        "plays its death animation; default 20, 0 = removed at once), and lootTable for a species with no entity. From the pack " +
        "(`bedrock-data pack-tables`, ADR 187): maxHealth (minecraft:health max), families (minecraft:type_family), melee damage " +
        "(minecraft:attack; a range gives damage and damageMax), melee cooldownTicks, horizontalReach and fieldOfView " +
        "(behavior.melee_box_attack cooldown_time in ticks, 1 s by default, horizontal_reach, 0.8 by default, melee_fov, 90 by default; ADR 230), " +
        "melee effect (minecraft:attack effect_name, effect_duration in ticks, effect_amplifier; ADR 234), burnsInDaylight (minecraft:burns_in_daylight; ADR 234), " +
        "knockbackRules (the first minecraft:apply_knockback_rules preset: horizontal and vertical power, vertical cap; ADR 230), swell " +
        "(behavior.swell start and stop distances, and the minecraft:explode of the exploding and charged_exploding groups: fuse in ticks, power; ADR 230), " +
        "baby (ADR 233; which species have one, the groups that make it and the group that marks it are Zenith's: chance from " +
        "minecraft:entity_spawned's weights, speed, collision box times scale, scale, experience, whether it drops the loot, growTicks from " +
        "minecraft:ageable's duration, -1 when it never grows up), " +
        "navigation (ADR 231; which species path is Zenith's: the first of navigation.walk, generic and climb, its flags with their defaults, " +
        "the open-door and break-door annotations, behavior.flee_sun as avoidSun, and minecraft:preferred_path's costs and fall limit, 3 by default), knockback resistance (minecraft:knockback_resistance), lootTable " +
        "(minecraft:loot), killExperience (minecraft:experience_reward on_death; the equipment bonus is 0 because Zenith mobs carry no " +
        "equipment), collisionBox (minecraft:collision_box width and height, ADR 193), breathable (minecraft:breathable: breathesAir, breathesWater, totalSupply in seconds, ADR 220), rangedAttack " +
        "(minecraft:behavior.ranged_attack, ADR 224; hardGroup is Zenith's), targeting (minecraft:behavior.nearest_attackable_target, ADR 228; " +
        "which species have it and the group it lives in are Zenith's: range is within_radius, else minecraft:follow_range, 16 without one; " +
        "playerRange and mustSee are the player entry's max_dist and must_see; forgetTicks is must_see_forget_duration in ticks; reselect is " +
        "reselect_targets; scanInterval is scan_interval), movement (ADR 229; which species have it, the goal that moves them and the group it " +
        "lives in are Zenith's: speed is minecraft:movement, speedMultiplier is that goal's speed_multiplier, 1 by default, followRange is " +
        "minecraft:follow_range, 16 without one), rangedAttack rangeMin and inSightTicks (attack_range min, else attack_radius_min; " +
        "target_in_sight_time in ticks, 1 s by default; ADR 229), damageSensor (minecraft:damage_sensor triggers whose event " +
        "the server handles, or that have none). The minecart has no BDS entity row: its collisionBox is the vanilla pack's minecart entity's.";

    private static (List<JsonObject> Rows, Dictionary<string, string?> TableSources) Mobs(
        JsonObject current, Dictionary<string, JsonObject> entities, List<string> report)
    {
        var rows = new List<JsonObject>();
        var tableSources = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var old in current["mobs"]!.AsArray().Select(r => r!.AsObject()))
        {
            var name = (string)old["name"]!;
            if (old["entity"] is null)
            {
                // Not a BDS mob (the minecart is a vehicle the client drops from code): every field is Zenith's.
                rows.Add(old.DeepClone().AsObject());
                tableSources[(string)old["lootTable"]!] = null;
                continue;
            }

            var entityName = (string)old["entity"]!;
            var groups = old["groups"]?.AsArray().Select(g => (string)g!).ToArray() ?? [];
            var components = Components(Require(entities, entityName + ".json"), groups, entityName);
            var row = new JsonObject { ["name"] = name, ["id"] = (string?)old["id"] ?? throw new InvalidDataException($"{name} has no id."), ["entity"] = entityName };
            if (groups.Length > 0) row["groups"] = new JsonArray(groups.Select(g => (JsonNode)g).ToArray());
            row["maxHealth"] = (double)components["minecraft:health"]!["max"]!;

            string tableName;
            if (components["minecraft:loot"]?["table"] is { } table)
            {
                var path = (string)table!;
                tableName = Path.GetFileNameWithoutExtension(path);
                tableSources[tableName] = path;
            }
            else
            {
                // No loot component: BDS awards nothing. The table keeps the species' own name and is empty.
                tableName = (string)old["lootTable"]!;
                tableSources.TryAdd(tableName, "");
            }
            row["lootTable"] = tableName;

            var (xp, xpMax) = Experience(components["minecraft:experience_reward"]?["on_death"], name);
            row["killExperience"] = xp;
            if (xpMax is { } max) row["killExperienceMax"] = max;
            if (old["deathAnimationTicks"] is { } death) row["deathAnimationTicks"] = (int)death;
            row["families"] = components["minecraft:type_family"]!["family"]!.DeepClone();
            var box = components["minecraft:collision_box"] ?? throw new InvalidDataException($"{name}'s entity has no minecraft:collision_box.");
            row["collisionBox"] = new JsonObject { ["width"] = (double)box["width"]!, ["height"] = (double)box["height"]! };
            // minecraft:burns_in_daylight (ADR 234): the sun sets the species alight.
            if (components["minecraft:burns_in_daylight"] is not null) row["burnsInDaylight"] = true;
            // minecraft:breathable (ADR 220): what the body breathes and how long its breath lasts, with the component's own defaults (air, not
            // water, 15 seconds). An entity without the component does not breathe at all (the iron golem), so the row has no field.
            if (components["minecraft:breathable"] is { } breathable)
                row["breathable"] = new JsonObject
                {
                    ["breathesAir"] = (bool?)breathable["breathes_air"] ?? true,
                    ["breathesWater"] = (bool?)breathable["breathes_water"] ?? false,
                    ["totalSupply"] = (int?)breathable["total_supply"] ?? 15,
                };

            if (old["melee"] is JsonObject melee)
                row["melee"] = Melee(Require(entities, entityName + ".json"), groups, entityName, components, melee);

            if (old["knockbackRules"] is not null)
                row["knockbackRules"] = KnockbackRules(components, entityName);

            if (old["swell"] is not null)
                row["swell"] = Swell(Require(entities, entityName + ".json"), groups, entityName, components);

            if (old["navigation"] is not null)
                row["navigation"] = Navigation(components, entityName);

            if (old["baby"] is JsonObject baby)
                row["baby"] = Baby(Require(entities, entityName + ".json"), entityName, components, baby, name);

            if (old["knockback"] is JsonObject knockback)
                row["knockback"] = new JsonObject
                {
                    ["strength"] = (double)knockback["strength"]!,
                    ["decayPerTick"] = (double)knockback["decayPerTick"]!,
                    ["resistance"] = (double?)components["minecraft:knockback_resistance"]?["value"] ?? 0,
                };

            if (old["rangedAttack"] is JsonObject ranged)
                row["rangedAttack"] = RangedAttack(Require(entities, entityName + ".json"), groups, entityName, components, ranged);

            if (old["targeting"] is JsonObject targeting)
                row["targeting"] = Targeting(Require(entities, entityName + ".json"), groups, entityName, components, targeting, report);

            if (old["movement"] is JsonObject movement)
                row["movement"] = Movement(Require(entities, entityName + ".json"), groups, entityName, components, movement);

            if (components["minecraft:damage_sensor"]?["triggers"] is { } triggers)
            {
                var copied = new JsonArray();
                foreach (var trigger in triggers is JsonArray list ? list.Select(t => t!) : [triggers])
                {
                    var eventName = (string?)trigger["on_damage"]?["event"];
                    if (eventName is not null && !MobEvents.Handled.Contains(eventName))
                    {
                        report.Add($"{name}: damage_sensor trigger for event '{eventName}' not copied (the server does not handle it)");
                        continue;
                    }
                    copied.Add(Sensor(trigger));
                }
                if (copied.Count > 0) row["damageSensor"] = copied;
            }
            rows.Add(row);
        }
        return (rows, tableSources);
    }

    /// <summary>The entity's components, then each named group's components over them (a group replaces a component of the same name).</summary>
    private static JsonObject Components(JsonObject entity, string[] groups, string entityName)
    {
        var e = entity["minecraft:entity"]!;
        var merged = (e["components"]?.DeepClone() as JsonObject) ?? new JsonObject();
        foreach (var group in groups)
        {
            var components = e["component_groups"]?[group] as JsonObject
                ?? throw new InvalidDataException($"{entityName} has no component group '{group}'.");
            foreach (var (key, value) in components) merged[key] = value!.DeepClone();
        }
        return merged;
    }

    /// <summary>
    /// <c>minecraft:behavior.ranged_attack</c> of the species' default form, and of its Hard form (the row's <c>hardGroup</c>, merged over
    /// it), as ticks and blocks (ADR 224).
    /// </summary>
    private static JsonObject RangedAttack(JsonObject entity, string[] groups, string entityName, JsonObject components, JsonObject old)
    {
        var hardGroup = (string)old["hardGroup"]!;
        var normal = components["minecraft:behavior.ranged_attack"]
            ?? throw new InvalidDataException($"{entityName} has a ranged attack row but no minecraft:behavior.ranged_attack.");
        var hard = Components(entity, [.. groups, hardGroup], entityName)["minecraft:behavior.ranged_attack"]!;
        // Falcon's rangedSettings: attack_range [min, max] when present, else attack_radius_min and attack_radius (ADR 229).
        var (rangeMin, range) = normal["attack_range"] is { } attackRange
            ? ((double)(attackRange["min"] ?? 0), (double)(attackRange["max"] ?? 0))
            : ((double)(normal["attack_radius_min"] ?? 0), (double)(normal["attack_radius"] ?? 0));
        return new JsonObject
        {
            ["hardGroup"] = hardGroup,
            ["intervalMinTicks"] = Ticks(normal["attack_interval"]?["min"]),
            ["intervalMaxTicks"] = Ticks(normal["attack_interval"]?["max"] ?? normal["attack_interval"]?["min"]),
            ["hardIntervalMinTicks"] = Ticks(hard["attack_interval"]?["min"]),
            ["hardIntervalMaxTicks"] = Ticks(hard["attack_interval"]?["max"] ?? hard["attack_interval"]?["min"]),
            ["range"] = range,
            ["rangeMin"] = rangeMin,
            // target_in_sight_time (1 s by default), truncated to ticks as Falcon's truncatedTicks does.
            ["inSightTicks"] = (int)((double)(normal["target_in_sight_time"] ?? 1.0) * 20),
        };

        static int Ticks(JsonNode? seconds) => (int)Math.Round((double)(seconds ?? 0) * 20);
    }

    /// <summary>
    /// <c>minecraft:behavior.nearest_attackable_target</c> as Falcon's <c>NearestAttackableTargetGoal</c> reads it (ADR 228), from the
    /// species' merged components, or with the row's <c>group</c> merged over them when the component lives only in a group (the spider's
    /// <c>minecraft:spider_hostile</c>). Range: <c>within_radius</c> when positive, else the species' <c>minecraft:follow_range</c> value
    /// (16 without one). The player entry of <c>entity_types</c> (the one whose filters test <c>is_family player</c>; none means players at
    /// the range) gives playerRange (its <c>max_dist</c> when positive, else the range) and mustSee (its own, else the component's, false
    /// by default). forgetTicks is <c>must_see_forget_duration</c> (3 s by default) times 20, truncated; reselect is
    /// <c>reselect_targets</c>; scanInterval is <c>scan_interval</c> (10 by default). Other entries are other families, not modelled.
    /// </summary>
    private static JsonObject Targeting(
        JsonObject entity, string[] groups, string entityName, JsonObject components, JsonObject old, List<string> report)
    {
        var group = (string?)old["group"];
        var merged = group is null ? components : Components(entity, [.. groups, group], entityName);
        var goal = merged["minecraft:behavior.nearest_attackable_target"]
            ?? throw new InvalidDataException($"{entityName} has a targeting row but no minecraft:behavior.nearest_attackable_target.");

        var radius = Number(goal["within_radius"], 0);
        var range = radius > 0 ? radius : FollowRange(merged["minecraft:follow_range"]);
        var mustSee = (bool?)goal["must_see"] ?? false;
        var forgetTicks = (int)(Number(goal["must_see_forget_duration"], 3) * 20);
        var reselect = (bool?)goal["reselect_targets"] ?? false;
        var scanInterval = (int)Number(goal["scan_interval"], 10);

        var playerRange = range;
        var playerMustSee = mustSee;
        if (goal["entity_types"] is { } types)
        {
            var players = (types is JsonArray list ? list.Select(t => t!) : [types]).Where(t => NamesPlayerFamily(t["filters"])).ToList();
            if (players.Count != 1)
                throw new InvalidDataException($"{entityName}: nearest_attackable_target has {players.Count} entity_types entries for the player family; expected one.");
            var player = players[0];
            var maxDistance = Number(player["max_dist"], 0);
            if (maxDistance > 0) playerRange = maxDistance;
            playerMustSee = (bool?)player["must_see"] ?? mustSee;
        }
        if (goal["attack_interval"] is not null)
            report.Add($"{entityName}: nearest_attackable_target attack_interval not read (Falcon's goal does not read it, ADR 228)");

        var row = new JsonObject();
        if (group is not null) row["group"] = group;
        row["range"] = range;
        row["playerRange"] = playerRange;
        row["mustSee"] = playerMustSee;
        row["forgetTicks"] = forgetTicks;
        row["reselect"] = reselect;
        row["scanInterval"] = scanInterval;
        return row;

        static double Number(JsonNode? value, double fallback) => value is null ? fallback : (double)value;
    }

    /// <summary>Falcon's <c>MobActor::getFollowRange</c>: the <c>minecraft:follow_range</c> value, 16 when the entity has none.</summary>
    private static double FollowRange(JsonNode? followRange) => followRange switch
    {
        null => 16,
        JsonObject o => o["value"] is { } value ? (double)value : 16,
        _ => (double)followRange,
    };

    /// <summary>
    /// How the species walks (ADR 229), from its merged components, or with the row's <c>group</c> merged over them when its goal lives only
    /// in a group (the spider's <c>minecraft:spider_angry</c>). The row names the goal that moves it (<c>goal</c>, Zenith's choice: the chase
    /// of a hostile species, the stroll of a passive one). speed is <c>minecraft:movement</c>; speedMultiplier is the goal's
    /// <c>speed_multiplier</c> (1 by default, as Falcon's <c>BehaviorGoals::_create</c> reads it); followRange is
    /// <c>minecraft:follow_range</c> (16 without one). A missing movement or goal, or a speed given as a range, fails the run.
    /// </summary>
    private static JsonObject Movement(JsonObject entity, string[] groups, string entityName, JsonObject components, JsonObject old)
    {
        var goalName = (string?)old["goal"] ?? throw new InvalidDataException($"{entityName}: the movement row names no goal.");
        var group = (string?)old["group"];
        var merged = group is null ? components : Components(entity, [.. groups, group], entityName);
        var goal = merged[goalName] ?? throw new InvalidDataException($"{entityName} has a movement row but no {goalName}.");
        var speed = merged["minecraft:movement"] switch
        {
            null => throw new InvalidDataException($"{entityName} has a movement row but no minecraft:movement."),
            JsonObject o when o["value"] is JsonValue value => (double)value,
            var other => throw new InvalidDataException($"{entityName}: minecraft:movement {other.ToJsonString()} is not a single value."),
        };

        var row = new JsonObject { ["goal"] = goalName };
        if (group is not null) row["group"] = group;
        row["speed"] = speed;
        row["speedMultiplier"] = (double)(goal["speed_multiplier"] ?? 1.0);
        row["followRange"] = FollowRange(merged["minecraft:follow_range"]);
        return row;
    }

    /// <summary>
    /// The species' melee attack (ADR 230), as Falcon's <c>BehaviorGoals</c> builds <c>MeleeBoxAttackGoal</c> from
    /// <c>minecraft:behavior.melee_box_attack</c>: from the merged components, or with the row's <c>group</c> merged over them when the goal
    /// lives only in a group (the spider's <c>minecraft:spider_angry</c>, the enderman's <c>minecraft:enderman_angry</c>). damage (and
    /// damageMax for a range) is <c>minecraft:attack</c>; cooldownTicks is <c>cooldown_time</c> × 20, rounded (1 s by default);
    /// horizontalReach is <c>horizontal_reach</c> (0.8 by default); fieldOfView is <c>melee_fov</c> (90 by default). The goal is Zenith's
    /// choice; only <c>melee_box_attack</c> is read, and a row naming another goal fails the run.
    /// </summary>
    private static JsonObject Melee(JsonObject entity, string[] groups, string entityName, JsonObject components, JsonObject old)
    {
        var goalName = (string?)old["goal"] ?? throw new InvalidDataException($"{entityName}: the melee row names no goal.");
        if (goalName != "minecraft:behavior.melee_box_attack")
            throw new InvalidDataException($"{entityName}: the melee row names {goalName}; only minecraft:behavior.melee_box_attack is read (ADR 230).");
        var group = (string?)old["group"];
        var merged = group is null ? components : Components(entity, [.. groups, group], entityName);
        var goal = merged[goalName] ?? throw new InvalidDataException($"{entityName} has a melee row but no {goalName}.");
        var attack = merged["minecraft:attack"]?["damage"] ?? throw new InvalidDataException($"{entityName} has a melee attack but no minecraft:attack.");

        var m = new JsonObject { ["goal"] = goalName };
        if (group is not null) m["group"] = group;
        if (attack is JsonObject range) { m["damage"] = (double)range["range_min"]!; m["damageMax"] = (double)range["range_max"]!; }
        else m["damage"] = (double)attack;
        // minecraft:attack's effect (ADR 234), as Falcon's MobAttack::attackEffect reads it: seconds truncated to ticks; a zero duration is none.
        var attackComponent = merged["minecraft:attack"]!;
        if (attackComponent["effect_name"] is { } effectName && (int)((double)(attackComponent["effect_duration"] ?? 0) * 20) is var effectTicks && effectTicks > 0)
            m["effect"] = new JsonObject
            {
                ["name"] = (string)effectName!,
                ["durationTicks"] = effectTicks,
                ["amplifier"] = (int)(attackComponent["effect_amplifier"] ?? 0),
            };
        m["cooldownTicks"] = (int)Math.Round((double)(goal["cooldown_time"] ?? 1.0) * 20);
        m["horizontalReach"] = (double)(goal["horizontal_reach"] ?? 0.8);
        m["fieldOfView"] = (double)(goal["melee_fov"] ?? 90.0);
        return m;
    }

    /// <summary>
    /// The first preset of <c>minecraft:apply_knockback_rules</c> (ADR 230): the push a landed melee hit gives its target, as Falcon's
    /// <c>KnockbackRules::select</c> reads it. Only an unfiltered preset is read; one with a filter or a water check fails the run.
    /// </summary>
    private static JsonObject KnockbackRules(JsonObject components, string entityName)
    {
        var presets = components["minecraft:apply_knockback_rules"]?["presets"] as JsonArray
            ?? throw new InvalidDataException($"{entityName} has a knockbackRules row but no minecraft:apply_knockback_rules presets.");
        var preset = presets[0] ?? throw new InvalidDataException($"{entityName}: an empty knockback preset.");
        if (preset["filter"] is not null || preset["check_if_target_is_immersed_in_water"] is not null)
            throw new InvalidDataException($"{entityName}: the first knockback preset has a filter or a water check, which Zenith does not read.");
        return new JsonObject
        {
            ["horizontalPower"] = (double)(preset["horizontal_power"] ?? 0),
            ["verticalPower"] = (double)(preset["vertical_power"] ?? 0),
            ["verticalCap"] = (double)(preset["vertical_velocity_cap"] ?? 0),
        };
    }

    /// <summary>
    /// The creeper's fuse (ADR 230): <c>minecraft:behavior.swell</c>'s <c>start_distance</c> and <c>stop_distance</c>, and the
    /// <c>minecraft:explode</c> of the groups its events add when it starts to explode: <c>minecraft:exploding</c> (fuseTicks from
    /// <c>fuse_length</c> × 20, power) and <c>minecraft:charged_exploding</c> (chargedPower).
    /// </summary>
    private static JsonObject Swell(JsonObject entity, string[] groups, string entityName, JsonObject components)
    {
        var swell = components["minecraft:behavior.swell"] ?? throw new InvalidDataException($"{entityName} has a swell row but no minecraft:behavior.swell.");
        var explode = Components(entity, [.. groups, "minecraft:exploding"], entityName)["minecraft:explode"]
            ?? throw new InvalidDataException($"{entityName}: minecraft:exploding has no minecraft:explode.");
        var charged = Components(entity, [.. groups, "minecraft:charged_exploding"], entityName)["minecraft:explode"]
            ?? throw new InvalidDataException($"{entityName}: minecraft:charged_exploding has no minecraft:explode.");
        return new JsonObject
        {
            ["startDistance"] = (double)swell["start_distance"]!,
            ["stopDistance"] = (double)swell["stop_distance"]!,
            ["fuseTicks"] = (int)Math.Round((double)(explode["fuse_length"] ?? 0) * 20),
            ["power"] = (double)explode["power"]!,
            ["chargedPower"] = (double)charged["power"]!,
        };
    }

    /// <summary>The walking navigation components, in the order Falcon's <c>PathOptions::read</c> looks for them.</summary>
    private static readonly string[] WalkingNavigations = ["minecraft:navigation.walk", "minecraft:navigation.generic", "minecraft:navigation.climb"];

    private static readonly string[] OtherNavigations =
        ["minecraft:navigation.swim", "minecraft:navigation.fly", "minecraft:navigation.hover", "minecraft:navigation.float"];

    /// <summary>The navigation flags no species Zenith runs may set: the tool fails a row whose component sets one (ADR 231).</summary>
    private static readonly string[] UnreadNavigationFlags =
        ["can_path_from_air", "can_breach", "can_walk_in_lava", "can_path_over_lava", "avoid_portals", "blocks_to_avoid"];

    /// <summary>
    /// How the species finds its way (ADR 231), as Falcon's <c>PathOptions::read</c> reads it: the first of <c>navigation.walk</c>,
    /// <c>navigation.generic</c> and <c>navigation.climb</c> (climbs for the last), its flags with their defaults (can_pass_doors and
    /// can_jump true, the rest false; swims is can_swim or is_amphibious), the open-door and break-door annotations, <c>behavior.flee_sun</c>
    /// as avoid_sun, and <c>minecraft:preferred_path</c> (its block costs, jump cost and fall limit, 3 by default). A species with only
    /// another navigation, or a flag Zenith does not read set, fails the run.
    /// </summary>
    private static JsonObject Navigation(JsonObject components, string entityName)
    {
        var name = WalkingNavigations.FirstOrDefault(n => components[n] is not null);
        if (name is null)
        {
            var other = OtherNavigations.FirstOrDefault(n => components[n] is not null);
            throw new InvalidDataException($"{entityName} has a navigation row but {(other is null ? "no navigation component" : "only " + other)}.");
        }

        var nav = components[name]!;
        foreach (var flag in UnreadNavigationFlags)
            if (nav[flag] is { } value && !(value is JsonValue v && v.TryGetValue<bool>(out var set) && !set))
                throw new InvalidDataException($"{entityName}: {name} sets {flag}, which Zenith does not read (ADR 231).");

        bool Flag(string key, bool fallback) => (bool?)nav[key] ?? fallback;
        var row = new JsonObject
        {
            ["climbs"] = name == "minecraft:navigation.climb",
            ["avoidWater"] = Flag("avoid_water", false),
            ["avoidSun"] = Flag("avoid_sun", false) || components["minecraft:behavior.flee_sun"] is not null,
            ["avoidDamageBlocks"] = Flag("avoid_damage_blocks", false),
            ["canPathOverWater"] = Flag("can_path_over_water", false),
            ["swims"] = Flag("can_swim", false) || Flag("is_amphibious", false),
            ["canPassDoors"] = Flag("can_pass_doors", true),
            ["canOpenDoors"] = Flag("can_open_doors", false) || components["minecraft:annotation.open_door"] is not null,
            ["canBreakDoors"] = Flag("can_break_doors", false) || components["minecraft:annotation.break_door"] is not null,
            ["canJump"] = Flag("can_jump", true),
            ["maxFallBlocks"] = 3,
        };

        if (components["minecraft:preferred_path"] is { } preferred)
        {
            row["maxFallBlocks"] = (int)((double?)preferred["max_fall_blocks"] ?? 3);
            var costs = new JsonObject();
            foreach (var set in preferred["preferred_path_blocks"]?.AsArray() ?? [])
            {
                var cost = (double)(set!["cost"] ?? 0);
                foreach (var block in set["blocks"]?.AsArray() ?? [])
                {
                    var blockName = block is JsonObject o ? (string)o["name"]! : (string)block!;
                    if (!blockName.Contains(':')) blockName = "minecraft:" + blockName;
                    costs.TryAdd(blockName, cost); // a block listed twice keeps its first cost, as Falcon's map does
                }
            }
            row["preferredPath"] = new JsonObject
            {
                ["defaultBlockCost"] = (double)(preferred["default_block_cost"] ?? 0),
                ["jumpCost"] = (double)(preferred["jump_cost"] ?? 0),
                ["blockCosts"] = costs,
            };
        }

        return row;
    }

    /// <summary>
    /// The species' baby form (ADR 233). The row names the groups that make it (<c>groups</c>, Zenith's choice, as the spawn event adds
    /// them) and the group that marks a baby (<c>group</c>). From the pack: chance, the share of <c>minecraft:entity_spawned</c>'s weights
    /// that add that group (directly or through a triggered event, through nested randomize lists); speed, <c>minecraft:movement</c> of the
    /// baby form; collisionBox, its <c>minecraft:collision_box</c> times <c>minecraft:scale</c>; scale; killExperience, its
    /// <c>experience_reward</c> on death (none: 0); drops, whether the form has the adult's <c>minecraft:loot</c> (a different table fails the
    /// run); growTicks, <c>minecraft:ageable</c>'s duration in ticks, -1 for a baby that never grows up.
    /// </summary>
    private static JsonObject Baby(JsonObject entity, string entityName, JsonObject adult, JsonObject old, string species)
    {
        var groups = old["groups"]?.AsArray().Select(g => (string)g!).ToArray() ?? throw new InvalidDataException($"{species}: the baby row names no groups.");
        var group = (string?)old["group"] ?? throw new InvalidDataException($"{species}: the baby row names no marking group.");
        if (!groups.Contains(group)) throw new InvalidDataException($"{species}: the baby's marking group {group} is not among its groups.");
        var form = Components(entity, groups, entityName);
        if (form["minecraft:is_baby"] is null) throw new InvalidDataException($"{species}: the baby form has no minecraft:is_baby.");

        var events = entity["minecraft:entity"]!["events"] as JsonObject ?? new JsonObject();
        var spawned = events["minecraft:entity_spawned"] ?? throw new InvalidDataException($"{entityName} has no minecraft:entity_spawned event.");
        var chance = BabyChance(spawned, events, group, 0);
        if (!(chance > 0)) throw new InvalidDataException($"{species}: minecraft:entity_spawned never adds {group}.");

        var speed = form["minecraft:movement"]?["value"] ?? throw new InvalidDataException($"{species}: the baby form has no minecraft:movement.");
        var box = form["minecraft:collision_box"]!;
        var scale = (double)(form["minecraft:scale"]?["value"] ?? 1.0);
        var (xp, xpMax) = Experience(form["minecraft:experience_reward"]?["on_death"], species);
        var adultLoot = (string?)adult["minecraft:loot"]?["table"];
        var babyLoot = (string?)form["minecraft:loot"]?["table"];
        if (babyLoot is not null && babyLoot != adultLoot) throw new InvalidDataException($"{species}: the baby has its own loot table {babyLoot}.");
        var ageable = form["minecraft:ageable"];

        var row = new JsonObject
        {
            ["groups"] = new JsonArray(groups.Select(g => (JsonNode)g).ToArray()),
            ["group"] = group,
            ["chance"] = Math.Round(chance, 6),
            ["speed"] = (double)speed,
            ["collisionBox"] = new JsonObject
            {
                ["width"] = Math.Round((double)box["width"]! * scale, 6),
                ["height"] = Math.Round((double)box["height"]! * scale, 6),
            },
            ["scale"] = scale,
            ["killExperience"] = xp,
        };
        if (xpMax is { } max) row["killExperienceMax"] = max;
        row["drops"] = babyLoot is not null;
        row["growTicks"] = ageable is null ? -1 : (int)Math.Round((double)(ageable["duration"] ?? 1200) * 20);
        return row;
    }

    /// <summary>The chance that an event node adds <paramref name="group"/>: directly, through the event it triggers, or by its randomize weights.</summary>
    private static double BabyChance(JsonNode node, JsonObject events, string group, int depth)
    {
        if (depth > 16) throw new InvalidDataException("minecraft:entity_spawned nests events too deeply.");
        if (node["add"]?["component_groups"] is JsonArray added && added.Any(g => (string?)g == group)) return 1;
        if (node["trigger"] is { } trigger)
        {
            var name = (string)trigger!;
            var triggered = events[name] ?? events["minecraft:" + name];
            if (triggered is not null && BabyChance(triggered, events, group, depth + 1) is var viaTrigger && viaTrigger > 0) return viaTrigger;
        }
        if (node["randomize"] is JsonArray choices)
        {
            double total = 0, baby = 0;
            foreach (var choice in choices)
            {
                var weight = (double)(choice!["weight"] ?? 1);
                total += weight;
                baby += weight * BabyChance(choice, events, group, depth + 1);
            }
            return total > 0 ? baby / total : 0;
        }
        if (node["sequence"] is JsonArray steps)
            foreach (var step in steps)
                if (BabyChance(step!, events, group, depth + 1) is var viaStep && viaStep > 0) return viaStep;
        return 0;
    }

    private static readonly string[] FilterGroups = ["any_of", "all_of", "AND", "OR"];

    /// <summary>
    /// Whether a filter tree has a positive <c>is_family player</c> test (directly, or under <c>any_of</c>/<c>all_of</c> or the legacy
    /// <c>AND</c>/<c>OR</c>); a negated test (<c>not</c>, <c>!=</c>, <c>none_of</c>) does not count.
    /// </summary>
    private static bool NamesPlayerFamily(JsonNode? filters) => filters switch
    {
        JsonArray list => list.Any(NamesPlayerFamily),
        JsonObject o when o["test"] is not null =>
            (string?)o["test"] == "is_family" && (string?)o["value"] == "player" && o["operator"] switch
            {
                null => true,
                JsonValue v when v.TryGetValue<int>(out var code) => code == 0, // the legacy numeric form: 0 is equals
                var op => (string?)op is "==" or "=" or "equals",
            },
        JsonObject o => FilterGroups.Any(k => NamesPlayerFamily(o[k])),
        _ => false,
    };

    // ---- projectiles ---------------------------------------------------------------------------------------------------------------

    private const string ProjectilesFile = "projectiles.json";

    private const string ProjectilesNote =
        "Projectile flight from the BDS behaviour packs (ADR 224). Zenith's choices: name, entity and the component group that is the form " +
        "Zenith launches (the arrow is the mob arrow, minecraft:mob_arrow). From minecraft:projectile: power (blocks a tick), gravity, " +
        "inertia and liquidInertia (speed kept a tick in air and in water), angleOffset (degrees added to the pitch) and the launch spread " +
        "uncertaintyBase and uncertaintyMultiplier, with the definition loader's defaults when a field is absent (power 1.3, gravity 0.05, " +
        "inertia 0.99, liquidInertia 0.6, the rest 0). An arrow's on_hit (ADR 400): powerMultiplier, damageMin and damageMax from " +
        "impact_damage (the damage is ceil(speed x powerMultiplier) when the range is 0..0) and stickShakeTime (seconds) from " +
        "stick_in_ground. PlayerArrow and CrossbowArrow are the forms a player's bow and crossbow launch (minecraft:player_arrow, " +
        "minecraft:player_crossbow_arrow). Built by `bedrock-data pack-tables`.";

    private static List<JsonObject> Projectiles(JsonObject current, Dictionary<string, JsonObject> entities)
    {
        var rows = new List<JsonObject>();
        foreach (var old in current["projectiles"]!.AsArray().Select(r => r!.AsObject()))
        {
            var name = (string)old["name"]!;
            var entityName = (string)old["entity"]!;
            var group = (string?)old["group"];
            var components = Components(Require(entities, entityName + ".json"), group is null ? [] : [group], entityName);
            var projectile = components["minecraft:projectile"]
                ?? throw new InvalidDataException($"{entityName} has no minecraft:projectile.");
            var row = new JsonObject { ["name"] = name, ["entity"] = entityName };
            if (group is not null) row["group"] = group;
            row["power"] = Number(projectile["power"], 1.3);
            row["gravity"] = Number(projectile["gravity"], 0.05);
            row["inertia"] = Number(projectile["inertia"], 0.99);
            row["liquidInertia"] = Number(projectile["liquid_inertia"], 0.6);
            row["angleOffset"] = Number(projectile["angle_offset"], 0);
            row["uncertaintyBase"] = Number(projectile["uncertainty_base"], 0);
            row["uncertaintyMultiplier"] = Number(projectile["uncertainty_multiplier"], 0);
            // An arrow's hit (ADR 400): its damage is ceil(speed x power_multiplier) when the pack's damage range is 0..0, and it sticks
            // where it lands, shaking for shake_time seconds. Written only for a projectile whose on_hit has them.
            if (projectile["on_hit"]?["impact_damage"] is JsonObject impact && impact["power_multiplier"] is { } multiplier)
            {
                row["powerMultiplier"] = (double)multiplier;
                row["damageMin"] = Number(impact["damage"]?["min"], 0);
                row["damageMax"] = Number(impact["damage"]?["max"], 0);
            }
            if (projectile["on_hit"]?["stick_in_ground"] is JsonObject stick)
                row["stickShakeTime"] = Number(stick["shake_time"], 0);
            rows.Add(row);
        }
        return rows;

        static double Number(JsonNode? value, double fallback) => value is null ? fallback : (double)value;
    }

    private static JsonObject Sensor(JsonNode trigger)
    {
        var o = new JsonObject();
        if (trigger["cause"] is { } cause) o["cause"] = (string)cause!;
        if (trigger["deals_damage"] is { } deals) o["dealsDamage"] = deals.DeepClone();
        if (trigger["on_damage"] is JsonObject onDamage)
        {
            var d = new JsonObject();
            if (onDamage["event"] is { } ev) d["event"] = (string)ev!;
            if (onDamage["filters"] is { } filters) d["filters"] = Filters(filters);
            o["onDamage"] = d;
        }
        return o;
    }

    /// <summary>The pack's shorthand <c>{"other_with_families": x}</c> is the filter <c>is_family x</c> on the other actor.</summary>
    private static JsonNode Filters(JsonNode filters)
    {
        if (filters is JsonObject o && o.Count == 1 && o["other_with_families"] is { } family)
            return new JsonObject { ["subject"] = "other", ["test"] = "is_family", ["value"] = (string)family! };
        return filters.DeepClone();
    }

    private static (int Xp, int? XpMax) Experience(JsonNode? onDeath, string species)
    {
        if (onDeath is null) return (0, null);
        var text = ((string)onDeath!).Trim();
        if (FixedXp().Match(text) is { Success: true } f) return (int.Parse(f.Groups[1].Value, CultureInfo.InvariantCulture), null);
        if (RandomXp().Match(text) is { Success: true } r)
            return (int.Parse(r.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(r.Groups[2].Value, CultureInfo.InvariantCulture));
        if (EquipmentXp().Match(text) is { Success: true } e) return (int.Parse(e.Groups[1].Value, CultureInfo.InvariantCulture), null);
        throw new InvalidDataException($"{species}: experience_reward on_death '{text}' is not a form pack-tables knows.");
    }

    [GeneratedRegex(@"^query\.last_hit_by_player \? (\d+) : 0$")]
    private static partial Regex FixedXp();

    [GeneratedRegex(@"^query\.last_hit_by_player \? Math\.Random\((\d+),\s*(\d+)\) : 0$")]
    private static partial Regex RandomXp();

    [GeneratedRegex(@"^query\.last_hit_by_player \? (\d+) \+ \(query\.equipment_count \* Math\.Random\(1,\s*3\)\) : 0$")]
    private static partial Regex EquipmentXp();

    // ---- loot tables -------------------------------------------------------------------------------------------------------------

    private const string LootNote =
        "Loot tables of the species in mobs.json, from the BDS behaviour packs' loot_tables/entities files their entity names (minecraft:loot), " +
        "in the same shape; a species with no loot component awards nothing (empty table); a species with no BDS entity keeps its own table " +
        "(the minecart awards itself). Rewritten because the system behind them does not exist yet: looting_enchant and furnace_smelt are " +
        "dropped (no enchantments, mobs do not burn), killed_by_player_or_pets is killed_by_player (no pets), random_chance_with_looting is " +
        "random_chance at its base chance, and a pool gated on killed_by_entity, passenger_of_entity or is_baby is dropped (creeper discs, " +
        "the baby-zombie-on-a-chicken disc), as is a pool whose entry sets a potion (the stray's tipped arrow: Zenith's loot carries no item " +
        "data; ADR 234). Legacy item names are resolved to the current registry. Built by `bedrock-data pack-tables` (ADR 187).";

    private static readonly HashSet<string> DroppedFunctions = new(StringComparer.Ordinal) { "looting_enchant", "furnace_smelt" };
    private static readonly HashSet<string> DroppedPoolConditions = new(StringComparer.Ordinal) { "killed_by_entity", "passenger_of_entity", "is_baby" };

    /// <summary>Item data Zenith's loot cannot carry (a tipped arrow's potion, ADR 234): a pool with an entry that sets it is dropped.</summary>
    private static readonly HashSet<string> DroppedPoolFunctions = new(StringComparer.Ordinal) { "set_potion", "minecraft:set_potion" };

    private static SortedDictionary<string, JsonObject> LootTables(
        JsonObject current, Dictionary<string, string?> sources, Dictionary<string, JsonObject> pack, List<string> report)
    {
        var tables = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var existing = current["tables"]!.AsObject();
        foreach (var (name, source) in sources.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (source is null) { tables[name] = existing[name]!.DeepClone().AsObject(); continue; }
            if (source.Length == 0) { tables[name] = new JsonObject { ["pools"] = new JsonArray() }; continue; }
            var file = Require(pack, Path.GetFileName(source));
            var pools = new JsonArray();
            foreach (var pool in file["pools"]?.AsArray().Select(p => p!.AsObject()) ?? [])
            {
                var conditions = pool["conditions"]?.AsArray().Select(c => c!.AsObject()).ToList() ?? [];
                if (conditions.FirstOrDefault(c => DroppedPoolConditions.Contains((string)c["condition"]!)) is { } blocked)
                {
                    report.Add($"{name}: pool dropped ({(string)blocked["condition"]!})");
                    continue;
                }
                var itemData = pool["entries"]!.AsArray().SelectMany(e => e!["functions"]?.AsArray() ?? [])
                    .Select(f => (string)f!["function"]!).FirstOrDefault(DroppedPoolFunctions.Contains);
                if (itemData is not null)
                {
                    report.Add($"{name}: pool dropped ({itemData})");
                    continue;
                }
                var p = new JsonObject();
                if (conditions.Count > 0) p["conditions"] = new JsonArray(conditions.Select(c => (JsonNode)Condition(c, name)).ToArray());
                p["rolls"] = pool["rolls"]!.DeepClone();
                p["entries"] = new JsonArray(pool["entries"]!.AsArray().Select(e => (JsonNode)Entry(e!.AsObject(), name)).ToArray());
                pools.Add(p);
            }
            tables[name] = new JsonObject { ["pools"] = pools };
        }
        return tables;
    }

    private static JsonObject Condition(JsonObject condition, string table) => (string)condition["condition"]! switch
    {
        "killed_by_player" or "killed_by_player_or_pets" => new JsonObject { ["condition"] = "killed_by_player" },
        "random_chance" or "random_chance_with_looting" => new JsonObject { ["condition"] = "random_chance", ["chance"] = (double)condition["chance"]! },
        var other => throw new InvalidDataException($"{table}: condition '{other}' is neither supported nor on the dropped list."),
    };

    private static JsonObject Entry(JsonObject entry, string table)
    {
        if ((string)entry["type"]! != "item") throw new InvalidDataException($"{table}: an entry of type '{entry["type"]}'.");
        var item = (string)entry["name"]!;
        if (RecipeTables.Aliases.TryGetValue(item, out var alias)) item = alias;
        var e = new JsonObject { ["type"] = "item", ["name"] = item, ["weight"] = (int?)entry["weight"] ?? 1 };
        var functions = new JsonArray();
        foreach (var function in entry["functions"]?.AsArray().Select(f => f!.AsObject()) ?? [])
        {
            var kind = (string)function["function"]!;
            if (DroppedFunctions.Contains(kind)) continue;
            if (kind != "set_count") throw new InvalidDataException($"{table}: function '{kind}' is neither supported nor on the dropped list.");
            functions.Add(new JsonObject { ["function"] = "set_count", ["count"] = function["count"]!.DeepClone() });
        }
        if (functions.Count > 0) e["functions"] = functions;
        return e;
    }

    // ---- spawns ------------------------------------------------------------------------------------------------------------------

    private const string SpawnsNote =
        "Natural spawning. Zenith's choices: the categories (population cap per player, attempt interval) and which species spawn at all. " +
        "From the BDS spawn_rules (`bedrock-data pack-tables`, ADR 187): one row per pack condition that can apply in a biome Zenith " +
        "generates (its biome_filter is checked against biome_tags.json): category (population_control), weight, herd, and the filters " +
        "brightness_filter (light_level, domain adjust_for_weather when the pack adjusts), difficulty_filter (not on peaceful), " +
        "spawns_on_block_filter and spawns_on_block_prevented_filter (is_block below), biome_filter; a missing herd is one mob. Not " +
        "modelled: permute_type (variants such as zombie villagers), density_limit (the category cap applies); spawns_on_surface and " +
        "spawns_underground are the spawner's own surface and cave rules.";

    private static readonly HashSet<string> IgnoredSpawnComponents = new(StringComparer.Ordinal)
        { "minecraft:spawns_on_surface", "minecraft:spawns_underground", "minecraft:permute_type", "minecraft:density_limit" };

    private static (List<JsonObject> Rows, JsonArray Categories) Spawns(
        JsonObject current, Dictionary<string, JsonObject> rules, List<JsonObject> biomes, List<string> report)
    {
        var mobs = current["spawns"]!.AsArray().Select(r => (string)r!["mob"]!).Distinct(StringComparer.Ordinal).ToList();
        var categories = current["categories"]!.AsArray();
        var known = categories.Select(c => (string)c!["name"]!).ToHashSet(StringComparer.Ordinal);
        var biomeTags = biomes.Select(b => b["tags"]!.AsArray().Select(t => (string)t!).ToHashSet(StringComparer.Ordinal)).ToList();
        var rows = new List<JsonObject>();
        foreach (var mob in mobs)
        {
            var spawnRules = Require(rules, mob + ".json")["minecraft:spawn_rules"]!;
            var category = (string)spawnRules["description"]!["population_control"]!;
            if (!known.Contains(category)) throw new InvalidDataException($"{mob}: population_control '{category}' is not a category in {SpawnsFile}.");
            var index = 0;
            foreach (var condition in spawnRules["conditions"]!.AsArray().Select(c => c!.AsObject()))
            {
                index++;
                var biomeFilter = condition["minecraft:biome_filter"];
                if (biomeFilter is not null && !biomeTags.Any(tags => BiomeFilterHolds(biomeFilter, tags)))
                {
                    report.Add($"{mob}: spawn condition {index} applies in no biome Zenith generates");
                    continue;
                }
                rows.Add(SpawnRow(mob, category, condition, biomeFilter));
            }
        }
        return (rows, categories.DeepClone().AsArray());
    }

    private static JsonObject SpawnRow(string mob, string category, JsonObject condition, JsonNode? biomeFilter)
    {
        foreach (var (key, _) in condition)
            if (!IgnoredSpawnComponents.Contains(key) && key is not ("minecraft:brightness_filter" or "minecraft:difficulty_filter" or
                    "minecraft:weight" or "minecraft:herd" or "minecraft:spawns_on_block_filter" or "minecraft:spawns_on_block_prevented_filter" or
                    "minecraft:biome_filter"))
                throw new InvalidDataException($"{mob}: spawn component '{key}' is not one pack-tables knows.");

        var filters = new JsonArray();
        if (condition["minecraft:brightness_filter"] is JsonObject light)
        {
            var adjust = (bool?)light["adjust_for_weather"] ?? false;
            var min = (int?)light["min"] ?? 0;
            var max = (int?)light["max"] ?? 15;
            if (max < 15) filters.Add(Light("<=", max, adjust));
            if (min > 0) filters.Add(Light(">=", min, adjust));
        }
        if (condition["minecraft:difficulty_filter"] is JsonObject difficulty)
        {
            var min = (string?)difficulty["min"] ?? "peaceful";
            var max = (string?)difficulty["max"] ?? "hard";
            if (max != "hard") throw new InvalidDataException($"{mob}: difficulty_filter max '{max}' is not modelled.");
            if (min == "easy") filters.Add(new JsonObject { ["test"] = "is_difficulty", ["operator"] = "!=", ["value"] = "peaceful" });
            else if (min != "peaceful") throw new InvalidDataException($"{mob}: difficulty_filter min '{min}' is not modelled.");
        }
        if (condition["minecraft:spawns_on_block_filter"] is { } block)
            foreach (var name in block is JsonArray blocks ? blocks.Select(b => (string)b!) : [(string)block!])
                filters.Add(new JsonObject { ["test"] = "is_block", ["domain"] = "down", ["value"] = name });
        if (condition["minecraft:spawns_on_block_prevented_filter"] is { } prevented)
            foreach (var name in prevented is JsonArray blocks ? blocks.Select(b => (string)b!) : [(string)prevented!])
                filters.Add(new JsonObject { ["test"] = "is_block", ["domain"] = "down", ["operator"] = "!=", ["value"] = name });
        if (biomeFilter is not null)
            foreach (var test in FlattenAllOf(biomeFilter)) filters.Add(test);

        return new JsonObject
        {
            ["mob"] = mob,
            ["category"] = category,
            ["weight"] = (int)condition["minecraft:weight"]!["default"]!,
            // The pack's herd defaults to one mob when a condition does not state it.
            ["herd"] = new JsonObject
            {
                ["min_size"] = (int?)condition["minecraft:herd"]?["min_size"] ?? 1,
                ["max_size"] = (int?)condition["minecraft:herd"]?["max_size"] ?? 1,
            },
            ["filters"] = filters,
        };
    }

    private static JsonObject Light(string op, int value, bool adjust)
    {
        var o = new JsonObject { ["test"] = "light_level" };
        if (adjust) o["domain"] = "adjust_for_weather";
        o["operator"] = op;
        o["value"] = value;
        return o;
    }

    /// <summary>A list or an all_of is its tests in order; anything else (any_of, none_of, one test) stays one filter.</summary>
    private static IEnumerable<JsonNode> FlattenAllOf(JsonNode filter) => filter switch
    {
        JsonArray list => list.SelectMany(f => FlattenAllOf(f!)),
        JsonObject o when o.Count == 1 && o["all_of"] is JsonArray all => all.SelectMany(f => FlattenAllOf(f!)),
        _ => [Normalize(filter)],
    };

    /// <summary>The pack writes "operator": "==" on some tests and leaves it out on others; equality is the default, so it is left out.</summary>
    private static JsonNode Normalize(JsonNode filter)
    {
        var copy = filter.DeepClone();
        if (copy is JsonObject o && (string?)o["operator"] == "==") o.Remove("operator");
        return copy;
    }

    private static bool BiomeFilterHolds(JsonNode filter, HashSet<string> tags) => filter switch
    {
        JsonArray list => list.All(f => BiomeFilterHolds(f!, tags)),
        JsonObject o when o["all_of"] is JsonArray all => all.All(f => BiomeFilterHolds(f!, tags)),
        JsonObject o when o["any_of"] is JsonArray any => any.Any(f => BiomeFilterHolds(f!, tags)),
        JsonObject o when o["none_of"] is JsonArray none => !none.Any(f => BiomeFilterHolds(f!, tags)),
        JsonObject o when (string?)o["test"] == "has_biome_tag" => ((string?)o["operator"] ?? "==") switch
        {
            "==" or "equals" => tags.Contains((string)o["value"]!),
            "!=" or "not" => !tags.Contains((string)o["value"]!),
            var op => throw new InvalidDataException($"biome_filter operator '{op}' is not modelled."),
        },
        _ => throw new InvalidDataException($"biome_filter '{filter.ToJsonString()}' is not a form pack-tables evaluates."),
    };

    // ---- io ----------------------------------------------------------------------------------------------------------------------

    private static Dictionary<string, JsonObject> Load(string bdsRoot, string category) =>
        BdsPack.LoadCategory(bdsRoot, category).ToDictionary(
            kv => kv.Key,
            kv => kv.Value.Data.Length <= 2 ? new JsonObject() : JsonNode.Parse(kv.Value.Data, documentOptions: PackJson)!.AsObject(),
            StringComparer.Ordinal);

    private static JsonObject Require(Dictionary<string, JsonObject> files, string name) =>
        files.TryGetValue(name, out var file) ? file : throw new InvalidDataException($"The BDS packs have no '{name}'.");

    private static JsonObject Read(string data, string file) => JsonNode.Parse(File.ReadAllText(Path.Combine(data, file)))!.AsObject();

    /// <summary>The note, an optional extra array, then one row per line.</summary>
    private static void WriteRows(string path, string note, string key, List<JsonObject> rows, (string Key, JsonArray Value)? extra)
    {
        var text = new StringBuilder("{\n");
        text.Append("  \"note\": ").Append(JsonSerializer.Serialize(note, Compact)).Append(",\n");
        if (extra is { } e)
        {
            text.Append("  ").Append(JsonSerializer.Serialize(e.Key, Compact)).Append(": [\n");
            for (var i = 0; i < e.Value.Count; i++)
                text.Append("    ").Append(e.Value[i]!.ToJsonString(Compact)).Append(i + 1 < e.Value.Count ? ",\n" : "\n");
            text.Append("  ],\n");
        }
        text.Append("  ").Append(JsonSerializer.Serialize(key, Compact)).Append(": [\n");
        for (var i = 0; i < rows.Count; i++)
            text.Append("    ").Append(rows[i].ToJsonString(Compact)).Append(i + 1 < rows.Count ? ",\n" : "\n");
        text.Append("  ]\n}\n");
        File.WriteAllText(path, text.ToString());
    }

    private static void WriteLoot(string path, SortedDictionary<string, JsonObject> tables)
    {
        var text = new StringBuilder("{\n");
        text.Append("  \"note\": ").Append(JsonSerializer.Serialize(LootNote, Compact)).Append(",\n  \"tables\": {\n");
        var i = 0;
        foreach (var (name, table) in tables)
            text.Append("    ").Append(JsonSerializer.Serialize(name, Compact)).Append(": ").Append(table.ToJsonString(Compact))
                .Append(++i < tables.Count ? ",\n" : "\n");
        text.Append("  }\n}\n");
        File.WriteAllText(path, text.ToString());
    }
}
