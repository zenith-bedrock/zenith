using Zenith.Gameplay.Runtime;
using Zenith.Ecs;
using Zenith.Player;
using Zenith.World;

namespace Zenith.Gameplay.Entities;

/// <summary>
/// The husk (ADR §234): a zombie in all but its pack data. Its row gives the hunger its hit leaves, its speed and baby form, and no
/// <c>burns_in_daylight</c>, so the sun does not set it alight. It has no behaviour of its own, so this class only names the system.
/// </summary>
[GameSystem("husk")]
sealed class HuskSystem(
    World.World world, PlayerManager players, EntityRuntime stores, ItemPalette itemPalette, Random? random = null, PathFinder? paths = null)
    : ZombieSystem(MobDefinitions.Husk, world, players, stores, itemPalette, random, paths);
