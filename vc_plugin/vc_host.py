"""Small Visual Components 5.1/5.2 adapter.

The native view, proprietary model import and geometry rendering are NOT_RUN
in headless automation. This module does not silently substitute for assets.
"""
from io import BytesIO
import json
import math
import os
import re
import shutil
import tempfile
import zlib
from pathlib import Path
import threading
import time
from urllib.parse import unquote, urlsplit
from xml.etree import ElementTree
import zipfile

from .blueprint import safe_path, _bounded_read, _pairs, _nonfinite
from .geometry_host import mesh_for, verify_triangles
from .placement import HostUnsupported, HostUncertain, PlacementError, _MARKERS, _near


def _same_property_value(current,target):
    if isinstance(target,bool) or isinstance(current,bool):
        return current is target
    if type(target) in (int,float) and type(current) in (int,float):
        return abs(current-target)<=1e-6
    return isinstance(target,str) and current==target


def _fit_property_value(prop,value):
    current=prop.Value
    if type(value) in (str,bool) and type(current) is type(value):
        return value
    if type(value) not in (int,float) or type(current) not in (int,float) or not math.isfinite(value):
        raise HostUnsupported("control type mismatch")
    steps=[s for s in getattr(prop,"StepValues",None) or ()
           if type(s) in (int,float) and math.isfinite(s)]
    if steps:
        value=min(steps,key=lambda s:(abs(s-value),abs(s-current)))
    lo,hi=getattr(prop,"MinValue",None),getattr(prop,"MaxValue",None)
    if lo is not None and hi is not None and lo<hi:
        value=min(hi,max(lo,value))
    return round(value) if type(current) is int else float(value)


def _xyz(v):
    return tuple(float(getattr(v,n)) for n in ("X","Y","Z"))


def _catalog_id(value):
    return str(value or "").strip().lower().removeprefix("vcid:").strip("{}")


def _property(ref,n):
    try:
        return ref.Properties[n]
    except (LookupError,TypeError):
        return None


def _local_file(value):
    if not isinstance(value, (str,Path)):
        raise ValueError
    path=Path(value)
    if (not path.is_absolute() or ".." in path.parts or len(str(path))>2048 or
            any(part.casefold().startswith(("photo","private","memory")) for part in path.parts[:-1])):
        raise ValueError
    path=safe_path(path)
    if path.stat().st_size>512*1024*1024:
        raise ValueError
    return path


_INDEX_BYTES = 24 * 1024 * 1024
_INDEX_ROWS = 50000
_MAX_DEMAND = 64
_ASSET_VCID = re.compile(r"[a-z0-9_.:-]{1,150}\Z")


def read_asset_index(file,demanded=None,live=lambda:True):
    """Read an explicitly authorized local map, retaining only requested exact IDs."""
    if not live():
        return {}
    p=_local_file(file)
    if not live():
        return {}
    if p.suffix.lower()!=".json" or p.stat().st_size>_INDEX_BYTES:
        raise ValueError
    if not live():
        return {}
    raw=_bounded_read(p,_INDEX_BYTES)
    if not live():
        return {}
    obj=json.loads(raw,object_pairs_hook=_pairs,parse_constant=_nonfinite)
    if not isinstance(obj,dict):
        raise ValueError
    if "schema" in obj:
        if type(obj["schema"]) is not int or obj["schema"]!=3 or not isinstance(obj.get("assets"),list) or len(obj["assets"])>_INDEX_ROWS:
            raise ValueError
        rows=((x.get("vcid"),x.get("path")) for x in obj["assets"] if isinstance(x,dict)
              and not x.get("is_deprecated") and not x.get("is_template"))
    else:
        if len(obj)>_INDEX_ROWS:
            raise ValueError
        rows=obj.items()
    out={}
    for raw,path in rows:
        if not live():
            return {}
        if not isinstance(raw,str):
            continue
        key=_catalog_id(raw)
        if (not _ASSET_VCID.fullmatch(key) or (demanded is not None and key not in demanded) or
                not isinstance(path,str) or not path or len(path)>2048):
            continue
        # Ambiguity is not resolved by ordering, path guessing or a lower
        # priority cache; it is retained until the catalog is repaired.
        if key in out and out[key]!=path:
            out[key]=None
        else:
            out[key]=path
    return out


