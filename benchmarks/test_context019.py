"""Synthetic sidecar checks. Review evidence must never grant placement."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest

from vc_plugin.blueprint import Blueprint


class ContextReview(unittest.TestCase):
    def test_isolated_advice(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp)/"synthetic.json"
            bp = SimpleNamespace(path=path, _source={"sha256":"a"*64}, _groups={"G1":{}})
            row = dict(group="G1",label=1,score=.95,basis="nearby")
            data = dict(model="ContextNet-2",sha="a"*64,limited=False,scanned=0,
                        probes=1,evaluated=0,items=[],devices=[],reviews=[row])
            for changes in ({}, {"group":"unknown"}, {"basis":"bad"}, {"label":8},
                            {"score":1.2}, {"label":True}):
                data["reviews"] = [dict(row,**changes)]
                path.with_suffix(".semantic.json").write_text(json.dumps(data),"utf8")
                Blueprint.load_semantic(bp,True)
                self.assertEqual(bp.semantic is not None, not changes)
                self.assertEqual(bp._groups,{"G1":{}})
            Blueprint.load_semantic(bp,False)
            self.assertIsNone(bp.semantic)
