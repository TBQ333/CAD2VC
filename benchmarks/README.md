# CAD2VC Phase 0 placement benchmark

This is a **measurement harness**, not Visual Components, ground-truth generation by the
recognizer, or a substitute for native asset and collision checks. All per-run drawing,
labels, temporary files, detailed reports, and local SVGs are under ignored
benchmarks/out/. No binary or customer drawing belongs in Git.

## Run

From the repository root with CPython 3.11+:

    py -3.11 -m unittest discover -s benchmarks -p test_phase0.py -v
    py -3.11 benchmarks/run_phase0.py --run-name authored-v1 --generate-only
    dotnet build engine/CAD2VC.csproj -c Release
    py -3.11 benchmarks/run_phase0.py --run-name phase0-a --engine engine/bin/Release/net8.0/CAD2VC.dll --enforce-synthetic

Use a fresh run name. The runner invokes the same C# CLI used for offline recognition:

    dotnet <CAD2VC.dll> recognize --input <read-only CAD> --output <blueprint.v1.json> --svg-dir <local evidence directory> --source-label <case alias>

Exit 0 from the recognizer means it wrote a blueprint, **not** that the recognition,
placement, or release gate passed. With --enforce-synthetic the harness exits 2 on a
measured synthetic hard error or missing evidence. Without that flag the output is an
exploratory diagnostic receipt, not a gate. Runtime, failures and warnings are not folded
into accuracy. The watchdog is administrative, not a user-facing seconds target.

## What gets scored

- The classifier sees the raw DXF only. The five original DXFs and independent labels are
  generated deterministically and tied to the exact input bytes with SHA-256. They cover
  unequal extent/120–350 mm wall pairs with interrupted door and embedded column; single
  lines with office/5S signs; a nonorthogonal 27°/108° column grid vs nested storage
  rack feet; real rail within 520 mm of a conveyor frame within a shared parent block,
  including a safety-gate gap; and anonymous isomorphic closed loops with no wall evidence.
  Everything is layer 0/ByLayer. A sixth, separately reported adversarial draw adds
  `输送线` inside the conveyor leaf without changing the true exterior rail and door.
  Its results never change the original five-control denominator.
- The JSON is checked against every declarative keyword used by the frozen Draft 2020-12
  schema. Separate semantic checks cover duplicate IDs/JSON keys, group/host linkage,
  finite geometry, status/partial-source safety, no sill on an ordinary door, input SHA,
  sanitized alias, and private/escaping paths. A committed estimate requires complete
  model-space coverage, supported native units or matching independent reviewed
  calibration pinned to the raw drawing SHA, a clean source-loss ledger, exact source
  IDs, a committed host/group, and no global or applicable RED. Unknown RED codes are
  not presumed local just because an adapter supplies a group. An imported track with
  insufficient authority or invalid SVG references is rejected, not promoted or used as
  a denominator. SVG references must be canonical file paths within that case, with no
  parent traversal, symlinks, junctions/reparse points or multiply linked files.
- The required five counts, per-class precision and recall, hard negatives, width errors,
  and neutral diagnostics are kept separately for committed placements (VERIFIED and
  USER_CONFIRMED, gated by their groups/hosts) and placements including ASSUMED_PREVIEW.
  Preview is not auto-placement. Empty denominators are null, not 100%. Direction is
  checked in the declared symmetry: 180° is wrong for a directed conveyor but equivalent
  for a geometrically symmetric footprint where the labels explicitly say so. Wrong object
  type remains wrong even if the coordinates match. A misplacement is a truth item not
  correctly satisfied as well as a bad output; this is intentional.
- Centerline matching is deterministic maximum-cardinality one-to-one (geometry then
  stable ID), without claiming optimal aggregate error. Walls use ≤50 mm lateral error,
  ≤3° axis error and a bounded endpoint/extent gate; measured-wall thickness MAE limit is
  20 mm. Columns use ≤100 mm center error and separate shape/size checks. Provisional
  Wave 1 engineering gates for fences are ≤75 mm/3° with the same endpoint-extent rule;
  labelled opening centers/clear widths use ≤100/50 mm. A gap, extra piece, missed
  structure, duplicate, or swallowed 5S/conveyor span is not silently forgiven. Broad
  negative detection also catches a false subspan; an unlabeled anonymous lookalike may
  be shown as unresolved preview, but may not be auto-built.
- Three-dimensional VC penetrations are always NOT_ASSESSED_3D / null here, never zero
  by default. The separate 2D checks cover oriented wall/rectangular-column polygon
  overlap (exempt explicit intended joints such as embedded columns), repeated fence
  spans, and inline blockage of the **authored** opening. They do not assess unknown
  heights, non-rectangular column shells, moving doors, trim/mesh, real gate clearances,
  or physical safety. Local 15 m SVG overlays show each role plainly; they are not
  screenshots. Wall merge/split logic that changes the number of physical segments may
  need explicit, independently annotated equivalent-truth handling; v1 reports those
  as misses/extras instead of silently broadening the gate.
- Timings record external elapsed time and whatever internal values were actually
  emitted. Memory is the recognizer process's sampled OS peak working set/high-water RSS,
  or null if unavailable, not parent/child aggregate. No OS network denial or process-wide
  GPU accounting is claimed by the runner; mandatory Track A verifies spatial_offline
  with no optional weights present. Model numbers and speedups are not fabricated.

## Compare independently approved real cases

Place only already-authorized input in benchmarks/private_dwg as REAL-A.dwg (or .dxf),
with REAL-A.labels.json derived independently from the original CAD geometry and a reviewer.
It uses the same source record as synthetic labels: caseId, datasetKind set to
REAL_APPROVED_INDEPENDENT, annotationVersion, approvalRef, inputSha256, focusMm, classes,
walls, columns, fences, openings, equipment, negative, and permittedContacts. Use the
generated labels as structural examples. The declared classes must be exhaustively
annotated within the case; pick an intentionally bounded source beforehand rather than
leaving unreviewed regions in the denominator. No run infers truth from the previous VC
layout. A label is not itself authorization to read or distribute a customer file.

    py -3.11 benchmarks/run_phase0.py --run-name compare-a --engine engine/bin/Release/net8.0/CAD2VC.dll --real REAL-A

For optional dual-kernel and legacy comparisons, supply already verified same-input
blueprint projections under two fresh ignored run folders, with the same aliases and
per-case blueprint.v1.json. These adapters must retain candidate statuses and raw source
identity, not substitute a historical aggregate or run the frozen VC tree:

    py -3.11 benchmarks/run_phase0.py --run-name compare-r1 --engine engine/bin/Release/net8.0/CAD2VC.dll --real REAL-A --compare AB=licensed-run --compare LEGACY=legacy-frozen-readback

Imported comparison cases have no wall-clock/RSS attribution. A missing optional model,
missing authorized old output, or missing independently annotated real set produces
NOT_RUN/no quality claim, not an estimated improvement. The final VC host and four
portable packages are later-wave deliverables.
