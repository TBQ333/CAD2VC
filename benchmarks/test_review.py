"""Explicit B/C choices, poses, rollback, remembered mappings and local profiles."""
from importlib import import_module
import math
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

from test_007_session import sample, load, PREVIEW
from vc_plugin.blueprint import DEFAULT_MM, ContractError, profile_mm
from vc_plugin.session import Session
from vc_plugin.placement import Placement, pose_for
from vc_plugin.geometry_host import mesh_for
from w4_mock import MockHost, MockTimer

with patch.dict(sys.modules, {"vcCore": SimpleNamespace()}):
    panel = import_module("vc_plugin.cmd_CAD2VC")


def receipt():
    raw = sample()
    raw.update(dimensionsMm=DEFAULT_MM.copy(), equipmentReview=[])
    for n, reflected in enumerate((False, True), 1):
        g = "G"+str(n)
        raw["groups"].append(dict(id=g, kind="equipment_family", status=PREVIEW, label="test",
                                  memberCount=2, evidence=["manual_model_choice"]))
        raw["equipmentReview"].append(dict(groupId=g, signature=str(n)*64, observed=3, eligible=2,
            reflected=reflected, widthMm=1000, depthMm=500, options=[dict(
                catalogId="rotated", name="Unit", category="machine", quarterTurn=1, sizeMm=[480,980,880],
                originToCenterMm=[110,-150,-25], outlineScore=.87)]))
        for j, angle in enumerate((-20, 90)):
            x,y = 28010+n*4000,1000+j*2300
            eid = f"E{n}{j}"
            row = dict(id=eid, groupId=g, status=PREVIEW, category="placeholder", mirrored=reflected,
                       matchReason="DIMENSIONAL_PROXY", centerMm=[x,y], sizeMm=[1000,500,1600],
                       yawDeg=angle, elevationMm=0, sourceIds=[eid])
            raw["equipment"].append(row)
            a = math.radians(angle)
            c,s = math.cos(a),math.sin(a)
            polygon = [[x+i*c-k*s, y+i*s+k*c] for i,k in ((-500,-250),(500,-250),(500,250),(-500,250))]
            raw["assembly3d"]["volumes"].append(dict(id="V"+eid, ownerId=eid, role="equipment",
                status=PREVIEW, zMinMm=0, zMaxMm=1600, polygonMm=polygon))
    return raw


class RouteTests(unittest.TestCase):
    def test_custom(self):
        b=load(receipt())
        model=dict(key="abc",signature="1"*64)
        rows=b.equipment_batch({"G1":"U3"},model)
        self.assertEqual([r["equipment"]["yawDeg"] for r in rows],[250,0])
        self.assertEqual(rows[0]["equipment"]["reservationMm"],[500,1000])
        for group,code in [("G1","UA"),("G1","U4"),("G2","U0")]:
            with self.assertRaises(ContractError):
                b.equipment_batch({group:code},model)

    def test_individual_turn(self):
        raw=receipt()
        raw["processHints"]=[dict(ownerId="E1"+str(i),segments=0,run="",yawDeg=a,evidence="operator")
                             for i,a in enumerate((70,270))]
        model=dict(key="abc",signature="1"*64)
        rows=load(raw).equipment_batch({"G1":"UA"},model)
        self.assertEqual([r["equipment"]["yawDeg"] for r in rows],[70,270])
        raw["processHints"][1]["evidence"]="conflicting_ports"
        with self.assertRaises(ContractError):
            load(raw).equipment_batch({"G1":"UA"},model)


