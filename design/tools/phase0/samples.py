"""The three Phase 0 sample traces: steel members checked to EN 1993-1-1 with the UK National Annex.

Phase 0 tooling only. The member forces are what the sample frame's analysis gives
(read from samples/models/phase0-frame.result.json, which stabileo_adapter.py writes by running
the frame on Stabileo through the analysis contract); everything after the inputs is worked out by trace.py.
"""
from __future__ import annotations

import json
import os

from trace import STOP, Trace

CREATED = "2026-12-27T20:00:00+03:00"
TABLE = "SCI P363 (Blue Book) section tables, BS EN 10365"
NA = "EN 1993-1-1"

RUN = {
    "konstrui": "0.0.0-phase0",
    "model": {"name": "Phase 0 sample frame", "file": "samples/models/phase0-frame.json"},
    "engine": {"name": "stabileo", "method": "multiCase3d"},
    "codes": ["BS EN 1990:2002+A1:2005", "BS EN 1993-1-1:2005+A1:2014"],
    "annex": {"id": "uk", "file": "annex/eurocode-uk.json"},
    "load_cases": [
        {"id": "G", "name": "Permanent, including self-weight", "kind": "permanent"},
        {"id": "Q", "name": "Imposed, offices (category B)", "kind": "imposed", "category": "B"},
    ],
    "combinations": [
        {"id": "C1", "name": "ULS, EN 1990 eq. 6.10a", "limit_state": "ULS",
         "factors": {"G": 1.35, "Q": 1.05},
         "basis": "γ_G = 1.35; ψ_0·γ_Q = 0.7 × 1.5", "clause": "EN 1990 6.4.3.2, UK NA Table NA.A1.2(B)"},
        {"id": "C2", "name": "ULS, EN 1990 eq. 6.10b", "limit_state": "ULS",
         "factors": {"G": 1.25, "Q": 1.5},
         "basis": "ξ·γ_G = 0.925 × 1.35 = 1.249, taken as 1.25; γ_Q = 1.5",
         "clause": "EN 1990 6.4.3.2, UK NA Table NA.A1.2(B)"},
        {"id": "S1", "name": "SLS, variable action only", "limit_state": "SLS",
         "factors": {"Q": 1.0}, "basis": "Deflection under variable action (UK NA to EN 1993-1-1, 7.2.1)",
         "clause": "EN 1990 6.5.3, UK NA to BS EN 1993-1-1 7.2.1"},
    ],
}


def sec(designation, prop):
    return {"kind": "section", "table": TABLE, "designation": designation, "property": prop}


RESULT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "samples", "models", "phase0-frame.result.json")
_result = None


def force(member, comb, quantity, x, scale=1.0):
    """A member force or deflection, as a magnitude, from the sample frame's analysis answer
    (written by stabileo_adapter.py from samples/models/phase0-frame.json)."""
    return round(abs(signed(member, comb, quantity, x)) * scale, 4)


def signed(member, comb, quantity, x):
    """A member force with the engine's sign (analysis contract: local axes, dMy/dx = Vz)."""
    global _result
    if _result is None:
        with open(RESULT, encoding="utf8") as f:
            _result = json.load(f)
    res = next(r for r in _result["results"] if r.get("combination") == comb)
    mem = next(m for m in res["members"] if m["id"] == member)
    st = next(s for s in mem["stations"] if abs(s["x"] - x) < 1e-9)
    return st[quantity]


def end_moments(member, comb, length):
    """The two end moments for Annex B's ψ: the larger by size first, as a magnitude, then the other
    with a sign relative to it (positive for single curvature, negative for double curvature), so
    ψ = other/larger lies between -1 and 1 whichever end carries the larger moment."""
    a, b = signed(member, comb, "My", 0.0), signed(member, comb, "My", length)
    big, small, at_big = (b, a, length) if abs(b) >= abs(a) else (a, b, 0.0)
    if big == 0:
        return 0.0, 0.0, at_big
    return round(abs(big), 4), round(small * (1 if big > 0 else -1), 4) + 0.0, at_big


def ana(comb, quantity, x, note):
    return {"kind": "analysis", "engine": "stabileo", "combination": comb, "quantity": quantity,
            "station": {"x": x, "unit": "m"}, "note": note}


def annex(key, clause, select=None):
    s = {"kind": "annex", "key": key, "clause": clause}
    if select:
        s["select"] = select
    return s


