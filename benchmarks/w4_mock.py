"""Independent VC Mock records physical geometry, scene authority and WM_TIMER pulses."""
from __future__ import annotations

from copy import deepcopy
from dataclasses import dataclass, field
import threading


IDENTITY=(1.,0.,0.,0.,0.,1.,0.,0.,0.,0.,1.,0.,0.,0.,0.,1.)


@dataclass(eq=False)
class Component:
    handle:int
    kind:str
    markers:dict=field(default_factory=dict)
    matrix:tuple=IDENTITY
    visible:bool=False
    attached:bool=False
    catalog:str|None=None
    mesh:tuple|None=None
    record:dict|None=None
    fit_record:dict|None=None


@dataclass(eq=False)
class World:
    components:list=field(default_factory=list)
    camera:tuple=((3300.,-6600.,4800.),(650.,800.,1500.))


class MockHost:
    def __init__(self, mesh=None, unsupported=RuntimeError):
        self.current=World()
        self.user=Component(1,"user-original",visible=True)
        self.foreign_marked=Component(2,"user-old-managed-example",visible=True,
            markers={"AutoLayout_Managed":True,"AutoLayout_RunId":"another-run",
                     "AutoLayout_GroupId":"foreign","AutoLayout_EntityId":"legacy",
                     "AutoLayout_OwnerToken":"never-owned-by-this-session"})
        self.current.components.extend((self.user,self.foreign_marked))
        self.events=[]
        self.mesh_for=mesh
        self.unsupported=unsupported
        self.serial=2
        self.owner_thread=threading.get_ident()
        self.missing_catalogs=set()
        self.fail_pose_on=None
        self.fail_rotation_on=None
        self.fail_show_on=None
        self.fail_delete_on=None
        self.camera_clamp_once=False
        self.camera_raise_once=False
        self.return_foreign_on_create=False
        self.reject_fit_on=None
        self.OnRender=lambda *_: (_ for _ in ()).throw(AssertionError("render callback unexpectedly invoked"))
        self._render_hook=self.OnRender

    def mark(self,what,*details):
        if threading.get_ident()!=self.owner_thread:
            raise AssertionError("VC host call from a non-owner thread")
        self.events.append((what,*details))

    def world(self): return self.current
    def contains(self, world, ref):
        return any(r is ref for r in world.components)

    def members(self,world): return tuple(world.components)

    def _assert_target(self,world,ref):
        if world is not self.current or not self.contains(world,ref):
            raise AssertionError("mutation of inactive world or stale reference")

    def allocate(self,world,kind,catalog=None):
        if world is not self.current:
            raise AssertionError("allocate in inactive scene")
        self.serial+=1
        r=Component(self.serial,kind,catalog=catalog)
        world.components.append(r)
        return r

    def create(self,world,row,origin):
        if self.return_foreign_on_create:
            self.mark("injected-return-foreign",self.user.handle)
            return self.user
        ref=self.allocate(world,row["role"])
        self.mark("create",ref.handle,row["id"],tuple(origin))
        ref.record=deepcopy(row)
        if self.mesh_for:
            ref.mesh=self.mesh_for(row,origin)
        return ref

    def load(self,world,vcid):
        self.mark("load",vcid)
        if vcid in self.missing_catalogs:
            raise self.unsupported("required catalog asset not found")
        return self.allocate(world,"equipment",catalog=vcid)

    def clone(self,world,ref):
        self._assert_target(world,ref)
        clone=self.allocate(world,"equipment",catalog=ref.catalog)
        self.mark("clone",ref.handle,clone.handle,clone.catalog)
        return clone

    def fit(self,world,ref,equipment):
        self._assert_target(world,ref)
        if self.reject_fit_on==ref.handle:
            raise self.unsupported("catalog dimensions do not match")
        self.mark("fit",ref.handle,equipment["id"],tuple(equipment["sizeMm"]))
        ref.fit_record=deepcopy(equipment)
        return True

    def get_markers(self,world,ref): return deepcopy(ref.markers)
    def set_markers(self,world,ref,markers):
        self._assert_target(world,ref)
        self.mark("set-markers",ref.handle)
        ref.markers=deepcopy(markers)

    def read_pose(self,world,ref):
        self.mark("read-pose",ref.handle)
        return tuple(ref.matrix)
    def set_pose(self,world,ref,pose):
        self._assert_target(world,ref)
        self.mark("set-pose",ref.handle)
        if ref.handle==self.fail_pose_on:
            ref.matrix=tuple(pose[:12])+(pose[12]+333.,)+tuple(pose[13:])
        elif ref.handle==self.fail_rotation_on:
            ref.matrix=tuple(pose[:1])+(pose[1]+.001,)+tuple(pose[2:])
        else:
            ref.matrix=tuple(pose)

    def get_visible(self,world,ref): return ref.visible
    def set_visible(self,world,ref,visible):
        self._assert_target(world,ref)
        self.mark("visible",ref.handle,visible)
        ref.visible=bool(visible) and ref.handle!=self.fail_show_on

    def can_delete(self,world,ref):
        return self.contains(world,ref) and not ref.attached and ref not in (self.user,self.foreign_marked)
    def delete(self,world,ref):
        self._assert_target(world,ref)
        if ref in (self.user,self.foreign_marked):
            raise AssertionError("non-session component deletion attempted")
        self.mark("delete",ref.handle)
        if ref.handle==self.fail_delete_on:
            raise RuntimeError("simulated native deletion failure")
        world.components.remove(ref)

    def read_camera(self,world):
        return world.camera

    def set_camera(self,world,eye,look):
        if world is not self.current:
            raise AssertionError("camera change in inactive world")
        self.mark("camera",tuple(eye),tuple(look))
        if self.camera_raise_once:
            self.camera_raise_once=False
            raise RuntimeError("simulated active view setter throws")
        if self.camera_clamp_once:
            self.camera_clamp_once=False
            world.camera=((eye[0]+1.25,*eye[1:]),tuple(look))
        else:
            world.camera=(tuple(eye),tuple(look))

    def replaced_pending_identity(self,stale):
        i=self.current.components.index(stale)
        successor=Component(stale.handle,"concurrent-user-replacement",visible=True)
        self.current.components[i]=successor
        self.mark("user-replaced",successor.handle)
        return successor

    def snapshot_originals(self):
        return [(r,r.visible,deepcopy(r.markers),r.matrix) for r in (self.user,self.foreign_marked)]

    def assert_originals(self,before):
        assert self.OnRender is self._render_hook
        for r,vis,marks,pose in before:
            assert self.contains(self.current,r) and r.visible is vis and r.markers==marks and r.matrix==pose

    @property
    def generated(self):
        return [r for r in self.current.components
                if r not in (self.user,self.foreign_marked) and r.kind!="concurrent-user-replacement"]


class MockTimer:
    def __init__(self):
        self.callback=None
        self.interval_ms=None
        self.calls=[]
        self.pulses=0
        self.owner_thread=threading.get_ident()

    def start(self,callback,interval_ms=30):
        assert threading.get_ident()==self.owner_thread
        if self.callback is not None:
            raise AssertionError("a second placement timer was started")
        self.callback=callback
        self.interval_ms=interval_ms
        self.calls.append(("start",interval_ms))
        return True

    def stop(self):
        assert threading.get_ident()==self.owner_thread
        self.calls.append(("stop",))
        self.callback=None

    def pulse(self):
        assert threading.get_ident()==self.owner_thread
        if self.callback is not None:
            self.pulses+=1
            return self.callback()
        return None


class MockHud:
    def __init__(self):
        self.updates=[]
        self.closes=0
    def show(self,stage,done,total):
        self.updates.append((str(stage),done,total))
        return True
    def close(self):
        self.closes+=1
