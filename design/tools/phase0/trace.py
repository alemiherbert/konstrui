"""Builds Konstrui design traces (format konstrui.trace, version 1).

Phase 0 tooling only. Every calculation is evaluated here, with units, so the
sample traces carry real arithmetic. The C# design library will write the same
JSON; this file is the reference it is checked against.
"""
from __future__ import annotations

import math

import calcpad as cp

FORMAT = "konstrui.trace"
VERSION = 1

STOP = "stop"
"""Put in place of a branch's sets to make the branch end the check: the check's result is
then `stopped`, nothing after it is worked out, and the member can't pass."""


def _finite(value, what):
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
        raise ValueError(f"{what} is {value!r}: every value in a trace must be a finite number")
    return value


class Member:
    def __init__(self, run: "Trace", id: str, **info):
        self.run = run
        self.data = {"id": id, **info, "inputs": [], "checks": []}
        self.env: dict = {}      # symbol -> pint quantity
        self.unit: dict = {}     # symbol -> Calcpad unit string
        self.origin: dict = {}   # symbol -> "input" or "<check id>/<step n>"

    def _define(self, symbol, value, unit, origin):
        _finite(value, symbol)
        if symbol in self.env:
            raise ValueError(f"{symbol} is defined twice")
        self.env[symbol] = cp.quantity(value, unit)
        self.unit[symbol] = unit
        self.origin[symbol] = origin

    def input(self, symbol, label, value, unit, source, group):
        self._define(symbol, value, unit, "input")
        self.data["inputs"].append({"symbol": symbol, "label": label, "value": value,
                                    "unit": unit, "group": group, "source": source})
        return self

    def value(self, symbol) -> float:
        return cp.to_unit(self.env[symbol], self.unit[symbol])

    def check(self, id, title, clause, combination=None, location=None) -> "Check":
        c = Check(self, id, title, clause, combination, location)
        self.data["checks"].append(c.data)
        return c

    def finish(self):
        checks = self.data["checks"]
        for c in checks:
            if not c["result"]:
                raise ValueError(f"{self.data['id']}/{c['id']}: the check has no result; "
                                 "end it with a verdict, an outcome or a stop")
        summary(self.data)
        return self.data


def summary(member: dict) -> dict:
    """The member's summary from its checks' results. A member passes only if every rated check
    passes and no check stopped; a known failure is reported ahead of a stop."""
    checks = member["checks"]
    rated = [c for c in checks if c["result"].get("verdict") in ("pass", "fail")]
    worst = max(rated, key=lambda c: c["result"]["utilisation"]["value"]) if rated else None
    if any(c["result"]["verdict"] == "fail" for c in checks):
        verdict = "fail"
    elif any(c["result"]["verdict"] == "stopped" for c in checks) or not rated:
        verdict = "stopped"
    else:
        verdict = "pass"
    member["summary"] = {"governing": worst["id"] if worst else None,
                         "utilisation": worst["result"]["utilisation"]["value"] if worst else None,
                         "verdict": verdict}
    return member["summary"]