def steel(m, grade_note):
    m.input("f_y", "Yield strength", 355, "MPa",
            annex(f"{NA}/yield_strength", "3.2.1(1)", f"S355, {grade_note}"), "materials")
    m.input("E", "Modulus of elasticity", 210000, "MPa", {"kind": "code", "clause": "3.2.6(1)"}, "materials")


def factors(m, *names):
    for name in names:
        key = {"γ_M0": "gamma_M0", "γ_M1": "gamma_M1"}[name]
        label = {"γ_M0": "Partial factor for cross-section resistance",
                 "γ_M1": "Partial factor for member buckling resistance"}[name]
        m.input(name, label, 1.0, "", annex(f"{NA}/{key}", "6.1(1)"), "materials")


def rolled_i(m, d, h, b, tw, tf, r, a, extra):
    m.input("h", "Depth", h, "mm", sec(d, "h"), "geometry")
    m.input("b", "Width", b, "mm", sec(d, "b"), "geometry")
    m.input("t_w", "Web thickness", tw, "mm", sec(d, "tw"), "geometry")
    m.input("t_f", "Flange thickness", tf, "mm", sec(d, "tf"), "geometry")
    m.input("r", "Root radius", r, "mm", sec(d, "r"), "geometry")
    m.input("A_a", "Cross-section area", a, "cm^2", sec(d, "A"), "geometry")
    for sym, label, val, unit, prop in extra:
        m.input(sym, label, val, unit, sec(d, prop), "geometry")


def classify(m, web_compression: bool):
    c = m.check("class", "Cross-section classification", "5.5, Table 5.2")
    c.calc("ε", "Material factor", "sqrt(235MPa/f_y)", "", "Table 5.2")
    c.calc("c_f", "Flange outstand", "(b - t_w - 2*r)/2", "mm", "Table 5.2 (sheet 2)")
    c.calc("λ_f", "Flange slenderness", "c_f/t_f", "", "Table 5.2 (sheet 2)")
    c.decide("Flange in compression: which class?", [
        ("λ_f ≤ 9*ε", "Flange is Class 1 (c/t ≤ 9ε).", {"Cl_f": (1, "", "Flange class")}),
        ("λ_f ≤ 10*ε", "Flange is Class 2 (c/t ≤ 10ε).", {"Cl_f": (2, "", "Flange class")}),
        ("λ_f ≤ 14*ε", "Flange is Class 3 (c/t ≤ 14ε).", {"Cl_f": (3, "", "Flange class")}),
        (None, "Flange is Class 4.", {"Cl_f": (4, "", "Flange class")}),
    ], "Table 5.2 (sheet 2)")
    c.calc("c_w", "Web depth between root radii", "h - 2*t_f - 2*r", "mm", "Table 5.2 (sheet 1)")
    c.calc("λ_w", "Web slenderness", "c_w/t_w", "", "Table 5.2 (sheet 1)")
    if web_compression:
        c.note("The web is taken as wholly in compression, which is safe for combined axial force and bending.",
               "Table 5.2 (sheet 1)")
        limits = (33, 38, 42)
        part = "in compression"
    else:
        limits = (72, 83, 124)
        part = "in bending"
    c.decide(f"Web {part}: which class?", [
        (f"λ_w ≤ {limits[0]}*ε", f"Web is Class 1 (c/t ≤ {limits[0]}ε).", {"Cl_w": (1, "", "Web class")}),
        (f"λ_w ≤ {limits[1]}*ε", f"Web is Class 2 (c/t ≤ {limits[1]}ε).", {"Cl_w": (2, "", "Web class")}),
        (f"λ_w ≤ {limits[2]}*ε", f"Web is Class 3 (c/t ≤ {limits[2]}ε).", {"Cl_w": (3, "", "Web class")}),
        (None, "Web is Class 4.", {"Cl_w": (4, "", "Web class")}),
    ], "Table 5.2 (sheet 1)")
    cl = c.calc("Cl", "Section class, the higher of flange and web", "max(Cl_f; Cl_w)", "", "5.5.2(6)")
    c.outcome(f"Class {int(cl)}")


