# CAD2VC

[![CI](https://github.com/TBQ333/CAD2VC/actions/workflows/ci.yml/badge.svg)](https://github.com/TBQ333/CAD2VC/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

CAD2VC converts 2D factory floor plans (`.dwg` / `.dxf`) into 3D layouts inside Visual Components 5.1 and 5.2.

The geometry solver runs offline as a standalone .NET 8 CLI (`ACadSharp`). It parses walls, columns, doors, windows, safety fences, work-cell dividers, and equipment footprints, trims 3D intersections, and writes a blueprint JSON file defined under [`schemas/`](schemas/). A dependency-free Python 3 plugin inside Visual Components validates that blueprint, looks up matching local library components, places geometry in batches, reads back the final bounds and angles, and supports per-group undo.

No Visual Components binaries, official eCatalog libraries, or customer CAD drawings are included in this repo.

## Status (`0.15`)

- **DWG/DXF decoding**: Extracts structural networks and openings (doors, rolling/sliding doors, windows, light curtains, conveyor pass-throughs) and holds ambiguous items or broken references (`UNKNOWN_UNITS`, `UNRESOLVED_XREF`, `BLOCK_CYCLE`) instead of guessing.
- **Dual-engine triage**: Runs the deterministic geometry solver with an optional local CPU classifier to flag multi-line walls, exterior contours, and open work-cell dividers for review.
- **Equipment replacement**: Searches local VC library assets or trusted `.vcmx` files, checks `0/90/180/270` deg rotation and `+X` front orientation, replaces full groups atomically, saves reusable mappings, and rebuilds contiguous straight roller conveyors.
- **Rollback**: Tracks only objects created in the current session, reads back placed transforms, and cleans up safely without touching unrelated scene items.

On a real industrial floor plan test in VC 5.2 (not shipped here), `014`–`015` placed 397 wall segments, 208 columns, 42 lintel-bearing openings, 87 open work-cell dividers, and 140 equipment positions (46 library matches, 18 straight roller conveyor sections, 76 dimensionally accurate placeholders) with 0 static collisions across 560,211 checks and 0 doorway intrusions across 44,478 checks. Placed base centers and heights stayed within 0.01 mm, and yaw within 0.0001 deg.

## Layout

- `engine/` — .NET 8 CAD decoder, spatial solver, 3D pre-trimming, CLI, and built-in self-tests
- `schemas/` — blueprint JSON contract shared between the engine and VC plugin
- `vc_plugin/` — Visual Components 5.1/5.2 Python 3 add-on
- `benchmarks/` — synthetic fixtures, unit tests, and blueprint diff script
- `ai_bench/` — local CPU classifier evaluation notes
- `tools/` — packaging, install, and version-switching scripts
- `docs/` — architecture notes and milestone validation logs (historical logs are in Chinese)

## Build & test

Requires the .NET 8 SDK and Python 3.11+ (stdlib only).

```bash
dotnet build engine/CAD2VC.csproj -c Release
dotnet engine/bin/Release/net8.0/CAD2VC.dll selftest
python -B -m unittest discover -s benchmarks -p "test*.py"
```

Compare two blueprint outputs:

```bash
python -B benchmarks/placement_review.py new/blueprint.v1.json --compare old/blueprint.v1.json
```

## Notes on loading `.vcmx` files

Visual Components `.vcmx` components can execute embedded Python scripts on load. CAD2VC requires explicit confirmation before loading user-specified paths or local library assets. Only load `.vcmx` files you trust. See [SECURITY.md](SECURITY.md).

## License

MIT — see [LICENSE](LICENSE).
