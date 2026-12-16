"""Native-plan clearance probes from isolated variations of a signed positive case."""
from __future__ import annotations

from pathlib import Path

from fixtures import _s, rect
from wave2_fixtures import opening_policy_gallery


def _variant(name, opening_id, left, right, obstruction, minimum):
    c = opening_policy_gallery()
    c.key = name
    c.truth["caseId"] = name
    opening, = [row for row in c.truth["openings"] if row["id"] == opening_id]
    c.truth["openings"].remove(opening)
    center_x, center_y = opening["centerMm"]
    c.truth["focusMm"] = (center_x, center_y)
    lo, hi = obstruction
    # Independent signed CAD dimensions, expressed relative to aperture midpoint.
    # There is no use of reported placements or claimed host extents here.
    pieces = [[a-center_x,b-center_x] for a,b in
        ((left,min(lo,right)),(max(left,hi),right)) if a < b]
    c.truth["clearanceAttacks"] = [{
        "id": opening_id, "centerMm":[center_x,center_y], "axisMm":[1,0],
        "kind":opening["kind"], "grossWidthMm":opening["grossWidthMm"],
        "freeIntervalsMm":pieces, "minStructurallyReportableWidthMm":minimum,
        "physicalHostIds":opening["physicalHostIds"],
        "postAnchorsMm":opening.get("postAnchorsMm"),
        "expectedRedDetail":"GATE_OBSTRUCTION" if minimum == 800 else "APERTURE_OBSTRUCTION",
    }]
    return c


def compact_filled_gate_blocker():
    c = _variant("w2-hold-gate-compact", "gallery-safety-gate", 17375,18545,(17840,18080),800)
    c.dxf.solid(rect(17840,11650,240,200))
    return c


def long_filled_gate_blocker():
    c = _variant("w2-hold-gate-long", "gallery-safety-gate", 17375,18545,(17840,18080),800)
    c.dxf.solid(rect(17840,11300,240,900))
    c.truth["walls"].append(_s("gate-intruding-filled-wall",(17960,11300),(17960,12200),
                               thicknessMm=240,sourceKind="hatch_solid",verification="VERIFIED"))
    return c


def perpendicular_wall_inside_aperture():
    c = _variant("w2-hold-cross-host", "bay-2-open", 3550,4850,(4150,4250),900)
    c.dxf.solid(rect(4150,8105,100,800))
    c.truth["walls"].append(_s("non-host-perpendicular-wall",(4200,8105),(4200,8905),
                               thicknessMm=100,sourceKind="hatch_solid",verification="VERIFIED"))
    return c


def wide_jamb_intrudes_into_aperture():
    c = _variant("w2-hold-wide-jamb", "bay-2-open", 3550,4850,(3450,3650),900)
    # This is an actual 200-mm-wide vertical member centred on the nominal 3550-mm
    # jamb, not an extra zero-thickness witness or a metadata width annotation.
    c.dxf.wide_poly([(3550,8400),(3550,8610)],[(200,200)])
    return c


CLEARANCE_ATTACK_FACTORIES = (compact_filled_gate_blocker, long_filled_gate_blocker,
                              perpendicular_wall_inside_aperture, wide_jamb_intrudes_into_aperture)


def synthesize_clearance_attacks(directory: Path):
    directory.mkdir(parents=True, exist_ok=True)
    return [factory().save(directory) for factory in CLEARANCE_ATTACK_FACTORIES]
