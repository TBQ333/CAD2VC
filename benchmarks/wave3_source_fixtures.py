"""Independent raw DXF adversaries for Wave 3 source and confidence boundaries."""
from __future__ import annotations

from fixtures import Case, rect
from volume3 import box_polygon


def _source_case(alias, loss, *, expect_geometry=True):
    c=Case(alias,(2900,2000))
    c.dxf.line((300,1800),(8200,1800))
    c.dxf.line((300,2020),(8200,2020))
    c.truth["sourceHold"]={"atLeastLoss":loss,"localMeasuredWallRemains":expect_geometry}
    return c


def unitless():
    c=_source_case("w3-source-no-units","UNKNOWN_UNITS",expect_geometry=False)
    c.dxf.units=0
    return c


def unresolved_far_xref():
    c=_source_case("w3-source-xref-loss","UNRESOLVED_XREF")
    c.dxf.external_block("UNSOURCED_PLANT_EXTENSION","cad2vc_missing_fixture_reference.dwg")
    c.dxf.insert("UNSOURCED_PLANT_EXTENSION",(65000,48000),31)
    return c


def acquisition_notification():
    c=_source_case("w3-source-reader-loss","READER_NOTIFICATION")
    c.truth["sourceInfo"]=c.truth.pop("sourceHold")["atLeastLoss"]
    c.dxf.omit_root_dictionary=True
    return c


def rejected_elevated_source():
    c=_source_case("w3-source-elevated-loss","UNSUPPORTED_ENTITY_OR_PLANE")
    c.truth["sourceInfo"]=c.truth.pop("sourceHold")["atLeastLoss"]
    c.dxf.line3d((65000,48000,312),(71800,51500,899))
    return c


def _expected_wall(c,id_,start,end,width,preview):
    c.truth["mixedConfidence"]={"id":id_,"plannedStartMm":start,"plannedEndMm":end,
        "widthMm":width,"zRangeMm":[0,3000],"previewSource":preview}
    return c


def draft_room_corner():
    c=_expected_wall(Case("w3-confidence-draft-wall",(0,0)),
                    "measured-wall",(-5800,0),(0,0),220,"single_wall")
    d=c.dxf
    d.solid(box_polygon((-2900,0),5800,220))
    # A quadrilateral room with a non-right sequence of sides ends its anonymous
    # vertical edge at the measured wall's endpoint. No right-angle pre-trim can
    # silently remove that input contact before the 3D confidence gate.
    loop=[(0,0),(0,4370),(3650,4790),(3570,3150)]
    for a,b in zip(loop,loop[1:]+loop[:1],strict=True):
        d.line(a,b)
    d.text((1800,2440),"办公室")
    return c


def draft_embedded_column():
    c=_expected_wall(Case("w3-confidence-draft-column",(5680,900)),
        "measured-wall",(200,900),(11500,900),220,"embedded_column")
    d=c.dxf
    d.line((200,790),(11500,790))
    d.line((200,1010),(11500,1010))
    d.poly(rect(5420,620,520,560))
    # Physically outside the host wall but within/touching the hypothesized section:
    # strong wall evidence remains, while the column has unresolved local geometry.
    d.solid(rect(5730,1110,155,140))
    c.truth["mixedConfidence"]["previewCenterMm"]=[5680,900]
    return c


SOURCE_PROBES=(unitless,unresolved_far_xref,acquisition_notification,rejected_elevated_source,
               draft_room_corner,draft_embedded_column)


def synthesize_source_probes(directory):
    directory.mkdir(parents=True,exist_ok=True)
    return [factory().save(directory) for factory in SOURCE_PROBES]
