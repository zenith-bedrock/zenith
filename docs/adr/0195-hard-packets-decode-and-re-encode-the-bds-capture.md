# ADR §195 — Hard packets decode and re-encode the BDS capture byte for byte

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §195`. Phase 8b of `plans/codebase-diagnosis-2026-11-28.md` (S10).

**Context:** Measured at `9f2f3e5`.
- **Covered by a BDS golden test:** ItemRegistry and CreativeContent (sha256 of the body, `JoinCatalogGoldenTests`), the join data (`JoinDataGoldenTests`) and a few small packets (`JoinSmallPacketsBdsGoldenTests`).
- **No golden test:**
  - StartGame was checked only by tail bytes and the order of join packets. It wrote about 60 of its fields as constants inside `Encode`.
  - PlayerList was checked only by reading fields back from Zenith's own encoding.
  - Neither packet had a decoder (ADR §194 removed their empty ones).

So nothing showed whether Zenith's model of these packets covers what BDS sends.

**Choice:**
- **The BDS join capture is a test fixture.** The bodies a golden test reads are copied from `bds-reference/out/join/` into `zenith.Tests/Fixtures/bds-join/`. Each file keeps its capture name, and the folder's README records its source and sha256.
- **A golden test decodes the body, requires every byte to be consumed, re-encodes it, and requires the same bytes back** (`StartGameBdsGoldenTests`). A field that is misread, skipped, written differently or not modelled fails.
- **StartGame models every field in wire order.**
  - Every constant became a field whose default is what Zenith sends, so Zenith's own encoding is unchanged.
  - The fields include the experiments, the data-driven block definitions (name and NBT properties), the property data and the server join information (gatherings, store entry point, presence; layout from Falcon's `StartGameTypes.cpp`).
- **PlayerList decodes what it encodes.** An entry keeps the trusted-skin flag as spelled and the profile hash, so a decoded entry re-encodes exactly.

**Why:** A round trip through the real BDS bytes proves Zenith's model of the layout, which tail-byte checks do not. Gophertunnel and Dragonfly get the same guarantee from one symmetric marshal function. A sha256 of Zenith's own output only proves that output equals BDS's, and here the two cannot be equal: they carry a different level name, seed, ids, rules and blocks.

**Findings the tests made visible** (recorded here; changing the server's behaviour for them is follow-up work):
- **BDS defines 98 data-driven vanilla blocks in StartGame**, for example `minecraft:light_gray_concrete_stairs`, with their component properties (about 72 KB). Zenith sends none. Whether the client needs them for those blocks has to be checked with a real client.
- BDS sends a server join information with all three parts absent. Zenith sends none.
- BDS sends a non-zero `ServerBlockStateChecksum` and `ServerAuthoritativeSound = true`. Zenith sends 0 and false (already listed in `docs/bds-differential-join.md`).
- **Trusted-skin flag:** BDS spells it `"true"` in lower case, while Mojang's schema names the values `Unset`/`False`/`True`. Zenith keeps sending `"True"`, which a real client accepts; there is no evidence about lower case from a server.
- **Player colour:** BDS sends `0xFFEDEDED` (bytes `ED ED ED FF`), so alpha is the last byte, as Zenith writes it. Red, green and blue are equal, so their order is still unproven (ADR §92).

**Invariants:** `StartGameBdsGoldenTests`:
- the BDS StartGame and PlayerList bodies decode with no byte left and re-encode to the same bytes;
- decoded values match what BDS sent: 39 game rules, 98 blocks, the spawn sentinel 32767 (a signed varint like X and Z, as Falcon writes it), and the player's name and colour.

`StartGameWireTests` and the join golden tests still pin Zenith's own encoding.

**Non-goals:**
- **AddPlayer:** the capture has one player, so BDS never sent it. A golden test needs a two-player capture.
- **CraftingData:** it cannot be byte-equal to BDS by design (ADR §185 progress notes: stations Zenith does not implement).
- **Sending the 98 block definitions:** a behaviour change, to be decided after a real-client check.
- Moving hand-written packets onto the generator (the next commit of phase 8b).

**Deferred:** None.

**Verification:** Full suite and Benchmarks build. The two fixtures total about 367 KB.

**Status (November 2026):** Shipped. `Packets/{StartGamePacket,PlayerListPacket}.cs`, `zenith.Tests/{StartGameBdsGoldenTests.cs,Fixtures/bds-join/}`, `zenith.Tests/zenith.Tests.csproj`.
