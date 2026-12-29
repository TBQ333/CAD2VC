"""Main-thread-only placement transaction. No discovery or CAD geometry here."""
from copy import deepcopy
from dataclasses import dataclass
import math
import time
import uuid


class PlacementError(RuntimeError):
    pass


class HostUnsupported(PlacementError):
    pass


class HostUncertain(PlacementError):
    """Native code may have left unproven objects; do not claim a clean rollback."""
    pass


_MARKERS = ("AutoLayout_Managed", "AutoLayout_RunId", "AutoLayout_GroupId",
            "AutoLayout_EntityId", "AutoLayout_OwnerToken")


def _near(a, b, tolerance):
    return len(a) == len(b) and all(math.isfinite(x) and math.isfinite(y) and
                                   abs(x-y) <= tolerance for x, y in zip(a,b))


def pose_for(row):
    """Native N/O/A/P matrix in millimetres, retaining the signed catalog origin."""
    eq = row.get("equipment")
    if eq is not None:
        if eq.get("mirrored", False) or not eq.get("vcCatalogHint"):
            raise HostUnsupported("unresolved exact catalog equipment")
        if "localOffsetMm" in eq and "catalogOriginToCenterMm" in eq and tuple(eq["localOffsetMm"]) != tuple(eq["catalogOriginToCenterMm"]):
            raise HostUnsupported("conflicting catalog origin offsets")
        offset = eq.get("catalogOriginToCenterMm", eq.get("localOffsetMm"))
        if not isinstance(offset, (list,tuple)) or len(offset) != 3:
            raise HostUnsupported("missing exact catalog origin offset")
        x,y = eq["centerMm"]
        ox,oy,oz = offset
        c,s=math.cos(math.radians(eq["yawDeg"])),math.sin(math.radians(eq["yawDeg"]))
        origin = (x-c*ox+s*oy,y-s*ox-c*oy,row["zMinMm"]-oz)
    elif row.get("role") == "equipment_proxy":
        if row.get("representation") not in ("C","T") or row.get("status") != "USER_CONFIRMED":
            raise HostUnsupported("proxy requires family confirmation")
        x, y, angle = row["proxyPose"]
        c, s = math.cos(math.radians(angle)), math.sin(math.radians(angle))
        origin = (x, y, row["zMinMm"])
    else:
        c,s=1.0,0.0
        x,y = row["polygonMm"][0] if "polygonMm" in row else row["circleMm"]["centerMm"]
        origin=(x,y,row["zMinMm"])
    pose=(c,s,0.0,0.0,-s,c,0.0,0.0,0.0,0.0,1.0,0.0,*origin,1.0)
    if not all(math.isfinite(i) for i in pose):
        raise HostUnsupported("nonfinite placement frame")
    return pose


@dataclass
class _Owned:
    world: object
    ref: object
    markers: dict
    pose: tuple
    group: str
    key: str
    record: dict
    marked: bool = False
    nominal: tuple = ()


