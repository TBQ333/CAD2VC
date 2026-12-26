"""CAD2VC-007 UI boundary: real Win32 pump + isolated command API doubles.

No VC installation or active layout is modified by these tests. Native VC
acceptance remains a separate required test of the installed portable ZIP.
"""
import ctypes as ct
from ctypes import wintypes as w
from contextlib import contextmanager
import gc
import importlib
from pathlib import Path
import sys
import tempfile
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch
import weakref

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from vc_plugin import scheduler, session, vc_host, winui


@unittest.skipUnless(sys.platform == "win32", "requires Windows user32")
class MessageWindow(unittest.TestCase):
    def test_only_hwnd_messages_are_needed_and_retired_arms_are_inert(self):
        u = ct.WinDLL("user32", use_last_error=True)
        u.PeekMessageW.argtypes = [ct.POINTER(w.MSG), w.HWND, w.UINT, w.UINT, w.UINT]
        u.DispatchMessageW.argtypes = [ct.POINTER(w.MSG)]
        u.DispatchMessageW.restype = ct.c_ssize_t
        u.IsWindow.argtypes = u.IsWindowVisible.argtypes = [w.HWND]
        u.GetWindowThreadProcessId.argtypes = [w.HWND, ct.POINTER(w.DWORD)]
        thread = threading.get_native_id()
        arms, calls, wrong = [], [], []
        timer = scheduler.WinTimer()
        self.addCleanup(timer.stop)

        def first():
            calls.append(threading.get_native_id())
            timer.stop()
            timer.start(second, 10)
            arms.append((timer.hwnd, timer.timer_id))
            timer._tick()  # replacement must not run nested in the old arm
            raise RuntimeError("retired callback fault must not kill replacement")

        def second():
            calls.append(threading.get_native_id())
            timer.stop()

        def worker():
            for action in (timer.stop, timer._tick):
                try:
                    action()
                except RuntimeError:
                    wrong.append(action)

        timer.start(first, 10)
        arms.append((timer.hwnd, timer.timer_id))
        worker_thread = threading.Thread(target=worker)
        worker_thread.start()
        worker_thread.join()
        self.assertEqual(len(wrong), 2)
        self.assertFalse(calls)
        for n in (1, 2):
            hwnd, key = arms[-1]
            self.assertTrue(hwnd and u.IsWindow(hwnd))
            self.assertFalse(u.IsWindowVisible(hwnd))
            self.assertEqual(u.GetWindowThreadProcessId(hwnd, None), thread)
            scheduler._dispatch(None, scheduler.WM_TIMER, key, 0)
            if n == 2:
                self.assertNotEqual(arms[0][1], key)
                scheduler._dispatch(arms[0][0], scheduler.WM_TIMER, arms[0][1], 0)
                scheduler._dispatch(hwnd, scheduler.WM_TIMER, arms[0][1], 0)
            self.assertEqual(len(calls), n - 1)
            msg = w.MSG()
            until = time.monotonic() + 3
            while not u.PeekMessageW(ct.byref(msg), hwnd, scheduler.WM_TIMER, scheduler.WM_TIMER, 1):
                self.assertLess(time.monotonic(), until)
                time.sleep(.001)
            self.assertEqual((msg.hWnd, msg.wParam), (hwnd, key))
            u.DispatchMessageW(ct.byref(msg))
            self.assertEqual(calls, [thread] * n)
            self.assertFalse(u.IsWindow(hwnd))
        self.assertFalse(timer.timer_id or timer.hwnd or timer.error or scheduler._ACTIVE)

    def test_failed_start_cleanup_and_callback_root(self):
        timer = scheduler.WinTimer()
        self.addCleanup(timer.stop)
        handles = []
        with patch.object(scheduler, "_set", side_effect=lambda hwnd, *_: handles.append(hwnd) or 0):
            with self.assertRaises(OSError):
                timer.start(lambda: None)
        self.assertEqual(len(handles), 1)
        self.assertFalse(scheduler._read_tag(handles[0], scheduler._TAG))
        self.assertFalse(timer.timer_id or timer.hwnd or scheduler._ACTIVE)
        cb = Mock(side_effect=RuntimeError("tick"))
        ref = weakref.ref(cb)
        timer.start(cb)
        del cb
        gc.collect()
        self.assertIsNotNone(ref())
        timer._tick()
        self.assertIsInstance(timer.error, RuntimeError)
        self.assertFalse(timer.timer_id or timer.hwnd or scheduler._ACTIVE)


