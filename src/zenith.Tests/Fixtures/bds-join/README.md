# BDS join capture (test fixtures)

These are packet bodies (the bytes after the packet id) that a stock BDS 1.26.63.1 (protocol 2225) sent to an offline client during join. They were captured by `bds-reference/capture.ts` into `bds-reference/out/join/`, and each file here keeps that capture's name. Golden tests decode a body, re-encode it with Zenith's packet model, and require the same bytes back (ADR §195).

| File | sha256 |
|---|---|
| `005_player_list.bin` | `dc91e2799715dba2b3f750c0300d7203713f53a5a0266ec98f90e175bb564ae4` (BDS sent the same body again as `031`) |
| `024_set_spawn_position.bin` | `58c672bc493bca4cfc4cf7d846cb4cf89432c53139267c4cd3394f0551a90005` |
| `028_update_adventure_settings.bin` | `15f2f1a4339f5f2a313b95015cad8124d054a171ac2f31cf529dda7cfb6a38b4` |
| `029_update_abilities.bin` | `84e470f19c156b62d9d91aff7d3cabd949ea3bbb568a92b1f00eb50879cafae0` (BDS sent the same body again as `032`) |
| `030_game_rules_changed.bin` | `3311c6e8e29e0091f0ce4a039ca62912a41c37f7b5f867d937bd6820193603b9` |
| `009_start_game.bin` | `5adda54a2f7804fef9f65df36a3d39b909fa4255bffcd3b524656c38a236bb94` |

| `048_respawn.bin` | `81e41543014a2a34946303a62cdd112592635f4c3846a00b8678ae89d3c22db9` |
| `049_respawn.bin` | `db3b8571213749594db12fc1ba7df6fdcfb0e5b4c1a1ce55fa94fe9b9f55607f` |
| `052_respawn.bin` | `7255530306c973894f264bf092b0507c694561f9dbd4d08a5733403011b40b77` |
| `054_play_status.bin` | `88185d128d9922e0e6bcd32b07b6c7f20f27968eab447a1d8d1cdf250f79f7d3` |

Only bodies that a golden test reads are copied here.