def shear(m, comb, x):
    c = m.check("shear", "Shear resistance", "6.2.6", comb, {"x": x, "unit": "m", "note": "support"})
    c.calc("A_v,1", "Shear area of a rolled I or H section, load parallel to the web",
           "A_a - 2*b*t_f + (t_w + 2*r)*t_f", "mm^2", "6.2.6(3)a")
    c.calc("h_w", "Web depth between flanges", "h - 2*t_f", "mm", "6.2.6(3)a")
    c.calc("A_v", "Shear area, not less than η·h_w·t_w", "max(A_v,1; η*h_w*t_w)", "mm^2", "6.2.6(3)a")
    c.calc("V_pl,Rd", "Plastic shear resistance", "A_v*(f_y/sqrt(3))/γ_M0", "kN", "6.2.6(2), eq. 6.18")
    c.decide("Is a shear buckling check needed?", [
        ("h_w/t_w ≤ 72*ε/η", "No: h_w/t_w ≤ 72ε/η, so shear buckling need not be checked.", None),
        (None, "Yes: shear buckling to EN 1993-1-5 Section 5 is needed, which this check does not cover; "
               "it stops here.", STOP),
    ], "6.2.6(6)")
    if c.stopped:
        return
    c.calc("η_V", "Shear utilisation", "V_Ed/V_pl,Rd", "", "6.2.6(1), eq. 6.17")
    c.verdict("η_V", "Shear force below shear resistance", "Shear force exceeds shear resistance")


def modulus_branches():
    return [
        ("Cl ≤ 2", "Class 1 or 2: use the plastic modulus.", {"W_y": ("W_pl,y", "cm^3", "Section modulus used")}),
        ("Cl ≡ 3", "Class 3: use the elastic modulus.", {"W_y": ("W_el,y", "cm^3", "Section modulus used")}),
        (None, "Class 4: effective section properties to EN 1993-1-5 are needed; these checks stop here.", STOP),
    ]


def bending(m, comb, x, restrained: bool):
    c = m.check("bending", "Bending resistance", "6.2.5", comb, {"x": x, "unit": "m", "note": "mid-span"})
    c.decide("Which section modulus?", modulus_branches(), "6.2.5(2), eqs. 6.13 and 6.14")
    if c.stopped:
        return
    c.calc("M_c,Rd", "Design bending resistance", "W_y*f_y/γ_M0", "kNm", "6.2.5(2)")
    c.decide("Does shear reduce the bending resistance?", [
        ("V_Ed ≤ 0.5*V_pl,Rd", "No: V_Ed ≤ 0.5·V_pl,Rd, so no reduction for shear.", None),
        (None, "Yes: the yield strength of the shear area must be reduced by (1 − ρ), which this check does not "
               "cover; it stops here.", STOP),
    ], "6.2.8(2)")
    if c.stopped:
        return
    if restrained:
        c.note("The slab restrains the compression flange along the whole span, so lateral-torsional "
               "buckling does not govern.", "6.3.2.1")
    c.calc("η_M", "Bending utilisation", "M_Ed/M_c,Rd", "", "6.2.5(1), eq. 6.12")
    c.verdict("η_M", "Moment below bending resistance", "Moment exceeds bending resistance")


