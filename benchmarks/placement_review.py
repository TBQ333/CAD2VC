"""Local, read-only placement comparison. Reports counts, never raw geometry or paths."""
import argparse
from collections import Counter
import json
import math
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from vc_plugin.blueprint import Blueprint, ContractError


def inspect(path):
    data = json.loads(path.read_bytes())
    plan = Blueprint.load(path)
    try:
        rows = plan.batch()
    except ContractError as exc:
        if str(exc) not in ("NO_PLACEABLE_MEMBERS", "AUTOMATIC_NOT_ALLOWED"):
            raise
        rows = ()
    owners = {r["ownerId"] for r in rows}
    def counts(source):
        return dict(sorted(Counter(source).items()))
    kinds = ("walls", "columns", "fences", "openings", "equipment")
    active = {k: [r for r in data[k] if r["id"] in owners] for k in kinds}
    # A gap is not necessarily a body. Count supported voids separately.
    active["openings"] = [o for o in data["openings"] if o["status"] == "VERIFIED" and
                          o["hostId"] in owners and o["peerHostId"] in owners]
    walls = {tuple(sorted(r["sourceIds"])): math.dist(r["startMm"], r["endMm"])
             for r in active["walls"]}
    a = data["assembly3d"]
    summary = dict(
        entities=data["source"]["entityCount"], coverage=data["source"]["coverage"],
        engineMs=round(data["source"]["elapsedMs"]), candidates={k: len(data[k]) for k in kinds},
        autoOwners={k: len(v) for k, v in active.items()}, autoBodies=counts(r["role"] for r in rows),
        wallAxisMetres=round(sum(math.dist(r["startMm"], r["endMm"]) for r in active["walls"])/1000, 3),
        issues=counts(i["severity"] for i in data["issues"]),
        allEnvelopeClashes=a["threeDimensionalClashes"], committedClashes=a["committedClashes"],
        autoCatalogRequests=len(plan.catalog_demand()) if rows else 0)
    return data["source"]["sha256"], summary, walls


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("blueprint", type=Path)
    cli.add_argument("--compare", type=Path)
    args = cli.parse_args()
    identity, report, walls = inspect(args.blueprint.resolve())
    if args.compare:
        old_identity, old_report, old = inspect(args.compare.resolve())
        if not identity or identity != old_identity:
            raise ValueError("Different source drawings")
        report["wallSourceChanges"] = dict(added=len(walls.keys()-old.keys()),
             removed=len(old.keys()-walls.keys()),
             removedMetres=round(sum(old[x] for x in old.keys()-walls.keys())/1000, 3))
        report["previousAutoOwners"] = old_report["autoOwners"]
    print(json.dumps(report, ensure_ascii=True, sort_keys=True))


if __name__ == "__main__":
    main()
