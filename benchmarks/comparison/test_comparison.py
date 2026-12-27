"""Synthetic regression for the independent blueprint comparator."""
from copy import deepcopy
import unittest

from .compare_layouts import compare


class Compare(unittest.TestCase):
    def test_delta(self):
        data=dict(source={"sha256":"a"*64},units="mm",columns=[],openings=[],equipment=[],fences=[],
                  groups=[],candidateReview=[],assembly3d={"clashes":[],"apertureIntrusions":[]},
                  walls=[dict(id="W1",sourceIds=["a","b"],startMm=[0,0],status="VERIFIED")])
        other=deepcopy(data)
        other["walls"][0].update(id="W9",sourceIds=["b","a"])
        self.assertEqual(compare(data,other)["walls"]["unchanged"],1)
        other["walls"][0]["startMm"][0]+=1
        self.assertEqual(compare(data,other)["walls"]["changed"],1)
        other["walls"].clear()
        self.assertEqual(compare(data,other)["walls"]["missing"],1)
        other["source"]["sha256"]="b"*64
        with self.assertRaises(ValueError):
            compare(data,other)
