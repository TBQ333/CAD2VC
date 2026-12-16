"""CAD2VC-007: explicit default-height opt-in, local safety, asset dispatch and clean undo."""
from copy import deepcopy
from pathlib import Path
import sys
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from vc_plugin.blueprint import Blueprint, ContractError
from vc_plugin.geometry_host import mesh_for
from vc_plugin.placement import Placement, PlacementError
from vc_plugin.session import Session
from w4_mock import MockHost, MockTimer, MockHud


PREVIEW = "ASSUMED_PREVIEW"
VERIFIED = "VERIFIED"


def sample():
    def group(key, kind, count, *tags):
        return dict(id=key, kind=kind, status=PREVIEW, memberCount=count, label=kind, evidence=list(tags))

    def volume(key, role, x):
        return dict(id="B"+key, ownerId=key, role=role, status=PREVIEW, zMinMm=0, zMaxMm=3000,
                    polygonMm=[[x,0], [x+300,0], [x+300,300], [x,300]])

    columns = [dict(id=f"C{i}", groupId="C", status=PREVIEW, centerMm=[x+150,150],
                    widthMm=300, depthMm=300, heightMm=3000, shape="rect", yawDeg=0,
                    sourceIds=[f"src{i}"], assumptionNote="height assumed")
               for i,x in enumerate((0,5000,10000,15000))]
    walls = [dict(id="W", groupId="W", status=PREVIEW, thicknessMm=300, heightMm=3000,
                  startMm=[20000,150], endMm=[20300,150], sourceKind="medial_axis_double",
                  elevationMm=0, assumptionNote="height and elevation assumed", sourceIds=["a","b"])]
    volumes = [volume(c["id"], "column", c["centerMm"][0]-150) for c in columns]
    volumes.append(volume("W", "wall_body", 20000))
    groups = [group("C", "column_grid", 4, "non_collinear_lattice", "occupied_corners", "rack_spacing_veto"),
              group("W", "wall_partition", 1, "medial_axis_double", "measured_common_support", "height_unconfirmed")]
    return dict(schemaVersion="blueprint.v1", engineVersion="0.3.1", units="mm",
                source=dict(sha256="0"*64, coverage="COMPLETE", insUnits=4, lossCounts={}, modelSpaceOnly=True),
                groups=groups, issues=[], columns=columns, walls=walls, equipment=[], fences=[], openings=[],
                previewPlanClear={r["id"]:True for r in columns+walls},
                structuralPlanClear={r["id"]:True for r in columns+walls},
                assembly3d=dict(version="assembly3d.v1", scope="BLUEPRINT_PARAMETER_ENVELOPES",
                                status="ASSESSED", inputCoverage="COMPLETE", automatic3dPlacementAllowed=False,
                                nativeVcMesh="NOT_RUN", volumes=volumes, fenceSegments=[], clashes=[],
                                apertureIntrusions=[], committedClashes=0, threeDimensionalClashes=0))


def add_device(data, status=VERIFIED):
    data["groups"].append(dict(id="E", kind="equipment_family", status=status, memberCount=1, label="test"))
    data["equipment"].append(dict(id="E1", groupId="E", status=status, centerMm=[23150,150], sizeMm=[300,300,1200],
                                  yawDeg=0, mirrored=False, matchScore=.99, matchMargin=.2, sourceIds=["model"],
                                  vcCatalogHint="example", catalogOriginToCenterMm=[150,150,0]))
    data["assembly3d"]["volumes"].append(dict(id="BE", ownerId="E1", role="equipment", status=status,
        zMinMm=0, zMaxMm=1200, polygonMm=[[23000,0],[23300,0],[23300,300],[23000,300]]))
    data["assembly3d"]["automatic3dPlacementAllowed"] = status == VERIFIED


def load(data):
    return Blueprint(None, data, "digest", None)


