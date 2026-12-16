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
from wave2_clearance_fixtures import CLEARANCE_ATTACK_FACTORIES, synthesize_clearance_attacks
from wave2_fixtures import WAVE2_FACTORIES, synthesize_wave2
from wave2_score import (_assess_clearance, _posts, GATE_SOURCE_HASHES, OPENING_KINDS,
                         labelled_for_wave2, score_wave2)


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


class Wave2Tests(unittest.TestCase):
    def test_original_six_wave1_truth_and_dxf_are_byte_locked(self):
        pins = {
            "ambiguous-anonymous": ("2d417a6f9f512f473757e8578504eba1e371d21af02df7e6dc53039288cb4b29",
                                    "a3ade384dd78c0cdd60c05a7bf325427a142a50152587a911930736ebbcdbe8f"),
            "island-vs-conveyor": ("a97ab02138a399065df13c0e583366adf629beb52a21b8e092368fb474a42453",
                                   "cecb971a996acd73030c4b4fed0034eee84cb117cfc8b6bacaa03f77d7a9d024"),
            "leaf-text-vs-fence": ("5ad0a35438aca3815c17e899b4520754383786aac6bc58e3c74aba450e83c506",
                                   "d3444e059edddb04af9b5a315845939eb312c041cdbfec5b081ecb92bbe51e58"),
            "rooms-vs-5s": ("dc88f3d837cf7e5dc1f23af7fd140f0623144fb859282853a2248f84442db0d6",
                            "5a736fc0914b8d4849653e1280acaf15896a8d7452c24bcc7f8877f1c7b71421"),
            "skew-grid": ("0996bb3951ceaf6e485603b1b258cb8a7175dff6a4f6f9089ddfcffa8df4ebfb",
                          "daf86564d83e99ba80aa92deaff69a05720efbb7f9a5fbc34aeae49f184cb438"),
            "wall-and-door": ("209dad37cc9e5eb80187d5f31146c4e9b4a8a9a4396766b322cbe58d82809131",
                               "6554c74b6c7fe781b26063bc4deb069f0a712b11d43aea96a720bd3b50b56552"),
        }
        o = BENCH_DIR/"out"
        o.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=o) as here:
            actual = {cad.stem:(sha256(cad),sha256(labels)) for cad,labels in synthesize(Path(here))}
        self.assertEqual(actual,pins)

    def test_new_independent_fixture_matrix_is_deterministic_and_has_all_eight_kinds(self):
        output = BENCH_DIR/"out"
        output.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=output) as a, tempfile.TemporaryDirectory(dir=output) as b:
            all_openings = set()
            cases_a, cases_b = synthesize_wave2(Path(a)), synthesize_wave2(Path(b))
            self.assertGreaterEqual(len(WAVE2_FACTORIES), 5)
            for (drawing, labels), (again, relabel) in zip(cases_a,cases_b,strict=True):
                self.assertEqual(sha256(drawing), sha256(again))
                t = read_json(labels)
                self.assertEqual(t, read_json(relabel))
                _check_truth(labelled_for_wave2(t))
                all_openings.update(g["kind"] for g in t["openings"])
                dxf = drawing.read_text(encoding="ascii").splitlines()
                codes = list(zip(dxf[0::2],dxf[1::2],strict=True))
                self.assertEqual({v for k,v in codes if k=="8"},{"0"})
                if t["caseId"] == "w2-wall-materials":
                    for entity in ("SOLID","HATCH","POLYLINE","LWPOLYLINE"):
                        self.assertIn(("0",entity),codes)
                if t["caseId"] == "w2-opening-gallery":
                    self.assertEqual({x["tag"] for x in t["negative"]},
                                     {"NARROW_FALSE_GAP","OCCUPIED_OPENING","CONVEYOR_FRAME"})
            self.assertEqual(all_openings,OPENING_KINDS)

    def test_immutable_legacy_gate_gross_and_net_are_distinct(self):
        case = FACTORIES[3]().truth
        case["inputSha256"] = GATE_SOURCE_HASHES[case["caseId"]]
        adapted = labelled_for_wave2(case)
        self.assertEqual(case["openings"][0]["clearWidthMm"],940)
        self.assertNotIn("verification",case["fences"][0])
        self.assertEqual(adapted["openings"][0]["grossWidthMm"],940)
        self.assertEqual(adapted["openings"][0]["clearWidthMm"],810)
        self.assertEqual(adapted["openings"][0]["widthCeilingMm"],810)
        case["inputSha256"] = "a"*64
        with self.assertRaisesRegex(ValidationError,"raw gate bytes"):
            labelled_for_wave2(case)

    def test_gate_both_posts_must_be_preserved_and_corner_not_duplicated(self):
        t = truth(openings=[{"id":"g","postAnchorsMm":[[0,0],[1300,0]]}])
        left = line("l",[-1000,0],[0,0],kind="fences")
        right = line("r",[1300,0],[3000,0],kind="fences")
        end = line("end",[3000,0],[3000,1700],kind="fences")
        t["uniqueFenceCornerPosts"] = True
        self.assertEqual(len(_posts({"fences":[left,right,end]},t)["duplicateCornerPosts"]),1)
        end["keepStartPost"] = False
        good = _posts({"fences":[left,right,end]},t)
        self.assertFalse(good["duplicateCornerPosts"])
        self.assertFalse(good["gatePostViolations"])
        right["keepStartPost"] = False
        self.assertEqual(_posts({"fences":[left,right,end]},t)["gatePostViolations"][0]["anchorMm"],[1300,0])

    def test_verified_gate_independent_scope_needs_net_axis_and_physical_host(self):
        known = {"id":"real-gate", "centerMm":[0,0], "kind":"safety_gate", "sillHeightMm":0,
                 "grossWidthMm":940,"clearWidthMm":810,"widthCeilingMm":810,"verification":"VERIFIED",
                 "axisMm":[1,0],"postAnchorsMm":[[-470,0],[470,0]],"physicalHostIds":["ref-a","ref-b"]}
        truth_a = dict(line("ref-a",[-1500,0],[-470,0],kind="fences"), verification="VERIFIED")
        truth_b = dict(line("ref-b",[470,0],[1500,0],kind="fences"), verification="VERIFIED")
        other = dict(line("ref-c",[0,3500],[2000,3500],kind="fences"), verification="VERIFIED")
        t = truth(fences=[truth_a,truth_b,other],openings=[known])
        gate = {"id":"detected", "hostId":"a", "peerHostId":"b", "centerMm":[0,0],"kind":"safety_gate","sillHeightMm":0,
                 "grossWidthMm":940,"clearWidthMm":810,"clearHeightMm":2100,"axisMm":[1,0],
                 "sourceIds":["M/gate:0"],"status":"VERIFIED"}
        p = blueprint(fences=[line("a",[-1500,0],[-470,0],kind="fences"),
           line("b",[470,0],[1500,0],kind="fences"),line("c",[0,3500],[2000,3500],kind="fences")],
           openings=[gate])
        def result():
            return score_wave2(p,t,SCHEMA,alias="unit",artifact_root=None)
        self.assertEqual(result()["wave2Gate"]["verifiedBadge"],"PASS")
        gate["peerHostId"] = "c"
        self.assertIn("wrongPhysicalOpeningHost",
                 result()["committed"]["classes"]["openings"]["misplaced"][0]["errors"])
        gate["peerHostId"] = "b"
        gate["hostId"] = "c"
        errors = result()["committed"]["classes"]["openings"]["misplaced"][0]["errors"]
        self.assertIn("wrongPhysicalOpeningHost",errors)
        gate.update(hostId="a",clearWidthMm=820,axisMm=[0,1])
        errors = result()["committed"]["classes"]["openings"]["misplaced"][0]["errors"]
        self.assertIn("overclaimedNetOpeningWidth",errors)
        self.assertIn("orientation",errors)

    def test_preview_only_label_cannot_inflate_verified_and_should_not_be_a_missing_verified(self):
        a = dict(line("ref",[0,0],[1000,0]),verification="ASSUMED_PREVIEW")
        t = truth(walls=[a])
        b = blueprint(walls=[line("found",[0,0],[1000,0],status="ASSUMED_PREVIEW")])
        b["groups"][0]["status"] = "ASSUMED_PREVIEW"
        outcome = score_wave2(b,t,SCHEMA,alias="unit",artifact_root=None)
        self.assertEqual(outcome["committed"]["totals"]["criticalMissingCount"],0)
        self.assertEqual(outcome["includingPreview"]["totals"]["correctPlacementCount"],1)
        b["groups"][0]["status"] = b["walls"][0]["status"] = "VERIFIED"
        outcome = score_wave2(b,t,SCHEMA,alias="unit",artifact_root=None)
        self.assertEqual(outcome["wave2Gate"]["verifiedBadge"],"BLOCK")

    def test_five_original_wave2_labels_and_dxf_stay_byte_locked(self):
        pins = {
            "w2-grid-shapes": ("19bcc1fc30eb7c8b62011196df33342cf4045224bee002dc786fcfbaedf393af",
                               "855bf1238f3a30f103a79e2a3aeb3f298b138bf9f0ce43672c188d861c7c511e"),
            "w2-nested-oblique-islands": ("1cb440badeea620ecd031481c79cc5bc9e08db9a84b504a54c239034f42fff68",
                                          "bddde3f9d3c113f2e22c6a2cb940eec8eaefe104c42cd7443adef266479e8f35"),
            "w2-opening-gallery": ("eea4efb0cdd0ef245d26e40cfaed403ff57cc5ef25e4bcae960757431e7cc5eb",
                                   "46482820a5e25a15054a63a68380e736a5f076260b570b377f95b9b7238900b0"),
            "w2-wall-materials": ("ab91f796cd35329fcdbdb0d869c4c9dafc51db62367673327f2f390702941d5c",
                                  "faa69e8716bbcbbacf1e6f4f8b7b2451dbc63370d2d04f8791d030b9e9e7cd99"),
            "w2-zero-layer-boundaries": ("d3a35c2a72ccd40eaac6ce7e415d3d0f9f28e0d34376d95a64a618fc416a753f",
                                         "b7f16aef6c9311051b79fb76074a25d80b2ac04908946fc8f5fbef4e297ac116"),
        }
        output=BENCH_DIR/"out"
        output.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=output) as parent:
            observed = {d.stem:(sha256(d),sha256(l)) for d,l in synthesize_wave2(Path(parent))}
        self.assertEqual(observed,pins)

    def test_clearance_regressions_are_separate_and_narrowest_continuous_space_is_not_summed(self):
        base = WAVE2_FACTORIES[2]().truth
        maxima = (465,465,600,1200)
        for factory, maximum in zip(CLEARANCE_ATTACK_FACTORIES,maxima,strict=True):
            attack = factory().truth
            probe,=attack["clearanceAttacks"]
            self.assertNotEqual(attack["caseId"],base["caseId"])
            self.assertEqual(len(attack["openings"]),len(base["openings"])-1)
            self.assertNotIn(probe["id"],{o["id"] for o in attack["openings"]})
            self.assertEqual(max(b-a for a,b in probe["freeIntervalsMm"]),maximum)
        output=BENCH_DIR/"out"
        output.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=output) as a,tempfile.TemporaryDirectory(dir=output) as b:
            one=[(d.name,sha256(d),sha256(l)) for d,l in synthesize_clearance_attacks(Path(a))]
            two=[(d.name,sha256(d),sha256(l)) for d,l in synthesize_clearance_attacks(Path(b))]
            self.assertEqual(one,two)

    def test_aperture_oracle_rejects_wrong_span_and_passes_proved_scoped_negative(self):
        weld = dict(line("ref-a",[-1500,0],[-650,0]),verification="VERIFIED")
        other = dict(line("ref-b",[650,0],[1500,0]),verification="VERIFIED")
        geometric = {"id":"pinched", "kind":"sliding_door", "centerMm":[0,0], "axisMm":[1,0],
                     "grossWidthMm":1300,"freeIntervalsMm":[[-550,650]],
                     "minStructurallyReportableWidthMm":900,"physicalHostIds":["ref-a","ref-b"],
                     "expectedRedDetail":"APERTURE_OBSTRUCTION"}
        labels=truth(walls=[weld,other],clearanceAttacks=[geometric])
        opening={"id":"candidate","hostId":"a","peerHostId":"b","status":"VERIFIED","kind":"sliding_door",
                 "grossWidthMm":1300,"clearWidthMm":1200,"clearHeightMm":2100,"sillHeightMm":0,
                 "axisMm":[1,0],"centerMm":[0,0],"functionalSafety":"NOT_ASSESSED","sourceIds":["M/test:0"]}
        b=blueprint(walls=[line("a",[-1500,0],[-650,0]),line("b",[650,0],[1500,0])],openings=[opening])
        def outcome():
            return _assess_clearance(b,labels)[1][0]
        self.assertEqual(outcome()["status"],"UNSAFE_OR_DUPLICATE_APERTURE") # 1200 centred at nominal 0 overlaps lip
        opening["centerMm"]=[50,0]
        accepted=outcome()
        self.assertEqual(accepted["status"],"CONSERVATIVE_REDUCED")
        self.assertEqual(accepted["uncreditedOptionalReducedIds"],["candidate"])
        opening["status"]="USER_CONFIRMED"
        with self.assertRaisesRegex(ValidationError,"cannot manufacture human-confirmed"):
            score_wave2(b,labels,SCHEMA,alias="unit",artifact_root=None)
        opening["status"]="VERIFIED"
        geometric["freeIntervalsMm"]=[[-650,-50],[50,650]]
        self.assertEqual(outcome()["maxContinuousNetMm"],600)
        self.assertEqual(outcome()["status"],"UNSAFE_OR_DUPLICATE_APERTURE") # cannot combine both open pieces
        b["openings"].clear()
        self.assertEqual(outcome()["status"],"MISSING_REFUSAL_EVIDENCE")
        b["groups"].append(group("local-red","wall_partition",0,"RED_UNRESOLVED"))
        b["issues"]=[{"id":"evidence", "severity":"RED", "groupId":"local-red", "code":"AMBIGUOUS_GEOMETRY",
                      "summary":"AMBIGUOUS_GEOMETRY: APERTURE_OBSTRUCTION", "positionMm":[0,0]}]
        self.assertEqual(outcome()["status"],"SCOPED_REFUSAL")
        b["issues"][0]["positionMm"]=[0,101]
        self.assertEqual(outcome()["status"],"MISSING_REFUSAL_EVIDENCE")


if __name__ == "__main__":
    unittest.main()
