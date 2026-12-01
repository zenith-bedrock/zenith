using Zenith.Gameplay.Permissions;
using Zenith.Gameplay.Survival;

namespace Zenith.Player;

/// <summary>
/// The mailboxes through which the network (or a command) hands one player's requests to the GameLoop. Each pending slot is
/// either overwrite-latest (a value or a signal) or a bounded FIFO; nothing here mutates gameplay state, the owning system consumes
/// it on tick. Dig and window intents live with their state in <see cref="PlayerDig"/> / <see cref="PlayerWindows"/>, effects in
/// <see cref="PlayerEffects"/>.
/// </summary>
sealed class PlayerIntents(Func<bool> isDead, Func<GameMode> currentGameMode, PlayerWindows windows)
{
    public const int MaxPendingBlockEdits = 8;
    public const int MaxPendingInventoryStacks = 8;
    public const int MaxPendingBuckets = 4;
    public const int MaxPendingItemUses = 8;
    public const int MaxPendingChat = 8;

    /// <summary>Command lines a player may have waiting for the loop; more are refused, which also bounds how fast one can send them.</summary>
    public const int MaxPendingCommands = 4;
    public const int MaxPendingHeldActions = 8;

    private readonly Lock _movementInputLock = new();
    private MovementInputState _movementInput;
    private bool _handledTeleport;

    // A target is present only for InventoryTransaction.ItemUseOnActor. AuthInput missed swings
    // and air use intentionally remain untargeted, so combat may resolve the first valid target.
    private readonly PendingValue<long?> _attack = new();
    private readonly PendingMailbox<FoodUseIntent> _foodUse = new(8);
    private readonly PendingSignal _cancelFoodUseOverflow = new();
    private readonly PendingMailbox<RangedUseIntent> _rangedUse = new(4);
    private readonly PendingValue<long> _interact = new();
    private readonly PendingMailbox<BlockEditIntent> _blockEdits = new(MaxPendingBlockEdits);
    private readonly PendingMailbox<BucketIntent> _buckets = new(MaxPendingBuckets);
    private readonly PendingMailbox<ItemUseIntent> _itemUses = new(MaxPendingItemUses);
    private readonly PendingMailbox<string> _chat = new(MaxPendingChat);
    private readonly PendingMailbox<CommandRequest> _commands = new(MaxPendingCommands);
    private readonly PendingMailbox<HeldAction> _heldActions = new(MaxPendingHeldActions);
    private readonly PendingValue<GameModeRequest> _gameMode = new();
    private readonly PendingSignal _respawn = new();
    private readonly PendingSignal _dimensionChangeDone = new();
    private readonly PendingSignal _spawnReady = new();
    private readonly PendingSignal _worldEntry = new();

    public void SubmitMovementInput(in MovementInputState input)
    {
        lock (_movementInputLock)
        {
            _movementInput = input;
            _handledTeleport |= input.HandledTeleport;
        }
    }

    public void SubmitHandledTeleport()
    {
        lock (_movementInputLock) _handledTeleport = true;
    }

    /// <summary>GameLoop starts a new authoritative teleport; queued older movement/acks are stale.</summary>
    internal void ClearMovementForTeleport()
    {
        lock (_movementInputLock)
        {
            _movementInput = default;
            _handledTeleport = false;
        }
    }

    /// <summary>Peek pending AuthInput without consuming; UseItem may need same-packet sneak (§56).</summary>
    public bool TryPeekMovementInput(out MovementInputState input)
    {
        lock (_movementInputLock)
        {
            if (!_movementInput.HasValue)
            {
                input = default;
                return false;
            }

            input = _movementInput;
            return true;
        }
    }

    public bool TryConsumeMovementInput(out MovementInputState input)
    {
        lock (_movementInputLock)
        {
            if (!_movementInput.HasValue)
            {
                input = default;
                return false;
            }

            input = _movementInput;
            input.HandledTeleport |= _handledTeleport;
            _handledTeleport = false;
            _movementInput = default;
            return true;
        }
    }

    /// <summary>Queues place/break (FIFO). Overflow rejects the newest so already-accepted actions keep their order.</summary>
    public bool SubmitBlockEdit(in BlockEditIntent intent) => _blockEdits.Submit(intent);