def ltb(m, comb, x, curve_note, where="mid-span", top_flange_load=False, moment="M_Ed"):
    c = m.check("ltb", "Lateral-torsional buckling", "6.3.2", comb, {"x": x, "unit": "m", "note": where})
    if "W_y" not in m.env:
        c.note("Needs the section modulus W_y, which an earlier check did not choose.", "6.3.2.2(1)")
        c.stop("No section modulus for a Class 4 section, so lateral-torsional buckling can't be worked out.")
        return c
    if top_flange_load:
        c.calc("z_g", "Height of the load above the shear centre: load on the top flange (destabilising)",
               "h/2", "mm", "SCI NCCI SN003b, 3.2")
    if top_flange_load:
        c.calc("M_cr", "Elastic critical moment", "C_1*π^2*E*I_z/L_cr^2*(sqrt(I_w/I_z + L_cr^2*G_a*I_t/(π^2*E*I_z) + (C_2*z_g)^2) - C_2*z_g)",
               "kNm", "SCI NCCI SN003b, eq. (2)")
    else:
        c.note("No transverse load between restraints, so the load height term drops out (z_g = 0).", "SCI NCCI SN003b, 3.2")
        c.calc("M_cr", "Elastic critical moment", "C_1*π^2*E*I_z/L_cr^2*sqrt(I_w/I_z + L_cr^2*G_a*I_t/(π^2*E*I_z))",
               "kNm", "SCI NCCI SN003b, eq. (2)")
    c.calc("M_y,Rk", "Characteristic bending resistance", "W_y*f_y", "kNm", "6.3.2.2(1)")
    c.calc("λ_LT", "Non-dimensional slenderness", "sqrt(M_y,Rk/M_cr)", "", "6.3.2.2(1)")
    c.decide("Can lateral-torsional buckling be ignored?", [
        ("λ_LT ≤ λ_LT,0", "Yes: λ_LT ≤ λ_LT,0, so only the cross-section check applies.", None),
        (None, "No: λ_LT > λ_LT,0, so work out χ_LT.", None),
    ], "6.3.2.2(4)")
    c.decide(f"Which LTB curve for a {curve_note}?", [
        ("h/b ≤ 2", "h/b ≤ 2: curve b, α_LT = 0.34.", {"α_LT": (0.34, "", "Imperfection factor")}),
        ("h/b ≤ 3.1", "2 < h/b ≤ 3.1: curve c, α_LT = 0.49.", {"α_LT": (0.49, "", "Imperfection factor")}),
        (None, "h/b > 3.1: curve d, α_LT = 0.76.", {"α_LT": (0.76, "", "Imperfection factor")}),
    ], "6.3.2.3(1), UK NA; Table 6.3")
    c.calc("Φ_LT", "Value to find χ_LT", "0.5*(1 + α_LT*(λ_LT - λ_LT,0) + β*λ_LT^2)", "", "6.3.2.3(1)")
    c.calc("χ_LT,0", "Reduction factor before the limits", "1/(Φ_LT + sqrt(Φ_LT^2 - β*λ_LT^2))", "", "6.3.2.3(1), eq. 6.57")
    c.calc("χ_LT", "Reduction factor, not more than 1 or 1/λ_LT²", "min(χ_LT,0; 1; 1/λ_LT^2)", "", "6.3.2.3(1), eq. 6.57")
    c.calc("k_c", "Correction factor for the moment shape", "1/sqrt(C_1)", "", "6.3.2.3(2), UK NA")
    c.calc("f", "Modification factor, not more than 1", "min(1 - 0.5*(1 - k_c)*(1 - 2*(λ_LT - 0.8)^2); 1)", "", "6.3.2.3(2), eq. 6.58")
    c.calc("χ_LT,mod", "Modified reduction factor", "min(χ_LT/f; 1; 1/λ_LT^2)", "", "6.3.2.3(2), eq. 6.58")
    c.calc("M_b,Rd", "Buckling resistance moment", "χ_LT,mod*W_y*f_y/γ_M1", "kNm", "6.3.2.1(3), eq. 6.55")
    c.calc("η_LT", "Lateral-torsional buckling utilisation", f"{moment}/M_b,Rd", "", "6.3.2.1(1), eq. 6.54")
    c.verdict("η_LT", "Moment below buckling resistance moment", "Moment exceeds buckling resistance moment")
    return c


UB457 = ("UB 457x191x67", 453.4, 189.9, 8.5, 12.7, 10.2, 85.5)
UB457_EXTRA = [
    ("I_y", "Second moment of area, major axis", 29400, "cm^4", "Iy"),
    ("W_pl,y", "Plastic modulus, major axis", 1470, "cm^3", "Wpl,y"),
    ("W_el,y", "Elastic modulus, major axis", 1300, "cm^3", "Wel,y"),
]


