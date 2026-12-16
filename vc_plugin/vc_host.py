"""Small Visual Components 5.1/5.2 adapter.

The native view, proprietary model import and geometry rendering are NOT_RUN
in headless automation. This module does not silently substitute for assets.
"""
import math
from pathlib import Path
import stat
import threading
from xml.etree import ElementTree
import zipfile

from .geometry_host import mesh_for
from .placement import HostUnsupported, HostUncertain, PlacementError, _MARKERS, _near


def _xyz(v):
    return tuple(float(getattr(v,n)) for n in ("X","Y","Z"))


def _catalog_id(value):
    return str(value or "").strip().lower().removeprefix("vcid:").strip("{}")


def _property(ref,n):
    try:
        return ref.Properties[n]
    except (LookupError,TypeError):
        return None


class VcHost:
    def __init__(self,app,asset_index=None,*,core=None,features=None,geometry=None):
        if core is None:
            import vcCore as core
        if features is None:
            import vcFeatures as features
        if geometry is None:
            import vcGeometry as geometry
        self.app,self.core,self.features,self.geometry=app,core,features,geometry
        self._thread=threading.get_ident()
        self._active=None
        self._camera=None
        index={}
        for key,p in (asset_index or {}).items():
            token=_catalog_id(key)
            if not token or token in index:
                raise HostUnsupported("catalog allowlist has ambiguous identity")
            index[token]=p
        self._assets=index
        self._catalog_handles={}

    def world(self):
        if self._thread!=threading.get_ident():
            raise PlacementError("VC native scene calls require their original UI thread")
        native=self.app.WorldManager.ActiveWorld
        if native is None:
            self._active=None
        elif self._active is None or not self._same(native,self._active):
            self._active=native
            self._camera=None
        return self._active

    @staticmethod
    def _same(a,b):
        return a is b or (a is not None and b is not None and a==b)

    def _check(self, world):
        if world is None or self.world() is not world:
            raise PlacementError("active VC scene changed")

    def contains(self,world,ref):
        self._check(world)
        return any(self._same(ref,v) for v in world.Components)

    def members(self,world):
        self._check(world)
        return tuple(world.Components)

    def _snapshot(self,world):
        # VC names are unique (vcNode.Name). Use them only to keep the
        # snapshot linear; a same-name replacement is NOT the same object.
        snapshot={}
        for ref in self.members(world):
            if not isinstance(ref,self.core.vcComponent) or ref.IsValid is not True:
                raise PlacementError("invalid native scene member")
            name=ref.Name
            if not isinstance(name,str) or not name or name in snapshot:
                raise PlacementError("ambiguous native scene identities")
            snapshot[name]=(ref,ref.Parent)
        return snapshot

    def _root(self,world,ref):
        # The vendor's vcWorld IS the simulation root node. Both the direct
        # vcNode.Parent and the owning vcNode.World must identify this one.
        return (isinstance(ref,self.core.vcComponent) and ref.IsValid is True and
                self._same(ref.Parent,world) and self._same(ref.World,world))

    def _new(self,world,callback):
        self._check(world)
        before=self._snapshot(world)
        try:
            after_ref=callback()
            after=self._snapshot(world)
            if not self._root(world,after_ref):
                raise HostUncertain("new native component is not a verified direct world root")
            name=after_ref.Name
            new=after.get(name)
            if (len(after)!=len(before)+1 or name in before or new is None or
                    not self._same(new[0],after_ref) or not self._same(new[1],world)):
                raise HostUncertain("native creation did not prove one distinct root addition")
            for key,(old,parent) in before.items():
                current=after.get(key)
                if current is None or not self._same(current[0],old) or not self._same(current[1],parent):
                    raise HostUncertain("native creation changed an existing identity or parent")
            return after_ref
        except HostUncertain:
            raise
        except Exception as exc:
            raise HostUncertain("native creation raised before ownership could be established") from exc

    def mark_layout_modified(self,world):
        self._check(world)
        world.LayoutModified=True
        if world.LayoutModified is not True:
            raise PlacementError("native layout did not retain the modified flag")

    def _discard_new(self,world,ref):
        if self.contains(world,ref) and self.can_delete(world,ref):
            self.delete(world,ref)
        if self.contains(world,ref):
            raise HostUncertain("native setup failed with residual component")

    def create(self,world,row,origin):
        try:
            points,triangles=mesh_for(row,origin)
        except (ValueError,KeyError,TypeError) as exc:
            raise HostUnsupported("unsupported authored geometry") from exc
        # No fixed role name: VC throws for name conflicts, and the authored
        # role is already retained on the geometry/placement record.
        ref=self._new(world,world.createComponent)
        try:
            self.set_visible(world,ref,False)
            feat=ref.RootFeature.create(self.features.vcFeatureType.GEOMETRY,"CAD2VC Envelope")
            g=feat.Geometry
            mesh=g.createGeometrySet(self.geometry.vcGeometrySetType.TRIANGLE_SET)
            ids=[mesh.addPoint(self.core.vcVector.new(*point)) for point in points]
            for a,b,c in triangles:
                mesh.addTriangle(ids[a],ids[b],ids[c])
            mesh.update()
            update=getattr(g,"update",None)
            if callable(update):
                update()
            g.setModified()
            ref.update()
            return ref
        except Exception:
            self._discard_new(world,ref)
            raise

    def _asset(self,key):
        try:
            path=Path(self._assets[key])
            if not path.is_absolute() or not path.drive or str(path).startswith(("//",chr(92)*2)):
                raise ValueError
            if path.suffix.lower() not in (".vcmx",".vcm") or any(p in (".","..") for p in path.parts):
                raise ValueError
            for part in (*reversed(path.parents),path):
                s=part.lstat()
                if stat.S_ISLNK(s.st_mode) or getattr(s,"st_file_attributes",0)&0x400:
                    raise ValueError
            if not path.is_file():
                raise ValueError
            return path
        except (KeyError,OSError,TypeError,ValueError):
            raise HostUnsupported("exact local catalog asset is missing or unsafe") from None

    @staticmethod
    def _validate_model(stream,key,suffix):
        try:
            with zipfile.ZipFile(stream) as archive:
                meta=archive.getinfo("model.xml")
                if meta.file_size>1_000_000:
                    raise ValueError
                files=[item.filename for item in archive.infolist()]
                if len(files)!=len(set(files)):
                    raise ValueError
                entries=set(files)
                if "component.rsc" not in entries or (suffix==".vcmx" and
                        not ({"component.dat","layout.rsc"} & entries)):
                    raise ValueError
                text=archive.read(meta)
                if b"\0" in text or b"<!DOCTYPE" in text or b"<!ENTITY" in text:
                    raise ValueError
                props={}
                doc=ElementTree.fromstring(text)
                for p in doc.findall(".//{*}Property"):
                    name=p.get("name")
                    val=(p.text or "").strip()
                    if name in ("VCID","ModelType"):
                        if name in props and props[name]!=val:
                            raise ValueError
                        props[name]=val
                if props.get("ModelType","").casefold()!="component" or _catalog_id(props.get("VCID"))!=key:
                    raise ValueError
        except (OSError, KeyError, zipfile.BadZipFile, ElementTree.ParseError,
                ValueError, RuntimeError, NotImplementedError):
            raise HostUnsupported("local archive does not attest the exact catalog component") from None

    def _attest_native(self,ref,key):
        prop=_property(ref,"VCID")
        if prop is not None and _catalog_id(prop.Value)!=key:
            raise HostUnsupported("native catalog identity differs from blueprint")
        self._catalog_handles[id(ref)]=(ref,key)

    def load(self,world,vcid):
        key=_catalog_id(vcid)
        path=self._asset(key)
        ref=None
        try:
            # Keep the approved asset handle open across a synchronous native
            # read; the allowlist is local and never taken from a blueprint URI.
            with path.open("rb") as stream:
                self._validate_model(stream,key,path.suffix.lower())
                ref=self._new(world,lambda:self.app.loadVCMX(str(path)))
            self.set_visible(world,ref,False)
            self._attest_native(ref,key)
            return ref
        except Exception:
            if ref is not None:
                self._discard_new(world,ref)
            raise

    def clone(self,world,ref):
        if not self.contains(world,ref):
            raise PlacementError("catalog prototype no longer exists")
        verified=self._catalog_handles.get(id(ref))
        if verified is None or verified[0] is not ref:
            raise HostUnsupported("catalog prototype was not attested")
        other=self._new(world,lambda:ref.clone(shared=False))
        try:
            self.set_visible(world,other,False)
            self._attest_native(other,verified[1])
            return other
        except Exception:
            self._discard_new(world,other)
            raise

    def fit(self,world,ref,eq):
        self._check(world)
        verified=self._catalog_handles.get(id(ref))
        key=_catalog_id(eq["vcCatalogHint"])
        if verified is None or verified[0] is not ref or verified[1]!=key:
            raise HostUnsupported("native asset identity readback failed")
        self._attest_native(ref,key)
        original=ref.BoundingBox
        center,half=_xyz(original.Center),_xyz(original.HalfDiagonal)
        offset=eq.get("catalogOriginToCenterMm",eq.get("localOffsetMm"))
        size=tuple(2*d for d in half)
        lower=(center[0],center[1],center[2]-half[2])
        # Do not guess exposed options, scale a guided conveyor, or use an
        # invisible work envelope as geometric evidence. Mismatch abstains.
        if not _near(size,eq["sizeMm"],.05) or not _near(lower,offset,.05):
            raise HostUnsupported("native asset envelope does not match the signed dimensions and anchor")

    def set_pose(self,world,ref,pose):
        self._check(world)
        vec=self.core.vcVector.new
        axes=[vec(*pose[i:i+3]) for i in (0,4,8,12)]
        ref.WorldPositionMatrix=self.core.vcMatrix.new(*axes)
        ref.update()

    def read_pose(self,world,ref):
        self._check(world)
        m=ref.WorldPositionMatrix
        return (*_xyz(m.N),0.0,*_xyz(m.O),0.0,*_xyz(m.A),0.0,*_xyz(m.P),1.0)

    def set_visible(self,world,ref,value):
        self._check(world)
        ref.Visible=value

    def get_visible(self,world,ref):
        self._check(world)
        return bool(ref.Visible)

    def set_markers(self,world,ref,markers):
        self._check(world)
        for name,value in markers.items():
            p=_property(ref,name)
            if p is None:
                kind=self.core.vcPropertyType.BOOL if isinstance(value,bool) else self.core.vcPropertyType.STRING
                p=ref.Properties.create(kind,name)
            p.Value=value

    def get_markers(self,world,ref):
        self._check(world)
        result={}
        for name in _MARKERS:
            prop=_property(ref,name)
            if prop is not None:
                result[name]=prop.Value
        return result

    def can_delete(self,world,ref):
        self._check(world)
        if not self.contains(world,ref) or not self._root(world,ref):
            return False
        for component in world.Components:
            if not self._same(component,ref) and self._same(getattr(component,"Parent",None),ref):
                return False
        # Native component children may include geometry nodes. Only another
        # component is a destructive dependency, never one's built-in nodes.
        return not any(isinstance(child,self.core.vcComponent) for child in ref.Children)

    def delete(self,world,ref):
        if not self.can_delete(world,ref):
            raise PlacementError("native component dependencies changed; preserve")
        ref.delete()
        if not self.contains(world,ref):
            self._catalog_handles.pop(id(ref),None)

    def _cam(self,world):
        self._check(world)
        find=getattr(world,"findCamera",None)
        camera=find() if callable(find) else None
        if camera is None:
            find=getattr(self.app,"findCamera",None)
            camera=find() if callable(find) else None
        return camera

    def read_camera(self,world):
        camera=self._cam(world)
        if camera is None:
            self._camera=None
            return None
        self._camera=camera
        target=getattr(camera,"CenterOfInterest",None)
        if target is None:
            target=getattr(camera,"Coi",None)
        if target is None:
            return None
        eye,look=_xyz(camera.Eye),_xyz(target)
        clip_near=getattr(camera,"ClipNear",None)
        clip_far=getattr(camera,"ClipFar",None)
        if clip_near is not None and clip_far is not None:
            radius=math.dist(eye,look)
            if not 0<float(clip_near)<radius<float(clip_far):
                return None
        return eye,look

    def set_camera(self,world,eye,look):
        camera=self._cam(world)
        if camera is None or not self._same(camera,self._camera):
            raise HostUnsupported("active VC camera changed")
        attr="CenterOfInterest" if hasattr(camera,"CenterOfInterest") else "Coi"
        if not hasattr(camera,attr):
            raise HostUnsupported("native camera has no target setter")
        setattr(camera,attr,self.core.vcVector.new(*look))
        camera.Eye=self.core.vcVector.new(*eye)
