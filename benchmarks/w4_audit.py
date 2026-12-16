"""CAD2VC Wave 4 independent offline AST gate (never imports the plugin)."""
from __future__ import annotations

import ast
from pathlib import Path
import sys


VC_API = frozenset(("vcCommand", "vcApplication", "vcMatrix", "vcVector",
                    "vcComponent", "vcScript", "vcProperty", "vcHelpers",
                    "vcCore", "vcFeatures", "vcGeometry"))
FORBIDDEN = frozenset(("tkinter", "_tkinter", "numpy", "torch", "PIL", "requests",
                       "jsonschema", "scipy", "pandas", "PySide2", "PySide6", "win32api",
                       "win32gui", "pywinauto", "clr"))
MAX_SOURCE_BYTES = 2_000_000


class AuditError(ValueError):
    pass


def _source(path):
    raw=path.read_bytes()
    if len(raw)>MAX_SOURCE_BYTES:
        raise AuditError("runtime source exceeds the static audit budget")
    return raw.decode("utf-8-sig")


def inspect_tree(tree, *, local, allowed_stdlib=None):
    stdlib=set(sys.stdlib_module_names if allowed_stdlib is None else allowed_stdlib)
    local=set(local)
    errors=[]
    observed=set()
    importlib_aliases={"importlib"}
    direct_dynamic={"__import__"}
    for node in ast.walk(tree):
        if isinstance(node,ast.Import):
            for item in node.names:
                if item.name=="importlib":
                    importlib_aliases.add(item.asname or item.name)
        if isinstance(node,ast.ImportFrom) and node.level==0 and node.module=="importlib":
            for item in node.names:
                if item.name=="import_module":
                    direct_dynamic.add(item.asname or item.name)

    def record(module, node, *, relative=False):
        base=module.partition(".")[0]
        if base in FORBIDDEN:
            errors.append(f"L{node.lineno}: forbidden runtime dependency {base}")
        elif base and not relative and base not in stdlib and base not in VC_API and base not in local:
            errors.append(f"L{node.lineno}: unknown/nonstdlib import {base}")
        if base:
            observed.add(base)

    for n in ast.walk(tree):
        if isinstance(n,ast.Import):
            for item in n.names:
                record(item.name,n)
        elif isinstance(n,ast.ImportFrom):
            record(n.module or "",n,relative=n.level>0)
        elif isinstance(n,ast.Attribute) and n.attr=="OnRender":
            errors.append(f"L{n.lineno}: runtime OnRender scheduling hook")
        elif isinstance(n,ast.Call):
            f=n.func
            direct=isinstance(f,ast.Name) and f.id in direct_dynamic
            indirect=(isinstance(f,ast.Attribute) and f.attr=="import_module" and isinstance(f.value,ast.Name)
                      and f.value.id in importlib_aliases)
            if direct or indirect:
                if not n.args or not isinstance(n.args[0],ast.Constant) or not isinstance(n.args[0].value,str):
                    errors.append(f"L{n.lineno}: nonliteral dynamic dependency cannot be audited")
                else:
                    record(n.args[0].value,n,relative=n.args[0].value.startswith("."))
            if (isinstance(f,ast.Name) and f.id in ("eval","exec")) or (
                    isinstance(f,ast.Attribute) and f.attr in ("exec_module", "load_module")):
                errors.append(f"L{n.lineno}: runtime code-loading path cannot be covered by import audit")
    return observed,errors


def audit_plugin(package):
    package=Path(package).resolve(strict=True)
    if not package.is_dir():
        raise AuditError("plugin package root is not a directory")
    paths=sorted(package.rglob("*.py"))
    if not paths:
        raise AuditError("no runtime Python files to audit")
    local={package.name} | {p.stem for p in paths} | {p.parent.name for p in paths}
    all_imports=set()
    audited=[]
    faults=[]
    for candidate in paths:
        relative=candidate.relative_to(package).as_posix()
        if not candidate.resolve(strict=True).is_relative_to(package):
            raise AuditError(f"redirected runtime Python path: {relative}")
        raw=_source(candidate)
        # In-memory compile, no pyc or Python/Visual Components launcher involved.
        parsed=ast.parse(raw,filename=relative,feature_version=(3,11))
        names,errors=inspect_tree(parsed,local=local)
        all_imports.update(names)
        faults.extend(f"{relative}:{e}" for e in errors)
        audited.append(relative)
    if faults:
        raise AuditError("; ".join(faults))
    return {"runtimePythonFileCount":len(audited), "files":audited,
            "importRoots":sorted(all_imports),"thirdPartyImports":0,"tkinterImports":0,
            "onRenderSchedulingReferences":0,"grammarFloor":"Python 3.11 syntax"}
