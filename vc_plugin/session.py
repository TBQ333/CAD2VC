"""Thread-affine coordinator for background recognition and GUI-thread commit."""
import threading

from .blueprint import Blueprint, ContractError, require
from .engine_runner import EngineJob


class Session:
    def __init__(self, placement, timer=None, hud=None, opener=None):
        self.placement = placement
        self.timer = timer
        self.hud = hud
        self.opener = opener
        self.blueprint = None
        self.state = "IDLE"
        self.error = None
        self._owner = threading.get_ident()
        self._job = None
        self._placed_groups = set()
        self.skipped_assets = {}
        self._batch_groups = set()
        self._cancel_requested = False
        self._close_requested = False
        self._in_tick = False

    def _thread(self):
        require(threading.get_ident() == self._owner, "SESSION_THREAD")

    def _ready(self):
        self._thread()
        self._reap_cancelled()
        require(not self._close_requested, "SESSION_CLOSED")
        require(self.state not in ("READING", "PLACING", "CANCELLING") and
                not getattr(self.placement,"busy",False), "SESSION_BUSY")

    def _accept_source_change(self, bp=None):
        if self._placed_groups:
            require(bp is not None and self.blueprint is not None and bp.digest == self.blueprint.digest,
                    "CLEAR_EXISTING_MANAGED_FIRST")

    def load(self, path, expected_sha=None):
        """Explicit synchronous import, used by headless review; native CAD flow uses start()."""
        self._ready()
        bp = Blueprint.load(path, expected_sha)
        self._accept_source_change(bp)
        self.blueprint = bp
        self.state, self.error = "READY", None
        return bp

    def load_blueprint(self, bp):
        self._ready()
        require(isinstance(bp, Blueprint), "BLUEPRINT_REQUIRED")
        self._accept_source_change(bp)
        self.blueprint = bp
        self.state, self.error = "READY", None
        return bp

    def start(self, input_path, workspace, package_dir, topview_db=None, *, auto=False, **engine_options):
        self._ready()
        self._accept_source_change()
        job = EngineJob(input_path, workspace, package_dir, topview_db, **engine_options)
        self.blueprint = None
        self._auto_after_read = bool(auto)
        self.skipped_assets = {}
        self._cancel_requested = False
        self._job = job
        self.state, self.error = "READING", None
        try:
            self._start_timer()
            require(not self._close_requested and not self._cancel_requested, "SESSION_CLOSED")
            job.start()
            self._hud("读取 CAD", 0, 0)
        except Exception:
            job.cancel()
            self._job = None
            self.state, self.error = "FAILED", "TIMER_START_FAILED"
            self._stop_ui()
            raise ContractError("TIMER_START_FAILED") from None
        return job

    def _start_timer(self):
        if self.timer is not None:
            require(self.timer.start(self.tick, interval_ms=30) is not False, "TIMER_UNAVAILABLE")

    def _hud(self, stage, done, total):
        if self.hud is not None:
            try:
                self.hud.show(stage, done, total)
            except Exception:
                # Presentation failure must not start a GUI fallback or
                # interfere with an in-flight transaction.
                pass

    def _stop_ui(self):
        if self.timer is not None:
            try:
                self.timer.stop()
            except Exception:
                pass
        if self.hud is not None:
            try:
                self.hud.close()
            except Exception:
                pass

    def _batch(self, group_ids=None, confirm=False):
        self._ready()
        require(self.blueprint is not None, "BLUEPRINT_REQUIRED")
        rows = self.blueprint.batch(group_ids, confirm=confirm)
        self.skipped_assets = {}
        # This runs before begin() and any mutation, on already-authorized
        # geometry. Never catch/retry native failures after the barrier.
        check = getattr(self.placement.host,"catalog_problem",None)
        if callable(check) and not confirm:
            reasons = {}
            for row in rows:
                if row["role"] != "equipment":
                    continue
                key = row["equipment"]["vcCatalogHint"]
                if key not in reasons:
                    reasons[key] = check(key)
                if reasons[key]:
                    self.skipped_assets[row["groupId"]] = reasons[key]
            if self.skipped_assets:
                require(all(r["role"] == "equipment" for r in rows if r["groupId"] in self.skipped_assets),
                        "MIXED_ASSET_GROUP")
                rows = tuple(r for r in rows if r["groupId"] not in self.skipped_assets)
                require(bool(rows), "NO_EXACT_LOCAL_ASSET")
        self._cancel_requested = False
        self._batch_groups = {row["groupId"] for row in rows}
        require(not self._batch_groups.intersection(self._placed_groups), "GROUP_ALREADY_PLACED")
        require(all(row.get("peerGroupId", row["groupId"]) in self._batch_groups.union(self._placed_groups)
                    for row in rows), "OPENING_PEER_NOT_PLACED")
        self.placement.begin(rows)
        self.state, self.error = "PLACING", None
        try:
            require(not self._close_requested and not self._cancel_requested, "SESSION_CLOSED")
            self._start_timer()
        except Exception:
            message = "TIMER_UNAVAILABLE"
            try:
                self.placement.cancel()
            except Exception:
                message = "PLACEMENT_ROLLBACK_REQUIRED"
            self._batch_groups.clear()
            self.state, self.error = "FAILED", message
            self._stop_ui()
            raise ContractError(message) from None
        self._hud("装配", 0, len(rows))
        return len(rows)

    def place_verified(self):
        self._ready()
        require(self.blueprint is not None, "BLUEPRINT_REQUIRED")
        groups = tuple(g for g,row in self.blueprint.groups.items()
                       if row["status"] == "VERIFIED" and g not in self._placed_groups)
        return self._batch(groups)

    def confirm_group(self, group_id):
        return self._batch((group_id,), confirm=True)

    def tick(self):
        """Single timer slice; only the session owner may read/write the VC host."""
        self._thread()
        if self._close_requested or self._in_tick:
            return True
        self._in_tick = True
        try:
            return self._tick()
        finally:
            self._in_tick = False
            if (self._close_requested or self._cancel_requested) and (self.state == "PLACING" or getattr(self.placement,"busy",False)):
                try:
                    self._rollback()
                except ContractError:
                    pass

    def _tick(self):
        if self.state in ("READING", "CANCELLING"):
            try:
                bp = self._job.poll()
                if bp is None:
                    self._hud("正在取消" if self.state=="CANCELLING" else "读取 CAD", 0, 0)
                    return False
                if (self.state == "READING" and self._auto_after_read and
                        getattr(getattr(self.placement, "host", None), "indexing", False)):
                    self._hud("核验本机设备索引", 0, 0)
                    return False
                self._job = None
                current = self.state == "READING" and not self._close_requested and not self._cancel_requested
                self.state = "READY" if current else "CANCELLED"
                self._stop_ui()
                if current and not self._close_requested:
                    self.blueprint = bp
                    if self._auto_after_read:
                        self.place_verified()
                        return False
                return True
            except Exception as exc:
                if self._job is not None:
                    self._job.cancel()
                self._job = None
                self.error = str(exc) if isinstance(exc,ContractError) else "ENGINE_POLL_FAILED"
                self.state = "CANCELLED" if self._cancel_requested else "FAILED"
                self._stop_ui()
                return True
        if self.state != "PLACING":
            return True
        try:
            done = self.placement.step(max_items=1)
            if self._close_requested or self._cancel_requested:
                if done:
                    # The last native mutation may synchronously close the
                    # panel after the commit began. Undo only this new batch.
                    self._undo_late_commit()
                return True
            at,size = self.placement.progress
            self._hud("装配", at, size)
            if done:
                self._placed_groups.update(self._batch_groups)
                self._batch_groups.clear()
                self.state = "COMPLETED_WITH_ISSUES" if self.placement.last_diagnostics or self.skipped_assets else "COMPLETE"
                self._stop_ui()
                return True
            return False
        except Exception:
            # Placement.step owns the rollback. Never silently retry uncertain
            # native deletion, and never report a clean rollback on a held world.
            self._batch_groups.clear()
            self.state = "FAILED"
            self.error = self._placement_error()
            self._stop_ui()
            return True

    def _undo_late_commit(self):
        remaining = set(self._batch_groups)
        try:
            for group in sorted(self._batch_groups):
                self.placement.undo_group(group)
                remaining.remove(group)
        except Exception:
            self.state,self.error = "FAILED","PLACEMENT_ROLLBACK_REQUIRED"
            self._placed_groups.update(remaining)
        else:
            self.state,self.error = "CANCELLED",None
        finally:
            self._batch_groups.clear()
            self._stop_ui()

    def _placement_error(self):
        diagnostics = tuple(getattr(self.placement,"last_diagnostics",()))
        if getattr(self.placement,"busy",False) or "ROLLBACK_VERIFICATION_FAILED" in diagnostics:
            return "PLACEMENT_ROLLBACK_REQUIRED"
        if "UNPROVEN_NATIVE_MUTATION" in diagnostics:
            return "UNPROVEN_NATIVE_MUTATION"
        if any(isinstance(d,str) and ("catalog" in d.lower() or "asset" in d.lower()) for d in diagnostics):
            return "CATALOG_ASSET_UNAVAILABLE"
        if any(isinstance(d,str) and "world" in d.lower() for d in diagnostics):
            return "PLACEMENT_WORLD_UNAVAILABLE"
        return "PLACEMENT_REJECTED"

    def _rollback(self):
        try:
            self.placement.cancel()
        except Exception:
            self.state, self.error = "FAILED", "PLACEMENT_ROLLBACK_REQUIRED"
            raise ContractError("PLACEMENT_ROLLBACK_REQUIRED") from None
        else:
            self.state, self.error = "CANCELLED", None
        finally:
            self._batch_groups.clear()
            self._stop_ui()

    def cancel(self):
        self._thread()
        self._cancel_requested = True
        self._auto_after_read = False
        if self.state in ("READING", "CANCELLING") and self._job is not None:
            self._job.cancel()
            self.state = "CANCELLING"
            return
        if self.state == "PLACING" or getattr(self.placement,"busy",False):
            if self._in_tick:
                # Native callbacks can be reentrant while a setter is active.
                # Stop scheduling now; rollback only after it returns.
                self._stop_ui()
            else:
                self._rollback()

    def _reap_cancelled(self):
        if self.state != "CANCELLING" or self._job is None or self._job.running:
            return
        try:
            # Completed late results are discarded, never installed.
            self._job.poll()
        except ContractError as exc:
            if str(exc) not in ("ENGINE_CANCELLED",):
                self.state,self.error = "FAILED",str(exc)
        finally:
            self._job = None
        if self.state == "CANCELLING":
            self.state,self.error = "CANCELLED",None

    def reopen(self):
        self._thread()
        require(not self._in_tick, "SESSION_BUSY")
        self._reap_cancelled()
        self._close_requested = False
        if self.state != "CANCELLING":
            self._cancel_requested = False

    def clear(self):
        self._ready()
        count = self.placement.clear()
        self._placed_groups.clear()
        return count

    def undo_group(self, group_id):
        self._ready()
        require(self.blueprint is not None and group_id in self.blueprint.groups, "UNKNOWN_GROUP")
        count = self.placement.undo_group(group_id)
        self._placed_groups.discard(group_id)
        return count

    def pick_issue(self, issue_id, open_slice=False):
        self._ready()
        require(self.blueprint is not None, "BLUEPRINT_REQUIRED")
        record = self.blueprint.issues.get(issue_id)
        require(record is not None, "UNKNOWN_ISSUE")
        x,y = record["positionMm"]
        target = self.blueprint.slice(issue_id) if open_slice else None
        if target is not None:
            require(self.opener is not None, "SLICE_VIEWER_UNAVAILABLE")
        moved = self.placement.navigate(x,y)
        if target is not None:
            self.opener(target)
        return moved

    def close(self):
        self._thread()
        self._close_requested = True
        self._stop_ui()
        self.cancel()
