"""Wave 4 independent authority, placement, timer and failure-injection unit checks."""
from __future__ import annotations

import ast
from copy import deepcopy
import json
from pathlib import Path
import sys
import tempfile
import threading
from types import SimpleNamespace
import unittest
import zipfile

from w4_audit import inspect_tree
from w4_eval import (_exercise, _production_modules, OUT, REPO, register_paths, stage_receipt)
from w4_mock import MockHost, MockHud, MockTimer


B,CE,P,PE,HU,S,BUILD_MESH=_production_modules()
SOURCE,_,_=register_paths("dot-wave3-source-final")


def body(id_,g="g",x=0):
    return {"id":id_,"ownerId":id_,"groupId":g,"role":"wall_body","status":"VERIFIED",
            "polygonMm":[[x,20],[x+250,20],[x+250,240],[x,240]],"zMinMm":480,"zMaxMm":720}


def drive(p):
    for _ in range(1500):
        if p.step(max_items=1):
            return True
    raise AssertionError("transaction never reached a terminal state")


class StaticAudit(unittest.TestCase):
    def test_ast_catches_hidden_wrong_dependencies_and_runtime_imports(self):
        sample=ast.parse("import math\nfrom . import geometry_host\nimport vcCore as api\n")
        roots,failures=inspect_tree(sample,local={"vc_plugin","geometry_host"})
        self.assertIn("vcCore",roots)
        self.assertEqual(failures,[])
        bad=ast.parse("if False:\n import tkinter as innocent\nimport numpy as math\n"
                      "import importlib as iom\niom.import_module(consumer)\n"
                      "from importlib import import_module as ld\nld('requests')\n"
                      "def p(app):\n app.OnRender = lambda *x: None\n")
        _,failures=inspect_tree(bad,local={"vc_plugin"})
        self.assertEqual(len(failures),5)
        for expected in ("tkinter","numpy","nonliteral","requests","OnRender"):
            self.assertTrue(any(expected in failure for failure in failures))