class Check:
    def __init__(self, member, id, title, clause, combination, location):
        self.m = member
        self.data = {"id": id, "title": title, "clause": clause}
        if combination:
            self.data["combination"] = combination
        if location:
            self.data["location"] = location
        self.data["steps"] = []
        self.data["result"] = {}

    @property
    def stopped(self) -> bool:
        return self.data["result"].get("verdict") == "stopped"

    def _n(self):
        if self.data["result"]:
            raise ValueError(f"{self.data['id']}: the check has already ended "
                             f"({self.data['result']['verdict']}); nothing can follow")
        return len(self.data["steps"]) + 1

    def _uses(self, node):
        out = []
        for name in cp.names(node):
            if name not in self.m.env:
                raise NameError(f"{self.data['id']}: {name} is not defined yet")
            out.append({"symbol": name, "value": self.m.value(name), "unit": self.m.unit[name],
                        "from": self.m.origin[name]})
        return out

    def calc(self, symbol, label, formula, unit="", clause=None):
        node = cp.parse(formula)
        uses = self._uses(node)
        result = cp.to_unit(cp.evaluate(node, self.m.env), unit)
        n = self._n()
        step = {"n": n, "kind": "calc", "label": label, "symbol": symbol, "formula": formula,
                "unit": unit, "uses": uses, "result": result}
        if clause:
            step["clause"] = clause
        self.data["steps"].append(step)
        self.m._define(symbol, result, unit, f"{self.data['id']}/{n}")
        return result

    def lookup(self, symbol, label, value, unit, table, key, clause=None):
        n = self._n()
        step = {"n": n, "kind": "lookup", "label": label, "symbol": symbol, "table": table,
                "key": key, "unit": unit, "result": value}
        if clause:
            step["clause"] = clause
        self.data["steps"].append(step)
        self.m._define(symbol, value, unit, f"{self.data['id']}/{n}")

    def decide(self, label, branches, clause=None):
        """branches: list of (test or None for otherwise, text, {symbol: (value, unit, label)} or STOP).
        A STOP branch ends the check when taken; check `stopped` afterwards."""
        n = self._n()
        out, uses, chosen = [], [], None
        seen = set()
        for i, (test, text, sets) in enumerate(branches):
            b = {"text": text}
            if test is not None:
                node = cp.parse(test)
                for u in self._uses(node):
                    if u["symbol"] not in seen:
                        uses.append(u)
                        seen.add(u["symbol"])
                b["test"] = test
                holds = bool(cp.evaluate(node, self.m.env))
            else:
                holds = True
            take = chosen is None and holds
            if sets == STOP:
                b["stop"] = True
                sets = None
            if sets:
                b["sets"] = []
                for s, (v, u, lab) in sets.items():
                    item = {"symbol": s, "label": lab, "unit": u}
                    if isinstance(v, str):
                        node = cp.parse(v)
                        item["formula"] = v
                        if take:
                            for us in self._uses(node):
                                if us["symbol"] not in seen:
                                    uses.append(us)
                                    seen.add(us["symbol"])
                            item["value"] = cp.to_unit(cp.evaluate(node, self.m.env), u)
                    else:
                        item["value"] = v
                    b["sets"].append(item)
            out.append(b)
            if take:
                chosen = i
        if chosen is None:
            raise ValueError(f"{label}: no branch holds and there is no otherwise")
        step = {"n": n, "kind": "decision", "label": label, "uses": uses, "branches": out,
                "chosen": chosen}
        if clause:
            step["clause"] = clause
        self.data["steps"].append(step)
        for s in out[chosen].get("sets", []):
            self.m._define(s["symbol"], s["value"], s["unit"], f"{self.data['id']}/{n}")
        if out[chosen].get("stop"):
            self.data["result"] = {"verdict": "stopped", "text": f"STOPPED - {out[chosen]['text']}"}
        return chosen

    def note(self, text, clause=None):
        step = {"n": self._n(), "kind": "note", "text": text}
        if clause:
            step["clause"] = clause
        self.data["steps"].append(step)

    def verdict(self, symbol, passed, failed, clause=None):
        value = _finite(self.m.value(symbol), symbol)
        ok = value <= 1
        step = {"n": self._n(), "kind": "verdict", "test": f"{symbol} ≤ 1",
                "uses": [{"symbol": symbol, "value": value, "unit": "", "from": self.m.origin[symbol]}],
                "outcome": ok, "pass": f"PASS - {passed}", "fail": f"FAIL - {failed}"}
        if clause:
            step["clause"] = clause
        self.data["steps"].append(step)
        self.data["result"] = {"utilisation": {"symbol": symbol, "value": value},
                               "verdict": "pass" if ok else "fail",
                               "text": step["pass"] if ok else step["fail"]}

    def stop(self, text):
        """Ends the check without a verdict: something it needs is outside what it covers."""
        self._n()
        self.data["result"] = {"verdict": "stopped", "text": f"STOPPED - {text}"}

    def outcome(self, text):
        """A check with no utilisation, such as classification."""
        self._n()
        self.data["result"] = {"verdict": "info", "text": text}


class Trace:
    def __init__(self, run: dict):
        self.run = run
        self.members: list[Member] = []

    def member(self, id, **info) -> Member:
        m = Member(self, id, **info)
        self.members.append(m)
        return m

    def finish(self) -> dict:
        return {"format": FORMAT, "version": VERSION, "run": self.run,
                "members": [m.finish() for m in self.members]}
