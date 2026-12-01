namespace Zenith.Gameplay.Ports;

/// <summary>
/// How a mob looks to clients beyond its kind (ADR §233): whether it is a baby, its scale and its box. The default is the adult, shown at
/// its kind's own box.
/// </summary>
readonly record struct MobForm(bool Baby, float Scale, float Width, float Height)
{
    public bool IsAdult => !Baby;
}

/// <summary>How an actor is attached to a vehicle. The wire value is the Protocol layer's business.</summary>
enum ActorLinkKind : byte
{
    Remove,
    Rider,
}

/// <summary>What happened to a timed effect on an actor.</summary>
enum EffectChange : byte
{
    Add,
    Update,
    Remove,
}

/// <summary>A sound the server decides to play at a point. Which wire sound id it is belongs to the Protocol layer.</summary>
enum SoundCue : byte
{
    Explosion,
    EndermanTeleport,
    IronGolemAttack,
    ExperienceOrbPickup,
    Thunder,
    GlassBreak,
    TotemUsed,
    /// <summary>A shield blocked a hit (ADR §227).</summary>
    ShieldBlock,
    /// <summary>A bow shot (ADR §401).</summary>
    BowShoot,
    /// <summary>A crossbow starts and finishes loading, and shoots (ADR §403).</summary>
    CrossbowLoadingStart,
    CrossbowLoadingEnd,
    CrossbowShoot,
}

/// <summary>The wire actor kind a projectile spawns as.</summary>
enum ProjectileKind : byte
{
    Snowball,
    Arrow,
    SplashPotion,
    LingeringPotion,
}

/// <summary>Short-lived non-AI actors announced by <c>TransientActorSystem</c>.</summary>
/// <summary>
/// The window a container shows (ADR §196); the inventory protocol maps it to Bedrock's window type. Unlike the container's own
/// <c>ContainerKind</c>, the three furnaces differ here, because the client shows each its own window.
/// </summary>
enum WindowKind : byte
{
    Inventory,
    Chest,
    CraftingTable,
    BrewingStand,
    Furnace,
    BlastFurnace,
    Smoker,
}

/// <summary>Why an arm swings (ADR §196); the entity protocol maps it to the animation's swing source.</summary>
enum ArmSwing : byte
{
    Attack,
    Mine,
    Build,
    Projectile,
}

enum TransientActorKind : byte
{
    LightningBolt,
    AreaEffectCloud,
}

/// <summary>The other half of a double chest, as the client needs to be told: where it is, and whether this cell leads the pair.</summary>
readonly record struct ChestLink(int PartnerX, int PartnerZ, bool Lead);

/// <summary>One item lying on a campfire, as its tile tells the client (ADR §188).</summary>
readonly record struct CampfireItem(string Name, short Damage, int CookTicks);
