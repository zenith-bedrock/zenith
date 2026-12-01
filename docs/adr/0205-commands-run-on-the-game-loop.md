# ADR §205 — Commands run on the game loop

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §205`. Phase 9b of `plans/fidelity-2026-11-30.md`. This closes the last item phase 1 left open (ADR §183: "commands still run on the network thread", ADR §100).

**Context:** The phase 9 audit found, and the code confirmed, that the session handler ran each command line on the network thread (`InGameSessionHandler.HandleCommandLine` → `CommandRuntime.Execute`). Most handlers only submit intents or use thread-safe stores, but not all:
- `/weather` called `WeatherState.Set`, which writes several loop-owned fields without a lock. It raced with `WeatherSystem` advancing the cycle and with the save encoding them. Timers and flags could tear, and the cycle could undo what the command had just set.
- The caller's position, which the loop owns, was read on the network thread.
- RakNet and the NetherNet runner are two network threads, so two commands could run at the same time.
- The raw command line went into the log unescaped, so a newline could forge a log line.
- Nothing bounded how fast a client could send commands.

**Choice:**
- **The handler records the command line** as a player intent (`PlayerIntents.SubmitCommand`, at most `MaxPendingCommands` = 4 waiting) and decides nothing. When the queue is full it tells the sender so directly; that touches no authoritative state (ADR §97).
- **`CommandSystem` runs each line on the loop**, after chat: it calls `CommandRuntime.Execute` and sends the result to the sender as a toast. Every command handler therefore reads and writes loop state from the loop: weather, position, rules, entities.
- **The logged line is JSON-escaped.**

**Why:** Thread ownership (ADR §183) says gameplay state has one writer, the loop. The alternative, a lock on each piece of state a command touches, would have to cover every future command; running on the loop covers them by construction. The cost is one tick of latency, invisible to a player typing a command. Dragonfly runs commands on its world goroutine for the same reason.

**Invariants:** `CommandsOnTheLoopTests`:
- a submitted command runs only on `CommandSystem`'s tick and answers the sender;
- a player cannot queue more than four;
- no session handler calls `Commands.Execute` (source test).

`GameplayCompositionTests` pins `CommandSystem` after `ChatSystem`.

**Non-goals:** BDS sends a `CommandOutput` packet in reply; Zenith still answers with a toast. Fixing that belongs to the wire step (9c).

**Deferred:** None.

**Verification:** Full suite.

**Status (November 2026):** Shipped. `Gameplay/Commands/CommandSystem.cs`, `Player/PlayerIntents.cs`, `Session/Handler/InGameSessionHandler.cs`, `Server/Composition/{GameplayComposition,ServerRuntime,PlayerInputModule}.cs`, `zenith.Tests/{CommandsOnTheLoopTests,GameplayCompositionTests}.cs`.
