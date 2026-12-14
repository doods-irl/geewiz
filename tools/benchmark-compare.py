#!/usr/bin/env python3
"""Compares two benchmark runs: tools/benchmark-compare.py benchmarks/<before> benchmarks/<after>

For each scene in both: GPU and frame medians and their change, then the passes that changed most. Changes under 3% are within the noise of a run."""
import json, pathlib, sys

def load(folder):
    return {r["scene"]: r for r in (json.load(open(f)) for f in pathlib.Path(folder).glob("*.json"))}

def change(a, b):
    if a <= 0: return "  n/a"
    pct = (b - a) / a * 100
    return f"{pct:+5.1f}%" + ("" if abs(pct) >= 3 else " ~")

before, after = load(sys.argv[1]), load(sys.argv[2])
print(f"{'Scene':<22} {'GPU before':>10} {'after':>8} {'change':>9}   {'frame before':>12} {'after':>8} {'change':>9}")
for scene in sorted(before.keys() & after.keys()):
    a, b = before[scene], after[scene]
    print(f"{scene:<22} {a['gpu']['median']:>10.2f} {b['gpu']['median']:>8.2f} {change(a['gpu']['median'], b['gpu']['median']):>9}   "
          f"{a['frame']['median']:>12.2f} {b['frame']['median']:>8.2f} {change(a['frame']['median'], b['frame']['median']):>9}")
    moved = []
    for name in a["passes"].keys() & b["passes"].keys():
        x, y = a["passes"][name]["median"], b["passes"][name]["median"]
        if max(x, y) >= 0.1: moved.append((abs(y - x), name, x, y))
    for _, name, x, y in sorted(moved, reverse=True)[:5]:
        print(f"    {name:<26} {x:6.2f} -> {y:6.2f} ms  {change(x, y)}")
    for run, r in (("before", a), ("after", b)):
        if r["otherEnginesAtStart"] or r["otherEnginesMost"]: print(f"    ({run} was NOT CLEAN: another engine was running)")
missing = before.keys() ^ after.keys()
if missing: print("Only in one run:", ", ".join(sorted(missing)))