def _asset_versions(root):
    versions=tuple(v for v in ("5.1","5.2") if v in root.parts)
    return versions if len(versions)==1 else ()


def _asset_cache_home():
    local=os.environ.get("LOCALAPPDATA")
    return Path(local)/"CAD2VC" if local and Path(local).is_absolute() else None


def _cache_path(home,version):
    return home/("asset_index_cache_"+version.replace(".","_")+".json")


def _known_asset_indexes(root,explicit):
    if explicit:
        yield explicit
        return
    yield root/"config"/"asset_index.json"
    home=_asset_cache_home()
    if home is not None:
        for version in _asset_versions(root):
            yield home/version/"asset_index.json"
            yield _cache_path(home,version)
        yield home/"asset_index_cache.json"
        yield home/"asset_index.json"


def _local_catalog_path(value,official_root):
    if not isinstance(value,str) or not value or len(value)>4096 or any(ord(c)<32 for c in value):
        raise ValueError
    url=urlsplit(value)
    if url.query or url.fragment:
        raise ValueError
    if url.scheme.casefold()=="https":
        # Offline eCatalog XML also uses web identifiers for files already
        # installed in Models. Map only this version's own Components subtree.
        # No URL is opened. The local archive and native VCID must still agree.
        prefix="/elib/"+official_root.name+"/eCat/Components/"
        if (url.netloc.casefold()!="ecat.visualcomponents.net" or official_root.name not in ("5.1","5.2")
                or not url.path.startswith(prefix) or not official_root.is_absolute()):
            raise ValueError
        parts=[unquote(s,encoding="utf-8",errors="strict") for s in url.path[len(prefix):].split("/")]
        if (not parts[-1].lower().endswith(".vcmx") or
            any(not p or p.endswith(("."," ")) or any(ord(c)<32 or c in '/\\:*?"<>|' for c in p)
                for p in parts)):
            raise ValueError
        models=official_root/"Models"/"Components"
        target=models.joinpath(*parts)
        if not target.is_relative_to(models):
            raise ValueError
        return str(target)
    if url.scheme.casefold()!="file" or url.netloc.casefold() not in ("","localhost"):
        raise ValueError
    raw=unquote(url.path,encoding="utf-8",errors="strict")
    if os.name=="nt" and re.match(r"^/[a-zA-Z]:/",raw):
        raw=raw[1:]
    path=Path(raw)
    # Reject sanitized-but-ambiguous forms before considering the archive:
    # no server paths, relative paths, traversal or unrelated directory trees.
    if (not path.is_absolute() or raw.startswith(("//",chr(92)*2)) or ".." in path.parts or
            any(ord(c)<32 for c in raw) or not path.is_relative_to(official_root)):
        raise ValueError
    return str(path)


def _digest_model(stream):
    import hashlib
    stream.seek(0)
    digest=hashlib.sha256()
    for block in iter(lambda:stream.read(1024*1024),b""):
        digest.update(block)
    stream.seek(0)
    return digest.hexdigest()


def model_choices(root,query,live):
    """Local search only. Never resolve a file from a drawing or download a URL."""
    query=query.strip().strip('"')
    local=Path(query)
    if local.is_absolute():
        if local.suffix.lower()!=".vcmx":
            raise ValueError()
        source=_local_file(local)
        with source.open("rb") as stream:
            key=VcHost._validate_model(stream,None,".vcmx")
            sha=_digest_model(stream)
        return [dict(path=str(source),key=key,sha=sha,title=source.stem)]
    if not 2<=len(query)<=160 or not query.isprintable():
        return []
    rows=[]
    public=Path(os.environ.get("PUBLIC",""))
    if not public.is_absolute():return []
    for version in _asset_versions(root):
        base=public/"Documents"/"Visual Components"/version
        names={}
        found=_xml_index(base/".eCat"/"catalog.xml",base,None,live,names)
        for key,value in found.items():
            if not live():return []
            if not value or not _ASSET_VCID.fullmatch(key):continue
            path=Path(value)
            title=names.get(key) or path.stem
            if (query.casefold() not in (title+" "+path.stem+" "+key).casefold()
                    or not path.is_file()):continue
            rows.append(dict(path=str(path),key=key,title=title[:160],sha=""))
    return sorted(rows,key=lambda r:(query.casefold() not in (r["title"].casefold(),r["key"]),
                                      r["title"].casefold(),r["key"]))


