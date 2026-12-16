"""Native VC Python 3 command. Installed as a command, not run as a script."""
import json
import os
from pathlib import Path
import sys
import stat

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


class _Timer:
    def __init__(self, native, refresh, view_key):
        self.native = native
        self.refresh = refresh
        self.view_key = view_key
        self.callback = None
        self._generation = None

    def start(self, callback, interval_ms=30):
        view = self.view_key()
        previous_generation = self._generation
        generation = object()
        self._generation = generation

        def tick():
            if self.callback is not tick or view is None or self.view_key() is not view:
                return
            try:
                return callback()
            finally:
                # A terminal tick may stop itself. Publish its final state
                # once, unless closure or rearming superseded this view.
                if self._generation is generation and self.view_key() is view:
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
        self.session = Session(Placement(VcHost(app, self._asset_index())),
                               _Timer(WinTimer(), self.refresh, lambda:self._view_token), ProgressHud(),
                               opener=lambda p: os.startfile(os.fspath(p)))
        self._close_callback = self.on_panel_cancel
        self.panel.setOnCancel(self._close_callback)
        for key, label, value in (
                ("drawing", "原始 DWG/DXF 本机路径", ""),
                ("topview", "可选顶视库覆盖（空白优先包内库）", ""),
                ("group", "结构组 ID（确认或撤销）", ""),
                ("issue", "问题号（相机与局部 SVG）", ""),
                ("status", "CAD2VC 状态", "就绪；请填原始图纸路径"),
                ("overview", "组与问题摘要", "")):
            p = cmd.Properties[label]
            if p is None:
                p = cmd.Properties.create(vc.vcPropertyType.STRING, label)
            p.Value = value
            self._fields[key] = p
        for text, action in (
                ("分析图纸（只读）", lambda:self.scan(False)),
                ("一键安全布置", self.auto),
                ("确认所填预览组", lambda:self.session.confirm_group(self.value("group"))),
                ("撤销所填结构组", lambda:self.session.undo_group(self.value("group"))),
                ("导航所填问题", lambda:self.session.pick_issue(self.value("issue"))),
                ("打开所填问题的 15m 切片", lambda:self.session.pick_issue(self.value("issue"), True)),
                ("取消当前任务", self.session.cancel),
                ("清除本会话托管对象", self.session.clear)):
            def callback(*_, action=action):
                try:
                    action()
                    self.refresh()
                except self._err as exc:
                    self._fields["status"].Value = self._safe_code(str(exc))
                except Exception:
                    self._fields["status"].Value = "操作失败；未授权的对象保持原样"
            self._bindings.append(callback)
            self._buttons.append(self.panel.createButton(text, callback))

    @staticmethod
    def _safe_code(value):
        if not value or len(value) > 100 or any(c not in "ABCDEFGHIJKLMNOPQRSTUVWXYZ_0123456789-" for c in value):
            return "CAD2VC 操作未通过安全校验"
        return "CAD2VC 暂未执行：" + value

    def _asset_index(self):
        p = self.root/"config"/"asset_index.json"
        if not p.exists():
            return {}
        try:
            with self._safe(p).open("rb") as f:
                raw = f.read(2*1024*1024+1)
            obj = json.loads(raw) if len(raw) <= 2*1024*1024 else None
            if not isinstance(obj, dict) or len(obj) > 10000:
                return {}
            # VcHost validates the individual path immediately before load.
            return {k:v for k,v in obj.items() if isinstance(k,str) and isinstance(v,str)
                    and len(k) <= 150 and len(v) <= 1024}
        except (ValueError, OSError):
            return {}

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

    def scan(self, auto):
        drawing = self.value("drawing")
        if not drawing:
            raise self._err("SELECT_DWG_OR_DXF")
        self.session.start(drawing, self._workspace(), self.root, self.value("topview") or None, auto=auto)

    def auto(self):
        # A path string is not an identity. Even a previously analysed file
        # is snapshotted and hashed again before a one-click placement.
        self.scan(True)

    def refresh(self):
        state = self.session.state
        chinese = {"IDLE":"就绪","READING":"后台分析中","READY":"蓝图就绪","PLACING":"分批装配中",
                   "COMPLETE":"已完成","CANCELLING":"正在取消","CANCELLED":"已取消","FAILED":"拒绝或失败",
                   "COMPLETED_WITH_ISSUES":"完成；部分资产缺失或不支持"}
        status = chinese.get(state,"就绪")
        if self.session.error:
            status += " · " + self._safe_code(self.session.error)
        self._fields["status"].Value = status
        bp = self.session.blueprint
        if bp is None:
            self._fields["overview"].Value = ""
        elif state not in ("READING", "PLACING"):
            groups, issues = bp.groups, bp.issues
            gp = ["{} {}".format(k,v["status"]) for k,v in list(groups.items())[:10]]
            ip = ["{} {}".format(k,v["code"]) for k,v in list(issues.items())[:10]]
            self._fields["overview"].Value = "{} 组 / {} 问题：".format(len(groups),len(issues)) + " | ".join(gp+ip)

    def on_panel_cancel(self, *_):
        self._view_token = None
        try:
            self.session.close()
        except self._err:
            # Held rollback state remains visible on the next explicit open.
            pass

    def show(self):
        self.session.reopen()
        if self._view_token is None:
            self._view_token = object()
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
    controller = Panel(root, vc.getApplication())


def OnExecute():
    if controller is not None:
        controller.show()


def OnClose():
    if controller is not None:
        controller.on_panel_cancel()
