"""Error measures. Each quantity group (translations, rotations, reaction forces, reaction moments, member axial and
shear forces, member moments) is compared as  largest difference / largest value of that group in the model.
A second, stricter measure divides each member's difference by that member's own largest force and moment.

A group that is only round-off (no reaction moments in a truss, say) is judged against the model's force scale times
its size, at one thousandth, so that comparing 1e-19 with 0 does not count as a 100 % difference."""
import numpy as np

FORCE = ("nStart","nEnd","vStart","vEnd","vyStart","vyEnd","vzStart","vzEnd")

def errors(eng, ref, ndm, length=None, skip_reac=()):
    nt, L, out = ndm, length or 1.0, {}
    N = sorted(ref["disp"]); D1 = np.array([eng["disp"][n] for n in N]); D2 = np.array([ref["disp"][n] for n in N])
    ut, ur = np.abs(D2[:, :nt]).max(), np.abs(D2[:, nt:]).max()
    st, sr = max(ut, 1e-6*ur*L, 1e-9*L), max(ur, 1e-6*ut/L, 1e-9)
    out["translation"] = np.abs(D1-D2)[:, :nt].max()/st; out["rotation"] = np.abs(D1-D2)[:, nt:].max()/sr
    R = sorted(set(ref["reac"]) - set(skip_reac)); allR = sorted(ref["reac"])
    r2 = np.array([ref["reac"][n] for n in allR]) if allR else np.zeros((1, nt+1))
    f = [abs(v) for d in ref["forces"].values() for k, v in d.items() if k in FORCE]; mm = [abs(v) for d in ref["forces"].values() for k, v in d.items() if k not in FORCE]
    sf, sm = max(f, default=0), max(mm, default=0); rf, rm = np.abs(r2[:, :nt]).max(), np.abs(r2[:, nt:]).max()
    F = max(sf, rf, sm/L, rm/L, 1e-9)                                # the model's force scale (kN)
    fl = lambda s: max(s, 1e-3*F); ml = lambda s: max(s, 1e-3*F*L)
    if R:
        a = np.array([eng["reac"].get(n, [0]*len(ref["reac"][n])) for n in R]); b = np.array([ref["reac"][n] for n in R]); d = np.abs(a-b)
        out["reaction force"] = d[:, :nt].max()/fl(rf); out["reaction moment"] = d[:, nt:].max()/ml(rm)
    ef = em = worst = 0.0
    for e, d in ref["forces"].items():
        own = max([abs(v) for k, v in d.items() if k in FORCE], default=0); ownm = max([abs(v) for k, v in d.items() if k not in FORCE], default=0)
        for k, v in d.items():
            x = abs(eng["forces"][e][k]-v)
            if k in FORCE: ef = max(ef, x/fl(sf)); worst = max(worst, x/max(own, 1e-2*F))
            else: em = max(em, x/ml(sm)); worst = max(worst, x/max(ownm, 1e-2*F*L, own*L*1e-2))
    out["member force"], out["member moment"], out["single member"] = ef, em, worst
    return {k: float(v) for k, v in out.items()}
