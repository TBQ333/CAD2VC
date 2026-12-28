"""Paired local review evaluation. Keep all inputs and exports in ignored storage."""
import csv
import json
import math
from pathlib import Path


def classify(row, raw=False):
    role = "" if raw else row.get("role", "")
    if role == "hold":
        return ""
    if role in {"symbol", "component", "carrier", "non_target"}:
        return "干扰或非目标"
    if role == "fence":
        return "围栏"
    if role:
        if role not in {"cabinet", "pivot", "inspection", "scanner", "agv", "track", "turntable",
                        "accessory", "cart", "conveyor", "rack", "workstation", "positioner", "robot", "machine"}:
            raise ValueError("unknown role")
        return "设备"
    if row["score"] < .75:
        return ""
    return ("墙体", "围栏", "干扰或非目标", "设备", "设备", "设备", "设备", "设备")[row["label"]]


def summarize(rows, field):
    known = [r for r in rows if r["图证初标"] != "待定" and r["抽样层"] != "另取对照"]
    answered = [r for r in known if r[field]]
    return len(known), len(answered), sum(r[field] == r["图证初标"] for r in answered)


def evaluate(labels, previous, current):
    def read(path):
        body = json.loads(Path(path).read_bytes())
        audit = json.loads(Path(path).with_suffix(".audit.json").read_bytes())
        if audit["sha"] != body["source"]["sha256"]:
            raise ValueError("audit belongs to another drawing")
        by_id = {r["group"]: r for r in audit["reviews"]}
        evidence = {r["groupId"]: r for r in body["candidateReview"]}
        if len(by_id) != len(audit["reviews"]) or set(by_id) != set(evidence):
            raise ValueError("unpaired candidates")
        return body["source"]["sha256"], by_id, evidence

    a, old, refs = read(previous)
    b, new, check = read(current)
    if a != b or refs != check:
        raise ValueError("drawing or candidate identities changed; realign before scoring")
    with Path(labels).open(encoding="utf-8-sig", newline="") as f:
        rows = list(csv.DictReader(f))
    if not rows or len({r["组号"] for r in rows}) != len(rows):
        raise ValueError("empty or duplicate labels")
    for r in rows:
        key = r["组号"]
        if r["抽样层"] == "另取对照":
            continue
        if math.dist(refs[key]["positionMm"], [float(r[k]) for k in ("X毫米","Y毫米")]) > .1:
            raise ValueError("position mismatch")
        r["before"] = classify(old[key])
        r["after"] = classify(new[key])
        r["network"] = classify(new[key], raw=True)
        r["evidence"] = new[key].get("why", "")
        r["role"] = new[key].get("role", "")
    return rows


if __name__ == "__main__":
    import sys
    sample = evaluate(*sys.argv[1:])
    for field in ("before", "network", "after"):
        print(field, summarize(sample, field))
        for kind in ("设备候选","围栏候选","墙体候选"):
            print(kind, summarize([r for r in sample if r["抽样层"] == kind], field))
        print("strong", summarize([r for r in sample if r["证据级"] == "1"], field))