    public bool TryConsumeBlockEdit(out BlockEditIntent intent) => _blockEdits.TryConsume(out intent);

    /// <summary>Queues a bucket use on a block (FIFO). Overflow rejects the newest.</summary>
    public bool SubmitBucket(in BucketIntent intent) => _buckets.Submit(intent);

    public bool TryConsumeBucket(out BucketIntent intent) => _buckets.TryConsume(out intent);

    /// <summary>Queues a throwable or block-targeted item use (FIFO). Overflow rejects the newest.</summary>
    public bool SubmitItemUse(in ItemUseIntent intent) => _itemUses.Submit(intent);

    public bool TryConsumeItemUse(out ItemUseIntent intent) => _itemUses.TryConsume(out intent);

    /// <summary>
    /// Queues an action taken with the held item, carrying the client's claim about that slot (FIFO, overflow rejects the newest).
    /// The loop checks the claim before it becomes an attack, interact, release, use or selection (ADR §183).
    /// </summary>
    public bool SubmitHeldAction(in HeldAction action) => _heldActions.Submit(action);

    public bool TryConsumeHeldAction(out HeldAction action) => _heldActions.TryConsume(out action);

    /// <summary>Queues a rearrange ISR (FIFO). Overflow rejects the newest.</summary>
    public bool SubmitInventoryStack(in InventoryStackIntent intent) => windows.SubmitInventoryStack(intent);

    public bool TryConsumeInventoryStack(out InventoryStackIntent intent) => windows.TryConsumeInventoryStack(out intent);

    /// <summary>A message already validated by ChatProtocol; fanned out by ChatSystem (FIFO, overflow rejects the newest, §54).</summary>
    public bool SubmitChat(string message) => _chat.Submit(message);

    public bool TryConsumeChat(out string message)
    {
        if (_chat.TryConsume(out message)) return true;
        message = "";
        return false;
    }

    /// <summary>
    /// A command line for the loop to run (ADR §205); false when <see cref="MaxPendingCommands"/> are already waiting.
    /// <paramref name="origin"/> is the CommandRequest's, which the answer echoes (ADR §211); null for a slash line typed in chat.
    /// </summary>
    public bool SubmitCommand(string line, CommandRequestOrigin? origin = null) => _commands.Submit(new CommandRequest(line, origin));

    public bool TryConsumeCommand(out CommandRequest request) => _commands.TryConsume(out request);

    /// <summary>Overwrite-latest runtime mode (§52). Applied on the GameLoop, not by handlers.</summary>
    public void SubmitGameMode(GameMode mode, Authorization? issuer = null)
    {
        if (isDead()) return;
        _gameMode.Submit(new GameModeRequest(mode, issuer));
    }

    /// <summary>No pending change reports the current mode (not <c>default</c>) so callers always get a real value.</summary>
    public bool TryConsumeGameMode(out GameModeRequest request) => _gameMode.TryConsume(new GameModeRequest(currentGameMode(), null), out request);

    /// <summary>Client Respawn CLIENT_READY / PlayerAction RESPAWN: overwrite-latest one-shot.</summary>
    public void SubmitRespawn()
    {
        if (!isDead()) return;
        _respawn.Submit();
    }

    public bool TryConsumeRespawn() => _respawn.TryConsume();

    /// <summary>PlayerAction DimensionChangeSuccess: the client finished loading the dimension it was sent to (ADR §303). One-shot.</summary>
    public void SubmitDimensionChangeDone() => _dimensionChangeDone.Submit();

    public bool TryConsumeDimensionChangeDone() => _dimensionChangeDone.TryConsume();

    /// <summary>
    /// Client confirmation after PLAYER_SPAWN. The network thread records only this one-shot; the gameplay owner performs the visible
    /// join/session transition in ChunkStreamSystem.
    /// </summary>
    public void SubmitSpawnReady() => _spawnReady.Submit();

    /// <summary>
    /// The client completed the resource-pack stage (ADR §190). The network thread records only this one-shot; the loop sends the world
    /// entry (<c>JoinSystem</c>).
    /// </summary>
    public void SubmitWorldEntry() => _worldEntry.Submit();

    public bool TryConsumeWorldEntry() => _worldEntry.TryConsume();