class BlueprintAndSession(unittest.TestCase):
    def loaded(self, alias="wall-and-door", opener=None):
        path,raw=stage_receipt(SOURCE,alias)
        host=MockHost(BUILD_MESH,HU)
        timer,hud=MockTimer(),MockHud()
        session=S(P(host),timer=timer,hud=hud,opener=opener)
        session.load(path,expected_sha=raw["source"]["sha256"])
        return session,host,timer,hud,path,raw

    def test_noise_ledger_compatible_and_fatal_cannot_hide_under_info(self):
        path,raw=stage_receipt(SOURCE,"wall-and-door")
        before=B(path,deepcopy(raw),"legacy",None).batch()
        src=raw["source"]
        src.update(infoCounts={"HIDDEN":28,"DEGENERATE":10622,"OTHER_ARC":147650,"BULGE":547,
            "FILL_NOT_RECTANGLE":734,"FILL_NOT_STRIP":115,"FILL_OPEN":118,"FILL_LOOP_COUNT":13,
            "FILL_PLANE":147,"FILL_NONLINEAR_PATH":4,"VARIABLE_WIDTH":10,"EMPTY_POLYLINE":1,
            "UNSUPPORTED_ENTITY_OR_PLANE":289074,"UNSUPPORTED_INSERT":522,"READER_NOTIFICATION":626},
            fatalLossCounts={})
        self.assertEqual(B(path,deepcopy(raw),"noise",None).batch(),before)
        for patch in ({"fatalLossCounts":{"READER_ERROR":1}},{"infoCounts":{"UNKNOWN_UNITS":1}},
                      {"infoCounts":{"UNRESOLVED_XREF":1}},{"infoCounts":{"HIDDEN":False}},
                      {"infoCounts":{"HIDDEN":-1}},{"fatalLossCounts":[]},{"infoCounts":{"x/y":1}}):
            broken=deepcopy(raw)
            broken["source"].update(patch)
            with self.assertRaises(CE):
                B(path,broken,"broken",None)

    def test_catalog_preflight_skips_only_unavailable_groups_before_mutation(self):
        s,h,t,_,path,raw=self.loaded("w3-equipment-pose-gates")
        h.catalog_problem=lambda key:"MISSING_ASSET"
        before=h.snapshot_originals()
        with self.assertRaisesRegex(CE,"NO_EXACT_LOCAL_ASSET"):
            s.place_verified()
        self.assertFalse(h.generated or h.events or t.callback)
        existing=len(raw["equipment"])
        raw["groups"].extend([
            {"id":"MISS","kind":"equipment_family","label":"missing","memberCount":1,"status":"VERIFIED"},
            {"id":"WEST","kind":"wall_partition","label":"independent","memberCount":1,"status":"VERIFIED"}])
        missing=dict(raw["equipment"][0],id="M",groupId="MISS",vcCatalogHint="missing42",
                     sourceIds=["far"],centerMm=[100000,100000])
        raw["equipment"].append(missing)
        raw["walls"].append({"id":"WALL","groupId":"WEST","status":"VERIFIED","sourceIds":["west"]})
        raw["assembly3d"]["volumes"].extend([
            dict(raw["assembly3d"]["volumes"][0],id="MB",ownerId="M",
                 polygonMm=[[98580,99530],[101420,99530],[101420,100470],[98580,100470]]),
            body("WALL","WEST",-20000)])
        s.load_blueprint(B(path,raw,"isolated",None))
        h.catalog_problem=lambda key:"MISSING_ASSET" if key=="missing42" else None
        self.assertEqual(s.place_verified(),existing+1)
        self.assertFalse(h.generated or h.events)
        _exercise(t,h)
        self.assertEqual(s.state,"COMPLETED_WITH_ISSUES")
        self.assertEqual(s.skipped_assets,{"MISS":"MISSING_ASSET"})
        self.assertEqual(len(h.generated),existing+1)
        self.assertTrue(any(item.kind=="wall_body" for item in h.generated))
        self.assertFalse(any(item.catalog=="missing42" for item in h.generated))
        self.assertEqual(s.clear(),existing+1)
        h.assert_originals(before)

    def test_requested_index_zero_scans_no_fallback_and_only_matching_zip_open(self):
        from unittest.mock import patch
        from vc_plugin import vc_host
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            root=Path(scratch)
            local=root/"local"
            cache=local/"CAD2VC"/"5.2"
            cache.mkdir(parents=True)
            installed=root/"5.2"/"vc_plugin"
            installed.mkdir(parents=True)
            package_config=installed/"config"
            package_config.mkdir()
            asset=root/"asset-01.vcmx"
            with zipfile.ZipFile(asset,"w") as z:
                z.writestr("model.xml",'<M><Property name="VCID">asset-01</Property>'
                           '<Property name="ModelType">Component</Property></M>')
                z.writestr("component.rsc",b"STUB")
                z.writestr("component.dat",b"STUB")
            source=cache/"asset_index.json"
            listed=[{"path":str(root/f"never-open-{n}.vcmx"),"vcid":f"not-requested-{n}"} for n in range(24775)]
            listed.append({"path":str(asset),"vcid":"asset-01"})
            source.write_text(json.dumps({"schema":3,"assets":listed}),encoding="utf-8")
            h=vc_host.VcHost(None,core=object(),features=object(),geometry=object())
            with patch.dict(vc_host.os.environ,{"LOCALAPPDATA":str(local),"PUBLIC":str(root/"no-catalog")}), \
                    patch.object(vc_host.os,"scandir",side_effect=AssertionError("forbidden enumeration")), \
                    patch.object(vc_host,"read_asset_index",wraps=vc_host.read_asset_index) as read, \
                    patch.object(h,"_validate_model",wraps=h._validate_model) as check, \
                    patch.object(vc_host.VcHost,"_validate_model",wraps=vc_host.VcHost._validate_model) as work:
                self.assertFalse(h.index_local(installed,"",root))
                self.assertFalse(h.indexing)
                self.assertIsNone(h._worker)
                self.assertEqual(h.asset_stats,dict(requested=0,opened=0,verified=0,duration_ms=0,timed_out=False))
                read.assert_not_called()
                work.assert_not_called()
                self.assertTrue(h.index_local(installed,"",root,("VCID:{ASSET-01}","missing")))
                h._worker.join(5)
                self.assertFalse(h.indexing)
                self.assertEqual(h._assets,{"asset-01":asset})
                self.assertEqual(work.call_count,1)
                self.assertEqual((h.asset_stats["requested"],h.asset_stats["opened"],h.asset_stats["verified"]),(2,1,1))
                self.assertIsNone(h.catalog_problem("asset-01"))
                self.assertEqual(h.catalog_problem("missing"),"MISSING_ASSET")
                self.assertEqual(h.catalog_problem("not-requested-1"),"MISSING_ASSET")
                check.assert_not_called()  # no UI-thread re-open
                self.assertEqual(work.call_count,1)
                self.assertTrue(h.index_local(installed,root/"nonexistent.json",root,("asset-01",)))
                h._worker.join(5)
                self.assertFalse(h.indexing)
                self.assertEqual(h.catalog_problem("asset-01"),"MISSING_ASSET")
                self.assertEqual(work.call_count,1)
                h.cancel_index()
                self.assertFalse(h.index_local(installed,"",root,()))
                self.assertFalse(h._assets)

    def test_interactive_lookup_has_no_deadline(self):
        import threading
        from unittest.mock import patch
        from vc_plugin import vc_host, engine_runner
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            root=Path(scratch)
            self.assertIsNone(engine_runner.EngineJob("a.dwg",root,root)._timeout)
            for cancel in (False,True):
                entered,release=threading.Event(),threading.Event()
                asset=root/"unit.vcmx"
                asset.write_bytes(b"test")
                def slow(*args):
                    entered.set()
                    release.wait(5)
                    return {"unit":str(asset)}
                host=vc_host.VcHost(None,core=object(),features=object(),geometry=object())
                with patch.object(vc_host,"read_asset_index",side_effect=slow), \
                        patch.object(vc_host.VcHost,"_validate_model") as verify, \
                        patch.object(vc_host.time,"monotonic",return_value=100.) as clock:
                    self.assertTrue(host.index_local(root,root/"local.json",root,("unit",)))
                    try:
                        self.assertTrue(entered.wait(2))
                        clock.return_value=100.+86400
                        self.assertTrue(host.indexing)
                        self.assertFalse(host.asset_stats["timed_out"])
                        if cancel:
                            host.cancel_index()
                            self.assertFalse(host.indexing)
                    finally:
                        release.set()
                        host._worker.join(5)
                    self.assertFalse(host.indexing)
                    self.assertFalse(host.asset_stats["timed_out"])
                    self.assertEqual(verify.call_count,0 if cancel else 1)
                    self.assertEqual(host._assets,{} if cancel else {"unit":asset})

    def test_asset_lookup_timeout_does_not_block_cancel_or_spawn_duplicates(self):
        import threading
        from unittest.mock import patch
        from vc_plugin import vc_host
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            root=Path(scratch)
            begin,finish=threading.Event(),threading.Event()
            def delayed(*_):
                begin.set()
                finish.wait(5)
                return {"a":str(root/"never-probe.vcmx")}
            h=vc_host.VcHost(None,core=object(),features=object(),geometry=object())
            with patch.object(vc_host,"read_asset_index",side_effect=delayed) as read, \
                    patch.object(vc_host.time,"monotonic",return_value=100.) as clock:
                self.assertTrue(h.index_local(root,root/"a.json",root,("a",),timeout=2.5))
                try:
                    self.assertTrue(begin.wait(2))
                    worker=h._worker
                    clock.return_value=100.+2.5+.1
                    self.assertFalse(h.indexing)
                    self.assertTrue(h.asset_stats["timed_out"])
                    self.assertEqual(h.catalog_problem("a"),"MISSING_ASSET")
                    self.assertFalse(h.index_local(root,root/"b.json",root,("b",)))
                    self.assertIs(h._worker,worker)
                    read.assert_called_once()
                finally:
                    finish.set()
                    h._worker.join(5)
                self.assertFalse(h.indexing)
                self.assertFalse(h._assets)

    def test_cancelled_scope_resolution_never_opens_zip_or_leaks_to_next_generation(self):
        from unittest.mock import patch
        from vc_plugin import vc_host
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            root=Path(scratch)
            entered,release=threading.Event(),threading.Event()
            opened=[]
            def stale_open(*_):
                opened.append(True)
                raise ValueError
            old=SimpleNamespace(open=stale_open)
            replacement=root/"new.vcmx"
            replacement.write_bytes(b"strictly synthetic")
            def locate(_index,key,_allow):
                if key=="old":
                    entered.set()
                    release.wait(5)
                    return old
                return replacement
            h=vc_host.VcHost(None,core=object(),features=object(),geometry=object())
            with patch.object(vc_host,"read_asset_index",side_effect=lambda _,ids,_live:{k:k for k in ids}), \
                    patch.object(vc_host,"_selected_asset",side_effect=locate), \
                    patch.object(vc_host.VcHost,"_validate_model") as attest:
                self.assertTrue(h.index_local(root,root/"source.json",root,("old",)))
                try:
                    self.assertTrue(entered.wait(2))
                    h.cancel_index()
                    self.assertFalse(h.index_local(root,root/"source.json",root,("new",)))
                    self.assertFalse(h.indexing)
                finally:
                    release.set()
                    h._worker.join(5)
                self.assertFalse(h._assets)
                attest.assert_not_called()
                self.assertFalse(opened)
                self.assertTrue(h.index_local(root,root/"source.json",root,("new",)))
                h._worker.join(5)
                self.assertFalse(h.indexing)
                self.assertEqual(h._assets,{"new":replacement})
                self.assertEqual(h.catalog_problem("old"),"MISSING_ASSET")
                attest.assert_called_once()

    def test_deadline_preserves_prior_asset_but_never_verifies_next_or_writes_cache(self):
        from unittest.mock import patch
        from vc_plugin import vc_host
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            root=Path(scratch)
            entered,release=threading.Event(),threading.Event()
            rows={}
            for key in ("a","b","c"):
                p=root/(key+".vcmx")
                p.write_bytes(b"strictly synthetic")
                rows[key]=p
            def attest(_stream,key,_suffix):
                if key=="b":
                    entered.set()
                    release.wait(5)
                if key=="c":
                    self.fail("deadline worker entered a second asset")
            h=vc_host.VcHost(None,core=object(),features=object(),geometry=object())
            with patch.object(vc_host,"read_asset_index",side_effect=FileNotFoundError), \
                    patch.object(vc_host,"_official_catalogs",return_value=rows), \
                    patch.object(vc_host,"_asset_cache_home",return_value=root), \
                    patch.object(vc_host,"_save_owned_cache") as save, \
                    patch.object(vc_host.VcHost,"_validate_model",side_effect=attest) as proof, \
                    patch.object(vc_host.time,"monotonic",return_value=100.) as clock:
                self.assertTrue(h.index_local(root/"5.2"/"vc_plugin","",root,tuple(rows),timeout=2.5))
                try:
                    self.assertTrue(entered.wait(2))
                    clock.return_value=100.+2.5+.1
                    self.assertFalse(h.indexing)
                    self.assertEqual(h._assets,{"a":rows["a"]})
                    self.assertTrue(h.asset_stats["timed_out"])
                    self.assertEqual(h.asset_stats["opened"],2)
                finally:
                    release.set()
                    h._worker.join(5)
                self.assertEqual([call.args[1] for call in proof.call_args_list],["a","b"])
                self.assertIsNone(h.catalog_problem("a"))
                self.assertEqual(h.catalog_problem("b"),"MISSING_ASSET")
                save.assert_not_called()

    def test_cache_cancelled_while_rechecking_never_replaces_owned_target(self):
        from unittest.mock import patch
        from vc_plugin import vc_host
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            root=Path(scratch)
            target=vc_host._cache_path(root,"5.2")
            vc_host._save_owned_cache(target,"5.2",{"old":root/"old.vcmx"})
            original=target.read_bytes()
            valid=True
            reads=0
            original_read=vc_host._bounded_read
            def delayed_read(path,limit):
                nonlocal valid,reads
                raw=original_read(path,limit)
                reads+=1
                if reads==2:
                    valid=False
                return raw
            with patch.object(vc_host,"_bounded_read",side_effect=delayed_read), \
                    patch.object(vc_host.os,"replace",side_effect=AssertionError("late cache replacement")):
                vc_host._save_owned_cache(target,"5.2",{"new":root/"new.vcmx"},lambda:valid)
            self.assertEqual(reads,2)
            self.assertEqual(target.read_bytes(),original)
            self.assertFalse(target.with_suffix(".lock").exists())

    def test_scoped_catalog_schema3_no_alias_or_blind_import(self):
        from vc_plugin.vc_host import VcHost,read_asset_index
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            root=Path(scratch)
            def model(name,vcid,kind="Component"):
                path=root/name
                with zipfile.ZipFile(path,"w") as z:
                    z.writestr("model.xml",f'<M><Property name="VCID">{vcid}</Property>'
                        f'<Property name="ModelType">{kind}</Property></M>')
                    z.writestr("component.rsc",b"STUB")
                    z.writestr("component.dat",b"STUB")
                return path
            good=model("中文 设备.vcmx","VCID:{ASSET-42}")
            wrong=model("looks-right.vcmx","wrong-identity")
            layout=model("layout.vcmx","layout","Layout")
            unsupported=model("bad", "bare")
            cfg=root/"asset_index.json"
            cfg.write_text(json.dumps({"schema":3,"assets":[
                {"path":str(good),"vcid":"asset-42"},{"path":str(wrong),"vcid":"fake"},
                {"path":str(layout),"vcid":"layout"},{"path":str(unsupported),"vcid":"bare","is_deprecated":True},
                {"path":str(good),"vcid":"ambiguous"},{"path":str(wrong),"vcid":"ambiguous"}]}),encoding="utf-8")
            self.assertEqual(read_asset_index(cfg,{"asset-42"}),{"asset-42":str(good)})
            h=VcHost(None,core=object(),features=object(),geometry=object())
            h.index_local(root,cfg,root,("asset-42","missing","fake","layout","bare","ambiguous"))
            h._worker.join(5)
            self.assertFalse(h.indexing)
            self.assertIsNone(h.catalog_problem("asset-42"))
            self.assertEqual(h.catalog_problem("missing"),"MISSING_ASSET")
            self.assertEqual(h.catalog_problem("fake"),"UNVERIFIED_ASSET")
            self.assertEqual(h.catalog_problem("layout"),"UNVERIFIED_ASSET")
            self.assertEqual(h.catalog_problem("bare"),"MISSING_ASSET")
            self.assertEqual(h.catalog_problem("ambiguous"),"AMBIGUOUS_ASSET")
            model(good.name,"replaced")
            h.index_local(root,cfg,root,("asset-42",))
            h._worker.join(5)
            self.assertFalse(h.indexing)
            self.assertEqual(h.catalog_problem("asset-42"),"UNVERIFIED_ASSET")
            cfg.write_text('{"a":"x","a":"y"}')
            with self.assertRaises(ValueError):
                read_asset_index(cfg)
            cfg.write_text(json.dumps({"VCID:{A}":"first","a":"second"}))
            self.assertEqual(read_asset_index(cfg),{"a":None})

    def test_ecat_installed_only_same_version_and_safe_path(self):
        from vc_plugin.vc_host import _local_catalog_path
        root=OUT.absolute()/"5.2"
        url="https://ecat.visualcomponents.net/elib/5.2/eCat/Components/"
        self.assertEqual(_local_catalog_path(url+"Robot/Cabinet%20A.vcmx",root),
                         str(root/"Models"/"Components"/"Robot"/"Cabinet A.vcmx"))
        for invalid in ("..","%2e%2E","%2fetc","%5cshare","c%3A","a?b","a#b","","a\\b","a.","a "):
            with self.subTest(invalid=invalid),self.assertRaises(ValueError):
                _local_catalog_path(url+invalid+"/a.vcmx",root)
        for bad in (url.replace("5.2","5.1"),url.replace(".net",".net.invalid"),
                    url.replace("Components/","Layouts/"),url.replace("https:","http:")):
            with self.assertRaises(ValueError):
                _local_catalog_path(bad+"a.vcmx",root)

    def test_official_catalog_local_only_and_incremental_owned_schema3_cache(self):
        from unittest.mock import patch
        from xml.etree import ElementTree as ET
        from vc_plugin import vc_host
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            root=Path(scratch)
            public=root/"public"
            local=root/"local"
            managed=local/"CAD2VC"
            managed.mkdir(parents=True)
            base=public/"Documents"/"Visual Components"/"5.2"
            ec=base/".eCat"
            ec.mkdir(parents=True)
            models=base/"Models"/"Components"
            models.mkdir(parents=True)
            installed=root/"5.2"/"vc_plugin"
            installed.mkdir(parents=True)
            asset=models/"精确 工艺.vcmx"
            with zipfile.ZipFile(asset,"w") as z:
                z.writestr("model.xml",'<M><Property name="VCID">exact-a</Property>'
                           '<Property name="ModelType">Component</Property></M>')
                z.writestr("component.rsc",b"STUB")
                z.writestr("component.dat",b"STUB")
            tree=ET.Element("Components")
            for vcid,url,kind in (
                ("exact-a",asset.as_uri(),"Component"),
                ("remote","https://vendor.invalid/resource","Component"),
                ("outside",(root/"outside.vcmx").as_uri(),"Component"),
                ("queried",asset.as_uri()+"?a=b","Component"),
                ("layout",asset.as_uri(),"Layout"),
                ("ambiguous",asset.as_uri(),"Component"),
                ("ambiguous",(models/"another.vcmx").as_uri(),"Component"),
            ):
                comp=ET.SubElement(tree,"VcmComponent")
                for n,v in (("VcId",vcid),("File",url),("ModelType",kind),("IsDeprecated","false")):
                    ET.SubElement(comp,n).text=v
            ET.ElementTree(tree).write(ec/"catalog.xml",encoding="utf-8",xml_declaration=True)
            h=vc_host.VcHost(None,core=object(),features=object(),geometry=object())
            with patch.dict(vc_host.os.environ,{"LOCALAPPDATA":str(local),"PUBLIC":str(public)}), \
                    patch.object(vc_host,"discover_assets",side_effect=AssertionError("automatic recursive scan")):
                self.assertTrue(h.index_local(installed,"",root,("exact-a","remote","outside","queried","layout","ambiguous")))
                h._worker.join(5)
                self.assertFalse(h.indexing)
                self.assertEqual(h._assets,{"exact-a":asset})
                self.assertEqual(h.asset_stats["opened"],1)
                self.assertEqual(h.catalog_problem("ambiguous"),"AMBIGUOUS_ASSET")
                for k in ("remote","outside","queried","layout"):
                    self.assertEqual(h.catalog_problem(k),"MISSING_ASSET")
                saved=vc_host._cache_path(managed,"5.2")
                entry=json.loads(saved.read_bytes())
                self.assertEqual(entry["schema"],3)
                self.assertEqual(entry["assets"],[{"vcid":"exact-a","path":str(asset)}])
                # Warm lookup reads JSON and still attests the exact requested
                # archive; a cache is not proof after a model is replaced.
                with patch.object(vc_host,"_official_catalogs",side_effect=AssertionError("unnecessary XML lookup")):
                    self.assertTrue(h.index_local(installed,"",root,("exact-a",)))
                    h._worker.join(5)
                    self.assertIsNone(h.catalog_problem("exact-a"))
                    self.assertEqual(h.asset_stats["opened"],1)
                sentinel=b'{"owner":"another app"}'
                saved.write_bytes(sentinel)
                vc_host._save_owned_cache(saved,"5.2",{"exact-a":asset})
                self.assertEqual(saved.read_bytes(),sentinel)
                self.assertFalse(saved.with_suffix(".lock").exists())

    def test_confirm_one_preview_group_undo_red_isolated_never_touches_other(self):
        s,h,t,hud,_,raw=self.loaded("rooms-vs-5s")
        preview=[g for g in raw["groups"] if g["status"]=="ASSUMED_PREVIEW"]
        self.assertEqual(len(preview),2)
        before=h.snapshot_originals()
        with self.assertRaises((CE,PE)):
            s.place_verified()
        self.assertFalse(h.generated)
        a=preview[0]["id"]
        proved=s.confirm_group(a)
        self.assertGreater(proved,0)
        self.assertFalse(h.generated)
        _exercise(t,h)
        self.assertEqual({r.markers["AutoLayout_GroupId"] for r in h.generated},{a})
        self.assertEqual(len(h.generated),proved)
        self.assertEqual(s.blueprint.groups[a]["status"],"ASSUMED_PREVIEW",
                         "session must never edit the accepted input proof")
        with self.assertRaises((CE,PE)):
            s.confirm_group(a)
        second=preview[1]["id"]
        second_count=s.confirm_group(second)
        _exercise(t,h)
        self.assertEqual(s.undo_group(a),proved)
        self.assertEqual({r.markers["AutoLayout_GroupId"] for r in h.generated},{second})
        self.assertEqual(s.clear(),second_count)
        self.assertEqual(s.clear(),0)
        h.assert_originals(before)
        s_red,h_red,t_red,_,_,red=self.loaded("ambiguous-anonymous")
        self.assertTrue(red["groups"])
        for g in red["groups"]:
            self.assertEqual(g["status"],"RED_UNRESOLVED")
            with self.assertRaises((CE,PE)):
                s_red.confirm_group(g["id"])
        self.assertFalse(h_red.generated)
        self.assertIsNone(t_red.callback)

    def test_blueprint_readback_source_sha_assets_and_contradictory_gate_never_fabricate(self):
        path,raw=stage_receipt(SOURCE,"wall-and-door")
        with self.assertRaises(CE):
            B.load(path,expected_sha="0"*64)
        with tempfile.TemporaryDirectory(dir=OUT) as d:
            malicious=Path(d)/"alternate.json"
            for mode in ("unknownVolumeOwner","twoGeometries","partialForgedZero","nanCoordinate","repeatId"):
                cand=deepcopy(raw)
                a=cand["assembly3d"]
                vol=a["volumes"][0]
                if mode=="unknownVolumeOwner":
                    vol["ownerId"]="not-the-original"
                elif mode=="twoGeometries":
                    vol["circleMm"]={"radiusMm":1,"centerMm":[0,0]}
                elif mode=="partialForgedZero":
                    cand["source"].update(coverage="PARTIAL",lossCounts={"READER_ERROR":1})
                    a.update(inputCoverage="PARTIAL",status="ASSESSED",committedClashes=0,
                             threeDimensionalClashes=0,automatic3dPlacementAllowed=True)
                elif mode=="nanCoordinate":
                    vol["polygonMm"][0][1]=float("nan")
                else:
                    a["volumes"].append(deepcopy(vol))
                malicious.write_text(json.dumps(cand),encoding="utf-8")
                with self.assertRaises(CE,msg=mode):
                    B.load(malicious,expected_sha=raw["source"]["sha256"])

    def test_frame_uses_current_world_and_restores_when_rejected(self):
        h=MockHost(BUILD_MESH)
        p=P(h)
        self.assertFalse(p.frame())
        p.begin([body("a","first",500000),body("b","second",525000)])
        self.assertFalse(p.frame())
        drive(p)
        self.assertTrue(p.frame())
        self.assertEqual(h.current.camera[1],(512625.,130.,600.))
        self.assertTrue(p.frame("first"))
        self.assertEqual(h.current.camera[1],(500125.,130.,600.))
        previous=h.current.camera
        h.camera_clamp_once=True
        self.assertFalse(p.frame("second"))
        self.assertEqual(h.current.camera,previous)
        self.assertFalse(p.frame("missing"))
        p.clear()
        self.assertFalse(p.frame())

    def test_user_issue_real_svg_camera_readback_and_restore(self):
        captured=[]
        s,h,t,_,path,raw=self.loaded("ambiguous-anonymous",opener=captured.append)
        issue=next(x for x in raw["issues"] if x["svgSliceRelPath"] is not None)
        original=h.current.camera
        x,y=issue["positionMm"]
        self.assertTrue(s.pick_issue(issue["id"],open_slice=True))
        self.assertEqual(len(captured),1)
        self.assertTrue(captured[0].resolve().is_relative_to(path.parent.resolve()))
        self.assertEqual(h.current.camera[1][:2],(x,y))
        self.assertEqual(tuple(a-b for a,b in zip(*h.current.camera,strict=True)),
                         tuple(a-b for a,b in zip(*original,strict=True)))
        starting=((1200.,-800.,930.),(700.,100.,0.))
        for attribute in ("camera_clamp_once","camera_raise_once"):
            h.current.camera=starting
            setattr(h,attribute,True)
            self.assertFalse(s.pick_issue(issue["id"],open_slice=False))
            self.assertEqual(h.current.camera,starting)
        self.assertIsNone(t.callback)

    def test_local_svg_traversal_and_active_svg_fail_before_camera(self):
        _,raw=stage_receipt(SOURCE,"ambiguous-anonymous")
        with tempfile.TemporaryDirectory(dir=OUT) as d:
            base=Path(d)
            f=base/"blueprint.json"
            m=deepcopy(raw)
            which=next(x for x in m["issues"] if x["svgSliceRelPath"] is not None)
            which["svgSliceRelPath"]="../escape.svg"
            f.write_text(json.dumps(m),encoding="utf-8")
            with self.assertRaises(CE):
                B.load(f)
            h=MockHost(BUILD_MESH,HU)
            s=S(P(h),opener=lambda _:self.fail("active SVG opened"))
            which["svgSliceRelPath"]="slice.svg"
            f.write_text(json.dumps(m),encoding="utf-8")
            svg='<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 15000 15000">{}</svg>'
            s.load(f)
            before=h.current.camera
            for payload in (svg.format("<script/>").encode("utf-8"),
                            ('''<?xml-stylesheet href="outside.css" type="text/css"?>'''+svg.format("")).encode("utf-8"),
                            svg.format("").encode("utf-16")):
                (base/"slice.svg").write_bytes(payload)
                with self.assertRaises(CE):
                    s.pick_issue(which["id"],open_slice=True)
            self.assertEqual(h.current.camera,before)
            self.assertFalse(h.events)

    def test_ui_thread_and_timer_failure_stop_without_host_placement(self):
        s,h,t,hud,_,raw=self.loaded()
        failures=[]
        def worker():
            try:
                s.tick()
            except Exception as e:
                failures.append(e)
        x=threading.Thread(target=worker)
        x.start(); x.join(1)
        self.assertEqual(len(failures),1)
        self.assertIsInstance(failures[0],CE)
        self.assertFalse(h.events)
        class NoTimer(MockTimer):
            def start(self,*a,**k):
                return False
        s.timer=NoTimer()
        with self.assertRaises(CE):
            s.place_verified()
        self.assertFalse(h.generated)
        self.assertGreaterEqual(hud.closes,1)

    def test_ui_cancel_after_first_pulse_is_clean(self):
        s,h,t,hud,_,_=self.loaded()
        before=h.snapshot_originals()
        s.place_verified()
        self.assertFalse(h.generated)
        t.pulse()
        self.assertGreater(len(h.generated),0)
        self.assertFalse(any(x.visible for x in h.generated))
        s.cancel()
        self.assertIsNone(t.callback)
        self.assertFalse(h.generated)
        h.assert_originals(before)


