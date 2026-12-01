# ADR §206 — NetherNet LAN drops a bad datagram on its own and checks who continues a negotiation

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §206`. Phase 9b of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 audit found, and the code confirmed, two problems in the NetherNet LAN signaling:
- **One bad datagram stopped the tick.** `PacketSerializer.Decode` throws `DiscoveryException` on a bad checksum, size or type. `DiscoveryException` derives from `NetherNetException`, not `SignalingException`, and `LanSignaling.ReceiveAll` caught only the latter. One malformed datagram escaped `NetherNetServer.Tick`, which skipped the negotiator, the session opening and the session manager for that tick, and was logged as an error with a stack trace. Anyone on the LAN could starve every NetherNet session by sending garbage to UDP 7551 every few milliseconds.
- **Any host could interfere with a negotiation.** Negotiations are keyed by (sender id, connection id). The discovery key is public by design, so another host could forge `CandidateAdd` or `ConnectError` and inject candidates into, or cancel, a negotiation it did not start.

**Choice:**
- **Each datagram is handled on its own.** `NetherNetException` (`DiscoveryException` and `SignalingException`), `FormatException` and `ArgumentException` drop that datagram with a debug line, and the loop goes on.
- **Only the offer's address can continue a negotiation.** `CandidateAdd` and `ConnectError` are honoured only from the address the offer came from (`LanConnection.Address`).

**Why:** A datagram is untrusted input, so its failure must stay its own. The LAN protocol authenticates nothing; the address is the one fact the server observed itself.

**Invariants:** `AxolotlLanTests.A_malformed_datagram_is_dropped_and_the_tick_goes_on`: garbage followed by a discovery request leaves `Tick` running, and the request is answered. With the old catch the test fails.

**Non-goals:** The slow-TLS-client stall in `PolledTlsStream.Dispose` (a MEDIUM in the plan).

**Deferred:** None.

**Verification:** Full suite (nethernet.Tests).

**Status (November 2026):** Shipped. `nethernet/Axolotl/Signaling/Lan/LanSignaling.cs`, `nethernet.Tests/Axolotl/AxolotlLanTests.cs`.
