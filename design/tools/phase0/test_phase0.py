"""Adversarial tests for the Phase 0 tooling: the trace builder, the checker, the worksheet and the
analysis adapter. Each test either breaks something on purpose and expects it to be caught, or
pushes a sample into a case the checks do not cover and expects STOPPED, never PASS.

Run with pytest, or as a plain script:  python3 design/tools/phase0/test_phase0.py
"""
from __future__ import annotations

import copy
import json
import math
import os
import re
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

import calcpad as cp  # noqa: E402
import samples  # noqa: E402
import sheet  # noqa: E402
import stabileo_adapter as ad  # noqa: E402
import validate  # noqa: E402
from trace import Trace  # noqa: E402

DESIGN = os.path.normpath(os.path.join(HERE, "..", ".."))
SAMPLES = os.path.join(DESIGN, "samples")
NAMES = ["01-restrained-beam", "02-unrestrained-beam", "03-column"]


def sample(name):
    return validate.load(os.path.join(SAMPLES, name + ".trace.json"))


def problems_after(change, name="03-column"):
    t = sample(name)
    change(t)
    return validate.check_trace(t)


def steps(t, check_id, member=0):
    return next(c for c in t["members"][member]["checks"] if c["id"] == check_id)["steps"]


def check(t, check_id, member=0):
    return next(c for c in t["members"][member]["checks"] if c["id"] == check_id)


def raises(fn, *exc):
    try:
        fn()
    except exc or Exception:
        return True
    return False


class patched:
    """Swap a module attribute for the length of a with-block."""

    def __init__(self, module, name, value):
        self.module, self.name, self.value = module, name, value

    def __enter__(self):
        self.old = getattr(self.module, self.name)
        setattr(self.module, self.name, self.value)

    def __exit__(self, *a):
        setattr(self.module, self.name, self.old)


# --- the committed samples ------------------------------------------------------------------

def test_samples_are_correct():
    for n in NAMES:
        assert validate.check_trace(sample(n)) == [], n


def test_samples_rebuild_the_same():
    built = {"01-restrained-beam": samples.sample_restrained_beam,
             "02-unrestrained-beam": samples.sample_unrestrained_beam,
             "03-column": samples.sample_column}
    import build
    digest = build.sha256(os.path.join(DESIGN, "annex", "eurocode-uk.json"))
    for n, fn in built.items():
        t = json.loads(json.dumps(fn(), ensure_ascii=False))
        t["run"]["annex"]["sha256"] = digest
        assert t == sample(n), n


def test_samples_name_the_annex_file_as_it_is():
    import build
    digest = build.sha256(os.path.join(DESIGN, "annex", "eurocode-uk.json"))
    for n in NAMES:
        assert sample(n)["run"]["annex"]["sha256"] == digest, n


def test_annex_fingerprint_is_the_same_on_windows_and_linux():
    import build
    with tempfile.TemporaryDirectory() as d:
        def digest(name, data):
            path = os.path.join(d, name)
            with open(path, "wb") as f:
                f.write(data)
            return build.sha256(path)
        linux = digest("linux.json", b'{\n "gamma_M0": 1.0\n}\n')
        assert digest("windows.json", b'{\r\n "gamma_M0": 1.0\r\n}\r\n') == linux
        assert digest("changed.json", b'{\n "gamma_M0": 1.1\n}\n') != linux


def test_build_writes_the_same_bytes_on_windows_and_linux():
    import build
    with tempfile.TemporaryDirectory() as d, patched(build, "OUT", d), patched(sys, "argv", ["build.py"]), \
            patched(sys, "stdout", open(os.devnull, "w", encoding="utf8")):
        build.main()
        for n in NAMES:
            for end in (".trace.json", ".cpd"):
                with open(os.path.join(d, n + end), "rb") as new, open(os.path.join(SAMPLES, n + end), "rb") as old:
                    # git may have given the committed file Windows line endings.
                    assert new.read() == old.read().replace(b"\r\n", b"\n"), n + end


