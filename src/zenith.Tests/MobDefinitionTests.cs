using System.Text;
using Xunit;
using Zenith.Gameplay.Entities;
using Zenith.World;

namespace Zenith.Tests;

/// <summary>The species data file: every species a system uses exists, its loot is a real item, and a bad entry fails loudly.</summary>
public class MobDefinitionTests
{
    private static Stream Json(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void Boot_validation_names_the_file_and_the_missing_loot_item()
    {
        var error = Assert.Throws<InvalidDataException>(() => MobDefinitions.ValidateLoot(new ItemPalette([])));
        Assert.Contains("loot_tables.json", error.Message);
        Assert.Contains("awards unknown item", error.Message);
    }

    [Fact]
    public void Every_species_the_systems_use_is_defined()
    {
        var names = MobDefinitions.All.Select(d => d.Name).ToHashSet();

        Assert.Superset(
            new HashSet<string> { "Zombie", "Cow", "Creeper", "Spider", "Skeleton", "Golem", "Minecart" }, names);
        Assert.Equal(20f, MobDefinitions.Zombie.MaxHealth);
        Assert.Equal("zombie", MobDefinitions.Zombie.LootTable);
        Assert.Equal(0, MobDefinitions.Golem.KillExperience); // the pack gives an iron golem none
        Assert.Equal(40f, MobDefinitions.Enderman.MaxHealth);
        Assert.Equal((1, 3), (MobDefinitions.Cow.KillExperience, MobDefinitions.Cow.KillExperienceMax));
    }

    [Fact]
    public void Every_loot_item_is_in_the_item_palette()
    {
        var palette = ItemPaletteLoader.FromEmbeddedResource();

        MobDefinitions.ValidateLoot(palette); // every species' table exists and every item any table awards is real
        foreach (var definition in MobDefinitions.All)
            Assert.True(Zenith.Gameplay.Loot.LootTables.Contains(definition.LootTable), $"{definition.Name} rolls missing table {definition.LootTable}.");
    }

    [Fact]
    public void A_damage_sensor_event_no_system_handles_fails_at_boot()
    {
        var fx = new IntentTestFixture();
        var json = """{"mobs":[{"name":"Zombie","maxHealth":20,"lootTable":"zombie","killExperience":5,"collisionBox":{"width":0.6,"height":1.9},"damageSensor":[{"dealsDamage":"no","onDamage":{"event":"become_witch"}}]}]}""";
        var definition = MobDefinitions.Parse(Json(json))["Zombie"];

        var error = Assert.Throws<InvalidDataException>(() =>
            new MobCore(definition, fx.World, fx.Players, new Zenith.Ecs.EntityRuntime(), fx.Context.ItemPalette));
        Assert.Contains("become_witch", error.Message);

        _ = new MobCore(definition, fx.World, fx.Players, new Zenith.Ecs.EntityRuntime(), fx.Context.ItemPalette,
            handledEvents: new HashSet<string> { "become_witch" });
    }

    [Fact]
    public void An_unknown_species_name_is_an_error_not_a_default()
    {
        Assert.Throws<KeyNotFoundException>(() => MobDefinitions.Get("Dragon"));
    }

    [Theory]
    [InlineData("""{"mobs":[{"name":"Zombie","maxHealth":0,"lootTable":"x","killExperience":1,"collisionBox":{"width":0.6,"height":1.9}}]}""")]
    [InlineData("""{"mobs":[{"name":"Zombie","maxHealth":5,"lootTable":"","killExperience":1,"collisionBox":{"width":0.6,"height":1.9}}]}""")]
    [InlineData("""{"mobs":[{"name":"Zombie","maxHealth":5,"lootTable":"x","killExperience":-1}]}""")]
    [InlineData("""{"mobs":[{"name":"","maxHealth":5,"lootTable":"x","killExperience":1,"collisionBox":{"width":0.6,"height":1.9}}]}""")]
    [InlineData("""{"mobs":[{"name":"Zombie","maxHealth":5,"lootTable":"x","killExperience":1,"collisionBox":{"width":0.6,"height":1.9}},{"name":"Zombie","maxHealth":6,"lootTable":"x","killExperience":1,"collisionBox":{"width":0.6,"height":1.9}}]}""")]
    [InlineData("""{"mobs":[{"name":"Dragon","maxHealth":5,"lootTable":"x","killExperience":1,"collisionBox":{"width":0.6,"height":1.9}}]}""")]
    public void A_bad_entry_fails_to_load(string json)
    {
        Assert.Throws<InvalidDataException>(() => MobDefinitions.Parse(Json(json)));
    }

    [Fact]
    public void Each_species_collision_box_is_the_BDS_entitys()
    {
        Assert.Equal((1.4f, 2.9f), MobDefinitions.Golem.Dimensions);   // the hand-typed table had 2.7
        Assert.Equal((0.6f, 0.3f), MobDefinitions.Fish.Dimensions);    // and 0.5 wide
        Assert.Equal((0.6f, 1.9f), MobDefinitions.Zombie.Dimensions);
        Assert.Equal((0.98f, 0.7f), MobDefinitions.Minecart.Dimensions);
        Assert.All(MobDefinitions.All, d => Assert.True(d.Dimensions.Width > 0f && d.Dimensions.Height > 0f, d.Name));
        Assert.Throws<InvalidDataException>(() =>
            MobDefinitions.Parse(Json("""{"mobs":[{"name":"Zombie","maxHealth":5,"lootTable":"x","killExperience":1}]}""")));
    }
}
