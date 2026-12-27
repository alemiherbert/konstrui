"""Builds the Phase 0 samples: a trace (.trace.json) and a Calcpad worksheet (.cpd) for each,
and the column as a Word report on the calcpadword Design Calculation template.

    python3 design/tools/phase0/build.py --template "<path to Design Calculation v4.dotx>"

Phase 0 tooling only; the real builder is C# in the add-in.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os

import report
import samples
import sheet

HERE = os.path.dirname(os.path.abspath(__file__))
DESIGN = os.path.normpath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(DESIGN, "samples")

COLUMN_REPORT = {
    "title": "Column C1, grid 2/B: steel design",
    "subject": "Phase 0 sample: pin-ended UC column to BS EN 1993-1-1 with the UK National Annex",
    "cover": {
        "project": "Konstrui Phase 0 samples",
        "projectNo": "KON-P0",
        "client": "Internal",
        "location": "Sample frame, grid 2/B",
        "calcNo": "P0-03",
        "revision": "P1",
        "date": "2026-12-27",
        "codes": "BS EN 1990, BS EN 1993-1-1 with UK National Annexes",
        "preparedBy": "Konstrui (generated)",
        "checkedBy": "",
        "approvedBy": "",
    },
    "scope": [
        "Design check of column C1 between the ground floor and level 1, a UC 254x254x73 in S355, "
        "under axial force and a major-axis moment at the top.",
        "This report was written by Konstrui from its design trace. Every value below is a live Calcpad "
        "control: change an input and press Calculate in Calcpad for Word to rerun the checks.",
    ],
    "codes": [
        "BS EN 1990:2002+A1:2005 with the UK National Annex",
        "BS EN 1993-1-1:2005+A1:2014 with the UK National Annex",
    ],
    "references": [
        "SCI P363, Steel building design: design data (Blue Book), section properties",
        "SCI NCCI SN003b, Elastic critical moment for lateral torsional buckling, Table 3.1",
    ],
    "assumptions": [
        "Pinned at both ends about both axes, with no restraint between floors.",
        "Beam B1 bears 100 mm off the column face, giving the moment at the top; the base moment is zero.",
        "Member forces are from combination C2 (EN 1990 eq. 6.10b), which governs for this column.",
        "The web is treated as wholly in compression when classifying the section.",
    ],
}


def sha256(path):
    """Fingerprint of a text file, the same whether git gave it Windows or Linux line endings."""
    with open(path, "rb") as f:
        return hashlib.sha256(f.read().replace(b"\r\n", b"\n")).hexdigest()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--template", help="Design Calculation v4.dotx from calcpadword; skips the Word report if left out")
    args = ap.parse_args()
    os.makedirs(OUT, exist_ok=True)
    annex = os.path.join(DESIGN, "annex", "eurocode-uk.json")
    digest = sha256(annex)
    for name, make in samples.SAMPLES.items():
        trace = make()
        trace["run"]["annex"]["sha256"] = digest
        with open(os.path.join(OUT, f"{name}.trace.json"), "w", encoding="utf8", newline="\n") as f:
            json.dump(trace, f, ensure_ascii=False, indent=2, allow_nan=False)
            f.write("\n")
        member = trace["members"][0]
        with open(os.path.join(OUT, f"{name}.cpd"), "w", encoding="utf8", newline="\n") as f:
            f.write(sheet.worksheet(trace, member))
        s = member["summary"]
        print(f"{name}: {s['verdict'].upper()}, governing {s['governing']} at {s['utilisation']:.3f}")
        if name == "03-column" and args.template:
            out = os.path.join(OUT, f"{name}.docx")
            report.write(trace, member, args.template, out, COLUMN_REPORT)
            print(f"  Word report: {os.path.relpath(out, DESIGN)}")


if __name__ == "__main__":
    main()