class Placement:
    def __init__(self, host):
        self.host=host
        self._owner=uuid.uuid4().hex
        self._own={}
        self._pending=[]
        self._rows=()
        self._phase="idle"
        self._cursor=0
        self._total=0
        self._done=0
        self._run=""
        self._world=None
        self._prototypes={}
        self.last_diagnostics=()

    @property
    def progress(self):
        return self._done,self._total

    @property
    def busy(self):
        return self._phase!="idle"

    @property
    def stage(self):
        return {"create":"创建结构与设备", "PLACEMENT_BARRIER":"核验装配",
                "publish":"显示装配", "final_barrier":"核验显示"}.get(self._phase, "装配")

    @property
    def stage_progress(self):
        # Existing progress tracks created roots. The HUD must not show 100%
        # while visibility/readback is still pending.
        phases = ("create", "PLACEMENT_BARRIER", "publish", "final_barrier")
        if self._phase not in phases:
            return self.progress
        return phases.index(self._phase)*self._total + self._cursor, 4*self._total

    def managed_counts(self):
        """Committed receipt counts, not a native rescan on every panel tick."""
        counts = {}
        for item in self._own.values():
            role = item.record["role"]
            counts[role] = counts.get(role, 0) + 1
        return counts

    def managed_summary(self):
        """Current-world committed receipts; no native member scan during UI ticks."""
        if not self._own:
            return {}, frozenset(), 0
        active = self.host.world()
        records, groups = {}, set()
        bodies = 0
        for item in self._own.values():
            if item.world is not active or active is None:
                continue
            bodies += 1
            role = item.record["role"]
            groups.add(item.group)
            if role == "equipment" and item.record.get("representation", "").startswith(("B","U","P")):
                role = "equipment_similar"
            if role == "fence_post":
                continue  # A post is a managed part, not an extra fence span.
            if role in ("lintel", "sill"):
                role = "opening"
            records.setdefault(role, set()).add(item.record["ownerId"])
        return {role:len(owners) for role, owners in records.items()}, frozenset(groups), bodies

    def verified_owners(self):
        active=self.host.world()
        return {item.record["ownerId"] for item in self._own.values()
                if item.world is active and self._verified(item,True)}

    def managed_owner_ids(self):
        """The active world only, and only roots this transaction published."""
        active = self.host.world()
        return {item.record["ownerId"] for item in self._own.values() if item.world is active
                and self.host.contains(item.world, item.ref)}

    def _same_world(self, world):
        # The adapter must return the exact retained active-world token.
        return self.host.world() is world

    def _replaceable(self, item):
        if (item.record.get("status")!="USER_CONFIRMED" or not item.record.get("representation")
                or not self._verified(item,True) or not self.host.can_delete(item.world,item.ref)):
            raise PlacementError("original device changed or attached; replacement refused")
        check=getattr(self.host,"verify_shape",None)
        if callable(check):
            check(item.world,item.ref,item.record,item.pose[12:15])

    def begin(self, rows, *, replacing=False):
        if self.busy:
            raise PlacementError("placement transaction already active")
        self._world=self.host.world()
        if self._world is None:
            raise PlacementError("no active world")
        pending=[]
        self._retire=[]
        unique=set()
        for row in rows:
            key=row["id"]
            if key in unique:
                raise PlacementError("duplicate placement identity")
            unique.add(key)
            previous=self._own.get(key)
            if replacing:
                if (previous is None or previous.group!=row["groupId"] or not row.get("representation")
                        or row["ownerId"]!=previous.record["ownerId"]):
                    raise PlacementError("replacement requires existing equipment identities")
                self._replaceable(previous)
                self._retire.append(previous)
            elif previous is not None and self._live(previous) and previous.world is self._world:
                if not self._verified(previous, True) or previous.group!=row["groupId"] or not _near(previous.nominal or previous.pose,pose_for(row),.001) or previous.record!=row:
                    raise PlacementError("active placement differs from previous signed body; clear before replacement")
                continue
            pending.append(deepcopy(row))
        if replacing:
            groups={item.group for item in self._retire}
            if not unique or unique!={k for k,v in self._own.items() if v.group in groups}:
                raise PlacementError("replacement must cover each complete family")
        self._rows=tuple(pending)
        self._pending=[]
        self._prototypes={}
        self._run=uuid.uuid4().hex
        self._total=len(self._rows)
        self._done=0
        self._cursor=0
        self.last_diagnostics=()
        self._phase="create" if self._rows else "idle"

    def _live(self, item):
        return self._same_world(item.world) and self.host.contains(item.world,item.ref)

    def _verified(self,item,visible):
        props=item.record.get("equipment",{}).get("readback")
        return (self._live(item) and (not props or self.host.properties_match(item.ref,props))
                and self.host.get_markers(item.world,item.ref)==item.markers
                and self.host.get_visible(item.world,item.ref) is visible
                and self._pose_is(self.host.read_pose(item.world,item.ref),item.pose))

    @staticmethod
    def _pose_is(actual,expected):
        return (len(actual)==16 and _near(actual[:12],expected[:12],1.e-6)
                and _near(actual[12:],expected[12:],.002))

    def _create(self,row):
        if row["status"] not in ("VERIFIED","USER_CONFIRMED"):
            raise PlacementError("unsigned placement level")
        world=self._world
        expected=pose_for(row)
        eq=row.get("equipment")
        source=eq.get("vcCatalogHint") if eq is not None else None
        before=tuple(self.host.members(world))
        if source:
            probe=None if eq.get("matchReason")=="USER_NATIVE" else self._prototypes.get(source)
            ref=self.host.load(world,source) if probe is None else self.host.clone(world,probe)
        else:
            ref=self.host.create(world,row,expected[12:15])
        if (ref is None or any(ref is old or ref==old for old in before)
                or any(ref is p.ref for p in self._pending) or any(ref is p.ref for p in self._own.values())
                or len(tuple(self.host.members(world)))!=len(before)+1):
            raise HostUncertain("native host returned no provably new component identity")
        marks=dict(zip(_MARKERS,(True,self._run,row["groupId"],row["id"],self._owner)))
        item=_Owned(world,ref,marks,expected,row["groupId"],row["id"],row)
        self._pending.append(item)
        if not self._live(item):
            raise PlacementError("new component missing from active world")
        self.host.set_visible(world,ref,False)
        self.host.set_markers(world,ref,marks)
        item.marked=self.host.get_markers(world,ref)==marks
        if eq is not None:
            measured=self.host.fit(world,ref,eq)
            if eq.get("matchReason") in ("USER_LOCAL","USER_NATIVE"):
                if not isinstance(measured,tuple):
                    raise HostUnsupported("manual asset measurements unavailable")
                row["zMaxMm"]=eq["sizeMm"][2]
            if isinstance(measured,tuple) and row.get("representation","").startswith(("B","U","P")):
                # Index dimensions are rounded. Retain the requested centre and
                # heading, and sit the measured model base exactly on the floor.
                item.nominal=expected
                actual=dict(eq,catalogOriginToCenterMm=measured)
                item.pose=expected=pose_for(dict(row,equipment=actual))
            if eq.get("matchReason")!="USER_NATIVE":
                self._prototypes.setdefault(source,ref)
        self.host.set_pose(world,ref,expected)
        if not self._verified(item,False):
            raise PlacementError("placement readback rejected")

    def _remove(self,item,rollback=False):
        if not self._same_world(item.world):
            if rollback and self.host.contains(item.world,item.ref):
                raise PlacementError("pending component remains in original world")
            return False
        if not self.host.contains(item.world,item.ref):
            return False
        if (item.marked or not rollback) and self.host.get_markers(item.world,item.ref)!=item.markers:
            raise PlacementError("ownership readback changed; component preserved")
        if not self.host.can_delete(item.world,item.ref):
            raise PlacementError("component is attached or has dependent objects; preserved")
        self.host.delete(item.world,item.ref)
        if self.host.contains(item.world,item.ref):
            raise PlacementError("host did not remove managed identity")
        return True

    def _mark_modified(self,world,*,required=True):
        mark=getattr(self.host,"mark_layout_modified",None)
        if not callable(mark):
            return  # Non-native/in-memory hosts need not have a layout dirty bit.
        try:
            if not self._same_world(world):
                raise PlacementError("original scene not active for dirty readback")
            mark(world)
        except Exception:
            self.last_diagnostics=(*self.last_diagnostics,"LAYOUT_MODIFIED_NOT_VERIFIED")
            if required:
                raise PlacementError("layout modified flag could not be verified") from None

    def _commit_replacement(self):
        # Stage and read back every new member before touching old instances.
        for old in self._retire:
            self._replaceable(old)
        removed=0
        try:
            for old in self._retire:
                if not self._verified(old,True) or not self._remove(old):
                    raise PlacementError("original unavailable at swap")
                removed+=1
        except Exception:
            # Native deletion is irreversible and may throw after mutation.
            # Keep ownership of every survivor. Never report a clean rollback.
            self.last_diagnostics=("REPLACEMENT_INCOMPLETE",str(removed))
            raise

    def _finish(self):
        self._retire=[]
        self._rows=()
        self._pending=[]
        self._prototypes={}
        self._phase="idle"
        self._cursor=0

    def cancel(self):
        failed=[]
        for item in reversed(self._pending):
            try:
                self._remove(item,rollback=True)
            except Exception:
                failed.append(item)
        self._finish()
        if failed:
            self._pending=list(reversed(failed))
            self._phase="rollback_hold"
            self.last_diagnostics=(*self.last_diagnostics,"ROLLBACK_VERIFICATION_FAILED")
            self._mark_modified(failed[0].world,required=False)
            raise PlacementError("rollback not fully verified; managed identities retained for explicit retry")

    def step(self,max_items=8,budget_ms=8,*,should_stop=None):
        if not self.busy:
            return True
        if self._phase=="rollback_hold":
            raise PlacementError("pending rollback must be retried")
        if type(max_items) is not int or not 1 <= max_items <= 128:
            raise ValueError("invalid placement batch length")
        if not math.isfinite(budget_ms) or not 0 < budget_ms <= 30:
            raise ValueError("invalid placement time budget")
        deadline=time.monotonic()+budget_ms/1000
        try:
            for count in range(max_items):
                if count and (time.monotonic()>=deadline or (should_stop and should_stop())):
                    break
                if not self._same_world(self._world):
                    raise PlacementError("world changed during placement")
                i=self._cursor
                if self._phase=="create":
                    row=self._rows[i]
                    self._create(row)
                    self._cursor=i+1
                    self._done=i+1
                    if self._cursor==self._total:
                        self._phase,self._cursor="PLACEMENT_BARRIER",0
                elif self._phase=="PLACEMENT_BARRIER":
                    if not self._verified(self._pending[i],False):
                        raise PlacementError("PLACEMENT_BARRIER readback failed")
                    self._cursor=i+1
                    if self._cursor==len(self._pending):
                        self._phase,self._cursor="publish",0
                elif self._phase=="publish":
                    item=self._pending[i]
                    if not self._verified(item,False):
                        raise PlacementError("placement identity changed after barrier")
                    self.host.set_visible(item.world,item.ref,True)
                    if not self._verified(item,True):
                        raise PlacementError("publish readback refused")
                    self._cursor=i+1
                    if self._cursor==len(self._pending):
                        self._phase,self._cursor="final_barrier",0
                else:
                    item=self._pending[i]
                    if not self._verified(item,True):
                        raise PlacementError("published placement identity changed")
                    check=getattr(self.host,"verify_shape",None)
                    if callable(check):
                        check(item.world,item.ref,item.record,item.pose[12:15])
                    self._cursor=i+1
                    if self._cursor==len(self._pending):
                        self._mark_modified(self._world)
                        if self._retire:
                            self._commit_replacement()
                        self._own.update((item.key,item) for item in self._pending)
                        self._finish()
                        return True
            return False
        except Exception as error:
            self.last_diagnostics=(*self.last_diagnostics,str(error))
            self.cancel()
            if "REPLACEMENT_INCOMPLETE" in self.last_diagnostics:
                raise PlacementError("incomplete swap; clear affected groups") from error
            if isinstance(error,HostUncertain):
                self.last_diagnostics=(*self.last_diagnostics,"UNPROVEN_NATIVE_MUTATION")
                self._mark_modified(self._world,required=False)
                raise PlacementError("cannot verify full native rollback: "+str(error)) from error
            raise PlacementError("placement rejected; transaction rolled back: "+str(error)) from error

    def _clear(self, group=None):
        if self.busy:
            raise PlacementError("cannot clear during placement")
        targets=[item for item in self._own.values() if self._same_world(item.world) and
                 (group is None or item.group==group)]
        for item in targets:
            if self._live(item) and (self.host.get_markers(item.world,item.ref)!=item.markers
                                    or not self.host.can_delete(item.world,item.ref)):
                raise PlacementError("clear preflight failed; scene unchanged")
        removed=0
        active=self.host.world()
        try:
            for item in reversed(targets):
                removed+=self._remove(item)
                self._own.pop(item.key,None)
        except Exception:
            # A native delete may throw after side effects; flag the
            # original world rather than claim a complete clear.
            self._mark_modified(active,required=False)
            raise
        if removed:
            self._mark_modified(active)
        return removed

    def clear(self):
        return self._clear()

    def undo_group(self,group_id):
        return self._clear(group_id)

    def frame(self, group=None):
        """Fit the active session using the signed extents already committed to this world."""
        world=self.host.world()
        if world is None or self.busy:
            return False
        xs,ys,zs=[],[],[]
        for item in self._own.values():
            if item.world is not world or (group and item.group!=group):
                continue
            r=item.record
            if r.get("equipment"):
                e=r["equipment"]
                x,y=e["centerMm"]
                radius=math.hypot(*e["sizeMm"][:2])*.5
                xs.extend((x-radius,x+radius))
                ys.extend((y-radius,y+radius))
            elif r.get("circleMm"):
                x,y=r["circleMm"]["centerMm"]
                radius=r["circleMm"]["radiusMm"]
                xs.extend((x-radius,x+radius))
                ys.extend((y-radius,y+radius))
            else:
                for x,y in r.get("polygonMm",()):
                    xs.append(x)
                    ys.append(y)
            zs.extend((r["zMinMm"],r["zMaxMm"]))
        if not xs:
            return False
        target=tuple((max(a)+min(a))*.5 for a in (xs,ys,zs))
        x,y,z=target
        width,depth,height=(max(a)-min(a) for a in (xs,ys,zs))
        # A high oblique view keeps the CAD axes aligned, while making
        # apertures and heights legible. Reserve vertical space on wide screens.
        radius=max(5000.,1.28*width,2.14*(.8*depth+.6*height))
        eye=(x,y-.6*radius,z+.8*radius)
        if not all(math.isfinite(q) and abs(q)<1.e9 for q in (*target,*eye)):
            return False
        prior=self.host.read_camera(world)
        return prior is not None and self._move_camera(world,prior,eye,target)

    def navigate(self,x,y):
        world=self.host.world()
        if (world is None or not all(math.isfinite(t) and abs(t)<=1.e9 for t in (x,y))):
            return False
        prior=self.host.read_camera(world)
        if prior is None:
            return False
        eye,look=prior
        if not all(math.isfinite(t) for t in (*eye,*look)):
            return False
        offset=tuple(a-b for a,b in zip(eye,look))
        if not 25<=math.hypot(*offset)<=250000:
            return False
        target=(x,y,look[2])
        new_eye=tuple(a+b for a,b in zip(target,offset))
        if not all(abs(t)<=1.e9 for t in new_eye):
            return False
        return self._move_camera(world,prior,new_eye,target)

    def _move_camera(self,world,prior,new_eye,target):
        eye,look=prior
        try:
            self.host.set_camera(world,new_eye,target)
            result=self.host.read_camera(world)
            if result is not None and _near(result[0],new_eye,.02) and _near(result[1],target,.02):
                return True
        except Exception:
            pass
        try:
            if self._same_world(world):
                self.host.set_camera(world,eye,look)
                result=self.host.read_camera(world)
                if result is not None and _near(result[0],eye,.02) and _near(result[1],look,.02):
                    return False
        except Exception:
            pass
        self.last_diagnostics=("CAMERA_RESTORE_NOT_VERIFIED",)
        return False
