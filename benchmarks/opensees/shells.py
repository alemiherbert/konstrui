"""Shell structures for both programs. The engine's four shell elements are run on the same mesh as their OpenSees partners:

  quads         4 nodes, MITC4 with enhanced membrane    ShellMITC4 and ShellDKGQ
  plates        3 nodes, DKT + constant-strain membrane  ShellDKGT
  quad9s        9 nodes, MITC9                           ShellMITC9
  curvedShells  4 nodes, curved (degenerated solid)      ShellMITC4

Pressure and edge loads go to OpenSees as nodal forces, worked out here from the shape functions."""
import math, numpy as np
import openseespy.opensees as ops
import opsmodel
from cases_linear import model3

PARTNER = {"quads": ("ShellMITC4", "ShellDKGQ"), "plates": ("ShellDKGT",), "quad9s": ("ShellMITC9",), "curvedShells": ("ShellMITC4",)}
LOADKEY = {"quads": "quad", "plates": "", "quad9s": "quad9", "curvedShells": "curvedShell"}

def nodal_share(P, kind):
    """integral of each shape function times the area normal, over the element"""
    P = np.array(P, float); n = len(P)
    if n == 3: return np.array([np.cross(P[1]-P[0], P[2]-P[0])/6]*3)
    g = [(-1/3**.5, 1), (1/3**.5, 1)] if n == 4 else [(-.6**.5, 5/9), (0, 8/9), (.6**.5, 5/9)]; out = np.zeros((n, 3))
    for x, a in g:
        for y, b in g: N, dx, dy = shape(n, x, y); out += np.outer(N, np.cross(dx@P, dy@P))*a*b
    return out
def shape(n, x, y):
    if n == 4: c = [(-1,-1),(1,-1),(1,1),(-1,1)]; return np.array([(1+a*x)*(1+b*y)/4 for a, b in c]), np.array([a*(1+b*y)/4 for a, b in c]), np.array([(1+a*x)*b/4 for a, b in c])
    f = lambda s: (s*(s-1)/2, 1-s*s, s*(s+1)/2); d = lambda s: (s-.5, -2*s, s+.5); c = [(0,0),(2,0),(2,2),(0,2),(1,0),(2,1),(1,2),(0,1),(1,1)]
    return np.array([f(x)[i]*f(y)[j] for i, j in c]), np.array([d(x)[i]*f(y)[j] for i, j in c]), np.array([f(x)[i]*d(y)[j] for i, j in c])

def panel(kind, nx, ny, X, sup, E, nu, t, pressure=0.0, point=(), edge=None, thermal=None, flip=False, weight=None, close=False):
    """nx by ny elements over the unit square mapped by X(a, b). sup(a, b, xyz) -> "111000" or None. edge: (side, qn, qt), side "right" (a=1) or "top" (b=1).
    close=True joins a=1 to a=0. Returns the engine model and the node number at (a, b)."""
    q = 2 if kind == "quad9s" else 1; NX, NY = nx*q, ny*q; col = NX if close else NX+1; tag = lambda i, j: 1+(i % NX if close else i)+j*col
    N = {tag(i, j): tuple(map(float, X(i/NX, j/NY))) for j in range(NY+1) for i in range(col)}; S = {}
    for j in range(NY+1):
        for i in range(col):
            s = sup(i/NX, j/NY, N[tag(i, j)])
            if s: S[tag(i, j)] = s
    m = model3(N, [], S, []); m["materials"] = {"1": dict(id=1, e=E, nu=nu)}; m[kind] = {}; m["loads"] = []; e = 0; load = LOADKEY[kind]
    k = lambda s: load+s if load else s[0].lower()+s[1:]
    for j in range(ny):
        for i in range(nx):
            I, J = i*q, j*q; c = [tag(I, J), tag(I+q, J), tag(I+q, J+q), tag(I, J+q)]
            if q == 2: L = [c+[tag(I+1, J), tag(I+2, J+1), tag(I+1, J+2), tag(I, J+1), tag(I+1, J+1)]]
            elif kind == "plates": L = [[c[0], c[1], c[2]], [c[0], c[2], c[3]]] if (i+j) % 2 == 0 or not flip else [[c[0], c[1], c[3]], [c[1], c[2], c[3]]]
            else: L = [c]
            for n in L:
                e += 1; m[kind][str(e)] = dict(id=e, nodes=n, materialId=1, thickness=t)
                if pressure: m["loads"].append(dict(type=k("Pressure"), data=dict(elementId=e, pressure=pressure)))
                if thermal: m["loads"].append(dict(type="plateThermal" if kind == "plates" else k("Thermal"), data=dict(elementId=e, dtUniform=thermal[0], dtGradient=thermal[1], alpha=thermal[2])))
                if weight and kind != "plates": m["loads"].append(dict(type=k("SelfWeight"), data=dict(elementId=e, density=weight, gz=-9.81)))
                if edge and kind != "plates" and ((edge[0] == "right" and i == nx-1) or (edge[0] == "top" and j == ny-1)):
                    m["loads"].append(dict(type=k("Edge"), data=dict(elementId=e, edge=1 if edge[0] == "right" else 2, qn=edge[1], qt=edge[2])))
            if edge and kind == "plates" and ((edge[0] == "right" and i == nx-1) or (edge[0] == "top" and j == ny-1)):      # triangles take no edge load: nodal forces
                a, b = (c[1], c[2]) if edge[0] == "right" else (c[2], c[3]); v = np.array(N[b])-np.array(N[a]); nrm = np.cross(np.array(N[c[1]])-np.array(N[c[0]]), np.array(N[c[3]])-np.array(N[c[0]])); o = np.cross(v, nrm/np.linalg.norm(nrm))
                for z in (a, b): f = (edge[1]*o+edge[2]*v)/2; m["loads"].append(dict(type="nodal", data=dict(nodeId=z, fx=f[0], fy=f[1], fz=f[2], mx=0.0, my=0.0, mz=0.0)))
    at = lambda a, b: tag(round(a*NX), round(b*NY))
    for (a, b), f in point: m["loads"].append(dict(type="nodal", data=dict(nodeId=at(a, b), fx=f[0], fy=f[1], fz=f[2], mx=0.0, my=0.0, mz=0.0)))
    return m, at

