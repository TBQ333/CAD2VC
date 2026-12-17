"""Native VC Python 3 command. Installed as a command, not run as a script."""
import os
from pathlib import Path
import sys
import stat
import threading
import time

import vcCore as vc

TITLE = "CAD2VC 一键布厂"
controller = None
cmd = None


def _path():
    injected = globals().get("CAD2VC_PLUGIN_ROOT")
    candidates = []
    if injected:
        candidates.append(Path(injected))
    file = globals().get("__file__")
    if file:
        candidates.append(Path(file).parent)
    if getattr(cmd, "FolderPath", None):
        candidates.append(Path(cmd.FolderPath))
    for candidate in candidates:
        for root in (candidate, candidate/"vc_plugin"):
            if root.name != "vc_plugin":
                continue
            clean = root.absolute()
            try:
                paths = (*clean.parents, clean, clean/"__init__.py", clean/"blueprint.py", clean/"session.py")
                if all(not stat.S_ISLNK((s:=p.lstat()).st_mode) and
                       not (getattr(s,"st_file_attributes",0)&0x400) for p in paths):
                    return clean
            except OSError:
                continue
    raise RuntimeError("CAD2VC_INSTALL_PATH")


class _RunLog:
    """UI-thread phase metrics only. No input paths, IDs, raw exceptions or text from CAD."""

    def __init__(self, path, safe):
        self.path, self.safe = path, safe
        self.started = time.monotonic()
        self.previous = None
        self.seen = set()
        self.failed = False

    def record(self, event, *, once=False, **counts):
        if self.failed or (once and event in self.seen):
            return
        self.seen.add(event)
        elapsed = round((time.monotonic() - self.started) * 1000)
        row = "{} ms={} tid={} ".format(event, elapsed, threading.get_native_id())
        try:
            row += " ".join("{}={}".format(k, int(v)) for k, v in counts.items())
            if os.path.lexists(self.path):
                self.safe(self.path)
            # Append only; do not follow or write through a user hard link.
            with self.path.open("ab") as out:
                before = os.fstat(out.fileno())
                if before.st_nlink != 1 or not os.path.samestat(before, self.safe(self.path).lstat()):
                    raise OSError("LOG_IDENTITY")
                out.write((row + "\n").encode("utf-8"))
        except Exception:
            self.failed = True

    def progress(self, s, host):
        state, stage = s.state, ""
        done = total = 0
        if state in ("READING", "PLACING"):
            stage = s.status_stage
        if state == "PLACING":
            done, total = s.placement.stage_progress
        if s.engine_ms or s.blueprint is not None or s.index_demand:
            self.record("ENGINE_DONE", once=True, engine_ms=s.engine_ms)
        tag = (state, stage, done // 25, bool(done))
        if self.previous == tag:
            return
        self.previous = tag
        stats = getattr(host, "asset_stats", {}) if s.index_demand else {}
        if state in ("PLACING", "COMPLETE", "COMPLETED_WITH_ISSUES") and s.placement.progress[0]:
            self.record("FIRST_PLACE", once=True, count=s.placement.progress[0])
        self.record(state + (" " + stage if stage else ""), steps=done, total_steps=total,
                    index_ms=s.index_ms, requested=s.index_demand, opened=stats.get("opened", 0),
                    verified=stats.get("verified", 0), timed_out=stats.get("timed_out", False))
        if state in ("COMPLETE", "COMPLETED_WITH_ISSUES", "FAILED", "CANCELLED"):
            self.record("MANAGED", **s.placement.managed_counts())


class _Timer:
    def __init__(self, native, refresh, view_key, fail):
        self.fail = fail
        self.native = native
        self.native.on_error = lambda: self.fail("TIMER_DISPATCH_FAILED")
        self.refresh = refresh
        self.view_key = view_key
        self.callback = None
        self._generation = None
        self.on_tick = None

    def start(self, callback, interval_ms=30):
        if self.callback is not None:
            raise RuntimeError("timer already active")
        view = self.view_key()
        previous_generation = self._generation
        generation = object()
        self._generation = generation

        def tick():
            if self.callback is not tick or view is None or self.view_key() is not view:
                return
            try:
                if self.on_tick:
                    self.on_tick()
                return callback()
            except BaseException:
                if self._generation is generation and self.view_key() is view:
                    self.fail("TIMER_CALLBACK_FAILED")
            finally:
                # Publish both terminal and rearmed (read -> placement)
                # states. Never update a closed or replacement view.
                if self.view_key() is view:
                    self.refresh()

        def abandon():
            if self._generation is generation:
                # The next generation never started. Let an in-flight
                # terminal callback from the previous one publish failure.
                self._generation = previous_generation
                self.callback = None

        self.callback = tick
        try:
            started = self.native.start(tick, interval_ms=interval_ms)
        except Exception:
            abandon()
            raise
        if started is False:
            abandon()
        return started

    def stop(self):
        self.callback = None
        self.native.stop()


class Panel:
    def __init__(self, root, app):
        from vc_plugin.blueprint import ContractError, safe_path
        from vc_plugin.placement import Placement
        from vc_plugin.scheduler import WinTimer
        from vc_plugin.session import Session
        from vc_plugin.vc_host import VcHost
        from vc_plugin.winui import ProgressHud

        self._safe = safe_path
        self._err = ContractError
        self.root = safe_path(root, directory=True)
        self.panel = vc.vcCommandPanel.new()
        self.panel.Title = TITLE
        self._buttons, self._bindings = [], []
        self._fields = {}
        self._view_token = object()
        self._overview_bp = self._preview_bp = None
        self._overview_key = self._overview_text = None
        self._overview_facts = {}, 0, None
        self._log = None
        self._host = VcHost(app)
        self.session = Session(Placement(self._host),
                               _Timer(WinTimer(), self.refresh, lambda: self._view_token,
                                      self._failed), ProgressHud(),
                               opener=lambda p: os.startfile(os.fspath(p)))
        self.session.review = True
        profile = self._load_profile()
        self.session.dimensions = profile
        self.session.timer.on_tick = lambda: self._record("FIRST_UI_TICK", once=True)
        self._close_callback = self.on_panel_cancel
        self.panel.setOnCancel(self._close_callback)
        for key, label, value in (
                ("drawing", "原始 DWG/DXF 本机路径", ""),
                ("heights", "墙高,柱高,栏高,门净高 (mm)", "{wall},{column},{fence},{door}".format(**profile)),
                ("widths", "占位高,单线墙厚 (mm)", "{proxy},{singleWidth}".format(**profile)),
                ("topview", "可选顶视库覆盖（空白优先包内库）", ""),
                ("assets", "本机资产索引 JSON（留空读缓存，不扫盘）", ""),
                ("group", "结构组 ID（确认或撤销）", ""),
                ("issue", "问题号（相机与局部 SVG）", ""),
                ("status", "CAD2VC 状态", "就绪；请填原始图纸路径"),
                ("overview", "组与问题摘要", ""),
                ("preview", "安全预览与默认高度", self.session.preview_summary())):
            p = cmd.Properties[label]
            if p is None:
                p = cmd.Properties.create(vc.vcPropertyType.STRING, label)
            p.Value = value
            self._fields[key] = p
        for text, action in (
                ("分析图纸（只读）", lambda:self.scan(False)),
                ("一键安全布置", self.auto),
                ("一键布置全部安全预览结构（墙+柱+围栏）", lambda: self.scan(False, preview=True)),
                ("确认所填预览组", lambda:self.session.confirm_group(self.value("group"))),
                ("撤销所填结构组", lambda:self.session.undo_group(self.value("group"))),
                ("导航所填问题", lambda:self.session.pick_issue(self.value("issue"))),
                ("打开所填问题的 15m 切片", lambda:self.session.pick_issue(self.value("issue"), True)),
                ("取消当前任务", self.session.cancel),
                ("清除本会话托管对象", self.session.clear),
                ("保存尺寸为本机默认", self._save_profile)):
            def callback(*_, action=action, text=text):
                view = self._view_token
                if view is None:
                    return False
                notice = None
                try:
                    result = action()
                    if text == "保存尺寸为本机默认":
                        notice = "已记住尺寸，下次分析时采用"
                    if text == "清除本会话托管对象":
                        self._record("CLEAR", removed=result, **self.session.placement.managed_counts())
                        notice = "已清除本会话托管对象 {} 件".format(result)
                except self._err as exc:
                    self._record("ACTION_REJECTED " + self._safe_code(str(exc)))
                    notice = self._safe_code(str(exc))
                except Exception:
                    self._record("ACTION_FAILED")
                    notice = "操作失败；请检查本会话托管对象"
                if self._view_token is view:
                    self.refresh()
                    if notice:
                        self._notice(notice)
                return False

            self._bindings.append(callback)
            # VC 5.2 cmdCountTriangles registers actions as property buttons.
            # Keep these in the scrolling area, not nine wide footer buttons.
            kind = getattr(vc.vcPropertyType, "BUTTON", None)
            if kind is None:
                button = self.panel.createButton(text, callback)
            else:
                button = cmd.Properties[text]
                if button is None:
                    button = cmd.Properties.create(kind, text)
                button.OnChanged.reset()
                button.OnChanged += callback
            self._buttons.append(button)

    @staticmethod
    def _safe_code(value):
        if not value or len(value) > 100 or any(c not in "ABCDEFGHIJKLMNOPQRSTUVWXYZ_0123456789-" for c in value):
            return "CAD2VC 操作未通过安全校验"
        help_text = {
            "CLEAR_EXISTING_MANAGED_FIRST": "已有托管组，请先清场再执行",
            "NO_SAFE_PREVIEW_STRUCTURES": "没有满足安全条件的预览结构，未放置",
            "NO_EXACT_LOCAL_ASSET": "未找到经核验的本机设备，未放置",
            "STRUCTURE_HARD_BLOCK": "本组含未通过物理安全核验的结构，未放置",
            "UNDO_DEPENDENCY_CLEAR_ALL": "本组与其他托管组共用结构，请一键清场",
            "SELECT_DWG_OR_DXF": "请填写原始 DWG 或 DXF 路径",
            "SESSION_BUSY": "任务进行中，请先取消或等待完成",
            "DIMENSION_FORMAT": "请分别填入 4 个和 2 个整数，用逗号分开，单位 mm",
            "DIMENSION_RANGE": "尺寸超出有效范围，请检查毫米数值",
            "DOOR_ABOVE_WALL": "门洞默认净高不能超过墙高",
        }
        return help_text.get(value, "CAD2VC 暂未执行") + "：" + value

    def _workspace(self):
        local = os.environ.get("LOCALAPPDATA")
        if not local:
            raise self._err("LOCAL_WORKSPACE_UNAVAILABLE")
        root = self._safe(local,directory=True)
        for part in ("CAD2VC", "runs"):
            root = root/part
            root.mkdir(exist_ok=True)
            root = self._safe(root,directory=True)
        return root

    def value(self, key):
        return str(self._fields[key].Value or "").strip().strip('"')

    def _load_profile(self):
        from vc_plugin.blueprint import DEFAULT_MM, profile_mm
        try:
            path = self._safe(Path(os.environ["LOCALAPPDATA"])/"CAD2VC"/"runs"/"dimensions.v1.txt")
            with path.open("r", encoding="ascii") as f:
                return profile_mm(f.read(80))
        except (self._err, KeyError, ValueError, OSError):
            return DEFAULT_MM.copy()

    def _profile(self):
        from vc_plugin.blueprint import profile_mm
        heights, widths = self.value("heights"), self.value("widths")
        if heights.replace("，", ",").count(",") != 3 or widths.replace("，", ",").count(",") != 1:
            raise self._err("DIMENSION_FORMAT")
        return profile_mm(heights + "," + widths)

    def _save_profile(self):
        import tempfile
        value = self._profile()
        home = self._workspace()
        target = home/"dimensions.v1.txt"
        if target.exists():
            self._safe(target)
        with tempfile.NamedTemporaryFile(mode="w", encoding="ascii", dir=home, delete=False) as f:
            f.write(",".join(map(str, value.values())))
        os.replace(f.name, target)
        if self.session.blueprint is None:
            self.session.dimensions = value

    def scan(self, auto, *, preview=False):
        drawing = self.value("drawing")
        if not drawing:
            raise self._err("SELECT_DWG_OR_DXF")
        home = self._workspace()
        if self.session.state not in ("READING", "PLACING", "CANCELLING"):
            self._log = _RunLog(home / "last_run.log", self._safe)
            self._record("CLICK_PREVIEW" if preview else ("CLICK_AUTO" if auto else "CLICK_ANALYSE"))
        self.session.dimensions = self._profile()
        self.session.start(drawing, home, self.root, self.value("topview") or None,
                           auto=auto, preview=preview, asset_index=self.value("assets"))

    def auto(self):
        # A path string is not an identity. Even a previously analysed file
        # is snapshotted and hashed again before a one-click placement.
        self.scan(True)

    def _record(self, event, **fields):
        if self._log:
            self._log.record(event, **fields)

    def _set(self, key, value):
        if self._view_token is None:
            return
        prop = self._fields[key]
        if prop.Value != value:
            prop.Value = value

    def _notice(self, value):
        try:
            self._set("status", value)
        except Exception:
            self._record("STATUS_WRITE_FAILED")
            try:
                self._set("overview", value)
            except Exception:
                self._record("OVERVIEW_WRITE_FAILED")

    def _failed(self, code):
        self._record(code)
        s = self.session
        if s.state in ("READING", "PLACING", "CANCELLING"):
            try:
                s.fail_tick()
            except Exception:
                self._record("CALLBACK_CLEANUP_FAILED")
        # Never retry a native mutation or erase a held-rollback warning.
        message = self._safe_code(s.error) if s.error else "请核对托管对象"
        self._notice("失败 · " + code + " · " + message)

    def _overview(self, bp, placed):
        # Committed native transactions, never analysed envelopes. Cache
        # diagnostic facts by blueprint and formatted counts by commit state.
        counts, groups, bodies = placed if placed is not None else ({}, frozenset(), 0)
        if self._overview_bp is not bp:
            preview, attention = {}, {}
            if bp is not None:
                try:
                    for row in bp.preview_batch():
                        if row["status"] == "USER_CONFIRMED" and row["role"] != "fence_post":
                            preview.setdefault(row["groupId"], set()).add(row["ownerId"])
                except self._err:
                    # No safety clearance means no actionable bulk preview.
                    pass
                for key, issue in bp.issues.items():
                    if issue["severity"] == "RED":
                        cause = (issue.get("groupId"), issue["code"], issue["summary"],
                                 tuple(issue["positionMm"]))
                        attention.setdefault(cause, key)
            first = (next((key for cause, key in attention.items() if cause[0] is None), None)
                     or next(iter(attention.values()), None))
            self._overview_facts = preview, len(attention), first
            self._overview_bp = bp
        key = bp, placed is not None, tuple(sorted(counts.items())), groups, bodies, len(self.session.skipped_assets)
        if self._overview_key != key:
            text = "已布置：墙 {} / 柱 {} / 围栏 {} / 门洞 {} / 设备 {}（本会话已提交）".format(
                counts.get("wall_body", 0), counts.get("column", 0), counts.get("fence_panel", 0),
                counts.get("opening", 0), counts.get("equipment", 0))
            if bodies:
                text += "；共 {} 个托管实体，门洞仅计已装配开口".format(bodies)
            if placed is None:
                text = "已布置：暂无法读取本会话托管计数"
            if bp is not None:
                preview, red, first = self._overview_facts
                pending = [len(owners) for group, owners in preview.items() if group not in groups]
                text += ("；可确认预览：{} 组（{} 件）".format(len(pending), sum(pending))
                         if placed is not None else "；可确认预览：暂不可核实")
                text += "；待关注红灯：{} 项".format(red)
                if first is not None:
                    text += "（可导航问题 {}）".format(first)
                if self.session.skipped_assets:
                    text += "；{} 个设备组未布置（本机资产未获核验）".format(len(self.session.skipped_assets))
            self._overview_key, self._overview_text = key, text
        return self._overview_text

    def refresh(self):
        if self._view_token is None:
            return
        try:
            self._refresh()
        except Exception:
            self._failed("PANEL_REFRESH_FAILED")

    def _refresh(self):
        s = self.session
        state = s.state
        chinese = {"IDLE": "就绪", "READY": "蓝图就绪", "PLACING": "分批装配中",
                   "COMPLETE": "已完成", "CANCELLING": "正在取消", "CANCELLED": "已取消",
                   "FAILED": "拒绝或失败", "COMPLETED_WITH_ISSUES": "完成；部分资产缺失或不支持"}
        status = chinese.get(state, state)
        try:
            # A failed native rollback may leave unproved components. The
            # retained receipts are not a successful partial placement.
            managed = (None if s.error in ("PLACEMENT_ROLLBACK_REQUIRED", "UNPROVEN_NATIVE_MUTATION")
                       else s.placement.managed_summary())
        except Exception:
            managed = None
            self._record("MANAGED_RECEIPT_UNAVAILABLE", once=True)
        if state == "READING":
            status = "后台分析中 · " + s.status_stage
        elif state == "PLACING":
            done, total = s.placement.stage_progress
            status = "{} · {} / {} 步".format(s.status_stage, done, total)
        elif state in ("COMPLETE", "COMPLETED_WITH_ISSUES"):
            if managed is not None:
                status += " · 本会话托管 {} 件".format(managed[2])
        if s.error:
            status += " · " + self._safe_code(s.error)
            self._record("ERROR " + self._safe_code(s.error), once=True)
        if self._log:
            self._log.progress(s, self._host)
            if self._log.failed:
                status += " · 本地日志不可写"
        self._set("status", status)
        if self._log and self._fields["status"].Value == status:
            self._record("PANEL_READBACK", once=True)
        bp = s.blueprint
        self._set("overview", self._overview(bp, managed))
        if state != "PLACING" or self._preview_bp is not bp:
            self._set("preview", s.preview_summary())
            self._preview_bp = bp

    def on_panel_cancel(self, *_):
        self._view_token = None
        self._record("PANEL_CLOSED")
        try:
            self.session.close()
        except self._err:
            # Held rollback state remains visible on the next explicit open.
            self._record("CLOSE_ROLLBACK_HELD")
        return False

    def show(self):
        if self._view_token is None:
            self._view_token = object()
        self.session.reopen()
        self.refresh()
        self.panel.showCommand(cmd)


def OnInit():
    global cmd, controller
    if controller is not None:
        controller.on_panel_cancel()
    cmd = vc.getCommand()
    root = _path()
    existing = sys.modules.get("vc_plugin")
    if existing is not None and Path(getattr(existing,"__file__","")).absolute().parent != root:
        raise RuntimeError("CAD2VC_PACKAGE_COLLISION")
    sys.path.insert(0, str(root.parent))
    cmd.Name = "cmd_CAD2VC"
    cmd.addMenuItem("VcTabHome/Python3", TITLE, position=-1, iconPath=str(root/"icon_cad2vc.svg"))
    controller = None  # Bind Session, VcHost and WinTimer to OnExecute's UI thread.


def OnExecute():
    global controller
    if controller is None:
        controller = Panel(_path(), vc.getApplication())
    controller.show()


def OnClose():
    if controller is not None:
        controller.on_panel_cancel()