def _xml_index(path,official_root,wanted,live,names=None):
    if not live():
        return {}
    source=_local_file(path)
    if not live():
        return {}
    raw=_bounded_read(source,16*1024*1024)
    if not live():
        return {}
    if b"\0" in raw or b"<!DOCTYPE" in raw or b"<!ENTITY" in raw:
        raise ValueError
    # Match siblings inside one real VcmComponent, never juxtaposed/nested
    # XML fields. Clear each finished row to avoid retaining a catalog DOM.
    depth=0
    count=0
    found={}
    for event,el in ElementTree.iterparse(BytesIO(raw),events=("start","end")):
        tag=el.tag.rsplit("}",1)[-1]
        if event=="start":
            depth+=1
            if depth==1 and tag!="Components":
                raise ValueError
            if depth>6:
                raise ValueError
            continue
        if depth==2:
            count+=1
            if count>10000 or not live():
                raise ValueError
            if tag=="VcmComponent":
                fields={}
                for child in el:
                    name=child.tag.rsplit("}",1)[-1]
                    if name in ("VcId","File","ModelType","IsDeprecated"):
                        if name in fields or len(child):
                            fields={}
                            break
                        fields[name]=(child.text or "").strip()
                key=_catalog_id(fields.get("VcId"))
                if (wanted is None or key in wanted) and fields.get("ModelType","").casefold()=="component" and (
                        fields.get("IsDeprecated","false").casefold()=="false"):
                    try:
                        item=_local_catalog_path(fields.get("File"),official_root)
                    except (UnicodeError,ValueError):
                        pass
                    else:
                        if names is not None:
                            names[key]=next(((c.text or "").strip() for c in el if c.tag.rsplit("}",1)[-1]=="Name"),"")
                        found[key]=None if key in found and found[key]!=item else item
            el.clear()
        depth-=1
    return found


def _official_catalogs(root,wanted,live):
    public=os.environ.get("PUBLIC")
    if not wanted or not public or not Path(public).is_absolute():
        return {}
    found={}
    for version in _asset_versions(root) or ("5.1","5.2"):
        if not live():
            return {}
        base=Path(public)/"Documents"/"Visual Components"/version
        try:
            rows=_xml_index(base/".eCat"/"catalog.xml",base,wanted,live)
        except (OSError,ValueError,ElementTree.ParseError,RecursionError,OverflowError):
            continue
        for key,item in rows.items():
            found[key]=None if key in found and found[key]!=item else item
    return found if live() else {}


def _save_owned_cache(path,version,additions,live=lambda:True):
    # The only write is an exact plugin-managed cache file. Generic/user
    # indexes are never written. Colliding non-managed files are preserved.
    if not additions or not live():
        return
    home=safe_path(path.parent,directory=True)
    if not live():
        return
    path=home/path.name
    lock=path.with_suffix(".lock")
    stamp="CAD2VC managed catalog cache"
    with lock.open("xb"):
        pass
    try:
        if not live():
            return
        kept={}
        before=None
        existing=path.exists()
        if not live():
            return
        if not existing:
            existing=path.is_symlink()
            if not live():
                return
        if existing:
            verified=_local_file(path)
            if not live():
                return
            before=_bounded_read(verified,3*1024*1024)
            if not live():
                return
            obj=json.loads(before,object_pairs_hook=_pairs,parse_constant=_nonfinite)
            if not live():
                return
            if (type(obj) is not dict or type(obj.get("schema")) is not int or obj["schema"]!=3 or
                    obj.get("managedBy")!=stamp or obj.get("version")!=version or
                    not isinstance(obj.get("assets"),list) or len(obj["assets"])>1024):
                return
            kept={r["vcid"]:r["path"] for r in obj["assets"] if
                  type(r) is dict and type(r.get("vcid")) is str and _ASSET_VCID.fullmatch(r["vcid"])
                  and type(r.get("path")) is str and len(r["path"])<=2048}
        for key,value in additions.items():
            kept.pop(key,None)
            kept[key]=str(value)
        payload=dict(schema=3,managedBy=stamp,version=version,
                     assets=[dict(vcid=k,path=p) for k,p in list(kept.items())[-1024:]])
        raw=json.dumps(payload,ensure_ascii=True,separators=(",",":")).encode("utf-8")
        if len(raw)>3*1024*1024 or not live():
            return
        with tempfile.TemporaryDirectory(dir=home,prefix="cad2vc-index-") as scratch:
            if not live():
                return
            stage=Path(scratch)/"asset_index.json"
            with stage.open("xb") as f:
                if not live():
                    return
                f.write(raw)
            if not live():
                return
            if before is None:
                # Hardlink creation fails (without overwrite) if the name
                # appeared after the check. Never begin publication late.
                os.link(stage,path)
            else:
                verified=_local_file(path)
                if not live():
                    return
                current=_bounded_read(verified,3*1024*1024)
                if current==before and live():
                    os.replace(stage,path)
    finally:
        lock.unlink(missing_ok=True)


