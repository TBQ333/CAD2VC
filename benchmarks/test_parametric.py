"""Compact contract checks, using no external drawings or catalog."""
import unittest
from types import SimpleNamespace
from vc_plugin import parametric as p
from vc_plugin.vc_host import _fit_property_value, _same_property_value, VcHost, HostUnsupported


class NativeControls(unittest.TestCase):
    def test_types(self):
        self.assertFalse(_same_property_value(True,1))
        self.assertTrue(_same_property_value(100,100.0000001))
        attr=SimpleNamespace(Value=20,StepValues=[10,20,30],MinValue=10,MaxValue=30)
        self.assertEqual(_fit_property_value(attr,24),20)
        self.assertRaises(HostUnsupported,_fit_property_value,attr,False)

    def test_template(self):
        spec=dict(role="roller",length=4300,width=650,height=720,pitch=125)
        self.assertEqual(p.controls(spec)["Advanced::RollerSpacing"],125)
        self.assertFalse(p.valid_spec(dict(spec,pitch=True)))
        self.assertFalse(p.valid_spec(dict(spec,properties={"Script":"x"})))
        self.assertFalse(p.valid_spec(dict(spec,width=float("nan"))))
        self.assertTrue(p.controls(dict(role="belt",length=4000,width=600,height=700))["ShowBelts"])

    def test_family(self):
        family=dict(widthMm=900,depthMm=1500,semanticClass="cart")
        self.assertEqual(p.candidates(family,())[0]["quarterTurn"],1)
        self.assertEqual(p.candidates(dict(family,semanticSource="conflict"),()),[])
        self.assertEqual(p.catalog(None),())
        self.assertEqual(p.catalog("missing-file.sqlite"),())
        self.assertEqual(p.shape_fit("cart","Carton","Resource Tools",800,1200,900,1400),0)
        self.assertEqual(p.shape_fit("cart","Cart","Resource Tools",950,1200,900,1400),0)

    def test_gantry(self):
        feet=p.gudel_footings((100,200,0),0,6000)
        self.assertEqual(len(feet),3)
        self.assertAlmostEqual(feet[-1][0]-feet[0][0],6000)
        travel,_=p.gudel_mount((0,0,0),90,6000,3000,(0,9000))
        self.assertEqual(travel,4396)

    def test_rebuild_must_preserve_setpoint(self):
        entry=SimpleNamespace(Value=100.,StepValues=[])
        ref=SimpleNamespace(Properties={"Length":entry},rebuild=lambda:setattr(entry,"Value",0.),update=lambda:None)
        host=SimpleNamespace(_check=lambda w:None,contains=lambda w,r:True,_root=lambda w,r:True,
                             properties_match=VcHost.properties_match)
        self.assertRaises(HostUnsupported,VcHost.apply_properties,host,None,ref,{"Length":120.})