    public bool TryConsumeSpawnReady() => _spawnReady.TryConsume();

    /// <summary>
    /// Network-to-gameplay handoff for one attack swing. <paramref name="targetActorRuntimeId"/> is populated only by ItemUseOnActor;
    /// reach and target ownership remain tick-validated.
    /// </summary>
    public void SubmitAttackIntent(long? targetActorRuntimeId = null) => _attack.Submit(targetActorRuntimeId);

    /// <summary>Consumes a pending attack whatever its target; production consumers use the targeted overloads, this one lets tests assert nothing was left pending.</summary>
    public bool TryConsumeAttackIntent() => _attack.TryConsume(out _);

    /// <summary>
    /// Consumes an attack only when it was untargeted or named this actor. A targeted wire attack must never be claimed by another
    /// nearby actor merely because that system ticks first.
    /// </summary>
    public bool TryConsumeAttackIntent(long expectedTargetActorRuntimeId, bool allowUntargeted = true) =>
        _attack.TryConsumeIf(target => target is null ? allowUntargeted : target.Value == expectedTargetActorRuntimeId, out _);

    /// <summary>
    /// Strict targeted variant for consumers whose candidate set contains players: an absent target can never be promoted into a hit.
    /// <paramref name="isKnownTarget"/> lets the caller resolve the id against its own index without pre-selecting a candidate; this
    /// only consumes when the pending target resolves to something the caller owns, so an id from a different owner (a mob, in the
    /// shared RuntimeId space) is left for that owner's own system.
    /// </summary>
    public bool TryConsumeTargetedAttackIntent(Predicate<long> isKnownTarget, out long targetActorRuntimeId)
    {
        if (_attack.TryConsumeIf(target => target is { } id && isKnownTarget(id), out var consumed))
        {
            targetActorRuntimeId = consumed!.Value;
            return true;
        }

        targetActorRuntimeId = default;
        return false;
    }

    /// <summary>Network-to-gameplay handoff for the first short-lived projectile slice.</summary>
    /// <summary>Network-to-gameplay handoff for eating the held food stack (Phase XI.1).</summary>
    public bool SubmitEatIntent(int slot = -1, InventorySlot? stack = null) =>
        _foodUse.Submit(new FoodUseIntent(slot, stack, false));

    public bool SubmitCancelFoodUse()
    {
        if (!_foodUse.Submit(new FoodUseIntent(-1, null, true))) _cancelFoodUseOverflow.Submit();
        return true;
    }
    public bool TryConsumeFoodUse(out FoodUseIntent intent)
    {
        if (_foodUse.TryConsume(out intent)) return true;
        if (!_cancelFoodUseOverflow.TryConsume()) return false;
        intent = new FoodUseIntent(-1, null, true);
        return true;
    }

    /// <summary>Start or release the held bow or crossbow (ADR §401); submitted on the loop by the held-action step.</summary>
    public bool SubmitRangedUse(in RangedUseIntent intent) => _rangedUse.Submit(intent);

    public bool TryConsumeRangedUse(out RangedUseIntent intent) => _rangedUse.TryConsume(out intent);

    /// <summary>
    /// Network-to-gameplay handoff for a non-attack actor interact (Phase XVIII): right-click on an entity. Carries only the target's
    /// runtime id; which gameplay system owns that id is resolved on the tick, one candidate system at a time.
    /// </summary>
    public void SubmitInteractIntent(long targetActorRuntimeId) => _interact.Submit(targetActorRuntimeId);

    /// <summary>Consumes the pending interact only if it targets <paramref name="expectedTargetRuntimeId"/>; otherwise leaves it for another system.</summary>
    public bool TryConsumeInteractIntent(long expectedTargetRuntimeId) =>
        _interact.TryConsumeIf(target => target == expectedTargetRuntimeId, out _);
}

/// <summary>A command line waiting for the loop, with the request origin its answer echoes (ADR §211).</summary>
readonly record struct CommandRequest(string Line, CommandRequestOrigin? Origin);

/// <summary>Who asked, as the client named it in CommandRequest: its uuid, request id and unique id.</summary>
readonly record struct CommandRequestOrigin(Guid Uuid, string RequestId, long PlayerUniqueId);
