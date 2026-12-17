"""CAD2VC: verify automatic, combined and review-only placement separately."""
from copy import deepcopy
import unittest
from unittest.mock import Mock, patch

import test_cad007_ui as ui
from test_007_session import sample, load, PREVIEW, VERIFIED
from vc_plugin.blueprint import DEFAULT_MM, ContractError
from vc_plugin.geometry_host import mesh_for
from vc_plugin.placement import Placement
from vc_plugin.session import Session
from w4_mock import MockHost, MockTimer


def scene():
    data = sample()
    data["dimensionsMm"] = dict(DEFAULT_MM)
    asm = data["assembly3d"]
    asm["automatic3dPlacementAllowed"] = True
    for item in data["columns"] + data["groups"] + data["walls"] + asm["volumes"]:
        item["status"] = VERIFIED
    wall = data["walls"][0]
    base = list(data["groups"][1]["evidence"])
    data["groups"][1]["evidence"].append("anchored_partition_run")
    wall.update(thicknessMm=110, endMm=[20055, 150])
    asm["volumes"][-1]["polygonMm"] = [[20000,95],[20055,95],[20055,205],[20000,205]]

    def extra(key, x, tags):
        data["groups"].append(dict(id=key, label="review", kind="wall_partition",
                                   memberCount=1, status=PREVIEW, evidence=tags))
        data["walls"].append(dict(wall, groupId=key, id=key, sourceIds=[key+"x",key+"y"],
                                  startMm=[x,150], endMm=[x+800,150], status=PREVIEW))
        asm["volumes"].append(dict(id="B"+key, ownerId=key, status=PREVIEW, role="wall_body",
                                   polygonMm=[[x,95],[x+800,95],[x+800,205],[x,205]], zMinMm=0, zMaxMm=3000))
        data["structuralPlanClear"][key] = True
        data["previewPlanClear"][key] = False
    extra("D", 24000, ["open_station_divider", "paired_bay_enclosure",
                       "measured_process_exclusions", "height_unconfirmed"])
    extra("O", 28000, base + ["offset_outline", "projected_portal_clear"])
    extra("U", 32000, base + ["isolated_return"])
    return data