def sample_restrained_beam():
    t = Trace({"id": "phase0-01", "created": CREATED, **RUN})
    m = t.member("B1", revit_id=401101, kind="beam", name="Beam B1, grid 2/A-B, level 1",
                 section={"designation": UB457[0], "grade": "S355", "table": TABLE},
                 length={"value": 7.5, "unit": "m"},
                 description="Simply supported secondary beam, 7.5 m span, slab bearing on the top flange")
    steel(m, "t_f = 12.7 mm ≤ 16 mm")
    factors(m, "γ_M0")
    m.input("η", "Shear area factor", 1.0, "", annex("EN 1993-1-5/eta", "5.1(2)"), "materials")
    rolled_i(m, *UB457, UB457_EXTRA)
    m.input("L", "Span", 7.5, "m", {"kind": "model", "element": 401101, "parameter": "analytical length"}, "geometry")
    m.input("M_Ed", "Design bending moment", force("B1", "C2", "My", 3.75), "kNm",
            ana("C2", "My", 3.75, "largest of C1 and C2; g_k = 14 kN/m, q_k = 18 kN/m"), "loads")
    m.input("V_Ed", "Design shear force", force("B1", "C2", "Vz", 0.0), "kN",
            ana("C2", "Vz", 0.0, "largest of C1 and C2, at the support"), "loads")
    m.input("δ_Q", "Deflection under variable action", force("B1", "S1", "dz", 3.75, 1000), "mm",
            ana("S1", "dz", 3.75, "mid-span, relative to the supports, shear deformation included"), "loads")
    classify(m, web_compression=False)
    shear(m, "C2", 0.0)
    bending(m, "C2", 3.75, restrained=True)
    c = m.check("deflection", "Deflection under variable action", "7.2.1, UK NA", "S1",
                {"x": 3.75, "unit": "m", "note": "mid-span"})
    c.calc("δ_lim", "Limit for a beam carrying a brittle finish: span/360", "L/360", "mm", "UK NA to BS EN 1993-1-1, 7.2.1")
    c.calc("η_δ", "Deflection utilisation", "δ_Q/δ_lim", "")
    c.verdict("η_δ", "Deflection within span/360", "Deflection exceeds span/360")
    return t.finish()


def sample_unrestrained_beam():
    t = Trace({"id": "phase0-02", "created": CREATED, **RUN})
    m = t.member("B2", revit_id=401102, kind="beam", name="Beam B2, grid C/1-2, roof",
                 section={"designation": UB457[0], "grade": "S355", "table": TABLE},
                 length={"value": 6.0, "unit": "m"},
                 description="Simply supported beam, 6.0 m span, restrained laterally and torsionally at the supports only, "
                             "load applied to the top flange")
    steel(m, "t_f = 12.7 mm ≤ 16 mm")
    m.input("G_a", "Shear modulus of steel", 81000, "MPa", {"kind": "code", "clause": "3.2.6(1)"}, "materials")
    factors(m, "γ_M0", "γ_M1")
    m.input("η", "Shear area factor", 1.0, "", annex("EN 1993-1-5/eta", "5.1(2)"), "materials")
    m.input("λ_LT,0", "Plateau length of the LTB curves", 0.4, "", annex(f"{NA}/lambda_LT0", "6.3.2.3(1)"), "materials")
    m.input("β", "LTB curve correction", 0.75, "", annex(f"{NA}/beta_LT", "6.3.2.3(1)"), "materials")
    rolled_i(m, *UB457, UB457_EXTRA + [
        ("I_z", "Second moment of area, minor axis", 1450, "cm^4", "Iz"),
        ("I_t", "Torsion constant", 37.1, "cm^4", "It"),
        ("I_w", "Warping constant", 0.705, "dm^6", "Iw"),
    ])
    m.input("L", "Span", 6.0, "m", {"kind": "model", "element": 401102, "parameter": "analytical length"}, "geometry")
    m.input("L_cr", "Length between lateral restraints, k = 1", 6.0, "m",
            {"kind": "setting", "note": "Restraints at the supports only; k = k_w = 1 (no fixity in plan or against warping)"}, "geometry")
    m.input("C_1", "Moment shape factor C1", 1.127, "",
            {"kind": "reference", "document": "SCI NCCI SN003b", "item": "Table 3.2, uniform load, k = 1"}, "geometry")
    m.input("C_2", "Load height factor C2", 0.454, "",
            {"kind": "reference", "document": "SCI NCCI SN003b", "item": "Table 3.2, uniform load, k = 1"}, "geometry")
    m.input("M_Ed", "Design bending moment", force("B2", "C2", "My", 3.0), "kNm",
            ana("C2", "My", 3.0, "largest of C1 and C2; g_k = 11 kN/m, q_k = 11.5 kN/m"), "loads")
    m.input("V_Ed", "Design shear force", force("B2", "C2", "Vz", 0.0), "kN",
            ana("C2", "Vz", 0.0, "largest of C1 and C2, at the support"), "loads")
    classify(m, web_compression=False)
    shear(m, "C2", 0.0)
    bending(m, "C2", 3.0, restrained=False)
    ltb(m, "C2", 3.0, "rolled I section (UK NA)", top_flange_load=True)
    return t.finish()


