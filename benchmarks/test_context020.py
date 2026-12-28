import unittest
from benchmarks.review_compare import classify, summarize
from vc_plugin.blueprint import review_advice


class EvidenceTests(unittest.TestCase):
    def test_explicit_role_is_not_a_probability(self):
        row = dict(label=6, score=.999, role="symbol", why="object")
        self.assertEqual(classify(row, raw=True), "设备")
        self.assertEqual(classify(row), "干扰或非目标")
        self.assertNotIn("%", review_advice(row))
        self.assertEqual(classify(dict(row,role="hold")), "")
        self.assertEqual(classify(dict(row,role="track")), "设备")
        self.assertRaises(ValueError, classify, dict(row,role="invalid"))

    def test_fixed_denominator(self):
        rows = [{"图证初标":a,"抽样层":b,"result":c} for a,b,c in [
            ("墙体","墙","墙体"), ("设备","设备",""), ("围栏","围栏","墙体"),
            ("待定","墙","墙体"), ("围栏","另取对照","围栏")]]
        self.assertEqual(summarize(rows, "result"), (3,2,1))
