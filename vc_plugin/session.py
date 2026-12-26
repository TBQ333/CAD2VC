"""Thread-affine coordinator for background recognition and GUI-thread commit."""
import threading
import time

from .blueprint import Blueprint, ContractError, require
from .engine_runner import EngineJob


class Session:
    def __init__(self, placement, timer=None, hud=None, opener=None):
        self.placement = placement
        self.dimensions = None
        self.review = False
        self._review_pending = None
        self._pending_choices = {}
        self._search = self._manual_pending = None
        self.custom = {}
        self.choices = {}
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
        self._read_at = self._index_at = 0
        self.engine_ms = self.index_ms = self.index_demand = 0
        self._index_started = False
        self._index_args = ()
        self._preview_after_read = False
        self._dividers_after_read = False
        self._auto_after_read = False

    @property
    def status_stage(self):
        if self.state == "PLACING":
            return self.placement.stage
        return "核验本机设备索引" if self._index_started else "读取 CAD"

    def _cancel_index(self):
        self._index_started = False
        cancel = getattr(getattr(self.placement, "host", None), "cancel_index", None)
        if callable(cancel):
            cancel()

    def _wait_index(self, bp):
        if not self._auto_after_read:
            return False
        host = self.placement.host
        start = getattr(host, "index_local", None)
        if not callable(start):
            return False
        if not self._index_started:
            needed = bp.catalog_demand()
            if not needed:
                return False
            self.index_demand = len(needed)
            self._index_at = time.monotonic()
            self._index_started = True
            start(*self._index_args, demanded_ids=needed)
        # The adapter polls its bounded, file-only worker and expires stale
        # generations. Never enumerate ZIPs or join a worker on this thread.
        self.index_ms = round((time.monotonic()-self._index_at)*1000)
        if getattr(host, "indexing", False):
            self._hud(self.status_stage, 0, 0)
            return True
        self._index_started = False
        return False

    def _thread(self):
        require(threading.get_ident() == self._owner, "SESSION_THREAD")

    def _ready(self):
        self._thread()
        self._reap_cancelled()
        require(not self._close_requested, "SESSION_CLOSED")
        require(self.state not in ("READING", "PLACING", "CANCELLING", "INDEXING") and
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
        self._cancel_index()
        self.blueprint = bp
        self.state, self.error = "READY", None
        return bp

    def load_blueprint(self, bp):
        self._ready()
        require(isinstance(bp, Blueprint), "BLUEPRINT_REQUIRED")
        self._accept_source_change(bp)
        self._cancel_index()
        self.blueprint = bp
        self.state, self.error = "READY", None
        return bp

    def start(self, input_path, workspace, package_dir, topview_db=None, *,
              auto=False, preview=False, with_dividers=False, asset_index="", **engine_options):
        self._ready()
        require(not (auto and preview) and (not with_dividers or auto), "CONFLICTING_PLACEMENT_MODE")
        self._accept_source_change()
        self._cancel_index()
        self.engine_ms = self.index_ms = self.index_demand = 0
        self._read_at = time.monotonic()
        self._index_args = (package_dir, asset_index, workspace)
        self._preview_after_read = bool(preview)
        if self.dimensions is not None:
            engine_options.setdefault("dimensions", self.dimensions)
        if self.review or with_dividers:
            engine_options.setdefault("review", True)
        self._dividers_after_read = bool(with_dividers)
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

    def preview_summary(self):
        self._thread()
        profile = getattr(self.blueprint, "dimensions", None) or self.dimensions
        if profile is None:
            text = "结构预览：墙柱默认高 3000 mm、围栏 2000 mm，地面 0；不含设备，可清场"
        else:
            text = "结构预览（mm） 墙 {wall}、柱 {column}、栏 {fence}、门净高 {door}，不含设备，可清场".format(**profile)
        if self._placed_groups:
            return text + "；已有托管组，请先清场再分析或布置"
        if self.blueprint is None:
            return text
        try:
            counts, held = self.blueprint.preview_counts()
        except ContractError:
            return text + "；蓝图未通过安全门禁"
        return text + "；待放墙 {}、柱 {}、围栏 {}，暂留 {} 件".format(
            counts["walls"], counts["columns"], counts["fences"], held)

    def place_safe_preview(self):
        """Only the explicit structure-preview command authorizes default heights."""
        return self._batch(preview=True)

    def _batch(self, group_ids=None, confirm=False, preview=False, *, divider_ids=()):
        self._ready()
        require(self.blueprint is not None, "BLUEPRINT_REQUIRED")
        if preview:
            self._accept_source_change()
        rows = (self.blueprint.preview_batch() if preview
                else self.blueprint.batch(group_ids, confirm=confirm))
        # Two independent permissions, one native transaction and rollback.
        if divider_ids:
            rows += self.blueprint.batch(divider_ids, confirm=True)
        self.skipped_assets = {}
        # This runs before begin() and any mutation, on already-authorized
        # geometry. Never catch/retry native failures after the barrier.
        check = getattr(self.placement.host,"catalog_problem",None)
        if callable(check) and not confirm and not preview:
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
        return self._begin_rows(rows)

    def _begin_rows(self, rows, choices=None, replacing=False):
        self._pending_choices = dict(choices or {})
        self._cancel_requested = False
        self._batch_groups = {row["groupId"] for row in rows}
        if replacing:
            require(self._batch_groups == set(self._pending_choices) and
                    self._batch_groups <= self._placed_groups and self._batch_groups <= self.choices.keys(),
                    "REPLACE_PLACED_ONLY")
        else:
            require(not self._batch_groups.intersection(self._placed_groups), "GROUP_ALREADY_PLACED")
        present = self._batch_groups | self._placed_groups
        require(all(row.get("peerGroupId", row["groupId"]) in present
                    for row in rows), "OPENING_PEER_NOT_PLACED")
        if replacing:
            self.placement.begin(rows, replacing=True)
        else:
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
        self._hud(self.status_stage, *self.placement.stage_progress)
        return len(rows)

    def place_verified(self, *, with_dividers=False):
        self._ready()
        require(self.blueprint is not None, "BLUEPRINT_REQUIRED")
        groups = tuple(g for g,row in self.blueprint.groups.items()
                       if row["status"] == "VERIFIED" and g not in self._placed_groups)
        if with_dividers:
            pending = tuple(g for g in self.blueprint.divider_groups() if g not in self._placed_groups)
            if pending and not groups:
                return self._batch(pending, confirm=True)
            return self._batch(groups, divider_ids=pending)
        return self._batch(groups)

    def confirm_group(self, group_id):
        return self._batch((group_id,), confirm=True)

    def confirm_dividers(self):
        self._ready()
        require(self.blueprint is not None, "BLUEPRINT_REQUIRED")
        groups = [g for g in self.blueprint.divider_groups() if g not in self._placed_groups]
        require(groups, "NO_PENDING_DIVIDERS")
        return self._batch(groups, confirm=True)

    def confirm_outlines(self):
        self._ready()
        require(self.blueprint is not None, "BLUEPRINT_REQUIRED")
        groups = [g for g in self.blueprint.outline_groups() if g not in self._placed_groups]
        require(groups, "NO_PENDING_OUTLINES")
        return self._batch(groups, confirm=True)

    def find_models(self, root, query, callback, remembered_key=None):
        self._ready()
        from .vc_host import model_choices
        canceled=threading.Event()
        box=[]
        def scan():
            try:
                if remembered_key and not query.lower().endswith(".vcmx"):
                    from .vc_host import _local_file, _digest_model
                    rows=[r for r in model_choices(root,remembered_key,lambda:not canceled.is_set())
                          if r["key"]==remembered_key and r["path"]==query]
                    for r in rows:
                        with _local_file(r["path"]).open("rb") as stream:r["sha"]=_digest_model(stream)
                else:
                    rows=model_choices(root,query,lambda:not canceled.is_set())
            except Exception:
                rows=[]
            if not canceled.is_set():box.append(rows)
        worker=threading.Thread(target=scan,daemon=True,name="CAD2VC local catalog search")
        self._search=(worker,canceled,box,callback)
        self.state,self.error="INDEXING",None
        self._index_at=time.monotonic()
        self._index_started=True
        self.index_ms=0
        self._cancel_requested=False
        try:
            worker.start()
            self._start_timer()
        except Exception:
            self.cancel()
            raise ContractError("ASSET_INDEX_UNAVAILABLE") from None

    def confirm_equipment(self, choices, asset_index=None, *, replacing=False, manual=None):
        self._ready()
        require(self.blueprint is not None, "BLUEPRINT_REQUIRED")
        rows = self.blueprint.equipment_batch(choices,manual) if manual else self.blueprint.equipment_batch(choices)
        if replacing:
            require(all(g in self.choices and (manual or self.choices[g]!=c) for g,c in choices.items()), "REPLACE_PLACED_ONLY")
        else:
            require(not self._placed_groups.intersection(choices), "GROUP_ALREADY_PLACED")
        needed = tuple(dict.fromkeys(row["equipment"]["vcCatalogHint"] for row in rows if "equipment" in row))
        self._manual_pending=dict(manual) if manual else None
        if not needed:
            return self._begin_rows(rows, choices, replacing)
        host = self.placement.host
        if self._index_args and callable(getattr(host, "index_local", None)):
            root, explicit, home = self._index_args
            self._cancel_requested = False
            self._review_pending = (rows, choices.copy(), needed, replacing)
            self._index_at = time.monotonic()
            self.index_ms, self.index_demand = 0, len(needed)
            self._index_started = True
            self.state, self.error = "INDEXING", None
            try:
                options={"manual":self._manual_pending} if manual else {}
                started=host.index_local(root, explicit if asset_index is None else asset_index, home, demanded_ids=needed,**options)
                if manual and started is False:raise ContractError("ASSET_INDEX_UNAVAILABLE")
                self._start_timer()
                self._hud(self.status_stage, 0, 0)
            except Exception:
                self._cancel_index()
                self._review_pending = None
                self._stop_ui()
                self.state, self.error = "FAILED", "ASSET_INDEX_UNAVAILABLE"
                raise ContractError(self.error) from None
            return len(rows)
        require(not manual,"ASSET_INDEX_UNAVAILABLE")
        return self._confirm_indexed(rows, choices, needed, replacing)

    def _confirm_indexed(self, rows, choices, needed, replacing=False):
        check = getattr(self.placement.host, "catalog_problem", None)
        if not callable(check) or not all(check(k) is None for k in needed):
            stats = getattr(self.placement.host,"asset_stats",{})
            if isinstance(stats,dict) and stats.get("timed_out"):
                raise ContractError("DEVICE_INDEX_TIMEOUT")
            raise ContractError("NO_SIMILAR_LOCAL_ASSET")
        return self._begin_rows(rows, choices, replacing)

    def _review_tick(self):
        self.index_ms = round((time.monotonic()-self._index_at)*1000)
        if self._search:
            worker,canceled,box,callback=self._search
            if worker.is_alive():
                self._hud("查找本机模型",0,0)
                return False
            self._search=None
            self._index_started=False
            self._stop_ui()
            if canceled.is_set():return True
            try:
                require(box and box[0],"NO_SIMILAR_LOCAL_ASSET")
                callback(box[0])
                self.state,self.error="READY",None
            except Exception as exc:
                self.state,self.error="FAILED",str(exc) if isinstance(exc,ContractError) else "MODEL_SEARCH_FAILED"
            return True
        if self.placement.host.indexing:
            self._hud(self.status_stage, 0, 0)
            return False
        self._index_started = False
        pending, self._review_pending = self._review_pending, None
        self._stop_ui()
        if self._close_requested or self._cancel_requested:
            self.state = "CANCELLED"
            return True
        try:
            self._confirm_indexed(*pending)
            return False
        except Exception as exc:
            self.state = "FAILED"
            self.error = str(exc) if isinstance(exc, ContractError) else "MODEL_PLACEMENT_REJECTED"
            return True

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
        if self.state == "INDEXING":
            return self._review_tick()
        if self.state in ("READING", "CANCELLING"):
            try:
                bp = self._job.poll()
                if bp is None:
                    self._hud("正在取消" if self.state=="CANCELLING" else "读取 CAD", 0, 0)
                    return False
                if self.state == "READING":
                    require(bp.engine_version == "0.3.1", "ENGINE_RECEIPT_VERSION")
                if not self._index_started:
                    self.engine_ms = round((time.monotonic()-self._read_at)*1000)
                if self.state == "READING" and self._wait_index(bp):
                    return False
                self._job = None
                current = self.state == "READING" and not self._close_requested and not self._cancel_requested
                self.state = "READY" if current else "CANCELLED"
                self._stop_ui()
                if current and not self._close_requested:
                    self.blueprint = bp
                    if self._preview_after_read:
                        self.place_safe_preview()
                        return False
                    if self._auto_after_read:
                        if self._dividers_after_read:
                            self.place_verified(with_dividers=True)
                        else:
                            self.place_verified()
                        return False
                return True
            except Exception as exc:
                if self._job is not None:
                    self._job.cancel()
                self._job = None
                self._cancel_index()
                if isinstance(exc, ContractError):
                    self.error = str(exc)
                elif self.blueprint is not None:
                    self.error = "PLACEMENT_START_FAILED"
                else:
                    self.error = "ENGINE_POLL_FAILED"
                self.state = "CANCELLED" if self._cancel_requested else "FAILED"
                self._stop_ui()
                return True
        if self.state != "PLACING":
            return True
        try:
            done = self.placement.step(max_items=8, budget_ms=8,
                                       should_stop=lambda: self._cancel_requested or self._close_requested)
            if self._close_requested or self._cancel_requested:
                if done:
                    # The last native mutation may synchronously close the
                    # panel after the commit began. Undo only this new batch.
                    self._undo_late_commit()
                return True
            at,size = self.placement.stage_progress
            self._hud(self.status_stage, at, size)
            if done:
                self._placed_groups.update(self._batch_groups)
                for group,code in self._pending_choices.items():
                    self.custom.pop(group,None)
                    if code.startswith("U"):
                        self.custom[group]=dict(self._manual_pending,turn=-1 if code=="UA" else int(code[1]))
                self._manual_pending=None
                self.choices.update(self._pending_choices)
                self._pending_choices.clear()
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
            if "REPLACEMENT_INCOMPLETE" in getattr(self.placement,"last_diagnostics",()):
                self.error="REPLACEMENT_INCOMPLETE"
                for group in self._pending_choices:
                    self.choices.pop(group,None)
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
        if "NATIVE_MESH_READBACK_FAILED" in diagnostics:
            return "NATIVE_MESH_READBACK_FAILED"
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

    def fail_tick(self):
        """Fault barrier for errors escaping the command-panel timer callback."""
        self._thread()
        self._stop_ui()
        self._cancel_index()
        if self._job is not None:
            self._job.cancel()
            self._job = None
        if self.state == "PLACING" or getattr(self.placement, "busy", False):
            try:
                self._rollback()
            except ContractError:
                return
        if self.state != "FAILED":
            self.state, self.error = "FAILED", "TIMER_CALLBACK_FAILED"

    def cancel(self):
        self._thread()
        self._cancel_requested = True
        self._cancel_index()
        if self.state == "INDEXING":
            if self._search:
                self._search[1].set()
                self._search=None
            self._review_pending = None
            self.state, self.error = "CANCELLED", None
            self._stop_ui()
            return
        self._preview_after_read = False
        self._dividers_after_read = False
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
        was_closed = self._close_requested
        self._close_requested = False
        if was_closed and self.state == "CANCELLING" and self._job is not None:
            try:
                self._start_timer()
            except Exception:
                self.fail_tick()
        if self.state != "CANCELLING":
            self._cancel_requested = False

    def clear(self):
        self._ready()
        count = self.placement.clear()
        self._placed_groups.clear()
        self.custom.clear()
        self.choices.clear()
        self._pending_choices.clear()
        self.skipped_assets = {}
        self.state, self.error = ("READY" if self.blueprint is not None else "IDLE"), None
        return count

    def undo_group(self, group_id):
        self._ready()
        require(self.blueprint is not None and group_id in self.blueprint.groups, "UNKNOWN_GROUP")
        self.blueprint.authorize_undo_group(group_id, self.placement.managed_owner_ids())
        count = self.placement.undo_group(group_id)
        self._placed_groups.discard(group_id)
        self.custom.pop(group_id,None)
        self.choices.pop(group_id, None)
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
