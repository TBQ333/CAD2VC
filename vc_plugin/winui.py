"""Owned Win32 progress card. No nested event loop, focus change or VC render hook."""
import ctypes as c
from ctypes import wintypes as w
import os
import sys
import threading

WS_EX_TRANSPARENT = 0x20
WS_EX_LAYERED = 0x80000
WS_EX_NOACTIVATE = 0x8000000
HUD_STYLE = WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | 0x80  # TOOLWINDOW
_OPACITY = 246


def card_rect(client, work, dpi):
    """Client/work area in screen space, including negative monitor origins."""
    left, top = max(client[0], work[0]), max(client[1], work[1])
    right, bottom = min(client[2], work[2]), min(client[3], work[3])
    scale = max(1., (dpi or 96) / 96.)
    width, height, margin, tabs = (round(v * scale) for v in (336, 96, 16, 52))
    if right - left < width + 2 * margin or bottom - top < height + 2 * margin + tabs:
        return None
    return right - margin - width, bottom - tabs - margin - height, width, height


def caption(done, total, *, steps=False):
    if steps and total and 0 <= done <= total:
        return f"装配进度 {done:,} / {total:,} 步   ·   {100 * done // total}%", done / total
    count = f"已落位 {done:,}"
    if not total and not done:
        return "后台处理中   ·   可取消", None
    if not total or total < done:
        return count + " 件   ·   进行中", None
    return f"{count} / {total:,} 件   ·   {100 * done // total}%", done / total


class _Monitor(c.Structure):
    _fields_ = [("size", w.DWORD), ("screen", w.RECT), ("work", w.RECT), ("flags", w.DWORD)]


class _Blend(c.Structure):
    _fields_ = [(name, c.c_ubyte) for name in ("op", "flags", "opacity", "format")]


def _check(value):
    if not value:
        raise c.WinError(c.get_last_error())
    return value


class _Native:
    def __init__(self):
        u = self.u = c.WinDLL("user32", use_last_error=True)
        g = self.g = c.WinDLL("gdi32", use_last_error=True)
        H, I, U, S, ptr = c.c_void_p, c.c_int, c.c_uint, c.c_wchar_p, c.POINTER

        def bind(dll, name, result, *args):
            fn = getattr(dll, name)
            fn.restype, fn.argtypes = result, args

        bind(u, "GetActiveWindow", H)
        bind(u, "GetAncestor", H, H, U)
        bind(u, "GetWindowThreadProcessId", U, H, ptr(w.DWORD))
        bind(u, "IsWindowVisible", I, H)
        bind(u, "IsIconic", I, H)
        bind(u, "CreateWindowExW", H, U, S, S, U, I, I, I, I, H, H, H, H)
        bind(u, "SetWindowPos", I, H, H, I, I, I, I, U)
        bind(u, "DestroyWindow", I, H)
        bind(u, "SetPropW", I, H, S, H)
        bind(u, "GetPropW", H, H, S)
        bind(u, "RemovePropW", H, H, S)
        bind(u, "GetClientRect", I, H, ptr(w.RECT))
        bind(u, "ClientToScreen", I, H, ptr(w.POINT))
        bind(u, "MonitorFromWindow", H, H, U)
        bind(u, "GetMonitorInfoW", I, H, ptr(_Monitor))
        if hasattr(u, "GetDpiForWindow"):
            bind(u, "GetDpiForWindow", U, H)
        bind(u, "FillRect", I, H, ptr(w.RECT), H)
        bind(u, "DrawTextW", I, H, S, I, ptr(w.RECT), U)
        bind(u, "GetDC", H, H)
        bind(u, "ReleaseDC", I, H, H)
        bind(u, "UpdateLayeredWindow", I, H, H, ptr(w.POINT), ptr(w.SIZE), H,
             ptr(w.POINT), U, ptr(_Blend), U)
        bind(g, "CreateCompatibleDC", H, H)
        bind(g, "CreateCompatibleBitmap", H, H, I, I)
        bind(g, "DeleteDC", I, H)
        bind(g, "CreateSolidBrush", H, U)
        bind(g, "SelectObject", H, H, H)
        bind(g, "DeleteObject", I, H)
        bind(g, "SetTextColor", U, H, U)
        bind(g, "SetBkMode", I, H, I)
        bind(g, "CreateFontW", H, I, I, I, I, I, U, U, U, U, U, U, U, U, S)

    def owner(self, hwnd):
        u = self.u
        if not hwnd:
            active = u.GetActiveWindow()
            hwnd = u.GetAncestor(active, 3) if active else None  # GA_ROOTOWNER
        pid = w.DWORD()
        tid = u.GetWindowThreadProcessId(hwnd, c.byref(pid))
        if hwnd and pid.value == os.getpid() and tid == threading.get_native_id():
            return hwnd
        return None

    def anchor(self, host):
        u = self.u
        if not u.IsWindowVisible(host) or u.IsIconic(host):
            return None
        mi = _Monitor(c.sizeof(_Monitor))
        r, p = w.RECT(), w.POINT()
        if not (u.GetMonitorInfoW(u.MonitorFromWindow(host, 2), c.byref(mi))
                and u.GetClientRect(host, c.byref(r)) and u.ClientToScreen(host, c.byref(p))):
            return None
        a = mi.work
        dpi = u.GetDpiForWindow(host) if hasattr(u, "GetDpiForWindow") else 96
        return card_rect((p.x, p.y, p.x + r.right, p.y + r.bottom),
                         (a.left, a.top, a.right, a.bottom), dpi)

    def paint(self, hwnd, rect, stage, value, fraction):
        """Compose offscreen; Windows retains the surface without a Python window proc."""
        u, g = self.u, self.g
        x, y, width, height = rect
        screen = _check(u.GetDC(None))
        dc = image = old = None

        def px(n):
            return round(n * width / 336)

        def fill(l, t, r, b, color):
            area = w.RECT(*map(px, (l, t, r, b)))
            brush = _check(g.CreateSolidBrush(color))
            try:
                _check(u.FillRect(dc, c.byref(area), brush))
            finally:
                g.DeleteObject(brush)

        def label(text, top, size, weight, color):
            area = w.RECT(px(16), px(top), px(320), px(top + 26))
            font = _check(g.CreateFontW(-px(size), 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 5, 0,
                                        "Microsoft YaHei UI"))
            previous = g.SelectObject(dc, font)
            try:
                g.SetTextColor(dc, color)
                _check(u.DrawTextW(dc, text, -1, c.byref(area), 0x8824))
            finally:
                g.SelectObject(dc, previous)
                g.DeleteObject(font)

        try:
            dc = _check(g.CreateCompatibleDC(screen))
            image = _check(g.CreateCompatibleBitmap(screen, width, height))
            old = _check(g.SelectObject(dc, image))
            fill(0, 0, 336, 97, 0x322419)
            fill(0, 0, 3, 97, 0xC4E170)
            g.SetBkMode(dc, 1)
            label("CAD2VC   /   " + stage, 9, 15, 600, 0xFFFFFF)
            label(value, 40, 14, 400, 0xD9ECEA)
            fill(16, 76, 320, 81, 0x605243)
            if fraction and px(16 + 304 * fraction) > px(16):
                fill(16, 76, 16 + 304 * fraction, 81, 0xC4E170)
            _check(u.UpdateLayeredWindow(hwnd, screen, c.byref(w.POINT(x, y)),
                                        c.byref(w.SIZE(width, height)), dc, c.byref(w.POINT()),
                                        0, c.byref(_Blend(0, 0, _OPACITY, 0)), 2))  # ULW_ALPHA
        finally:
            if old:
                g.SelectObject(dc, old)
            if image:
                g.DeleteObject(image)
            if dc:
                g.DeleteDC(dc)
            u.ReleaseDC(None, screen)


