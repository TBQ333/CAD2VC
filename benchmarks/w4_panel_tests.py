"""Independent panel API integration with mocked native UI and actual C# input."""
from contextlib import contextmanager
import hashlib
import importlib
import json
import os
from pathlib import Path
import sys
import tempfile
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from w4_tests import BUILD_MESH, CE, HU, OUT, REPO, SOURCE, stage_receipt
from w4_mock import MockHost, MockTimer, MockHud


class NativePanelBoundary(unittest.TestCase):
    @contextmanager
    def panel(self, run_dir):
        from vc_plugin import scheduler, session, vc_host, winui
        from vc_plugin.engine_runner import EngineJob
        host=MockHost(BUILD_MESH,HU)
        timer,hud=MockTimer(),MockHud()
        jobs=[]

        def actual_job(drawing, workspace, package, database=None, **kwargs):
            # This benchmark does not install a package, so give the real
            # supervisor the frozen Release apphost at its approved path.
            exe=REPO/"engine"/"bin"/"Release"/"net8.0"/"CAD2VC.exe"
            job=EngineJob(drawing,workspace,exe.parent,database,engine=exe,**kwargs)
            jobs.append(job)
            return job

        class CommandFields(dict):
            def __missing__(self,key):
                return None
            def create(self,_,key):
                field=SimpleNamespace(Value=None)
                self[key]=field
                return field

        class NativePanel:
            def __init__(self):
                self.cancel_cb=None
            def createButton(self,label,callback):
                return (label,callback)
            def setOnCancel(self,callback):
                self.cancel_cb=callback
            def showCommand(self,cmd):
                pass

        vc=SimpleNamespace(vcCommandPanel=SimpleNamespace(new=NativePanel),
                           vcPropertyType=SimpleNamespace(STRING=0))
        with patch.dict(sys.modules,{"vcCore":vc}):
            command=importlib.import_module("vc_plugin.cmd_CAD2VC")
        with (patch.object(command,"cmd",SimpleNamespace(Properties=CommandFields())),
              patch.object(command,"vc",vc), patch.object(scheduler,"WinTimer",lambda:timer),
              patch.object(winui,"ProgressHud",lambda:hud),
              patch.object(vc_host,"VcHost",lambda *_:host),
              patch.object(session,"EngineJob",actual_job)):
            panel=command.Panel(REPO/"vc_plugin",SimpleNamespace())
            panel._workspace=lambda:run_dir
            yield panel,host,timer,hud,jobs

    def until(self,timer,stop,deadline_seconds=18):
        ends=time.monotonic()+deadline_seconds
        while time.monotonic()<ends:
            if stop():
                return
            if timer.callback:
                timer.pulse()
            time.sleep(.010)
        self.fail("command panel mock did not reach the expected state")

    def presentation(self,p):
        return tuple(p._fields[key].Value for key in ("status","overview"))

    def check_terminal_presentation(self,p):
        shown=self.presentation(p)
        p.refresh()  # reference UI state, not a substitute for the timer update
        self.assertEqual(shown,self.presentation(p),
                         "the terminal timer pulse must have shown current status and diagnostics")
        return shown

    def test_same_path_replaced_bytes_go_through_fresh_real_engine(self):
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            home=Path(scratch)
            path=home/"同名图纸.dxf"
            first=(SOURCE/"fixtures"/"wall-and-door.dxf").read_bytes()
            second=(SOURCE/"fixtures"/"w2-wall-materials.dxf").read_bytes()
            expected=hashlib.sha256(second).hexdigest()
            self.assertNotEqual(hashlib.sha256(first).hexdigest(),expected)
            with self.panel(home) as (p,h,t,_,jobs):
                p._fields["drawing"].Value=str(path)
                path.write_bytes(first)
                try:
                    p.scan(False)
                    self.until(t,lambda:p.session.state in ("READY","FAILED"))
                    self.assertEqual(p.session.state,"READY",p.session.error)
                    old=p.session.blueprint
                    self.assertIsNotNone(old)
                    self.assertFalse(h.generated)
                    path.write_bytes(second)
                    p.auto()
                    self.assertEqual(p.session.state,"READING")
                    self.assertEqual(len(jobs),2)
                    self.assertFalse(h.generated)
                    self.until(t,lambda:p.session.state not in ("READING","PLACING","CANCELLING"))
                    self.assertEqual(p.session.state,"COMPLETE",p.session.error)
                    raw=json.loads(Path(p.session.blueprint.path).read_bytes())
                    self.assertEqual(raw["source"]["sha256"],expected)
                    self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(),expected)
                    self.assertEqual(len(h.generated),5)
                    self.assertNotEqual(p.session.blueprint.digest,old.digest)
                finally:
                    p.session.close()
                    for job in jobs:
                        job.cancel()
                        self.until(t,lambda:not job.running)
                self.assertFalse(list(home.glob("cad2vc-*/source.dxf")))

    def test_command_cancel_stops_early_read_and_in_progress_installation(self):
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            home=Path(scratch)
            draw=home/"closing.dxf"
            draw.write_bytes((SOURCE/"fixtures"/"wall-and-door.dxf").read_bytes())
            for phase in ("reading","placing"):
                with self.subTest(phase=phase), self.panel(home) as (p,h,t,hud,jobs):
                    close=p.panel.cancel_cb
                    self.assertTrue(callable(close),"bind documented vcCommandPanel.setOnCancel")
                    before=h.snapshot_originals()
                    try:
                        if phase=="reading":
                            p._fields["drawing"].Value=str(draw)
                            p.auto()
                            self.assertEqual(p.session.state,"READING")
                            worker=jobs[0]
                        else:
                            path,raw=stage_receipt(SOURCE,"wall-and-door")
                            p.session.load(path,expected_sha=raw["source"]["sha256"])
                            p.session.place_verified()
                            pending=t.callback
                            t.pulse()
                            self.assertTrue(h.generated)
                        close()
                        self.assertIsNone(t.callback)
                        self.assertFalse(h.generated)
                        self.assertGreaterEqual(hud.closes,1)
                        if phase=="reading":
                            self.until(t,lambda:not worker.running)
                        else:
                            pending()  # already queued timer must not resume placement
                        self.assertFalse(h.generated)
                        self.assertFalse(list(home.glob("cad2vc-*/source.dxf")))
                        h.assert_originals(before)
                    finally:
                        p.session.close()
                        for job in jobs:
                            job.cancel()
                            self.until(t,lambda:not job.running)

    def test_timer_publishes_ready_and_rearmed_complete_on_live_command_panel(self):
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            home=Path(scratch)
            drawing=home/"terminal.dxf"
            drawing.write_bytes((SOURCE/"fixtures"/"wall-and-door.dxf").read_bytes())
            with self.panel(home) as (p,h,t,_,jobs):
                p._fields["drawing"].Value=str(drawing)
                try:
                    p._buttons[0][1]()   # user presses read-only scan
                    reading=self.presentation(p)
                    self.assertEqual(p.session.state,"READING")
                    self.until(t,lambda:p.session.state in ("READY","FAILED"))
                    self.assertEqual(p.session.state,"READY",p.session.error)
                    self.assertIsNone(t.callback)
                    ready=self.check_terminal_presentation(p)
                    self.assertNotEqual(ready[0],reading[0])
                    self.assertTrue(ready[1])
                    self.assertFalse(h.generated)

                    p._buttons[1][1]()   # user asks one-click layout
                    self.assertEqual(p.session.state,"READING")
                    initial_callback=t.callback
                    self.until(t,lambda:p.session.state!="READING")
                    self.assertEqual(p.session.state,"PLACING",p.session.error)
                    self.assertIsNot(t.callback,initial_callback)
                    self.assertTrue(callable(t.callback))
                    self.until(t,lambda:p.session.state!="PLACING")
                    self.assertEqual(p.session.state,"COMPLETE",p.session.error)
                    self.assertEqual(len(h.generated),8)
                    self.assertIsNone(t.callback)
                    complete=self.check_terminal_presentation(p)
                    self.assertNotEqual(ready[0],complete[0])
                finally:
                    p.session.close()
                    for job in jobs:
                        job.cancel()
                        self.until(t,lambda:not job.running)

    def test_terminal_rejection_and_held_rollback_status_appear_without_click(self):
        path,raw=stage_receipt(SOURCE,"wall-and-door")
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            home=Path(scratch)
            for held in (False,True):
                with self.subTest(held=held), self.panel(home) as (p,h,t,_,_):
                    before=h.snapshot_originals()
                    p.session.load(path,expected_sha=raw["source"]["sha256"])
                    p.session.place_verified()
                    p.refresh()
                    placing=self.presentation(p)
                    h.fail_pose_on=h.serial+2  # allow the first created root
                    if held:
                        h.fail_delete_on=h.serial+1
                    expected="PLACEMENT_ROLLBACK_REQUIRED" if held else "PLACEMENT_REJECTED"
                    try:
                        self.until(t,lambda:p.session.state!="PLACING")
                        self.assertEqual((p.session.state,p.session.error),("FAILED",expected))
                        self.assertIsNone(t.callback)
                        self.assertNotEqual(self.presentation(p),placing)
                        self.assertIn(expected,self.check_terminal_presentation(p)[0])
                        self.assertEqual(bool(h.generated),held)
                        h.assert_originals(before)
                    finally:
                        h.fail_delete_on=None
                        p.session.close()

    def test_placement_rearm_failure_is_shown_by_the_original_live_read_pulse(self):
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            home=Path(scratch)
            drawing=home/"rearm.dxf"
            drawing.write_bytes((SOURCE/"fixtures"/"wall-and-door.dxf").read_bytes())
            with self.panel(home) as (p,h,t,_,jobs):
                p._fields["drawing"].Value=str(drawing)
                original_start=t.start
                attempts=[]
                def refuse_second(callback,interval_ms=30):
                    attempts.append(callback)
                    return original_start(callback,interval_ms) if len(attempts)==1 else False
                with patch.object(t,"start",side_effect=refuse_second):
                    try:
                        p._buttons[1][1]()
                        self.assertEqual(p.session.state,"READING")
                        self.until(t,lambda:p.session.state!="READING")
                        self.assertEqual(len(attempts),2)
                        self.assertEqual((p.session.state,p.session.error),("FAILED","TIMER_UNAVAILABLE"))
                        self.assertIsNone(t.callback)
                        self.assertFalse(h.generated)
                        self.assertIn("TIMER_UNAVAILABLE",self.check_terminal_presentation(p)[0])
                    finally:
                        p.session.close()
                        for job in jobs:
                            job.cancel()
                            self.until(t,lambda:not job.running)

    def test_closed_and_replaced_timer_callbacks_cannot_mutate_or_refresh_panel(self):
        path,raw=stage_receipt(SOURCE,"wall-and-door")
        with tempfile.TemporaryDirectory(dir=OUT) as scratch, self.panel(Path(scratch)) as (p,h,t,hud,_):
            before=h.snapshot_originals()
            p.session.load(path,expected_sha=raw["source"]["sha256"])
            p.session.place_verified()
            stale=t.callback
            self.assertTrue(callable(stale))
            p.panel.cancel_cb()
            self.assertIsNone(t.callback)
            for key in ("status","overview"):
                p._fields[key].Value=f"closed sentinel: {key}"
            closed_values=self.presentation(p)
            events=list(h.events)
            calls=list(t.calls)
            updates=list(hud.updates)
            stale()
            self.assertIsNone(t.callback)
            self.assertEqual((h.events,t.calls,hud.updates),(events,calls,updates))
            self.assertEqual(self.presentation(p),closed_values)
            self.assertFalse(h.generated)

            p.show()
            p.session.load(path,expected_sha=raw["source"]["sha256"])
            p.session.place_verified()
            active=t.callback
            self.assertIsNot(active,stale)
            for key in ("status","overview"):
                p._fields[key].Value=f"replacement sentinel: {key}"
            current_values=self.presentation(p)
            events=list(h.events)
            calls=list(t.calls)
            updates=list(hud.updates)
            try:
                stale()
                self.assertIs(t.callback,active,"old tick cannot stop the replacement timer")
                self.assertEqual((h.events,t.calls,hud.updates),(events,calls,updates))
                self.assertFalse(h.generated,"old tick cannot drive the replacement session")
                self.assertEqual(self.presentation(p),current_values)
                self.until(t,lambda:p.session.state!="PLACING")
                self.assertEqual(p.session.state,"COMPLETE",p.session.error)
                self.assertEqual(len(h.generated),8)
                self.check_terminal_presentation(p)
                h.assert_originals(before)
            finally:
                p.session.close()


