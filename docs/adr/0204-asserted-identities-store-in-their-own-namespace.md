# ADR §204 — Asserted identities store in their own namespace; admission by identity

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §204`. Phase 9b of `plans/fidelity-2026-11-30.md`. The user chose this option over blocking mixed modes.

**Context:** The phase 9 audit found, and the code confirmed:
- **Takeover of saved data.** A self-signed or offline login could take over any player's saved data. The UUID came from unverified claims (`identity`, `leguuid`, `SelfSignedId`), player data was loaded by that UUID whatever the trust, and PlayerList shows every UUID to every client. That applies whenever self-signed or offline is accepted, which the default config does (all three modes).
- **Admission compared names only.**
  - A login with an online name disconnected the online player without comparing identities, so a self-signed client could kick an Xbox player again and again.
  - Names matched case-sensitively.
  - Two sessions with one UUID and different names could be online together, duplicating items.
- **Names were not validated.** A self-asserted name came straight from the client, with no check for control characters, newlines or `§` codes.

BDS avoids all of this by making `online-mode` all or nothing. The user chose to keep Zenith's mixed mode and to separate the namespaces instead.

**Choice:**
- **`Player.StorageId` is where a player's data lives** (inventory, armour, offhand, player data, and their quarantine, ADR §203).
  - For an `Authenticated` identity it is the UUID.
  - For any other identity it is `PlayerStorageId.SelfAsserted(uuid)`: the first 16 bytes of SHA-256(`"zenith:self-asserted:"` + uuid), shaped as a version 8 UUID.

  A self-signed login that claims a verified player's UUID finds nothing of theirs, and the mapping is fixed as part of the world format.
- **`PlayerManager` keeps a name (case-insensitive) and a UUID online at most once,** and `Remove` removes only the instance it is given.
- **Admission:**
  - a login colliding on name or UUID is rejected;
  - the only exception is the same verified account (both `Authenticated`, same UUID), which closes its older session with "Logged in from other location", as BDS does;
  - an asserted identity never displaces anyone.
- **A self-asserted name must be 1–32 characters,** with no control characters, line separators, surrogates or `§`, and no surrounding spaces. Otherwise the login is refused with "Invalid player name". Xbox gamertags are vouched for by the issuer and are not re-checked.

**Why:**
- **Separate namespaces.** This keeps LAN and dev setups mixing Xbox and offline players working, while a verified player's data stays reachable only by that player.
- **Rejected alternative: blocking mixed modes, as BDS does.** It would keep keys unchanged, but it removes a combination people use.
- **Derived key instead of a prefix byte.** Deriving the id keeps the record key format unchanged.

**Migration:** Data that self-signed or offline players saved before this change sits under their raw UUID and is no longer loaded for them. It is not deleted: it stays in the world, recoverable by tooling, and a verified login with that UUID would find it. The user accepted this when choosing the option.

**Invariants:** `IdentityNamespaceTests`:
- a verified identity stores under its UUID, and an asserted one under the fixed derived id;
- a self-signed login claiming a verified UUID loads none of that player's inventory, while the owner still finds it;
- names are unique in any case, a UUID is online once, and removing someone else's instance removes nothing;
- a self-signed login with an online name is rejected and does not kick the online player;
- asserted names are validated.

**Non-goals:**
- Migrating existing self-signed saves.
- Making `online-mode` all or nothing.
- The PlayerSkin trust flag (phase 9b, later commit).

**Deferred:** None.

**Verification:** Full suite. Four tests now load by `player.StorageId` instead of the raw UUID (armour, inventory, experience and offhand reloads), since those players are not authenticated.

**Status (November 2026):** Shipped. `Player/{Player,PlayerStorageId,PlayerNames,PlayerManager}.cs`, `World/PlayerPersistence.cs`, `Session/Handler/LoginSessionHandler.cs`, `zenith.Tests/IdentityNamespaceTests.cs`.
