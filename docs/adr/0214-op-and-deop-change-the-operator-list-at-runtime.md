# ADR §214 — `/op` and `/deop` change the operator list at runtime, and the change is kept

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §214`. Builds on ADR §204 (which identities may hold privilege) and ADR §211 (the permission level is the principal's).

**Context:** Operators came only from `permissions.operators` in `zenith.yml`, read once at boot. BDS has `/op` and `/deop` (operator-only, by player name) and keeps the result in `permissions.json`. `PermissionAuthority.Replace` already swaps the policy whole, but nothing called it at runtime, and there was nowhere to keep a change.

**Choice:**
- **Two commands, `/op <player>` and `/deop <player>`**, behind one permission node, `zenith.command.op`, whose default is operators. The target is an online player named as the other player commands name one (`PlayerCommandArgument`). They run on the loop (ADR §205), which is the only writer of the operator list at runtime.
- **A Zenith-owned file keeps the change**: `zenith-operators.json` in the world data root (the same root `world.path` / `ZENITH_DATA` resolve for the world). It holds two lists of `{uuid, name}`, `opped` and `deopped`; the name is for a human reading the file, identity is the uuid. The user's `zenith.yml` is never rewritten.
- **The effective operators are `(configured ∪ opped) ∖ deopped`**, computed by `PermissionAuthority` (`OperatorOverrides.Apply`) and installed as a new `PermissionPolicy` (`WithOperators`, which keeps grants, denies and the trust switch). So `/deop` also removes an operator the configuration names, and `/op` after a `/deop` takes the entry back out. A later `Replace` (a reload of the configured policy) is merged with the saved changes the same way, so a reload cannot undo a command.
- **Saving comes first.** `SetOperator` writes the file (a temporary file that replaces the old one, so a crash leaves the old list or the new) and only then swaps the policy. When the disk refuses, the command answers "The operator list could not be saved; nothing changed." A file at boot that is not a valid list stops the boot with the path and the reason, rather than guessing who is an operator.
- **Only identities that may hold privilege can be opped (ADR §204).** `/op` on an `Ephemeral` target, or a `SelfAsserted` one while `trust-self-asserted` is off, answers "<name> cannot be an operator: the server cannot verify who they are." and changes nothing. `/deop` works on anyone.
- **Messages follow BDS:** "Opped: <name>", "De-opped: <name>". "<name> is already an operator." and "<name> is not an operator." when nothing would change. With no data root (an in-memory world) there is nowhere to keep the change, so the message says "(until restart)" instead of promising more than it does.
- **The first operator still comes from the configuration.** There is no console command in Zenith to bootstrap from.

**Why:** BDS's own commands for this, and a list that survives a restart, without the server editing a file the user wrote and comments on. A separate file keeps the user's `zenith.yml` as the base layer and the command's changes as a layer over it; deleting the file returns to the configuration. Saving before swapping keeps the file and the live policy from disagreeing after a failed write.

**Invariants:** `OperatorCommandTests`:
- `/op` and `/deop` change `PermissionAuthority.IsOperator`; a non-operator cannot run either and does not see them in its command suggestions;
- an ephemeral or self-asserted target is refused with the message above, and a self-asserted one is accepted when the policy trusts self-asserted identities;
- an opped player is still an operator after the policy is rebuilt from the file; a de-opped configured operator stays de-opped, also after a `Replace`; setting the state a player already has writes nothing;
- grants, denies and the trust switch survive a runtime change;
- a file that is not an operator list stops the authority from being built; a save that fails refuses the command and leaves the policy unchanged.

**Non-goals:**
- Opping a player who is not online. BDS takes a name that is offline too; Zenith identifies by uuid and has no name-to-uuid lookup for someone who is not connected, and a name typed by hand would let a self-asserted login claim the entry (ADR §204).
- A console, so no way to op the first operator without editing `zenith.yml`.
- Reloading `zenith.yml` or `zenith-operators.json` while the server runs; `Replace` exists but nothing calls it from a command.
- Multiple servers sharing one data directory: each process loads the file at boot and writes it whole.
- BDS's `permissions.json` format and its permission levels (visitor, member, operator, custom). Zenith has member and operator.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Gameplay/Permissions/{OperatorStore,PermissionAuthority,PermissionPolicy,PermissionNodes}.cs`, `Gameplay/Commands/CommandRuntime.cs`, `Server/Composition/{PermissionsComposition,ServerAuthority}.cs`, `deploy/zenith.yml`, `zenith.Tests/OperatorCommandTests.cs`.
