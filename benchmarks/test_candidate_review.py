"""Synthetic diagnostics only. No external drawings or catalog files."""
import json
from pathlib import Path
from types import SimpleNamespace
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from test_review import panel, receipt, load, ContractError


def model():
    raw=receipt()
    raw["groups"].append(dict(id="G3",kind="equipment_family",status="RED_UNRESOLVED",
                              label="pending",memberCount=0,evidence=["LOW_INFORMATION"]))
    raw["candidateReview"]=[dict(groupId="G3",positionMm=[-10,25],sources=2,matched=2,
                                 owners=["E10","E11"],cause="exact_match_unresolved")]
    return raw


class ReviewLedger(unittest.TestCase):
    def test_reconcile(self):
        bp=load(model())
        for live, expected in [(set(),"关联方案未摆"),({"E10"},"部分位置已摆"),
                               ({"E10","E11"},"全组位置已摆，型号待核"),(set(),"关联方案未摆")]:
            row=bp.candidate_report(live)[0]
            self.assertEqual(row[0],"X-1 Y0")
            self.assertEqual(row[4],expected)
        with self.assertRaises(ContractError):
            bp.authorize_group("G3")

    def test_tampering(self):
        for edit in (dict(owners=["E77"]),dict(matched=3),dict(cause="=1"),dict(groupId="G1")):
            raw=model()
            raw["candidateReview"][0].update(edit)
            with self.assertRaises(ContractError):
                load(raw)
        for n in (0,2):
            raw=model()
            raw["candidateReview"]*=n
            with self.assertRaises(ContractError):
                load(raw)

    def test_user_review(self):
        with TemporaryDirectory() as tmp:
            p=object.__new__(panel.Panel)
            p._workspace=lambda:Path(tmp)
            p._safe=Path
            p._set=lambda k,v:None
            p._err=ContractError
            p.session=SimpleNamespace(blueprint=load(model()),_ready=lambda:None,
                        placement=SimpleNamespace(verified_owners=set))
            for choice in ("遗漏","干扰","已核实","重开"):
                p.value=lambda k:"G3" if k=="issue" else choice
                self.assertEqual(p._candidate_review(True),1)
                data=json.loads(next(Path(tmp).glob("*.json")).read_bytes())
                self.assertEqual(data,{} if choice=="重开" else {"G3":choice})
            other=model()
            other["source"]["sha256"]="a"*64
            self.assertNotEqual(p.session.blueprint.review_key(),load(other).review_key())

    def test_failed_mapping_save(self):
        with TemporaryDirectory() as tmp:
            p=object.__new__(panel.Panel)
            p._workspace=lambda:Path(tmp)
            p._safe=Path
            p._err=ContractError
            p._families={"G1":{"signature":"1"*64}}
            p.session=SimpleNamespace(choices={"G1":"U1"},custom={"G1":{"turn":1}},_ready=lambda:None)
            p._custom_file().write_text('{"test":1}',encoding="ascii")
            real=panel.os.replace
            def locked(old,new):
                if new.name=="equipment-choices.v1.json":raise PermissionError()
                real(old,new)
            with patch.object(panel.os,"replace",locked),self.assertRaises(PermissionError):
                p._save_choices()
            self.assertEqual(p._custom_map(),{"test":1})
