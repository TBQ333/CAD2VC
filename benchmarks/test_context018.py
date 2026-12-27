"""Synthetic local feedback, retraction and isolation checks."""
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from vc_plugin.blueprint import local_review_hints


class Feedback(unittest.TestCase):
    def test_local_history(self):
        with TemporaryDirectory() as tmp:
            home = Path(tmp)
            rows = [("area", "G"+str(i), "wall_partition", "unresolved", "待核",
                     0, 2, "", "", 123456, -123456) for i in range(6)]
            choices = {}
            def update(token="test", data=rows, labels=choices):
                return local_review_hints(home, Path, token, data, labels)
            for i in range(2):
                choices["G"+str(i)] = "遗漏"
            for _ in range(5):
                self.assertEqual(update(), {})
            choices["G2"] = "遗漏"
            self.assertIn("遗漏",update()["G3"])
            self.assertIn("遗漏",update("new",rows,{})["G0"])
            self.assertNotIn("123456",next(home.iterdir()).read_text())
            different = [list(row) for row in rows]
            for row in different:
                row[2]="equipment_family"
            self.assertEqual(update("other",different,{}),{})
            choices["G3"] = "干扰"
            self.assertEqual(update(),{})
            del choices["G2"]
            del choices["G3"]
            self.assertEqual(update(),{})
