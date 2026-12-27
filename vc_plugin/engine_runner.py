"""Off-GUI process supervisor. Owns only its isolated local temporary run."""
import hashlib
import os
from pathlib import Path
from queue import Empty, Queue
import subprocess
import tempfile
import threading
import time

from .blueprint import Blueprint, ContractError, profile_mm, require, safe_path

_SOURCE_MAX = 2 * 1024 * 1024 * 1024


def discover_engine(package_dir, *, engine=None, dotnet=None):
    root = safe_path(package_dir, directory=True)
    if engine is not None:
        candidate = safe_path(engine)
        require(candidate.name.lower() in ("cad2vc.exe", "cad2vc.dll"), "ENGINE_NAME")
        try:
            candidate.relative_to(root)
        except ValueError:
            raise ContractError("ENGINE_OUTSIDE_PACKAGE") from None
    else:
        candidate = next((p for p in (root/"bin"/"CAD2VC.exe", root/"bin"/"CAD2VC.dll",
                                     root/"engine"/"CAD2VC.exe", root/"engine"/"CAD2VC.dll")
                          if p.exists()), None)
        require(candidate is not None, "ENGINE_NOT_INSTALLED")
        candidate = safe_path(candidate)
    if candidate.suffix.lower() == ".exe":
        return (str(candidate),)
    for suffix in (".runtimeconfig.json", ".deps.json"):
        safe_path(candidate.with_name(candidate.stem+suffix))
    if dotnet is None:
        # Developer DLL mode only. The portable bundle is self-contained
        # and never needs a system runtime or PATH-based discovery.
        programs = os.environ.get("ProgramW6432") or os.environ.get("ProgramFiles")
        require(os.name == "nt" and programs, "DOTNET_PATH_REQUIRED")
        dotnet = Path(programs)/"dotnet"/"dotnet.exe"
    host = safe_path(dotnet)
    require(host.name.lower() == ("dotnet.exe" if os.name == "nt" else "dotnet"), "DOTNET_NAME")
    return str(host), str(candidate)


def discover_topview(package_dir, explicit=None):
    """Return an optional vetted local read-only catalog path, never search."""
    if explicit is not None:
        try:
            candidate = safe_path(explicit)
            require(candidate.suffix.lower() == ".sqlite", "CATALOG_TYPE")
            return candidate
        except ContractError:
            # Preserve the earlier optional explicit override behavior.
            return None
    root = safe_path(package_dir, directory=True)
    cache = root/"cache"
    try:
        cache.lstat()
    except FileNotFoundError:
        return None
    cache = safe_path(cache, directory=True)
    candidate = cache/"prebuilt_topview.sqlite"
    try:
        candidate.lstat()
    except FileNotFoundError:
        return None
    return safe_path(candidate)


def _copy_source(src, dst, stop, deadline):
    sha = hashlib.sha256()
    with src.open("rb") as original:
        initial = os.fstat(original.fileno())
        require(0 < initial.st_size <= _SOURCE_MAX, "INPUT_SIZE")
        require(initial.st_ino != 0, "INPUT_IDENTITY_UNAVAILABLE")
        def signature(s):
            return s.st_dev, s.st_ino, s.st_size, s.st_mtime_ns, s.st_ctime_ns
        with dst.open("xb") as copy:
            total = 0
            while True:
                if stop.is_set():
                    raise ContractError("ENGINE_CANCELLED")
                if time.monotonic() >= deadline:
                    raise ContractError("ENGINE_TIMEOUT")
                block = original.read(1024*1024)
                if not block:
                    break
                total += len(block)
                require(total <= _SOURCE_MAX, "INPUT_SIZE")
                copy.write(block)
                sha.update(block)
        expected = signature(initial)
        require(total == initial.st_size and signature(os.fstat(original.fileno())) == expected,
                "INPUT_CHANGED")
        # On Windows, Python 3.14's pathname stat may expose creation time
        # in st_ctime while fstat on a real handle returns change time. Keep
        # identity/timestamps strict by comparing handles with the same API.
        # Re-read the resolved local path and bind both observations to SHA.
        check = hashlib.sha256()
        verified_size = 0
        with safe_path(src).open("rb") as current:
            require(signature(os.fstat(current.fileno())) == expected, "INPUT_CHANGED")
            while True:
                require(not stop.is_set(), "ENGINE_CANCELLED")
                require(time.monotonic() < deadline, "ENGINE_TIMEOUT")
                block = current.read(1024*1024)
                if not block:
                    break
                verified_size += len(block)
                require(verified_size <= total, "INPUT_CHANGED")
                check.update(block)
            require(verified_size == total and check.digest() == sha.digest() and
                    signature(os.fstat(current.fileno())) == signature(os.fstat(original.fileno())) == expected,
                    "INPUT_CHANGED")
            # The pathname could have been replaced during the second
            # content read. Confirm its identity once more on a fresh handle.
            # This is a bounded consistency check, not a filesystem lock.
            with safe_path(src).open("rb") as final:
                require(signature(os.fstat(final.fileno())) ==
                        signature(os.fstat(current.fileno())) ==
                        signature(os.fstat(original.fileno())) == expected, "INPUT_CHANGED")
    return sha.hexdigest()


