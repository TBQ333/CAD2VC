"""An opening at a structural column needs explicit full-height contact."""
import unittest

from test_007_session import sample, load
from vc_plugin.blueprint import ContractError, DEFAULT_MM


def example():
    data = sample()
    asm = data["assembly3d"]
    data["dimensionsMm"] = dict(DEFAULT_MM)
    asm["automatic3dPlacementAllowed"] = True
    for item in data["groups"] + data["columns"] + data["walls"] + asm["volumes"]:
        item["status"] = "VERIFIED"
    data["columns"][3]["centerMm"][0] += 3500
    for point in asm["volumes"][3]["polygonMm"]:
        point[0] += 3500
    data["openings"].append(dict(id="O", hostId="W", peerHostId="C3", kind="swing_door",
        clearWidthMm=1200, grossWidthMm=1200, clearHeightMm=2100, sillHeightMm=0,
        columnJambDepthMm=300, status="VERIFIED", centerMm=[19400, 150], axisMm=[-1, 0],
        sourceIds=["skin", "jamb1", "jamb2", "swing"], functionalSafety="NOT_ASSESSED"))
    asm["apertures"] = [dict(ownerId="O", hostId="W", peerHostId="C3", kind="swing_door",
        polygonMm=[[18800, 0], [20000, 0], [20000, 300], [18800, 300]], zMinMm=0, zMaxMm=2100)]
    asm["volumes"].append(dict(id="L", ownerId="O", role="lintel", status="VERIFIED",
        polygonMm=[[18800, 0], [20000, 0], [20000, 300], [18800, 300]], zMinMm=2100, zMaxMm=3000))
    return data


class ColumnOpening(unittest.TestCase):
    def test_both_owners_required_for_placement_and_undo(self):
        bp = load(example())
        active = bp.batch()
        self.assertEqual([r["peerGroupId"] for r in active if r["role"] == "lintel"], ["C"])
        for group in ("C", "W"):
            with self.assertRaisesRegex(ContractError, "UNDO_DEPENDENCY"):
                bp.authorize_undo_group(group, [r["ownerId"] for r in active])

    def test_malformed_contacts_and_headers_fail_closed(self):
        def offset(row):
            row["polygonMm"] = [[x-1, y] for x, y in row["polygonMm"]]
        for name in ("no_proof", "reverse", "depth", "remote", "short", "low", "wall", "column",
                     "clearance", "lintel", "missing", "duplicate", "wrong_peer", "crossed", "other"):
            with self.subTest(name=name), self.assertRaises(ContractError):
                data = example()
                a, o = data["assembly3d"], data["openings"][0]
                v, door = a["volumes"], a["apertures"][0]
                if name == "no_proof": del o["columnJambDepthMm"]
                if name == "reverse": o["axisMm"] = [1, 0]
                if name == "depth": o["columnJambDepthMm"] = 350
                if name == "remote": o["peerHostId"] = "C0"
                if name == "short": o["clearWidthMm"] = 800
                if name == "low": v[3]["zMaxMm"] = 2000
                if name == "wall": offset(v[4])
                if name == "column": offset(v[3])
                if name == "clearance": offset(door)
                if name == "lintel": offset(v[-1])
                if name == "missing": v.pop()
                if name == "duplicate": a["apertures"].append(door)
                if name == "wrong_peer": door["peerHostId"] = "C1"
                if name == "crossed": door["polygonMm"][1:3] = door["polygonMm"][1:3][::-1]
                if name == "other": o["kind"] = "window"
                load(data)


if __name__ == "__main__":
    unittest.main()