UC254 = ("UC 254x254x73", 254.1, 254.6, 8.6, 14.2, 12.7, 93.1)
UC254_EXTRA = [
    ("I_y", "Second moment of area, major axis", 11400, "cm^4", "Iy"),
    ("I_z", "Second moment of area, minor axis", 3870, "cm^4", "Iz"),
    ("W_pl,y", "Plastic modulus, major axis", 992, "cm^3", "Wpl,y"),
    ("W_el,y", "Elastic modulus, major axis", 898, "cm^3", "Wel,y"),
    ("I_t", "Torsion constant", 57.6, "cm^4", "It"),
    ("I_w", "Warping constant", 0.562, "dm^6", "Iw"),
]


def sample_column():
    t = Trace({"id": "phase0-03", "created": CREATED, **RUN})
    m = t.member("C1", revit_id=401201, kind="column", name="Column C1, grid 2/B, ground to level 1",
                 section={"designation": UC254[0], "grade": "S355", "table": TABLE},
                 length={"value": 4.5, "unit": "m"},
                 description="Pin-ended column, 4.5 m storey, axial load from the floors above and a moment at the top "
                             "from beam B1 bearing 100 mm off the face of the column")
    steel(m, "t_f = 14.2 mm ≤ 16 mm")
    m.input("G_a", "Shear modulus of steel", 81000, "MPa", {"kind": "code", "clause": "3.2.6(1)"}, "materials")
    factors(m, "γ_M0", "γ_M1")
    m.input("λ_LT,0", "Plateau length of the LTB curves", 0.4, "", annex(f"{NA}/lambda_LT0", "6.3.2.3(1)"), "materials")
    m.input("β", "LTB curve correction", 0.75, "", annex(f"{NA}/beta_LT", "6.3.2.3(1)"), "materials")
    rolled_i(m, *UC254, UC254_EXTRA)
    m.input("L", "Storey height, base to top", 4.5, "m", {"kind": "model", "element": 401201, "parameter": "analytical length"}, "geometry")
    pinned = {"kind": "setting", "note": "Pinned at both ends about both axes, no intermediate restraint"}
    m.input("L_cr,y", "Buckling length about y-y", 4.5, "m", pinned, "geometry")
    m.input("L_cr,z", "Buckling length about z-z", 4.5, "m", pinned, "geometry")
    m.input("L_cr", "Length between lateral restraints, k = 1", 4.5, "m", pinned, "geometry")
    m.input("C_1", "Moment shape factor C1", 1.77, "",
            {"kind": "reference", "document": "SCI NCCI SN003b", "item": "Table 3.1, end moments, ψ = 0, k = 1"}, "geometry")
    m.input("N_Ed", "Design axial force, compression", force("C1", "C2", "N", 4.5), "kN",
            ana("C2", "N", 4.5, "largest of C1 and C2; floors above plus beam reactions"), "loads")
    m_big, m_other, at_big = end_moments("C1", "C2", 4.5)
    at_other = 0.0 if at_big else 4.5
    end = {4.5: "top", 0.0: "base"}
    m.input("M_y,Ed", f"Design moment, major axis, the larger end ({end[at_big]})", m_big, "kNm",
            ana("C2", "My", at_big, "beam B1 reaction 166.9 kN at h/2 + 100 mm = 227 mm"), "loads")
    m.input("M_y,Ed,b", f"Design moment at the other end ({end[at_other]}), + for single curvature", m_other, "kNm",
            ana("C2", "My", at_other, "pinned base"), "loads")
    classify(m, web_compression=True)

    c = m.check("section", "Cross-section: axial force and bending", "6.2.9", "C2", {"x": 4.5, "unit": "m", "note": "top"})
    c.decide("Which section modulus?", modulus_branches(), "6.2.5(2)")
    if c.stopped:
        return t.finish()
    c.calc("N_pl,Rd", "Design plastic resistance to compression", "A_a*f_y/γ_M0", "kN", "6.2.4(2), eq. 6.10")
    c.calc("M_pl,y,Rd", "Design plastic moment resistance", "W_y*f_y/γ_M0", "kNm", "6.2.5(2), eq. 6.13")
    c.calc("h_w", "Web depth between flanges", "h - 2*t_f", "mm", "6.2.9.1(4)")
    c.decide("Does the axial force reduce the moment resistance?", [
        ("and(N_Ed ≤ 0.25*N_pl,Rd; N_Ed ≤ 0.5*h_w*t_w*f_y/γ_M0)",
         "No: the axial force is small enough to ignore.", None),
        (None, "Yes: N_Ed is more than 0.25·N_pl,Rd or 0.5·h_w·t_w·f_y/γ_M0, so reduce M_pl,y,Rd.", None),
    ], "6.2.9.1(4), eqs. 6.33 and 6.34")
    c.calc("n", "Axial force ratio", "N_Ed/N_pl,Rd", "", "6.2.9.1(5)")
    c.calc("a_w", "Web share of the area, not more than 0.5", "min((A_a - 2*b*t_f)/A_a; 0.5)", "", "6.2.9.1(5)")
    c.calc("M_N,y,Rd", "Moment resistance reduced for axial force", "min(M_pl,y,Rd*(1 - n)/(1 - 0.5*a_w); M_pl,y,Rd)",
           "kNm", "6.2.9.1(5), eq. 6.36")
    c.calc("η_NM", "Cross-section utilisation", "max(n; M_y,Ed/M_N,y,Rd)", "", "6.2.9.1(2), eq. 6.31")
    c.verdict("η_NM", "Axial force and moment within the section resistance",
              "Axial force and moment exceed the section resistance")

    c = m.check("buckling", "Flexural buckling", "6.3.1", "C2", {"x": 2.25, "unit": "m", "note": "whole length"})
    c.calc("N_Rk", "Characteristic resistance to compression", "A_a*f_y", "kN", "6.3.1.2(1)")
    c.calc("N_cr,y", "Elastic critical force about y-y", "π^2*E*I_y/L_cr,y^2", "kN", "6.3.1.2(1)")
    c.calc("N_cr,z", "Elastic critical force about z-z", "π^2*E*I_z/L_cr,z^2", "kN", "6.3.1.2(1)")
    c.calc("λ_y", "Non-dimensional slenderness about y-y", "sqrt(N_Rk/N_cr,y)", "", "6.3.1.2(1), eq. 6.49")
    c.calc("λ_z", "Non-dimensional slenderness about z-z", "sqrt(N_Rk/N_cr,z)", "", "6.3.1.2(1), eq. 6.49")
    c.decide("Can flexural buckling be ignored?", [
        ("or(max(λ_y; λ_z) ≤ 0.2; N_Ed ≤ 0.04*min(N_cr,y; N_cr,z))",
         "Yes: λ ≤ 0.2 or N_Ed ≤ 0.04·N_cr about both axes; χ is worked out anyway and is 1 or close to it.", None),
        (None, "No: λ > 0.2 and N_Ed > 0.04·N_cr about at least one axis, so work out χ.", None),
    ], "6.3.1.2(4)")
    c.decide("Which buckling curves for a rolled I or H section?", [
        ("and(h/b > 1.2; t_f ≤ 40mm)", "h/b > 1.2 and t_f ≤ 40 mm: curve a about y-y, curve b about z-z.",
         {"α_y": (0.21, "", "Imperfection factor, y-y"), "α_z": (0.34, "", "Imperfection factor, z-z")}),
        ("and(h/b ≤ 1.2; t_f ≤ 100mm)", "h/b ≤ 1.2 and t_f ≤ 100 mm: curve b about y-y, curve c about z-z.",
         {"α_y": (0.34, "", "Imperfection factor, y-y"), "α_z": (0.49, "", "Imperfection factor, z-z")}),
        (None, "Outside these rows: the curves must be chosen by hand from Table 6.2; this check stops here.", STOP),
    ], "Table 6.2 and Table 6.1")
    if not c.stopped:
        c.calc("Φ_y", "Value to find χ_y", "0.5*(1 + α_y*(λ_y - 0.2) + λ_y^2)", "", "6.3.1.2(1)")
        c.calc("χ_y", "Reduction factor about y-y, not more than 1", "min(1/(Φ_y + sqrt(Φ_y^2 - λ_y^2)); 1)", "", "6.3.1.2(1), eq. 6.49")
        c.calc("Φ_z", "Value to find χ_z", "0.5*(1 + α_z*(λ_z - 0.2) + λ_z^2)", "", "6.3.1.2(1)")
        c.calc("χ_z", "Reduction factor about z-z, not more than 1", "min(1/(Φ_z + sqrt(Φ_z^2 - λ_z^2)); 1)", "", "6.3.1.2(1), eq. 6.49")
        c.calc("N_b,y,Rd", "Buckling resistance about y-y", "χ_y*N_Rk/γ_M1", "kN", "6.3.1.1(3), eq. 6.47")
        c.calc("N_b,z,Rd", "Buckling resistance about z-z", "χ_z*N_Rk/γ_M1", "kN", "6.3.1.1(3), eq. 6.47")
        c.calc("η_b", "Buckling utilisation, the larger axis", "max(N_Ed/N_b,y,Rd; N_Ed/N_b,z,Rd)", "", "6.3.1.1(1), eq. 6.46")
        c.verdict("η_b", "Axial force below buckling resistance", "Axial force exceeds buckling resistance")

    buckled = c
    lt = ltb(m, "C2", 4.5, "rolled I section (UK NA)", where="whole length", moment="M_y,Ed")
    m.data["checks"][-1]["clause"] = "6.3.2"

    c = m.check("interaction", "Axial force and bending: buckling interaction", "6.3.3, Annex B", "C2",
                {"x": 4.5, "unit": "m", "note": "whole length"})
    if buckled.stopped or lt.stopped:
        c.note("Needs the flexural and lateral-torsional buckling resistances, which were not worked out.")
        c.stop("A buckling check before this one stopped, so the interaction can't be worked out.")
        return t.finish()
    c.note("Open I section, not restrained against twisting along its length, so it is susceptible to torsional "
           "deformation: use Table B.2.", "Annex B, Table B.2")
    c.note("M_z,Ed = 0, so the minor-axis bending terms of eqs. 6.61 and 6.62 vanish; ΔM = 0 for Class 1 and 2.", "6.3.3(4)")
    c.calc("ψ_y", "Ratio of end moments, the smaller over the larger (-1 ≤ ψ ≤ 1)", "M_y,Ed,b/M_y,Ed", "", "Table B.3")
    c.calc("C_my", "Equivalent moment factor about y-y, linear moment", "max(0.6 + 0.4*ψ_y; 0.4)", "", "Table B.3")
    c.calc("C_mLT", "Equivalent moment factor for LTB, same moment shape", "max(0.6 + 0.4*ψ_y; 0.4)", "", "Table B.3")
    c.calc("n_y", "Axial ratio about y-y", "N_Ed/N_b,y,Rd", "", "Table B.2")
    c.calc("n_z", "Axial ratio about z-z", "N_Ed/N_b,z,Rd", "", "Table B.2")
    c.calc("k_yy", "Interaction factor k_yy, Class 1 and 2", "min(C_my*(1 + (λ_y - 0.2)*n_y); C_my*(1 + 0.8*n_y))", "", "Table B.2")
    c.decide("Which k_zy expression?", [
        ("λ_z ≥ 0.4", "λ_z ≥ 0.4: k_zy = 1 − 0.1·λ_z·n_z/(C_mLT − 0.25), not less than its value at λ_z = 1.",
         {"k_zy": ("max(1 - 0.1*λ_z/(C_mLT - 0.25)*n_z; 1 - 0.1/(C_mLT - 0.25)*n_z)", "", "Interaction factor k_zy")}),
        (None, "λ_z < 0.4: k_zy = 0.6 + λ_z, not more than 1 − 0.1·λ_z·n_z/(C_mLT − 0.25).",
         {"k_zy": ("min(0.6 + λ_z; 1 - 0.1*λ_z/(C_mLT - 0.25)*n_z)", "", "Interaction factor k_zy")}),
    ], "Table B.2")
    c.calc("η_y", "Interaction about y-y", "n_y + k_yy*M_y,Ed/M_b,Rd", "", "6.3.3(4), eq. 6.61")
    c.calc("η_z", "Interaction about z-z", "n_z + k_zy*M_y,Ed/M_b,Rd", "", "6.3.3(4), eq. 6.62")
    c.calc("η_NMb", "Interaction utilisation, the larger", "max(η_y; η_z)", "", "6.3.3(4)")
    c.verdict("η_NMb", "Combined axial force and bending within buckling resistance",
              "Combined axial force and bending exceed buckling resistance")
    return t.finish()


SAMPLES = {
    "01-restrained-beam": sample_restrained_beam,
    "02-unrestrained-beam": sample_unrestrained_beam,
    "03-column": sample_column,
}
