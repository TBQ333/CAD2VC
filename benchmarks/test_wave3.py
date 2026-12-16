"""Independent geometry and fixture regressions for the Wave 3 parameter gate."""
from __future__ import annotations

from pathlib import Path
import sqlite3
import tempfile
import unittest

from run_phase0 import BENCH_DIR, cli_command, sha256
from score_blueprint import ValidationError, read_json
from test_phase0 import SCHEMA, blueprint, equipment, line, truth
from volume3 import box_polygon, clash, own_intersections, solid
from wave2_score import labelled_for_wave2
from wave3_fixtures import synthesize_actual_clash_probe, synthesize_wave3, write_synthetic_catalog
from wave3_score import _aperture_proofs, score_wave3
from wave3_source_fixtures import draft_room_corner, synthesize_source_probes
from wave3_source_score import source_assembly_coherent, verify_mixed_case


def part(key,owner,center=(0,0),width=400,depth=300,z0=0,z1=3000,yaw=0,role="wall_body",**supplied):
    shape=supplied or {"polygonMm":box_polygon(center,width,depth,yaw)}
    return {"id":key,"ownerId":owner,"role":role,"status":"VERIFIED","zMinMm":z0,"zMaxMm":z1,**shape}


def assembly(volumes, **changes):
    return dict({"version":"assembly3d.v1","scope":"BLUEPRINT_PARAMETER_ENVELOPES","status":"ASSESSED",
                "toleranceMm":.02,"volumes":volumes,"fenceSegments":[],
                "apertures":[],"clashes":[],"apertureIntrusions":[],
                "threeDimensionalClashes":0,"committedClashes":0,
                "automatic3dPlacementAllowed":True,"inputCoverage":"COMPLETE"},**changes)