class ReviewTests(unittest.TestCase):
    def setUp(self):
        self.bp = load(receipt())
        self.host, self.timer = MockHost(mesh_for), MockTimer()
        self.host.index_local = Mock()
        self.host.indexing = False
        self.host.catalog_problem = Mock(return_value=None)
        self.session = Session(Placement(self.host), self.timer)
        self.before = self.host.snapshot_originals()
        self.session.load_blueprint(self.bp)
        self.session._index_args = ("package", "", "workspace")

    def finish(self):
        for _ in range(200):
            if self.timer.callback is None:
                return
            self.timer.pulse()
        self.fail("session stalled")

    def test_reviewed_pose_uses_actual_base_and_rotated_reservation(self):
        s = self.session
        fit = self.host.fit
        def measured(world, ref, eq):
            fit(world,ref,eq)
            self.assertEqual(eq["reservationMm"],[500,1000])
            x,y,z = eq["catalogOriginToCenterMm"]
            return x+.02,y-.04,z-.1
        self.host.fit = measured
        s.confirm_equipment({"G2":"B1R"})
        self.finish()
        self.assertEqual(s.state, "COMPLETE")
        for ref in self.host.generated:
            p = ref.matrix
            eq = ref.fit_record
            x,y,z = eq["catalogOriginToCenterMm"]
            self.assertAlmostEqual(p[12]+(x+.02)*p[0]+(y-.04)*p[4],eq["centerMm"][0])
            self.assertAlmostEqual(p[13]+(x+.02)*p[1]+(y-.04)*p[5],eq["centerMm"][1])
            self.assertAlmostEqual(p[14]+z-.1,0)
        s.placement.begin(self.bp.equipment_batch({"G2":"B1R"}))
        self.assertFalse(s.placement.busy)
        self.assertEqual(s.clear(),2)
        self.host.assert_originals(self.before)

    def test_failed_swap_retains_all_originals(self):
        s=self.session
        s.confirm_equipment({"G1":"C"})
        self.finish()
        old=list(self.host.generated)
        self.host.clone=Mock(side_effect=RuntimeError("refused"))
        s.confirm_equipment({"G1":"B1"},replacing=True)
        self.finish()
        self.assertEqual(s.state,"FAILED")
        self.assertEqual(s.choices,{"G1":"C"})
        self.assertTrue(all(self.host.contains(self.host.world(),v) for v in old))
        self.assertEqual(s.clear(),2)
        self.host.assert_originals(self.before)

    def test_swap_whole_families_and_reverse(self):
        s=self.session
        s.confirm_equipment({"G1":"C","G2":"C"})
        self.finish()
        old=list(self.host.generated)
        s.confirm_equipment({"G1":"B1","G2":"B1R"},replacing=True)
        self.finish()
        self.assertEqual(s.state,"COMPLETE")
        self.assertEqual(s.choices,{"G1":"B1","G2":"B1R"})
        self.assertEqual(s.placement.managed_summary()[0],{"equipment_similar":4})
        self.assertTrue(all(not self.host.contains(self.host.world(),v) for v in old))
        s.confirm_equipment({"G2":"C"},replacing=True)
        self.finish()
        self.assertEqual(s.choices,{"G1":"B1","G2":"C"})
        self.assertEqual(s.clear(),4)
        self.host.assert_originals(self.before)

    def test_missing_model_keeps_original_and_rejects_stale(self):
        s=self.session
        s.confirm_equipment({"G1":"C"})
        self.finish()
        old=list(self.host.generated)
        self.host.catalog_problem.return_value="MISSING_ASSET"
        s.confirm_equipment({"G1":"B1"},replacing=True)
        self.finish()
        self.assertEqual(s.choices,{"G1":"C"})
        self.assertTrue(all(self.host.contains(self.host.world(),v) for v in old))
        self.assertEqual(s.clear(),2)
        with self.assertRaisesRegex(ContractError,"REPLACE_PLACED_ONLY"):
            s.confirm_equipment({"G2":"C"},replacing=True)

    def test_mixed_batch_clones_and_returns_the_actual_center(self):
        s = self.session
        self.assertFalse(self.bp.catalog_demand())
        self.assertTrue(all(x["role"] != "equipment" for x in self.bp.preview_batch()))
        with self.assertRaisesRegex(ContractError, "EXPLICIT_MODEL_CHOICE_REQUIRED"):
            s.confirm_group("G1")
        self.assertEqual(4, s.confirm_equipment({"G1":"B1R", "G2":"C"}))
        self.host.index_local.assert_called_once_with("package", "", "workspace", demanded_ids=("rotated",))
        self.assertEqual(s.state, "INDEXING")
        self.assertEqual(len(self.host.generated), 0)
        self.finish()
        self.assertEqual(s.state, "COMPLETE")
        self.assertEqual(s.choices, {"G1":"B1R", "G2":"C"})
        self.assertEqual(s.placement.managed_summary()[0], {"equipment_proxy":2, "equipment_similar":2})
        self.assertEqual(sum(e[0]=="load" for e in self.host.events), 1)
        self.assertEqual(sum(e[0]=="clone" for e in self.host.events), 1)
        for ref in self.host.generated:
            p = ref.matrix
            self.assertAlmostEqual(p[0]*p[5]-p[4]*p[1], 1)
            if ref.kind == "equipment":
                eq = ref.fit_record
                self.assertFalse(eq["mirrored"])
                self.assertIn(eq["yawDeg"], (250,0))
                ox,oy,oz = eq["catalogOriginToCenterMm"]
                self.assertAlmostEqual(p[12]+ox*p[0]+oy*p[4],eq["centerMm"][0])
                self.assertAlmostEqual(p[13]+ox*p[1]+oy*p[5],eq["centerMm"][1])
                self.assertAlmostEqual(p[14]+oz,0)
            else:
                self.assertTrue(ref.record["sourceReflected"])
                for (u,v,z),xy in zip(ref.mesh[0],ref.record["polygonMm"]):
                    self.assertAlmostEqual(p[12]+u*p[0]+v*p[4],xy[0])
                    self.assertAlmostEqual(p[13]+u*p[1]+v*p[5],xy[1])
        with self.assertRaisesRegex(ContractError,"GROUP_ALREADY_PLACED"):
            s.confirm_equipment({"G1":"C"})
        self.assertEqual(2,s.undo_group("G1"))
        self.assertEqual(s.choices, {"G2":"C"})
        self.assertEqual(2,s.clear())
        self.host.assert_originals(self.before)

    def test_retry_after_catalog_deadline(self):
        s=self.session
        self.host.asset_stats={"timed_out":True}
        self.host.catalog_problem.return_value="MISSING_ASSET"
        s.confirm_equipment({"G1":"B1"})
        self.finish()
        self.assertEqual(s.error,"DEVICE_INDEX_TIMEOUT")
        self.assertFalse(self.host.generated)
        self.host.asset_stats={"timed_out":False}
        self.host.catalog_problem.return_value=None
        s.confirm_equipment({"G1":"B1"})
        self.finish()
        self.assertEqual(s.choices,{"G1":"B1"})
        self.assertEqual(s.clear(),2)

    def test_c_offline_fallback_is_explicit_only(self):
        s = self.session
        self.host.catalog_problem.return_value = "MISSING_ASSET"
        s.confirm_equipment({"G2":"B1", "G1":"C"})
        self.finish()
        self.assertEqual((s.state,s.error),("FAILED","NO_SIMILAR_LOCAL_ASSET"))
        self.assertEqual(len(self.host.generated),0)
        s.confirm_equipment({"G2":"C"})
        self.finish()
        self.assertEqual(len(self.host.generated),2)
        self.host.index_local.assert_called_once()
        self.assertEqual(s.clear(),2)

    def test_cancel_and_failure_do_not_adopt_earlier_batch(self):
        s = self.session
        s.confirm_equipment({"G1":"C"})
        self.finish()
        self.host.indexing = True
        s.confirm_equipment({"G2":"B1"})
        self.timer.pulse()
        s.cancel()
        self.assertEqual(s.state, "CANCELLED")
        self.assertIsNone(self.timer.callback)
        self.host.indexing = False
        self.host.reject_fit_on = self.host.serial+2
        s.confirm_equipment({"G2":"B1"})
        self.finish()
        self.assertEqual(s.state, "FAILED")
        self.assertEqual(s.choices, {"G1":"C"})
        self.assertEqual(len(self.host.generated),2)
        self.assertEqual(s.clear(),2)
        self.host.assert_originals(self.before)

    def test_choices_are_kept_separate_by_hand_and_pose(self):
        all_families = self.bp.review_families
        one = all_families["G1"]
        stored = {one["signature"]:panel._saved_key(one,"B1R")}
        def choose(raw):
            return panel._selection(raw,"G2",all_families,stored)
        self.assertEqual(choose("复用"),{"G1":"B1R"})
        self.assertEqual(choose("全部C"),{"G1":"C","G2":"C"})
        self.assertEqual(choose("G2=b1，G1=C"),{"G1":"C","G2":"B1"})
        for value in ["","C,B1","G1=C,G1=B1","G2=B4","G3=C"]:
            with self.assertRaises(ContractError):
                choose(value)
        one["options"].insert(0, dict(one["options"][0],catalogId="other"))
        self.assertEqual(choose("复用"),{"G1":"B2R"})
        one["options"][1]["originToCenterMm"][0] += 1
        with self.assertRaises(ContractError):
            choose("复用")

    def test_untrusted_options_cannot_enlarge_or_switch_footprint(self):
        for case in ("angle","hand","size","yaw","height","duplicated","unlisted"):
            value = receipt()
            f = value["equipmentReview"][1]
            if case == "angle": f["options"][0]["quarterTurn"] = 0
            if case == "hand": f["reflected"] = False
            if case == "size": f["options"][0]["sizeMm"][1] = 1000.1
            if case == "yaw": value["equipment"][2]["yawDeg"] += 90
            if case == "height": value["dimensionsMm"]["proxy"] += 100
            if case == "duplicated": f["signature"] = "1"*64
            if case == "unlisted": value["equipmentReview"].pop()
            with self.assertRaises(ContractError, msg=case):
                load(value)
        with self.assertRaises(ContractError):
            self.bp.equipment_batch({"G2":"B2"})

    def test_positive_rotation_never_creates_negative_scale(self):
        for code in ("B1","B1R","C"):
            for row in self.bp.equipment_batch({"G2":code}):
                m = pose_for(row)
                self.assertAlmostEqual(m[0]*m[5]-m[1]*m[4],1)
                self.assertEqual(row["status"], "USER_CONFIRMED")
        self.assertEqual(profile_mm("3000，3000,2000, 2100,1600,200"), DEFAULT_MM)
        for value in ("1200,4000,500,1400,1600,200","nan,2,3,4,5,6","1000,1000,1000,500,500,-1"):
            with self.assertRaises(ContractError):
                profile_mm(value)

    def test_independent_schema_rules_reject_unsupported_values(self):
        from score_blueprint import _schema, ValidationError
        for invalid, rule in [
            ({"other":1},{"additionalProperties":False,"properties":{"allowed":{"type":"integer"}}}),
            ("bad",{"pattern":"^[0-9a-f]{64}$"}), ("",{"minLength":1}),
            ("abc",{"maxLength":2}), (0,{"exclusiveMinimum":0}), ("x",{"unsupported":1})]:
            with self.assertRaises(ValidationError):
                _schema(invalid, rule)
