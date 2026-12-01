# ADR §212 — Command enum names are unique, and more join packets are pinned to the capture

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §212`. Phase 9c of `plans/fidelity-2026-11-30.md`.

**Context:**
- **Duplicate enum names.** The phase 9 audit found several AvailableCommands enums with the same name: `/effect`'s give and clear actions, and `/diagnostics`' actions, were all `action`. The client keys enums by name, so it could confuse their values.
- **Unpinned packets.** Several join packets in the BDS capture still had no golden test: PlayStatus (054), Respawn (048, 049, 052) and GameRulesChanged (030).

**Choice:**
- **No two enums share a name** (`BedrockCommandAdapter.AddFixedEnum`). An enum with the same name and the same values is reused. A name already taken by other values gets a numbered suffix (`action2`, …). Parameters keep their own names, which is what the client shows.
- **Golden tests for the remaining cheap join packets:**
  - PlayStatus encodes to BDS's body.
  - The three Respawn bodies match Zenith's layout. The position is BDS's world, so it is read from the capture.
  - BDS's 39 game rules decode, consume every byte and re-encode to the same bytes.

**Why:** An enum's name is its identity on the wire. Every value the capture shows should be pinned, so a regression fails a test instead of reaching a client.

**Invariants:**
- `BedrockCommandAdapterTests.Enum_names_are_unique_and_identical_enums_are_shared`.
- `JoinSmallPacketsBdsGoldenTests`: PlayStatus, Respawn ×3 and GameRulesChanged, against fixtures 030, 048, 049, 052 and 054.

**Non-goals:**
- **InventoryContent (041–044):** every slot in the capture is empty, so a golden test would pin little and needs a decoder; it is left until a capture with items exists.
- **AvailableCommands (047):** a byte-equal test needs the BDS command set; the string type it shows is pinned by ADR §209.
- **CraftingData (046):** ADR §195 rules out a byte-equal re-encode.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Session/BedrockCommandAdapter.cs`, `zenith.Tests/{BedrockCommandAdapterTests,JoinSmallPacketsBdsGoldenTests}.cs`, `zenith.Tests/Fixtures/bds-join/{030,048,049,052,054}*.bin`.
