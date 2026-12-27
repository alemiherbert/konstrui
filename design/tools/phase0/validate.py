"""Checks a trace two ways: against trace.schema.json, and by redoing its arithmetic.

    python3 design/tools/phase0/validate.py design/samples/*.trace.json

For every calc step the formula is evaluated again from the values listed in `uses`
and compared with the stored result. Every name in a formula must be in `uses`, and
every use must match the input or earlier step it says it came from. For every
decision the branch tests are evaluated in order and the first true one must be the
branch recorded as chosen, and a branch that stops must be the check's last step. Verdicts are
evaluated the same way, and must test the check's own utilisation against 1.

Beyond the arithmetic it checks what a reader relies on: no value is NaN or infinite (they are
refused when the file is read), no symbol is defined twice, step numbers run 1, 2, 3, the units a
step lists for a value are the units it was defined in, every check's result agrees with its last
step, combinations named by a check or an analysis input exist, and the member's summary names
the worst check and can only say pass when every rated check passes and none stopped.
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


def _no_constants(name):
    raise ValueError(f"{name} is not a number a trace may hold")


def load(path):
    """Reads a trace, refusing NaN and Infinity, which Python's json module accepts by default."""
    with open(path, encoding="utf8") as f:
        return load_text(f.read())


def load_text(text):
    return json.loads(text, parse_constant=_no_constants)


def _numbers(x, where="", out=None):
    out = [] if out is None else out
    if isinstance(x, float) and not math.isfinite(x):
        out.append(where)
    elif isinstance(x, dict):
        for k, v in x.items():
            _numbers(v, f"{where}/{k}", out)
    elif isinstance(x, list):
        for i, v in enumerate(x):
            _numbers(v, f"{where}/{i}", out)
    return out


def env_of(uses):
    return {u["symbol"]: cp.quantity(u["value"], u["unit"]) for u in uses}


def check_trace(trace) -> list[str]:
    problems = [f"{w or '/'}: not a finite number" for w in _numbers(trace)]
    if problems:
        return problems
    schema = json.load(open(SCHEMA, encoding="utf8"))
    for e in jsonschema.Draft202012Validator(schema).iter_errors(trace):
        problems.append(f"schema at {'/'.join(map(str, e.absolute_path))}: {e.message[:160]}")
    if problems:
        return problems
    combos = {c["id"] for c in trace["run"]["combinations"]}
    if len(combos) != len(trace["run"]["combinations"]):
        problems.append("run: a combination id is used twice")
    ids = [m["id"] for m in trace["members"]]
    if len(set(ids)) != len(ids):
        problems.append("members: a member id is used twice")
    for m in trace["members"]:
        try:
            problems += _check_member(m, combos)
        except Exception as e:  # a formula that can't be read or evaluated is a problem, not a crash
            problems.append(f"{m['id']}: could not be checked: {type(e).__name__}: {e}")
    return problems


def _define(known, symbol, origin, value, unit, where, problems):
    if symbol in known:
        problems.append(f"{where}: {symbol} is defined again (first by {known[symbol][0]})")
    known[symbol] = (origin, value, unit)


