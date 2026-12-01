# ADR §210 — Wire values without a capture follow Falcon and the schema

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §210`. Phase 9c of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 packet audit found five values the BDS join capture does not cover, where Zenith differed from Falcon's 2225 codec or the protocol schema:
- **UpdateAttributes defaults.** `Entry()` copied min, max and the current value into the default fields, so a hurt player was told their default health was 5.
- **Empty Text.** An empty message went out as `""`. Falcon writes one space.
- **InventoryTransaction bound.** The decoder refused more than 64 actions; the schema allows 100.
- **ItemStackResponse filtered name.** It was written as an empty string where the field is an optional (a presence bool, then the string). The bytes were the same (`00`), but filling it in would have broken the layout.
- **SetActorData name branch.** It dropped the using-item flag, which AddPlayer passes.

**Choice:**
- **An attribute's default is its own:** default minimum 0, with the default maximum and value Dragonfly sends (health 20/20, hunger 20/20, saturation 20/20, exhaustion 5/0, absorption max/0, movement max/0.1, level 24791/0, experience 1/0). The current value and maximum stay the domain's.
- **An empty Text message is one space.**
- **InventoryTransaction (and the legacy actions in PlayerAuthInput, which share the constant) accept up to 100 actions.**
- **The filtered name is written as an absent optional.**
- **The name branch passes `UsingItem`.**

**Why:** Where BDS was not captured, the 2225 codec Falcon ships and the protocol schema are the best evidence of what the client expects. Dragonfly is the reference for the attribute defaults, which neither of them fixes.

**Invariants:** `WireValuesFromReferenceTests`:
- a hurt player's health default is 20, and the spawn defaults are the table above;
- an empty Text encodes one space;
- the action bound is 100;
- the name metadata differs with `UsingItem`.

`InventoryTransactionDtoTests` still refuses `MaxActions + 1`. The filtered name has no byte test, because absent and empty encode the same byte.

**Non-goals:** Capturing these packets from BDS: the next capture run can turn them into golden tests.

**Deferred:** None.

**Verification:** Full suite.

**Status (December 2026):** Shipped. `Packets/{UpdateAttributesPacket,TextPacket,InventoryTransactionPacket,ItemStackResponsePacket,SetActorDataPacket}.cs`, `zenith.Tests/WireValuesFromReferenceTests.cs`.