class Transactions(unittest.TestCase):
    def test_pending_source_is_frozen_and_small_angle_readback_change_refuses(self):
        h=MockHost(BUILD_MESH,HU)
        p=P(h)
        supplied=body("frozen")
        p.begin([supplied])
        supplied["polygonMm"][0][0]=9999
        supplied["groupId"]="unsanctioned"
        drive(p)
        self.assertEqual(h.generated[0].record,body("frozen"))
        old=h.generated[0]
        p.begin([body("new-angle",x=700)])
        h.fail_rotation_on=h.serial+1
        with self.assertRaises(PE):
            drive(p)
        self.assertEqual(h.generated,[old])

    def test_exact_native_asset_dimension_identity_and_anchor_are_all_required(self):
        from vc_plugin.vc_host import VcHost
        def v(x,y,z): return SimpleNamespace(X=x,Y=y,Z=z)
        world=SimpleNamespace(Components=[])
        operations=[]
        missing=object()
        native_id={"load":"cad-model-42","clone":"cad-model-42"}
        class N:
            def __init__(self):
                self.Name=f"catalog_instance_{len(world.Components)}"
                self.World=world
                self.Parent=world
                self.IsValid=True
                self.Children=[]
                self._native_vcid="cad-model-42"
                self.Properties={"VCID":SimpleNamespace(Value="cad-model-42")}
                self.BoundingBox=SimpleNamespace(Center=v(147,82,360),HalfDiagonal=v(1420,470,360))
                self.Visible=True
            @property
            def VCID(self):
                if self._native_vcid is missing:
                    raise AttributeError("VCID")
                return self._native_vcid
            def identity(self,value):
                # Set by native-model injection only; the public getter is
                # read-only and independent of an editable same-name property.
                self._native_vcid=value
            def delete(self):
                operations.append(("delete",self))
                world.Components.remove(self)
            def clone(self,*,shared):
                operations.append(("clone",shared))
                assert shared is False
                other=N()
                other.identity(native_id["clone"])
                world.Components.append(other)
                return other
        claimed={"vcCatalogHint":"cad-model-42","sizeMm":[2840,940,720],
                 "catalogOriginToCenterMm":[147,82,0]}
        def load_model(path):
            operations.append(("load",path))
            ref=N()
            ref.identity(native_id["load"])
            world.Components.append(ref)
            return ref
        original=N()
        original.Name="original-user-object"
        original.identity("USER-MANUAL")
        before=dict(original.Properties)
        world.Components.append(original)
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            asset=Path(scratch)/"批准的测试模型.vcmx"
            def meta(id_):
                with zipfile.ZipFile(asset,"w") as z:
                    z.writestr("model.xml",f'<Model><Property name="VCID">{id_}</Property>'
                               '<Property name="ModelType">Component</Property></Model>')
                    z.writestr("component.rsc",b"MOCK ONLY")
                    z.writestr("component.dat",b"MOCK ONLY")
            h=VcHost(SimpleNamespace(WorldManager=SimpleNamespace(ActiveWorld=world),loadVCMX=load_model),
                     {"cad-model-42":asset},core=SimpleNamespace(vcComponent=N),
                     features=SimpleNamespace(),geometry=SimpleNamespace())
            with self.assertRaises(HU):
                h.fit(world,N(),claimed)  # a plausible native VCID alone is not proof
            meta("wrong-catalog-source")
            with self.assertRaises(HU):
                h.load(world,"cad-model-42")
            self.assertFalse(operations)
            meta("cad-model-42")
            for variant in (missing, None, "", "  ", "wrong"):
                with self.subTest(action="load",variant=variant):
                    native_id["load"]=variant
                    with self.assertRaisesRegex(HU,"native catalog identity missing"):
                        h.load(world,"cad-model-42")
                    self.assertEqual([e[0] for e in operations],["load","delete"])
                    self.assertEqual(world.Components,[original])
                    self.assertFalse(h._catalog_handles)
                    operations.clear()
            native_id["load"]="cad-model-42"
            ref=h.load(world,"cad-model-42")
            ref2=h.clone(world,ref)
            self.assertEqual([e[0] for e in operations],["load","clone"])
            self.assertFalse(ref.Visible or ref2.Visible)
            ref.Properties["VCID"].Value="spoof-disagrees-with-native"
            del ref2.Properties["VCID"]
            h.fit(world,ref,claimed)
            h.fit(world,ref2,claimed)
            self.assertEqual(ref.VCID,"cad-model-42")
            self.assertEqual(ref2.VCID,"cad-model-42")
            suggestion=dict(claimed,matchReason="USER_SELECTED_SIMILAR",status="USER_CONFIRMED",
                            sizeMm=[2839.96,939.96,719.86],reservationMm=[2840,940],
                            catalogOriginToCenterMm=[147,82,-.1])
            self.assertEqual(h.fit(world,ref,suggestion),(147.,82.,0.))
            for edit in ({"reservationMm":[2839.95,940]},{"sizeMm":[2840,940,719.6]},
                         {"catalogOriginToCenterMm":[147.3,82,0]},{"matchReason":"EXACT"}):
                with self.assertRaises(HU):
                    h.fit(world,ref,{**suggestion,**edit})
            for edit in ({"vcCatalogHint":"looks-similar"},{"sizeMm":[2953.6,977.6,720]},
                         {"catalogOriginToCenterMm":[147,80,0]}):
                with self.assertRaises(HU):
                    h.fit(world,ref,{**claimed,**edit})
            for variant in (missing, None, "", "wrong"):
                with self.subTest(action="clone",variant=variant):
                    native_id["clone"]=variant
                    at=len(operations)
                    with self.assertRaisesRegex(HU,"native catalog identity missing"):
                        h.clone(world,ref)
                    self.assertEqual([e[0] for e in operations[at:]],["clone","delete"])
                    self.assertEqual(world.Components,[original,ref,ref2])
            ref.identity(missing)
            at=len(operations)
            with self.assertRaisesRegex(HU,"native catalog identity missing"):
                h.clone(world,ref)
            self.assertEqual(len(operations),at)  # reject invalid prototype before cloning
            for variant in (missing, None, "", "wrong"):
                with self.subTest(action="fit",variant=variant):
                    seen=h.load(world,"cad-model-42")
                    seen.identity(variant)
                    with self.assertRaisesRegex(HU,"native catalog identity missing"):
                        h.fit(world,seen,claimed)
                    self.assertNotIn(id(seen),h._catalog_handles)
                    self.assertIn(seen,world.Components)  # fit is read-only
                    h.delete(world,seen)
            self.assertEqual(world.Components,[original,ref,ref2])
            self.assertEqual(original.Properties,before)
            self.assertTrue(original.Visible)

            # Native identity can also disappear AFTER the successful load,
            # while placement installs its own markers. Exercise real fit and
            # verified rollback, not an injected generic fit exception.
            from unittest.mock import patch
            def write_marks(active,target,marks):
                self.assertIs(active,world)
                target.Properties.update((k,SimpleNamespace(Value=v)) for k,v in marks.items())
                target.identity(missing)
            transaction=P(h)
            row=dict(body("fit-race"),role="equipment",zMinMm=0,zMaxMm=720,
                     equipment=dict(claimed,centerMm=[0,0],yawDeg=0,mirrored=False))
            with patch.object(h,"set_markers",side_effect=write_marks):
                at=len(operations)
                transaction.begin([row])
                with self.assertRaisesRegex(PE,"transaction rolled back: native catalog identity missing"):
                    transaction.step()
                self.assertEqual([e[0] for e in operations[at:]],["load","delete"])
            self.assertFalse(transaction.busy)
            self.assertEqual(world.Components,[original,ref,ref2])
            self.assertEqual(original.Properties,before)
            self.assertEqual(original.VCID,"USER-MANUAL")
            self.assertTrue(original.Visible)

    def test_closed_rollback_after_late_publication_failure_preserves_earlier_group(self):
        h=MockHost(BUILD_MESH,HU)
        before=h.snapshot_originals()
        p=P(h)
        p.begin([body("old",g="previous")])
        drive(p)
        old=h.generated[0]
        good=deepcopy(old.markers)
        p.begin([body("fresh-one",g="new",x=300),body("fresh-two",g="new",x=800)])
        h.fail_show_on=h.serial+2
        with self.assertRaises(PE):
            drive(p)
        self.assertEqual(h.generated,[old])
        self.assertEqual(old.markers,good)
        self.assertTrue(old.visible)
        h.assert_originals(before)

    def test_same_numeric_handle_rebind_not_assumed_to_be_same_member(self):
        h=MockHost(BUILD_MESH,HU)
        before=h.snapshot_originals()
        p=P(h)
        p.begin([body("q")])
        p.step(max_items=1)
        previous=h.generated[0]
        stranger=h.replaced_pending_identity(previous)
        with self.assertRaises(PE):
            drive(p)
        self.assertTrue(h.contains(h.current,stranger))
        self.assertFalse(stranger.markers)
        h.assert_originals(before)
        self.assertFalse(any(e[0]=="delete" and e[1]==stranger.handle for e in h.events))

    def test_existing_user_ref_returned_by_host_is_never_retagged(self):
        h=MockHost(BUILD_MESH,HU)
        before=h.snapshot_originals()
        h.return_foreign_on_create=True
        p=P(h)
        p.begin([body("counterfeit-return")])
        with self.assertRaises(PE):
            drive(p)
        h.assert_originals(before)
        self.assertFalse(h.generated)

    def test_concurrent_dependency_stops_clear_preflight_with_both_components_intact(self):
        h=MockHost(BUILD_MESH,HU)
        before=h.snapshot_originals()
        p=P(h)
        p.begin([body("a",x=0),body("b",x=320)])
        drive(p)
        b=h.generated[-1]
        b.attached=True
        with self.assertRaises(PE):
            p.clear()
        self.assertEqual(len(h.generated),2)
        self.assertFalse(any(e[0]=="delete" for e in h.events))
        b.attached=False
        self.assertEqual(p.clear(),2)
        self.assertEqual(p.clear(),0)
        h.assert_originals(before)

    def test_exact_missing_catalog_never_substitutes_geometry_or_alias(self):
        s,h,t,_,_,raw=BlueprintAndSession().loaded("w3-equipment-pose-gates")
        catalog={r["vcCatalogHint"] for r in raw["equipment"]}
        self.assertEqual(len(catalog),1)
        h.missing_catalogs=catalog
        before=h.snapshot_originals()
        s.place_verified()
        _exercise(t,h)
        self.assertFalse(h.generated)
        self.assertFalse(any(e[0] in ("create","clone","fit") for e in h.events))
        self.assertTrue(s.placement.last_diagnostics or s.error)
        h.assert_originals(before)


