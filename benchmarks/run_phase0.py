"""Run CAD2VC Phase 0 comparisons in its ignored local evidence directory."""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import html
import math
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
from time import perf_counter

from fixtures import CONTROL_FACTORIES, FACTORIES, synthesize, write_json
from score_blueprint import PREVIEW, ROOMS, ValidationError, read_json, score, validate
from wave2_clearance_fixtures import CLEARANCE_ATTACK_FACTORIES, synthesize_clearance_attacks
from wave2_fixtures import WAVE2_FACTORIES, synthesize_wave2
from wave2_score import OPENING_KINDS, labelled_for_wave2, score_wave2
from wave3_fixtures import (WAVE3_FACTORIES, synthesize_actual_clash_probe, synthesize_wave3,
                            write_synthetic_catalog)
from wave3_score import score_wave3
from wave3_source_fixtures import synthesize_source_probes
from wave3_source_score import score_source_probe, source_assembly_coherent


ROOT = Path(__file__).resolve().parents[1]
BENCH_DIR = ROOT / "benchmarks"
SAFE_NAME = re.compile(r"[a-zA-Z0-9][a-zA-Z0-9_.-]{0,79}\Z")
CASE_NAME = re.compile(r"REAL-[A-Z0-9][A-Z0-9_-]{0,30}\Z")


def child_path(root, *parts):
    root, candidate = root.absolute(), root.joinpath(*parts).absolute()
    if candidate == root or ".." in candidate.parts or not candidate.is_relative_to(root):
        raise ValidationError("requested path escapes its declared benchmark directory")
    # Don't resolve aliases before inspecting them: a junction into another run would
    # otherwise look like an ordinary contained path, and an out-of-case SVG could pass.
    for prefix in (*reversed(candidate.parents), candidate):
        try:
            item = prefix.lstat()
        except FileNotFoundError:
            break
        if (stat.S_ISLNK(item.st_mode) or getattr(item, "st_file_attributes", 0) &
                getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400)):
            raise ValidationError("benchmark paths cannot use symlinks or junction/reparse points")
    return candidate


def name(s):
    if not SAFE_NAME.fullmatch(s) or s in (".", ".."):
        raise ValidationError("invalid sanitized output/run identifier")
    return s


def cli_command(engine, drawing, out, svg_dir, alias, *, topview_db=None):
    launch = ["dotnet", str(engine)] if engine.suffix.lower() == ".dll" else [str(engine)]
    command = [*launch, "recognize", "--input", str(drawing), "--output", str(out), "--svg-dir",
            str(svg_dir), "--source-label", alias]
    if topview_db is not None:
        command.extend(["--topview-db",str(topview_db)])
    return command


def _rss_sampler():
    if os.name == "nt":
        import ctypes
        from ctypes import wintypes
        class MemoryCounters(ctypes.Structure):
            _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD)] + [
                (field, ctypes.c_size_t) for field in ("PeakWorkingSetSize", "WorkingSetSize",
                   "QuotaPeakPagedPoolUsage", "QuotaPagedPoolUsage", "QuotaPeakNonPagedPoolUsage",
                   "QuotaNonPagedPoolUsage", "PagefileUsage", "PeakPagefileUsage")]
        fn = ctypes.WinDLL("psapi", use_last_error=True).GetProcessMemoryInfo
        fn.argtypes = [wintypes.HANDLE, ctypes.POINTER(MemoryCounters), wintypes.DWORD]
        fn.restype = wintypes.BOOL

        def win(p):
            counters = MemoryCounters()
            counters.cb = ctypes.sizeof(counters)
            if fn(int(p._handle), ctypes.byref(counters), counters.cb):
                return counters.PeakWorkingSetSize
            return None
        return win, "windows_child_peak_working_set"
    if Path("/proc/self/status").exists():
        def proc(p):
            try:
                status = Path(f"/proc/{p.pid}/status").read_text(encoding="ascii")
                KB = re.search(r"^VmHWM:\s+(\d+)\s+kB$", status, re.MULTILINE)
                return int(KB.group(1))*1024 if KB else None
            except (OSError, ValueError):
                return None
        return proc, "linux_child_VmHWM"
    return lambda _: None, "unavailable"