# --- the checker catches tampering ------------------------------------------------------------

def test_nan_and_infinity_are_refused_on_load(tmp=None):
    path = os.path.join(SAMPLES, "03-column.trace.json")
    text = open(path, encoding="utf8").read()
    for bad in ("NaN", "Infinity", "-Infinity"):
        broken = text.replace('"result": 1400', f'"result": {bad}', 1)
        if broken == text:
            broken = re.sub(r'"value": 1400(\.0)?', f'"value": {bad}', text, count=1)
        assert broken != text
        assert raises(lambda: validate.load_text(broken), ValueError), bad


def test_nan_in_a_trace_object_is_caught():
    def change(t):
        steps(t, "buckling")[0]["result"] = float("nan")
    assert problems_after(change)


def test_threshold_other_than_one_is_caught():
    def change(t):
        v = steps(t, "interaction")[-1]
        v["test"] = v["test"].replace("≤ 1", "≤ 2")
    assert problems_after(change)


def test_result_that_disagrees_with_its_verdict_is_caught():
    def change(t):
        check(t, "interaction")["result"]["verdict"] = "fail"
    assert problems_after(change)


def test_utilisation_that_disagrees_with_the_last_calc_is_caught():
    def change(t):
        check(t, "interaction")["result"]["utilisation"]["value"] = 0.5
    assert problems_after(change)


def test_summary_that_hides_a_failure_is_caught():
    def change(t):
        c = check(t, "interaction")
        c["result"]["verdict"] = "fail"
        steps(t, "interaction")[-1]["outcome"] = "fail"
    assert problems_after(change)


def test_summary_pass_with_a_stopped_check_is_caught():
    def change(t):
        c = check(t, "ltb")
        c["result"] = {"verdict": "stopped", "text": "STOPPED - tampered"}
    assert problems_after(change)


def test_wrong_governing_check_is_caught():
    def change(t):
        t["members"][0]["summary"]["governing"] = "buckling"
    assert problems_after(change)


def test_symbol_defined_twice_is_caught():
    def change(t):
        s = steps(t, "buckling")
        s[1]["symbol"] = s[0]["symbol"]
    assert problems_after(change)


def test_unit_mismatch_in_uses_is_caught():
    def change(t):
        for s in steps(t, "buckling"):
            for u in s.get("uses", []):
                if u["symbol"] == "N_Ed":
                    u["unit"] = "N"
                    return
    assert problems_after(change)


def test_value_mismatch_in_uses_is_caught():
    def change(t):
        for s in steps(t, "buckling"):
            for u in s.get("uses", []):
                if u["symbol"] == "f_y":
                    u["value"] = 275
                    return
    assert problems_after(change)


def test_calc_result_that_does_not_follow_from_its_formula_is_caught():
    def change(t):
        steps(t, "buckling")[1]["result"] *= 1.01
    assert problems_after(change)


def test_bad_step_numbering_is_caught():
    def change(t):
        steps(t, "buckling")[2]["n"] = 7
    assert problems_after(change)


def test_unknown_combination_is_caught():
    def change(t):
        check(t, "buckling")["combination"] = "C9"
    assert problems_after(change)


def test_duplicate_member_id_is_caught():
    def change(t):
        t["members"].append(copy.deepcopy(t["members"][0]))
    assert problems_after(change)


def test_decision_that_took_the_wrong_branch_is_caught():
    def change(t):
        d = next(s for s in steps(t, "class") if s["kind"] == "decision")
        d["chosen"] = (d["chosen"] + 1) % len(d["branches"])
    assert problems_after(change)


def test_stop_branch_with_a_pass_result_is_caught():
    # Push the bending decision onto its Class 4 branch but leave the result as a pass.
    def change(t):
        d = next(s for s in steps(t, "bending") if s["kind"] == "decision")
        d["chosen"] = len(d["branches"]) - 1
    assert problems_after(change, "01-restrained-beam")