def _selected_asset(index,key,allow_extensionless):
    try:
        path=_local_file(index[key])
        if path.suffix.lower() not in (".vcmx",".vcm") and not (allow_extensionless and not path.suffix):
            raise ValueError
        return path
    except (KeyError,OSError,TypeError,ValueError):
        raise HostUnsupported("exact local catalog asset is missing or unsafe") from None


def discover_assets(roots):
    """Legacy offline diagnostic helper; never called by the native index."""
    index={}
    pending=list(roots)
    remaining=50000
    while pending:
        try:
            root=safe_path(pending.pop(),directory=True)
            with os.scandir(root) as entries:
                for item in entries:
                    remaining-=1
                    if remaining<0:
                        return {}  # truncated scan cannot establish unique identities
                    try:
                        if item.is_dir(follow_symlinks=False):
                            if not item.name.casefold().startswith(("photo","private","memory")):
                                pending.append(Path(item.path))
                            continue
                        if not item.is_file(follow_symlinks=False):
                            continue
                        p=Path(item.path)
                        suffix=p.suffix.lower()
                        if suffix not in (".vcmx",".vcm",""):
                            continue
                        with _local_file(p).open("rb") as stream:
                            if stream.read(2)!=b"PK":
                                continue
                            stream.seek(0)
                            key=VcHost._validate_model(stream,None,suffix or ".vcmx")
                        if key in index and index[key]!=p:
                            index[key]=None
                        else:
                            index[key]=p
                    except (HostUnsupported,OSError,ValueError):
                        continue
        except (OSError,ValueError):
            continue
    return index