class EngineJob:
    def __init__(self, input_path, workspace, package_dir, topview_db=None, *,
                 engine=None, dotnet=None, timeout=None, dimensions=None, review=False, ai=True, units=None):
        require(units in (None, "mm", "cm", "m", "in", "ft"), "INVALID_UNITS")
        self._units = units
        self._source = input_path
        self._workspace = workspace
        self._package = package_dir
        self._database = topview_db
        self._engine = engine
        self._dotnet = dotnet
        require(timeout is None or (type(timeout) in (int, float) and 0 < timeout <= 1800), "INVALID_TIMEOUT")
        self._dimensions = profile_mm(dimensions) if dimensions is not None else None
        self._review = review
        self._ai = review and ai
        self._timeout = timeout
        self._events = Queue(maxsize=1)
        self._stop = threading.Event()
        self._thread = None
        self._result = None

    def start(self):
        require(self._thread is None, "ENGINE_ALREADY_STARTED")
        self._thread = threading.Thread(target=self._worker, name="CAD2VC engine", daemon=True)
        self._thread.start()
        return self

    def cancel(self):
        self._stop.set()

    @property
    def running(self):
        return self._thread is not None and self._thread.is_alive()

    def poll(self):
        """Return None until completion, or the validated Blueprint; raise on failure."""
        if self._result is None:
            try:
                self._result = self._events.get_nowait()
            except Empty:
                return None
        if isinstance(self._result, Exception):
            raise self._result
        return self._result

    def _worker(self):
        process = None
        staged = None
        result = None
        ends = float("inf") if self._timeout is None else time.monotonic()+self._timeout
        try:
            source = safe_path(self._source)
            require(source.suffix.lower() in (".dwg", ".dxf"), "INPUT_TYPE")
            workspace = safe_path(self._workspace, directory=True)
            argv = discover_engine(self._package, engine=self._engine, dotnet=self._dotnet)
            home = safe_path(tempfile.mkdtemp(prefix="cad2vc-", dir=workspace), directory=True)
            staged = home/("source"+source.suffix.lower())
            sha = _copy_source(source, staged, self._stop, ends)
            dest = home/"blueprint.v1.json"
            cli = [*argv, "recognize", "--input", str(staged), "--output", str(dest),
                   "--svg-dir", str(home/"slices"), "--source-label", "CAD-INPUT"]
            if self._dimensions is not None:
                cli.extend(("--profile-mm", ",".join(map(str, self._dimensions.values()))))
            if self._review:
                cli.extend(("--review", "batch", "--ai", "on" if self._ai else "off"))
            if self._units:
                cli.extend(("--units", self._units))
            db = discover_topview(self._package, self._database)
            if db is not None:
                cli.extend(("--topview-db", str(db)))
            if self._stop.is_set():
                raise ContractError("ENGINE_CANCELLED")
            env = {k:v for k,v in os.environ.items() if k.upper() in ("SYSTEMROOT","WINDIR",
                    "PROGRAMFILES","PROGRAMW6432","PROGRAMDATA","USERPROFILE","LOCALAPPDATA","APPDATA")}
            env.update(TEMP=str(home), TMP=str(home), DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
            process = subprocess.Popen(cli, cwd=str(home), env=env, shell=False,
                                       stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                       stderr=subprocess.DEVNULL, close_fds=True,
                                       creationflags=getattr(subprocess,"CREATE_NO_WINDOW",0))
            while True:
                require(not self._stop.is_set(), "ENGINE_CANCELLED")
                require(time.monotonic() < ends, "ENGINE_TIMEOUT")
                try:
                    code = process.wait(timeout=.08)
                    break
                except subprocess.TimeoutExpired:
                    pass
            require(code == 0, "ENGINE_EXIT_" + str(code))
            result = Blueprint.load(dest, expected_sha=sha)
            result.load_semantic(self._ai)
            if self._dimensions is not None:
                require(result.dimensions == self._dimensions, "PROFILE_MISMATCH")
            require(not self._stop.is_set(), "ENGINE_CANCELLED")
        except ContractError as exc:
            result = exc
        except (OSError, ValueError, TypeError, OverflowError):
            result = ContractError("ENGINE_RUN_FAILED")
        except Exception:
            result = ContractError("ENGINE_CONTRACT_FAILED")
        finally:
            if process is not None and process.poll() is None:
                try:
                    process.kill()
                    process.wait(timeout=10)
                except (OSError, subprocess.TimeoutExpired):
                    result = ContractError("ENGINE_TERMINATION_UNCERTAIN")
            if staged is not None and staged.exists():
                try:
                    staged.unlink()
                except OSError:
                    result = ContractError("INPUT_CLEANUP_FAILED")
            self._events.put_nowait(result if result is not None else ContractError("ENGINE_RUN_FAILED"))