def test_a_malformed_member_is_reported_not_crashed():
    def change(t):
        steps(t, "buckling")[1]["formula"] = "π^2*E*I_y/(L_cr,y^2"
    out = problems_after(change)
    assert out and all(isinstance(p, str) for p in out)


# --- the schema --------------------------------------------------------------------------------

def schema_pattern(name):
    s = json.load(open(validate.SCHEMA, encoding="utf8"))
    return re.compile(s["$defs"][name]["pattern"])


def test_unit_pattern():
    p = schema_pattern("unit")
    for ok in ("", "kN", "kNm", "kN/m", "kN/m^2", "cm^4", "dm^6", "MPa", "mm^2", "kN*m"):
        assert p.match(ok), ok
    for bad in ("kN m", "kN/", "^2", "kN//m", "1/m"):
        assert not p.match(bad), bad


def test_symbol_pattern():
    p = schema_pattern("symbol")
    for ok in ("f_y", "M_y,Ed", "N_b,y,Rd", "λ_LT,0", "W_pl,y", "η_NMb", "A_v,1", "Stop_2"):
        assert p.match(ok), ok
    for bad in ("M y", "_x", "f_", "1a", "a__b", "M_y,"):
        assert not p.match(bad), bad


# --- the builder refuses what it cannot write ---------------------------------------------------

def tiny():
    t = Trace({"id": "t", "created": samples.CREATED, **samples.RUN})
    m = t.member("X", revit_id=1, kind="column", name="X", section={"designation": "x", "grade": "S355", "table": "x"},
                 length={"value": 1, "unit": "m"}, description="x")
    return t, m


def test_builder_refuses_nan_and_infinite_inputs():
    for bad in (float("nan"), float("inf"), "12"):
        _, m = tiny()
        assert raises(lambda: m.input("L", "Length", bad, "m", {"kind": "user", "note": "x"}, "geometry")), bad


def test_zero_length_raises_rather_than_writing_infinity():
    _, m = tiny()
    m.input("E", "E", 210000, "MPa", {"kind": "user", "note": "x"}, "materials")
    m.input("I_y", "I", 1000, "cm^4", {"kind": "user", "note": "x"}, "geometry")
    m.input("L", "L", 0.0, "m", {"kind": "user", "note": "x"}, "geometry")
    c = m.check("b", "b", "6.3.1")
    assert raises(lambda: c.calc("N_cr", "N_cr", "π^2*E*I_y/L^2", "kN"))


def test_a_member_with_an_unfinished_check_is_refused():
    t, m = tiny()
    m.input("a", "a", 1, "", {"kind": "user", "note": "x"}, "geometry")
    c = m.check("c", "c", "1")
    c.calc("η", "η", "a/2", "")
    assert raises(t.finish)


def test_a_check_cannot_be_finished_twice():
    t, m = tiny()
    m.input("a", "a", 1, "", {"kind": "user", "note": "x"}, "geometry")
    c = m.check("c", "c", "1")
    c.calc("η", "η", "a/2", "")
    c.verdict("η", "ok", "not ok")
    assert raises(lambda: c.calc("η_2", "η", "a/3", ""))


# --- cases the checks do not cover stop, and never pass -------------------------------------------

SLENDER_UB = ("UB 457x191x67 (web 2 mm)", 453.4, 189.9, 2.0, 12.7, 10.2, 85.5)
THICK_UC = ("UC 254x254x73 (flange 110 mm)", 254.1, 254.6, 8.6, 110.0, 12.7, 93.1)


def test_slender_web_stops_shear_and_bending():
    with patched(samples, "UB457", SLENDER_UB):
        t = samples.sample_restrained_beam()
    assert validate.check_trace(t) == []
    m = t["members"][0]
    assert check(t, "shear")["result"]["verdict"] == "stopped"
    assert check(t, "bending")["result"]["verdict"] == "stopped"
    assert m["summary"]["verdict"] == "stopped"


def test_class_4_web_stops_ltb_too():
    with patched(samples, "UB457", SLENDER_UB):
        t = samples.sample_unrestrained_beam()
    assert validate.check_trace(t) == []
    assert check(t, "ltb")["result"]["verdict"] == "stopped"
    assert t["members"][0]["summary"]["verdict"] == "stopped"


