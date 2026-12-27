"""Writes one trace as a Word report on the calcpadword Design Calculation template.

Phase 0 tooling only. The report is the template with its sections filled:
inputs as Calcpad for Word input fields, each calculation as an inline Calcpad
control, each decision and verdict as a Calcpad block. Every control is written
in the result state with no fingerprint ("calcpad:r:-:<source>"), with its working
already drawn, so the report reads correctly in plain Word, and Calcpad for Word
recalculates and redraws every control the first time it runs over the document.
"""
from __future__ import annotations

import copy
import itertools
import os
import re
import shutil
import zipfile
from datetime import date

from lxml import etree

import calcpad as cp
import sheet

W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
M = "http://schemas.openxmlformats.org/officeDocument/2006/math"
NS = {"w": W, "m": M}
DECL = f'xmlns:w="{W}" xmlns:m="{M}"'
_ids = itertools.count(51700000)


def q(tag):
    p, t = tag.split(":")
    return f"{{{NS[p]}}}{t}"


def frag(xml: str):
    return etree.fromstring(f"<root {DECL}>{xml}</root>")[0] if xml.strip().startswith("<") else None


def run(text, colour=None, bold=False, italic=False, size=None):
    rpr = ""
    if colour or bold or italic or size:
        rpr = "<w:rPr>" + ("<w:b/>" if bold else "") + ("<w:i/>" if italic else "") + \
              (f'<w:color w:val="{colour}"/>' if colour else "") + (f'<w:sz w:val="{size}"/>' if size else "") + "</w:rPr>"
    t = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
    return f'<w:r>{rpr}<w:t xml:space="preserve">{t}</w:t></w:r>'


SYMBOL = re.compile(r"([A-Za-zΑ-Ωα-ωΦχλψηεγ]+)_([A-Za-z0-9]+(?:,[A-Za-z0-9]+)*)")


def rich(text, colour=None, bold=False, italic=False):
    """Text runs with symbols such as N_pl,Rd set as an italic letter and a subscript."""
    out, at = "", 0
    for mt in SYMBOL.finditer(text):
        if mt.start() > at:
            out += run(text[at:mt.start()], colour, bold, italic)
        rpr = (f'<w:color w:val="{colour}"/>' if colour else "") + ("<w:b/>" if bold else "")
        out += f'<w:r><w:rPr><w:i/>{rpr}</w:rPr><w:t>{mt.group(1)}</w:t></w:r>'
        out += (f'<w:r><w:rPr>{"<w:i/>" if italic else ""}{rpr}<w:vertAlign w:val="subscript"/></w:rPr>'
                f'<w:t>{mt.group(2)}</w:t></w:r>')
        at = mt.end()
    if at < len(text):
        out += run(text[at:], colour, bold, italic)
    return out


def para(inner, style=None, shade=None):
    ppr = ""
    if style or shade:
        ppr = "<w:pPr>" + (f'<w:pStyle w:val="{style}"/>' if style else "") + \
              (f'<w:shd w:val="clear" w:color="auto" w:fill="{shade}"/>' if shade else "") + "</w:pPr>"
    return f"<w:p>{ppr}{inner}</w:p>"


def esc_attr(s):
    return s.replace("&", "&amp;").replace('"', "&quot;").replace("<", "&lt;").replace(">", "&gt;").replace("\n", "&#10;")


def inline_control(source: str, math: str) -> str:
    alias = esc_attr(("Calcpad: " + source)[:60])
    return (f'<w:sdt><w:sdtPr><w:alias w:val="{alias}"/><w:tag w:val="{esc_attr("calcpad:r:-:" + source)}"/>'
            f'<w:id w:val="{next(_ids)}"/><w:lock w:val="sdtContentLocked"/></w:sdtPr>'
            f'<w:sdtContent><m:oMath>{math}</m:oMath></w:sdtContent></w:sdt>')


def block_control(source: str, body: str) -> str:
    first = source.splitlines()[0]
    alias = esc_attr(("Calcpad block: " + first)[:60])
    return (f'<w:sdt><w:sdtPr><w:alias w:val="{alias}"/><w:tag w:val="{esc_attr("calcpad-block:r:-:" + source)}"/>'
            f'<w:id w:val="{next(_ids)}"/><w:lock w:val="sdtContentLocked"/></w:sdtPr>'
            f'<w:sdtContent>{body}</w:sdtContent></w:sdt>')


def input_control(symbol, unit, value) -> str:
    tag = f"calcpad-input:{symbol}" + (f":{unit}" if unit else "")
    return (f'<w:sdt><w:sdtPr><w:rPr><w:color w:val="2E63C4" w:themeColor="accent1"/></w:rPr>'
            f'<w:alias w:val="{esc_attr("Input: " + symbol)}"/><w:tag w:val="{esc_attr(tag)}"/>'
            f'<w:id w:val="{next(_ids)}"/><w:text/></w:sdtPr><w:sdtContent>'
            f'{run(sheet.number(value), colour="2E63C4")}</w:sdtContent></w:sdt>')