class Signal:
    def reset(self):
        self.fn = None

    def __iadd__(self, fn):
        self.fn = fn
        return self


class Properties(dict):
    def __missing__(self, key):
        return None

    def create(self, kind, name):
        self[name] = SimpleNamespace(Value="", OnChanged=Signal(), Type=kind)
        return self[name]


class CommandPanel(unittest.TestCase):
    @contextmanager
    def panel(self):
        props = Properties()
        native = SimpleNamespace(setOnCancel=Mock(), showCommand=Mock())
        cmd = SimpleNamespace(Properties=props, addMenuItem=Mock())
        vc = SimpleNamespace(vcPropertyType=SimpleNamespace(STRING=0, BUTTON=1),
                             vcCommandPanel=SimpleNamespace(new=lambda: native),
                             getApplication=Mock(), getCommand=lambda: cmd)
        with patch.dict(sys.modules, {"vcCore": vc}):
            command = importlib.import_module("vc_plugin.cmd_CAD2VC")
            with (tempfile.TemporaryDirectory() as tmp,
                  patch.object(command, "vc", vc), patch.object(command, "cmd", None),
                  patch.object(command, "controller", None), patch.object(sys, "path", sys.path[:]),
                  patch.object(vc_host, "VcHost") as host, patch.object(scheduler, "WinTimer"),
                  patch.object(winui, "ProgressHud"), patch.object(session, "EngineJob") as jobs):
                command.OnInit()
                host.assert_not_called()
                command.OnExecute()
                p = command.controller
                p._workspace = lambda: Path(tmp)
                p._fields["drawing"].Value = "drawing.dxf"
                p._fields["topview"].Value = "library.sqlite"
                p._fields["assets"].Value = "cache.json"
                try:
                    yield p, props, jobs, host.return_value
                finally:
                    command.OnClose()

    def test_native_robot_command_switch_and_explicit_close(self):
        with self.panel() as (panel, props, jobs, host):
            s=panel.session
            s._in_tick=True
            s.state="PLACING"
            host.inside_model_load=True
            previous=panel._view_token
            panel._close_callback()
            self.assertTrue(panel._restore_panel)
            self.assertIs(previous,panel._view_token)
            host.inside_model_load=False
            s._in_tick=False
            s.state="READY"
            panel.refresh()
            self.assertFalse(panel._restore_panel)
            self.assertEqual(panel.panel.showCommand.call_count,2)
            panel._close_callback()
            self.assertIsNone(panel._view_token)
            self.assertTrue(s._close_requested)

    def test_manual_group_selection_clears_stale_model_and_choice(self):
        with self.panel() as (p, props, *_):
            p._queue = ["G12", "G43"]
            p._families = {"G12": dict(signature="b"*64,reflected=False,eligible=4,widthMm=1270,depthMm=660,
                                       options=[{"name":"Test cabinet"}])}
            p._dividers = {"G43":3}
            group = props["当前组 ID"]
            group.Value = "G12"
            group.OnChanged.fn()
            self.assertEqual(p.value("model1"),"Test cabinet")
            p._fields["option"].Value = "B1"
            group.Value = "G43"
            group.OnChanged.fn()
            self.assertEqual(p.value("option"),"")
            self.assertEqual(p.value("model1"),"")
            self.assertIn("开口隔栏", p.value("review"))
            group.Value = "G404"
            group.OnChanged.fn()
            self.assertEqual(p.value("review"),"")

    def test_button_wiring_cancel_close_and_status(self):
        self.assertNotIn("已落位", winui.caption(0, 0)[0])
        self.assertEqual(winui.caption(1, 4, steps=True), ("装配进度 1 / 4 步   ·   25%", .25))
        with self.panel() as (panel, props, jobs, host):
            s = panel.session
            with patch.object(s, "start") as start:
                for label, auto, preview in (("分析图纸（只读）", False, False),
                                              ("一键安全布置", True, False),
                                              ("一键布置全部安全预览结构（墙+柱+围栏）", False, True)):
                    self.assertIs(props[label].OnChanged.fn(props[label]), False)
                    start.assert_called_with("drawing.dxf", panel._workspace(), ROOT / "vc_plugin", "library.sqlite",
                                             auto=auto, preview=preview, asset_index="cache.json")
                    host.index_local.assert_not_called()
                panel._fields["engine_mode"].Value = "几何"
                props["分析图纸（只读）"].OnChanged.fn()
                self.assertIs(start.call_args.kwargs["ai"], False)
                panel._fields["engine_mode"].Value = "双"
            jobs.return_value.poll.return_value = None
            props["分析图纸（只读）"].OnChanged.fn()
            self.assertEqual(s.state, "READING")
            self.assertIn("读取 CAD", props["CAD2VC 状态"].Value)
            self.assertTrue(props["组与问题摘要"].Value)
            self.assertTrue(props["安全预览与默认高度"].Value)
            cached = s.timer.callback
            props["分析图纸（只读）"].OnChanged.fn()
            self.assertEqual(jobs.call_count, 1)
            self.assertIs(s.timer.callback, cached)
            cached()
            self.assertIn("读取 CAD", props["CAD2VC 状态"].Value)
            props["取消当前任务"].OnChanged.fn()
            self.assertEqual(s.state, "CANCELLING")
            self.assertIn("取消", props["CAD2VC 状态"].Value)
            panel.on_panel_cancel()
            self.assertIsNone(s.timer.callback)
            jobs.return_value.running = True
            panel.show()
            self.assertIsNotNone(s.timer.callback)
            jobs.return_value.poll.reset_mock()
            cached()
            jobs.return_value.poll.assert_not_called()
            jobs.return_value.poll.return_value = object()
            s.timer.callback()
            self.assertEqual(s.state, "CANCELLED")
            self.assertIsNone(s.timer.callback)
            self.assertIn("已取消", props["CAD2VC 状态"].Value)

    def test_unexpected_callback_failure_exits_busy_and_closes_hud(self):
        with self.panel() as (panel, props, jobs, host):
            s = panel.session
            with patch.object(s, "tick", side_effect=RuntimeError("private details")):
                props["分析图纸（只读）"].OnChanged.fn()
                s.timer.callback()
            self.assertEqual(s.state, "FAILED")
            self.assertIsNone(s.timer.callback)
            self.assertIn("失败", props["CAD2VC 状态"].Value)
            self.assertNotIn("private details", props["CAD2VC 状态"].Value)
            s.hud.close.assert_called()
            jobs.return_value.cancel.assert_called()
            log = (panel._workspace() / "last_run.log").read_text(encoding="utf-8")
            self.assertIn("FIRST_UI_TICK", log)
            self.assertIn("TIMER_CALLBACK_FAILED", log)
            for secret in ("private details", "drawing.dxf", "library.sqlite", "cache.json", str(ROOT)):
                self.assertNotIn(secret, log)

    def test_stage_log_distinguishes_engine_asset_and_managed_counts(self):
        with self.panel() as (panel, props, jobs, host):
            s = panel.session
            props["一键安全布置"].OnChanged.fn()
            jobs.return_value.poll.return_value = SimpleNamespace(engine_version="0.3.1", catalog_demand=lambda: ("item-a",))
            host.indexing = True
            host.asset_stats = dict(opened=1, verified=1, timed_out=False)
            s.timer.callback()
            self.assertIn("核验本机设备索引", props["CAD2VC 状态"].Value)
            self.assertEqual(s.index_demand, 1)
            log = (panel._workspace() / "last_run.log").read_text(encoding="utf-8")
            self.assertIn("ENGINE_DONE", log)
            self.assertIn("opened=1", log)
            self.assertIn("requested=1", log)
            self.assertNotIn("item-a", log)

    def test_refresh_fault_has_a_terminal_state_and_log(self):
        with self.panel() as (panel, props, jobs, host):
            s = panel.session
            jobs.return_value.poll.return_value = None
            props["分析图纸（只读）"].OnChanged.fn()
            with patch.object(s, "preview_summary", side_effect=RuntimeError("private details")):
                s.timer.callback()
            self.assertEqual(s.state, "FAILED")
            self.assertIsNone(s.timer.callback)
            self.assertIn("PANEL_REFRESH_FAILED", props["CAD2VC 状态"].Value)
            log = (panel._workspace() / "last_run.log").read_text(encoding="utf-8")
            self.assertIn("PANEL_REFRESH_FAILED", log)
            self.assertNotIn("private details", log)


if __name__ == "__main__":
    unittest.main()