class VcHost:
    def __init__(self,app,asset_index=None,*,core=None,features=None,geometry=None):
        if core is None:
            import vcCore as core
        if features is None:
            import vcFeatures as features
        if geometry is None:
            import vcGeometry as geometry
        self.app,self.core,self.features,self.geometry=app,core,features,geometry
        self.inside_model_load=False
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
        self._worker=self._stage=self._index_request=self._asset_problems=None
        self._asset_stats=dict(requested=0,opened=0,verified=0,duration_ms=0,timed_out=False)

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
            label = "CAD2VC Envelope"
            role = row.get("role")
            if role == "equipment_proxy":
                label = "CAD2VC C 占位 {} {}".format(row["groupId"], row["ownerId"])
                if row.get("transportRun"):
                    label="CAD2VC 辊道 {} {}".format(row["transportRun"],row["ownerId"])
                # The outgoing proxy stays live until this entire batch passes.
                # VC component names are unique even for hidden items.
                used={str(getattr(item,"Name","")).casefold() for item in self.members(world) if item is not ref}
                name=label
                serial=1
                while name.casefold() in used:
                    serial+=1
                    name=label+" ("+str(serial)+")"
                ref.Name = name
            feat=ref.RootFeature.create(self.features.vcFeatureType.GEOMETRY,label)
            g=feat.Geometry
            mesh=g.createGeometrySet(self.geometry.vcGeometrySetType.TRIANGLE_SET)
            ids=[mesh.addPoint(self.core.vcVector.new(*point)) for point in points]
            for a,b,c in triangles:
                mesh.addTriangle(ids[a],ids[b],ids[c])
            # Native materials are optional. Preserve the host default on
            # installations that have a different local material library.
            lookup=getattr(self.app,"findMaterial",None)
            if callable(lookup):
                try:
                    name={"column":"steel","fence_post":"dark_grey","fence_panel":"transp_yellow",
                          "equipment_proxy":"transp_blue","wall_body":"grey","lintel":"grey","sill":"grey"}.get(role)
                    material=lookup(name) if name else None
                    if material is not None:
                        mesh.Material=material
                except (AttributeError,LookupError,RuntimeError,TypeError,ValueError):
                    pass
            mesh.update()
            update=getattr(g,"update",None)
            if callable(update):
                update()
            g.setModified()
            # The editable feature is distinct from evaluated node geometry.
            # Component.update alone can leave an empty, apparently valid root.
            feat.rebuild()
            ref.update()
            self.verify_shape(world,ref,row,origin)
            return ref
        except Exception:
            self._discard_new(world,ref)
            raise

    def verify_shape(self,world,ref,row,origin):
        self._check(world)
        if row.get("equipment") is not None:
            eq=row["equipment"]
            lower=self.fit(world,ref,eq)
            if lower is not None:
                matrix=self.read_pose(world,ref)
                base=tuple(matrix[i+12]+sum(lower[j]*matrix[j*4+i] for j in range(3)) for i in range(3))
                if not _near(base,(*eq["centerMm"],row["zMinMm"]),.002):
                    raise HostUnsupported("catalog base or center shifted after publication")
            return
        try:
            points,triangles=mesh_for(row,origin)
            verify_triangles(points,triangles,ref.Geometry.GeometrySets)
        except (AttributeError,IndexError,TypeError,ValueError,RuntimeError) as exc:
            raise HostUnsupported("NATIVE_MESH_READBACK_FAILED") from exc

    @property
    def indexing(self):
        request=self._index_request
        if request is None:
            return False
        result,cancel,ends=request
        if (not result[1] and time.monotonic()<ends and self._worker is not None
                and self._worker.is_alive()):
            return True
        # Only consume the coherent snapshot the worker published before
        # doing another file operation. One slow archive need not discard
        # the exact local models already attested for this same plan.
        cancel.set()
        self._assets,self._asset_problems,opened=result[0]
        self._asset_stats.update(opened=opened,verified=len(self._assets),
                                 duration_ms=max(0,round((time.monotonic()-self._index_started)*1000)),
                                 timed_out=not result[1] and time.monotonic()>=ends)
        self._index_request=None
        return False

    @property
    def asset_stats(self):
        if self.indexing:
            return {**self._asset_stats,"opened":self._index_request[0][0][2],
                    "verified":len(self._index_request[0][0][0]),
                    "duration_ms":max(0,round((time.monotonic()-self._index_started)*1000))}
        return self._asset_stats.copy()

    def cancel_index(self):
        # The file worker never mutates host/VC state. Drop its private
        # mailbox and signal abandonment; never join on the UI thread.
        request,self._index_request=self._index_request,None
        if request is not None:
            request[1].set()
        if self._asset_problems is not None:
            self._assets={}
            self._asset_problems={}
        self._asset_stats=dict(requested=0,opened=0,verified=0,duration_ms=0,timed_out=False)

    def index_local(self,root,explicit,workspace,demanded_ids=(),*,timeout=None,manual=None):
        """Resolve only scheduled IDs. No enumeration, metadata guesses or native I/O."""
        if threading.get_ident()!=self._thread:
            raise PlacementError("catalog index must be scheduled on the owning UI thread")
        self.cancel_index()
        self._stage=workspace
        self._manual=manual
        self._assets={}
        self._asset_problems={}
        # Consume at most the first bounded distinct requests, preserving
        # blueprint batch order. IDs past the bound become unmatched.
        wanted=set()
        for raw in demanded_ids:
            if isinstance(raw,str):
                key=_catalog_id(raw)
                if _ASSET_VCID.fullmatch(key):
                    wanted.add(key)
                    if len(wanted)>=_MAX_DEMAND:
                        break
        self._asset_stats["requested"]=len(wanted)
        if not wanted or (self._worker is not None and self._worker.is_alive()):
            return False
        root=Path(root)
        # Interactive scans have no deadline. The GUI can always abandon
        # the mailbox. Only diagnostic callers explicitly request a timeout.
        self._index_started=time.monotonic()
        ends=float("inf") if timeout is None else self._index_started+timeout
        cancel=threading.Event()
        result=[({},{},0),False]
        self._index_request=(result,cancel,ends)

        def live():
            return time.monotonic()<ends and not cancel.is_set()

        def work():
            approved={}
            problems={}
            seen=set()
            opened=0
            def verify(index):
                nonlocal opened
                for key,choice in sorted(index.items()):
                    if not live():
                        return False
                    seen.add(key)
                    if choice is None:
                        problems[key]="AMBIGUOUS_ASSET"
                    else:
                        try:
                            path=_selected_asset(index,key,bool(workspace))
                            if not live():
                                return False
                            opened+=1
                            result[0]=(approved.copy(),problems.copy(),opened)
                            with path.open("rb") as stream:
                                if not live():
                                    return False
                                VcHost._validate_model(stream,key,path.suffix.lower() or ".vcmx")
                                if manual is not None:
                                    digest=_digest_model(stream)
                                    if manual["sha"] and manual["sha"]!=digest:raise ValueError()
                                    manual["sha"]=digest
                                if not live():
                                    return False
                        except (HostUnsupported,OSError,ValueError):
                            if not live():
                                return False
                            problems[key]="UNVERIFIED_ASSET"
                        else:
                            if not live():
                                return False
                            approved[key]=path
                            problems[key]=None
                    if not live():
                        return False
                    result[0]=(approved.copy(),problems.copy(),opened)
                return live()
            if manual is not None:
                if wanted=={manual["key"]} and verify({manual["key"]:manual["path"]}) and live():
                    result[1]=True
                return
            for source in _known_asset_indexes(root,explicit):
                if not live():
                    return
                if len(seen)==len(wanted):
                    break
                try:
                    found=read_asset_index(source,wanted-seen,live)
                except (OSError,ValueError,TypeError,RecursionError,OverflowError):
                    if not live():
                        return
                    continue
                if not live() or not verify(found):
                    return
            official={}
            if not explicit and live() and len(seen)<len(wanted):
                candidates=_official_catalogs(root,wanted-seen,live)
                if not live() or not verify(candidates):
                    return
                official={k:p for k,p in approved.items() if k in candidates}
            if not live():
                return
            # Cache I/O is also cancellable. A canceled worker must never
            # publish a late result into a subsequent lookup.
            versions=_asset_versions(root)
            home=_asset_cache_home()
            if official and home is not None and len(versions)==1 and live():
                try:
                    _save_owned_cache(_cache_path(home,versions[0]),versions[0],official,live)
                except (OSError,ValueError,TypeError,RecursionError,OverflowError):
                    pass
            if live():
                result[1]=True

        self._worker=threading.Thread(target=work,name="CAD2VC requested catalog",daemon=True)
        try:
            self._worker.start()
        except RuntimeError:
            self.cancel_index()
            return False
        return True

    def catalog_problem(self,vcid):
        key=_catalog_id(vcid)
        if self._asset_problems is not None:
            self.indexing  # collect nonblocking; preflight is file-worker only
            return self._asset_problems.get(key,"MISSING_ASSET")
        # Compatibility for an adapter created with a preconfigured allowlist.
        if key not in self._assets:
            return "MISSING_ASSET"
        if self._assets[key] is None:
            return "AMBIGUOUS_ASSET"
        try:
            path=self._asset(key)
            with path.open("rb") as stream:
                self._validate_model(stream,key,path.suffix.lower() or ".vcmx")
        except (HostUnsupported,OSError,ValueError):
            return "UNVERIFIED_ASSET"
        return None

    def _asset(self,key):
        return _selected_asset(self._assets,key,bool(self._stage))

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
                identity=_catalog_id(props.get("VCID"))
                if (props.get("ModelType","").casefold()!="component" or
                        not re.fullmatch(r"[a-z0-9_.:-]{1,150}",identity) or
                        (key is not None and identity!=key)):
                    raise ValueError
                return identity
        except (OSError, KeyError, zipfile.BadZipFile, ElementTree.ParseError, zlib.error,
                ValueError, RuntimeError, NotImplementedError, EOFError, LookupError):
            raise HostUnsupported("local archive does not attest the exact catalog component") from None

    def _attest_native(self,ref,key):
        # vcComponent.VCID is the built-in read-only catalog identifier.
        # The editable custom Properties collection is not evidence of it.
        # Archive metadata attests the file, not what VC instantiated.
        value=getattr(ref,"VCID",None)
        if not key or not isinstance(value,str) or not value.strip() or _catalog_id(value)!=key:
            self._catalog_handles.pop(id(ref),None)
            raise HostUnsupported("native catalog identity missing or differs from blueprint")
        self._catalog_handles[id(ref)]=(ref,key)

    def _load_file(self,path):
        # VC can execute another command synchronously when the first
        # articulated component is added. Scope the signal to this API only.
        self.inside_model_load=True
        try:
            return self.app.loadVCMX(str(path))
        finally:
            self.inside_model_load=False

    def load(self,world,vcid):
        key=_catalog_id(vcid)
        path=self._asset(key)
        ref=None
        try:
            # Keep the approved asset handle open across a synchronous native
            # read; the allowlist is local and never taken from a blueprint URI.
            with path.open("rb") as stream:
                self._validate_model(stream,key,path.suffix.lower() or ".vcmx")
                selected=getattr(self,"_manual",None)
                if selected is not None and (key!=selected["key"] or _digest_model(stream)!=selected["sha"]):
                    raise HostUnsupported("selected asset changed")
                if path.suffix:
                    ref=self._new(world,lambda:self._load_file(path))
                else:
                    # eCatalog cache entries can be extensionless. Stage just the
                    # selected, attested archive for the synchronous native import.
                    with tempfile.TemporaryDirectory(dir=safe_path(self._stage,directory=True)) as folder:
                        staged=Path(folder)/"component.vcmx"
                        stream.seek(0)
                        with staged.open("xb") as out:
                            shutil.copyfileobj(stream,out,1024*1024)
                        with safe_path(staged).open("rb") as copy:
                            self._validate_model(copy,key,".vcmx")
                            ref=self._new(world,lambda:self._load_file(staged))
            self._attest_native(ref,key)
            self.set_visible(world,ref,False)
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
        self._attest_native(ref,verified[1])
        other=self._new(world,lambda:ref.clone(shared=False))
        try:
            self._attest_native(other,verified[1])
            self.set_visible(world,other,False)
            return other
        except Exception:
            self._discard_new(world,other)
            raise

    def apply_properties(self,world,ref,props):
        """Change existing scalar controls on a staged, verified component only."""
        self._check(world)
        if not self.contains(world,ref) or not self._root(world,ref):
            raise HostUnsupported("component detached")
        changed=False
        for key,requested in props.items():
            prop=_property(ref,key)
            if prop is None:
                raise HostUnsupported("missing control "+key)
            value=_fit_property_value(prop,requested)
            if not _same_property_value(prop.Value,value):
                prop.Value=value
                changed=True
        if changed:
            ref.rebuild()
            ref.update()
        self._check(world)
        if not self.properties_match(ref,props):
            raise HostUnsupported("component control readback failed")

    @staticmethod
    def properties_match(ref,props):
        return all(_same_property_value(getattr(_property(ref,k),"Value",None),v)
                   for k,v in props.items())

    def _configure(self,world,ref,eq):
        from .parametric import SPECS, controls
        spec=eq["nativeSpec"]
        props=controls(spec)
        kind=spec["role"]
        key,_,x,y=SPECS[kind]
        if key!=eq["vcCatalogHint"]:
            raise HostUnsupported("wrong template")
        if kind=="gantry":
            for k in ("Overhang1","Overhang2"):
                if _property(ref,k) is not None:
                    props[k]=0.
        if kind not in ("gate","track"):
            self.apply_properties(world,ref,props)
        # The nominal deck excludes rails, hitches, posts or the fixed carriage.
        # Reconcile against the rebuilt asset, not a catalog default envelope.
        extent=[2*v for v in _xyz(ref.BoundingBox.HalfDiagonal)]
        if kind=="gantry":
            extent[0]=extent[1]
        for i,k in enumerate((x,y)):
            if not k:
                continue
            target=spec["length" if not i else "width"]
            p=_property(ref,k)
            if p is None:
                raise HostUnsupported("missing dimension")
            delta=target-extent[i]
            desired=p.Value+delta/(2 if kind=="gate" else 1)
            if not math.isfinite(desired) or desired<=0 or (kind=="gate" and not 250<=desired<=1500):
                raise HostUnsupported("illegal component dimension")
            props[k]=_fit_property_value(p,desired)
        self.apply_properties(world,ref,props)
        eq["readback"]=props

    def fit(self,world,ref,eq):
        self._check(world)
        verified=self._catalog_handles.get(id(ref))
        key=_catalog_id(eq["vcCatalogHint"])
        if (verified is None or verified[0] is not ref or verified[1]!=key or
                not self.contains(world,ref) or not self._root(world,ref)):
            raise HostUnsupported("native asset identity readback failed")
        self._attest_native(ref,key)
        if eq.get("nativeSpec"):
            self._configure(world,ref,eq)
        original=ref.BoundingBox
        center,half=_xyz(original.Center),_xyz(original.HalfDiagonal)
        offset=eq.get("catalogOriginToCenterMm",eq.get("localOffsetMm"))
        size=tuple(2*d for d in half)
        lower=(center[0],center[1],center[2]-half[2])
        if eq.get("matchReason")=="USER_NATIVE" and eq.get("status")=="USER_CONFIRMED":
            slot=eq["reservationMm"]
            if (not all(math.isfinite(v) for v in (*size,*lower,*slot)) or min(size)<=0
                    or any(size[i]>slot[i]+.002 for i in range(3))
                    or min(size[i]/slot[i] for i in range(2))<.7699):
                raise HostUnsupported("native component outside CAD reservation")
            eq.update(sizeMm=list(size),catalogOriginToCenterMm=list(lower))
            return lower
        if eq.get("matchReason")=="USER_LOCAL" and eq.get("status")=="USER_CONFIRMED":
            slot=eq.get("reservationMm")
            manual=getattr(self,"_manual",None)
            if (not manual or manual["key"]!=key or not manual["sha"] or not slot or len(slot)!=2
                    or not all(math.isfinite(t) for t in (*size,*lower,*slot))
                    or min(size)<=0 or max(size)>30000 or any(size[i]>slot[i]+.002 for i in (0,1))):
                raise HostUnsupported("custom asset exceeds measured CAD reservation")
            eq.update(sizeMm=list(size),catalogOriginToCenterMm=list(lower),matchReason="USER_SELECTED_SIMILAR")
            return lower
        # Only manually reviewed suggestions can use a rounded index. The
        # independently measured footprint still has to fit its reservation.
        if eq.get("matchReason")=="USER_SELECTED_SIMILAR" and eq.get("status")=="USER_CONFIRMED":
            allowed=eq.get("reservationMm")
            if (not allowed or len(allowed)!=2 or not all(math.isfinite(x) and x>0 for x in (*size,*allowed))
                    or not _near(size,eq["sizeMm"],.20) or not _near(lower,offset,.20)
                    or any(size[i] > allowed[i]+.002 for i in (0,1))):
                raise HostUnsupported("native asset outside reviewed reservation or anchor")
            return lower
        # Verified exact assets keep the original, stricter identity gate.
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
        if camera is None:
            # A single current view is unambiguous. Never create a camera
            # or pick a user view arbitrarily in a multi-view layout.
            views=getattr(world,"Views",None)
            if views is not None:
                it=iter(views)
                view=next(it,None)
                if view is not None and next(it,None) is None:
                    candidate=getattr(view,"Camera",None)
                    if getattr(candidate,"Eye",None) is not None:
                        camera=candidate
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
        render=getattr(self.app,"render",None)
        if callable(render):
            render()