def symbol_runs(name):
    """A symbol as plain text runs, italic with a subscript, as the calcpadword templates write inputs."""
    base, _, sub = name.partition("_")
    out = f'<w:r><w:rPr><w:i/></w:rPr><w:t>{base}</w:t></w:r>'
    if sub:
        out += f'<w:r><w:rPr><w:vertAlign w:val="subscript"/></w:rPr><w:t>{sub}</w:t></w:r>'
    return out


# --- drawing the working ---------------------------------------------------

def unit_math(u):
    return cp._r(" " + cp.show_unit(u), plain=True) if u else ""


def calc_math(symbol, formula, unit, uses, result):
    node = cp.parse(formula)
    values = {u["symbol"]: (u["value"], u["unit"]) for u in uses}
    parts = [cp._var(symbol), cp._r(" = "), cp.omml(node)]
    if not isinstance(node, cp.Var):
        parts += [cp._r(" = "), cp.omml(node, values)]
    parts += [cp._r(" = "), cp._r(cp.show_number(result))]
    return "".join(parts)


def unit_run(u):
    return run(" " + cp.show_unit(u)) if u else ""


def calc_paragraph(step):
    clause = f" ({step['clause']})" if step.get("clause") else ""
    src = f"{step['symbol']} = {step['formula']}" + (f"|{step['unit']}" if step["unit"] else "")
    math = calc_math(step["symbol"], step["formula"], step["unit"], step["uses"], step["result"])
    label = rich(f"{step['label']}{clause}: ")
    if long_formula(step["formula"], step["uses"]):
        # Too wide for one line: the same Calcpad line as a block, drawn as two display lines.
        node = cp.parse(step["formula"])
        values = {u["symbol"]: (u["value"], u["unit"]) for u in step["uses"]}
        first = cp._var(step["symbol"]) + cp._r(" = ") + cp.omml(node)
        second = cp._r("= ") + cp.omml(node, values) + cp._r(" = " + cp.show_number(step["result"])) + unit_math(step["unit"])
        body = para(label) + "".join(f"<w:p><m:oMathPara><m:oMath>{x}</m:oMath></m:oMathPara></w:p>" for x in (first, second))
        return block_control(sheet.calc_line(step), body)
    return para(label + inline_control(src, math) + unit_run(step["unit"]))


def long_formula(formula, uses):
    """True when the working would run past the page width on one line."""
    node = cp.parse(formula)
    values = {u["symbol"]: f"{u['value']:.4g} {u['unit']}" for u in uses}
    shown = cp.text(node)
    for k, v in values.items():
        shown = shown.replace(k, v)
    return len(cp.text(node)) + len(shown) > 125


def decision_block(step, flag=None, first=False):
    lines = sheet.decision_lines(step, indent=" ", flag=flag)
    if flag and first:
        lines = sheet.flag_lines(flag) + lines
    src = "\n".join(lines)
    clause = f" ({step['clause']})" if step.get("clause") else ""
    b = step["branches"][step["chosen"]]
    if b.get("stop"):
        said = para(rich("STOPPED - " + b["text"], colour="C00000"), shade="FFEEEE")
    else:
        said = para(rich(b["text"]))
    body = para(rich(f"{step['label']}{clause}", italic=True)) + said
    for item in b.get("sets", []):
        if "formula" in item:
            uses = [u for u in step["uses"] if u["symbol"] in cp.names(cp.parse(item["formula"]))]
            math = calc_math(item["symbol"], item["formula"], item["unit"], uses, item["value"])
        else:
            math = cp._var(item["symbol"]) + cp._r(" = " + cp.show_number(item["value"]))
        body += para(rich(f"{item['label']}: ") + f"<m:oMath>{math}</m:oMath>" + unit_run(item["unit"]))
    return block_control(src, body)


def verdict_block(step, flags=()):
    src = "\n".join(sheet.verdict_lines(step, indent=" ", flags=flags))
    if step["outcome"]:
        body = para(rich(step["pass"], colour="008000"), shade="F0FFF0")
    else:
        body = para(rich(step["fail"], colour="C00000"), shade="FFEEEE")
    return block_control(src, body)


