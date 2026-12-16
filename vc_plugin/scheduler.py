"""The VC command thread owns both registration and each 30 ms placement slice."""
import ctypes as ct
import sys
import threading

_ACTIVE = {}
WM_TIMER = 0x0113

if sys.platform == "win32":
    _user = ct.WinDLL("user32", use_last_error=True)
    _Proc = ct.WINFUNCTYPE(None, ct.c_void_p, ct.c_uint, ct.c_size_t, ct.c_uint32)
    _set = _user.SetTimer
    _set.argtypes = [ct.c_void_p, ct.c_size_t, ct.c_uint, _Proc]
    _set.restype = ct.c_size_t
    _kill = _user.KillTimer
    _kill.argtypes = [ct.c_void_p, ct.c_size_t]
    _kill.restype = ct.c_int

    # KillTimer does not remove queued notifications. Never pass a temporary
    # Python callback to Windows. Retain this dispatcher for the module lifetime.
    @_Proc
    def _dispatch(hwnd, message, key, stamp):
        if hwnd or message != WM_TIMER:
            return
        timer = _ACTIVE.get((threading.get_ident(), key))
        if timer is not None:
            timer._tick()


class WinTimer:
    """Construct/start on the VC command thread. Session explicitly stops at EOF."""

    def __init__(self):
        self._owner = threading.get_ident()
        self._busy = False
        self._callback = None
        self.timer_id = None
        self.error = None

    def _check_owner(self):
        if threading.get_ident() != self._owner:
            raise RuntimeError("CAD2VC timer requires the registering UI thread")

    def start(self, callback, interval_ms=30):
        self._check_owner()
        if sys.platform != "win32":
            raise RuntimeError("Win32 message loop required")
        # The read-complete callback may explicitly stop then arm placement.
        # _busy still suppresses nested dispatch until the old slice returns.
        if self.timer_id:
            raise RuntimeError("timer already active")
        if not callable(callback) or type(interval_ms) is not int or not 10 <= interval_ms <= 60000:
            raise ValueError("invalid timer arguments")
        key = _set(None, 0, interval_ms, _dispatch)
        if not key:
            raise ct.WinError(ct.get_last_error())
        self.error = None
        self._callback = callback
        self.timer_id = key
        _ACTIVE[self._owner, key] = self

    def _tick(self):
        if self._busy or not self.timer_id:
            return  # VC can pump messages while loading assets.
        self._busy = True
        try:
            self._callback()
        except BaseException as error:
            # Never unwind through USER32. Session owns normal rollback.
            self.error = error
            self.stop()
        finally:
            self._busy = False

    def stop(self):
        self._check_owner()
        key = self.timer_id
        if key:
            _ACTIVE.pop((self._owner, key), None)
            self.timer_id = self._callback = None
            if not _kill(None, key) and self.error is None:
                self.error = ct.WinError(ct.get_last_error())