def test_section_outside_the_buckling_curve_table_stops():
    with patched(samples, "UC254", THICK_UC):
        t = samples.sample_column()
    assert validate.check_trace(t) == []
    assert check(t, "buckling")["result"]["verdict"] == "stopped"
    assert check(t, "interaction")["result"]["verdict"] == "stopped"
    assert t["members"][0]["summary"]["verdict"] == "stopped"


def test_high_shear_stops_bending_and_a_failure_still_shows_as_fail():
    real = samples.force

    def big_shear(member, comb, quantity, x, scale=1.0):
        v = real(member, comb, quantity, x, scale)
        return v * 8 if quantity == "Vz" else v

    with patched(samples, "force", big_shear):
        t = samples.sample_restrained_beam()
    assert validate.check_trace(t) == []
    assert check(t, "shear")["result"]["verdict"] == "fail"
    assert check(t, "bending")["result"]["verdict"] == "stopped"
    assert t["members"][0]["summary"]["verdict"] == "fail"


def test_psi_is_signed_and_no_more_than_one_in_size():
    big, other, at = samples.end_moments("C1", "C2", 4.5)
    assert big >= abs(other)
    assert -1 <= other / big <= 1


# --- the worksheet, rerun with other inputs, as Calcpad would -----------------------------------

def run_sheet(path, change=None, text=None):
    """Runs a .cpd worksheet line by line with Phase 0's Calcpad reader and returns the PASS, FAIL
    and STOPPED lines it prints. `change` overrides input values, {"t_f": "110mm"}."""
    env, printed, stack = {}, [], []
    active = lambda: all(s[0] for s in stack)  # noqa: E731
    change = change or {}

    def code(src):
        src = src.strip()
        if not src:
            return
        unit = ""
        if "|" in src:
            src, unit = src.rsplit("|", 1)
        m = re.match(r"^\s*([^=<>≤≥≠≡]+?)\s*=(?!=)\s*(.+)$", src)
        if m and re.match(r"^[\w′,.]+$", m.group(1).strip()):
            name, expr = m.group(1).strip(), m.group(2)
            q = re.match(r"^\?\s*\{(.*)\}(.*)$", expr.strip())
            if q:
                # An input is a number and a unit, as Calcpad's input fields hold them.
                num, u = re.match(r"^([-+0-9.eE]+)(.*)$", change.get(name, q.group(1) + q.group(2))).groups()
                env[name] = cp.quantity(float(num), u)
                return
            v = cp.evaluate(cp.parse(expr), env)
            env[name] = cp.quantity(cp.to_unit(v, unit), unit) if unit else v
        else:
            cp.evaluate(cp.parse(src), env)

    for raw in (text if text is not None else open(path, encoding="utf8").read()).split("\n"):
        line = raw.strip()
        low = line.lower()
        if low.startswith("#if "):
            par = active()
            c = par and bool(cp._plain(cp.evaluate(cp.parse(line[4:]), env)))
            stack.append([c, c, par])
        elif low.startswith("#else if "):
            s = stack[-1]
            c = s[2] and not s[1] and bool(cp._plain(cp.evaluate(cp.parse(line[9:]), env)))
            s[0], s[1] = c, s[1] or c
        elif low == "#else":
            s = stack[-1]
            s[0] = s[2] and not s[1]
            s[1] = True
        elif low == "#end if":
            stack.pop()
        elif line.startswith("#") or line.startswith('"') or not line or not active():
            continue
        else:
            parts = line.split("'")
            for i, p in enumerate(parts):
                if i % 2:
                    for word in ("STOPPED", "PASS", "FAIL"):
                        if re.search(rf"\b{word}\b", p) and ("<p" in p or "<b" in p):
                            printed.append(re.sub("<[^>]+>", "", p).strip())
                            break
                else:
                    code(p)
    assert not stack, "unbalanced #if"
    return printed