def step_xml(step, flag=None, first=False, flags=()):
    k = step["kind"]
    if k == "calc":
        return calc_paragraph(step)
    if k == "note":
        clause = f" ({step['clause']})" if step.get("clause") else ""
        return para(rich(step["text"] + clause))
    if k == "lookup":
        src = f"{step['symbol']} = {sheet.number(step['result'])}{step['unit']}"
        math = cp._var(step["symbol"]) + cp._r(" = " + cp.show_number(step["result"]))
        return para(run(f"{step['label']}, {step['table']}, {step['key']}: ") + inline_control(src, math) + unit_run(step["unit"]))
    if k == "decision":
        return decision_block(step, flag, first)
    if k == "verdict":
        return verdict_block(step, flags)
    raise ValueError(k)


def check_xml(member, check, number):
    """A check's steps; the first decision that can stop also sets the check's stop flag to 0."""
    flag = sheet.stop_flag(check, number)
    flags = sheet.check_flags(member, number)
    out, first = [], True
    for s in check["steps"]:
        can_stop = s["kind"] == "decision" and any(b.get("stop") for b in s["branches"])
        out.append(step_xml(s, flag, first and can_stop, flags))
        first = first and not can_stop
    if check["result"]["verdict"] == "stopped" and not flag:
        out.append(para(rich(check["result"]["text"], colour="C00000"), shade="FFEEEE"))
    return out


def summary_block(member):
    src = "\n".join(sheet.summary_lines(member, block=True))
    rows = [c for c in member["checks"] if c["result"].get("utilisation")]
    cell = lambda t, bold=False, colour=None: (f'<w:tc><w:tcPr><w:tcW w:w="0" w:type="auto"/></w:tcPr>'
                                               f'{para(run(t, bold=bold, colour=colour))}</w:tc>')
    trs = "<w:tr>" + "".join(cell(h, bold=True) for h in ("Check", "Clause", "Utilisation", "Result")) + "</w:tr>"
    for c in rows:
        ok = c["result"]["verdict"] == "pass"
        trs += ("<w:tr>" + cell(c["title"]) + cell(c["clause"]) +
                cell(cp.show_number(c["result"]["utilisation"]["value"])) +
                cell("PASS" if ok else "FAIL", bold=True, colour="008000" if ok else "C00000") + "</w:tr>")
    for c in member["checks"]:
        if c["result"]["verdict"] == "stopped":
            trs += ("<w:tr>" + cell(c["title"]) + cell(c["clause"]) + cell("-") +
                    cell("STOPPED", bold=True, colour="C00000") + "</w:tr>")
    tbl = ('<w:tbl><w:tblPr><w:tblStyle w:val="GridTable1Light"/><w:tblW w:w="5000" w:type="pct"/></w:tblPr>'
           '<w:tblGrid><w:gridCol w:w="4200"/><w:gridCol w:w="2800"/><w:gridCol w:w="1900"/><w:gridCol w:w="1300"/></w:tblGrid>'
           f"{trs}</w:tbl>")
    s = member["summary"]
    if s["governing"]:
        worst = next(c for c in member["checks"] if c["id"] == s["governing"])
        line = para(run("Governing utilisation: ") +
                    f"<m:oMath>{cp._var('η_max')}{cp._r(' = ' + cp.show_number(s['utilisation']))}</m:oMath>" +
                    run(f" ({worst['title'].lower()})"))
    else:
        line = para(run("No check was rated."))
    ok = s["verdict"] == "pass"
    text = {"pass": "PASS - The member passes every check",
            "fail": "FAIL - The member fails at least one check",
            "stopped": "STOPPED - At least one check stopped, so the member does not pass"}[s["verdict"]]
    verdict = para(run(text, colour="008000" if ok else "C00000"), shade="F0FFF0" if ok else "FFEEEE")
    return block_control(src, tbl + line + verdict)


# --- filling the template ----------------------------------------------------

def _set_bound_text(doc, tag, value):
    for sdt in doc.xpath(f'//w:sdt[w:sdtPr/w:tag/@w:val="{tag}"]', namespaces=NS):
        pr = sdt.find(q("w:sdtPr"))
        for ph in pr.findall(q("w:showingPlcHdr")):
            pr.remove(ph)
        content = sdt.find(q("w:sdtContent"))
        runs = content.xpath(".//w:r", namespaces=NS)
        if runs:
            first = runs[0]
            for r in runs[1:]:
                r.getparent().remove(r)
            for t in first.findall(q("w:t")):
                first.remove(t)
            rpr = first.find(q("w:rPr"))
            if rpr is not None:
                for st in rpr.findall(q("w:rStyle")):
                    rpr.remove(st)
            t = etree.SubElement(first, q("w:t"))
            t.text = value
            t.set("{http://www.w3.org/XML/1998/namespace}space", "preserve")


def _heading_index(body, text, style=None):
    for i, el in enumerate(body):
        if el.tag == q("w:p"):
            st = el.xpath("string(w:pPr/w:pStyle/@w:val)", namespaces=NS)
            if st.startswith("Heading") and "".join(el.xpath(".//w:t/text()", namespaces=NS)) == text:
                if style is None or st == style:
                    return i
    raise KeyError(text)


