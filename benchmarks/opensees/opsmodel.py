"""Builds an OpenSees model from a konstrui-engine model (its JSON form) and solves it.

Nothing here comes from the engine: local axes, load positions, releases, supports and thermal strains
are worked out from the documented meaning of the input fields. OpenSees does the mechanics.

How each engine feature is expressed in OpenSees
  frame                 elasticBeamColumn (Euler-Bernoulli); ElasticTimoshenkoBeam when shear areas are given
  truss                 Truss; with loads along the bar, a beam released at both ends
  end releases          'native' (-release/-releasey/-releasez) or 'hinge' (a duplicate node tied with exact
                        constraint equations in the member's local axes); torsion releases always 'hinge'
  member loads          'native': eleLoad -beamPoint; 'split': nodes at the load positions with nodal loads.
                        A linearly varying load is its three Gauss-point forces, exact for cubic beams
  thermal loads         displacement beam with a fibre section that has the same A, Iy, Iz and an initial
                        strain in each fibre from the temperature field
  springs               zeroLength to a fixed node; inclined supports: constraint equation on the normal
  settlements           imposed displacements (sp)
"""
import math
import numpy as np
import openseespy.opensees as ops

GAUSS = [[(float(a), float(b)) for a, b in zip(*np.polynomial.legendre.leggauss(n))] for n in (3, 4, 5, 6)]   # each exact for a linear load on a cubic
ALPHA_DEFAULT = 12e-6

def unit(v): v = np.asarray(v, float); return v/np.linalg.norm(v)

def local_axes_3d(pi, pj, el):
    """x: I to J. z: global up made perpendicular to x (global X for a vertical member). y = z cross x.
    localYx/y/z replaces the reference for y; rollAngle (degrees) turns y and z about x."""
    ex = unit(np.subtract(pj, pi))
    ly = [el.get("localYx"), el.get("localYy"), el.get("localYz")]
    if None not in ly and np.linalg.norm(ly) > 1e-10:
        ez = unit(np.cross(ex, ly))
    else:
        up = np.array([1., 0, 0]) if abs(ex[2]) > 0.999 else np.array([0, 0, 1.])
        ez = unit(up - (up@ex)*ex)
    ey = np.cross(ez, ex)
    r = el.get("rollAngle")
    if r:
        c, s = math.cos(math.radians(r)), math.sin(math.radians(r))
        ey, ez = c*ey + s*ez, -s*ey + c*ez
    return ex, ey, ez

SUP2D = {"fixed": (1,1,1), "pinned": (1,1,0), "rollerX": (0,1,0), "rollerZ": (1,0,0), "rollerY": (1,0,0),
         "guidedX": (0,1,1), "guidedZ": (1,0,1), "guidedY": (1,0,1), "spring": (0,0,0), "free": (0,0,0)}

