"""Independent fail-closed ZIP and privacy audit regressions; never extracts bad ZIPs."""
from __future__ import annotations

import io
import os
import tempfile
from types import SimpleNamespace
from unittest.mock import patch
from pathlib import Path
import stat
import sys
import unittest
import zipfile


sys.path.insert(0,str(Path(__file__).resolve().parent))
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"tools"))
import build_portable_packages as pack
from audit_packages import (AuditError,CATALOG,ENGINE,NOTICES,ROOT_FILES,RUNTIME_FILES,
                            _manifest_files,_parse_bundle,_text,audit_python,read_json,validated_entries)


def expected(edition):
    full=ROOT_FILES|RUNTIME_FILES|NOTICES|{ENGINE,"vc_plugin/icon_cad2vc.svg"}
    return full|{CATALOG} if edition=="Full" else full


def stored(names,mutate=None):
    stream=io.BytesIO()
    with zipfile.ZipFile(stream,"w") as z:
        for name in names:
            info=zipfile.ZipInfo(name)
            info.create_system=3
            info.external_attr=0o100644<<16
            if mutate:
                mutate(info)
            z.writestr(info,name.encode("utf-8"))
    return stream.getvalue()


class ArchiveAudit(unittest.TestCase):
    def test_both_exact_shapes_and_reject_lite_catalog(self):
        for edition in ("Lite","Full"):
            names=expected(edition)
            with zipfile.ZipFile(io.BytesIO(stored(sorted(names)))) as z:
                self.assertEqual(set(validated_entries(z,edition)),names)
                self.assertIsNone(z.testzip())
        with zipfile.ZipFile(io.BytesIO(stored(sorted(expected("Full"))))) as z:
            with self.assertRaisesRegex(AuditError,"UNAPPROVED_MEMBER"):
                validated_entries(z,"Lite")

    def test_bad_components_case_alias_or_unapproved_debug_never_get_extracted(self):
        for extra in ("../example.txt","x/../inside.txt",chr(92).join(("vc_plugin","side.py")),
                      "MANIFEST.JSON","vc_plugin/*.py","example.pdb","example.dll",
                      "example.dwg","example.dxf","example.vcmx","obj/restore.json",
                      "vc_plugin/__pycache__/anything.pyc"):
            with self.subTest(extra=extra):
                data=stored([*sorted(expected("Lite")),extra])
                with zipfile.ZipFile(io.BytesIO(data)) as z:
                    with self.assertRaisesRegex(AuditError,"NONCANONICAL_MEMBER|DUPLICATE_MEMBER|UNAPPROVED_MEMBER"):
                        validated_entries(z,"Lite")

    def test_symlink_or_reparse_entry_rejected_even_with_approved_member_name(self):
        for attr in (stat.S_IFLNK<<16,0o100644<<16|0x400):
            def mutate(info):
                if info.filename=="manifest.json":
                    info.external_attr=attr
            with zipfile.ZipFile(io.BytesIO(stored(sorted(expected("Lite")),mutate))) as z:
                with self.assertRaisesRegex(AuditError,"NONREGULAR_MEMBER"):
                    validated_entries(z,"Lite")

    def test_crc_error_and_forged_or_duplicate_manifest_metadata(self):
        zbytes=stored(sorted(expected("Lite")))
        before=zbytes.index(b"manifest.json")
        # Local name bytes are followed by a same-length stored copy.
        corrupted=bytearray(zbytes)
        corrupted[before+len(b"manifest.json")]^=1
        with zipfile.ZipFile(io.BytesIO(corrupted)) as z:
            self.assertEqual(z.testzip(),"manifest.json")
        with zipfile.ZipFile(io.BytesIO(zbytes)) as z:
            members=validated_entries(z,"Lite")
            with self.assertRaisesRegex(AuditError,"INCOMPLETE_MEMBER_HASH_TABLE"):
                _manifest_files({"files":[]},members)
            with self.assertRaisesRegex(AuditError,"UNAPPROVED_MEMBER_HASH_ROW"):
                _manifest_files({"files":[{"path":"elsewhere.txt","bytes":12,"sha256":"0"*64}]},members)
        for raw in (b'{"edition":"Full","edition":"Lite"}',b'{"bytes":NaN}'):
            with self.assertRaises(AuditError):
                read_json(raw,"SYNTHETIC")

    def test_static_rejects_absolute_paths_or_dangerous_runtime_deps(self):
        self.assertIn("https://",_text(b"See https://www.example.test/a for the manual.","README_INSTALL.md"))
        for text in ("Q:"+chr(92)+"Example"+chr(92)+"Draft","U:/example/file",
                     chr(92)*2+"host"+chr(92)+"share","file://host/share","/home/example/file"):
            with self.assertRaisesRegex(AuditError,"PRIVATE_PATH_IN_TEXT"):
                _text(text.encode(),"README_INSTALL.md")
        for source in ("import tkinter","import numpy","host.OnRender = None",
                       "from importlib import import_module\nimport_module('pytest')",
                       "__import__('unknown')"):
            with self.subTest(source=source), self.assertRaises(AuditError):
                audit_python(source,"sample.py")
        self.assertEqual(audit_python("import vcCore\nfrom pathlib import Path","sample.py"),2)

    def test_packaged_apphost_must_actually_have_pe_and_embedded_runtime(self):
        with zipfile.ZipFile(io.BytesIO(stored(sorted(expected("Lite"))))) as z:
            with self.assertRaisesRegex(AuditError,"ENGINE_DOS_HEADER"):
                _parse_bundle(z)



