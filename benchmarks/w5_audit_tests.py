"""Independent fail-closed ZIP and privacy audit regressions; never extracts bad ZIPs."""
from __future__ import annotations

import io
from pathlib import Path
import stat
import sys
import unittest
import zipfile


sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"tools"))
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


if __name__=="__main__":
    unittest.main()
