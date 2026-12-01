# ADR §208 — The skin relay is rate-bounded and the server decides whether a skin is trusted

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §208`. Phase 9b of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit found, and the code confirmed, two problems in the mid-game skin relay (`PlayerSkin` → `PeerRelaySystem`):
- **No rate.** Every PlayerSkin a client sent went to every peer on the next tick. A skin is up to a whole decompressed batch (`NetworkSession.MaxDecompressedSize`, 2 MiB), and up to eight relays could wait per tick, so one client could make the server send gigabytes a minute to its peers.
- **The client chose the trusted flag.** The relay forwarded the packet's `trusted_skin` flag, and the join copied `TrustedSkin` from ClientData. A self-asserted or ephemeral login, which no one vouches for, could have peers show its skin as trusted.

**Choice:**
- **One skin relay per subject every `PeerRelaySystem.SkinCooldownTicks` (100 ticks, five seconds).** A change that arrives during the cooldown replaces the one waiting (`NetworkSession.PendingSkin`) and is relayed when the cooldown ends, so peers always end on the skin the player last chose.
- **The size cap is the batch cap.** A PlayerSkin cannot be larger than the 2 MiB decompressed batch it arrives in, and the image edges are already capped (`SerializedSkin.MaxImageEdge`). With the cooldown, a subject costs each peer at most 2 MiB every five seconds.
- **The server decides trust** (`PeerRelay.IsTrustedSkin`). The client's flag counts only for an `Authenticated` identity, at join and mid-game; a self-asserted or ephemeral identity never has a trusted skin.

**Why:** A cosmetic fan-out must cost the server in proportion to its peers, not to how fast one client sends. Dropping changes during the cooldown would leave peers on a stale skin. Trust is something Mojang vouches for; without that, the claim is the client's word.

**Invariants:** `SkinRelayTests`:
- three changes in one tick relay once, the last;
- a change during the cooldown waits, and the latest lands when it ends;
- an ephemeral identity's trusted claim is refused; only Authenticated plus a claim is trusted.

**Non-goals:** Whether BDS applies its own rate to PlayerSkin was not measured; the five seconds is Zenith's bound, not a vanilla value.

**Deferred:** None.

**Verification:** Full suite.

**Status (November 2026):** Shipped. `Session/{PeerRelaySystem,PeerRelay,NetworkSession}.cs`, `Session/Handler/{InGameSessionHandler,LoginSessionHandler}.cs`, `zenith.Tests/SkinRelayTests.cs`.