def _check_member(m, combos) -> list[str]:
    problems = []
    known = {}
    for i in m["inputs"]:
        _define(known, i["symbol"], "input", i["value"], i["unit"], f"{m['id']}/inputs", problems)
        src = i["source"]
        if src["kind"] == "analysis" and src["combination"] not in combos:
            problems.append(f"{m['id']}/inputs/{i['symbol']}: combination {src['combination']} is not in the run")
    check_ids = [c["id"] for c in m["checks"]]
    if len(set(check_ids)) != len(check_ids):
        problems.append(f"{m['id']}: a check id is used twice")
    for c in m["checks"]:
        cw = f"{m['id']}/{c['id']}"
        if c.get("combination") and c["combination"] not in combos:
            problems.append(f"{cw}: combination {c['combination']} is not in the run")
        steps = c["steps"]
        if [s["n"] for s in steps] != list(range(1, len(steps) + 1)):
            problems.append(f"{cw}: steps are not numbered 1, 2, 3, ...")
        ended = None
        for s in steps:
            where = f"{cw}/{s['n']}"
            if ended:
                problems.append(f"{where}: comes after the check ended at step {ended}")
            for u in s.get("uses", []):
                origin = known.get(u["symbol"])
                if origin is None:
                    problems.append(f"{where}: uses {u['symbol']}, which nothing before it defines")
                elif origin[0] != u["from"] or not close(origin[1], u["value"]):
                    problems.append(f"{where}: {u['symbol']} says it came from {u['from']} = {u['value']}, "
                                    f"but that is {origin[0]} = {origin[1]}")
                elif origin[2] != u["unit"]:
                    problems.append(f"{where}: {u['symbol']} is listed in {u['unit'] or 'no unit'}, "
                                    f"but was defined in {origin[2] or 'no unit'}")
            env = env_of(s.get("uses", []))
            k = s["kind"]
            if k == "calc":
                node = cp.parse(s["formula"])
                missing = [n for n in cp.names(node) if n not in env]
                if missing:
                    problems.append(f"{where}: {s['symbol']} uses {missing} without listing them")
                    continue
                got = cp.to_unit(cp.evaluate(node, env), s["unit"])
                if not math.isfinite(got):
                    problems.append(f"{where}: {s['symbol']} = {s['formula']} is not a finite number")
                elif not close(got, s["result"]):
                    problems.append(f"{where}: {s['symbol']} = {s['formula']} gives {got}, trace says {s['result']}")
                _define(known, s["symbol"], f"{c['id']}/{s['n']}", s["result"], s["unit"], where, problems)
            elif k == "lookup":
                _define(known, s["symbol"], f"{c['id']}/{s['n']}", s["result"], s["unit"], where, problems)
            elif k == "decision":
                if s["chosen"] >= len(s["branches"]):
                    problems.append(f"{where}: chosen branch {s['chosen']} does not exist")
                    continue
                if any("test" not in b for b in s["branches"][:-1]):
                    problems.append(f"{where}: only the last branch may leave out its test")
                first = None
                for i, b in enumerate(s["branches"]):
                    if "test" in b:
                        node = cp.parse(b["test"])
                        missing = [n for n in cp.names(node) if n not in env]
                        if missing:
                            problems.append(f"{where}: branch {i} tests {missing} without listing them")
                            break
                        if not cp.evaluate(node, env):
                            continue
                    first = i
                    break
                if first != s["chosen"]:
                    problems.append(f"{where}: '{s['label']}' recorded branch {s['chosen']}, the tests pick {first}")
                    continue
                taken = s["branches"][first]
                for item in taken.get("sets", []):
                    if "value" not in item:
                        problems.append(f"{where}: {item['symbol']} is set by the branch taken but has no value")
                        continue
                    if "formula" in item:
                        got = cp.to_unit(cp.evaluate(cp.parse(item["formula"]), env), item["unit"])
                        if not close(got, item["value"]):
                            problems.append(f"{where}: {item['symbol']} = {item['formula']} gives {got}, "
                                            f"trace says {item['value']}")
                    _define(known, item["symbol"], f"{c['id']}/{s['n']}", item["value"], item["unit"], where, problems)
                if taken.get("stop"):
                    ended = s["n"]
                    if c["result"]["verdict"] != "stopped":
                        problems.append(f"{where}: the branch taken stops the check, but its result is "
                                        f"{c['result']['verdict']}")
            elif k == "verdict":
                ended = s["n"]
                util = c["result"].get("utilisation")
                if util is None or s["test"] != f"{util['symbol']} ≤ 1":
                    problems.append(f"{where}: the verdict must test the check's utilisation against 1, "
                                    f"it tests {s['test']!r}")
                elif not close(env.get(util["symbol"], math.nan).magnitude
                               if hasattr(env.get(util["symbol"]), "magnitude") else math.nan, util["value"]):
                    problems.append(f"{where}: the verdict tests {util['symbol']} with a value other than the result's")
                got = bool(cp.evaluate(cp.parse(s["test"]), env))
                if got != s["outcome"]:
                    problems.append(f"{where}: verdict {s['test']} is {got}, trace says {s['outcome']}")
                want = "pass" if s["outcome"] else "fail"
                text = s["pass"] if s["outcome"] else s["fail"]
                if c["result"]["verdict"] != want or c["result"]["text"] != text:
                    problems.append(f"{where}: the verdict says {want}, the check's result says "
                                    f"{c['result']['verdict']} ({c['result']['text']!r})")
        r = c["result"]
        if r["verdict"] in ("pass", "fail") and not (steps and steps[-1]["kind"] == "verdict"):
            problems.append(f"{cw}: result is {r['verdict']} but the check does not end in a verdict")
        if r["verdict"] == "stopped" and not ended:
            # a check may also stop on its own (no branch), but then its last step is a note saying why
            if steps[-1]["kind"] != "note":
                problems.append(f"{cw}: result is stopped but no branch stopped it and no note says why")
        if r["verdict"] == "info" and any(s["kind"] == "verdict" for s in steps):
            problems.append(f"{cw}: result is info but the check has a verdict")
        if r.get("utilisation") and r["utilisation"]["symbol"] not in known:
            problems.append(f"{cw}: utilisation {r['utilisation']['symbol']} is never worked out")
    problems += _check_summary(m)
    return problems


def _check_summary(m) -> list[str]:
    from trace import summary
    want = summary({"checks": m["checks"]})
    got = m["summary"]
    out = []
    if got["verdict"] != want["verdict"]:
        out.append(f"{m['id']}: summary says {got['verdict']}, the checks give {want['verdict']}")
    if got["governing"] != want["governing"]:
        out.append(f"{m['id']}: summary says {got['governing']} governs, it is {want['governing']}")
    if (got["utilisation"] is None) != (want["utilisation"] is None) or (
            want["utilisation"] is not None and not close(got["utilisation"], want["utilisation"])):
        out.append(f"{m['id']}: summary utilisation is {got['utilisation']}, the governing check has {want['utilisation']}")
    return out


def main(paths):
    if not paths:
        import glob
        here = os.path.dirname(os.path.abspath(__file__))
        paths = sorted(glob.glob(os.path.join(here, "..", "..", "samples", "*.trace.json")))
    bad = 0
    for p in paths:
        try:
            trace = load(p)
        except ValueError as e:
            print(f"{os.path.basename(p)}: cannot be read: {e}")
            bad += 1
            continue
        problems = check_trace(trace)
        steps = sum(len(c["steps"]) for m in trace["members"] for c in m["checks"])
        print(f"{os.path.basename(p)}: {steps} steps, " + ("all correct" if not problems else f"{len(problems)} problems"))
        for x in problems:
            print("  " + x)
        bad += bool(problems)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
