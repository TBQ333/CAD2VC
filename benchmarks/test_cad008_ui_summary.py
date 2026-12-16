"""008: user summaries come from committed scene receipts, not solver candidates."""
from importlib import import_module
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch, Mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from vc_plugin.blueprint import ContractError
from vc_plugin.geometry_host import mesh_for
from vc_plugin.placement import Placement
from w4_mock import MockHost, World
from test_007_session import load, sample

with patch.dict(sys.modules, {"vcCore": SimpleNamespace()}):
    Panel = import_module("vc_plugin.cmd_CAD2VC").Panel


def component(key, group, role, x):
    row = dict(id=key, ownerId=key, groupId=group, status="VERIFIED", role=role,
               polygonMm=[[x,0],[x+100,0],[x+100,100],[x,100]], zMinMm=0, zMaxMm=1000)
    return row


def receipt():
    def issue(group, text, point=(0,0), severity="RED"):
        return dict(groupId=group, code="AMBIGUOUS_GEOMETRY", summary=text, positionMm=list(point), severity=severity)
    return SimpleNamespace(groups={
        "verified": dict(status="VERIFIED", memberCount=160),
        "preview": dict(status="ASSUMED_PREVIEW", memberCount=181),
        "held": dict(status="RED_UNRESOLVED", memberCount=0),
    }, preview_batch=lambda: [dict(groupId="preview", ownerId=f"col{i}", status="USER_CONFIRMED",
                                   role="column") for i in range(31)], issues={
        "I1": issue("held", "same"), "I2": issue("held", "same"),
        "I3": issue("held", "different"), "I4": issue("held", "same", (1,1)),
        "I5": issue(None, "true global"), "I6": issue("held", "benign", severity="INFO"),
    })


class PanelSummary(unittest.TestCase):
    def setUp(self):
        self.host = MockHost(mesh_for)
        self.placement = Placement(self.host)
        self.panel = object.__new__(Panel)
        self.panel._view_token = object()
        self.panel._overview_bp = self.panel._preview_bp = self.panel._log = None
        self.panel._overview_facts = {}, 0, None
        self.panel._overview_key = self.panel._overview_text = None
        self.panel._err = ContractError
        self.panel._fields = {k: SimpleNamespace(Value=None) for k in ("status","overview","preview")}
        self.session = self.panel.session = SimpleNamespace(
            state="READY", error=None, blueprint=receipt(), placement=self.placement, skipped_assets={},
            preview_summary=lambda: "结构高度仍须确认")
        self.panel._safe_code = Panel._safe_code

    def overview(self):
        self.panel.refresh()
        return self.panel._fields["overview"].Value

    def test_read_only_preview_181_does_not_claim_181_placed(self):
        text = self.overview()
        self.assertTrue(text.startswith("已布置：墙 0 / 柱 0 / 围栏 0 / 门洞 0 / 设备 0"))
        self.assertIn("可确认预览：1 组（31 件）；待关注红灯：4 项", text)
        self.assertIn("可导航问题 I5", text)
        for internal in ("ASSUMED_PREVIEW","AMBIGUOUS_GEOMETRY","RED_UNRESOLVED","181","160"):
            self.assertNotIn(internal, text)

    def test_only_committed_role_counts_and_current_world(self):
        rows = (component("w","verified","wall_body",0), component("c","preview","column",300),
                component("p","fence","fence_post",600), component("fp","fence","fence_panel",900),
                dict(component("w2","verified","wall_body",1200), ownerId="w"),
                component("o","verified","lintel",1500),
                dict(component("o-sill","verified","sill",1800), ownerId="o"),
                dict(component("fp-2","fence","fence_panel",2100), ownerId="fp"))
        self.placement.begin(rows)
        self.placement.step(max_items=1)
        self.assertIn("墙 0", self.overview())  # created hidden root is not a commitment
        for _ in range(40):
            if self.placement.step(max_items=1):
                break
        else:
            self.fail("placement unexpectedly stuck")
        self.session.state = "COMPLETE"
        self.host.members = Mock(side_effect=AssertionError("summary must not scan all scene members"))
        self.host.contains = Mock(side_effect=AssertionError("summary must not scan one-by-one"))
        self.session.skipped_assets = {"E":"MISSING_ASSET"}
        text = self.overview()
        self.assertIn("墙 1 / 柱 1 / 围栏 1 / 门洞 1 / 设备 0", text)
        self.assertIn("共 8 个托管实体", text)
        self.assertIn("本会话托管 8 件", self.panel._fields["status"].Value)
        self.assertEqual(sum(self.placement.managed_counts().values()), 8)
        self.assertIn("可确认预览：0 组（0 件）", text)
        self.assertIn("1 个设备组未布置", text)
        self.host.current = World()
        self.assertIn("墙 0 / 柱 0 / 围栏 0 / 门洞 0 / 设备 0", self.overview())

    def test_hard_failure_remains_visible_even_when_receipt_unavailable(self):
        self.session.state, self.session.error = "FAILED","PLACEMENT_ROLLBACK_REQUIRED"
        self.placement.managed_summary = Mock(return_value=({"wall_body":1}, frozenset({"verified"}), 2))
        text = self.overview()
        self.assertIn("暂无法读取", text)
        self.assertIn("待关注红灯：4 项", text)
        self.assertIn("PLACEMENT_ROLLBACK_REQUIRED", self.panel._fields["status"].Value)
        self.placement.managed_summary.assert_not_called()


