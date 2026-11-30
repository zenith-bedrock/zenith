using System.Collections.Concurrent;

namespace Zenith.Player;

/// <summary>
/// Dono de todos os Players online. Ponto central pra achar player por nome e (quando fizer
/// sentido) fazer broadcast pra todo mundo. Uma instância por <see cref="Zenith.Server.ZenithServer"/>.
/// </summary>
class PlayerManager
{
    // Names compare as Bedrock compares gamertags, case-insensitively; a UUID is online at most once (ADR §204).
    private readonly ConcurrentDictionary<string, Player> _players = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, Player> _byUuid = new();
    // Mirrors _players, keyed by RuntimeId. Multiple gameplay consumers already resolve a player
    // from an explicit wire-supplied RuntimeId (player melee targets, Enderman aggro target,
    // Minecart rider, retained Golem/Creeper target) via an O(N) online.FirstOrDefault scan —
    // this index makes that resolution O(1) instead. Kept in sync with _players on the same
    // TryAdd/Remove calls; no separate lock needed since ConcurrentDictionary already serializes
    // its own writes and a reader never needs the two maps to agree within the same instant.
    private readonly ConcurrentDictionary<long, Player> _byRuntimeId = new();
    // Connection teardown is a network-thread concern, but releasing a chest opener mutates
    // authoritative world container state. Each live Player can be queued once on disconnect.
    private readonly ConcurrentQueue<Player> _disconnectedContainerCleanup = new();
    // Same reasoning, same shape, for inventory/player-data persistence: PlayerInventory's backing
    // array has no lock, so reading it to build a save blob must happen on the GameLoop thread that
    // owns its mutation — never directly from the network-close callback (ADR §104b Adendo).
    private readonly ConcurrentQueue<Player> _disconnectedInventoryPersist = new();
    private readonly ConcurrentQueue<ClosedConnection> _closedConnections = new();
    // GameLoop only: departures applied at the start of the tick, published by the presence step at its end.
    private readonly Queue<AppliedDeparture> _appliedDepartures = new();
    private long _nextRuntimeId = 1;

    public int Count => _players.Count;

    /// <summary>
    /// Snapshot of who is online (allocates <c>ToArray</c>). Prefer <see cref="FillOnline"/> /
    /// <see cref="SnapshotOnline"/> — do not call this inside nested peer loops.
    /// </summary>
    public IReadOnlyList<Player> Online => _players.Values.ToArray();

    /// <summary>
    /// Snapshot online players into a new list (Session helpers / disconnect).
    /// Prefer tick-scoped <see cref="FillOnline"/> inside GameLoop systems.
    /// </summary>
    public List<Player> SnapshotOnline()
    {
        var list = new List<Player>(_players.Count);
        FillOnline(list);
        return list;
    }

    /// <summary>
    /// Clear <paramref name="buffer"/> and copy current online players into it (GameLoop once/tick).
    /// </summary>
    public void FillOnline(List<Player> buffer)
    {
        buffer.Clear();
        foreach (var player in _players.Values)
            buffer.Add(player);
    }

    /// <summary>Próximo runtime entity id estável (sem EntityManager).</summary>
    public long AllocateRuntimeId() => Interlocked.Increment(ref _nextRuntimeId);

    /// <summary>False when a player with the same name (in any case) or the same UUID is already online.</summary>
    public bool TryAdd(Player player)
    {
        if (!_players.TryAdd(player.Username, player)) return false;
        if (!_byUuid.TryAdd(player.Uuid, player))
        {
            ((ICollection<KeyValuePair<string, Player>>)_players).Remove(new(player.Username, player));
            return false;
        }

        _byRuntimeId[player.RuntimeId] = player;
        return true;
    }

    /// <summary>Removes exactly this player: a newer login that took the same name or UUID is left in place.</summary>
    public void Remove(Player player)
    {
        ((ICollection<KeyValuePair<string, Player>>)_players).Remove(new(player.Username, player));
        ((ICollection<KeyValuePair<Guid, Player>>)_byUuid).Remove(new(player.Uuid, player));
        ((ICollection<KeyValuePair<long, Player>>)_byRuntimeId).Remove(new(player.RuntimeId, player));
    }

    /// <summary>The online player with this UUID, if any.</summary>
    public Player? GetByUuid(Guid uuid) => _byUuid.GetValueOrDefault(uuid);

    /// <summary>
    /// Resolves an online player from a wire-supplied RuntimeId (e.g. ItemUseOnActor's target).
    /// Returns null for any id that isn't a currently online player — including a mob/entity id
    /// from the same global RuntimeId space (see <see cref="AllocateRuntimeId"/>), which is the
    /// caller's signal to leave that intent for a different owner rather than treat it as unknown.
    /// </summary>
    public Player? GetByRuntimeId(long runtimeId) => _byRuntimeId.GetValueOrDefault(runtimeId);

    /// <summary>Network lifecycle handoff; consumed by <c>InventorySystem</c> on the GameLoop.</summary>
    public void SubmitDisconnectedContainerCleanup(Player player) =>
        _disconnectedContainerCleanup.Enqueue(player);

    /// <summary>GameLoop only — drains a disconnected player's pending chest opener release.</summary>
    public bool TryConsumeDisconnectedContainerCleanup(out Player player) =>
        _disconnectedContainerCleanup.TryDequeue(out player!);

    /// <summary>Network lifecycle handoff; consumed by <c>InventorySystem</c> on the GameLoop.</summary>
    public void SubmitDisconnectedInventoryPersist(Player player) =>
        _disconnectedInventoryPersist.Enqueue(player);

    /// <summary>GameLoop only — drains a disconnected player's pending inventory/player-data save.</summary>
    public bool TryConsumeDisconnectedInventoryPersist(out Player player) =>
        _disconnectedInventoryPersist.TryDequeue(out player!);

    /// <summary>Network lifecycle handoff: this player's connection closed. Consumed by <c>DepartureSystem</c> (ADR §183).</summary>
    public void SubmitClosedConnection(ClosedConnection closed) => _closedConnections.Enqueue(closed);

    /// <summary>GameLoop only.</summary>
    public bool TryConsumeClosedConnection(out ClosedConnection closed) => _closedConnections.TryDequeue(out closed);

    /// <summary>GameLoop only: a departure applied this tick, for the presence step.</summary>
    public void RecordAppliedDeparture(AppliedDeparture departure) => _appliedDepartures.Enqueue(departure);

    /// <summary>GameLoop only.</summary>
    public bool TryConsumeAppliedDeparture(out AppliedDeparture departure) => _appliedDepartures.TryDequeue(out departure);

    public Player? Get(string username) => _players.GetValueOrDefault(username);
}