class OpsModel:
    def __init__(self, m, ndm, transf="Linear", nsub=1, release="native", loads="native", densities=None,
                 cmass=True, truss_as_beam=False, corot_truss=False):
        self.m, self.ndm, self.ndf = m, ndm, (3 if ndm == 2 else 6)
        self.transf, self.nsub, self.relmode, self.loadmode = transf, nsub, release, loads
        self.dens, self.cmass, self.tab, self.ct = densities, cmass, truss_as_beam, corot_truss
        self.lagrange = False; self.used = {}
        self.nid = max(int(n["id"]) for n in m["nodes"].values()); self.eid = 0; self.tid = 0; self.mat = 0
        self.family = {}; self.seg = {}; self.nodal = []; self.eleload = []; self.sps = []; self.interior = {}
        self.build()

    # -- small helpers
    def new_node(self, xyz):
        self.nid += 1; ops.node(self.nid, *map(float, xyz)); return self.nid
    def new_ele(self): self.eid += 1; return self.eid
    def new_mat(self, k): self.mat += 1; ops.uniaxialMaterial("Elastic", self.mat, float(k)); return self.mat
    def coords(self, n): return np.array(self.xyz[n], float)
    def eqn(self, terms):
        """sum coef*u(node,dof) = 0, constrained on the largest coefficient of the first node listed."""
        first = terms[0][0]
        k = max((i for i, t in enumerate(terms) if t[0] == first), key=lambda i: abs(terms[i][2]))
        c = terms[k]; rest = [t for i, t in enumerate(terms) if i != k and abs(t[2]) > 1e-14]
        # OpenSees: cCoef*uc + sum(rCoef*ur) = 0
        args = [c[0], c[1], float(c[2])]
        for t in rest: args += [t[0], t[1], float(t[2])]
        ops.equationConstraint(*args); self.lagrange = True

    # -- model
    def build(self):
        m, ndm, ndf = self.m, self.ndm, self.ndf
        ops.wipe(); ops.model("basic", "-ndm", ndm, "-ndf", ndf)
        self.xyz = {int(n["id"]): ([n["x"], n.get("z", n.get("y"))] if ndm == 2 else [n["x"], n["y"], n["z"]]) for n in m["nodes"].values()}
        for n, c in self.xyz.items(): ops.node(n, *map(float, c)); self.family[n] = [n]
        self.E = {int(x["id"]): x["e"]*1000.0 for x in m["materials"].values()}
        self.nu = {int(x["id"]): x["nu"] for x in m["materials"].values()}
        self.sec = {int(x["id"]): x for x in m["sections"].values()}
        self.by_el = {}
        for l in m.get("loads", []):
            if "elementId" in l["data"] and not l["type"].startswith(("quad", "plate", "pressure", "curved", "solid")):
                self.by_el.setdefault(int(l["data"]["elementId"]), []).append(l)
        self.rotdirs = {n: [] for n in self.xyz}   # rotational stiffness directions at each node
        self.line = {int(x["elementId"]): x["massPerLength"] for x in m.get("masses", {}).get("line", [])}
        for el in sorted(m["elements"].values(), key=lambda e: e["id"]): self.add_member(el)
        for c in (m.get("connectors") or {}).values(): self.add_connector(c)
        self.shells()
        self.supports(); self.constraints(); self.orphans(); self.masses()
        for l in m.get("loads", []):
            if l["type"] == "nodal":
                d = l["data"]
                f = [d["fx"], d.get("fz", d.get("fy")), d.get("my", d.get("mz"))] if ndm == 2 else [d[k] for k in ("fx","fy","fz","mx","my","mz")]
                self.nodal.append((int(d["nodeId"]), f))

    def shells(self): pass   # see shells.py

    def transf_tag(self, ez):
        self.tid += 1
        if self.ndm == 2: ops.geomTransf(self.transf, self.tid)
        else: ops.geomTransf(self.transf, self.tid, *map(float, ez))
        return self.tid

    def add_member(self, el):
        i, j, eid = int(el["nodeI"]), int(el["nodeJ"]), int(el["id"])
        E, nu = self.E[int(el["materialId"])], self.nu[int(el["materialId"])]; G = E/(2*(1+nu)); s = self.sec[int(el["sectionId"])]
        pi, pj = self.coords(i), self.coords(j); L = float(np.linalg.norm(pj-pi))
        loads = self.by_el.get(eid, []); A = s["a"]
        rhoA = 0.0
        if self.dens is not None:
            rhoA = self.dens.get(str(el["materialId"]), 0.0)*A/1000.0 + self.line.get(eid, 0.0)
        two = self.ndm == 2
        if two:
            ex = (pj-pi)/L; ey = np.array([-ex[1], ex[0]]); R = np.array([ex, ey]); ez = None
        else:
            ex, ey, ez = local_axes_3d(pi, pj, el); R = np.array([ex, ey, ez])
        truss = el["type"] == "truss"
        thermal = [l["data"] for l in loads if l["type"] == "thermal"]
        span = [l for l in loads if l["type"] != "thermal"]
        if truss and not span and not self.tab:
            e = self.new_ele(); mt = self.new_mat(E)
            if thermal:
                eps = sum(t.get("alpha", ALPHA_DEFAULT)*t["dtUniform"] for t in thermal)
                self.mat += 1; ops.uniaxialMaterial("InitStrainMaterial", self.mat, mt, -eps); mt = self.mat
            args = [e, i, j, float(A), mt]
            if rhoA: args += ["-rho", rhoA] + (["-cMass", 1] if self.cmass else [])
            args += ["-doRayleigh", 1]      # OpenSees leaves bars out of the damping unless told
            ops.element("corotTruss" if self.ct else "Truss", *args)
            self.seg[eid] = dict(kind="truss", eles=[e], L=L, R=R); return
        # releases as sets of local axes: 2D {'z'}; 3D {'x','y','z'}
        if truss: relI, relJ = ({"z"}, {"z"}) if two else ({"x","y","z"}, {"y","z"})
        elif two: relI, relJ = ({"z"} if el.get("hingeStart") else set()), ({"z"} if el.get("hingeEnd") else set())
        else:
            relI = {a for a, k in (("x","releaseTStart"),("y","releaseMyStart"),("z","releaseMzStart")) if el.get(k)}
            relJ = {a for a, k in (("x","releaseTEnd"),("y","releaseMyEnd"),("z","releaseMzEnd")) if el.get(k)}
        torsion = two or not ({"x"} & (relI | relJ))
        if not torsion and "x" in relI and "x" in relJ: relJ = relJ - {"x"}   # one release already frees the twist
        if truss: Iz = s.get("iz", 1e-4) or 1e-4; Iy = s.get("iy", 1e-4) or 1e-4
        else: Iz = s["iz"]; Iy = s.get("iy")
        J = s.get("j", 1e-4) or 1e-4
        Avy = s.get("asY") if two else s.get("asZ")       # for shear along local y (bending about z)
        Avz = None if two else s.get("asY")               # for shear along local z (bending about y)
        shear = (not truss) and (Avy is not None or Avz is not None)
        for node, rel in ((i, relI), (j, relJ)):
            if two:
                if "z" not in rel: self.rotdirs[node].append(np.array([1.0]))
            else:
                for a, v in (("y", ey), ("z", ez)):
                    if a not in rel: self.rotdirs[node].append(v)
                if torsion: self.rotdirs[node].append(ex)
        # OpenSees 3.8.0 ignores a 3D beam's own releases under -beamPoint loads (it reports PL/8 at a released end;
        # see findings), so a released 3D member with span loads always gets separate hinges
        native = (self.relmode == "native" and not shear and not thermal and torsion and self.transf == "Linear"
                  and (two or not span or not (relI | relJ)))
        ni, nj = i, j
        if not native:
            if relI: ni = self.hinge(i, relI, R)
            if relJ: nj = self.hinge(j, relJ, R)
        # stations
        split = shear or bool(thermal) or self.loadmode == "split" or any(l["data"].get("my") or l["data"].get("mz") for l in span if l["type"] == "pointOnElement" and two)
        nsub = 1 if truss else self.nsub          # a bar has no bending, so nothing to refine
        cuts = {k/nsub for k in range(nsub+1)}; pts = []   # pts: (xi, fx, fy, fz, mz)
        for l in sorted(span, key=lambda l: l["type"] != "pointOnElement"):     # given positions first, Gauss points around them
            d = l["data"]
            if l["type"] == "pointOnElement":
                if two: pts.append((d["a"]/L, d.get("px") or 0.0, d["p"], 0.0, d.get("my", d.get("mz")) or 0.0))
                else: pts.append((d["a"]/L, d.get("px", 0.0), d["py"], d["pz"], 0.0))
            else:
                a, b = d.get("a"), d.get("b"); a = 0.0 if a is None else a; b = L if b is None else b
                if two: q0, q1 = ((0, d["qI"], 0), (0, d["qJ"], 0)) if l["type"] == "distributed" else ((d["qI"], 0, 0), (d["qJ"], 0, 0))
                else: q0, q1 = (d.get("qXI", 0), d["qYI"], d["qZI"]), (d.get("qXJ", 0), d["qYJ"], d["qZJ"])
                # one Gauss rule per mesh piece, so refined meshes stay exact at their own nodes
                grid = sorted({a, b} | {k/nsub*L for k in range(1, nsub) if a < k/nsub*L < b})
                for u, v in zip(grid[:-1], grid[1:]):
                    # the rule whose points stay clearest of the stations already there: two nodes a hair apart
                    # would make OpenSees' own matrix singular to working precision
                    here = [c*L for c in cuts] + [p[0]*L for p in pts]
                    gap = lambda rule: min(abs((u+v)/2 + g*(v-u)/2 - h) for g, _ in rule for h in here)
                    for g, w in max(GAUSS, key=lambda rule: min(gap(rule), 0.02*L)):
                        x = (u+v)/2 + g*(v-u)/2; t = (x-a)/(b-a); W = w*(v-u)/2
                        q = [(1-t)*p + t*r for p, r in zip(q0, q1)]
                        pts.append((x/L, q[0]*W, q[1]*W, q[2]*W, 0.0))
        if split: cuts |= {p[0] for p in pts}
        xs = sorted(cuts); xs = [x for k, x in enumerate(xs) if k == 0 or x-xs[k-1] > 1e-12]
        nodes = [ni] + [self.new_node(pi + x*(pj-pi)) for x in xs[1:-1]] + [nj]
        if thermal:
            sect = self.thermal_section(E, G, A, Iy, Iz, J, thermal)
            self.tid += 1; integ = self.tid; ops.beamIntegration("Legendre", integ, sect, 3)
        eles = []; n = len(nodes)-1
        for k in range(n):
            e = self.new_ele(); T = self.transf_tag(ez); a, b = nodes[k], nodes[k+1]
            mass = (["-mass", rhoA] + (["-cMass"] if self.cmass else [])) if rhoA else []
            if thermal:
                ops.element("dispBeamColumn", e, a, b, T, integ, *mass)
            elif shear:
                big = 1e12
                if two: ops.element("ElasticTimoshenkoBeam", e, a, b, E, G, A, Iz, Avy or big, T, *mass)
                else: ops.element("ElasticTimoshenkoBeam", e, a, b, E, G, A, J, Iy, Iz, Avy or big, Avz or big, T, *mass)
            else:
                rel = []
                if native:
                    code = lambda ax: (1 if k == 0 and ax in relI else 0) + (2 if k == n-1 and ax in relJ else 0)
                    if two: rel = ["-release", code("z")] if code("z") else []
                    else: rel = (["-releasez", code("z")] if code("z") else []) + (["-releasey", code("y")] if code("y") else [])
                if two: ops.element("elasticBeamColumn", e, a, b, A, E, Iz, T, *mass, *rel)
                else: ops.element("elasticBeamColumn", e, a, b, A, E, G, J, Iy, Iz, T, *mass, *rel)
            eles.append(e)
        for x, fx, fy, fz, mz in pts:
            if split:
                k = min(range(len(xs)), key=lambda q: abs(xs[q]-x))
                f = R.T @ np.array([fx, fy] if two else [fx, fy, fz])
                self.nodal.append((nodes[k], list(f) + ([mz] if two else [0.0]*3)))
            else:
                k = min(int(np.searchsorted(xs, x, side="right"))-1, n-1); xl = (x-xs[k])/(xs[k+1]-xs[k])
                self.eleload.append((eles[k], (fy, xl, fx) if two else (fy, fz, xl, fx)))
        self.seg[eid] = dict(kind="frame", eles=eles, L=L, R=R, xs=xs, nodes=nodes, split=split)

    def thermal_section(self, E, G, A, Iy, Iz, J, thermal):
        self.mat += 1; tag = self.mat
        def fibre(y, z, a):
            eps = 0.0
            for t in thermal:
                al = t.get("alpha", ALPHA_DEFAULT)
                if self.ndm == 2:
                    h = t.get("depth") or math.sqrt(12*Iz/A); eps += al*(t["dtUniform"] - t["dtGradient"]*y/h)
                else:
                    hy = t.get("depthY") or math.sqrt(12*Iz/A); hz = t.get("depthZ") or math.sqrt(12*Iy/A)
                    eps += al*(t["dtUniform"] - t["dtGradientY"]*y/hy + t["dtGradientZ"]*z/hz)
            b = self.new_mat(E); self.mat += 1; ops.uniaxialMaterial("InitStrainMaterial", self.mat, b, -eps)
            return (y, z, a, self.mat)
        if self.ndm == 2:
            y = math.sqrt(Iz/A); fs = [fibre(y, 0, A/2), fibre(-y, 0, A/2)]; ops.section("Fiber", tag)
        else:
            y, z = math.sqrt(2*Iz/A), math.sqrt(2*Iy/A)
            fs = [fibre(y, 0, A/4), fibre(-y, 0, A/4), fibre(0, z, A/4), fibre(0, -z, A/4)]
            ops.section("Fiber", tag, "-GJ", G*J)
        for f in fs: ops.fiber(*map(float, f[:3]), f[3])
        return tag

    def hinge(self, node, rel, R):
        d = self.new_node(self.coords(node)); self.family[node].append(d); self.lagrange = True
        nt = self.ndm
        for k in range(nt): ops.equationConstraint(d, k+1, 1.0, node, k+1, -1.0)
        if self.ndm == 3:
            for a, v in zip("xyz", R):
                if a not in rel: self.rot_tie(d, node, v)
        return d

    def rot_tie(self, d, node, v):
        """v . (theta_d - theta_node) = 0. Each tie at one hinge constrains a different rotation of d."""
        used = self.used.setdefault(d, set())
        k = max((q for q in range(3) if q not in used), key=lambda q: abs(v[q])); used.add(k)
        args = [d, 4+k, float(v[k])]
        for q in range(3):
            if q != k and abs(v[q]) > 1e-15: args += [d, 4+q, float(v[q])]
        for q in range(3):
            if abs(v[q]) > 1e-15: args += [node, 4+q, float(-v[q])]
        ops.equationConstraint(*args)

    def add_connector(self, c):
        i, j = int(c["nodeI"]), int(c["nodeJ"]); e = self.new_ele()
        pi, pj = self.coords(i), self.coords(j); L = np.linalg.norm(pj-pi)
        g = lambda k: float(c.get(k) or 0.0)
        if self.ndm == 2:
            ks = [(1, g("kAxial")), (2, g("kShear")), (3, g("kMoment"))]
            ex = (pj-pi)/L if L > 1e-9 else np.array([1., 0]); x, yp = [ex[0], ex[1], 0], [-ex[1], ex[0], 0]
            if g("kMoment"): self.rotdirs[i].append(np.array([1.])); self.rotdirs[j].append(np.array([1.]))
        else:
            ks = [(1, g("kAxial")), (2, g("kShear")), (3, g("kShearZ")), (4, g("kMoment")), (5, g("kBendY")), (6, g("kBendZ"))]
            if L > 1e-9:       # a connector has its own rule, not a member's: y = X cross x (Y cross x when x is within 26 deg of X)
                ex = (pj-pi)/L; ey = unit(np.cross([1, 0, 0] if abs(ex[0]) < 0.9 else [0, 1, 0], ex)); ez = np.cross(ex, ey)
            else: ex, ey, ez = np.eye(3)
            x, yp = ex, ey
            for k, v in (("kMoment", ex), ("kBendY", ey), ("kBendZ", ez)):
                if g(k): self.rotdirs[i].append(v); self.rotdirs[j].append(v)
        ks = [(d, k) for d, k in ks if k]
        mats = [self.new_mat(k) for _, k in ks]; dirs = [d for d, _ in ks]
        if L > 1e-9: ops.element("twoNodeLink", e, i, j, "-mat", *mats, "-dir", *dirs, "-orient", *map(float, x), *map(float, yp), "-doRayleigh")
        else: ops.element("zeroLength", e, i, j, "-mat", *mats, "-dir", *dirs, "-orient", *map(float, x), *map(float, yp), "-doRayleigh", 1)
        self.conn = getattr(self, "conn", {}); self.conn[int(c["id"])] = e

    def supports(self):
        self.fixed = {n: [0]*self.ndf for n in self.xyz}; self.supnodes = []
        for s in self.m["supports"].values():
            n = int(s["nodeId"]); self.supnodes.append(n)
            normal = None
            if self.ndm == 2:
                t = s["type"]; fx = list(SUP2D.get(t, (0,0,0)))
                k = [s.get("kx"), s.get("ky"), s.get("kz")]; d = [s.get("dx"), s.get("dz", s.get("dy")), s.get("dry", s.get("drz"))]
                ang = s.get("angle") or 0.0
                if t == "inclinedRoller": normal = (math.sin(ang), math.cos(ang))   # documented: from z toward x (a spring's angle turns the other way)
                sprdir = (math.cos(ang), math.sin(ang)) if t == "spring" else (1.0, 0.0)
            else:
                fx = [int(bool(s[k])) for k in ("rx","ry","rz","rrx","rry","rrz")]
                k = [s.get(q) for q in ("kx","ky","kz","krx","kry","krz")]; d = [s.get(q) for q in ("dx","dy","dz","drx","dry","drz")]
                if s.get("isInclined"):
                    normal = unit([s.get("normalX") or 0, s.get("normalY") or 0, s.get("normalZ") or 0]); fx[:3] = [0,0,0]
                sprdir = None
            for q in range(self.ndf):
                if fx[q]:
                    if d[q]:
                        self.sps.append((n, q+1, float(d[q])))
                        if q >= self.ndm: self.rotdirs[n].append(np.array([1.0]) if self.ndm == 2 else np.eye(3)[q-3])
                    else: self.fixed[n][q] = 1
            if normal is not None: self.eqn([(n, q+1, normal[q]) for q in range(self.ndm)])
            ks = [(q+1, float(v)) for q, v in enumerate(k) if v]
            if ks:
                g = self.new_node(self.coords(n)); ops.fix(g, *[1]*self.ndf); self.family[n].append(g); e = self.new_ele()
                mats = [self.new_mat(v) for _, v in ks]
                orient = ["-orient", sprdir[0], sprdir[1], 0.0, -sprdir[1], sprdir[0], 0.0] if self.ndm == 2 else []
                dirs = [q if self.ndm == 3 or q < 3 else 6 for q, _ in ks]
                if self.ndm == 2: dirs = [{1: 1, 2: 2, 3: 3}[q] for q, _ in ks]
                ops.element("zeroLength", e, g, n, "-mat", *mats, "-dir", *dirs, *orient, "-doRayleigh", 1)
                for q, _ in ks:
                    if q > self.ndm: self.rotdirs[n].append(np.array([1.0]) if self.ndm == 2 else np.eye(3)[q-4])
        for n, f in self.fixed.items():
            for q in range(self.ndm, self.ndf):
                if f[q]: self.rotdirs[n].append(np.array([1.0]) if self.ndm == 2 else np.eye(3)[q-3])

    def constraints(self):
        self.mpnodes = set()
        for c in self.m.get("constraints", []):
            t = c["type"]; ndf = self.ndf
            if t in ("rigidLink", "eccentricConnection", "diaphragm"):
                a = int(c["masterNode"]); slaves = [int(c["slaveNode"])] if "slaveNode" in c else [int(q) for q in c["slaveNodes"]]
                for b in slaves:
                    self.mpnodes |= {a, b}
                    if t == "eccentricConnection":
                        off = [c.get("offsetX", 0), c.get("offsetY", 0)] + ([c.get("offsetZ", 0)] if self.ndm == 3 else [])
                    else: off = self.coords(b)-self.coords(a)
                    if t == "diaphragm" and self.ndm == 3:      # rigid in its own plane only: no term from an offset out of it
                        off = np.array(off, float); off[{"XY": 2, "XZ": 1, "YZ": 0}[c.get("plane", "XY")]] = 0.0
                    if self.ndm == 2:
                        rows = [[(b,1,1),(a,1,-1),(a,3,off[1])], [(b,2,1),(a,2,-1),(a,3,-off[0])], [(b,3,1),(a,3,-1)]]
                    else:
                        x, y, z = off
                        rows = [[(b,1,1),(a,1,-1),(a,5,-z),(a,6,y)], [(b,2,1),(a,2,-1),(a,4,z),(a,6,-x)], [(b,3,1),(a,3,-1),(a,4,-y),(a,5,x)],
                                [(b,4,1),(a,4,-1)], [(b,5,1),(a,5,-1)], [(b,6,1),(a,6,-1)]]
                    if t == "diaphragm":
                        pl = c.get("plane", "XY")
                        keep = range(3) if self.ndm == 2 else {"XY": (0,1,5), "XZ": (0,2,4), "YZ": (1,2,3)}[pl]
                    elif t == "eccentricConnection":
                        r = c.get("releases") or []; keep = [q for q in range(ndf) if not (q < len(r) and r[q])]
                    else: keep = c.get("dofs") or range(3)
                    for q in keep:
                        self.eqn(rows[q])
                        if q >= self.ndm:
                            v = np.array([1.0]) if self.ndm == 2 else np.eye(3)[q-3]; self.rotdirs[b].append(v); self.rotdirs[a].append(v)
                    if any(q < self.ndm for q in keep) and np.linalg.norm(off) > 0:
                        for v in ([np.array([1.0])] if self.ndm == 2 else np.eye(3)): self.rotdirs[a].append(v)
            elif t == "equalDOF":
                a, b = int(c["masterNode"]), int(c["slaveNode"]); self.mpnodes |= {a, b}
                for q in c["dofs"]:
                    self.eqn([(b, q+1, 1), (a, q+1, -1)])
                    if q >= self.ndm:
                        v = np.array([1.0]) if self.ndm == 2 else np.eye(3)[q-3]; self.rotdirs[b].append(v); self.rotdirs[a].append(v)
            elif t == "linearMPC":
                self.eqn([(int(q["nodeId"]), q["dof"]+1, q["coefficient"]) for q in c["terms"]]); self.mpnodes |= {int(q["nodeId"]) for q in c["terms"]}

    def orphans(self):
        """Rotations that nothing stiffens (all members pinned) are held; no load reaches them."""
        for n in self.xyz:
            if self.ndm == 2:
                if not self.rotdirs[n]: self.fixed[n][2] = 1
                continue
            A = np.array(self.rotdirs[n]) if self.rotdirs[n] else np.zeros((1, 3))
            _, sv, Vt = np.linalg.svd(A, full_matrices=True); rank = int((sv > 1e-9).sum())
            if rank == 0: self.fixed[n][3:] = [1, 1, 1]
            elif rank < 3:
                g = self.new_node(self.coords(n)); ops.fix(g, *[1]*6)
                for v in Vt[rank:]:
                    e = self.new_ele(); w = unit(np.cross(v, [1, 0, 0] if abs(v[0]) < 0.8 else [0, 1, 0]))
                    ops.element("zeroLength", e, g, n, "-mat", self.new_mat(1e4), "-dir", 4, "-orient", *map(float, v), *map(float, w), "-doRayleigh", 1)
        for n, f in self.fixed.items():
            if any(f): ops.fix(n, *f)

    def masses(self):
        for x in self.m.get("masses", {}).get("nodal", []):
            q = lambda k: x[k] if x.get(k) is not None else x.get("mass", 0.0)
            if self.ndm == 2: ops.mass(int(x["nodeId"]), q("massX"), q("massZ"), x.get("iy", 0.0))
            else: ops.mass(int(x["nodeId"]), q("massX"), q("massY"), q("massZ"), x.get("ixx", 0.0), x.get("iyy", 0.0), x.get("izz", 0.0))

    # -- loading and solving
    def apply_loads(self, factor=1.0, ts=("Linear",)):
        self.ts = getattr(self, "ts", 0)+1
        ops.timeSeries(ts[0], self.ts, *ts[1:]); ops.pattern("Plain", self.ts, self.ts)
        for n, f in self.nodal: ops.load(n, *[float(v)*factor for v in f])
        for e, a in self.eleload:
            if self.ndm == 2: ops.eleLoad("-ele", e, "-type", "-beamPoint", a[0]*factor, a[1], a[2]*factor)
            else: ops.eleLoad("-ele", e, "-type", "-beamPoint", a[0]*factor, a[1]*factor, a[2], a[3]*factor)
        for n, q, v in self.sps: ops.sp(n, q, v*factor)

    def handler(self): ops.constraints("Lagrange" if self.lagrange else "Transformation")
    def system(self):
        n = len(ops.getNodeTags())*self.ndf
        ops.system("FullGeneral" if n < 700 else "UmfPack")

    def solve_linear(self):
        self.apply_loads(); self.handler(); ops.numberer("Plain" if self.lagrange else "RCM"); self.system()
        ops.algorithm("Linear"); ops.integrator("LoadControl", 1.0); ops.analysis("Static")
        if ops.analyze(1) != 0: raise RuntimeError("OpenSees: analysis failed")
        ops.reactions(); return self.results()

    def condition(self):
        """Condition number of the assembled matrix after scaling it to a unit diagonal (call after a FullGeneral solve)."""
        n = ops.systemSize(); K = np.array(ops.printA("-ret")).reshape(n, n)
        d = np.sqrt(np.abs(np.diag(K))); d[d == 0] = 1.0
        return float(np.linalg.cond(K/d[:, None]/d[None, :]))

    def solve_nonlinear(self, steps=10, tol=1e-9, maxit=50, algo="Newton"):
        self.apply_loads(); self.handler(); ops.numberer("Plain" if self.lagrange else "RCM"); self.system()
        ops.test("NormDispIncr", tol, maxit, 0); ops.algorithm(algo); ops.integrator("LoadControl", 1.0/steps); ops.analysis("Static")
        for k in range(steps):
            if ops.analyze(1) != 0: raise RuntimeError(f"OpenSees: no convergence at step {k+1}/{steps}")
        ops.reactions(); return self.results()

    # -- results in the engine's sign conventions
    def member_forces(self, eid):
        s = self.seg[eid]
        if s["kind"] == "truss":
            N = ops.eleResponse(s["eles"][0], "axialForce")[0]; return dict(nStart=N, nEnd=N)
        if self.transf in ("Linear", "Corotational"):      # corotational: both programs give forces along the displaced chord
            a, b = ops.eleResponse(s["eles"][0], "localForce"), ops.eleResponse(s["eles"][-1], "localForce")
        else:
            # second-order: OpenSees' local shear is square to the displaced chord; the engine's is square to the
            # member's original axis. The global end forces turned into the original axes are the same thing for both.
            def turn(e):
                g = np.array(ops.eleResponse(e, "globalForce")); R = s["R"]; n = self.ndm
                return np.concatenate([R@g[0:2], g[2:3], R@g[3:5], g[5:6]]) if n == 2 else np.concatenate([R@g[3*k:3*k+3] for k in range(4)])
            a, b = turn(s["eles"][0]), turn(s["eles"][-1])
        if self.ndm == 2:
            return dict(nStart=-a[0], nEnd=b[3], vStart=a[1], vEnd=-b[4], mStart=a[2], mEnd=-b[5])
        return dict(nStart=-a[0], nEnd=b[6], vyStart=a[1], vyEnd=-b[7], vzStart=a[2], vzEnd=-b[8], mxStart=a[3], mxEnd=-b[9],
                    myStart=a[4], myEnd=-b[10], mzStart=a[5], mzEnd=-b[11])
    def results(self):
        disp = {n: list(ops.nodeDisp(n)) for n in self.xyz}
        reac = {}
        for n in set(self.supnodes): reac[n] = list(np.sum([ops.nodeReaction(k) for k in self.family[n]], axis=0))
        return dict(disp=disp, reac=reac, forces={e: self.member_forces(e) for e in self.seg})

def engine_results(r, ndm):
    """The engine's linear result in the same shape."""
    if ndm == 2:
        disp = {d["nodeId"]: [d["ux"], d["uz"], d["ry"]] for d in r["displacements"]}
        reac = {d["nodeId"]: [d["rx"], d["rz"], d["my"]] for d in r["reactions"]}
        keys = ("nStart","nEnd","vStart","vEnd","mStart","mEnd")
    else:
        disp = {d["nodeId"]: [d[k] for k in ("ux","uy","uz","rx","ry","rz")] for d in r["displacements"]}
        reac = {d["nodeId"]: [d[k] for k in ("fx","fy","fz","mx","my","mz")] for d in r["reactions"]}
        keys = ("nStart","nEnd","vyStart","vyEnd","vzStart","vzEnd","mxStart","mxEnd","myStart","myEnd","mzStart","mzEnd")
    return dict(disp=disp, reac=reac, forces={f["elementId"]: {k: f[k] for k in keys} for f in r["elementForces"]})
