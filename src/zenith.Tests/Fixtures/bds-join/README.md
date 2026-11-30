# BDS join capture (test fixtures)

These are packet bodies (the bytes after the packet id) that a stock BDS 1.26.63.1 (protocol 2225) sent to an offline client during join. They were captured by `bds-reference/capture.ts` into `bds-reference/out/join/`, and each file here keeps that capture's name. Golden tests decode a body, re-encode it with Zenith's packet model, and require the same bytes back (ADR §195).

| File | sha256 |
|---|---|
| `005_player_list.bin` | `dc91e2799715dba2b3f750c0300d7203713f53a5a0266ec98f90e175bb564ae4` (BDS sent the same body again as `031`) |
| `009_start_game.bin` | `5adda54a2f7804fef9f65df36a3d39b909fa4255bffcd3b524656c38a236bb94` |

Only bodies that a golden test reads are copied here.