class LayoutPersistence(unittest.TestCase):
    class Host(MockHost):
        def __init__(self):
            super().__init__(BUILD_MESH,HU)
            self.current.LayoutModified=False
        def mark_layout_modified(self,world):
            if world is not self.current:
                raise AssertionError("dirty writes must target the proved active world")
            self.mark("dirty",tuple(ref.handle for ref in self.generated if ref.visible))
            world.LayoutModified=True

    def test_only_verified_publication_and_real_manual_clear_or_undo_mark_dirty(self):
        h=self.Host()
        before=h.snapshot_originals()
        p=P(h)
        p.begin([body("a","A"),body("b","B",x=600)])
        self.assertFalse(p.step(max_items=1))
        self.assertTrue(h.generated)
        self.assertFalse(h.current.LayoutModified)
        drive(p)
        self.assertTrue(h.current.LayoutModified)
        dirty=[row for row in h.events if row[0]=="dirty"]
        self.assertEqual(dirty,[("dirty",tuple(ref.handle for ref in h.generated))],
                         "world should become dirty only after all verified geometry is visible")
        h.current.LayoutModified=False
        self.assertEqual(p.undo_group("absent"),0)
        self.assertFalse(h.current.LayoutModified)
        self.assertEqual(p.undo_group("A"),1)
        self.assertTrue(h.current.LayoutModified)
        h.current.LayoutModified=False
        self.assertEqual(p.clear(),1)
        self.assertTrue(h.current.LayoutModified)
        h.current.LayoutModified=False
        self.assertEqual(p.clear(),0)
        self.assertFalse(h.current.LayoutModified)
        h.assert_originals(before)

    def test_clean_cancel_and_complete_failure_rollback_do_not_mark_dirty(self):
        for stop in ("cancel","visibility_readback_failure"):
            with self.subTest(stop=stop):
                h=self.Host()
                before=h.snapshot_originals()
                p=P(h)
                p.begin([body("clean-a"),body("clean-b",x=600)])
                p.step(max_items=1)
                self.assertTrue(h.generated)
                if stop=="cancel":
                    p.cancel()
                else:
                    h.fail_show_on=h.serial+1
                    with self.assertRaises(PE):
                        drive(p)
                self.assertFalse(h.generated)
                self.assertFalse(h.current.LayoutModified)
                self.assertFalse(any(e[0]=="dirty" for e in h.events))
                h.assert_originals(before)

    def test_unknown_native_creation_and_incomplete_rollback_are_dirty_not_atomic_pass(self):
        from vc_plugin.placement import HostUncertain
        class Uncertain(self.Host):
            def create(self,world,row,origin):
                ref=self.allocate(world,"unproven by native API")
                ref.visible=True
                raise HostUncertain("test native call spawned unowned reference")
        h=Uncertain()
        before=h.snapshot_originals()
        p=P(h)
        p.begin([body("uncertain")])
        with self.assertRaises(PE):
            drive(p)
        self.assertTrue(h.current.LayoutModified)
        self.assertTrue(h.generated)
        self.assertTrue(h.generated[0].visible)
        self.assertIn("UNPROVEN_NATIVE_MUTATION",p.last_diagnostics)
        self.assertFalse(any(e[0]=="delete" for e in h.events))
        h.assert_originals(before)

        h=self.Host()
        before=h.snapshot_originals()
        p=P(h)
        p.begin([body("held"),body("held-next",x=600)])
        p.step(max_items=1)
        h.fail_delete_on=h.generated[0].handle
        with self.assertRaises(PE):
            p.cancel()
        self.assertTrue(h.current.LayoutModified)
        self.assertTrue(p.busy)
        self.assertIn("ROLLBACK_VERIFICATION_FAILED",p.last_diagnostics)
        h.assert_originals(before)