class AssemblyTests(unittest.TestCase):
    def test_partial_source_never_authorizes_a_numeric_global_clash_result(self):
        b=blueprint()
        b["source"].update(coverage="PARTIAL",lossCounts={"UNRESOLVED_XREF":1})
        b["assembly3d"]=assembly([],inputCoverage="PARTIAL",status="PARTIAL",diagnostics=["INCOMPLETE_SOURCE"],
            threeDimensionalClashes=None,committedClashes=None,automatic3dPlacementAllowed=False)
        self.assertIsNone(source_assembly_coherent(b)["threeDimensionalClashes"])
        for patch in ({"status":"ASSESSED"},{"threeDimensionalClashes":0},{"committedClashes":0},
                      {"automatic3dPlacementAllowed":True},{"inputCoverage":"COMPLETE"},{"diagnostics":[]}):
            good=b["assembly3d"]
            b["assembly3d"]=dict(good,**patch)
            with self.assertRaises(ValidationError,msg=patch):
                source_assembly_coherent(b)
            b["assembly3d"]=good
        del b["assembly3d"]["threeDimensionalClashes"]
        with self.assertRaises(ValidationError):
            source_assembly_coherent(b)

    def test_mixed_preview_cannot_cause_an_equal_volume_prism_shift(self):
        fixture=draft_room_corner().truth
        measured=line("measured",[-5800,0],[0,0],status="ASSUMED_PREVIEW")
        measured["thicknessMm"]=220
        arm=line("arm",[0,0],[0,4370],status="ASSUMED_PREVIEW")
        arm["sourceKind"]="single_line_room"
        b=blueprint(walls=[measured,arm])
        footprint=part("survey","measured",(-2900,0),5800,220)
        footprint["status"]="ASSUMED_PREVIEW"
        wire=assembly([footprint],automatic3dPlacementAllowed=False,diagnostics=["CONFIDENCE_INTERFACE_UNRESOLVED"])
        self.assertEqual(verify_mixed_case(b,fixture,wire)["badge"],"PASS")
        footprint["polygonMm"]=box_polygon((-2800,0),5800,220)
        changed=verify_mixed_case(b,fixture,wire)
        self.assertEqual(changed["badge"],"BLOCK")
        self.assertEqual(changed["measuredPrism"]["expectedVolumeMm3"],
                         changed["measuredPrism"]["declaredBodyUnionWithoutSelfClashesMm3"])

    def test_true_rotated_depth_z_overlap_and_tangent(self):
        wall=solid(part("one","w",(0,0),500,400,0,1000,32))
        disjoint_z=solid(part("two","v",(10,5),500,400,1000,1710,-43))
        overlapping=solid(part("three","v",(10,5),500,400,875,1710,-43))
        self.assertFalse(clash(wall,disjoint_z))
        self.assertTrue(clash(wall,overlapping))
        self.assertEqual(own_intersections([wall,disjoint_z,overlapping]),
                         {("one","three"),("three","two")})
        a=solid(part("a","a",(0,0),200,60,0,500))
        b=solid(part("b","b",(0,60),200,60,0,500))
        self.assertFalse(clash(a,b),"an exactly shared face is not penetration")

    def test_true_circle_and_concave_h_not_filled_hull(self):
        circle=solid(part("round","c",z0=0,z1=2000,role="column",circleMm={"centerMm":[0,0],"radiusMm":100}))
        outside=solid(part("outside","w",(104,104),6,6,0,2000))
        inside=solid(part("inside","w",(70,70),30,30,0,2000))
        self.assertFalse(clash(circle,outside))
        self.assertTrue(clash(circle,inside))
        h=[[-120,-150],[-80,-150],[-80,-20],[80,-20],[80,-150],[120,-150],
           [120,150],[80,150],[80,20],[-80,20],[-80,150],[-120,150]]
        column=solid(part("shape","c",z0=0,z1=900,role="column",polygonMm=h))
        free=solid(part("free","x",(10,77),40,30,0,900))
        web=solid(part("web","y",(10,2),40,30,0,900))
        self.assertFalse(clash(column,free),"empty H bay cannot be approximated by its AABB")
        self.assertTrue(clash(column,web))

    def test_empty_or_forged_zero_collision_receipt_fails(self):
        authored={**line("r1",[0,0],[1000,0]),"verification":"VERIFIED"}
        perpendicular={**line("r2",[500,-450],[500,450]),"verification":"VERIFIED"}
        result=blueprint(walls=[line("w",[0,0],[1000,0]),line("v",[500,-450],[500,450])])
        target=truth(walls=[authored,perpendicular],permittedContacts=[["r1","r2"]])
        with self.assertRaisesRegex(ValidationError,"source/assembly evidence is absent"):
            score_wave3(result,target,SCHEMA,alias="unit",artifact_root=None)
        result["assembly3d"]=assembly([])
        proof=score_wave3(result,target,SCHEMA,alias="unit",artifact_root=None)
        self.assertEqual(proof["wave3Gate"]["badge"],"BLOCK")
        errors=[e["problem"] for e in proof["wave3Gate"]["proofDefects"]]
        self.assertEqual(errors.count("assembly geometry missing for a buildable placement"),2)
        self.assertIn("declared automatic installation conflicts with measured committed intersections",errors)
        shapes=[part("wall-a","w",(500,0),1000,200,z1=2400),
                part("wall-b","v",(500,0),900,200,z1=2400,yaw=90)]
        result["assembly3d"]=assembly(shapes)
        proof=score_wave3(result,target,SCHEMA,alias="unit",artifact_root=None)
        self.assertEqual(proof["wave3Gate"]["threeDimensionalClashes"],1)
        self.assertEqual(proof["wave3Gate"]["badge"],"BLOCK")
        self.assertIn(["wall-a","wall-b"],result_of_pairs(proof))

    def test_door_void_refuses_intrusion_even_if_clashing_volume_is_not_wall(self):
        valid=[line("w1",[-1700,0],[-600,0]),line("w2",[600,0],[1700,0])]
        opening={"id":"hole","hostId":"w1","peerHostId":"w2","kind":"sliding_door","centerMm":[0,0],
                  "clearWidthMm":1200,"grossWidthMm":1200,"clearHeightMm":2100,"sillHeightMm":0,
                  "axisMm":[1,0],"status":"VERIFIED","sourceIds":["M/test:0"]}
        api=blueprint(walls=valid,openings=[opening])
        lintel=solid(part("lintel","hole",(0,0),1200,200,2100,2400,role="lintel"))
        dangling=solid(part("hardware","machine",(10,4),160,110,770,910,yaw=31,role="equipment"))
        aperture={"ownerId":"hole","hostId":"w1","peerHostId":"w2","kind":"sliding_door",
                  "polygonMm":box_polygon([0,0],1200,200),"zMinMm":0,"zMaxMm":2100}
        defects,intrusions=_aperture_proofs(api,{"hole":[lintel]},[lintel],truth(),{},[aperture])
        self.assertEqual((defects,intrusions),([],set()))
        defects,intrusions=_aperture_proofs(api,{"hole":[lintel]},[lintel,dangling],truth(),{},[aperture])
        self.assertEqual(intrusions,{("hole","hardware")})
        self.assertTrue(defects)