class Preview(unittest.TestCase):
    def setUp(self):
        self.host = MockHost(mesh_for)
        self.host.index_local = Mock()
        self.host.cancel_index = Mock()
        self.host.indexing = False
        self.timer = MockTimer()
        self.session = Session(Placement(self.host), self.timer, MockHud())
        self.before = self.host.snapshot_originals()

    def run_job(self, data, **options):
        job = Mock()
        job.poll.return_value = load(data)
        with patch("vc_plugin.session.EngineJob", return_value=job):
            self.session.start("sample.dxf", "workspace", "package", asset_index="index", **options)
        self.timer.pulse()
        return job

    def finish(self):
        for _ in range(200):
            if not self.timer.callback:
                return
            self.timer.pulse()
        self.fail("nonterminal session")

    def test_preview_opt_in_excludes_devices_and_never_rewrites_preview(self):
        data = sample()
        add_device(data)
        self.run_job(data, preview=True)
        self.assertEqual(self.session.state, "PLACING")
        self.assertFalse(self.host.generated)
        self.finish()
        self.assertEqual(self.session.state, "COMPLETE")
        self.assertEqual(len(self.host.generated), 5)
        self.assertTrue(all(x.visible and x.record["status"] == "USER_CONFIRMED" for x in self.host.generated))
        self.assertEqual(self.session.blueprint.groups["C"]["status"], PREVIEW)
        self.assertIn("3000", self.session.preview_summary())
        with self.assertRaisesRegex(ContractError, "CLEAR_EXISTING_MANAGED_FIRST"):
            self.session.place_safe_preview()
        self.assertEqual(self.session.undo_group("W"), 1)
        self.assertEqual(self.session.clear(), 4)
        self.assertEqual(self.session.clear(), 0)
        self.host.index_local.assert_not_called()
        self.host.assert_originals(self.before)

    def test_clash_endpoints_not_entire_grid_and_separate_red(self):
        data = sample()
        a = data["assembly3d"]
        a.update(clashes=[dict(a="BC0", b="BC1")], threeDimensionalClashes=1)
        data["issues"].append(dict(id="BAD", code="AMBIGUOUS_GEOMETRY", groupId="W",
                                   severity="RED", summary="ambiguous", positionMm=[0,0]))
        data["previewPlanClear"]["C2"] = False
        bp = load(data)
        self.assertEqual([r["ownerId"] for r in bp.preview_batch()], ["C3"])
        self.assertEqual(bp.preview_counts()[1], 4)
        with self.assertRaisesRegex(ContractError, "GROUP_CONFLICT"):
            bp.authorize_group("C")
        with self.assertRaisesRegex(ContractError, "AUTOMATIC_NOT_ALLOWED"):
            bp.batch()

    def test_unrelated_clash_does_not_veto_confirmed_group(self):
        data = sample()
        data["assembly3d"].update(clashes=[dict(a="BC0", b="BC1")], threeDimensionalClashes=1)
        bp = load(data)
        self.assertTrue(bp.authorize_group("W"))
        with self.assertRaisesRegex(ContractError, "GROUP_CONFLICT"):
            bp.authorize_group("C")
        self.session.load_blueprint(bp)
        self.session.confirm_group("W")
        self.finish()
        self.assertEqual(self.session.clear(), 1)
        self.host.assert_originals(self.before)

    def test_unknown_clearance_weak_evidence_partial_and_global_red_fail_closed(self):
        data = sample()
        data.pop("previewPlanClear")
        data.pop("structuralPlanClear")
        data["engineVersion"] = "0.3.0"
        with self.assertRaisesRegex(ContractError, "NO_SAFE_PREVIEW_STRUCTURES"):
            load(data).preview_batch()
        data = sample()
        data["previewPlanClear"]["W"] = 1
        with self.assertRaisesRegex(ContractError, "PREVIEW_CLEARANCE_CONTRACT"):
            load(data)
        data = sample()
        data["columns"][0]["heightMm"] = 5000
        data["columns"][1].pop("sourceIds")
        data["walls"][0]["sourceKind"] = "single_line_room"
        self.assertEqual([r["ownerId"] for r in load(data).preview_batch()], ["C2","C3"])
        data["issues"].append(dict(id="X", code="UNRESOLVED", severity="RED", summary="x", positionMm=[1,1]))
        with self.assertRaisesRegex(ContractError, "BLOCKING_RED_ISSUE"):
            load(data).preview_batch()
        data = sample()
        data["source"].update(coverage="PARTIAL", lossCounts={"READER_ERROR":1})
        data["assembly3d"].update(status="PARTIAL", inputCoverage="PARTIAL",
                                  threeDimensionalClashes=None, committedClashes=None)
        with self.assertRaisesRegex(ContractError, "INCOMPLETE_SOURCE"):
            load(data).preview_batch()

    def test_hard_clear_all_three_paths_and_legacy_compatibility(self):
        data = sample()
        cols, a = data["columns"], data["assembly3d"]
        for i in (4,5):
            xpos, key = i*5000, f"C{i}"
            cols.append(dict(cols[0], id=key, centerMm=[xpos+150,5150], sourceIds=[f"src{i}"]))
            a["volumes"].append(dict(a["volumes"][0], id="B"+key, ownerId=key,
                polygonMm=[[xpos,5000],[xpos+300,5000],[xpos+300,5300],[xpos,5300]]))
            data["previewPlanClear"][key] = data["structuralPlanClear"][key] = True
        data["groups"][0]["memberCount"] = 6
        data["previewPlanClear"]["C0"] = data["structuralPlanClear"]["C0"] = False
        data["previewPlanClear"]["W"] = False  # Weaker preview confidence is not physical obstruction.
        bp = load(data)
        with self.assertRaisesRegex(ContractError, "STRUCTURE_HARD_BLOCK"):
            bp.authorize_group("C")
        self.assertEqual([r["ownerId"] for r in bp.batch("W", confirm=True)], ["W"])
        self.assertEqual({r["ownerId"] for r in bp.preview_batch()}, {f"C{i}" for i in range(1,6)})
        self.session.load_blueprint(bp)
        self.session.confirm_group("W")
        self.finish()
        with self.assertRaisesRegex(ContractError, "STRUCTURE_HARD_BLOCK"):
            self.session.confirm_group("C")
        self.assertEqual(self.session.placement.managed_owner_ids(), {"W"})
        self.assertEqual(self.session.clear(), 1)
        self.host.assert_originals(self.before)

        legacy = deepcopy(data)
        for field in ("previewPlanClear", "structuralPlanClear"):
            legacy.pop(field)
        legacy["engineVersion"] = "0.3.0"
        self.assertEqual(len(load(legacy).batch("C", confirm=True)), 6)
        self.run_job(legacy, auto=True)
        self.assertEqual((self.session.state, self.session.error), ("FAILED", "ENGINE_RECEIPT_VERSION"))
        self.assertFalse(self.host.generated)

        for row in data["groups"] + cols + data["walls"] + a["volumes"]:
            row["status"] = VERIFIED
        a["automatic3dPlacementAllowed"] = True
        self.run_job(data, auto=True)
        self.finish()
        self.assertEqual(self.session.placement.managed_owner_ids(), {"W", *(f"C{i}" for i in range(1,6))})
        self.assertEqual(self.session.clear(), 6)
        self.host.assert_originals(self.before)

    def test_dual_receipt_must_be_complete_and_not_contradictory(self):
        for missing in (("previewPlanClear",), ("structuralPlanClear",), ("previewPlanClear", "structuralPlanClear")):
            data = sample()
            for key in missing:
                data.pop(key)
            with self.assertRaisesRegex(ContractError, "PREVIEW_CLEARANCE_CONTRACT"):
                load(data)
        data = sample()
        data["structuralPlanClear"]["W"] = False
        with self.assertRaisesRegex(ContractError, "PREVIEW_CLEARANCE_CONTRADICTION"):
            load(data)
        data["structuralPlanClear"].pop("W")
        with self.assertRaisesRegex(ContractError, "PREVIEW_CLEARANCE_CONTRACT"):
            load(data)

    def test_index_exactly_once_only_for_automatic_verified_demand(self):
        data = sample()
        add_device(data)
        self.run_job(data)
        self.host.index_local.assert_not_called()
        self.host.indexing = True
        self.run_job(data, auto=True)
        self.timer.pulse()
        self.assertIn("索引", self.session.status_stage)
        self.assertFalse(self.host.generated)
        self.host.indexing = False
        self.finish()
        self.host.index_local.assert_called_once_with("package", "index", "workspace", demanded_ids=("example",))
        self.assertEqual(len(self.host.generated), 1)
        self.assertEqual(self.host.generated[0].catalog, "example")
        self.assertEqual(self.session.clear(), 1)
        self.host.assert_originals(self.before)

    def test_zero_equipment_and_preview_only_equipment_skip_even_with_cache(self):
        for status in (None, PREVIEW):
            data = sample()
            if status:
                add_device(data, status)
            for rows in (data["groups"], data["columns"], data["assembly3d"]["volumes"]):
                for r in rows:
                    if r.get("groupId", r.get("ownerId", r["id"])[0]) == "C":
                        r["status"] = VERIFIED
            data["assembly3d"]["automatic3dPlacementAllowed"] = True
            self.host.indexing = True
            self.run_job(data, auto=True)
            self.finish()
            self.assertEqual(self.session.state, "COMPLETE")
            self.assertEqual(self.session.clear(), 4)
            self.host.index_local.assert_not_called()
            self.host.assert_originals(self.before)

    def test_shared_fence_posts_and_missing_member_hold_complete_ring(self):
        data = sample()
        data["groups"].append(dict(id="F", kind="fence_ring", label="test", memberCount=2, status=PREVIEW,
                                   evidence=["outside_dense_leaf_or_cluster", "supported_boundary", "post_support"]))
        a = data["assembly3d"]
        for i in (0,1):
            key = "F"+str(i)
            x = 30000+1000*i
            data["previewPlanClear"][key] = data["structuralPlanClear"][key] = True
            data["fences"].append(dict(id=key, groupId="F", status=PREVIEW, sourceIds=["post"+str(i)],
                                       startMm=[x,0], endMm=[x+1000,0], heightMm=2000, assumptionNote="height assumed"))
            a["fenceSegments"].append(dict(id="S"+key, ownerId=key, startMm=[x,0], endMm=[x+1000,0],
                                           keepStartPost=i == 0, keepEndPost=True))
            for px in ([x, x+1000] if i == 0 else [x+1000]):
                a["volumes"].append(dict(id="P"+str(px), ownerId=key, role="fence_post", status=PREVIEW,
                                         anchorMm=[px,0], circleMm=dict(centerMm=[px,0], radiusMm=40),
                                         zMinMm=0, zMaxMm=2000))
            a["volumes"].append(dict(id="rail"+key, ownerId=key, role="fence_panel", status=PREVIEW,
                                     zMinMm=100, zMaxMm=1900, polygonMm=[
                                         [x+40,-20], [x+960,-20], [x+960,20], [x+40,20]]))
        self.run_job(data, preview=True)
        self.finish()
        self.assertEqual(self.session.placement.managed_counts(), dict(column=4,wall_body=1,fence_post=3,fence_panel=2))
        self.assertEqual(self.session.clear(), 10)
        self.host.assert_originals(self.before)
        data["groups"][-1]["evidence"][-1] = "modular_perimeter"
        self.assertEqual(load(data).preview_counts()[0]["fences"], 2)
        data["groups"][-1]["evidence"][-1] = "unsupported"
        self.assertEqual(load(data).preview_counts()[0]["fences"], 0)
        data["groups"][-1]["evidence"][-1] = "post_support"
        data["previewPlanClear"]["F1"] = False
        self.assertEqual(load(data).preview_counts()[0]["fences"], 0)

        # Separate groups may still share the same physically owned corner post.
        data["previewPlanClear"]["F1"] = True
        data["groups"][-1]["memberCount"] = 1
        data["groups"].append(dict(data["groups"][-1], id="T"))
        data["fences"][-1]["groupId"] = "T"
        self.run_job(data, preview=True)
        self.finish()
        for group in ("F", "T"):
            with self.assertRaisesRegex(ContractError, "UNDO_DEPENDENCY_CLEAR_ALL"):
                self.session.undo_group(group)
        self.assertEqual(self.session.clear(), 10)
        self.host.assert_originals(self.before)
        data["previewPlanClear"]["F0"] = data["structuralPlanClear"]["F0"] = False
        self.assertEqual(load(data).preview_counts()[0]["fences"], 0)

    def test_aperture_holds_both_hosts_and_body_without_blocking_unrelated_columns(self):
        data = sample()
        a = data["assembly3d"]
        data["walls"].append(dict(data["walls"][0], id="V", groupId="V", sourceIds=["c","d"],
                                  startMm=[21200,150], endMm=[21500,150]))
        data["groups"].append(dict(data["groups"][1], id="V"))
        data["previewPlanClear"]["V"] = data["structuralPlanClear"]["V"] = True
        a["volumes"].append(dict(a["volumes"][-1], id="BV", ownerId="V",
                                 polygonMm=[[21200,0],[21500,0],[21500,300],[21200,300]]))
        data["openings"].append(dict(id="O", status=PREVIEW, kind="swing_door", hostId="W", peerHostId="V",
            centerMm=[20750,150], axisMm=[1,0], clearHeightMm=2100, clearWidthMm=900, grossWidthMm=900,
            sillHeightMm=0, functionalSafety="NOT_ASSESSED", sourceIds=["a","b","c","d","arc"]))
        a["volumes"].append(dict(id="BO", ownerId="O", role="lintel", status=PREVIEW, zMinMm=2100, zMaxMm=3000,
                                polygonMm=[[20300,0],[21200,0],[21200,300],[20300,300]]))
        self.assertEqual(len(load(data).preview_batch()), 7)
        self.run_job(data, preview=True)
        self.finish()
        for group in ("W", "V"):
            with self.assertRaisesRegex(ContractError, "UNDO_DEPENDENCY_CLEAR_ALL"):
                self.session.undo_group(group)
        self.assertEqual(len(self.host.generated), 7)
        self.assertEqual(self.session.undo_group("C"), 4)
        self.assertEqual(self.session.placement.managed_owner_ids(), {"W","V","O"})
        self.assertEqual(self.session.clear(), 3)
        self.host.assert_originals(self.before)
        data["previewPlanClear"]["V"] = data["structuralPlanClear"]["V"] = False
        bp = load(data)
        with self.assertRaisesRegex(ContractError, "STRUCTURE_HARD_BLOCK"):
            bp.authorize_group("W")
        self.assertEqual(bp.preview_counts()[0]["walls"], 0)
        data["previewPlanClear"]["V"] = data["structuralPlanClear"]["V"] = True
        a.update(apertureIntrusions=[dict(openingId="O",bodyId="BC0")], threeDimensionalClashes=1)
        bp = load(data)
        self.assertEqual([r["ownerId"] for r in bp.preview_batch()], ["C1","C2","C3"])
        for group in ("C","W","V"):
            with self.assertRaisesRegex(ContractError, "GROUP_CONFLICT"):
                bp.authorize_group(group)

    def test_reentrant_cancel_breaks_microbatch_before_next_root(self):
        self.run_job(sample(), preview=True)
        original = self.host.set_pose
        def cancel(*args):
            original(*args)
            self.session.cancel()
        self.host.set_pose = cancel
        self.timer.pulse()
        self.assertEqual(self.session.state, "CANCELLED")
        self.assertEqual(sum(e[0] == "create" for e in self.host.events), 1)
        self.assertFalse(self.host.generated)
        self.host.assert_originals(self.before)

    def test_cancel_index_and_reopen_do_not_lose_reaper(self):
        data = sample()
        add_device(data)
        self.host.indexing = True
        job = self.run_job(data, auto=True)
        job.running = True
        self.session.close()
        self.assertIsNone(self.timer.callback)
        self.session.reopen()
        self.assertIsNotNone(self.timer.callback)
        job.running = False
        self.finish()
        self.assertEqual(self.session.state, "CANCELLED")
        self.assertFalse(self.host.generated)
        job.cancel.assert_called_once()

    def test_fault_rolls_back_pending_and_clear_honors_user_attachments(self):
        self.run_job(sample(), preview=True)
        self.timer.pulse()
        self.assertTrue(self.host.generated)
        self.session.fail_tick()
        self.assertEqual(self.session.state, "FAILED")
        self.assertFalse(self.host.generated)
        self.run_job(sample(), preview=True)
        self.finish()
        self.host.generated[0].attached = True
        with self.assertRaises(PlacementError):
            self.session.clear()
        self.assertEqual(len(self.host.generated), 5)
        self.host.generated[0].attached = False
        self.assertEqual(self.session.clear(), 5)
        self.host.assert_originals(self.before)


if __name__ == "__main__":
    unittest.main()