class ProgressHud:
    """Optional display only. A missing/minimized host must never block placement."""

    _TAG = "CAD2VC.Progress.Owner"

    def __init__(self, owner_hwnd=None):
        self._thread = threading.get_ident()
        self._host = owner_hwnd
        self._api = self._last = self.hwnd = self.error = None

    def _owned(self):
        return self.hwnd and self._api.u.GetPropW(self.hwnd, self._TAG) == id(self)

    def show(self, stage, done, total):
        if sys.platform != "win32" or self._thread != threading.get_ident() or self.error:
            return False
        try:
            if not self._api:
                self._api = _Native()
            api = self._api
            host = api.owner(self._host)
            rect = api.anchor(host) if host else None
            if not rect:
                self.close()
                return False
            self._host = host
            if not self._owned():
                self.hwnd = _check(api.u.CreateWindowExW(HUD_STYLE, "STATIC", "CAD2VC",
                                                         0x80000000, *rect, host, None, None, None))
                if not api.u.SetPropW(self.hwnd, self._TAG, id(self)):
                    api.u.DestroyWindow(self.hwnd)
                    self.hwnd = None
                    raise OSError("unable to mark HUD ownership")
                self._last = None
            frame = (rect, str(stage)[:100], *caption(done, total, steps=stage != "装配"))
            if frame != self._last:
                api.paint(self.hwnd, *frame)
                if self._last is None:
                    # SHOWWINDOW | NOACTIVATE | NOZORDER | NOMOVE | NOSIZE
                    _check(api.u.SetWindowPos(self.hwnd, None, 0, 0, 0, 0, 0x57))
                self._last = frame
            return True
        except Exception as error:
            self.close()
            self.error = str(error)
            return False

    def close(self):
        if self._thread != threading.get_ident():
            return
        if self._owned():  # An owner shutdown may have already invalidated/recycled the HWND.
            self._api.u.RemovePropW(self.hwnd, self._TAG)
            self._api.u.DestroyWindow(self.hwnd)
        self.hwnd = self._last = self.error = None
