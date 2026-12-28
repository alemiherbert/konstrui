"""The curved strip of finding 4 as 20-node solid bricks in OpenSees: the referee for the shell elements."""
import openseespy.opensees as ops
# 20-node brick ring strip under an out-of-plane end load
def ring(n,ny,nt,load,R=10.0,b=1.0,t=.1,E=3e7,P=-.01,name="20NodeBrick"):
    ops.wipe(); ops.model("basic","-ndm",3,"-ndf",3); ops.nDMaterial("ElasticIsotropic",1,E,0.0)
    X=lambda i,j,k: ((R+(k/(2*nt)-.5)*t)*math.sin(math.pi/2*i/(2*n)), b*j/(2*ny), (R+(k/(2*nt)-.5)*t)*math.cos(math.pi/2*i/(2*n)))
    tag={}
    def nd(i,j,k):
        if (i,j,k) not in tag: tag[i,j,k]=len(tag)+1; ops.node(tag[i,j,k],*X(i,j,k)); 
        return tag[i,j,k]
    e=0
    c=[(0,0,0),(2,0,0),(2,2,0),(0,2,0),(0,0,2),(2,0,2),(2,2,2),(0,2,2),(1,0,0),(2,1,0),(1,2,0),(0,1,0),(1,0,2),(2,1,2),(1,2,2),(0,1,2),(0,0,1),(2,0,1),(2,2,1),(0,2,1)]
    for i in range(n):
        for j in range(ny):
            for k in range(nt):
                e+=1; N=[nd(2*i+a,2*j+bb,2*(nt-k)-cc if False else 2*k+cc) for a,bb,cc in c]
                # orientation: radial outward k; check handedness: (theta,y,r): theta x y = ? 
                ops.element(name,e,*N,1,0.0,0.0,0.0)
    for (i,j,k),q in tag.items():
        if i==0: ops.fix(q,1,1,1)
    # end face load: consistent for 8-node face via equal weights on corner -1/12, mid 1/3
    F={}
    for j in range(ny):
        for k in range(nt):
            for a,bb,w in [(0,0,-1/12),(2,0,-1/12),(0,2,-1/12),(2,2,-1/12),(1,0,1/3),(0,1,1/3),(2,1,1/3),(1,2,1/3)]:
                q=tag[2*n,2*j+a,2*k+bb]; F[q]=F.get(q,0)+w/(ny*nt)
    ops.timeSeries("Linear",1); ops.pattern("Plain",1,1); d="xyz".index(load)
    for q,w in F.items(): f=[0,0,0]; f[d]=P*w; ops.load(q,*f)
    ops.system("UmfPack"); ops.numberer("RCM"); ops.constraints("Plain"); ops.integrator("LoadControl",1.0); ops.algorithm("Linear"); ops.analysis("Static"); assert ops.analyze(1)==0
    return ops.nodeDisp(tag[2*n,ny,nt])[d], len(tag)
for a in [(16,4,1),(32,8,1),(48,12,1),(64,16,1)]:
    t0=time.time()
    print(a,"x",ring(*a,"x"),"y",ring(*a,"y"),round(time.time()-t0,1),flush=True)