class ApiCreationBoundary(unittest.TestCase):
    """Independent VC 5.1 API stub: names are unique; Parent is explicit."""
    def native(self):
        from vc_plugin.vc_host import VcHost
        events=[]
        world=SimpleNamespace(Components=[],LayoutModified=False)

        class Mesh:
            def __init__(self, ref):
                self.ref=ref
                self.points=[]
                self.triangles=[]
            def addPoint(self, point):
                self.points.append(point)
                return len(self.points)-1
            def addTriangle(self, a, b, c):
                self.triangles.append((a,b,c))
            def update(self):
                events.append(("mesh",self.ref.Name))
            @property
            def PointCount(self):return len(self.points)
            @property
            def TriangleCount(self):return len(self.triangles)
            def getPoint(self,i):
                x,y,z=self.points[i]
                return SimpleNamespace(X=x,Y=y,Z=z)
            def getTriangle(self,i):return self.triangles[i]

        class Node:
            def __init__(self, name, parent=None):
                self.Name=name
                self.World=world
                self.Parent=world if parent is None else parent
                self.Children=[]
                self.IsValid=True
                self._visible=True
                self.Properties={"manual":name}
                self.Body=Mesh(self)
                geometry=SimpleNamespace(createGeometrySet=lambda _:self.Body,
                                         update=lambda:None,setModified=lambda:None)
                self.Geometry=SimpleNamespace(GeometrySets=[])
                def rebuild():
                    if not getattr(world,"empty_after_rebuild",False):
                        self.Geometry.GeometrySets=[self.Body]
                self.RootFeature=SimpleNamespace(create=lambda *args:SimpleNamespace(Geometry=geometry,rebuild=rebuild))
            @property
            def Visible(self):
                return self._visible
            @Visible.setter
            def Visible(self, value):
                events.append(("visible",self.Name,value))
                self._visible=value
            def update(self):
                events.append(("component",self.Name))
            def delete(self):
                events.append(("delete",self.Name))
                world.Components.remove(self)

        def createComponent(name=None):
            # Omitted name follows VC's documented auto-unique behavior.
            occupied={node.Name for node in world.Components}
            if name is not None and name in occupied:
                raise ValueError("Component name already exists")
            assigned=name or next(f"Component_{n}" for n in range(1,100) if f"Component_{n}" not in occupied)
            ref=Node(assigned)
            world.Components.append(ref)
            events.append(("sdk-create",assigned))
            return ref

        world.createComponent=createComponent
        owner=Node("ManualShelfGroup")
        keeper=Node("ManualCrate")
        world.Components.extend((owner,keeper))
        core=SimpleNamespace(vcComponent=Node,vcVector=SimpleNamespace(new=lambda *xyz:xyz))
        features=SimpleNamespace(vcFeatureType=SimpleNamespace(GEOMETRY=1))
        geometry=SimpleNamespace(vcGeometrySetType=SimpleNamespace(TRIANGLE_SET=1))
        h=VcHost(SimpleNamespace(WorldManager=SimpleNamespace(ActiveWorld=world)),core=core,
                 features=features,geometry=geometry)
        return h,world,Node,owner,keeper,events

    def test_repeated_same_role_uses_native_unique_names_and_both_meshes(self):
        h,w,_,owner,keeper,events=self.native()
        before=[(x,x.Parent,x.Visible,dict(x.Properties)) for x in w.Components]
        first=h.create(w,body("same-role-a"),(0,20,480))
        second=h.create(w,body("same-role-b",x=400),(400,20,480))
        self.assertNotEqual(first.Name,second.Name)
        self.assertIs(first.Parent,w)
        self.assertIs(second.Parent,w)
        for ref in (first,second):
            self.assertFalse(ref.Visible)
            self.assertEqual(len(ref.Body.points),8)
            self.assertEqual(len(ref.Body.triangles),12)
        self.assertEqual([(x,x.Parent,x.Visible,x.Properties) for x in (owner,keeper)],before)
        self.assertEqual(sum(event[0]=="sdk-create" for event in events),2)
        self.assertFalse(w.LayoutModified)
        h.mark_layout_modified(w)
        self.assertTrue(w.LayoutModified)

    def test_no_success_with_unbuilt_or_incomplete_node_geometry(self):
        from vc_plugin.placement import HostUnsupported
        h,w,node,owner,keeper,events=self.native()
        w.empty_after_rebuild=True
        row=body("mesh-probe")
        with self.assertRaisesRegex(HostUnsupported,"NATIVE_MESH_READBACK_FAILED"):
            h.create(w,row,(0,20,480))
        self.assertEqual(w.Components,[owner,keeper])
        w.empty_after_rebuild=False
        ref=h.create(w,row,(0,20,480))
        h.verify_shape(w,ref,row,(0,20,480))
        ref.Body.triangles[1]=ref.Body.triangles[0]
        with self.assertRaises(HostUnsupported):
            h.verify_shape(w,ref,row,(0,20,480))

    def test_nonroot_replacement_or_old_reparent_never_writes_or_cleans_unproven_handles(self):
        from vc_plugin.placement import HostUncertain
        for mode in ("returned_child_of_existing_group","drop_old_add_two","old_parent_changed"):
            with self.subTest(mode=mode):
                h,w,node,owner,keeper,events=self.native()
                before_live={x.Name:(x.Visible,dict(x.Properties)) for x in (owner,keeper)}
                fresh=[]

                def mutate(name=None):
                    ref=node("Attempt",owner if mode=="returned_child_of_existing_group" else w)
                    fresh.append(ref)
                    if mode=="returned_child_of_existing_group":
                        owner.Children.append(ref)
                    elif mode=="drop_old_add_two":
                        w.Components.remove(keeper)
                        extra=node("UnexpectedExtra")
                        fresh.append(extra)
                        w.Components.append(extra)
                    else:
                        keeper.Parent=owner
                        owner.Children.append(keeper)
                    w.Components.append(ref)
                    return ref

                w.createComponent=mutate
                with self.assertRaises(HostUncertain):
                    h.create(w,body("reject-"+mode),(0,20,480))
                self.assertEqual(len(w.Components),3,"no plugin cleanup of unproven handles")
                self.assertFalse(events,"plugin may not hide, delete or build a body on rejected evidence")
                self.assertTrue(all(x.Visible and not x.Body.points for x in fresh))
                self.assertEqual({x.Name:(x.Visible,x.Properties) for x in (owner,keeper)},before_live)
                self.assertIs(keeper.Parent,owner if mode=="old_parent_changed" else w)


if __name__=="__main__":
    unittest.main()
