"""Benchmark contract tests: deliberate corrupt predictors, not accuracy evidence."""
from __future__ import annotations

from pathlib import Path
from types import SimpleNamespace
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as xml

from fixtures import FACTORIES, synthesize
from run_phase0 import BENCH_DIR, ROOT, child_path, cli_command, overlay_svg, sha256, summarize
from score_blueprint import (_matching, _line_fit, _check_truth, assert_case_artifact,
                             read_json, score, validate, ValidationError)


SCHEMA = read_json(ROOT / "schemas" / "blueprint.v1.schema.json")
DIGEST = "a" * 64


def group(n, kind, count, status="VERIFIED"):
    return {"id":n, "kind":kind, "label":n, "memberCount":count, "status":status}


def line(n, a, b, *, kind="walls", status="VERIFIED"):
    row = {"id":n, "status":status, "groupId":kind, "startMm":a, "endMm":b, "heightMm":2400,
           "sourceIds":[f"M/{n}:0"]}
    if kind == "walls":
        return dict(row, elevationMm=0, thicknessMm=200, sourceKind="medial_axis_double")
    return dict(row, keepStartPost=True, keepEndPost=True)


def equipment(n, location, yaw, *, category="conveyor", status="VERIFIED"):
    return {"id":n, "status":status, "groupId":"equipment", "centerMm":location,
            "category":category, "sizeMm":[1400, 700, 1000], "yawDeg":yaw,
            "sourceIds":[f"M/{n}:0"]}


def truth(**add):
    return dict({"caseId":"unit", "datasetKind":"SYNTHETIC_AUTHORED", "focusMm":[0,0],
                "inputSha256":DIGEST, "classes":["walls", "columns", "fences", "openings", "equipment"],
                "walls":[], "columns":[], "fences":[], "openings":[], "equipment":[],
                "negative":[], "permittedContacts": []}, **add)


def blueprint(**add):
    b = dict({"schemaVersion":"blueprint.v1","recognitionMode":"spatial_offline",
              "source":{"fileName":"unit", "sha256":DIGEST, "entityCount":42, "elapsedMs":12,
                        "modelSpaceOnly":True, "insUnits":4, "lossCounts":{}, "coverage":"COMPLETE"},
              "units":"mm", "groups":[], "walls":[], "columns":[], "fences":[],
              "openings":[], "equipment":[], "issues":[]}, **add)
    if "groups" not in add:
        for c, group_type in {"walls":"wall_partition", "fences":"fence_ring",
                              "columns":"column_grid", "equipment":"equipment_family"}.items():
            if b[c]:
                b["groups"].append(group(c, group_type, len(b[c])))
    return b


class FixtureTests(unittest.TestCase):
    def test_all_fixture_hashes_labels_and_dxf_invariants_are_repeatable(self):
        ignored = BENCH_DIR / "out"
        ignored.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=ignored) as a, tempfile.TemporaryDirectory(dir=ignored) as b:
            aa, bb = synthesize(Path(a)), synthesize(Path(b))
            self.assertEqual(len(FACTORIES), 6)
            for (in_a, labels_a),(in_b, labels_b) in zip(aa, bb, strict=True):
                self.assertEqual(in_a.read_bytes(), in_b.read_bytes())
                self.assertEqual(labels_a.read_bytes(), labels_b.read_bytes())
                labels = read_json(labels_a)
                _check_truth(labels)
                self.assertEqual(sha256(in_a), labels["inputSha256"])
                dxf = in_a.read_text(encoding="ascii").splitlines()
                tags = list(zip(dxf[0::2], dxf[1::2], strict=True))
                all_handles = [value for code,value in tags if code == "5"]
                self.assertEqual(len(all_handles),len(set(all_handles)))
                self.assertEqual({v for code,v in tags if code == "8"}, {"0"})
                self.assertIn(("9","$INSUNITS"), tags)
                self.assertIn(("2","ENTITIES"),tags)
                self.assertEqual(tags[-1],("0","EOF"))
                if labels["caseId"] == "rooms-vs-5s":
                    self.assertTrue(any(r"\U+529E\U+516C\U+5BA4" in v for code,v in tags if code == "1"))
                if labels["caseId"] == "island-vs-conveyor":
                    self.assertGreaterEqual(tags.count(("0", "INSERT")),4)
                    by_tag = {x.get("tag") for x in labels["negative"]}
                    self.assertIn("CONVEYOR_FRAME", by_tag)

    def test_leaf_text_is_separate_attack_without_truth_drift(self):
        normal = FACTORIES[3]()
        attack = FACTORIES[-1]()
        self.assertNotEqual(normal.key, attack.key)
        for field in ("walls", "columns", "fences", "openings", "equipment", "negative", "permittedContacts"):
            self.assertEqual(normal.truth[field], attack.truth[field])
        self.assertFalse(any(x == (0, "TEXT") for x in normal.dxf.blocks["ROLLER_FRAME"]))
        cadence = attack.dxf.blocks["ROLLER_FRAME"]
        self.assertEqual(sum(x == (0, "TEXT") for x in cadence), 1)
        self.assertIn((1, r"\U+8F93\U+9001\U+7EBF"), cadence)

    def test_exact_engine_invocation_shape(self):
        dll = Path("CAD2VC.dll")
        cmd = cli_command(dll, Path("spaces 中文.dxf"), Path("blueprint.v1.json"), Path("slices"), "REAL-X")
        self.assertEqual(cmd, ["dotnet",str(dll),"recognize","--input","spaces 中文.dxf",
                              "--output","blueprint.v1.json","--svg-dir","slices","--source-label","REAL-X"])