def test_worksheets_as_built_pass():
    for n in NAMES:
        out = run_sheet(os.path.join(SAMPLES, n + ".cpd"))
        assert out and out[-1].startswith("PASS"), (n, out)
        assert not any(o.startswith(("FAIL", "STOPPED")) for o in out), (n, out)


def test_worksheet_rerun_with_a_thick_flange_says_stopped_not_pass():
    out = run_sheet(os.path.join(SAMPLES, "03-column.cpd"), {"t_f": "110mm"})
    assert out[-1].startswith("STOPPED"), out
    # Flexural buckling stops, the interaction check that uses it stops, the table rows say so.
    assert "Table 6.2" in out[1] and out[2].startswith("STOPPED"), out
    assert out[4].startswith("STOPPED"), out
    assert out[5:9] == ["PASS", "STOPPED", "PASS", "STOPPED"], out


def test_worksheet_rerun_with_a_slender_web_says_stopped_not_pass():
    out = run_sheet(os.path.join(SAMPLES, "01-restrained-beam.cpd"), {"t_w": "2mm"})
    assert out[-1].startswith("STOPPED"), out
    assert sum(o.startswith("STOPPED") for o in out) >= 3, out


def test_worksheet_rerun_that_fails_says_fail():
    out = run_sheet(os.path.join(SAMPLES, "03-column.cpd"), {"N_Ed": "3000kN"})
    assert out[-1].startswith("FAIL"), out


def test_worksheet_rerun_class_4_on_the_column_stops_ltb_and_interaction():
    out = run_sheet(os.path.join(SAMPLES, "03-column.cpd"), {"t_w": "1.5mm"})
    assert out[-1].startswith(("STOPPED", "FAIL")), out
    assert sum(o.startswith("STOPPED") for o in out) >= 3, out


def docx_worksheet(path):
    """The worksheet that Calcpad for Word builds from the report: its calcpad content controls in
    document order (inputs as 'name = ? {value}unit', inline controls as their source, blocks as
    their lines)."""
    import zipfile
    from lxml import etree
    w = "{http://schemas.openxmlformats.org/wordprocessingml/2006/main}"
    doc = etree.fromstring(zipfile.ZipFile(path).read("word/document.xml"))
    lines = []
    for sdt in doc.iter(w + "sdt"):
        tag = sdt.find(f"{w}sdtPr/{w}tag")
        tag = tag.get(w + "val") if tag is not None else ""
        shown = "".join(sdt.find(w + "sdtContent").itertext()).strip()
        if tag.startswith("calcpad-input:"):
            name, _, unit = tag[len("calcpad-input:"):].partition(":")
            lines.append(f"{name} = ? {{{shown}}}{unit}")
        elif tag.startswith(("calcpad:", "calcpad-block:")):
            lines += tag.split(":", 3)[3].split("\n")
    return "\n".join(lines)


def test_word_report_as_built_passes():
    out = run_sheet(None, text=docx_worksheet(os.path.join(SAMPLES, "03-column.docx")))
    assert out and out[-1].startswith("PASS"), out


def test_word_report_rerun_with_a_thick_flange_says_stopped_not_pass():
    out = run_sheet(None, {"t_f": "110mm"}, text=docx_worksheet(os.path.join(SAMPLES, "03-column.docx")))
    assert out[-1].startswith("STOPPED"), out
    assert sum(o.startswith("STOPPED") for o in out) >= 4, out


# --- the analysis adapter ----------------------------------------------------------------------

def request():
    return json.load(open(os.path.join(SAMPLES, "models", "phase0-frame.json"), encoding="utf8"))


def test_adapter_accepts_the_sample_frame():
    assert ad.refuse(request()) == []
    ad.check_geometry(request())


