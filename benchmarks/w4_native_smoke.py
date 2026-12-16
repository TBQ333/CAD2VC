"""Win32-only smoke: two alpha-zero non-activating windows, no VC or input injection."""
import ctypes as c
from ctypes import wintypes as w
import json
from pathlib import Path
import sys
import threading
from time import monotonic, sleep

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from vc_plugin import scheduler, winui


def check(value, name):
    if not value:
        raise AssertionError(name)
    return value


def smoke():
    check(sys.platform == "win32", "native Windows required")
    api = winui._Native()
    u = api.u
    H, I, U = c.c_void_p, c.c_int, c.c_uint
    u.GetForegroundWindow.restype = H
    u.IsWindow.argtypes = [H]
    u.GetWindowRect.argtypes = [H, c.POINTER(w.RECT)]
    u.GetWindowLongW.argtypes = [H, I]
    u.GetWindow.argtypes, u.GetWindow.restype = [H, U], H
    u.SetLayeredWindowAttributes.argtypes = [H, U, c.c_ubyte, U]
    u.PeekMessageW.argtypes = [c.POINTER(w.MSG), H, U, U, U]
    u.DispatchMessageW.argtypes, u.DispatchMessageW.restype = [c.POINTER(w.MSG)], c.c_ssize_t
    before = u.GetForegroundWindow()
    thread = threading.get_native_id()
    check(winui.card_rect((-1920, 0, 0, 1080), (-1920, 0, 0, 1040), 144) ==
          (-528, 794, 504, 144), "scaled negative-origin secondary monitor")
    check(winui.card_rect((0, 0, 150, 100), (0, 0, 1920, 1080), 96) is None, "tiny owner")
    check(winui.caption(1, 3) == ("已落位 1 / 3 件   ·   33%", 1 / 3), "placement count")
    check(winui.caption(0, 0)[1] is None, "unknown count must not imply a percentage")
    check(not winui.ProgressHud(0x7FFFFFFF).show("无窗口", 0, 0), "missing host")
    timer = scheduler.WinTimer()
    host = check(u.CreateWindowExW(winui.HUD_STYLE, "STATIC", "CAD2VC smoke owner",
                                   0x80000000, 20, 20, 1000, 580, None, None, None, None), "host")
    hud = winui.ProgressHud(host)
    saved_opacity = winui._OPACITY
    ticks, messages, positions = [], [], []

    def pump(timeout):
        msg = w.MSG()
        limit = monotonic() + timeout
        while timer.timer_id and monotonic() < limit:
            if u.PeekMessageW(c.byref(msg), None, 0, 0, 1):
                if msg.message == scheduler.WM_TIMER and msg.wParam == timer.timer_id:
                    messages.append(msg.wParam)
                u.DispatchMessageW(c.byref(msg))
            else:
                sleep(.001)
        check(not timer.timer_id, "timer timeout")

    def step():
        n = len(ticks) + 1
        check(threading.get_native_id() == thread and len(messages) == n, "WM_TIMER origin")
        ticks.append(monotonic())
        if n == 1:
            timer._tick()  # simulate a nested message dispatch during clone
            check(len(ticks) == 1, "nested timer re-entry")
            timer.stop()
            timer.start(step, interval_ms=30)  # Session: READING -> auto placement
            timer._tick()
            check(len(ticks) == 1, "nested replacement suppressed")
        if n == 2:
            check(u.SetWindowPos(host, None, 20, 20, 900, 520, 0x14), "resize")
        check(hud.show("装配", n, 3), hud.error or "paint")
        check(hud._last[2] == winui.caption(n, 3)[0], "progress update")
        pos = w.RECT()
        check(u.GetWindowRect(hud.hwnd, c.byref(pos)), "HUD rect")
        actual = pos.left, pos.top, pos.right - pos.left, pos.bottom - pos.top
        check(actual == api.anchor(host), "bottom-right + tab clearance")
        positions.append(actual)
        check(u.GetForegroundWindow() not in (host, hud.hwnd), "no activation")
        if n == 3:
            timer.stop()

    def fail():
        raise RuntimeError("synthetic timer fault")

    try:
        winui._OPACITY = 0
        check(u.SetLayeredWindowAttributes(host, 0, 0, 2), "transparent owner")
        check(u.SetWindowPos(host, None, 0, 0, 0, 0, 0x57), "show owner without activation")
        check(hud.show("读取 CAD", 0, 0), hud.error or "initial HUD")
        handle = hud.hwnd
        styles = u.GetWindowLongW(handle, -20)
        check(styles & winui.HUD_STYLE == winui.HUD_STYLE, "transparent layered noactivate")
        check(u.IsWindowVisible(handle) and u.GetWindow(handle, 4) == host, "owned popup")
        timer.start(step, interval_ms=30)
        check(not ticks, "no synchronous placement")
        pump(3.0)
        if timer.error:
            raise timer.error
        check(len(ticks) == 3 and len(messages) == 3 and positions[0] != positions[1], "updates")
        hud.close()
        hud.close()
        check(not u.IsWindow(handle) and not hud.hwnd, "HUD destroy")
        timer.start(fail)
        pump(3.0)
        check(isinstance(timer.error, RuntimeError) and not scheduler._ACTIVE, "fault cleanup")
        check(hud.show("再启动", 1, 2), "restart HUD")
        child = hud.hwnd
        check(u.DestroyWindow(host), "owner close")
        host = None
        check(not u.IsWindow(child), "owner shutdown")
        hud.close()
        check(not u.IsWindow(child) and not hud.hwnd, "idempotent close")
        return {"native": "PASS", "timer_ms": 30, "wm_timer_steps": len(ticks),
                "owner_thread": True, "nested_callback_suppressed": True, "read_to_place_rearm": True,
                "foreground_unchanged": u.GetForegroundWindow() == before,
                "styles": hex(styles), "rectangles": positions,
                "test_opacity": 0, "vc_gui": "NOT_RUN", "vcmx_mesh": "NOT_RUN"}
    finally:
        timer.stop()
        hud.close()
        if host:
            u.DestroyWindow(host)
        winui._OPACITY = saved_opacity


if __name__ == "__main__":
    print(json.dumps(smoke(), sort_keys=True))