class ShellModel(opsmodel.OpsModel):
    """An OpsModel with shells; `partner` picks the OpenSees element for the four-node ones"""
    partner = None
    def shells(self):
        m = self.m; self.shell = {}; X = {n: np.array(c) for n, c in self.xyz.items()}; pick = {}
        area = {int(a["elementId"]): a["massPerArea"] for a in m.get("masses", {}).get("area", [])}; tags = {}
        for kind in PARTNER:
            for el in m.get(kind, {}).values():
                rho = ((self.dens or {}).get(str(el["materialId"]), 0.0)/1000.0) + area.get(el["id"], 0.0)/el["thickness"]
                key = (el["materialId"], el["thickness"], rho)
                if key not in tags: tags[key] = 5000+len(tags); ops.section("ElasticMembranePlateSection", tags[key], self.E[el["materialId"]], self.nu[el["materialId"]], el["thickness"], rho)
                name = self.partner if self.partner and kind in ("quads", "curvedShells") else PARTNER[kind][0]; e = self.new_ele(); ops.element(name, e, *el["nodes"], tags[key]); self.shell[kind, el["id"]] = e; pick[kind, el["id"]] = el
                for n in el["nodes"]: self.rotdirs[n] += list(np.eye(3))
        kinds = {LOADKEY[k]+s if LOADKEY[k] else s[0].lower()+s[1:]: (k, s) for k in PARTNER for s in ("Pressure", "SelfWeight", "Edge")}
        for l in m.get("loads", []):
            if l["type"] not in kinds: continue
            kind, what = kinds[l["type"]]; d = l["data"]; el = pick[kind, d["elementId"]]; P = np.array([X[n] for n in el["nodes"]])
            if what == "Edge":
                a, b = d["edge"], (d["edge"]+1) % 4; ez = np.cross(P[2]-P[0], P[3]-P[1]); v = P[b]-P[a]; o = np.cross(v, ez/np.linalg.norm(ez)); o *= np.linalg.norm(v)/np.linalg.norm(o); q = d.get("qn", 0)*o+d.get("qt", 0)*v
                F = {el["nodes"][a]: q/2, el["nodes"][b]: q/2} if len(P) == 4 else {el["nodes"][a]: q/6, el["nodes"][b]: q/6, el["nodes"][4+a]: q*2/3}
            else:
                S = nodal_share(P, kind)
                if what == "SelfWeight": g = np.array([d.get(k, 0.0) for k in ("gx","gy","gz")])*d["density"]/1000*el["thickness"]; S = np.array([np.linalg.norm(s)*g for s in S])
                else: S = S*d["pressure"]
                F = dict(zip(el["nodes"], S))
            for n, f in F.items(): self.nodal.append((n, [*f, 0, 0, 0]))
    def shell_forces(self):
        """mean over the integration points: membrane stress s = n/t, bending moments, transverse shears"""
        out = {}
        for (kind, i), e in self.shell.items():
            s = np.array(ops.eleResponse(e, "stresses")); out[kind, i] = s[:72].reshape(-1, 8).mean(axis=0)          # OpenSees gives 12 unused zeros more for nine-node shells
        return out