def test_adapter_refuses_what_it_would_ignore():
    cases = []

    def pdelta(r): r["analysis"]["kind"] = "pdelta"
    def springs(r): r["model"]["supports"][0]["springs"] = {"uz": 1000.0}
    def self_weight(r): r["load_cases"][0]["self_weight"] = True
    def offsets(r): r["model"]["members"][0]["offsets"] = {"start": [0, 0, 0.1]}
    def roll(r): r["model"]["members"][0]["orientation"] = {"roll": 90}
    def axial(r): r["model"]["members"][0]["releases"] = {"start": {"N": True}}
    def partial(r):
        ld = next(x for c in r["load_cases"] for x in c["loads"] if x["type"] == "member_line")
        ld["from"], ld["to"] = 0.0, 1.0
    def tapered(r):
        ld = next(x for c in r["load_cases"] for x in c["loads"] if x["type"] == "member_line")
        ld["q_end"] = ld["q"] * 2
    def point(r): r["load_cases"][0]["loads"].append({"type": "member_point", "member": "B1", "axis": "global_z", "p": -1, "at": 1})
    def unknown_case(r): r["analysis"]["combinations"][0]["factors"]["W"] = 1.5

    for f in (pdelta, springs, self_weight, offsets, roll, axial, partial, tapered, point, unknown_case):
        r = request()
        f(r)
        cases.append((f.__name__, ad.refuse(r)))
    for name, reasons in cases:
        assert reasons, name


def test_adapter_refuses_bad_geometry():
    r = request()
    m = r["model"]["members"][0]
    n = next(x for x in r["model"]["nodes"] if x["id"] == m["end"])
    s = next(x for x in r["model"]["nodes"] if x["id"] == m["start"])
    n["x"], n["y"], n["z"] = s["x"], s["y"], s["z"]
    assert raises(lambda: ad.check_geometry(r), ad.Unsupported)
    r = request()
    m = r["model"]["members"][0]
    a = next(x for x in r["model"]["nodes"] if x["id"] == m["start"])
    b = next(x for x in r["model"]["nodes"] if x["id"] == m["end"])
    m["orientation"] = {"local_z": [b["x"] - a["x"], b["y"] - a["y"], b["z"] - a["z"]]}
    assert raises(lambda: ad.check_geometry(r), ad.Unsupported)


def test_adapter_engine_version_is_never_empty():
    assert raises(lambda: ad.engine_version({}), RuntimeError)
    assert ad.engine_version({"engineVersion": "0.6.2", "engineCommit": "abc", "hostVersion": "0.1.0"}) == "0.6.2 abc 0.1.0"


def test_adapter_reproduces_the_committed_result():
    if not os.path.exists(ad.DEFAULT_ENGINE):
        raise unittest.SkipTest("engine program not built; cargo build --release -p konstrui-engine-host")
    new = ad.analyse(request())
    old = json.load(open(os.path.join(SAMPLES, "models", "phase0-frame.result.json"), encoding="utf8"))
    worst = 0.0

    def walk(a, b):
        nonlocal worst
        if isinstance(a, dict):
            assert a.keys() == b.keys()
            for k in a:
                if k != "engine":
                    walk(a[k], b[k])
        elif isinstance(a, list):
            assert len(a) == len(b)
            for x, y in zip(a, b):
                walk(x, y)
        elif isinstance(a, float) or isinstance(b, float):
            worst = max(worst, abs(a - b) / max(1.0, abs(a)))
        else:
            assert a == b
    walk(old, new)
    assert worst < 1e-9, worst


if __name__ == "__main__":
    tests = [(k, v) for k, v in sorted(globals().items(), key=lambda kv: kv[1].__code__.co_firstlineno
                                       if callable(kv[1]) and hasattr(kv[1], "__code__") else 0)
             if k.startswith("test_") and callable(v)]
    failed = skipped = 0
    for name, fn in tests:
        try:
            fn()
            print("ok  ", name)
        except unittest.SkipTest as e:
            skipped += 1
            print("skip", name, e)
        except Exception as e:  # noqa: BLE001
            failed += 1
            print("FAIL", name, type(e).__name__, str(e)[:300])
    print(f"{len(tests) - failed - skipped} passed, {failed} failed, {skipped} skipped")
    sys.exit(1 if failed else 0)
