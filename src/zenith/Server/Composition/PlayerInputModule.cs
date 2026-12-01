using Zenith.Gameplay.Replication;
using Zenith.Gameplay.Survival;
using Zenith.Gameplay.WorldInteraction;
using Zenith.Gameplay.Entities;
using Zenith.Gameplay.Inventory;
using Zenith.Session;

namespace Zenith.Server.Composition;

/// <summary>Systems that apply this tick's player input and publish its consequences to the rest of the tick.</summary>
static class PlayerInputModule
{
    public const string Name = "player-input";

    public static void Register(ServerServices s)
    {
        // First: closed connections become departures before anything else this tick looks at the player (ADR §183).
        s.Register(new DepartureSystem(s.Players));
        s.Register(new PeerRelaySystem());
        s.Register(new TimeSyncSystem());
        // Movement before Block/Inventory: IsSneaking must be applied before sneak-place / chest open (§53/§56).
        s.Register(new MovementSystem(s.Players, s.MovementAllowance));
        // Rebuilds from this tick's just-applied pose, so every later system (this tick) queries current, not stale,
        // player positions. See PlayerSpatialIndexSystem.
        s.Register(new PlayerSpatialIndexSystem(s.PlayerSpatial));
        // After movement (sneaking is this tick's) and before melee, entities and the world module, which consume what it submits:
        // checks held-stack claims and turns use-item requests into intents on the loop (ADR §183).
        s.RegisterPerDimension(world => new HeldActionSystem(world, s.ItemPalette, s.Buckets)); // each dimension's players against their own world (ADR §301)
        // ItemUseOnActor player targets are resolved after movement established this tick's pose.
        s.Register(new PlayerMeleeSystem(s.Players, s.ItemPalette));
        // After movement (this tick's sneaking) and after a player's attack this tick, which lowers a raised shield first, as in BDS
        // (ADR §227). A player's attack on a mob is resolved later, by the species; the shield's times are deadlines, so it agrees.
        s.Register(new ShieldSystem());
        s.Register(new ChatSystem());
        // Commands run on the loop (ADR §205): what a handler reads and writes (weather, the caller's position) is the loop's.
        s.Register(new Zenith.Gameplay.Commands.CommandSystem(s.Commands));
        s.Register(new GameModeSystem(s.Gate));
    }
}
