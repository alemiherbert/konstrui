"""Hand-picked linear frames and trusses, 2D and 3D: one feature or one awkward situation per case."""
import math
S = {"A": dict(a=0.01, iy=8e-5, iz=2.5e-5, j=1.2e-6), "B": dict(a=0.02, iy=5e-4, iz=1.5e-4, j=9e-6), "C": dict(a=0.09, iy=6.75e-4, iz=6.75e-4, j=1.14e-3),
     "brace": dict(a=0.002, iy=1e-7, iz=1e-7, j=2e-7)}

def model3(nodes, members, supports, loads, secs=None, e=200000.0, nu=0.3, **extra):
    secs = secs or S; ids = {k: i+1 for i, k in enumerate(secs)}
    m = dict(nodes={str(i): dict(id=i, x=x, y=y, z=z) for i, (x, y, z) in nodes.items()},
             materials={"1": dict(id=1, e=e, nu=nu), "2": dict(id=2, e=30000.0, nu=0.2)},
             sections={str(ids[k]): dict(id=ids[k], **v) for k, v in secs.items()}, elements={}, supports={}, loads=loads)
    for i, (a, b, s, *o) in enumerate(members, 1):
        o = dict(o[0]) if o else {}
        m["elements"][str(i)] = dict(id=i, type=o.pop("type", "frame"), nodeI=a, nodeJ=b, materialId=o.pop("mat", 1), sectionId=ids[s], **o)
    for n, r in supports.items():
        o = {}
        if isinstance(r, tuple): r, o = r
        m["supports"][str(n)] = dict(nodeId=n, **dict(zip(("rx","ry","rz","rrx","rry","rrz"), [c == "1" for c in r])), **o)
    m.update(extra); return m

def model2(nodes, members, supports, loads, secs=None, e=200000.0, nu=0.3, **extra):
    secs = secs or {k: dict(a=v["a"], iz=v["iy"]) for k, v in S.items()}; ids = {k: i+1 for i, k in enumerate(secs)}
    m = dict(nodes={str(i): dict(id=i, x=x, z=z) for i, (x, z) in nodes.items()},
             materials={"1": dict(id=1, e=e, nu=nu), "2": dict(id=2, e=30000.0, nu=0.2)},
             sections={str(ids[k]): dict(id=ids[k], **v) for k, v in secs.items()}, elements={}, supports={}, loads=loads)
    for i, (a, b, s, *o) in enumerate(members, 1):
        o = dict(o[0]) if o else {}
        m["elements"][str(i)] = dict(id=i, type=o.pop("type", "frame"), nodeI=a, nodeJ=b, materialId=o.pop("mat", 1), sectionId=ids[s], **o)
    for i, (n, r) in enumerate(supports.items(), 1):
        o = {}
        if isinstance(r, tuple): r, o = r
        m["supports"][str(i)] = dict(id=i, nodeId=n, type=r, **o)
    m.update(extra); return m

def nodal(n, *f): return dict(type="nodal", data=dict(nodeId=n, **dict(zip(("fx","fy","fz","mx","my","mz"), list(f)+[0.0]*(6-len(f))))))
def nodal2(n, fx=0.0, fz=0.0, my=0.0): return dict(type="nodal", data=dict(nodeId=n, fx=fx, fz=fz, my=my))
def udl(e, qy=0.0, qz=0.0, qx=None, a=None, b=None, qy2=None, qz2=None):
    d = dict(elementId=e, qYI=qy, qYJ=qy if qy2 is None else qy2, qZI=qz, qZJ=qz if qz2 is None else qz2)
    if qx: d["qXI"], d["qXJ"] = qx
    if a is not None: d["a"] = a
    if b is not None: d["b"] = b
    return dict(type="distributed", data=d)
def pt(e, a, py=0.0, pz=0.0, px=0.0): return dict(type="pointOnElement", data=dict(elementId=e, a=a, px=px, py=py, pz=pz))
def th(e, u=0.0, gy=0.0, gz=0.0, **o): return dict(type="thermal", data=dict(elementId=e, dtUniform=u, dtGradientY=gy, dtGradientZ=gz, **o))
def udl2(e, q, q2=None, a=None, b=None):
    d = dict(elementId=e, qI=q, qJ=q if q2 is None else q2)
    if a is not None: d["a"] = a
    if b is not None: d["b"] = b
    return dict(type="distributed", data=d)
def ax2(e, q, q2=None, a=None, b=None): r = udl2(e, q, q2, a, b); r["type"] = "axialDistributed"; return r
def pt2(e, a, p, px=None, my=None):
    d = dict(elementId=e, a=a, p=p)
    if px is not None: d["px"] = px
    if my is not None: d["my"] = my
    return dict(type="pointOnElement", data=d)