class ReviewActions(unittest.TestCase):
    def setUp(self):
        self.host = MockHost(mesh_for)
        self.before = self.host.snapshot_originals()
        self.clock = MockTimer()
        self.session = Session(Placement(self.host), self.clock)

    def finish(self):
        for _ in range(100):
            if not self.clock.callback:
                self.host.assert_originals(self.before)
                return
            self.clock.pulse()
        self.fail("transaction did not finish")

    def test_preview_includes_legitimate_short_hosts_without_manual_groups(self):
        bp = load(scene())
        self.assertEqual(bp.preview_batch(), bp.batch())
        self.assertEqual(bp.preview_counts()[0], dict(columns=4, walls=1, fences=0))
        self.assertEqual(bp.divider_groups(), ("D",))
        self.assertEqual(bp.outline_groups(), ("O", "U"))
        self.assertTrue(all(v["status"] == VERIFIED for v in bp.batch()))

    def test_only_certified_combinations_in_preview(self):
        data = scene()
        for tags, result in (([],0), (["anchored_partition_run"],1),
                             (["anchored_partition_run","measured_junction_cap"],1),
                             (["anchored_partition_run","guess"],0),
                             (["opposed_sliding_portals"],0), (["concentric_bend"],0)):
            with self.subTest(tags=tags):
                item = deepcopy(data)
                item["groups"][1]["evidence"][3:] = tags
                self.assertEqual(load(item).preview_counts()[0]["walls"], result)
        data["groups"][1]["evidence"][3:] = ["opposed_sliding_portals"]
        data["walls"][0]["sourceIds"] = list("abcdef")
        self.assertEqual(load(data).preview_counts()[0]["walls"], 1)
        data["previewPlanClear"]["W"] = False
        self.assertEqual(load(data).preview_counts()[0]["walls"], 0)
        self.assertEqual(len(load(data).batch()), 5)

    def test_missing_conflicting_or_extra_evidence_stays_out(self):
        for case in ("label", "extra", "wrong_kind", "red", "held", "conflict"):
            data = scene()
            divider, outer = data["groups"][2:4]
            with self.subTest(case=case):
                if case == "red":
                    data["issues"].append(dict(id="I", groupId="D", severity="RED", positionMm=[0,0],
                                               code="AMBIGUOUS_GEOMETRY", summary="check"))
                elif case == "held":
                    data["structuralPlanClear"]["D"] = False
                elif case == "extra":
                    divider["evidence"].append("unsupported")
                elif case == "label":
                    divider["evidence"] = ["open_station_divider"]
                elif case == "conflict":
                    data["assembly3d"].update(threeDimensionalClashes=1,clashes=[dict(a="BD",b="BO")])
                else:
                    divider["kind"] = "fence_ring"
                outer["evidence"].remove("projected_portal_clear")
                self.assertEqual(load(data).divider_groups(), ())
                self.assertEqual(load(data).outline_groups(), ("U",))

    def test_combo_undo_readd_and_separate_outlines(self):
        s = self.session
        bp = load(scene())
        job = Mock()
        job.poll.return_value = bp
        with patch("vc_plugin.session.EngineJob", return_value=job) as start:
            s.start("test.dxf", "workspace", "package", auto=True, with_dividers=True)
            self.assertIs(start.call_args.kwargs["review"], True)
        self.finish()
        self.assertEqual(s.state,"COMPLETE")
        self.assertEqual(s.placement.managed_summary()[1], {"C","W","D"})
        self.assertEqual(s.undo_group("D"),1)
        self.assertEqual(s.confirm_dividers(),1)
        self.finish()
        with self.assertRaisesRegex(ContractError,"NO_PENDING_DIVIDERS"):
            s.confirm_dividers()
        self.assertEqual(s.confirm_outlines(),2)
        self.finish()
        self.assertEqual(s.clear(),8)
        self.assertFalse(self.host.generated)
        self.host.assert_originals(self.before)
        self.assertEqual(s.place_verified(),5)
        self.finish()
        self.assertEqual(s.clear(),5)  # prior consent is never remembered

    def test_combo_rolls_back_on_last_part_and_cancel(self):
        s = self.session
        s.load_blueprint(load(scene()))
        self.host.fail_show_on = self.host.serial + 6
        self.assertEqual(s.place_verified(with_dividers=True),6)
        self.finish()
        self.assertEqual(s.state,"FAILED")
        self.assertFalse(self.host.generated)
        self.host.fail_show_on = None
        self.assertEqual(s.place_verified(with_dividers=True),6)
        self.clock.pulse()
        s.cancel()
        self.finish()
        self.assertFalse(self.host.generated)

    def test_no_implicit_bulk_or_preview_approval(self):
        with self.assertRaisesRegex(ContractError,"CONFLICTING_PLACEMENT_MODE"):
            self.session.start("test.dxf","home","bundle",preview=True,with_dividers=True)
        with ui.CommandPanel().panel() as (panel, props, *_):
            with patch.object(panel.session, "start") as start:
                props["一键布置＋确认全部开口隔栏"].OnChanged.fn()
                self.assertTrue(start.call_args.kwargs["with_dividers"])
                self.assertTrue(start.call_args.kwargs["auto"])
                props["一键安全布置"].OnChanged.fn()
                self.assertNotIn("with_dividers", start.call_args.kwargs)
            panel._update_review(load(scene()))
            self.assertEqual(panel._boundary_counts({"wall_body":3,"fence_panel":4}, {"D"}), (2,4,1))
            self.assertEqual(panel._boundary_counts({"wall_body":3,"fence_panel":4}, {"O"}), (3,4,0))
            panel._fields["group"].Value = "D"
            panel._focus()
            self.assertIn("过料口", panel.value("review"))
