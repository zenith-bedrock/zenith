# ADR §213 — A command answered on a later tick answers the request, once, with the real outcome

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §213`. It finishes what ADR §211 left as a non-goal.

**Context:** ADR §211 made `CommandSystem` answer a CommandRequest with a CommandOutput. Two answers were still toasts:
- `EntityCommandSystem` told the caller how many targets a queued command reached with `SendToast`.
- `GameModeSystem` toasted the new mode to the target.

A command whose effect happens on a later tick therefore got two replies, in the wrong shapes: `CommandSystem` answered at once with the `Accepted` feedback ("Queued for @s."), and the owner's toast followed a tick later. BDS answers a command once, with its real outcome.

**Choice:**
- **An `Accepted` command is not answered by `CommandSystem`.** Its effect belongs to an owner, and the owner sends the one CommandOutput when it applies or refuses the work. Every other outcome (`Applied`, `Rejected`) is answered at once, as before. The `Accepted` feedback message is still returned by `CommandRuntime.Execute`, for callers that read it (tests, a future console), but it is no longer sent to the client.
- **The work an accepted command queues carries a `CommandReply`**: the caller's `Principal` and the request's `CommandRequestOrigin` (null for a slash line typed in chat), as plain values (ADR §49). `CommandInvocation.Reply` hands it to the handler. The queue entries that carry it are `EntityCommand` and the `MobSpawner` request.
- **`CommandAnswers` sends the answer**: a CommandOutput echoing the origin, or `Chat.SendSystem` when there is none. For a reply that crossed a tick it finds the caller again by value (runtime id and uuid, in game), so a caller who left, or a later login that reused the identity, hears nothing. `AuthorityGate.Answers` exposes it to the owners.
- **The owners answer:**
  - `EntityCommandSystem`: success when at least one target was changed, a failure for "No targets matched.", "Nothing to change." and a refused grant.
  - `MobSpawner`: success "Summoned <mob>." after the spawn, a failure "You do not have permission." when the owner-side recheck refuses it. A spawner built without a gate (tests) answers nothing.
- **`/gamemode <name>` and `/effect ... <name>` take the road a selector takes.** They queued an intent straight onto the target's own mailbox. That mailbox keeps only the latest value, drops a submission while the target is dead, and is also written by other systems, so a command's reply could be lost without any owner seeing it. A plain name is already a selector (`TargetSelector.Named`), so these commands now queue an `EntityCommand` like `/kill` and the selector forms do: one owner resolves the target on the loop, rechecks the grant for self versus others (ADR §205), submits the intent without a reply, and answers the caller. A command aimed at a dead player now answers "No targets matched.", where the intent used to be dropped silently.
- **`GameModeSystem` no longer toasts.** When the change was issued by someone else, the target is told in chat ("Your game mode has been updated to Creative"); a change a player made on themselves needs no second message, since the CommandOutput is that answer.
- **No command result is sent as a toast any more.** The one remaining `SendToast` is the session handler's "Too many commands at once", which refuses before a command exists and so has no origin to answer.

**Why:** The client pairs a CommandOutput with its request and shows it as the command's result. One answer, sent when the outcome is known, is what it expects and what the player should read. Carrying the reply as values keeps the domain clear of packets, and answering from the owner means the answer reflects what really happened (a grant revoked in between, a selector that matched nobody) instead of a promise.

**Invariants:** `DeferredCommandAnswerTests`:
- an accepted command is answered once, by the owner, echoing the origin; nothing is sent when it is queued, and applying the mode adds nothing;
- a command that reached nobody answers with a failure;
- a chat-typed line gets a system message instead;
- a summon answers on spawn and answers a refusal when the grant was revoked in between;
- a caller who left is not answered;
- someone else's mode change tells the target in chat, one's own says nothing, and no toast is sent.

`CommandsOnTheLoopTests` and `CommandRuntimeExecuteTests` keep covering the immediate answers and the grant rechecks.

**Non-goals:**
- A target that disconnects between the tick that queued the command and the tick that applies it. The `EntityCommandSystem` answer counts targets when it hands the work to them, and a target removed after that loses its mailbox with it. The answer is not revised.
- Answering a command that a *module* binds and returns as `Accepted` without carrying `Reply`. The contract is documented on `CommandOutcome.Accepted`; `ProtectModule`, the only module command, answers at once.
- Per-target messages (BDS prints one line for each player a command changes). One count line is kept.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Gameplay/Commands/{CommandReply,CommandBinding,CommandRuntime,CommandSystem,EntityCommands}.cs`, `Gameplay/Entities/{EntityCommandSystem,MobSpawner}.cs`, `Gameplay/Replication/GameModeSystem.cs`, `Gameplay/Permissions/AuthorityGate.cs`, `zenith.Tests/{DeferredCommandAnswerTests,CommandRuntimeExecuteTests,SelectorTests,EffectRulesTests,IntentTestFixture}.cs`.