def th2(e, u=0.0, g=0.0, **o): return dict(type="thermal", data=dict(elementId=e, dtUniform=u, dtGradient=g, **o))

def building(nx, ny, nz, bx=6.0, by=5.0, h=3.5, braces=True, q=-20.0, w=8.0, col="C", beam="B", pin_beams=False):
    nid = lambda i, j, k: 1 + i + (nx+1)*(j + (ny+1)*k)
    nodes = {nid(i,j,k): (i*bx, j*by, k*h) for k in range(nz+1) for j in range(ny+1) for i in range(nx+1)}
    mem, loads = [], []
    for k in range(nz):
        for j in range(ny+1):
            for i in range(nx+1): mem.append((nid(i,j,k), nid(i,j,k+1), col, dict(mat=2)))
    rel = dict(releaseMyStart=True, releaseMyEnd=True) if pin_beams else {}
    for k in range(1, nz+1):
        for j in range(ny+1):
            for i in range(nx): mem.append((nid(i,j,k), nid(i+1,j,k), beam)); loads.append(udl(len(mem), qz=q))
        for j in range(ny):
            for i in range(nx+1): mem.append((nid(i,j,k), nid(i,j+1,k), beam, rel)); loads.append(udl(len(mem), qz=q/2))
        for j in range(ny+1): loads.append(nodal(nid(0,j,k), w*k, 0.3*w*k))
    if braces:
        for k in range(nz): mem.append((nid(0,0,k), nid(1,0,k+1), "brace", dict(type="truss"))); mem.append((nid(1,0,k), nid(0,0,k+1), "brace", dict(type="truss")))
    return model3(nodes, mem, {nid(i,j,0): "111111" for i in range(nx+1) for j in range(ny+1)}, loads)

