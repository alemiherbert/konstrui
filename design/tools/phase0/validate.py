"""Checks a trace two ways: against trace.schema.json, and by redoing its arithmetic.

    python3 design/tools/phase0/validate.py design/samples/*.trace.json

For every calc step the formula is evaluated again from the values listed in `uses`
and compared with the stored result. Every name in a formula must be in `uses`, and
every use must match the input or earlier step it says it came from. For every
decision the branch tests are evaluated in order and the first true one must be the
branch recorded as chosen. Verdicts are evaluated the same way.
"""
from __future__ import annotations

import json
import math
import os
import sys

import jsonschema

import calcpad as cp

HERE = os.path.dirname(os.path.abspath(__file__))
SCHEMA = os.path.join(HERE, "..", "..", "schema", "trace.schema.json")


def close(a, b):
    return math.isclose(a, b, rel_tol=1e-9, abs_tol=1e-12)


def env_of(uses):
    return {u["symbol"]: cp.quantity(u["value"], u["unit"]) for u in uses}


def check_trace(trace) -> list[str]:
    problems = []
    schema = json.load(open(SCHEMA, encoding="utf8"))
    for e in jsonschema.Draft202012Validator(schema).iter_errors(trace):
        problems.append(f"schema at {'/'.join(map(str, e.absolute_path))}: {e.message[:160]}")
    if problems:
        return problems
    for m in trace["members"]:
        known = {i["symbol"]: ("input", i["value"]) for i in m["inputs"]}
        for c in m["checks"]:
            for s in c["steps"]:
                where = f"{m['id']}/{c['id']}/{s['n']}"
                for u in s.get("uses", []):
                    origin = known.get(u["symbol"])
                    if origin is None:
                        problems.append(f"{where}: uses {u['symbol']}, which nothing before it defines")
                    elif origin[0] != u["from"] or not close(origin[1], u["value"]):
                        problems.append(f"{where}: {u['symbol']} says it came from {u['from']} = {u['value']}, "
                                        f"but that is {origin[0]} = {origin[1]}")
                env = env_of(s.get("uses", []))
                k = s["kind"]
                if k == "calc":
                    node = cp.parse(s["formula"])
                    missing = [n for n in cp.names(node) if n not in env]
                    if missing:
                        problems.append(f"{where}: {s['symbol']} uses {missing} without listing them")
                        continue
                    got = cp.to_unit(cp.evaluate(node, env), s["unit"])
                    if not close(got, s["result"]):
                        problems.append(f"{where}: {s['symbol']} = {s['formula']} gives {got}, trace says {s['result']}")
                    known[s["symbol"]] = (f"{c['id']}/{s['n']}", s["result"])
                elif k == "lookup":
                    known[s["symbol"]] = (f"{c['id']}/{s['n']}", s["result"])
                elif k == "decision":
                    first = None
                    for i, b in enumerate(s["branches"]):
                        if "test" not in b or cp.evaluate(cp.parse(b["test"]), env):
                            first = i
                            break
                    if first != s["chosen"]:
                        problems.append(f"{where}: '{s['label']}' recorded branch {s['chosen']}, the tests pick {first}")
                        continue
                    for item in s["branches"][first].get("sets", []):
                        if "formula" in item:
                            got = cp.to_unit(cp.evaluate(cp.parse(item["formula"]), env), item["unit"])
                            if not close(got, item["value"]):
                                problems.append(f"{where}: {item['symbol']} = {item['formula']} gives {got}, "
                                                f"trace says {item['value']}")
                        known[item["symbol"]] = (f"{c['id']}/{s['n']}", item["value"])
                elif k == "verdict":
                    got = bool(cp.evaluate(cp.parse(s["test"]), env))
                    if got != s["outcome"]:
                        problems.append(f"{where}: verdict {s['test']} is {got}, trace says {s['outcome']}")
        rated = [c for c in m["checks"] if c["result"].get("utilisation")]
        if rated:
            worst = max(rated, key=lambda c: c["result"]["utilisation"]["value"])
            if m["summary"]["governing"] != worst["id"]:
                problems.append(f"{m['id']}: summary says {m['summary']['governing']} governs, it is {worst['id']}")
    return problems


def main(paths):
    if not paths:
        import glob
        here = os.path.dirname(os.path.abspath(__file__))
        paths = sorted(glob.glob(os.path.join(here, "..", "..", "samples", "*.trace.json")))
    bad = 0
    for p in paths:
        trace = json.load(open(p, encoding="utf8"))
        problems = check_trace(trace)
        steps = sum(len(c["steps"]) for m in trace["members"] for c in m["checks"])
        print(f"{os.path.basename(p)}: {steps} steps, " + ("all correct" if not problems else f"{len(problems)} problems"))
        for x in problems:
            print("  " + x)
        bad += bool(problems)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