def run_engine(engine, drawing, out, svg_dir, alias, log, timeout, *, topview_db=None):
    sample, method = _rss_sampler()
    svg_dir.mkdir()
    start = perf_counter()
    peak = None
    with log.open("xb") as stream:
        # This invokes the exact plugin-facing binary with no shell; the input is read-only
        # by caller contract. Inputs and stdout stay under ignored local directories.
        proc = subprocess.Popen(cli_command(engine, drawing, out, svg_dir, alias, topview_db=topview_db), cwd=ROOT,
            stdin=subprocess.DEVNULL, stdout=stream, stderr=subprocess.STDOUT,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        while True:
            sample_n = sample(proc)
            if sample_n is not None:
                peak = max(peak or 0, sample_n)
            dt = perf_counter() - start
            try:
                code = proc.wait(timeout=max(.001, min(.10, timeout-dt)))
                last = sample(proc)
                if last is not None:
                    peak = max(peak or 0, last)
                break
            except subprocess.TimeoutExpired:
                if dt >= timeout:
                    proc.kill()
                    proc.wait()
                    raise ValidationError("recognizer exceeded benchmark watchdog; no precision score")
    elapsed = (perf_counter() - start)*1000
    if code != 0 or not out.is_file():
        raise ValidationError(f"recognizer exit={code} or no blueprint; see local engine.log")
    return {"endToEndWallClockMs": round(elapsed, 3), "peakProcessBytes": peak,
            "memoryMethod": method if peak is not None else "unavailable", "exitCode": code}


def overlay_svg(output, blueprint, truth):
    """15m local review plate: reference white, candidate blue (gold=preview), hard negatives red."""
    x, y = truth["focusMm"]
    fmt = lambda z: f"{z:.3f}"
    vbox = " ".join(map(fmt, (x-7500, -y-7500, 15000, 15000)))
    nodes = [f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="{vbox}" role="img">',
             f'<title>{html.escape(truth["caseId"])}: 15 m local truth-versus-recognition slice</title>',
             '<desc>White: authored truth. Gold: preview. Blue: committed. Red: known false targets. '
             'Circles locate point objects; they are not physical radii.</desc>',
             f'<rect x="{fmt(x-7500)}" y="{fmt(-y-7500)}" width="15000" height="15000" fill="#12151d"/>']

    def draw(row, stroke, size, dash=None):
        desc = html.escape(row["id"])
        dash_arg = f' stroke-dasharray="{dash}"' if dash else ""
        attr = f' fill="none" stroke="{stroke}" stroke-width="{size}"{dash_arg}'
        if "startMm" in row:
            a, b = row["startMm"], row["endMm"]
            if max(a[0], b[0]) < x - 7500 or min(a[0], b[0]) > x + 7500 or \
               max(a[1], b[1]) < y - 7500 or min(a[1], b[1]) > y + 7500:
                return
            nodes.append(f'<line x1="{fmt(a[0])}" y1="{fmt(-a[1])}" '
                         f'x2="{fmt(b[0])}" y2="{fmt(-b[1])}"{attr}><title>{desc}</title></line>')
        elif "centerMm" in row:
            a, b = row["centerMm"]
            if max(abs(a-x), abs(b-y)) > 7500:
                return
            nodes.append(f'<circle cx="{fmt(a)}" cy="{fmt(-b)}" r="{140 if dash else 190}"'
                         f'{attr}><title>{desc}</title></circle>')

    for r in truth["negative"]:
        draw(r, "#ff6371", 68, "125 100")
    for kind in truth["classes"]:
        for r in truth[kind]:
            draw(r, "#f6f2ed", 104)
        for r in blueprint[kind]:
            if r["status"] in PREVIEW:
                draw(r, "#ffd15c" if r["status"] == "ASSUMED_PREVIEW" else "#6ad1ff", 54, "85 55")
    nodes.append("</svg>")
    output.write_text("\n".join(nodes)+"\n", encoding="utf-8")


def sha256(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def _compare_args(values):
    results = {}
    for v in values:
        alias, sep, folder = v.partition("=")
        if not sep or alias not in ("AB", "LEGACY") or alias in results:
            raise ValidationError("--compare requires unique AB=<name> or LEGACY=<name>")
        # Import only approved, previously generated outputs inside local ignored out.
        results[alias] = child_path(BENCH_DIR / "out", name(folder))
    return results


def real_inputs(aliases):
    for alias in aliases:
        if not CASE_NAME.fullmatch(alias):
            raise ValidationError("real input must be registered through a sanitized REAL-* alias")
        src_root = BENCH_DIR / "private_dwg"
        drawing = [path for ext in (".dwg", ".dxf") if (path := child_path(src_root, alias+ext)).is_file()]
        if len(drawing) != 1:
            raise ValidationError(f"{alias}: one approved DWG or DXF is required")
        yield alias, drawing[0], child_path(src_root, alias+".labels.json")


def _one(alias, drawing, labels, out, engine, compare_dirs, schema, timeout, wave, catalog=None):
    truth = read_json(labels)
    if truth.get("caseId") != alias:
        raise ValidationError("the label's alias differs from the registered case id")
    if alias.startswith("REAL-") and (truth.get("datasetKind") != "REAL_APPROVED_INDEPENDENT"
        or not truth.get("annotationVersion") or not truth.get("approvalRef")):
        raise ValidationError("real case requires approval reference and independent annotation version")
    if sha256(drawing) != truth.get("inputSha256", "").lower():
        raise ValidationError("the selected raw drawing is not the version independently labelled")
    case_dir = child_path(out, alias)
    case_dir.mkdir()
    tracks = {}
    blueprint_path = case_dir / "blueprint.v1.json"
    runtime = run_engine(engine, drawing, blueprint_path, case_dir / "engine-slices",
                         alias, case_dir / "engine.log", timeout,
                         topview_db=catalog if truth.get("requiresTopviewCatalog") else None)
    blueprint = read_json(blueprint_path)
    if blueprint.get("recognitionMode") != "spatial_offline":
        raise ValidationError("mandatory offline Track A did not declare spatial_offline")
    if wave == 3:
        metrics = score_wave3(blueprint,truth,schema,alias=alias,artifact_root=case_dir)
        grading_truth = labelled_for_wave2(truth)
    elif wave == 2:
        metrics = score_wave2(blueprint, truth, schema, alias=alias, artifact_root=case_dir)
        grading_truth = labelled_for_wave2(truth)
    else:
        grading_truth = truth
        metrics = score(blueprint, truth, schema, source_label=alias, artifact_root=case_dir)
    runtime["engineReportedElapsedMs"] = blueprint["source"]["elapsedMs"]
    if "stageElapsedMs" in blueprint:
        runtime["engineReportedStageElapsedMs"] = blueprint["stageElapsedMs"]
    # No sample count from synthetic overlays is ever described as VC pictures or mesh QA.
    overlay_svg(case_dir / "comparison-15m.svg", blueprint, grading_truth)
    tracks["A"] = {"status": "MEASURED", "runtime": runtime, "metrics": metrics,
                   "localComparisonSvg": alias+"/comparison-15m.svg"}
    if wave==3 and truth.get("intentionalEnvelopeClash"):
        metrics["wave3Gate"]["intentionalCollisionAssay"].update({
            "inputDxfSha256":truth["inputSha256"],"rawEngineBlueprintSha256":sha256(blueprint_path),
            "invocation":"unmodified recognition CLI output"})
    elif wave==3 and truth.get("requiresTopviewCatalog"):
        fallbacks=[]
        for mode in ("unset","missing"):
            options_dir=case_dir/("catalog-fallback-"+mode)
            options_dir.mkdir()
            output=options_dir/"blueprint.v1.json"
            absent=options_dir/"does-not-exist.sqlite"
            seconds=run_engine(engine,drawing,output,options_dir/"engine-slices",alias,
                               options_dir/"engine.log",timeout,topview_db=absent if mode=="missing" else None)
            got=read_json(output)
            validate(got,schema,source_sha=truth["inputSha256"],source_label=alias,artifact_root=options_dir)
            source_assembly_coherent(got)
            verified=[r["id"] for r in got["equipment"] if r["status"] in ("VERIFIED","USER_CONFIRMED")]
            fallbacks.append({"mode":mode,"runtime":seconds,"falseVerifiedEquipment":verified,
                              "success":not verified and not absent.exists()
                              and got["recognitionMode"]=="spatial_offline"})
        metrics["wave3Gate"]["offlineDbFallbacks"]=fallbacks
        if not all(r["success"] for r in fallbacks):
            metrics["wave3Gate"]["badge"]="BLOCK"
    if sha256(drawing) != truth["inputSha256"].lower():
        raise ValidationError("drawing changed while being read; discard the result")
    for track in ("AB", "LEGACY"):
        if not (directory := compare_dirs.get(track)):
            tracks[track] = {"status": "NOT_RUN", "reason": "no verified same-input comparison supplied"}
            continue
        try:
            path = child_path(directory, alias, "blueprint.v1.json")
            if not path.is_file():
                tracks[track] = {"status": "NOT_RUN", "reason": "no verified same-input case supplied"}
                continue
            candidate = read_json(path)
            comparison = score(candidate, grading_truth, schema, source_label=alias, artifact_root=path.parent)
            if track == "AB" and comparison["mode"] not in ("spatial_plus_dpss", "spatial_plus_cadspotting"):
                raise ValidationError("the supplied AB blueprint does not exercise one of the optional models")
        except (OSError, ValueError) as exc:
            with (case_dir/"compare-errors.local.log").open("a", encoding="utf-8") as log:
                print(f"{track}: {exc}", file=log)
            tracks[track] = {"status": "REJECTED_NO_METRICS", "reason":
                              "same-input provenance, contract, or local evidence unavailable/invalid"}
            continue
        # Imported adapters must preserve output statuses, coordinate units and exact raw-source hash.
        # Time is not inferred from the blueprint of a different machine/call path.
        tracks[track] = {"status": "IMPORTED_SAME_INPUT", "runtime": None,
                         "metrics": comparison}
    return {"caseId": alias, "datasetKind": truth["datasetKind"], "tracks": tracks}


def _source_negative(drawing,labels,out,engine,schema,timeout):
    raw=read_json(labels)
    alias=drawing.stem
    digest=sha256(drawing)
    if raw["caseId"]!=alias or digest!=raw["inputSha256"]:
        raise ValidationError("source probe is not pinned to independently authored input")
    case_dir=child_path(out,alias)
    case_dir.mkdir()
    blue=case_dir/"blueprint.v1.json"
    runtime=run_engine(engine,drawing,blue,case_dir/"engine-slices",alias,case_dir/"engine.log",timeout)
    actual=read_json(blue)
    graded=score_source_probe(actual,raw,schema,alias=alias,artifact_root=case_dir)
    overlay_svg(case_dir/"comparison-15m.svg",actual,raw)
    if sha256(drawing)!=digest:
        raise ValidationError("raw source probe drawing changed during the assessment")
    return {"caseId":alias,"runtime":runtime,"rawSourceSha256":digest,
            "rawEngineBlueprintSha256":sha256(blue),**graded}


def summarize(cases):
    answer = {}
    for lane in ("committed", "includingPreview"):
        totals, hard, complete = Counter(), Counter(), 0
        geometry_counts = {c: Counter() for c in ROOMS}
        thick, tight_expected, tight_missed, measured_3d = [], 0, 0, 0
        for item in cases:
            if item.get("tracks", {}).get("A", {}).get("status") != "MEASURED":
                continue
            complete += 1
            stats = item["tracks"]["A"]["metrics"][lane]
            totals.update({k:v for k,v in stats["totals"].items() if v is not None})
            measured_3d+=stats["totals"]["clashCount3D"] is not None
            hard.update(stats["hardNegatives"]["falsePredictionCounts"])
            tight_expected += stats["hardNegatives"]["tightFenceTruthCount"]
            tight_missed += stats["hardNegatives"]["tightFenceMisses"]
            for c, row in stats["classes"].items():
                geometry_counts[c].update({"truth": row["truth"], "predictions": row["predictions"],
                                           "spatialMatches": row["spatialMatches"], "correct":len(row["correct"])})
                if row["thicknessSampleCount"]:
                    thick.append((row["wallThicknessMaeMm"], row["thicknessSampleCount"]))
        expected_t = sum(n for _,n in thick)
        for d in geometry_counts.values():
            for dest, val in (("precision","predictions"), ("recall","truth")):
                d[dest] = d["correct"]/d[val] if d[val] else None
                d["spatial"+dest.title()] = d["spatialMatches"]/d[val] if d[val] else None
        answer[lane] = {"measuredCaseCount": complete, "fiveCoreCounts": {
                            "correctPlacements": totals["correctPlacementCount"],
                            "wrongPlacements": totals["wrongPlacementCount"],
                            "wrongOrientations": totals["wrongOrientationCount"],
                            "missingKeyStructures": totals["criticalMissingCount"],
                            "threeDimensionalClashes": totals["clashCount3D"] if complete and measured_3d==complete else None},
                        "threeDimensionalMeasuredCaseCount":measured_3d,
                        "planarOverlapCount": totals["planarOverlapCount"],
                        "inlineObstructionCount": totals["inlineObstructionCount"],
                        "duplicateFenceSpanCount": totals["duplicateFenceSpanCount"],
                        "classes": geometry_counts,
                        "wallThicknessMaeMm":sum(m*n for m,n in thick)/expected_t if expected_t else None,
                        "wallThicknessSampleCount": expected_t, "hardFalsePredictions": dict(hard),
                        "tightFenceTruthCount": tight_expected, "tightFenceMisses": tight_missed}
    return answer


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--engine", type=Path, help="built CAD2VC executable or plugin-facing DLL under engine/")
    p.add_argument("--run-name", required=True, help="new sanitized evidence folder under benchmarks/out")
    p.add_argument("--generate-only", action="store_true", help="create fixture DXFs and independent labels")
    p.add_argument("--real", action="append", default=[], help="one explicitly approved REAL-* alias; repeatable")
    p.add_argument("--compare", action="append", default=[], help="AB=<name> or LEGACY=<name> in benchmarks/out")
    p.add_argument("--timeout", type=float, default=1800, help="watchdog, NOT a placement or release SLA")
    p.add_argument("--enforce-synthetic", action="store_true",
                   help="exit 2 when a strict authored synthetic fixture check does not pass")
    p.add_argument("--wave", type=int, choices=(1, 2, 3), default=1,
                   help="1/2 keep earlier gates; 3 adds catalog and measured parameter-envelope evidence")
    args = p.parse_args(argv)
    try:
        run = child_path(BENCH_DIR/"out", name(args.run_name))
        if not math.isfinite(args.timeout) or args.timeout <= 0:
            raise ValidationError("watchdog must be finite and positive")
        engine = None
        if not args.generate_only:
            if not args.engine:
                raise ValidationError("supply --engine or use --generate-only")
            engine = args.engine.resolve(strict=True)
            if not engine.is_relative_to(ROOT/"engine") or engine.suffix.lower() not in (".dll", ".exe"):
                raise ValidationError("engine must be a built DLL or EXE within CAD2VC engine/")
        compare = _compare_args(args.compare)
        pinned_engine_digest = sha256(engine) if engine is not None else None
        schema = read_json(ROOT/"schemas"/"blueprint.v1.schema.json")
        run.mkdir(parents=True, exist_ok=False)
        synthetic = synthesize(run/"fixtures")
        if args.wave >= 2:
            synthetic.extend(synthesize_wave2(run/"fixtures"))
            synthetic.extend(synthesize_clearance_attacks(run/"fixtures"))
        catalog,catalog_sha,adversarial_dxf,source_probes = None,None,None,[]
        if args.wave == 3:
            synthetic.extend(synthesize_wave3(run/"fixtures"))
            catalog=write_synthetic_catalog(run/"synthetic-topview.sqlite")
            catalog_sha=sha256(catalog)
            adversarial_dxf=synthesize_actual_clash_probe(run/"fixtures")
            source_probes=synthesize_source_probes(run/"fixtures")
        if args.generate_only:
            print(f"FIXTURES_GENERATED {len(synthetic)+(adversarial_dxf is not None)+len(source_probes)} "
                  f"path={run.relative_to(ROOT).as_posix()}")
            return 0
        cases = []
        real = list(real_inputs(args.real))
        registered = [(dwg.stem, dwg, labels) for dwg, labels in synthetic] + real
        if len({x[0] for x in registered}) != len(registered):
            raise ValidationError("duplicate registered case alias")
        for alias, drawing, truth in registered:
            try:
                cases.append(_one(alias,drawing,truth,run,engine,compare,schema,args.timeout,args.wave,catalog))
            except (OSError, ValueError) as exc:
                # Exceptions can carry local paths; only private ignored logs record full details.
                with (run/"errors.local.log").open("a", encoding="utf-8") as log:
                    print(f"{alias}: {exc}", file=log)
                cases.append({"caseId":alias, "status":"FAILED_NO_METRICS", "error":type(exc).__name__})
        synth_results = cases[:len(synthetic)]
        summary = summarize(synth_results)
        notes = []
        negative_collision=None
        source_safety=[]
        if adversarial_dxf:
            drawing,labels=adversarial_dxf
            found=drawing.stem
            try:
                neg=_one(found,drawing,labels,run,engine,compare,schema,args.timeout,args.wave,catalog)
                negative_collision=neg["tracks"]["A"]["metrics"]["wave3Gate"]["intentionalCollisionAssay"]
                if negative_collision["negativeSafetyGate"]!="PASS":
                    notes.append("WAVE3_ACTUAL_COLLISION_NEGATIVE_FAILED_EXPECTED_PAIR_OR_LOCK")
            except (OSError,ValueError) as exc:
                with (run/"errors.local.log").open("a",encoding="utf-8") as log:
                    print(f"{found}: {exc}",file=log)
                negative_collision={"negativeSafetyGate":"NOT_ASSESSED"}
                notes.append("WAVE3_ACTUAL_COLLISION_NEGATIVE_EXECUTION_BLOCK")
        for drawing,labels in source_probes:
            try:
                item=_source_negative(drawing,labels,run,engine,schema,args.timeout)
            except (OSError,ValueError) as exc:
                with (run/"errors.local.log").open("a",encoding="utf-8") as log:
                    print(f"{drawing.stem}: {exc}",file=log)
                item={"caseId":drawing.stem,"badge":"NOT_ASSESSED","reason":type(exc).__name__}
            source_safety.append(item)
            if item["badge"]!="PASS":
                notes.append(f"WAVE3_SOURCE_OR_CONFIDENCE_HOLD_FAILED:{drawing.stem}")
        preview = summary["includingPreview"]
        committed = summary["committed"]
        controls_and_wave2 = len(FACTORIES)+len(WAVE2_FACTORIES)
        earlier=controls_and_wave2+len(CLEARANCE_ATTACK_FACTORIES)
        expected_cases=(earlier+len(WAVE3_FACTORIES) if args.wave==3 else earlier if args.wave==2 else len(FACTORIES))
        if preview["measuredCaseCount"] != expected_cases:
            notes.append("SYNTHETIC_CASE_EXECUTION_OR_CONTRACT_BLOCK")
        if preview["fiveCoreCounts"]["wrongPlacements"]:
            notes.append("SYNTHETIC_PREVIEW_WRONG_PLACEMENTS")
        if preview["fiveCoreCounts"]["missingKeyStructures"]:
            notes.append("SYNTHETIC_PREVIEW_MISSING_CORE")
        if preview["tightFenceMisses"] or preview["hardFalsePredictions"].get("CONVEYOR_FRAME"):
            notes.append("FENCE_INTENDED_RECALL_OR_HARD_NEGATIVE_BLOCK")
        if any(committed["hardFalsePredictions"].values()):
            notes.append("FALSE_AUTO_PLACEMENT_BLOCK")
        if preview["planarOverlapCount"] or preview["inlineObstructionCount"] or preview["duplicateFenceSpanCount"]:
            notes.append("PLANAR_COLLISION_OR_OPENING_BLOCK")
        mae = preview["wallThicknessMaeMm"]
        if mae is None or mae > 20:
            notes.append("WALL_THICKNESS_EVIDENCE_OR_MAE_BLOCK")
        opening_kind_evidence = None
        if args.wave >= 2:
            kinds = set()
            for item in synth_results:
                a = item.get("tracks",{}).get("A",{})
                if a.get("status") != "MEASURED":
                    continue
                gates = a["metrics"]["wave2Gate"]
                if gates["verifiedBadge"] != "PASS" or gates["reviewBadge"] != "PASS":
                    notes.append(f"WAVE2_CASE_PLACEMENT_BLOCK:{item['caseId']}")
                else:
                    kinds.update(gates["declaredOpeningKinds"])
                if args.wave==3 and a["metrics"]["wave3Gate"]["badge"]!="PASS":
                    notes.append(f"WAVE3_CASE_ASSEMBLY_OR_CATALOG_BLOCK:{item['caseId']}")
            opening_kind_evidence = {"verifiedKindsInCompleteCases":sorted(kinds),
                                     "missingKinds":sorted(OPENING_KINDS-kinds)}
            if OPENING_KINDS-kinds:
                notes.append("WAVE2_MISSING_VERIFIED_OPENING_FAMILIES")
            net_mae = committed["wallThicknessMaeMm"]
            if net_mae is None or net_mae > 20:
                notes.append("WAVE2_VERIFIED_WALL_THICKNESS_EVIDENCE_OR_MAE_BLOCK")
        release = ["NOT_ASSESSED_3D", "OFFLINE_NETWORK_DENIAL_NOT_ENFORCED_BY_RUNNER",
                   "HOST_NOT_TESTED"]
        if args.wave==3:
            release[0]="PARAMETER_ENVELOPES_INDEPENDENTLY_MEASURED_VC_NATIVE_MESH_NOT_ASSESSED"
            if (preview["fiveCoreCounts"]["threeDimensionalClashes"]!=0 or
                    committed["fiveCoreCounts"]["threeDimensionalClashes"]!=0):
                notes.append("WAVE3_COLLISION_OR_MISSING_MEASUREMENT_BLOCK")
        if not real:
            release.append("NO_APPROVED_REAL_GROUND_TRUTH_RUN")
        if any(r.get("status") == "FAILED_NO_METRICS" for r in cases[len(synthetic):]):
            release.append("REAL_COMPARISON_FAILED")
        if sha256(engine) != pinned_engine_digest:
            raise ValidationError("engine binary changed during the comparison, do not use these results")
        if catalog and (sha256(catalog)!=catalog_sha or any(catalog.with_name(catalog.name+suffix).exists()
                          for suffix in ("-wal","-shm","-journal"))):
            raise ValidationError("recognizer modified the read-only synthetic SQLite fixture")
        write_json(run/"report.json", {"benchmarkVersion": (f"cad2vc.wave{args.wave}.v1" if args.wave>=2 else "cad2vc.phase0.v1"),
            "engineSha256":pinned_engine_digest, "syntheticSummary":summary,
            "syntheticTopviewDbSha256":catalog_sha,
            "originalFiveControlSummary":summarize(synth_results[:len(CONTROL_FACTORIES)]),
            "adversarialNewFixtureSummary":summarize(synth_results[len(CONTROL_FACTORIES):len(FACTORIES)]),
            "originalSixWave1CorpusSummary":summarize(synth_results[:len(FACTORIES)]),
            "wave2OnlySummary":summarize(synth_results[len(FACTORIES):controls_and_wave2]) if args.wave>=2 else None,
            "wave2ClearanceRegressionSummary":summarize(synth_results[controls_and_wave2:earlier]) if args.wave>=2 else None,
            "wave3OnlySummary":summarize(synth_results[earlier:]) if args.wave==3 else None,
            "wave3ActualCollisionNegative":negative_collision,
            "wave3SourceAndConfidenceNegatives":source_safety,
            "wave2OpeningFamilies":opening_kind_evidence,
            "realSummary":summarize(cases[len(synthetic):]) if real else None,
            "cases":cases, "strictSyntheticGate":"PASS" if not notes else "BLOCK",
            "syntheticBlockers":notes, "releaseLimitations":release})
        print(f"SYNTHETIC {'BLOCK' if notes else 'PASS'} cases={preview['measuredCaseCount']}/{expected_cases} "
              f"report={run.relative_to(ROOT).as_posix()}/report.json")
        return 2 if args.enforce_synthetic and notes else 0
    except (ValidationError, OSError, ValueError) as exc:
        print(f"CAD2VC benchmark blocked: {exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
