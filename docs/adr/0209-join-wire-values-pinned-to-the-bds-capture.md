# ADR §209 — Join wire values are pinned to the BDS capture

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §209`. Phase 9c of `plans/fidelity-2026-11-30.md`.

**Context:** The phase 9 packet audit found no layout bugs: every hand-written body matches Falcon's 2225 codec and the five BDS captures. It did find values that differ from what stock BDS 1.26.63.1 sent in the join capture (`bds-reference/out/join`):
- **Command string type.** Zenith advertised string parameters as 58 (0x3a). Every string parameter in BDS's AvailableCommands (047) is `0x100038`, and 0x3a never appears.
- **Abilities.** Zenith marked 19 abilities as set (0x7FFFF) and gave survival players the WalkSpeed value bit. BDS (029, 032) marks all 20 as set (0xFFFFF, including VerticalFlySpeed) and sends survival values 0x3F. The speed values travel in the float fields.
- **SetSpawnPosition.** Zenith sent a world spawn whose causing block repeated the position. At join BDS (024) sends a player spawn point that is not set: type 0, INT_MIN for every coordinate, dimension 3.
- **UpdateAdventureSettings.** Zenith sent name tags on. BDS (028) sends `00 00 00 00 01`: name tags off, auto-jump on.
- **Trusted-skin flag.** Zenith wrote `"True"`/`"False"`; BDS (005) and Falcon write lowercase.
- **CraftingData.** Zenith wrote the unlocking requirement as absent. BDS (046) always sends it.

**Choice:**
- **String parameters use 0x38.**
- **20 abilities are marked set, and survival values are 0x3F.**
- **The join sends `SetSpawnPositionPacket.NoPlayerSpawnPoint()`**, BDS's packet. A causing block defaults to the INT_MIN sentinel (`SetSpawnPositionPacket.Unset`). The world spawn is the one StartGame carries.
- **UpdateAdventureSettings sends BDS's defaults.**
- **The trusted-skin flag is lowercase.** Decoding stays case-insensitive.
- **Each recipe carries an unlocking requirement**: present, context AlwaysUnlocked (1), no ingredients. That is Falcon's default.

**Why:** The base follows BDS. Where the capture shows the value, the capture decides, and a golden test pins it so it cannot drift.

**Invariants:**
- `JoinSmallPacketsBdsGoldenTests`: SetSpawnPosition, UpdateAdventureSettings and UpdateAbilities encode to the captured bodies (fixtures 024, 028, 029), and the string parameter type is 0x38.
- `AbilitiesPacketTests` (survival values 0x3F, name tags off), `PlayerListPacketTests` (lowercase flag) and `CraftingDataPacketTests` (the requirement's shape).

**Non-goals:** BDS gives many recipes context 0 with an ingredient list (the recipe book unlocks them when the player holds an ingredient). Zenith's recipe data does not carry those lists, so every recipe is AlwaysUnlocked: the recipe book shows all of them from the start. Reading the lists needs the BDS recipe data in Zenith's recipe source, which is a data import of its own.

**Deferred:** None.

**Verification:** Full suite.

**Status (November 2026):** Shipped. `Session/BedrockCommandAdapter.cs`, `Packets/{AbilityBits,AbilityData,DimensionId,SetSpawnPositionPacket,UpdateAdventureSettingsPacket,PlayerSkinPacket,PlayerListPacket,CraftingDataPacket}.cs`, `Protocol/WorldProtocol.cs`, `Gameplay/Ports/ClientPorts.cs`, `Session/JoinSequence.cs`, `zenith.Tests/{JoinSmallPacketsBdsGoldenTests,AbilitiesPacketTests,PlayerListPacketTests,CraftingDataPacketTests}.cs`, `zenith.Tests/Fixtures/bds-join/{024,028,029}*.bin`.
