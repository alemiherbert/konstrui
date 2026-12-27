"""Print results.json as plain tables (relative errors in %)."""
import json, sys
d = json.load(open(sys.argv[1] if len(sys.argv) > 1 else "results.json"))
def pct(x):
    if x is None: return "-"
    if abs(x) < 1e-9: return "0"
    return f"{100*x:+.3g}%"
grp = None
for r in d:
    if r["group"] != grp:
        grp = r["group"]; print(f"\n## {grp}")
    if "exact" in r:
        cells = []
        for en, v in r["engines"].items():
            if v.get("error"): cells.append(f"{en}: n/a ({v['error'][:60]})")
            else: cells.append(f"{en}: {pct(v['rel'])}")
        ex = r["exact"]
        print(f"- {r['case']} | {r['check']} (exact {ex:.6g}) | " + " | ".join(cells) if isinstance(ex,(int,float)) and ex==ex else f"- {r['case']} | {r['check']} | " + " | ".join(cells))
    elif "engine" in r:
        print(f"  - field error {r['engine']}: disp {r['disp']}, reac {r['reac']}")
    else:
        print(f"- {r['case']}" + (f" ({r.get('nodes')} nodes, {r.get('members')} members)" if 'nodes' in r else ""))
        for en, v in r["engines"].items():
            print(f"    {en}: {v}")