def _replace_after(body, heading, xml_list, style=None):
    """Replaces the one paragraph that follows a heading with new content."""
    i = _heading_index(body, heading, style)
    target = body[i + 1]
    template_ppr = target.find(q("w:pPr"))
    new = []
    for x in xml_list:
        el = etree.fromstring(f"<root {DECL}>{x}</root>")[0]
        if el.tag == q("w:p") and template_ppr is not None and el.find(q("w:pPr")) is None \
                and template_ppr.find(q("w:pStyle")) is not None:
            el.insert(0, copy.deepcopy(template_ppr))
        new.append(el)
    for k, el in enumerate(new):
        body.insert(i + 1 + k, el)
    body.remove(target)


def write(trace: dict, member: dict, template: str, out_path: str, extra: dict):
    work = out_path + ".parts"
    shutil.rmtree(work, ignore_errors=True)
    with zipfile.ZipFile(template) as z:
        z.extractall(work)

    ct = os.path.join(work, "[Content_Types].xml")
    s = open(ct, encoding="utf8").read()
    s = s.replace("wordprocessingml.template.main+xml", "wordprocessingml.document.main+xml")
    open(ct, "w", encoding="utf8", newline="\n").write(s)

    # Cover fields: title and subject live in the core properties, the rest in the calculation part.
    core = os.path.join(work, "docProps", "core.xml")
    tree = etree.parse(core)
    root = tree.getroot()
    dc = "http://purl.org/dc/elements/1.1/"
    for name, value in (("title", extra["title"]), ("subject", extra["subject"])):
        el = root.find(f"{{{dc}}}{name}")
        if el is None:
            el = etree.SubElement(root, f"{{{dc}}}{name}")
        el.text = value
    tree.write(core, xml_declaration=True, encoding="UTF-8", standalone=True)

    item = os.path.join(work, "customXml", "item1.xml")
    tree = etree.parse(item)
    cns = "urn:calcpad-word:calculation"
    for key, value in extra["cover"].items():
        el = tree.getroot().find(f"{{{cns}}}{key}")
        if el is not None:
            el.text = value
    tree.write(item, xml_declaration=True, encoding="UTF-8", standalone=True)

    docpath = os.path.join(work, "word", "document.xml")
    doc = etree.parse(docpath)
    _set_bound_text(doc, "calc:title", extra["title"])
    _set_bound_text(doc, "calc:subject", extra["subject"])
    for key, value in extra["cover"].items():
        _set_bound_text(doc, f"calc:{key}", value)

    body = doc.getroot().find(q("w:body"))
    _replace_after(body, "Scope", [para(run(t)) for t in extra["scope"]])
    _replace_after(body, "Codes and standards", [para(run(t)) for t in extra["codes"]])
    _replace_after(body, "References", [para(run(t)) for t in extra["references"]])
    _replace_after(body, "Assumptions", [para(run(t)) for t in extra["assumptions"]])

    for key, heading in sheet.GROUPS:
        items = [i for i in member["inputs"] if i["group"] == key]
        xs = [para(run(f"{i['label']} ({sheet.source(i['source'])}): ") +
                   symbol_runs(i["symbol"]) + run(" = ") +
                   input_control(i["symbol"], i["unit"], i["value"]) +
                   (run(" " + cp.show_unit(i["unit"])) if i["unit"] else "")) for i in items]
        _replace_after(body, heading, xs)

    calc = []
    for check in member["checks"]:
        calc.append(para(run(f"{check['title']} ({check['clause']})"), style="Heading2"))
        note = sheet.combination_note(trace, check)
        if note:
            calc.append(para(rich(note, italic=True)))
        calc += check_xml(member, check, member["checks"].index(check) + 1)
    _replace_after(body, "Calculations", calc)
    i = _heading_index(body, "Results and conclusions")
    target = body[i + 1]
    el = etree.fromstring(f"<root {DECL}>{summary_block(member)}</root>")[0]
    body.insert(i + 1, el)
    body.remove(target)

    doc.write(docpath, xml_declaration=True, encoding="UTF-8", standalone=True)

    if os.path.exists(out_path):
        os.remove(out_path)
    with zipfile.ZipFile(out_path, "w", zipfile.ZIP_DEFLATED) as z:
        # [Content_Types].xml first, as Word expects.
        z.write(ct, "[Content_Types].xml")
        for folder, _, files in os.walk(work):
            for f in files:
                full = os.path.join(folder, f)
                rel = os.path.relpath(full, work).replace(os.sep, "/")
                if rel != "[Content_Types].xml":
                    z.write(full, rel)
    shutil.rmtree(work)
