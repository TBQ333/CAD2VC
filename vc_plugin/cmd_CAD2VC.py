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
        if state in ("READING", "PLACING", "INDEXING"):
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


def _saved_key(family, code):
    # Bind a reusable choice to the exact rigid option, including the
    # signed orientation and anchor. Never reuse a numeric list position.
    import hashlib
    import json
    if code == "C":
        return "C"
    model = family["options"][int(code[1])-1]
    data = {k:model[k] for k in ("catalogId", "category", "originToCenterMm", "sizeMm")}
    data["turn"] = (model["quarterTurn"]+2*int(code.endswith("R"))) % 4
    return hashlib.sha256(json.dumps(data, sort_keys=True, separators=(",",":")).encode()).hexdigest()


def _reused(families, remembered):
    choices = {}
    for group, family in families.items():
        old = remembered.get(family["signature"])
        if not old:
            continue
        available = ["C"] + ["B"+str(i+1)+r for i in range(len(family["options"])) for r in ("","R")]
        for code in available:
            if old == _saved_key(family, code):
                choices[group] = code
                break
    return choices


def _selection(text, current, pending, remembered):
    import re
    from vc_plugin.blueprint import require
    raw = text.strip().upper()
    require(0 < len(raw) <= 2048, "SELECT_FAMILIES")
    if raw == "全部C":
        result = dict.fromkeys(pending, "C")
    elif raw == "复用":
        result = _reused(pending, remembered)
    elif re.fullmatch(r"C|[BP][1-3]R?", raw):
        result = {current:raw}
    else:
        result = {}
        for token in re.split(r"[\s,，]+", raw):
            match = re.fullmatch(r"(G[0-9]+)=(C|[BP][1-3]R?)", token)
            require(match and match[1] not in result, "SELECT_FAMILIES")
            result[match[1]] = match[2]
    require(result and all(key in pending for key in result), "SELECT_FAMILIES")
    return result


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
        self._review_bp = None
        self._committed, self._mapping, self._families, self._dividers, self._queue = {}, {}, {}, {}, []
        self._view_token = object()
        self._divider_walls, self._outlines = set(), {}
        self._overview_bp = self._preview_bp = self._framed_bp = None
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
        self._picks=[]
        self._restore_panel = False
        self._close_callback = self._native_panel_event
        self.panel.setOnCancel(self._close_callback)
        for key, label, value in (
                ("drawing", "原始 DWG/DXF 本机路径", ""),
                ("status", "CAD2VC 状态", "就绪，请填原始图纸路径"),
                ("unit_hint", "图纸单位核对", "默认按原图"),
                ("units", "本次确认单位 mm/cm/m/in/ft", ""),
                ("engine_mode", "识别模式（双/几何）", "双"),
                ("semantic", "AI 复核建议", "待分析"),
                ("structure", "结构已摆", ""),
                ("barriers", "边界已摆", ""),
                ("models", "设备已摆", ""),
                ("queue", "待核对范围", ""),
                ("heights", "墙,柱,栏,门高 mm", "{wall},{column},{fence},{door}".format(**profile)),
                ("widths", "占位高,单墙厚", "{proxy},{singleWidth}".format(**profile)),
                ("group", "当前组 ID", ""),
                ("review", "方向和占地", ""),
                ("model1", "候选 1", ""),
                ("model2", "候选 2", ""),
                ("model3", "候选 3", ""),
                ("lookup","库名、VCID 或本机 VCMX 完整路径",""),
                ("selected","自选模型（确认前核对路径）",""),
                ("turn","相对角 0/90/180/270 或 对齐","0"),
                ("option", "填 B1/C/全部C/复用", ""),
                ("overview", "组与问题摘要", ""),
                ("preview", "安全预览与默认高度", self.session.preview_summary()),
                ("issue", "问题号或复核组号", ""),
                ("judgement","人工判断 干扰/遗漏/已核实/重开",""),
                ("report","本次候选复核表路径",""),
                ("topview", "可选顶视库覆盖（空白优先包内库）", ""),
                ("assets", "本机资产索引 JSON（留空读缓存，不扫盘）", "")):
            p = cmd.Properties[label]
            if p is None:
                p = cmd.Properties.create(vc.vcPropertyType.STRING, label)
            p.Value = value
            self._fields[key] = p
        self._group_callback = self._on_group
        group = self._fields["group"]
        if getattr(group, "OnChanged", None) is not None:
            group.OnChanged.reset()
            group.OnChanged += self._group_callback
        for text, action in (
                ("分析图纸（只读）", lambda:self.scan(False)),
                ("一键安全布置", self.auto),
                ("一键布置＋确认全部开口隔栏", lambda: self.scan(True, with_dividers=True)),
                ("一键布置全部安全预览结构（墙+柱+围栏）", lambda: self.scan(False, preview=True)),
                ("下一条 AI 建议", lambda:self._ai_display(1)),
                ("上一条 AI 建议", lambda:self._ai_display(-1)),
                ("查看 AI 高亮切片", self._ai_open),
                ("总览已摆模型", self._frame),
                ("下一组", lambda:self._focus(1)),
                ("上一组", lambda:self._focus(-1)),
                ("看本组图与模型朝向", self._view_group),
                ("定位已摆的当前组", lambda:self._frame(self.value("group").upper())),
                ("确认设备方案（R 反向）", self._review_choices),
                ("整族选用候选1", lambda:self._quick(1)),
                ("整族选用候选2", lambda:self._quick(2)),
                ("整族选用候选3", lambda:self._quick(3)),
                ("回退本族上次方案", self._back),
                ("替换已摆设备整组", self._replace_choices),
                ("按输送辊道确认或替换本组", self._transport),
                ("查找自选模型", lambda:self._find_models()),
                ("上个自选模型", lambda:self._next_model(-1)),
                ("下个自选模型", self._next_model),
                ("读取本组自选映射", lambda:self._find_models(True)),
                ("确认可信模型并布置或替换整组", self._use_model),
                ("确认本组结构或隔栏", lambda:self.session.confirm_group(self.value("group").upper())),
                ("批量确认全部开口隔栏", self.session.confirm_dividers),
                ("确认外侧双线和独立折墙为墙", self.session.confirm_outlines),
                ("记住已摆设备的选型", self._save_choices),
                ("撤销当前组", lambda:self.session.undo_group(self.value("group").upper())),
                ("导出当前候选复核表", self._candidate_review),
                ("记录本组判断并更新表", lambda:self._candidate_review(True)),
                ("打开复核组切片", self._candidate_slice),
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
                    if text in ("导出当前候选复核表","记录本组判断并更新表"):
                        notice="已更新 {} 组，文件见复核表路径".format(result)
                    if text == "记住已摆设备的选型":
                        notice = "已处理 {} 组，自选模型请读取本组自选映射，B/C 填复用".format(result)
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
            "NATIVE_MESH_READBACK_FAILED": "实体网格不完整，本批已回滚",
            "PLACEMENT_START_FAILED": "已完成分析，无法在当前布局开始装配",
            "PLACEMENT_WORLD_UNAVAILABLE": "当前布局不可用或已切换，请核对场景",
            "PLACEMENT_REJECTED": "实体校验未通过，本批已回滚",
            "ENGINE_POLL_FAILED": "无法读取引擎结果，请检查本机日志",
            "CAMERA_NOT_READY": "没有可定位的已摆模型或相机未就绪",
            "SELECT_FAMILIES": "请选择未摆组，填写 B1、B1R、C、全部C、复用或 G1=C,G2=B1",
            "NO_COMMITTED_CHOICES": "请先完成至少一组设备布置",
            "MAPPING_UNAVAILABLE": "本机选型记录不可用，未覆盖原文件",
            "NO_TRANSPORT":"本组缺少可连接的输送段证据",
            "PICK_FIRST":"先选择设备组并查找模型，核对显示路径后确认",
            "REVIEW_DECISION":"请填写复核表组号，并填干扰、遗漏、已核实或重开",
            "PICK_ANGLE":"填 0、90、180、270，或填对齐将模型 +X 指向操作面、对接侧或出料方向",
            "MISSING_DIRECTION":"组内存在流向不明或工艺侧证据不足的设备，请人工指定角度",
            "MODEL_FILE_CHANGED":"模型身份或文件已变更，请重新选型",
            "CHECK_NEW_GROUP": "组号已变，请核对新组的型号后重选",
            "REPLACE_PLACED_ONLY": "仅替换已摆设备，请填写不同方案 B1、B1R、C 或逐组指定",
            "REPLACEMENT_INCOMPLETE": "原设备删除未完成，请撤销受影响组再重摆",
            "MODEL_UNAVAILABLE": "当前组无此型号，请看本组图或填 C",
            "EXPLICIT_MODEL_CHOICE_REQUIRED": "这是设备组，请填方案后点击确认设备方案",
            "DEVICE_INDEX_TIMEOUT": "本机目录查找超时，原方案未变，请稍后重新确认",
            "NO_SIMILAR_LOCAL_ASSET": "本机无法核验所选模型，可改选型号或用 C 占位",
            "CATALOG_ASSET_UNAVAILABLE": "VC 模型与核验记录不符，已停止该批",
            "ENGINE_MODE": "识别模式请填“双”或“几何”",
            "BLUEPRINT_REQUIRED": "请先分析图纸或执行一键安全布置",
            "GROUP_ALREADY_PLACED": "本组已摆放，设备改选请用整组替换",
            "NO_SLICE": "此编号没有局部图，请用可复核的组或问题号",
            "NO_PENDING_DIVIDERS": "没有可确认的未摆工位隔栏",
            "NO_PENDING_OUTLINES": "没有待确认的外侧双线或独立折墙",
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

    def _remembered(self):
        import json
        import re
        try:
            path = self._workspace()/"equipment-choices.v1.json"
            if not path.exists():
                return {}
            with self._safe(path).open("rb") as f:
                data = f.read(1024*1024+1)
            if len(data) > 1024*1024:
                raise ValueError()
            mapping = json.loads(data)
            if (not isinstance(mapping, dict) or len(mapping) > 4096 or
                    not all(isinstance(v,str) and re.fullmatch("[0-9a-f]{64}",k)
                            and re.fullmatch("[0-9a-f]{64}|C",v) for k,v in mapping.items())):
                raise ValueError()
            return mapping
        except (ValueError, RecursionError, OSError):
            raise self._err("MAPPING_UNAVAILABLE") from None

    def _transport(self):
        group=self.value("group").upper()
        if group!=getattr(self,"_shown_group",None) or group not in self._families:
            raise self._err("CHECK_NEW_GROUP")
        return self.session.confirm_equipment({group:"T"},replacing=group in self.session.choices)

    def _custom_file(self):
        return self._workspace()/"equipment-local.v1.json"

    def _custom_map(self):
        import json
        path=self._custom_file()
        if not path.exists():return {}
        try:
            with self._safe(path).open("rb") as f:
                raw=f.read(4194305)
            if len(raw)>4194304:raise ValueError()
            data=json.loads(raw)
            if type(data) is not dict or len(data)>4096:raise ValueError()
            return data
        except Exception:
            raise self._err("MAPPING_UNAVAILABLE") from None

    def _store_custom(self):
        import json,tempfile
        data=self._custom_map()
        for g in self.session.choices:
            signature=self._families[g]["signature"]
            data.pop(signature,None)
            if g in self.session.custom:data[signature]=self.session.custom[g]
        payload=json.dumps(data,ensure_ascii=True,sort_keys=True)
        if len(data)>4096 or len(payload)>4194304:raise self._err("MAPPING_UNAVAILABLE")
        with tempfile.NamedTemporaryFile(mode="w",encoding="ascii",dir=self._workspace(),delete=False) as f:
            f.write(payload)
        os.replace(f.name,self._custom_file())

    def _find_models(self,remembered=False):
        self.session._ready()
        g=self.value("group").upper()
        self._picks=[]
        self._set("selected","")
        if g not in self._families:raise self._err("SELECT_FAMILIES")
        signature=self._families[g]["signature"]
        saved=None
        borrowed=False
        if remembered:
            mapping=self._custom_map()
            saved=mapping.get(signature)
            if not saved:
                related=[k for k in self._families[g].get("similarSignatures",[]) if k in mapping]
                if len(related)==1:
                    signature=related[0]
                    saved=mapping[signature]
                    borrowed=True
            if (not isinstance(saved,dict) or saved.get("signature")!=signature or not saved.get("sha")
                    or type(saved.get("turn")) is not int or not -1<=saved["turn"]<=3):
                raise self._err("MAPPING_UNAVAILABLE")
            query=saved["path"]
        else:
            query=self.value("lookup")
        def receive(rows):
            if g!=self.value("group").upper():raise self._err("CHECK_NEW_GROUP")
            if saved:
                if len(rows)!=1 or any(saved[k]!=rows[0][k] for k in ("key","sha")):
                    raise self._err("MODEL_FILE_CHANGED")
                self._set("turn","对齐" if saved["turn"]==-1 else str(90*saved["turn"]))
            if borrowed:rows[0]["title"]="相似族建议，需重新确认 · "+rows[0]["title"]
            self._picks=[dict(v,signature=self._families[g]["signature"]) for v in rows]
            self._pick_at=0
            self._next_model(0)
        self.session.find_models(self.root,query,receive,saved["key"] if saved else None)

    def _next_model(self,step=1):
        if not self._picks:raise self._err("PICK_FIRST")
        self._pick_at=(self._pick_at+step)%len(self._picks)
        v=self._picks[self._pick_at]
        self._picked_text="{}/{} · {} · {}".format(self._pick_at+1,len(self._picks),v["title"],v["path"])
        self._set("selected",self._picked_text)

    def _use_model(self):
        self.session._ready()
        g=self.value("group").upper()
        angle=self.value("turn")
        if (not self._picks or g not in self._families or self.value("selected")!=self._picked_text
                or self._picks[self._pick_at]["signature"]!=self._families[g]["signature"]):
            raise self._err("PICK_FIRST")
        if angle not in ("0","90","180","270","对齐"):raise self._err("PICK_ANGLE")
        return self.session.confirm_equipment({g:"UA" if angle=="对齐" else "U"+str(int(angle)//90)},
            replacing=g in self.session.choices,manual=self._picks[self._pick_at])

    def _save_choices(self):
        import json
        import tempfile
        self.session._ready()
        choices = self.session.choices
        if not choices:
            raise self._err("NO_COMMITTED_CHOICES")
        mapping = self._remembered()
        for key, code in choices.items():
            family = self._families[key]
            if code=="T" or code.startswith(("U","P")):
                mapping.pop(family["signature"],None)
            else:
                mapping[family["signature"]] = _saved_key(family, code)
        if len(mapping) > 4096:
            raise self._err("MAPPING_UNAVAILABLE")
        home = self._workspace()
        target = home/"equipment-choices.v1.json"
        previous=self._custom_map()
        with tempfile.NamedTemporaryFile(mode="w", encoding="ascii", dir=home, delete=False) as f:
            json.dump(mapping, f, sort_keys=True)
        try:
            self._store_custom()
            try:
                os.replace(f.name, target)
            except OSError:
                # Restore the custom half if the legacy choices file was locked.
                with tempfile.NamedTemporaryFile(mode="w", encoding="ascii", dir=home, delete=False) as old:
                    json.dump(previous,old,sort_keys=True)
                os.replace(old.name,self._custom_file())
                raise
        finally:
            Path(f.name).unlink(missing_ok=True)
        self._mapping = mapping
        self._focus()
        return len(choices)

    def _pending(self):
        return {g:f for g, f in self._families.items() if g not in self.session.choices}

    def _frame(self, group=None):
        self.session._ready()
        try:
            if self.session.placement.frame(group):
                return True
        except Exception:
            self._record("CAMERA_NOT_READY")
        raise self._err("CAMERA_NOT_READY")

    def _on_group(self, *_):
        if self._view_token is None:
            return False
        try:
            self._picks=[]
            self._set("selected","")
            self._set("turn","0")
            # A newly typed ID must never leave a different family's
            # description, suggested models or pending B choice on screen.
            self._set("option", "")
            if self.value("group").upper() in self._queue:
                self._focus()
            else:
                for name in ("review","model1","model2","model3"):
                    self._set(name, "")
        except Exception:
            self._record("GROUP_REFRESH_FAILED")
        return False

    def _focus(self, move=0):
        for i in range(1,4):
            self._set("model"+str(i), "")
        if not self._queue:
            self._set("review", "暂无待确认的设备、隔栏或外墙")
            return
        gid = self.value("group").upper()
        index = self._queue.index(gid) if gid in self._queue else 0
        gid = self._queue[(index+move) % len(self._queue)]
        if self.value("group").upper() != gid:
            self._set("group", gid)
        if move:
            self._set("option", "")
        if gid in self._families:
            f = self._families[gid]
            tag = "镜像" if f["reflected"] else "正向"
            text = "{} · {}件 {} · {:.0f}×{:.0f} mm".format(gid, f["eligible"], tag, f["widthMm"], f["depthMm"])
            kinds = {"robot":"机器人","machine":"机床或机器","agv":"移动机器人","accessory":"配套部件",
                     "positioner":"变位机","conveyor":"输送机","rack":"料架","cart":"物料车","track":"导轨",
                     "workstation":"工作台","container":"载具","packaging":"包装机","rail_frame":"辊列或框架"}
            text += " · "+kinds.get(f.get("semanticClass"),"类型待核")
            info = getattr(self.session.blueprint, "semantic", None) or {}
            if info.get("model") in ("ContextNet-1","ContextNet-2"):
                for hint in info["devices"]:
                    if hint["group"] == gid:
                        text += " · 双路径建议 {}，请核对".format(kinds[hint["role"]])
            if f.get("semanticSource")=="conflict":
                text += " · 图名与模型库冲突"
            if gid in self.session.choices:
                text += " · 已摆 " + self.session.choices[gid]
                if gid in self.session.custom:
                    pick=self.session.custom[gid]
                    text+=" "+pick["title"]+(" 工艺侧对齐" if pick["turn"]==-1 else " +"+str(pick["turn"]*90)+"°")
            elif gid in _reused({gid:f}, self._mapping):
                text += " · 已存 " + _reused({gid:f}, self._mapping)[gid]
            if f.get("similarSignatures"):text+=" · 可查相似族映射"
            cues=f.get("process",[])
            runs={h["run"] for h in cues if h["run"]}
            if runs:
                text+=" · 辊道候选 {}段/{}线，孤段保留占位".format(sum(bool(h["run"]) for h in cues),len(runs))
            if cues:
                cue=cues[0]
                text+=" · "+{"operator":"操作侧","interface":"对接侧","ports":"出料方向",
                             "axis_only":"流向待核","conflicting_ports":"流向冲突"}[cue["evidence"]]
                if cue.get("yawDeg") is not None:text+="样例 {:.1f}°".format(cue["yawDeg"])
            if f.get("nativeChoices"):
                text+=" · 原生候选，尺寸及正反待确认"
            for n, m in enumerate(f.get("nativeChoices") or f["options"], 1):
                suffix = " · 需核正反" if m.get("confirmDirection") else ""
                self._set("model"+str(n), m["name"] if "quarterTurn" not in m else
                          "{}{} {} · +{}°{}".format("P" if f.get("nativeChoices") else "B",n,m["name"],90*m["quarterTurn"],suffix))
        elif gid in self._outlines:
            text = "{} · {}，请核对用途与门前开口".format(gid, self._outlines[gid][0])
        elif gid in self._divider_walls:
            text = "{} · 工位隔板 {} 段，采用墙高，请核对过料口".format(gid, self._dividers[gid])
        else:
            text = "{} · 开口隔栏 {} 段，采用栏高，请核对输送线".format(gid, self._dividers[gid])
        self._set("review", text)
        self._shown_group = gid

    def _ai_display(self, move=0):
        bp = self.session.blueprint
        info = getattr(bp, "semantic", None)
        if not info:
            self._set("semantic", "仅几何" if getattr(bp, "ai_disabled", False)
                      else ("AI 不可用，已回退几何" if bp else "待分析"))
            return
        rows = info["items"]
        mode = ("双路径 {} 对".format(info["evaluated"]) if info.get("model") in ("ContextNet-1","ContextNet-2") else "双引擎")
        if info["limited"]:
            mode += "(局部限量)"
        if not rows:
            self._set("semantic", "{} · {} 对线段 · 无重点建议".format(mode,info["scanned"]))
            return
        self._ai_pos = (self._ai_pos + move) % len(rows)
        row = rows[self._ai_pos]
        label = ("墙线", "隔栏", "框线或标线")[row["label"]]
        reason = {"conflict":"分歧", "outline":"外线", "candidate":"新增线索"}[row["reason"]]
        if info.get("model") in ("ContextNet-1","ContextNet-2") and row["confidence"]>=.92:
            # A stroke window lacks a whole device footprint. Detailed
            # equipment labels are shown only after family-level checks.
            context = ("墙","隔栏","干扰")[row["context"]] if row["context"]<3 else "设备局部轮廓"
            if row["context"]!=row["label"]:
                reason += " · 图块疑似" + context
        self._set("semantic", "{} {}/{} · {} {} {} · 得分 {:.3f}".format(
            mode, self._ai_pos+1,
            len(rows), reason, row["group"] or "", label, row["score"]))

    def _ai_open(self):
        self.session._ready()
        bp = self.session.blueprint
        if not getattr(bp, "semantic", None) or not bp.semantic["items"]:
            raise self._err("NO_SLICE")
        self.session.opener(bp.semantic_slice(self._ai_pos))

    def _candidate_review(self, save=False):
        import csv, json, tempfile
        self.session._ready()
        bp=self.session.blueprint
        if bp is None:raise self._err("BLUEPRINT_REQUIRED")
        rows=bp.candidate_report(self.session.placement.verified_owners())
        if not rows:raise self._err("NO_SLICE")
        home=self._workspace()
        token=bp.review_key()
        file=home/("review-"+token+".json")
        decisions={}
        if file.exists():
            with self._safe(file).open("rb") as f:
                decisions=json.loads(f.read(1048577))
            if type(decisions)!=dict or len(decisions)>8192:raise ValueError()
        labels=("干扰","遗漏","已核实")
        if save:
            group=self.value("issue").upper()
            choice=self.value("judgement")
            if group not in {r[1] for r in rows} or choice not in (*labels,"重开"):
                raise self._err("REVIEW_DECISION")
            if choice=="重开":decisions.pop(group,None)
            else:decisions[group]=choice
            with tempfile.NamedTemporaryFile("w",dir=home,encoding="ascii",delete=False) as f:
                json.dump(decisions,f,sort_keys=True)
            os.replace(f.name,file)
        hints = {}
        if getattr(bp, "semantic", None):
            from vc_plugin.blueprint import local_review_hints, review_advice
            try:
                hints = local_review_hints(home,self._safe,token,rows,decisions)
            except (OSError,ValueError,TypeError,RecursionError):
                self._notice("本地反馈不可用，仍保留人工判断")
        for h in (getattr(bp,"semantic",None) or {}).get("reviews",[]):
            advice=review_advice(h)
            hints[h["group"]]=(hints.get(h["group"],"")+" AI "+advice).strip()
        # User annotations never change the engine status or authorize placement.
        target=home/("review-"+token+".csv")
        with tempfile.NamedTemporaryFile("w",dir=home,encoding="utf-8-sig",newline="",delete=False) as f:
            writer=csv.writer(f)
            writer.writerow(["50米分区","组号","类型","原因","本次装配","关联源数","源总数","关联构件","已摆构件","X毫米","Y毫米","本机同类参考","人工结论"])
            for row in rows:
                decision=decisions.get(row[1])
                writer.writerow([*row,hints.get(row[1],""),decision if decision in labels else "待核"])
        os.replace(f.name,target)
        self._set("report",str(target))
        return len(rows)

    def _candidate_slice(self):
        self.session._ready()
        bp=self.session.blueprint
        if bp is None:raise self._err("BLUEPRINT_REQUIRED")
        self.session.opener(bp.slice(self.value("issue").upper()))

    def _view_group(self):
        bp = self.session.blueprint
        if bp is None:
            raise self._err("BLUEPRINT_REQUIRED")
        self.session._ready()
        gid = self.value("group").upper()
        if gid in self._queue:
            self._focus()
        self.session.opener(bp.slice(gid))

    def _quick(self,index):
        group=self.value("group").upper()
        if group!=getattr(self,"_shown_group",None):
            self._focus()
            raise self._err("CHECK_NEW_GROUP")
        family=self._families.get(group,{})
        options=family.get("nativeChoices") or family.get("options",[])
        if not 1<=index<=len(options):
            raise self._err("MODEL_UNAVAILABLE")
        code=("P" if family.get("nativeChoices") else "B")+str(index)
        return self.session.confirm_equipment({group:code},self.value("assets"),
                                              replacing=group in self.session.choices)

    def _back(self):
        group=self.value("group").upper()
        old=getattr(self,"_previous",{}).get(group)
        if not old or group!=getattr(self,"_shown_group",None):
            raise self._err("REPLACE_PLACED_ONLY")
        return self.session.confirm_equipment({group:old},self.value("assets"),replacing=True)

    def _replace_choices(self):
        current = self.value("group").upper()
        code = self.value("option").strip().upper()
        if not code or code in ("全部C","复用"):
            raise self._err("REPLACE_PLACED_ONLY")
        if "=" not in code and current != getattr(self,"_shown_group",None):
            self._focus()
            self._set("option","")
            raise self._err("CHECK_NEW_GROUP")
        placed = {g:f for g,f in self._families.items() if g in self.session.choices}
        choices = _selection(code,current,placed,{})
        return self.session.confirm_equipment(choices,self.value("assets"),replacing=True)

    def _review_choices(self):
        pending = self._pending()
        current = self.value("group").upper()
        code = self.value("option").upper()
        if (current in pending and current != getattr(self,"_shown_group",None)
                and code[:1] in ("B","P","C") and "=" not in code):
            self._focus()
            self._set("option", "")
            raise self._err("CHECK_NEW_GROUP")
        choices = _selection(self.value("option"), self.value("group").upper(), pending, self._mapping)
        self._record("REVIEW_CHOICE", families=len(choices), models=sum(c!="C" for c in choices.values()))
        return self.session.confirm_equipment(choices, self.value("assets"))

    def _update_review(self, bp):
        if self._review_bp is bp:
            if bp is not None and self._committed != self.session.choices:
                for group,code in self.session.choices.items():
                    old=self._committed.get(group)
                    if old!=code:
                        self._previous.pop(group,None)
                        if old and not old.startswith("U"):
                            self._previous[group]=old
                self._committed = self.session.choices.copy()
                self._set("option", "")
                if self.value("group") in self._queue:
                    self._focus()
            return
        self._picks=[]
        self._set("selected","")
        self._review_bp = bp
        self._ai_pos = 0
        self._ai_display()
        self._committed = self.session.choices.copy()
        self._previous={}
        if bp and hasattr(bp,"prepare_native"):
            from vc_plugin.engine_runner import discover_topview
            db=discover_topview(self.root,self.value("topview") or None)
            self._record("LOCAL_OPTIONS",profiles=bp.prepare_native(db))
        self._families = bp.review_families if bp else {}
        groups = bp.groups if bp else {}
        self._dividers = {g:groups[g]["memberCount"] for g in bp.divider_groups()} if bp else {}
        self._divider_walls = {g for g in self._dividers if groups[g]["kind"] == "wall_partition"}
        self._outlines = {g:(groups[g]["label"], groups[g]["memberCount"]) for g in bp.outline_groups()} if bp else {}
        self._queue = [*self._families, *self._dividers, *self._outlines]
        self._set("group", self._queue[0] if self._queue else "")
        self._set("option", "")
        self._set("issue", "")
        if "report" in self._fields:
            self._set("report","")
            self._set("judgement","")
        self._mapping = {}
        if bp is None:
            self._set("review", "")
            for i in range(1,4):
                self._set("model"+str(i), "")
            self._set("queue", "")
            return
        if self._families:
            try:
                self._mapping = self._remembered()
            except self._err:
                self._record("MAPPING_UNAVAILABLE")
        red = [k for k,i in bp.issues.items() if i["severity"] == "RED"]
        if red:
            self._set("issue", red[0])
        self._red_count = len(red)
        self._focus()

    def scan(self, auto, *, preview=False, with_dividers=False):
        drawing = self.value("drawing")
        if not drawing:
            raise self._err("SELECT_DWG_OR_DXF")
        home = self._workspace()
        if self.session.state not in ("READING", "PLACING", "CANCELLING", "INDEXING"):
            self._log = _RunLog(home / "last_run.log", self._safe)
            self._record("CLICK_AUTO_DIVIDERS" if with_dividers else
                         ("CLICK_PREVIEW" if preview else ("CLICK_AUTO" if auto else "CLICK_ANALYSE")))
        self.session.dimensions = self._profile()
        options = {"with_dividers": True} if with_dividers else {}
        if "units" in self._fields:
            units = self.value("units").lower()
            if units:
                if units not in ("mm", "cm", "m", "in", "ft"):
                    raise self._err("INVALID_UNITS")
                options["units"] = units
                self._fields["units"].Value = ""
        mode = self.value("engine_mode")
        if mode not in ("双", "几何"):
            raise self._err("ENGINE_MODE")
        if mode == "几何":
            options["ai"] = False
        self.session.start(drawing, home, self.root, self.value("topview") or None,
                           auto=auto, preview=preview, asset_index=self.value("assets"), **options)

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

    def _boundary_counts(self, counts, groups):
        # The ledger counts unique owners, including each wall-like divider
        # in wall_body. Reclassify only those in committed divider groups.
        panels = rails = 0
        walls = getattr(self, "_divider_walls", ())
        for gid, n in getattr(self, "_dividers", {}).items():
            if gid in groups:
                if gid in walls:
                    panels += n
                else:
                    rails += n
        return (max(0, counts.get("wall_body", 0) - panels),
                max(0, counts.get("fence_panel", 0) - rails), panels + rails)

    def _compact_summary(self, bp, managed):
        if managed is None:
            for k in ("structure","barriers","models","queue"):
                self._set(k, "暂无法核验本会话")
            return
        counts,groups,_ = managed
        walls, closed, dividers = self._boundary_counts(counts, groups)
        self._set("structure","墙 {}   柱 {}   门洞 {}".format(
            walls, counts.get("column",0), counts.get("opening",0)))
        self._set("barriers","围栏 {}   开口隔栏 {} 段".format(closed, dividers))
        self._set("models","精确 {}   相似 B {}   占位 C {}".format(
            counts.get("equipment",0), counts.get("equipment_similar",0), counts.get("equipment_proxy",0)))
        pending = sum(f["eligible"] for g,f in self._families.items() if g not in groups)
        remaining = sum(n for g,n in self._dividers.items() if g not in groups)
        outline = sum(n for g,(_,n) in self._outlines.items() if g not in groups)
        self._set("queue","设备 {}  隔栏 {}  外线 {}  红灯 {}".format(
            pending, remaining, outline, getattr(self,"_red_count",0)) if bp is not None else "")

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
            walls, closed, dividers = self._boundary_counts(counts, groups)
            text = "已布置：墙 {} / 柱 {} / 围栏 {} / 门洞 {} / 设备 {}（本会话已提交）".format(
                walls, counts.get("column", 0), closed,
                counts.get("opening", 0), sum(counts.get(k,0) for k in ("equipment","equipment_similar","equipment_proxy")))
            if dividers:
                text += " · 开口隔栏 {} 段".format(dividers)
            if counts.get("equipment_similar") or counts.get("equipment_proxy"):
                text += " · 相似 B {} / 占位 C {}".format(counts.get("equipment_similar", 0), counts.get("equipment_proxy", 0))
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
        if getattr(self,"_restore_panel",False) and not s._in_tick:
            self._restore_panel=False
            self.panel.showCommand(cmd)
            self._record("MODEL_PANEL_RESTORED")
            if self._view_token is None:
                return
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
        if state in ("READING", "INDEXING"):
            status = "后台分析中 · " + s.status_stage
            if state == "INDEXING":
                status += " · 已等待 {} 秒，可取消".format(s.index_ms//1000)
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
        if "unit_hint" in self._fields:
            src = getattr(s.blueprint, "_source", {})
            loss = src.get("fatalLossCounts", {})
            if "UNIT_CONFLICT" in loss or "UNKNOWN_UNITS" in loss:
                status = "单位缺失或冲突，请核实后填入单位再运行"
                hint = "候选 " + (src.get("suggestedUnits") or "未知")
            elif "NONPLANAR_INSERTS_ONLY" in loss:
                hint = "仅含非平面插块，请导出二维平面图"
            elif src.get("infoCounts", {}).get("PLOT_DPI_REVIEW"):
                hint = "打印布局参数异常，请核对模型空间预览"
            elif "UNRESOLVED_XREF" in loss:
                hint = "外部参照缺失，请绑定后重试"
            else:
                hint = ("本次确认 " + src["confirmedUnits"] if src.get("confirmedUnits")
                        else "按原图 INSUNITS " + str(src.get("insUnits", "")))
            self._set("unit_hint", hint)
        self._set("status", status)
        if self._log and self._fields["status"].Value == status:
            self._record("PANEL_READBACK", once=True)
        bp = s.blueprint
        if "queue" in self._fields:
            self._update_review(bp)
            self._compact_summary(bp,managed)
            if not managed or not managed[2]:
                self._framed_bp = None
            elif bp is not None and self._framed_bp is not bp and state in ("COMPLETE","COMPLETED_WITH_ISSUES"):
                try:
                    if self._frame():
                        self._record("CAMERA_FIT", bodies=managed[2])
                        self._framed_bp = bp
                except self._err:
                    self._record("CAMERA_NOT_READY", once=True)
                    self._framed_bp = bp
        self._set("overview", self._overview(bp, managed))
        if state != "PLACING" or self._preview_bp is not bp:
            self._set("preview", s.preview_summary())
            self._preview_bp = bp

    def _native_panel_event(self, *_):
        # An embedded VC command can temporarily take the panel during
        # synchronous robot import. Rebind after the native call unwinds.
        # Explicit Cancel and OnClose always take their normal paths.
        if (getattr(self._host,"inside_model_load",False) is True and self.session._in_tick
                and self.session.state=="PLACING" and self._view_token is not None
                and not self.session._cancel_requested and not self.session._close_requested):
            self._restore_panel=True
            self._record("MODEL_COMMAND_SWITCH")
            return False
        return self.on_panel_cancel()

    def on_panel_cancel(self, *_):
        self._restore_panel=False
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
