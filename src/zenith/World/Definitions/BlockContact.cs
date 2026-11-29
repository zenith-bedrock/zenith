using System.Text.Json;

namespace Zenith.World;

/// <summary>What touching a block costs, by kind of harm (ADR §189).</summary>
enum ContactCause : byte
{
    /// <summary>Burns: fire resistance and fire immunity spare a body.</summary>
    Fire,

    /// <summary>Pricks or presses: a cactus, a berry bush.</summary>
    Contact
}

/// <summary>Where a body meets the block: standing inside its cell (a campfire, a berry bush) or on top of it (magma).</summary>
enum ContactPlace : byte
{
    In,
    On
}

/// <summary>
/// What a block does to a body that touches it (<c>contact</c> in <c>block_definitions.json</c>, ADR §189): the burning time it sets
/// (<see cref="IgniteTicks"/>), the damage it deals every <see cref="EveryTicks"/> ticks and why, where it applies, and while which state
/// holds (<see cref="WhenKey"/> at <see cref="WhenValue"/>: a campfire only while not extinguished).
/// </summary>
sealed record BlockContact(
    int IgniteTicks,
    float Damage,
    int EveryTicks,
    ContactCause Cause,
    ContactPlace Place,
    StateKey? WhenKey,
    int WhenValue)
{
    /// <summary>Whether the block in state <paramref name="runtimeId"/> has this contact (its condition holds).</summary>
    public bool AppliesTo(int runtimeId) => WhenKey switch
    {
        null => true,
        BitKey bit => Blocks.Catalog.States.Bit(runtimeId, bit) == (WhenValue != 0),
        IntKey number => Blocks.Catalog.States.Int(runtimeId, number) == WhenValue,
        _ => false
    };

    /// <summary>Whether the damage falls on <paramref name="tick"/>.</summary>
    public bool HurtsOn(ulong tick) => Damage > 0 && tick % (ulong)EveryTicks == 0;

    internal static BlockContact Parse(string block, JsonElement contact, string file)
    {
        foreach (var key in contact.EnumerateObject())
            if (key.Name is not ("ignite" or "damage" or "every" or "cause" or "at" or "when"))
                throw new InvalidOperationException($"{file}: '{block}' contact has unknown key '{key.Name}'.");

        var ignite = contact.TryGetProperty("ignite", out var i) ? i.GetInt32() : 0;
        var damage = contact.TryGetProperty("damage", out var d) ? d.GetSingle() : 0f;
        var every = contact.TryGetProperty("every", out var e) ? e.GetInt32() : 20;
        if (ignite < 0 || damage < 0 || every < 1)
            throw new InvalidOperationException($"{file}: '{block}' contact needs ignite >= 0, damage >= 0 and every >= 1.");
        if (ignite == 0 && damage == 0) throw new InvalidOperationException($"{file}: '{block}' contact neither ignites nor hurts.");

        var cause = (contact.TryGetProperty("cause", out var c) ? c.GetString() : "fire") switch
        {
            "fire" => ContactCause.Fire,
            "contact" => ContactCause.Contact,
            var other => throw new InvalidOperationException($"{file}: '{block}' contact cause '{other}' is not fire or contact.")
        };
        var place = (contact.TryGetProperty("at", out var a) ? a.GetString() : "in") switch
        {
            "in" => ContactPlace.In,
            "on" => ContactPlace.On,
            var other => throw new InvalidOperationException($"{file}: '{block}' contact place '{other}' is not in or on.")
        };

        StateKey? whenKey = null;
        var whenValue = 0;
        if (contact.TryGetProperty("when", out var when))
        {
            var entries = when.EnumerateObject().ToList();
            if (entries.Count != 1) throw new InvalidOperationException($"{file}: '{block}' contact 'when' names exactly one state.");
            var (name, value) = (entries[0].Name, entries[0].Value);
            whenKey = StateKey.Find(name) ?? throw new InvalidOperationException($"{file}: '{block}' contact names unknown state '{name}'.");
            whenValue = whenKey switch
            {
                BitKey when value.ValueKind is JsonValueKind.True or JsonValueKind.False => value.GetBoolean() ? 1 : 0,
                IntKey when value.ValueKind == JsonValueKind.Number => value.GetInt32(),
                _ => throw new InvalidOperationException($"{file}: '{block}' contact state '{name}' needs a bit (true/false) or an int.")
            };
        }

        return new BlockContact(ignite, damage, every, cause, place, whenKey, whenValue);
    }
}