class ContractTests(unittest.TestCase):
    def test_schema_good_and_sha_pin(self):
        validate(blueprint(), SCHEMA, source_sha=DIGEST, source_label="unit")
        with self.assertRaisesRegex(ValidationError, "differs"):
            validate(blueprint(), SCHEMA, source_sha="b"*64)

    def test_missing_array_type_and_bounds_fail(self):
        b = blueprint()
        del b["issues"]
        with self.assertRaisesRegex(ValidationError, "missing fields"):
            validate(b, SCHEMA)
        b = blueprint(walls=[line("w", [0,0], [800,0])])
        b["walls"][0]["thicknessMm"] = 49
        with self.assertRaisesRegex(ValidationError, "schema bounds"):
            validate(b, SCHEMA)
        b["walls"][0]["thicknessMm"] = True
        with self.assertRaisesRegex(ValidationError, "incorrect type"):
            validate(b, SCHEMA)

    def test_duplicate_id_bad_tree_or_degenerate_wall_fail(self):
        for change, error in [(lambda b: b["walls"][0].update(id="walls"), "duplicate id"),
                              (lambda b: b["walls"][0].update(groupId="other"), "dangling groupId"),
                              (lambda b: b["walls"][0].update(endMm=[0,0]), "degenerate"),
                              (lambda b: b["groups"][0].update(memberCount=9), "memberCount")]:
            b = blueprint(walls=[line("w", [0,0], [800,0])])
            change(b)
            with self.assertRaisesRegex(ValidationError, error):
                validate(b, SCHEMA)

    def test_private_path_parent_traversal_and_unknown_keywords_fail(self):
        for loc in ("../secret.svg","file:test.svg","https://z/a.svg","a%2f..%2fsecret.svg","a//z.svg"):
            b = blueprint(groups=[dict(group("g", "wall_partition",0), svgSliceRelPath=loc)])
            with self.assertRaises(ValidationError):
                validate(b, SCHEMA)
        b = blueprint()
        b["source"]["fileName"] = r"J:\examples\redacted.dwg"
        with self.assertRaises(ValidationError):
            validate(b, SCHEMA)
        with self.assertRaisesRegex(ValidationError, "unsupported schema keyword"):
            validate(blueprint(), dict(SCHEMA, allOf=[]))

    def test_source_partial_cannot_commit_and_never_promote_preview_group(self):
        row = line("w", [0,0],[800,0])
        b = blueprint(walls=[row])
        b["source"]["coverage"] = "PARTIAL"
        with self.assertRaisesRegex(ValidationError, "partial source"):
            validate(b, SCHEMA)
        b["walls"][0]["status"] = "ASSUMED_PREVIEW"
        b["groups"][0]["status"] = "ASSUMED_PREVIEW"
        validate(b, SCHEMA)

    def test_imported_missing_coverage_unitless_loss_nonmodel_and_red_never_commit(self):
        for changes, absent, phrase in [({}, "coverage", "missing or partial"),
            ({"insUnits":0}, None, "INSUNITS"), ({"insUnits":True}, None, "INSUNITS"),
            ({"lossCounts":{"UNRESOLVED_XREF":1}}, None, "lossCounts"),
            ({"lossCounts":{"UNRESOLVED_XREF":False}}, None, "lossCounts"),
            ({}, "lossCounts", "lossCounts"), ({"modelSpaceOnly":False}, None, "scope"),
            ({"scope":"PAPER_SPACE"}, None, "scope")]:
            for mode in ("spatial_plus_dpss", "spatial_offline"):
                with self.subTest(mode=mode, fields=changes, absent=absent):
                    b = blueprint(walls=[line("w", [0,0],[1000,0])], recognitionMode=mode)
                    if absent:
                        b["source"].pop(absent)
                    b["source"].update(changes)
                    with self.assertRaisesRegex(ValidationError, phrase):
                        validate(b, SCHEMA)
        for group_id in (None, "walls"):
            b = blueprint(walls=[line("w", [0,0],[1000,0])],
                issues=[{"id":"i", "severity":"RED", "groupId":group_id,
                         "code":"AMBIGUOUS_GEOMETRY", "summary":"ambiguous", "positionMm":[0,0]}])
            with self.assertRaisesRegex(ValidationError, "RED issue"):
                validate(b, SCHEMA)

    def test_independent_source_bound_calibration_and_disjoint_red_group(self):
        calibration = {"contract":"cad2vc.calibration.v1", "basis":"REVIEWED_REFERENCE",
                       "sourceSha256":DIGEST, "scaleMmPerUnit":25.4, "approvalRef":"approved-37"}
        b = blueprint(walls=[line("w", [0,0], [1000,0])],
            groups=[group("walls","wall_partition",1), group("review","wall_partition",0,"RED_UNRESOLVED")],
            issues=[{"id":"red", "groupId":"review", "severity":"RED", "code":"AMBIGUOUS_GEOMETRY",
                     "summary":"different review group", "positionMm":[4000,2000]}])
        b["source"].update(insUnits=0, unitCalibration=dict(calibration))
        validate(b, SCHEMA, unit_calibration=calibration)
        with self.assertRaisesRegex(ValidationError, "bound reviewed calibration"):
            validate(b, SCHEMA)
        with self.assertRaisesRegex(ValidationError, "bound reviewed calibration"):
            validate(b, SCHEMA, unit_calibration=dict(calibration, sourceSha256="b"*64))
        for unsafe in ("UNRESOLVED_XREF", "BRIDGE_BUDGET", "UNKNOWN_ACQUISITION_FAILURE"):
            b["issues"][0].update(code=unsafe)
            with self.assertRaisesRegex(ValidationError, "RED issue"):
                validate(b, SCHEMA, unit_calibration=calibration)

    def test_committed_group_status_and_exact_source_ids_are_not_inferred(self):
        b = blueprint(walls=[line("w", [0,0], [1000,0])])
        b["walls"][0].pop("sourceIds")
        with self.assertRaisesRegex(ValidationError, "sourceIds"):
            validate(b, SCHEMA)
        b["walls"][0]["sourceIds"] = ["M/100:0"]
        b["groups"][0]["status"] = "ASSUMED_PREVIEW"
        with self.assertRaisesRegex(ValidationError, "preview or unresolved group"):
            validate(b, SCHEMA)
        b["walls"][0]["status"] = "ASSUMED_PREVIEW"
        validate(b, SCHEMA)

    def test_svg_evidence_rejects_sibling_traversal_and_junction_in_actual_path_walk(self):
        output = BENCH_DIR / "out"
        output.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=output) as parent:
            case = Path(parent)/"case"
            safe = case/"nested"
            safe.mkdir(parents=True)
            svg = safe/"approved.svg"
            svg.write_bytes(b'<svg xmlns="http://www.w3.org/2000/svg"/>')
            self.assertEqual(assert_case_artifact(case, "nested/approved.svg"), svg)
            for suspect in ("../sibling/escape.svg", "nested/./approved.svg", "nested../x.svg",
                            "nested /x.svg", "nested/%2e%2e/x.svg", "nested/nul.svg",
                            "nested/approved.svg:other", "nested/approved.svg.", "//server/x.svg"):
                with self.assertRaises(ValidationError, msg=suspect):
                    assert_case_artifact(case, suspect)
            original_lstat = Path.lstat
            checked = []
            def reparse_lstat(p):
                if p == safe:
                    r = original_lstat(p)
                    return SimpleNamespace(st_mode=r.st_mode, st_nlink=r.st_nlink,
                                           st_file_attributes=0x400)
                checked.append(p)
                return original_lstat(p)
            with patch.object(Path, "lstat", reparse_lstat):
                with self.assertRaisesRegex(ValidationError, "junction"):
                    assert_case_artifact(case, "nested/approved.svg")
                with self.assertRaisesRegex(ValidationError, "junction"):
                    child_path(case, "nested", "approved.svg")
            self.assertNotIn(svg, checked, "must not inspect the target behind a junction")

    def test_bad_opening_host_and_door_sill(self):
        opening = {"id":"door", "hostId":"unknown","kind":"swing_door","centerMm":[800,0],
                   "clearWidthMm":1000,"clearHeightMm":2200,"sillHeightMm":0,"status":"ASSUMED_PREVIEW"}
        b = blueprint(walls=[line("w",[0,0],[800,0])], openings=[opening])
        with self.assertRaisesRegex(ValidationError, "host"):
            validate(b, SCHEMA)
        opening.update(hostId="w", sillHeightMm=75)
        with self.assertRaisesRegex(ValidationError, "has a sill"):
            validate(b, SCHEMA)

    def test_nonfinite_and_duplicate_json_are_errors(self):
        local = BENCH_DIR / "out"
        local.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=local) as p:
            fp = Path(p)/"invalid.json"
            for invalid in ('{"a": NaN}', '{"a":1,"a":2}'):
                fp.write_text(invalid, encoding="utf-8")
                with self.assertRaises(ValidationError):
                    read_json(fp)


