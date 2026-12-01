# ADR §211 — The permission level comes from the principal, and a command request is answered with CommandOutput

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §211`. Phase 9c of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit found, and the code confirmed:
- **StartGame told every player they were an operator** (`PlayerPermissions = Operator`), while UpdateAbilities said member. BDS's capture says member for an ordinary player (StartGame 009, UpdateAbilities 029). The client shows operator-only UI from that level, and it disagreed with what the server would allow.
- **A command was answered with a toast.** BDS and Dragonfly answer a CommandRequest with a CommandOutput packet that echoes the request's origin. The client pairs the two, shows the answer in chat, and marks failures.

**Choice:**
- **The permission level is the principal's** (`PermissionAuthority.IsOperator`): operator when the policy lists the identity and its trust may hold durable privilege (ADR §204), member otherwise. StartGame and UpdateAbilities both read it when they are sent.
- **A CommandRequest is answered with `CommandOutputPacket` (0x4F)**, in Falcon's 2225 layout: the request's origin, output type `alloutput`, a success count, one message, no data. The message is marked successful unless the command was rejected.
- **The command intent carries the request's origin** (`CommandRequestOrigin`: uuid, request id, unique id), as plain values the domain can hold (ADR §49).
- **A slash line typed in chat** (an automation path; a real client sends CommandRequest) has no request to answer, so it gets a system message.

**Why:** The client should see the same authority the server enforces, and command answers should travel the way the client expects them.

**Invariants:**
- `CommandOutputPacketTests`: the CommandOutput layout; only a listed identity of a trusted kind is an operator; StartGame defaults to member.
- `CommandsOnTheLoopTests.A_command_request_is_answered_with_its_origin`: both answers echo the origin, an unknown command is not a success, and no toast is sent.
- `StartGameWireTests` still pins the raw-byte encoding, with the operator level set explicitly.

**Non-goals:**
- The command permission level in the abilities stays Normal (0). Without a BDS capture of an operator's join, the value BDS gives an operator there is unknown.
- Results that `EntityCommandSystem` and `GameModeSystem` report on a later tick are still toasts: by then the request has been answered.
- `/op`, `/deop` and changing the policy at runtime are missing features, not part of this fix.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Gameplay/Permissions/PermissionAuthority.cs`, `Packets/{StartGamePacket,AbilityData,UpdateAbilitiesPacket,CommandOutputPacket,ProtocolInfo}.cs`, `Protocol/{EntityProtocol.Lifecycle,WorldProtocol,ChatProtocol}.cs`, `Player/PlayerIntents.cs`, `Gameplay/Ports/ClientPorts.cs`, `Gameplay/Commands/CommandSystem.cs`, `Session/Handler/InGameSessionHandler.cs`, `zenith.Tests/{CommandOutputPacketTests,CommandsOnTheLoopTests,StartGameWireTests}.cs`.
