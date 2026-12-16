"""Dispatch VC work only through a message window on the command UI thread."""
import ctypes as ct
from itertools import count
import sys
import threading

_ACTIVE = {}
_IDS = count(1)
WM_TIMER = 0x0113
_HWND_MESSAGE = -3
_TAG = "CAD2VC.Timer.Generation"

if sys.platform == "win32":
    _user = ct.WinDLL("user32", use_last_error=True)
    _H, _I, _U, _S = ct.c_void_p, ct.c_int, ct.c_uint, ct.c_wchar_p
    _Proc = ct.WINFUNCTYPE(ct.c_ssize_t, _H, _U, ct.c_size_t, ct.c_ssize_t)

    class _WindowClass(ct.Structure):
        _fields_ = [("style", _U), ("proc", _Proc), ("cls_extra", _I), ("wnd_extra", _I),
                    ("instance", _H), ("icon", _H), ("cursor", _H), ("background", _H),
                    ("menu", _S), ("name", _S)]

    _module = ct.WinDLL("kernel32", use_last_error=True).GetModuleHandleW
    _module.argtypes, _module.restype = [_S], _H
    _instance = _module(None)
    _register = _user.RegisterClassW
    _register.argtypes, _register.restype = [ct.POINTER(_WindowClass)], ct.c_ushort
    _unregister = _user.UnregisterClassW
    _unregister.argtypes, _unregister.restype = [_S, _H], _I
    _default = _user.DefWindowProcW
    _default.argtypes, _default.restype = [_H, _U, ct.c_size_t, ct.c_ssize_t], ct.c_ssize_t
    _create = _user.CreateWindowExW
    _create.argtypes = [_U, _S, _S, _U, _I, _I, _I, _I, _H, _H, _H, _H]
    _create.restype = _H
    _destroy = _user.DestroyWindow
    _destroy.argtypes, _destroy.restype = [_H], _I
    _tag = _user.SetPropW
    _tag.argtypes, _tag.restype = [_H, _S, _H], _I
    _read_tag = _user.GetPropW
    _read_tag.argtypes, _read_tag.restype = [_H, _S], _H
    _untag = _user.RemovePropW
    _untag.argtypes, _untag.restype = [_H, _S], _H
    _set = _user.SetTimer
    _set.argtypes, _set.restype = [_H, ct.c_size_t, _U, _H], ct.c_size_t
    _kill = _user.KillTimer
    _kill.argtypes, _kill.restype = [_H, ct.c_size_t], _I

    # KillTimer does not remove WM_TIMERs already queued. Keep this callback
    # alive for the module lifetime, and never recycle a registration ID.
    @_Proc
    def _dispatch(hwnd, message, key, data):
        if message != WM_TIMER:
            return _default(hwnd, message, key, data)
        timer = _ACTIVE.get((threading.get_ident(), hwnd, key))
        if timer is not None and _read_tag(hwnd, _TAG) == key:
            timer._tick()
        return 0


class WinTimer:
    """An invisible, non-activating message target for the host dispatcher."""

    def __init__(self):
        self._owner = threading.get_ident()
        self._busy = False
        self.on_error = None
        self._class = None
        self._callback = self.timer_id = self.hwnd = self.error = None

    def _check_owner(self):
        if threading.get_ident() != self._owner:
            raise RuntimeError("CAD2VC timer requires the registering UI thread")

    def start(self, callback, interval_ms=30):
        self._check_owner()
        if sys.platform != "win32":
            raise RuntimeError("Win32 message loop required")
        if self.timer_id:
            raise RuntimeError("timer already active")
        if not callable(callback) or type(interval_ms) is not int or not 10 <= interval_ms <= 60000:
            raise ValueError("invalid timer arguments")
        # WPF can filter thread-only messages. Give each arm its own HWND;
        # no subclassing or callback pointer stored on a VC-owned window.
        key = next(_IDS)
        name = "CAD2VC_Timer_{}_{}".format(id(_dispatch), key)
        wc = _WindowClass(proc=_dispatch, instance=_instance, name=name)
        if not _register(ct.byref(wc)):
            raise ct.WinError(ct.get_last_error())
        hwnd = None
        try:
            hwnd = _create(0, name, "", 0, 0, 0, 0, 0, _HWND_MESSAGE, None, _instance, None)
            if not hwnd:
                raise ct.WinError(ct.get_last_error())
            if not _tag(hwnd, _TAG, key):
                raise ct.WinError(ct.get_last_error())
            # With a non-NULL HWND, SetTimer returns a success indicator;
            # WM_TIMER.wParam and KillTimer use the ID we supplied.
            if not _set(hwnd, key, interval_ms, None):
                raise ct.WinError(ct.get_last_error())
            _ACTIVE[self._owner, hwnd, key] = self
            self._class = name
            self.hwnd, self.timer_id, self._callback, self.error = hwnd, key, callback, None
        except BaseException:
            _ACTIVE.pop((self._owner, hwnd, key), None)
            if hwnd:
                _untag(hwnd, _TAG)
                _destroy(hwnd)
            _unregister(name, _instance)
            raise

    def _tick(self):
        self._check_owner()
        key = self.timer_id
        if self._busy or not key:
            return  # VC may pump messages during placement or a status update.
        self._busy = True
        try:
            self._callback()
        except BaseException as error:
            # A terminal read may already have rearmed placement. An old
            # callback failure must not cancel that replacement.
            if self.timer_id == key:
                self.error = error
                self.stop()
                if self.on_error:
                    try:
                        self.on_error()
                    except BaseException as secondary:
                        self.error = secondary  # never unwind through USER32
        finally:
            self._busy = False

    def stop(self):
        self._check_owner()
        hwnd, key = self.hwnd, self.timer_id
        if not key:
            return
        _ACTIVE.pop((self._owner, hwnd, key), None)
        name = self._class
        self.hwnd = self.timer_id = self._callback = self._class = None
        if _read_tag(hwnd, _TAG) == key:
            if not _kill(hwnd, key) and self.error is None:
                self.error = ct.WinError(ct.get_last_error())
            _untag(hwnd, _TAG)
            if not _destroy(hwnd) and self.error is None:
                self.error = ct.WinError(ct.get_last_error())
        if not _unregister(name, _instance) and self.error is None:
            self.error = ct.WinError(ct.get_last_error())