def cases3():
    F, P = "111111", "111000"; c = {}
    c["cantilever, tip forces and moments in all six directions"] = model3({1:(0,0,0), 2:(4,0,0)}, [(1,2,"A")], {1:F}, [nodal(2, 5, -7, -10, 2, 3, -4)])
    c["skew cantilever in space"] = model3({1:(0,0,0), 2:(3,2,2.5)}, [(1,2,"B")], {1:F}, [nodal(2, 5, -7, -10, 2, 3, -4)])
    for r in (30.0, -75.0, 90.0): c[f"skew member rolled {r:g} degrees"] = model3({1:(1,-1,0), 2:(3,2,2.5)}, [(1,2,"B", dict(rollAngle=r))], {1:F}, [nodal(2, 5, -7, -10, 2, 3, -4), udl(1, 3, -6)])
    c["member with a stated local y direction"] = model3({1:(0,0,0), 2:(3,2,2.5)}, [(1,2,"B", dict(localYx=0.2, localYy=-0.4, localYz=1.0))], {1:F}, [nodal(2, 5, -7, -10), udl(1, 3, -6)])
    c["vertical and almost vertical columns"] = model3({1:(0,0,0), 2:(0,0,3), 3:(2,0,0), 4:(2.1,0.05,3), 5:(4,0,3), 6:(4.05,0.08,0)}, [(1,2,"B"),(3,4,"B"),(5,6,"B"),(2,4,"A"),(4,5,"A")], {1:F, 3:F, 6:F}, [nodal(2, 10, 6, -50), nodal(4, 0, 9, -80), udl(1, 2, 3), udl(2, 2, 3), udl(3, 2, 3)])
    c["every member load at once, fixed-fixed skew beam"] = model3({1:(0,0,0), 2:(3,2,2.5), 3:(6,1,3)}, [(1,2,"A"),(2,3,"B")], {1:F, 3:F}, [udl(1, 3, -6, qy2=-2, qz2=-9, qx=(1,4)), udl(2, 0, -12, a=0.7, b=2.1, qz2=-3, qy2=5), pt(1, 1.1, 4, -8, 6), pt(2, 2.4, -3, -5, -2)])
    c["pinned-end beam in a frame"] = model3({1:(0,0,0),2:(0,0,4),3:(6,0,4),4:(6,0,0)}, [(1,2,"C"),(2,3,"B",dict(releaseMyStart=True,releaseMyEnd=True)),(3,4,"C")], {1:F,4:F}, [udl(2, 1, -20), nodal(2, 15, 5)])
    c["one release about y, one about z, torsion released"] = model3({1:(0,0,0),2:(1,1,4),3:(6,0,5),4:(7,2,0)}, [(1,2,"C"),(2,3,"B",dict(releaseMyStart=True,releaseMzEnd=True,releaseTStart=True)),(3,4,"C",dict(releaseMyStart=True))], {1:F,4:F}, [udl(2, 4, -20, qz2=-5), pt(3, 1.5, 6, 3), nodal(2, 15, 5, 0, 1, 2, 3)])
    c["cantilever with shear flexibility, point loads"] = model3({1:(0,0,0),2:(1.5,0.5,0.3)}, [(1,2,"S")], {1:F}, [nodal(2, 5, -7, -10, 2, 3, -4), pt(1, 0.6, 9, -12), udl(1, 5, 8)], secs={"S": dict(a=0.03, iy=6e-4, iz=1.5e-4, j=9e-6, asY=0.008, asZ=0.02)})
    c["deep beams with shear flexibility, one end pinned"] = model3({1:(0,0,0),2:(2,0,0),3:(4,0,0)}, [(1,2,"S",dict(releaseMyStart=True)),(2,3,"S",dict(releaseMzEnd=True))], {1:F,3:F}, [udl(1, 30, -100, qz2=-40), pt(2, 0.5, 20, -60)], secs={"S": dict(a=0.18, iy=5.4e-3, iz=1.35e-3, j=3.7e-3, asY=0.15, asZ=0.15)})
    c["only one shear area given"] = model3({1:(0,0,0),2:(2,0,0)}, [(1,2,"S")], {1:F}, [nodal(2, 0, 10, 10)], secs={"S": dict(a=0.18, iy=5.4e-3, iz=1.35e-3, j=3.7e-3, asY=0.05)})
    c["springs in every direction"] = model3({1:(0,0,0),2:(5,0,0),3:(5,4,0)}, [(1,2,"B"),(2,3,"A")], {1:("000000",dict(kx=1e4,ky=2e4,kz=5e3,krx=100.0,kry=800.0,krz=300.0)), 3:("001000",dict(kx=50.0,ky=3e3))}, [udl(1, 2, -10), nodal(2, 3, 4, -20)])
    c["settlement and support rotation"] = model3({1:(0,0,0),2:(5,0,0),3:(9,3,0)}, [(1,2,"B"),(2,3,"A")], {1:(F,dict(dz=-0.012,dry=0.002)), 2:("011000",dict(dz=0.004)), 3:(F,dict(dx=0.003,drz=-0.001))}, [udl(1, 0, -10)])
    c["settlement at a pinned member end"] = model3({1:(0,0,0),2:(5,0,0),3:(9,0,0)}, [(1,2,"B",dict(releaseMyEnd=True)),(2,3,"A")], {1:F, 2:("011000",dict(dz=-0.02)), 3:F}, [])
    c["inclined roller in space"] = model3({1:(0,0,0),2:(5,1,0.5)}, [(1,2,"B")], {1:F, 2:("000000",dict(isInclined=True,normalX=0.3,normalY=-0.5,normalZ=1.0))}, [udl(1, 3, -10), nodal(2, 7)])
    c["uniform temperature and gradients, restrained"] = model3({1:(0,0,0),2:(4,1,1),3:(8,0,0)}, [(1,2,"B"),(2,3,"A")], {1:F,3:F}, [th(1, 30, 12, -8, alpha=1.1e-5, depthY=0.2, depthZ=0.4), th(2, -15, 5, 20, alpha=1.1e-5, depthY=0.15, depthZ=0.3)])
    c["temperature with a pinned end"] = model3({1:(0,0,0),2:(4,0,0),3:(8,0,0)}, [(1,2,"B",dict(releaseMyStart=True)),(2,3,"A",dict(releaseMzEnd=True))], {1:F,3:F}, [th(1, 30, 12, -8, alpha=1.1e-5, depthY=0.2, depthZ=0.4), th(2, -15, 5, 20, alpha=1.1e-5, depthY=0.15, depthZ=0.3)])
    c["temperature with the default coefficient and depth"] = model3({1:(0,0,0),2:(4,0,0),3:(8,0,0)}, [(1,2,"B"),(2,3,"A")], {1:F,3:P}, [th(1, 30, 12, -8), th(2, -15, 5, 20)])
    c["space truss, 6 bars, one heated"] = model3({1:(0,0,0),2:(4,0,0),3:(2,3.5,0),4:(2,1.2,3)}, [(1,4,"brace",dict(type="truss")),(2,4,"brace",dict(type="truss")),(3,4,"brace",dict(type="truss")),(1,2,"brace",dict(type="truss")),(2,3,"brace",dict(type="truss")),(1,3,"brace",dict(type="truss"))], {1:P,2:P,3:P}, [nodal(4, 10, -6, -40), th(2, 25)])
    c["truss bars with loads along them"] = model3({1:(0,0,0),2:(4,0,0),3:(2,3.5,0),4:(2,1.2,3)}, [(1,4,"brace",dict(type="truss")),(2,4,"brace",dict(type="truss")),(3,4,"brace",dict(type="truss"))], {1:P,2:P,3:P}, [udl(1, 1, -2), pt(2, 1.0, 2, -3, 1), nodal(4, 1, 1, -5)])
    c["very short member between long ones"] = model3({1:(0,0,0),2:(5,0,0),3:(5.02,0,0),4:(10,1,0)}, [(1,2,"A"),(2,3,"B"),(3,4,"A")], {1:F,4:F}, [udl(1, 1, -10), udl(3, 1, -10), nodal(3, 3, 4, -9)])
    c["stiffness mixed over six orders of magnitude"] = model3({1:(0,0,0),2:(5,0,0),3:(10,0,0),4:(5,4,0)}, [(1,2,"thin"),(2,3,"fat"),(2,4,"thin")], {1:F,3:F,4:F}, [udl(1, 0.1, -0.2), udl(2, 1, -10), nodal(2, 3, 4, -9)], secs={"thin": dict(a=1e-4, iy=1e-9, iz=2e-9, j=2e-9), "fat": dict(a=0.3, iy=2e-3, iz=4e-3, j=5e-3)})
    c["building, 3 x 2 bays, 4 storeys, braced"] = building(3, 2, 4)
    c["building, 5 x 4 bays, 10 storeys, pinned cross beams"] = building(5, 4, 10, pin_beams=True)
    return c