class MetricTests(unittest.TestCase):
    def test_fit_rejects_wrong_anchor_direction_and_terminal_overreach(self):
        t = {"startMm":[0,0],"endMm":[1000,0]}
        self.assertIsNotNone(_line_fit({"startMm":[1001,35],"endMm":[4,35]}, t,50,3))
        self.assertIsNone(_line_fit({"startMm":[0,51],"endMm":[1000,51]}, t,50,3))
        self.assertIsNone(_line_fit({"startMm":[0,9],"endMm":[5000,9]}, t,50,3))
        self.assertIsNone(_line_fit({"startMm":[0,0],"endMm":[997,65]}, t,80,3))

    def test_max_cardinality_uses_augmenting_path(self):
        p = [{"id":"p0","centerMm":[6,0]}, {"id":"p1","centerMm":[-30,0]}]
        t = [{"id":"t0","centerMm":[0,0]}, {"id":"t1","centerMm":[90,0]}]
        self.assertEqual(_matching("columns",p,t), [(0,1),(1,0)])

    def test_width_shift_and_duplicate_are_not_placed_correctly(self):
        t = truth(walls=[{"id":"ref","startMm":[0,0],"endMm":[1000,0],"thicknessMm":230}])
        b = blueprint(walls=[line("a",[0,0],[1000,0]),line("b",[0,0],[1000,0])])
        stats = score(b,t,SCHEMA)["committed"]
        self.assertEqual(stats["totals"]["correctPlacementCount"],0)
        self.assertEqual(stats["totals"]["wrongPlacementCount"],2)
        self.assertEqual(stats["totals"]["criticalMissingCount"],1)
        self.assertEqual(stats["totals"]["planarOverlapCount"],1)
        self.assertEqual(stats["classes"]["walls"]["wallThicknessMaeMm"],30)
        self.assertIsNone(stats["totals"]["clashCount3D"])

    def test_180_directed_orientation_or_wrong_type_distinguished(self):
        t = truth(equipment=[
            {"id":"ref0","centerMm":[0,0],"category":"conveyor","yawDeg":5,"yawPeriod":360},
            {"id":"ref1","centerMm":[500,0],"category":"crate","yawDeg":0,"yawPeriod":180}])
        pred = [equipment("reverse",[0,0],185),equipment("agv",[500,0],180,category="agv")]
        measured = score(blueprint(equipment=pred),t,SCHEMA)["committed"]
        self.assertEqual(measured["totals"]["wrongOrientationCount"],1)
        self.assertEqual(measured["totals"]["wrongPlacementCount"],2)
        self.assertEqual(measured["classes"]["equipment"]["misplaced"][0]["errors"],["wrongEquipment"])
        self.assertEqual(measured["classes"]["equipment"]["wrongOrientation"],["reverse"])

    def test_hard_negatives_and_correct_tight_fence_separate(self):
        expected = {"id":"tight","startMm":[0,500],"endMm":[1000,500],"tag":"TIGHT_REAL_FENCE"}
        negatives = [{"id":"conveyor","startMm":[0,0],"endMm":[1000,0],"predictedClass":"fences",
                      "tag":"CONVEYOR_FRAME"}]
        b = blueprint(fences=[line("false",[0,0],[1000,0],kind="fences"),
                            line("edge",[1000,500],[0,500],kind="fences",status="ASSUMED_PREVIEW")])
        answer = score(b,truth(fences=[expected],negative=negatives),SCHEMA)
        for stats in (answer["committed"],answer["includingPreview"]):
            self.assertEqual(stats["hardNegatives"]["falsePredictionCounts"],{"CONVEYOR_FRAME":1})
            self.assertEqual(stats["totals"]["wrongPlacementCount"],1)
        self.assertEqual(answer["committed"]["hardNegatives"]["tightFenceMisses"],1)
        self.assertEqual(answer["includingPreview"]["hardNegatives"]["tightFenceMisses"],0)

    def test_raw_authored_open_gap_cannot_be_scored_by_prediction(self):
        t = truth(openings=[{"id":"must-stay-open","kind":"swing_door","centerMm":[900,0],
                              "clearWidthMm":800,"axisMm":[1,0]}])
        b = blueprint(walls=[line("filled",[0,0],[1750,0])])
        stats = score(b,t,SCHEMA)["committed"]
        self.assertEqual(stats["totals"]["inlineObstructionCount"],1)
        self.assertEqual(stats["collisionChecks"]["inlineOpeningObstructions"][0]["obstructedMm"],800)

    def test_approved_embedded_contact_is_not_overlap(self):
        wall = line("w",[0,0],[1000,0])
        col = {"id":"column", "groupId":"columns","status":"VERIFIED", "centerMm":[500,0],
               "widthMm":300,"depthMm":300,"shape":"rect","yawDeg":45,
               "heightMm":5000,"embeddedInWall":True,"sourceIds":["M/column:0"]}
        t = truth(walls=[dict(wall,id="ref")],columns=[dict(col,id="cref")],permittedContacts=[["ref","cref"]])
        b = blueprint(walls=[wall],columns=[col])
        self.assertEqual(score(b,t,SCHEMA)["committed"]["totals"]["planarOverlapCount"],0)
        t["permittedContacts"].clear()
        self.assertEqual(score(b,t,SCHEMA)["committed"]["totals"]["planarOverlapCount"],1)

    def test_local_15m_overlay_and_missing_real_score_not_imputed(self):
        original = BENCH_DIR / "out"
        original.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=original) as where:
            fp = Path(where)/"comparison.svg"
            overlay_svg(fp, blueprint(), truth())
            box = tuple(map(float, xml.parse(fp).getroot().attrib["viewBox"].split()))
            self.assertEqual(box, (-7500, -7500, 15000, 15000))
        self.assertEqual(summarize([])["committed"]["measuredCaseCount"],0)
        self.assertIsNone(summarize([])["committed"]["classes"]["fences"]["recall"])


if __name__ == "__main__":
    unittest.main()