class FenceReceipt(unittest.TestCase):
    def test_combination_token_requires_both_signed_clearances(self):
        raw = sample()
        a = raw["assembly3d"]
        raw["groups"].append(dict(id="F", kind="fence_ring", status="ASSUMED_PREVIEW", label="test",
            memberCount=1, evidence=["outside_dense_leaf_or_cluster", "supported_boundary",
                                     "safety_perimeter", "dashed_perimeter", "corridor_perimeter"]))
        raw["fences"].append(dict(id="F", groupId="F", status="ASSUMED_PREVIEW", sourceIds=["measured"],
            startMm=[30000,0], endMm=[31000,0], heightMm=2000, assumptionNote="height assumed"))
        raw["previewPlanClear"]["F"] = raw["structuralPlanClear"]["F"] = True
        a["fenceSegments"].append(dict(id="SF", ownerId="F", startMm=[30000,0], endMm=[31000,0],
                                       keepStartPost=True, keepEndPost=True))
        a["volumes"].append(dict(id="rail", ownerId="F", status="ASSUMED_PREVIEW", role="fence_panel",
            zMinMm=100, zMaxMm=1900, polygonMm=[[30040,-20],[30960,-20],[30960,20],[30040,20]]))
        for x in (30000,31000):
            a["volumes"].append(dict(id=f"P{x}", ownerId="F", status="ASSUMED_PREVIEW", role="fence_post",
                anchorMm=[x,0], circleMm=dict(centerMm=[x,0], radiusMm=40), zMinMm=0, zMaxMm=2000))
        self.assertEqual(load(raw).preview_counts()[0]["fences"], 1)
        raw["groups"][-1]["evidence"].remove("safety_perimeter")
        self.assertEqual(load(raw).preview_counts()[0]["fences"], 0)
        raw["groups"][-1]["evidence"].append("safety_perimeter")
        raw["previewPlanClear"]["F"] = False
        self.assertEqual(load(raw).preview_counts()[0]["fences"], 0)
        raw["previewPlanClear"]["F"], raw["structuralPlanClear"]["F"] = True, False
        with self.assertRaisesRegex(ContractError, "PREVIEW_CLEARANCE_CONTRADICTION"):
            load(raw)


class CertifiedOwners(unittest.TestCase):
    @staticmethod
    def bridge():
        raw = sample()
        raw["columns"][:] = raw["columns"][:1]
        group, wall = raw["groups"]
        group["status"], group["memberCount"] = "VERIFIED", 1
        group["evidence"].append("per_owner_physical_clearance")
        wall["evidence"].append("exterior_rail_continuity")
        raw["columns"][0]["status"] = "VERIFIED"
        asm = raw["assembly3d"]
        asm["automatic3dPlacementAllowed"] = True
        asm["volumes"] = [part for part in asm["volumes"] if part["ownerId"] in ("C0","W")]
        asm["volumes"][0]["status"] = "VERIFIED"
        for field in ("previewPlanClear", "structuralPlanClear"):
            raw[field] = dict(C0=True,W=True)
        return raw

    def test_engine_bridge_trial_charges_exact_member_once(self):
        raw = self.bridge()
        bp = load(raw)
        self.assertEqual([row["ownerId"] for row in bp.preview_batch()], ["C0","W"])
        self.assertEqual([row["ownerId"] for row in bp.batch()], ["C0"])
        self.assertEqual(bp.preview_counts()[0], dict(walls=1,columns=1,fences=0))

    def test_no_untrusted_or_uncapped_split_evidence(self):
        for scenario in ("mislabeled_column", "wrong_width", "untrusted_rail", "known_collision",
                         "unconfirmed_column", "bad_shape"):
            raw = self.bridge()
            col, wall = raw["groups"]
            if scenario == "mislabeled_column":
                col["evidence"][-1] = "per_owner_physical_clearance_guess"
            elif scenario == "wrong_width":
                raw["walls"][0]["thicknessMm"] = 501
            elif scenario == "untrusted_rail":
                raw["walls"][0]["sourceIds"] = ["one edge"]
            elif scenario == "known_collision":
                raw["assembly3d"].update(clashes=[dict(a="BC0", b="BW")], threeDimensionalClashes=1)
            elif scenario == "unconfirmed_column":
                col["status"] = raw["columns"][0]["status"] = raw["assembly3d"]["volumes"][0]["status"] = "ASSUMED_PREVIEW"
                raw["assembly3d"]["automatic3dPlacementAllowed"] = False
            else:
                raw["columns"][0]["shape"] = "oval"
            counts, _ = load(raw).preview_counts()
            with self.subTest(scenario=scenario):
                if scenario in ("wrong_width","untrusted_rail","known_collision"):
                    self.assertEqual(counts["walls"], 0)
                else:
                    self.assertEqual(counts["columns"], 0)
                if scenario == "known_collision":
                    self.assertEqual(counts["columns"], 0)

    def test_requires_both_tables_and_uncapped_source(self):
        raw = self.bridge()
        raw.pop("structuralPlanClear")
        with self.assertRaisesRegex(ContractError, "PREVIEW_CLEARANCE_CONTRACT"):
            load(raw)
        raw = self.bridge()
        raw["source"].update(coverage="PARTIAL", lossCounts={"ARRANGEMENT_CAP":1})
        a = raw["assembly3d"]
        a.update(status="PARTIAL", inputCoverage="PARTIAL", automatic3dPlacementAllowed=False,
                 threeDimensionalClashes=None,committedClashes=None)
        raw["groups"][0]["status"] = raw["columns"][0]["status"] = a["volumes"][0]["status"] = "ASSUMED_PREVIEW"
        with self.assertRaisesRegex(ContractError, "INCOMPLETE_SOURCE"):
            load(raw).preview_batch()


if __name__ == "__main__":
    unittest.main()
