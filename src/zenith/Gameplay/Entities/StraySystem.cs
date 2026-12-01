using Zenith.Gameplay.Runtime;
using Zenith.Ecs;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// The stray (ADR §234): a skeleton in all but its pack data (its health, loot, ranged attack and targeting come from its row). It has
/// no behaviour of its own, so this class only names the system.
/// </summary>
[GameSystem("stray")]
sealed class StraySystem(
    World.World world, PlayerManager players, EntityRuntime stores, ProjectileSystem projectiles, ItemPalette itemPalette, Random? random = null,
    PathFinder? paths = null)
    : SkeletonSystem(MobDefinitions.Stray, world, players, stores, projectiles, itemPalette, random, paths);
