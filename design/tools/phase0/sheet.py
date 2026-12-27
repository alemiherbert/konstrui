"""Writes a trace as a Calcpad worksheet (.cpd), the same lines the Word report carries.

Phase 0 tooling only. Inputs become Calcpad input fields (name = ? {value}unit), so a
checker can change any of them and recalculate; every calculation is one line; each
decision is an #if block; each check ends in one PASS or FAIL line.
"""
from __future__ import annotations

PASS = "'<p class=\"ok\">{}</p>"
FAIL = "'<p style=\"color:#C00000;background-color:#FFEEEE\">{}</p>"
STOPPED = "'<p style=\"color:#C00000;background-color:#FFEEEE\">STOPPED - {}</p>"
GROUPS = [("materials", "Materials"), ("geometry", "Geometry"), ("loads", "Loads")]


def html(text: str) -> str:
    """Text for a Calcpad comment: no apostrophes, and > written as an entity."""
    return text.replace("'", "’").replace(">", "&gt;")


def source(src: dict) -> str:
    """A short note of where an input came from."""
    k = src["kind"]
    if k == "section":
        return f"{src['designation']}, section table"
    if k == "annex":
        return f"UK NA, {src['clause']}" + (f", {src['select']}" if src.get("select") else "")
    if k == "code":
        return f"EN 1993-1-1 {src['clause']}"
    if k == "analysis":
        return f"analysis, {src['combination']}, x = {src['station']['x']:g} m"
    if k == "model":
        return "Revit model"
    if k == "setting":
        return src["note"]
    if k == "reference":
        return f"{src['document']}, {src['item']}"
    if k == "user":
        return f"set by {src.get('by', 'user')}: {src.get('reason', '')}"
    return k


def number(v) -> str:
    s = f"{v:.6g}"
    return s


def unit_suffix(u: str) -> str:
    return u if u else ""


def calc_line(step) -> str:
    target = f"|{step['unit']}" if step["unit"] else ""
    clause = f" ({step['clause']})" if step.get("clause") else ""
    return f"'{html(step['label'])}{html(clause)}: '{step['symbol']} = {step['formula']}{target}"


def set_line(item) -> str:
    if "formula" in item:
        target = f"|{item['unit']}" if item["unit"] else ""
        return f"'{html(item['label'])}: '{item['symbol']} = {item['formula']}{target}"
    return f"'{html(item['label'])}: '{item['symbol']} = {number(item['value'])}{item['unit']}"


def stop_flag(check, number) -> str | None:
    """The worksheet variable that records a stop in this check, if any branch of it can stop.
    The trace knows which branch was taken; a worksheet rerun with other inputs must find out
    itself, so a stop branch sets the flag and the check's verdict and the summary read it."""
    for s in check["steps"]:
        if s["kind"] == "decision" and any(b.get("stop") for b in s["branches"]):
            return f"Stop_{number}"
    return None


def check_flags(member, number) -> list[str]:
    """Every stop flag that a check's verdict must read: its own, and those of the earlier checks
    whose values it uses, directly or through other checks. A rerun that stops the bending check
    (Class 4, no W_y) then also prints STOPPED for lateral-torsional buckling and the interaction
    check that build on it, rather than PASS."""
    checks = member["checks"]
    index = {c["id"]: n for n, c in enumerate(checks, 1)}

    def needs(n, seen):
        for step in checks[n - 1]["steps"]:
            for u in step.get("uses", []):
                src = u.get("from", "input").split("/")[0]
                k = index.get(src)
                if k and k != n and k not in seen:
                    seen.add(k)
                    needs(k, seen)
        return seen

    out = []
    for k in sorted(needs(number, set()) | {number}):
        f = stop_flag(checks[k - 1], k)
        if f:
            out.append(f)
    return out


def flags_test(flags) -> str:
    tests = [f"{f} ≡ 1" for f in flags]
    return tests[0] if len(tests) == 1 else "or(" + "; ".join(tests) + ")"


def flag_lines(flag) -> list[str]:
    """Sets a check's stop flag to 0 before its first step, hidden."""
    return ["#hide", f"{flag} = 0", "#show"]


def decision_lines(step, indent="\t", flag=None) -> list[str]:
    clause = f" ({step['clause']})" if step.get("clause") else ""
    out = [f"'<i>{html(step['label'])}{html(clause)}</i>"]
    for i, b in enumerate(step["branches"]):
        if "test" in b:
            out.append(("#if " if i == 0 else "#else if ") + b["test"])
        else:
            out.append("#else")
        if b.get("stop"):
            out.append(indent + STOPPED.format(html(b["text"])))
            if flag:
                # The flag, and stand-ins for what the other branches set, so that the lines after
                # it still run in a rerun (an undefined W_y or α would be an error). The verdict and
                # the summary read the flag, so nothing worked out from a stand-in can show as a pass.
                stand_in = next((x["sets"] for x in step["branches"] if x.get("sets")), [])
                out += ["#hide", f"{flag} = 1"] + [set_line(x).split("'")[-1] for x in stand_in] + ["#show"]
        else:
            out.append(f"{indent}'{html(b['text'])}")
        for item in b.get("sets", []):
            out.append(indent + set_line(item))
    out.append("#end if")
    return out


def verdict_lines(step, indent="\t", flags=()) -> list[str]:
    head = [f"#if {flags_test(flags)}", indent + STOPPED.format("This check, or one it builds on, stopped, so it does not pass"),
            f"#else if {step['test']}"] if flags else [f"#if {step['test']}"]
    return head + [indent + PASS.format(html(step["pass"])), "#else",
                   indent + FAIL.format(html(step["fail"])), "#end if"]