class FileSnapshotBoundary(unittest.TestCase):
    def test_closed_save_is_readable_but_same_length_write_during_copy_is_rejected(self):
        from vc_plugin.engine_runner import _copy_source
        first=(SOURCE/"fixtures"/"wall-and-door.dxf").read_bytes()
        edited=first.replace(b"LINE",b"L1NE",1)
        self.assertNotEqual(first,edited)
        self.assertEqual(len(first),len(edited))
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            home=Path(scratch)
            drawing=home/"controlled.dxf"
            drawing.write_bytes(first)
            good=home/"stable-copy"
            delay=lambda:time.monotonic()+5
            self.assertEqual(_copy_source(drawing,good,threading.Event(),delay()),
                             hashlib.sha256(first).hexdigest())
            self.assertEqual(good.read_bytes(),first)

            from vc_plugin import engine_runner
            for hide_time_changes in (False,True):
                with self.subTest(hide_time_changes=hide_time_changes):
                    drawing.write_bytes(first)
                    real_fstat=os.fstat
                    with drawing.open("rb") as before_file:
                        before=real_fstat(before_file.fileno())

                    class Source:
                        def __fspath__(self):
                            return str(drawing)
                        @contextmanager
                        def open(self,mode):
                            with drawing.open(mode) as fd:
                                class Controlled:
                                    changed=False
                                    def fileno(self):
                                        return fd.fileno()
                                    def read(self,size):
                                        part=fd.read(size)
                                        if part and not self.changed:
                                            self.changed=True
                                            drawing.write_bytes(edited)
                                            move=0 if hide_time_changes else 100_000_000
                                            os.utime(drawing,ns=(before.st_atime_ns,before.st_mtime_ns+move))
                                        return part
                                yield Controlled()

                    def fstat_match(fd):
                        actual=real_fstat(fd)
                        if hide_time_changes and actual.st_ino==before.st_ino:
                            # Emulate a provider without reliable change time
                            # while keeping actual file identity and bytes.
                            return SimpleNamespace(st_dev=actual.st_dev,st_ino=actual.st_ino,
                                                   st_size=actual.st_size,st_mtime_ns=actual.st_mtime_ns,
                                                   st_ctime_ns=before.st_ctime_ns)
                        return actual

                    with patch.object(engine_runner.os,"fstat",side_effect=fstat_match):
                        with self.assertRaisesRegex(CE,"INPUT_CHANGED"):
                            _copy_source(Source(),home/f"must-reject-rewrite-{hide_time_changes}",
                                         threading.Event(),delay())
                    self.assertEqual(drawing.read_bytes(),edited)

    def test_same_bytes_size_and_mtime_do_not_authorize_rebound_path_identity(self):
        from vc_plugin import engine_runner
        raw=(SOURCE/"fixtures"/"wall-and-door.dxf").read_bytes()
        with tempfile.TemporaryDirectory(dir=OUT) as scratch:
            home=Path(scratch)
            current=home/"same-origin.dxf"
            rebound=home/"different-file-id.dxf"
            current.write_bytes(raw)
            rebound.write_bytes(raw)
            previous=current.stat()
            os.utime(rebound,ns=(previous.st_atime_ns,previous.st_mtime_ns))
            self.assertEqual(current.stat().st_mtime_ns,rebound.stat().st_mtime_ns)
            self.assertNotEqual(current.stat().st_ino,rebound.stat().st_ino)
            # Model a rebind exactly when checking the path, without requiring
            # Windows to permit deleting an open file; both real handles
            # have equal size and bytes but a distinct actual file identity.
            with patch.object(engine_runner,"safe_path",return_value=rebound):
                with self.assertRaisesRegex(CE,"INPUT_CHANGED"):
                    engine_runner._copy_source(current,home/"must-reject-rebind",
                                               threading.Event(),time.monotonic()+5)


if __name__=="__main__":
    unittest.main()
