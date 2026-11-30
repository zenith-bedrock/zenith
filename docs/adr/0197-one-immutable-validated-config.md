# ADR §197 — One immutable config, normalized and validated once

> Part of the [decision log](README.md). Code and docs cite this record as `ADR §197`. Phase 8d of `plans/codebase-diagnosis-2026-11-28.md` (S11).

**Context:** Measured at `adfa55d`.
- **Validation changed the config it checked.** `ServerConfig.Validate()` both normalized in place and threw. It trimmed and lower-cased the transport and the terrain, filled in the NetherNet listen URL and ICE port range, and replaced the auth accept list.
- **It ran three times** at boot: in the loader, in `Program.cs` after the environment override, and in `ZenithServer`.
- **The auth answers depended on it.** `AuthSection` kept the accepted modes in a private set that only `NormalizeAndValidate` filled. A config that had not been through it allowed no login mode at all. So `LoginIdentity` called `NormalizeAndValidate` on every login, which rewrote the server's shared config from the network thread. Four test files repeated it "as the config loader does at boot".
- **Tests changed the running server's config.** For example `fx.Context.Config.Server.Gamemode = ...` and `Auth.Accept = ...` after the server was composed.

**Choice:**
- **Every section and the config itself are records with `init` properties.** YamlDotNet still fills them, since it sets properties through reflection.
- **`Validated()` is the one place that normalizes and validates.** It runs the original checks in their original order, with the same messages, and returns a new config with `IsValidated` set. The source is never changed.
- **Derived values come from the data.** `AllowsXbox`, `AllowsSelfSigned`, `AllowsOfflineFallback`, `RequireStrictXbox` and the accept summary are read from `Accept` itself, so an unvalidated config answers the same as a validated one. The login no longer touches the config.
- **Loading.** `ServerConfigLoader.Load` reads or creates the file, applies the environment (`ServerConfigOverrides.WithEnvironment` returns a new config) and validates once. `ZenithServer` validates only a config that is not validated yet, which is one built in code by a test or an embedded host. Every path therefore validates exactly once.
- **A test that needs other settings passes a config to `IntentTestFixture`.** It no longer edits the live one.

**Why:**
- A config that every thread reads must not change after boot. One that changes only through a validation call is a trap: forget the call and auth refuses everyone.
- **Alternatives.** A separate validated DTO would duplicate about 60 settings. A freeze flag on mutable classes would only fail at run time. Records with `init` make the compiler refuse every write after construction, which is how the 84 writes in tests and benchmarks were found.
- **Reference servers.** Dragonfly builds its `Config` once from the user config (`UserConfig.Config()`) and treats it as a value afterwards. PocketMine reads `server.properties` into a config object at boot.

**Invariants:** `ServerConfigImmutabilityTests`:
- validating returns a new config and leaves the source unchanged;
- auth answers the same before and after validation, and the LAN default allows offline with no validation step;
- the loaded config is validated;
- only `ServerConfig.cs` (the loader) and `ZenithServer.cs` call `Validated`.

The compiler refuses any write to a section after construction.

**Non-goals:**
- The lists and dictionaries inside sections (`Accept`, permissions, NetherNet addresses) are still `List`/`Dictionary`. Their references are fixed, but the collections are not frozen. No production code writes them; making them read-only types needs YamlDotNet to deserialize into them, which this change did not take on.
- Reloading the config at run time.

**Deferred:** None.

**Verification:** Full suite and Benchmarks build. The config tests kept their error-message assertions unchanged apart from the call (`Validated()` for `Validate()`).

**Status (November 2026):** Shipped. `Server/{ServerConfig,ServerConfigOverrides,ZenithServer}.cs`, `Program.cs`, `Session/LoginIdentity.cs`, `zenith.Tests/IntentTestFixture.cs`, the config tests, and `zenith.Benchmarks/RuntimeLoadHarness.cs`.
