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

## Wave 2 structural gate (CAD2VC-002)

    py -3.11 benchmarks/run_phase0.py --wave 2 --run-name structure-wave2 --engine engine/bin/Release/net8.0/CAD2VC.dll --enforce-synthetic

This mode preserves the six Wave 1 drawings and their label files byte-for-byte. It adds
five independently authored drawings: segmented wide lightweight/legacy polylines,
SOLID and HATCH versus ambiguous tracks; nonorthogonal mixed-shape column grid versus
rack feet; eight opening families with narrow and locally obstructed lookalikes; two
nested, oblique conveyor/rail islands with an independent fence-post check; and a single
layer-0/ByLayer drawing combining a proven wall, annotated room and false wall targets.

The committed denominator contains only the independently declared high-evidence truth.
An unsupported high-evidence miss is still a miss, while a correctly retained preview
is never counted as committed. Promoting a signed preview-only item is an error.
Each opening must match its physical host plus the other independently labelled jamb
host, axis, authored span and conservative clear width; any net overclaim fails.
Only windows have a positive sill, tested with an explicit 920 mm marker. Each safety gate
must keep both surveyed end posts without a duplicate ordinary corner post. The two
immutable Wave 1 gate labels used the 940 mm center-to-center dimension. Wave 2's
source-pinned scoring overlay separately verifies 940 mm gross and 810 mm conservative
net (940 minus two physical 65 mm intrusions); it does not rewrite old labels or reports.
Neither dimension, including a passed planar floor, certifies a real-world safety clearance.

The report retains the original six control corpus separately from the five additional
cases, reports both verified and review badges per drawing, and requires all eight
opening families in passing cases. A 3D clearance or penetrations total continues to be
unassessed. For authorized, independently annotated Wave 2 drawings, set each truth
row's verification policy explicitly and record host IDs, net/ceiling and gross width,
sill, and a unit-vector axis on the opening rows. A real gate may additionally specify
the two post anchors where they are physically measured. Missing real/AI/legacy data do
not earn a badge or a comparison result.

Four further clearance regressions have their own report cohort: a compact 240×200 mm
obstruction at the center of a safety gate, the same spot blocked by a 240×900 mm
structural SOLID, a separately identified 100×800 mm perpendicular wall crossing a door
gap, and an explicitly drawn 200-mm-wide jamb. The longest uninterrupted measured plan
intervals are 465, 465, 600 and 1,200 mm respectively. The first three cannot be simply
reported as a walk-through aperture; the last may be faithfully reduced to its continuous
subspan or refused with a scoped diagnosis. A safe optional residual is reported separately,
not added to the fixed-corpus correct-placement counts. None of these synthetic floor values
is a claim of statutory or certified safety clearance.

## Wave 3 parameter assembly and SQLite gate (CAD2VC-003)

    py -3.11 -m unittest discover -s benchmarks -p 'test*.py' -v
    py -3.11 benchmarks/run_phase0.py --wave 3 --run-name assembly-wave3 --engine engine/bin/Release/net8.0/CAD2VC.dll --enforce-synthetic

Wave 3 preserves all 15 Wave 1/2 drawings and raw label files. Four additional authored
drawings cover material and void witnesses around L/T/cross/oblique wall joints and an
embedded column, true door and window Z sections (only window has a sill), oblique fence
subdivision including 3,370→2,000+1,370 mm, and directed equipment. The equipment fixture
has six accepted instances in one family (0/90/180/270/27/337°, nonzero block base,
and independently measured 1.04 scaling) plus mirrored, crate/pallet-versus-AGV,
near-rectangular and equal-margin counterexamples. Ambiguity is not automatic placement.
The synthetic five-entry SQLite is created only in the ignored run folder and checked
for an unchanged SHA-256 with no sidecars. The same input is recognized both with no
catalog option and a nonexistent catalog path: neither may verify any equipment.

The independent 3D oracle reconstructs the full Z interval of each prism and keeps
cylinders circular. It uses ear clipping and oriented half-plane intersection for actual
footprint overlap, not the recognizer's SAT or an AABB-only collision estimate. H-profile
web bays must remain open. Examined fence panels run from 100 mm to frame-height minus
100 mm with full-height posts; every subdivision needs a separate panel and the two
surveyed gate posts. Aperture clearance checks the whole reserved box and actual wall,
fence and device material, not just a center ray. Positive material/negative void witnesses
and an explicit measured envelope for every buildable placement prevent a producer
from claiming 0 collisions by submitting no solids. Exactly shared faces are not overlaps.

The separate deliberate-collision drawing adds a true raw CAD INSERT that interferes with
another catalog fixture by 1,840 × 640 × 720 mm. The independent geometric gate and native
result must agree on that actual labelled pair; the raw recognizer output and source are
SHA-pinned. `automatic3dPlacementAllowed` must be false in this negative assay. It does not
add failures or successes to the 19 clean-layout case denominator. 3D zero is measured
only for these installed **blueprint parameter envelopes** and does not represent native
VC `.vcmx` assembly, licensed model mesh clearance, official-catalog recognition,
or customer drawing accuracy. The approved real/AI/old comparison remains NOT_RUN when
that evidence is unavailable.

A separate source-authority cohort runs six real recognition CLI probes. Unitless DXF,
a missing block reference far from the recognized work, a native reader dictionary
notification and a real line on an unsupported elevated source plane are deliberately
incomplete. Their whole-drawing and committed 3D clash totals must be explicitly null,
with `inputCoverage` and `status` both `PARTIAL` and automatic placement disabled. A
readable local preview does not upgrade the incomplete file. Two independent positive
geometry measurements verify that neither a draft wall at a shared endpoint nor a
draft embedded column can extend or cut a measured wall prism. The raw conflicted
participants must be present in the result, and a typed confidence-interface hold
keeps that measured geometry auditable without certifying it for automatic placement.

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
