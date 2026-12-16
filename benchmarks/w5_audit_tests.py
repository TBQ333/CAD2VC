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
