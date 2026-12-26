"""The secondary engine is advisory. No data from it enters the scene contract."""
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
import json
from vc_plugin.blueprint import Blueprint, ContractError


class SemanticReview(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.bp = object.__new__(Blueprint)
        self.bp.path = Path(tmp.name) / "blueprint.v1.json"
        self.bp._source = {"sha256":"a"*64}
        self.bp._groups = {"G1":{}}
        self.file = self.bp.path.with_suffix(".semantic.json")
        self.row = dict(group="G1", reason="outline", label=0, score=.94)
        self.data = dict(sha="a"*64, model="StrokeNet-1", scanned=7, limited=False, items=[self.row])

    def load(self, data):
        self.file.write_text(json.dumps(data), encoding="utf-8")
        self.bp.load_semantic(True)
        return self.bp.semantic

    def test_disabled_and_missing(self):
        self.bp.load_semantic(True)
        self.assertIsNone(self.bp.semantic)
        self.assertEqual(self.load(self.data), self.data)
        self.bp.load_semantic(False)
        self.assertTrue(self.bp.ai_disabled)
        self.assertIsNone(self.bp.semantic)

    def test_invalid_reports_stay_advisory(self):
        for change in (dict(sha="b"*64), dict(items=[self.row]*49), dict(scanned=-1),
                       dict(items=[dict(self.row, score=float("nan"))]),
                       dict(items=[dict(self.row, group="unbound")]),
                       dict(items=[dict(self.row, label=-1)])):
            self.assertIsNone(self.load(dict(self.data, **change)))
        self.assertEqual(self.bp.groups, {"G1":{}})

    def test_advisory_cannot_choose_a_file(self):
        self.row["path"] = "../outside.svg"
        self.load(self.data)
        target=self.file.parent/"slices"/("a"*12+"-AI1.svg")
        target.parent.mkdir()
        target.write_text('<svg xmlns="http://www.w3.org/2000/svg" viewBox="-7500 -7500 15000 15000"/>')
        self.assertEqual(self.bp.semantic_slice(0),target)
        target.write_text('<svg><script/></svg>')
        with self.assertRaises(ContractError):
            self.bp.semantic_slice(0)
