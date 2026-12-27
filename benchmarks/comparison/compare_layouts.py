"""Compare paired local blueprints without printing filenames, IDs or coordinates."""
from collections import Counter
import json
from pathlib import Path
import sys


def compare(before,after):
    if (not before["source"].get("sha256") or before["source"]["sha256"]!=after["source"]["sha256"]
            or before["units"]!=after["units"] or before.get("dimensionsMm")!=after.get("dimensionsMm")):
        raise ValueError("Input or dimension settings differ")
    result={}
    for name in ("walls","columns","fences","openings","equipment"):
        def rows(data):
            for row in data[name]:
                refs=tuple(sorted(row.get("sourceIds",())))
                if not refs:
                    raise ValueError("Missing provenance")
                # Ignore unstable enumeration, group and diagnostic identifiers.
                shape={k:v for k,v in row.items() if k not in (
                    "id","groupId","assumptionNote","sourceIds","hostId","peerHostId",
                    "enclosedIslandId","blockFamily","status","matchScore","matchMargin")}
                yield refs,json.dumps(shape,sort_keys=True),row["status"]
        left,right=Counter(rows(before)),Counter(rows(after))
        def refs(rows):
            totals=Counter()
            for (key,_,_),n in rows.items():
                totals[key]+=n
            return totals
        old,new=refs(left),refs(right)
        unchanged=sum((left & right).values())
        result[name]=dict(unchanged=unchanged,changed=sum((old & new).values())-unchanged,
                          missing=sum((old-new).values()),added=sum((new-old).values()))
    rejected={r["id"] for r in after["groups"] if r["status"]=="RED_UNRESOLVED"}
    candidates=after["candidateReview"]
    if len(candidates)!=len(rejected) or {r["groupId"] for r in candidates}!=rejected:
        raise ValueError("Incomplete candidate ledger")
    result["diagnostics"]=dict(groups=len(rejected),linked=sum(bool(a["owners"]) for a in candidates),
                               clashes=len(after["assembly3d"]["clashes"]),
                               intrusions=len(after["assembly3d"]["apertureIntrusions"]))
    return result


if __name__=="__main__":
    paths=sys.argv[1:]
    if not paths or len(paths)%2:
        raise SystemExit("Supply previous and current local blueprints in pairs")
    for i in range(0,len(paths),2):
        pair=[json.loads(Path(path).read_bytes()) for path in paths[i:i+2]]
        print(json.dumps(compare(*pair),sort_keys=True))
