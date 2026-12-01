# ADR §215 — The target of `/op` and `/deop` is told its new permissions

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §215`. Builds on ADR §211 (UpdateAbilities carries the permission level from the principal) and ADR §214 (`/op`, `/deop`).

**Context:** The client learns its permission level from StartGame and UpdateAbilities, and the commands it may run from AvailableCommands. Zenith sent all three only when a player joined (and UpdateAbilities again on a game-mode change). After `/op` or `/deop` the server's decisions changed at once, but the client kept the old level and the old command list until it rejoined: a new operator saw no operator commands, and a de-opped one still saw commands the server would refuse.

**Choice:** When `/op` or `/deop` changes someone, on the game loop and after the new policy is installed (so every value is read from the new state), the target's client is sent:
- **UpdateAbilities** through `Entity.SendLocalAbilities` with the target's current game mode. It reads the permission level from the authority when it builds the packet (ADR §211), so the level is the new one.
- **AvailableCommands**, built per player by `BedrockCommandAdapter.CreateMetadata` from the catalog and the authority's answer for that player's principal, so the list matches what execution would allow. The new port call `Chat.SendAvailableCommands()` (`ChatProtocol` over `CommandProtocol.SendAvailableCommands()`) builds and sends it, and the join sequence now sends the same packet through the same method, so the two cannot drift.
- **A chat line** "You have been opped" or "You have been de-opped". Someone who changes themselves is not sent the line: the command's own answer says it.

A refused command (not online, untrusted, nothing to change, save failed) sends the target nothing.

**Why:** The client gates operator UI and command autocomplete by what the server last told it. Telling it the moment the policy changes keeps what the player sees and what the server enforces the same, which is the point of ADR §211.

**Invariants:** `OperatorCommandTests`:
- opped and de-opped targets each receive abilities, the command list and the message, in that order of effect, on the recorded client port;
- someone who changes themselves gets the abilities and the list but not the chat line;
- a refused command sends the target nothing;
- on the real protocol, the target's wire carries UpdateAbilities, a text packet and the (frame-splitting) command list, and the level and the list are computed from the new policy.

**Non-goals:**
- The abilities packet is resent with the same flying default a game-mode change uses. The server does not track whether a creative player is flying (ADR §97: RequestAbility neither mutates nor is remembered), so a creative player who is opped while standing may be shown as flying until they toggle it.
- The command permission level inside the abilities stays Normal (ADR §211): without a BDS capture of an operator's join, the value BDS gives an operator there is unknown.
- Telling other players. BDS's PlayerList and other peers' views do not depend on the operator flag.
- The exact BDS wording of the target's message; "You have been opped" is a plain string kept minimal.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Gameplay/Ports/ClientPorts.cs`, `Protocol/{ChatProtocol,CommandProtocol}.cs`, `Session/JoinSequence.cs`, `Gameplay/Commands/CommandRuntime.cs`, `zenith.Tests/OperatorCommandTests.cs`.
