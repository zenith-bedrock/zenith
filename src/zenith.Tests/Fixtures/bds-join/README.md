# BDS join capture (test fixtures)

These are packet bodies (the bytes after the packet id) that a stock BDS 1.26.63.1 (protocol 2225) sent to an offline client during join. They were captured by `bds-reference/capture.ts` into `bds-reference/out/join/`, and each file here keeps that capture's name. Golden tests decode a body, re-encode it with Zenith's packet model, and require the same bytes back (ADR §195).

| File | sha256 |
|---|---|
| `005_player_list.bin` | `dc91e2799715dba2b3f750c0300d7203713f53a5a0266ec98f90e175bb564ae4` (BDS sent the same body again as `031`) |
| `024_set_spawn_position.bin` | `58c672bc493bca4cfc4cf7d846cb4cf89432c53139267c4cd3394f0551a90005` |
| `028_update_adventure_settings.bin` | `15f2f1a4339f5f2a313b95015cad8124d054a171ac2f31cf529dda7cfb6a38b4` |
| `029_update_abilities.bin` | `84e470f19c156b62d9d91aff7d3cabd949ea3bbb568a92b1f00eb50879cafae0` (BDS sent the same body again as `032`) |
| `009_start_game.bin` | `5adda54a2f7804fef9f65df36a3d39b909fa4255bffcd3b524656c38a236bb94` |

Only bodies that a golden test reads are copied here.