def step_lines(step, flag=None, flags=()) -> list[str]:
    k = step["kind"]
    if k == "calc":
        return [calc_line(step)]
    if k == "lookup":
        clause = f" ({step['clause']})" if step.get("clause") else ""
        return [f"'{html(step['label'])}, {html(step['table'])}, {html(step['key'])}{html(clause)}: "
                f"'{step['symbol']} = {number(step['result'])}{step['unit']}"]
    if k == "note":
        clause = f" ({step['clause']})" if step.get("clause") else ""
        return [f"'{html(step['text'])}{html(clause)}"]
    if k == "decision":
        return decision_lines(step, flag=flag)
    if k == "verdict":
        return verdict_lines(step, flags=flags)
    raise ValueError(k)


def input_line(inp) -> str:
    return (f"'{html(inp['label'])} ({html(source(inp['source']))}): "
            f"'{inp['symbol']} = ? {{{number(inp['value'])}}}{inp['unit']}")


def combination_note(trace, check) -> str:
    parts = []
    if check.get("combination"):
        c = next(c for c in trace["run"]["combinations"] if c["id"] == check["combination"])
        f = " + ".join(f"{v:g}{k}" for k, v in c["factors"].items())
        parts.append(f"Combination {c['id']}: {f} ({c['name']})")
    if check.get("location"):
        loc = check["location"]
        parts.append(f"at x = {loc['x']:g} {loc['unit']}" + (f" ({loc['note']})" if loc.get("note") else ""))
    return ", ".join(parts)


def worksheet(trace: dict, member: dict) -> str:
    sec = member["section"]
    lines = [
        f"\"{html(member['name'])}<hr/><small>{html(member['description'])}. {sec['designation']}, "
        f"grade {sec['grade']}. EN 1993-1-1 with the UK National Annex. Konstrui run {trace['run']['id']}.</small>",
        "'<h4>Inputs</h4>",
    ]
    for key, title in GROUPS:
        items = [i for i in member["inputs"] if i["group"] == key]
        if items:
            lines.append(f"'<b>{title}</b>")
            lines += [input_line(i) for i in items]
    for n, check in enumerate(member["checks"], 1):
        lines.append(f"'<h4>{n}. {html(check['title'])} ({html(check['clause'])})</h4>")
        note = combination_note(trace, check)
        if note:
            lines.append(f"'<small>{html(note)}</small>")
        flag = stop_flag(check, n)
        flags = check_flags(member, n)
        if flag:
            lines += flag_lines(flag)
        for step in check["steps"]:
            lines += step_lines(step, flag, flags)
        if check["result"]["verdict"] == "stopped" and not flag:
            lines.append(STOPPED.format(html(check["result"]["text"][len("STOPPED - "):])))
    lines += summary_lines(member)
    return "\n".join(lines) + "\n"


def summary_lines(member, block=False) -> list[str]:
    """The results table. As a Word block it follows the calcpadword templates: the table and the
    governing line in #val mode, then #equ before the verdict."""
    rated = [c for c in member["checks"] if c["result"].get("utilisation")]
    flags = [f for f in (stop_flag(c, n) for n, c in enumerate(member["checks"], 1)) if f]
    stopped = [c for c in member["checks"] if c["result"]["verdict"] == "stopped"]
    table = ["'<table class=\"bordered\">",
             "'<tr><th>Check</th><th>Clause</th><th>Utilisation</th><th>Result</th></tr>"]
    for c in rated:
        sym = c["result"]["utilisation"]["symbol"]
        row_flags = check_flags(member, member["checks"].index(c) + 1)
        head = ([f"#if {flags_test(row_flags)}", " '<b style=\"color:#C00000\">STOPPED</b>", f"#else if {sym} ≤ 1"]
                if row_flags else [f"#if {sym} ≤ 1"])
        table += [f"'<tr><td>{html(c['title'])}</td><td>{html(c['clause'])}</td><td>'{sym}'</td><td>"] + head + [
                  " '<b class=\"ok\">PASS</b>", "#else", " '<b style=\"color:#C00000\">FAIL</b>",
                  "#end if", "'</td></tr>"]
    for c in stopped:
        table += [f"'<tr><td>{html(c['title'])}</td><td>{html(c['clause'])}</td><td>-</td><td>",
                  " '<b style=\"color:#C00000\">STOPPED</b>", "'</td></tr>"]
    syms = "; ".join(c["result"]["utilisation"]["symbol"] for c in rated) or "0"
    table += ["'</table>", f"'<p>Governing utilisation: 'η_max = max({syms})'</p>"]
    # A check that stopped has no utilisation, so η_max alone would pass the member. As in the
    # trace's summary, a failure is reported first, then any stop, and only then a pass.
    tests = [f"{f} ≡ 1" for f in flags] + (["1 ≡ 1"] if any(
        not stop_flag(c, n) and c["result"]["verdict"] == "stopped" for n, c in enumerate(member["checks"], 1)) else [])
    fail = " '<p style=\"color:#C00000;background-color:#FFEEEE\">FAIL - The member fails at least one check</p>"
    verdict = ["#if η_max > 1", fail]
    if tests:
        verdict += [f"#else if {tests[0] if len(tests) == 1 else 'or(' + '; '.join(tests) + ')'}",
                    " " + STOPPED.format("At least one check stopped, so the member does not pass")]
    verdict += ["#else", " '<p class=\"ok\">PASS - The member passes every check</p>", "#end if"]
    if block:
        return ["'<div>", "#val"] + table + ["#equ"] + verdict + ["'</div>"]
    return ["'<h4>Summary</h4>"] + table + verdict