class ReleaseGate(unittest.TestCase):
    def test_selftest_denominators_are_exact(self):
        from w5_eval import checked_counts
        old=b"PASS total=63\r\n"
        count=pack.expected_counts("f"*64)["topologySelftestCount"]
        new=f"PASS topology={count} hotEdges=2100 ms=26 peakBytes=72151040\nPASS total=68\n".encode()
        self.assertEqual(checked_counts(pack.W5_ENGINE,old)["engineSelftestCount"],63)
        self.assertEqual(checked_counts("f"*64,new)["topologySelftestCount"],count)
        for stdout in (old,new+new,new.replace(b"68",b"680"),new.replace(f"topology={count}".encode(),b"topology=12"),
                       b"PASS total=68"):
            with self.assertRaises(AuditError):
                checked_counts("f"*64,stdout)
        with self.assertRaises(AuditError):
            checked_counts(pack.W5_ENGINE,new)

    def test_007_engine_gate_requires_all_frozen_denominators(self):
        from w5_eval import checked_counts
        old=b"PASS topology=21 hotEdges=2100 ms=26 peakBytes=72151040\nPASS total=68\n"
        signed=old+b"PASS cad007=20\n"
        digest="f"*64
        self.assertEqual(checked_counts(digest,signed,"007"),{
            "engineSelftestCount":68,"topologySelftestCount":21,"cad007SelftestCount":20})
        for data in (old,signed+signed,signed.replace(b"cad007=20",b"cad007=18"),signed.replace(b"cad007=20",b"cad007=200"),
                     signed.replace(b"topology=21",b"topology=20"),signed.replace(b"total=68",b"total=69")):
            with self.assertRaises(ValueError):
                checked_counts(digest,data,"007")
        with self.assertRaises(ValueError):
            checked_counts(pack.W5_ENGINE,b"PASS total=63\n","007")
        with self.assertRaises(ValueError):
            checked_counts(digest,signed,"006")
        self.assertEqual(checked_counts(digest,old,"006")["engineSelftestCount"],68)

    def test_profile_paths_and_stage_receipt_cannot_be_mixed(self):
        with tempfile.TemporaryDirectory() as tmp,patch.object(pack,"ROOT",Path(tmp)), \
                patch.object(pack,"source_cohort",return_value="d"*64):
            home=Path(tmp)/"benchmarks"/"out"
            home.mkdir(parents=True)
            s=pack.out_dir("proof","stage","007")
            self.assertEqual(s,home/"cad2vc-007-stage-proof")
            self.assertEqual(pack.out_dir("proof","qa","007"),home/"cad2vc-007-qa-proof")
            self.assertEqual(pack.out_dir("proof","backup","007"),home/"cad2vc-007-backup")
            self.assertEqual(pack.out_dir("proof","backup","006"),home/"cad2vc-006-backup-proof")
            self.assertFalse(pack.out_dir("proof","backup","007").exists())
            s.mkdir()
            m=s/"PACKAGES_MANIFEST.json"
            m.write_bytes(pack.jbytes(dict(releaseProfile="007",engineSha256="a"*64,sourceCohortSha256="d"*64)))
            self.assertEqual(pack.stage_cohort(s,"a"*64,"007"),"d"*64)
            with self.assertRaisesRegex(ValueError,"candidate differs"):
                pack.stage_cohort(s,"a"*64,"006")
            with self.assertRaisesRegex(ValueError,"candidate differs"):
                pack.stage_cohort(s,"b"*64,"007")

    def test_008_release_preserves_prior_exact_gates_and_requires_new_counter(self):
        from w5_eval import checked_counts
        old=b"PASS topology=21 hotEdges=2100 ms=26 peakBytes=72151040\nPASS total=68\nPASS cad007=20\n"
        new=old+b"PASS cad008=52\n"
        digest="f"*64
        self.assertEqual(checked_counts(digest,new,"008"),{
            "engineSelftestCount":68,"topologySelftestCount":21,
            "cad007SelftestCount":20,"cad008SelftestCount":52})
        for raw in (old,new+new,new.replace(b"cad008=52",b"cad008=520"),new.replace(b"cad008=52",b"cad008=31"),
                    new.replace(b"cad007=20",b"cad007=19"),new.replace(b"topology=21",b"topology=20"),
                    new.replace(b"total=68",b"total=69")):
            with self.assertRaises(ValueError):
                checked_counts(digest,raw,"008")
        for previous in ("006","007"):
            with self.assertRaises(ValueError):
                checked_counts(digest,new,previous)
        self.assertEqual(checked_counts(digest,old,"007")["cad007SelftestCount"],20)
        with self.assertRaises(ValueError):
            checked_counts(pack.W5_ENGINE,b"PASS total=63\n","008")

    def test_009_rejects_missing_or_repeated_release_checks(self):
        from w5_eval import checked_counts
        old=b"PASS topology=21\nPASS total=68\nPASS cad007=20\nPASS cad008=52\n"
        current=old+b"PASS cad009=679\n"
        digest="e"*64
        self.assertEqual(checked_counts(digest,current,"009")["cad009SelftestCount"],679)
        for bad in [old,current.replace(b"679",b"678"),current.replace(b"679",b"567"),current.replace(b"679",b"255"),current.replace(b"679",b"215"),current.replace(b"679",b"143"),
                    current.replace(b"679",b"104"),current+b"PASS cad009=679\n",
                    current.replace(b"cad008=52",b"cad008=51")]:
            with self.assertRaises(ValueError):
                checked_counts(digest,bad,"009")
        with self.assertRaises(ValueError):
            checked_counts(digest,current,"008")

    def test_dual_engine_requires_worker_checks(self):
        from w5_eval import checked_counts
        data=b"PASS topology=21\nPASS total=68\nPASS cad007=20\nPASS cad008=52\nPASS cad009=679\nPASS cad010=360\n"
        digest="f"*64
        self.assertEqual(checked_counts(digest,data+b"PASS cad011=16\n","011")["cad011SelftestCount"],16)
        for count in [b"",b"PASS cad011=15\n",b"PASS cad011=16\n"*2]:
            with self.assertRaises(ValueError):
                checked_counts(digest,data+count,"011")
        prior=data+b"PASS cad011=16\n"
        self.assertEqual(checked_counts(digest,prior+b"PASS cad012=86\n","012")["cad012SelftestCount"],86)
        for bad in [b"",b"PASS cad012=85\n",b"PASS cad012=86\n"*2]:
            with self.assertRaises(ValueError):
                checked_counts(digest,prior+bad,"012")
        lane=prior+b"PASS cad012=86\n"
        self.assertEqual(checked_counts(digest,lane+b"PASS cad013=136\n","013")["cad013SelftestCount"],136)
        for bad in [b"",b"PASS cad013=135\n",b"PASS cad013=136\n"*2]:
            with self.assertRaises(ValueError):
                checked_counts(digest,lane+bad,"013")
        final=lane+b"PASS cad013=136\n"
        self.assertEqual(checked_counts(digest,final+b"PASS cad014=56\n","014")["cad014SelftestCount"],56)
        for bad in [b"",b"PASS cad014=55\n",b"PASS cad014=56\n"*2]:
            with self.assertRaises(ValueError):
                checked_counts(digest,final+bad,"014")
        latest=final+b"PASS cad014=56\n"
        self.assertEqual(checked_counts(digest,latest+b"PASS cad015=69\n","015")["cad015SelftestCount"],69)
        for bad in [b"",b"PASS cad015=68\n",b"PASS cad015=69\n"*2]:
            with self.assertRaises(ValueError):
                checked_counts(digest,latest+bad,"015")

    def test_perimeter_release_requires_new_and_previous_checks(self):
        from w5_eval import checked_counts
        data=b"PASS topology=21\nPASS total=68\nPASS cad007=20\nPASS cad008=52\nPASS cad009=679\n"
        previous=data
        data+=b"PASS cad010=360\n"
        digest="f"*64
        self.assertEqual(checked_counts(digest,data,"010")["cad010SelftestCount"],360)
        for bad in [previous,data.replace(b"679",b"678"),data.replace(b"360",b"359"),data+b"PASS cad010=360\n"]:
            with self.assertRaises(ValueError):
                checked_counts(digest,bad,"010")
        with self.assertRaises(ValueError):
            checked_counts(digest,data,"009")

    def test_isolated_008_paths_and_missing_wrong_profile_receipt(self):
        with tempfile.TemporaryDirectory() as tmp,patch.object(pack,"ROOT",Path(tmp)), \
                patch.object(pack,"source_cohort",return_value="d"*64):
            home=Path(tmp)/"benchmarks"/"out"
            home.mkdir(parents=True)
            stage=pack.out_dir("r1","stage","008")
            self.assertEqual(stage,home/"cad2vc-008-stage-r1")
            self.assertEqual(pack.out_dir("r1","qa","008"),home/"cad2vc-008-qa-r1")
            self.assertEqual(pack.out_dir("r1","backup","008"),home/"cad2vc-008-backup")
            self.assertEqual(pack.out_dir("different","backup","008"),home/"cad2vc-008-backup")
            stage.mkdir()
            receipt=stage/"PACKAGES_MANIFEST.json"
            for other in ("006","007"):
                receipt.write_bytes(pack.jbytes(dict(releaseProfile=other,engineSha256="a"*64,sourceCohortSha256="d"*64)))
                with self.assertRaises(ValueError):
                    pack.stage_cohort(stage,"a"*64,"008")
            receipt.write_bytes(pack.jbytes(dict(releaseProfile="008",engineSha256="a"*64,sourceCohortSha256="d"*64)))
            self.assertEqual(pack.stage_cohort(stage,"a"*64,"008"),"d"*64)

    def test_008_native_receipt_pins_case_roles_and_rollback_ownership(self):
        import copy
        with tempfile.TemporaryDirectory() as tmp:
            qa=Path(tmp)
            f=qa/"native-receipt.json"
            engine,cohort="a"*64,"b"*64
            full,manifest="c"*64,"d"*64
            commit,tree="1"*40,"2"*40
            owner_input,synthetic_input="5"*64,"6"*64
            static={"manifestSha256":manifest,"packages":[{"vcVersion":"5.2","edition":"Full","sha256":full}]}
            case=dict(inputSha256=synthetic_input,outcome="PASS",geometryVerified=True,
                      placed=dict(walls=160,columns=121,fences=6,openings=0,equipment=0),
                      timingsMs=dict(analysis=22000,index=0,placement=500,total=22500),
                      assetIndex=dict(requested=0,opened=0),equipmentOutcome="ABSTAINED_NO_CERTIFIED_ASSET",
                      physical=dict(rightHanded=True,checkedInNativeWorld=True,collisionPairs=0,
                                    openingIntrusions=0,unverifiedPlacements=0,unexpectedPlacements=0),
                      clear=dict(managedBefore=287,managedAfter=0,managedRemoved=287,rollbackRequired=False,
                                 originalsBeforeSha256="7"*64,originalsAfterSha256="7"*64,originalMarkerUnchanged=True,
                                 originalMarkerIndependent=True,originalMarkerBeforeSha256="8"*64,
                                 originalMarkerAfterSha256="8"*64))
            pins=dict(schema="cad2vc-native-receipt.v1",releaseProfile="008",result="PASS",
                      engineSha256=engine,sourceCohortSha256=cohort,manifestSha256=manifest,vc52FullSha256=full,
                      testedCommit=commit,testedTree=tree,nativeInstalled=True,independentReview=True,
                      nativeVersion="5.2.0.123")
            receipt={**pins,"cases":{"synthetic":case,"authorizedReal":{**copy.deepcopy(case),"inputSha256":owner_input}}}
            args=SimpleNamespace(tested_commit=commit,tested_tree=tree,real_input_sha=owner_input,
                                 synthetic_input_sha=synthetic_input,native_report_sha="9"*64)
            summary_paths={"synthetic":"native-synthetic-summary.json","authorizedReal":"native-authorized-real-summary.json"}

            def emit(z,summary_overrides=None):
                native=z["cases"]
                for name,case_ in native.items():
                    bound={k:v for k,v in z.items() if k!="cases"}
                    bound.update(schema="cad2vc-native-case-summary.v1",caseId=name,
                                 case={k:v for k,v in case_.items() if k!="localEvidenceSha256"})
                    if summary_overrides:
                        bound.update(summary_overrides)
                    data=pack.jbytes(bound)
                    (qa/summary_paths[name]).write_bytes(data)
                    case_["localEvidenceSha256"]=pack.sha(data)
                raw=pack.jbytes(z)
                f.write_bytes(raw)
                args.native_report_sha=pack.sha(raw)

            with patch.object(pack,"_verify_git_cohort") as verify_git:
                with self.assertRaises(FileNotFoundError):
                    pack.verify_native(qa,args,static,engine,cohort)
                candidate=copy.deepcopy(receipt)
                emit(candidate)
                saved=args.native_report_sha
                args.native_report_sha="9"*64
                with self.assertRaisesRegex(ValueError,"native receipt digest"):
                    pack.verify_native(qa,args,static,engine,cohort)
                args.native_report_sha=saved
                pack.verify_native(qa,args,static,engine,cohort)
                verify_git.assert_called_once_with(commit,tree)
                verify_git.reset_mock()
                summary=qa/summary_paths["authorizedReal"]
                original=summary.read_bytes()
                summary.unlink()
                with self.assertRaises(FileNotFoundError):
                    pack.verify_native(qa,args,static,engine,cohort)
                summary.write_bytes(original+b" ")
                with self.assertRaisesRegex(ValueError,"native summary digest"):
                    pack.verify_native(qa,args,static,engine,cohort)
                candidate["cases"]["authorizedReal"]["localEvidenceSha256"]=candidate["cases"]["synthetic"]["localEvidenceSha256"]
                raw=pack.jbytes(candidate)
                f.write_bytes(raw)
                args.native_report_sha=pack.sha(raw)
                with self.assertRaisesRegex(ValueError,"reused the same summary"):
                    pack.verify_native(qa,args,static,engine,cohort)
                emit(copy.deepcopy(receipt),{"releaseProfile":"007"})
                with self.assertRaisesRegex(ValueError,"native summary candidate or case mismatch"):
                    pack.verify_native(qa,args,static,engine,cohort)
                for tamper in (
                    lambda z:z.update(vc52FullSha256="f"*64),
                    lambda z:z.update(testedTree="f"*40),
                    lambda z:z.update(independentReview=False),
                    lambda z:z.update(nativeVersion="5.1.0"),
                    lambda z:z["cases"]["authorizedReal"].update(inputSha256="f"*64),
                    lambda z:z["cases"]["synthetic"].update(inputSha256="f"*64),
                    lambda z:z["cases"]["authorizedReal"]["placed"].update(fences=0),
                    lambda z:z["cases"]["authorizedReal"]["placed"].update(columns=0),
                    lambda z:z["cases"]["synthetic"].update(equipmentOutcome="VERIFIED"),
                    lambda z:z["cases"]["synthetic"]["clear"].update(managedAfter=1),
                    lambda z:z["cases"]["synthetic"]["clear"].update(originalsAfterSha256="f"*64),
                    lambda z:z["cases"]["synthetic"]["clear"].update(originalMarkerAfterSha256="f"*64),
                    lambda z:z["cases"]["synthetic"]["clear"].update(originalMarkerIndependent=False),
                    lambda z:z["cases"]["synthetic"]["clear"].update(rollbackRequired=True),
                    lambda z:z["cases"]["synthetic"]["physical"].update(collisionPairs=1),
                    lambda z:z["cases"]["synthetic"]["physical"].update(openingIntrusions=1),
                    lambda z:z["cases"]["synthetic"]["physical"].update(unverifiedPlacements=1),
                    lambda z:z["cases"]["synthetic"]["timingsMs"].update(index=1),
                    lambda z:z["cases"]["synthetic"]["timingsMs"].update(total=22100),
                ):
                    candidate=copy.deepcopy(receipt)
                    tamper(candidate)
                    emit(candidate)
                    with self.assertRaises(ValueError):
                        pack.verify_native(qa,args,static,engine,cohort)
                verify_git.assert_not_called()


    def test_reject_paths_before_touching_output(self):
        for tag in ("", "..", "a/../x","x:y","a\\b",".","b ","a"*33):
            with self.assertRaises(ValueError):
                pack.out_dir(tag,"stage")

    @staticmethod
    def case_payload(v,e,py,engine):
        cases=[]
        full=e=="Full"
        for (label,mode),(n,match,digest) in pack.W5_TRUTH.items():
            placement=dict(created=n,clearedManaged=n,originalsPreserved=2,autoAllowed=bool(n),clearIdempotent=True)
            if not n:
                placement["blockedOrNoOp"]=True
            if (label,mode)==("w3-equipment-pose-gates","fixture"):
                placement.update(assetInstances=6,catalogLoads=1,catalogClones=5,roles={"equipment":6})
            spawn=dict(selfContainedApphost=True,isolatedProcessEnv=True,explicitCatalog=mode=="fixture",
                       argContainsCatalog=full or mode=="fixture")
            cases.append(dict(case=label,catalogMode=mode,sourceSha256=digest,matchedFrozenTruth=match,
                              mockPlacement=placement,spawnProof=spawn,svg15m=1))
        return dict(scope="ISOLATED_INSTALLED_PACKAGE_HEADLESS",vcVersion=v,edition=e,pythonRuntime=py,
                    status="PASS",caseCount=10,cases=cases,engineSha256=engine,
                    nativeVcGui="NOT_RUN",nativeVcmxMeshes="NOT_RUN",networkBlocking="NOT_ENFORCED",
                    catalog=(dict(count=4311,mode="SQLITE_IMMUTABLE_READ_ONLY",sha256=pack.DB_SHA) if full else
                             dict(count=0,mode="NO_CATALOG",sha256=None)),
                    clearedManagedCount=117,svg15mCount=10)

    def test_signed_case_matrix_and_native_boundaries(self):
        key=("5.2","Full","3.14.7")
        engine="a"*64
        for alter in (
            lambda p:p.update(cases=[{}]*10),
            lambda p:p["cases"].__setitem__(0,p["cases"][1]),
            lambda p:p["cases"][0].update(sourceSha256="f"*64),
            lambda p:p["cases"][0]["mockPlacement"].update(created=9),
            lambda p:p["cases"][0]["mockPlacement"].update(clearedManaged=0),
            lambda p:p["cases"][0]["mockPlacement"].update(originalsPreserved=1),
            lambda p:p["cases"][0]["spawnProof"].update(isolatedProcessEnv=False),
            lambda p:p.update(nativeVcGui="PASS"),
            lambda p:p.update(engineSha256="f"*64),
        ):
            payload=self.case_payload(*key,engine)
            self.assertEqual(pack.verify_case(payload,key,engine),(117,4311))
            alter(payload)
            with self.assertRaises(ValueError):
                pack.verify_case(payload,key,engine)
        key=("5.1","Lite","3.11.6")
        self.assertEqual(pack.verify_case(self.case_payload(*key,engine),key,engine),(117,0))

    @unittest.skipUnless(os.name=="nt","Windows release switch")
    def test_windows_set_switch_and_rollback(self):
        def seed(folder,byte):
            folder.mkdir()
            rows=[]
            for v,e in pack.VERSION_EDITION:
                n=f"CAD2VC-VC{v}-{e}-Portable.zip"
                (folder/n).write_bytes(byte)
                rows.append(dict(name=n,vcVersion=v,edition=e,bytes=len(byte),sha256=pack.sha(byte)))
            m=pack.jbytes(dict(schema="cad2vc-packages.v1",packages=rows))
            (folder/"PACKAGES_MANIFEST.json").write_bytes(m)
            return pack.sha(m)

        with tempfile.TemporaryDirectory() as tmp,patch.object(pack,"ROOT",Path(tmp)):
            (pack.ROOT/"benchmarks"/"out").mkdir(parents=True)
            old=pack.ROOT/"dist"
            stage,backup,qa=(pack.out_dir("test",k) for k in ("stage","backup","qa"))
            args=SimpleNamespace(promote="test",previous_sha=seed(old,b"A"),manifest_sha=seed(stage,b"B"),
                                 engine_sha="a"*64)
            static={"manifestSha256":args.manifest_sha}
            qa.mkdir()
            def emit(name,data):
                raw=pack.jbytes(data)
                (qa/name).write_bytes(raw)
                return pack.sha(raw)
            rows=[]
            cohort="d"*64
            for v,e in pack.VERSION_EDITION:
                for py in ("3.11.6","3.14.7"):
                    payload=self.case_payload(v,e,py,args.engine_sha)
                    standalone={**pack.expected_counts(args.engine_sha),"hostTraceChecked":True,
                                "internalEmbeddedHostPolicy":True,"internalFxr":True,
                                "remoteDotnetRootOrSharedFrameworkUsed":False}
                    rows.append(dict(target=v,edition=e,python=py,cases=10,standaloneExe=standalone,
                                     clearedManaged=117,catalogRows=payload["catalog"]["count"],eachAssetModelMockOnly=True,
                                     evidenceSha256=emit(f"{v}-{e}-{py}.json",payload)))
            report=dict(schema="cad2vc-release-runtime-audit.v1",audit="PASS",manifestSha256=args.manifest_sha,
                        engineSha256=args.engine_sha,sourceCohortSha256=cohort,staticSha256=emit("static.json",static),
                        actualFourInstalls=4,testedTargetRuntimes=8,results=rows,outOfCheckout=True,charsetAndSpaces=True,
                        installedCatalogModified=False,externalCatalogSourceReadInThisHarness=False,networkDenyEnforced=False,
                        networkDownloadsRequested=0,installerSafety=pack.W5_INSTALLER,fixtureAuthority=pack.W5_REFERENCE,
                        nativeVcGui="NOT_RUN",nativeVcmxMesh="NOT_RUN",privateDwg="NOT_RUN",ai="NOT_RUN")
            args.report_sha=emit("report.json",report)
            rename=os.rename
            def deny_new(src,dst):
                if src==stage:
                    raise PermissionError("injected")
                rename(src,dst)
            # Only external archive/checkout checks are mocked here: real paths,
            # real byte hashes, report binding, Windows renames and fault injection.
            with patch.object(pack,"audit_dist",return_value=static),patch.object(pack,"verify_sources"), \
                 patch.object(pack,"stage_cohort",return_value=cohort),patch.object(pack,"source_cohort",return_value=cohort):
                with self.assertRaisesRegex(ValueError,"evidence hash mismatch"):
                    pack.verify_exercise(qa,"0"*64,static,args.engine_sha,cohort)
                with self.assertRaisesRegex(ValueError,"unproven release cohort"):
                    pack.verify_exercise(qa,args.report_sha,static,"0"*64,cohort)
                with self.assertRaisesRegex(ValueError,"unproven release cohort"):
                    pack.verify_exercise(qa,args.report_sha,static,args.engine_sha,"0"*64)
                with self.assertRaisesRegex(ValueError,"missing runtime"):
                    short=emit("report.json",{**report,"results":rows[:-1]})
                    pack.verify_exercise(qa,short,static,args.engine_sha,cohort)
                with self.assertRaisesRegex(ValueError,"runtime matrix mismatch"):
                    dupe=emit("report.json",{**report,"results":[*rows[:-1],rows[0]]})
                    pack.verify_exercise(qa,dupe,static,args.engine_sha,cohort)
                self.assertEqual(args.report_sha,emit("report.json",report))
                extra=old/"personal.txt"
                extra.write_bytes(b"mine")
                with self.assertRaisesRegex(ValueError,"unexpected release file set"):
                    pack.promote(args)
                self.assertEqual(extra.read_bytes(),b"mine")
                extra.unlink()
                archive=next(stage.glob("*.zip"))
                archive.write_bytes(b"X")
                with self.assertRaisesRegex(ValueError,"release archive changed"):
                    pack.promote(args)
                archive.write_bytes(b"B")
                with patch.object(pack.os,"rename",side_effect=deny_new),self.assertRaises(PermissionError):
                    pack.promote(args)
                pack.verified_set(old,args.previous_sha)
                pack.verified_set(stage,args.manifest_sha)
                self.assertFalse(backup.exists())
                self.assertEqual(len(pack.promote(args)),4)
                pack.verified_set(old,args.manifest_sha)
                pack.verified_set(backup,args.previous_sha)
                with self.assertRaisesRegex(ValueError,"backup already exists"):
                    pack.promote(args)


if __name__=="__main__":
    unittest.main()
