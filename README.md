# CAD2VC

[![CI](https://github.com/TBQ333/CAD2VC/actions/workflows/ci.yml/badge.svg)](https://github.com/TBQ333/CAD2VC/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4.svg)](engine/CAD2VC.csproj)
[![Python 3.11+](https://img.shields.io/badge/Python-3.11%2B-3776AB.svg)](benchmarks/README.md)

English · [简体中文](README.zh-CN.md)

**CAD2VC** turns 2D factory floor plans (`.dwg` / `.dxf`) into validated, collision-checked 3D layouts inside **Visual Components 5.1 / 5.2** — combining an offline **.NET 8** geometry & spatial recognition engine, an optional local CPU AI filter, a strict blueprint JSON schema, and a safe zero-dependency **Python 3** Visual Components plugin.

---

## Why CAD2VC?

Importing raw industrial CAD drawings into 3D factory simulation tools usually leaves engineers manually tracing hundreds of walls, columns, door openings, safety fences, and machine blocks. CAD2VC automates the safe parts with deterministic geometric proofs while keeping ambiguous items behind explicit human review, read-back verification, and full session rollback.

### Verified Capabilities (`v0.15`)

- **Native DWG / DXF decoding (`.NET 8` + `ACadSharp`)**: Extracts walls, columns, lintel-bearing openings (doors, rolling/sliding doors, windows, light curtains, conveyor pass-throughs), safety fences, work-cell dividers, and equipment footprints with strict provenance checks (`UNKNOWN_UNITS`, `UNRESOLVED_XREF`, `BLOCK_CYCLE`, etc.).
- **3D pre-trimming & clearance proofs**: Resolves L/T/cross wall junctions, oblique cuts, column trims, and rotated/mirrored device poses before anything touches the 3D scene.
- **Dual-engine mode (Geometry + Local AI)**: Optionally pairs the deterministic geometry engine with a lightweight local CPU classifier to triage multi-line walls, exterior contours, and open work-cell dividers — with interactive slice previews.
- **Interactive equipment replacement & mapping reuse**: Search local Visual Components library models or trusted `.vcmx` components, verify orientation (`0°/90°/180°/270°` + front `+X` alignment), replace entire groups transactionally, persist chosen mappings, and rebuild contiguous straight roller conveyors.
- **Read-back verification & safe rollback**: Visual Components plugin (`vc_plugin/`) checks placed bounds/angles, supports per-group undo, and cleans up only session-managed objects.

### Tested on Real Industrial Layouts (`VC 5.2`)

- On a real factory floor plan (`014`–`015` validation runs): **397 wall segments, 208 columns, 42 lintel-bearing openings (654 structural entities)** plus **87 open work-cell dividers** and **140 equipment positions** (46 similar native models, 18 straight conveyor sections, 76 dimensionally accurate placeholders; **0 static collisions / 0 doorway intrusions** across 560,211 static checks and 44,478 doorway checks).
- Sub-millimeter read-back fidelity (`< 0.01 mm` base center/height delta, `< 0.0001°` yaw delta).
- *Note: No private factory drawings, proprietary layouts, or Visual Components binaries are included in this repository.*

---

## Architecture

```text
  Local DWG / DXF
        │
        ▼
  ┌─────────────────────────┐
  │ engine/ (.NET 8 CLI)    │  ACadSharp decode · wall/column/opening/fence
  │ CAD2VC.dll recognize    │  network · 3D pre-trim · optional local AI filter
  └───────────┬─────────────┘
              │  blueprint.v1.json  (contract in schemas/)
              ▼
  ┌─────────────────────────┐
  │ vc_plugin/ (Python 3)   │  Read-only validation · local asset lookup ·
  │ Visual Components 5.1/2 │  batched placement · read-back · group undo
  └─────────────────────────┘
```

| Directory | Responsibility |
| --- | --- |
| [`engine/`](engine/) | `.NET 8` CAD decoder, topology & spatial solver, 3D pre-trimming, CLI & self-tests |
| [`schemas/`](schemas/) | Versioned blueprint JSON contract between engine and VC plugin |
| [`vc_plugin/`](vc_plugin/) | Zero-dependency Visual Components Python 3 add-on (assembly, read-back, undo) |
| [`benchmarks/`](benchmarks/README.md) | Synthetic labeled fixtures, unit tests, and anonymous diff/review tools |
| [`ai_bench/`](ai_bench/README.md) | Local CPU classifier notes and open model evaluation workflow |
| [`tools/`](tools/) | Packaging, install/uninstall, and version-switching scripts |
| [`docs/`](docs/) | Architecture notes and milestone delivery/verification reports |

---

## Quick Start (Build & Test)

**Prerequisites**: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and Python 3.11+ (stdlib only).

```bash
# 1. Build the geometry engine (warnings treated as errors)
dotnet build engine/CAD2VC.csproj -c Release

# 2. Run the built-in geometry, topology, and safety self-test suite
dotnet engine/bin/Release/net8.0/CAD2VC.dll selftest

# 3. Run the synthetic Python benchmark & regression unit tests (94 tests)
python -B -m unittest discover -s benchmarks -p "test*.py"
```

Compare two blueprint runs on any drawing:

```bash
python -B benchmarks/placement_review.py new/blueprint.v1.json --compare old/blueprint.v1.json
```

For Visual Components 5.1 / 5.2 usage instructions, see the [Chinese User Guide](README.zh-CN.md) and [`docs/DELIVERY_REPORT_015.md`](docs/DELIVERY_REPORT_015.md).

---

## Safety & Asset Notice

- This repository contains **source code, schemas, synthetic test fixtures, and documentation only**. It does **not** redistribute Visual Components software, official eCatalog libraries, customer CAD drawings, or private layouts.
- Loading external `.vcmx` components inside Visual Components can execute embedded Python scripts — CAD2VC requires explicit confirmation before loading user-specified assets. See [SECURITY.md](SECURITY.md).

## Contributing & License

Contributions are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md).
CAD2VC is released under the [MIT License](LICENSE).