def cases2():
    c = {}
    c["cantilever with every load"] = model2({1:(0,0),2:(4,0)}, [(1,2,"A")], {1:"fixed"}, [nodal2(2, 5, -10, 3), udl2(1, -8, -3), ax2(1, 2, 5), pt2(1, 1.3, -6, 4, 2.5), udl2(1, 5, 9, 0.5, 2.0), ax2(1, -3, 1, 1.0, 3.0)])
    c["portal frame, inclined rafters"] = model2({1:(0,0),2:(0,5),3:(6,7),4:(12,5),5:(12,0)}, [(1,2,"B"),(2,3,"A"),(3,4,"A"),(4,5,"B")], {1:"fixed",5:"pinned"}, [udl2(2, -10), udl2(3, -10), nodal2(2, 20), ax2(2, -3), pt2(4, 2, 8)])
    c["continuous beam with settlement and hinges"] = model2({1:(0,0),2:(6,0),3:(12,0),4:(18,0)}, [(1,2,"B"),(2,3,"B",dict(hingeEnd=True)),(3,4,"B")], {1:"fixed",2:("rollerX",dict(dz=-0.01)),3:"rollerX",4:("fixed",dict(dry=0.002))}, [udl2(1, -12), udl2(2, -20, -5), pt2(3, 2.0, -30)])
    c["roller on a 25 degree slope"] = model2({1:(0,0),2:(5,1)}, [(1,2,"B")], {1:"fixed",2:("inclinedRoller",dict(angle=math.radians(25)))}, [udl2(1, -12), nodal2(2, 9)])
    c["springs turned 35 degrees and a rotational spring"] = model2({1:(0,0),2:(5,0)}, [(1,2,"B")], {1:("spring",dict(kx=3e3,ky=8e3,kz=2e3,angle=math.radians(35))),2:("spring",dict(kx=1e3,ky=9e3))}, [udl2(1, -12), nodal2(2, 9)])
    c["pinned support with a rotational spring"] = model2({1:(0,0),2:(5,0),3:(9,0)}, [(1,2,"B"),(2,3,"A")], {1:("pinned",dict(kz=1500.0)),3:"rollerX"}, [udl2(1, -12)])
    c["guided supports"] = model2({1:(0,0),2:(4,0),3:(4,3)}, [(1,2,"B"),(2,3,"A")], {1:"guidedX",3:"guidedZ"}, [nodal2(2, 5, -9), udl2(1, -3)])
    c["temperature and gradient, restrained and hinged"] = model2({1:(0,0),2:(5,0),3:(9,2)}, [(1,2,"B",dict(hingeStart=True)),(2,3,"A")], {1:"fixed",3:"fixed"}, [th2(1, 25, 14, alpha=1.1e-5, depth=0.45), th2(2, -10, -6)])
    c["Warren truss"] = model2({i+1:(1.5*i, 0 if i % 2 == 0 else 2.0) for i in range(9)}, [(i+1,i+2,"brace",dict(type="truss")) for i in range(8)]+[(i+1,i+3,"brace",dict(type="truss")) for i in range(7)], {1:"pinned",9:"rollerX"}, [nodal2(3,0,-20), nodal2(5,4,-25), nodal2(7,0,-20)])
    c["shear-flexible beam, hinge at one end, moment in the span"] = model2({1:(0,0),2:(2,0.3)}, [(1,2,"S",dict(hingeEnd=True))], {1:"fixed",2:"pinned"}, [pt2(1, 0.7, -30, 5, 12), udl2(1, -20, 10)], secs={"S": dict(a=0.18, iz=5.4e-3, asY=0.05)})
    return c