def result_of_pairs(report):
    return [list(p) for p in report["wave3Gate"]["independentClashPairs"]]


class CadFixtures(unittest.TestCase):
    def test_source_probes_are_independent_raw_cad_inputs(self):
        output=BENCH_DIR/"out"
        output.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=output) as a,tempfile.TemporaryDirectory(dir=output) as b:
            files=synthesize_source_probes(Path(a))
            other=synthesize_source_probes(Path(b))
            self.assertEqual(len(files),6)
            for (d,l),(d2,l2) in zip(files,other,strict=True):
                self.assertEqual((sha256(d),sha256(l)),(sha256(d2),sha256(l2)))
            src={d.stem:d.read_text(encoding="ascii") for d,_ in files}
            self.assertIn("$INSUNITS\n70\n0\n",src["w3-source-no-units"])
            self.assertIn("cad2vc_missing_fixture_reference.dwg",src["w3-source-xref-loss"])
            self.assertNotIn("AcDbDictionary",src["w3-source-reader-loss"])
            self.assertIn("30\n312\n",src["w3-source-elevated-loss"])
    def test_raw_collision_probe_has_exactly_one_geometric_pair_before_execution(self):
        output=BENCH_DIR/"out"
        output.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=output) as scratch:
            _,labels=synthesize_actual_clash_probe(Path(scratch))
            t=read_json(labels)
            extent=[solid(part(e["id"],e["id"],e["centerMm"],e["sizeMm"][0],e["sizeMm"][1],
                                z1=e["sizeMm"][2],yaw=e["yawDeg"],role="equipment")) for e in t["equipment"]]
            self.assertEqual(own_intersections(extent),{tuple(sorted(t["intentionalEnvelopeClash"]["ownerTruthIds"]))})

    def test_synthetic_catalog_uses_official_subset_and_is_local_deterministic(self):
        output=BENCH_DIR/"out"
        output.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=output) as where:
            root=Path(where)
            f=write_synthetic_catalog(root/"tiny.sqlite")
            same=write_synthetic_catalog(root/"independent.sqlite")
            self.assertEqual(sha256(f),sha256(same))
            db=sqlite3.connect(f.as_uri()+"?mode=ro",uri=True)
            try:
                self.assertEqual(db.execute("select count(*) from l1_index").fetchone()[0],5)
                self.assertEqual(db.execute("select count(*) from l2_vectors").fetchone()[0],5)
                self.assertEqual(db.execute("select count(*) from l1_index where vcid like 'TWIN-SHAPE-%'").fetchone()[0],2)
            finally:
                db.close()
            self.assertEqual(cli_command(Path("engine.dll"),Path("drawing.dxf"),Path("blueprint.json"),
                               Path("shots"),"synthetic",topview_db=f)[-2:],["--topview-db",str(f)])

    def test_wave3_truth_is_independent_and_covers_yaw_rotation_mirror_z_and_3370(self):
        output=BENCH_DIR/"out"
        output.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=output) as a, tempfile.TemporaryDirectory(dir=output) as b:
            cases=synthesize_wave3(Path(a))
            self.assertEqual(len(cases),4)
            for (cad,label),(cad2,label2) in zip(cases,synthesize_wave3(Path(b)),strict=True):
                self.assertEqual((sha256(cad),sha256(label)),(sha256(cad2),sha256(label2)))
                t=labelled_for_wave2(read_json(label))
                if t["caseId"]=="w3-equipment-pose-gates":
                    self.assertEqual({row["yawDeg"] for row in t["equipment"]},{0,90,180,270,27,337})
                    self.assertEqual({row["tag"] for row in t["negative"]},{
                         "MIRRORED_WITHOUT_SAFE_ASSET","CRATE_VS_AGV","NEAR_RECTANGLE_DIRECTION","TOPVIEW_MARGIN_TIE"})
                    raw=cad.read_text(encoding="ascii")
                    self.assertIn("\n41\n-1\n42\n1\n",raw)
                    self.assertIn("\n10\n321\n20\n-143\n",raw)
                elif t["caseId"]=="w3-opening-z":
                    self.assertEqual(t["openingEnvelopes3D"][0]["lintel"],[2100,3000])
                    self.assertEqual(t["openingEnvelopes3D"][1]["sill"],[0,490])
                    self.assertTrue(any(p.get("mustBeVoid") for p in t["volumeProbes3D"]))
                elif t["caseId"]=="w3-fence-3370":
                    self.assertEqual(sum(t["fencePartition3D"][0]["partitionLengthsMm"]),3370)


if __name__ == "__main__":
    unittest.main()
