"""Generate labeled metric vector scenes in memory and train two CPU branches.
Only NumPy is needed at development time. No files are read for training.
"""
import os
os.environ["OPENBLAS_NUM_THREADS"]="1"
os.environ["MKL_NUM_THREADS"]="1"
import numpy as np
from pathlib import Path

CLASSES="wall fence background conveyor rack workstation robot machine".split()

def tiles(r,k,n,shift):
    # One local frame per candidate. Build the context before rendering.
    U=lambda a,b:r.uniform(a,b,n)
    L=U(*[(1100,15500),(900,10000),(800,12000),(1800,10000),(1400,6000),
          (950,3600),(1000,3500),(1600,5500)][k])
    D=U(*[(85,520),(32,155),(30,650),(420,1500),(500,1400),
          (500,1400),(800,2200),(850,3000)][k])
    if k>=3:L,D=np.maximum(L,D),np.minimum(L,D)
    sign=r.choice([-1,1],n)
    ink=np.zeros((n,108))
    stats=np.zeros((n,6))
    dash=(r.random(n)<[.12,.45,.22,0,0,0,0,0][k])
    def line(a,b,c,d,mask=True):
        x,y,X,Y=[np.broadcast_to(v,(n,)) for v in (a,b,c,d)]
        dx,dy=abs(X-x),abs(Y-y)
        active=(np.hypot(dx,dy)>9.99)&mask
        stats[:,0]+=active
        stats[:,1]+=active&(dx>.65*L)&(dy<.03*dx)
        stats[:,2]+=active&(dy>np.minimum(500,D*.7))&(dx<.03*dy)
        stats[:,3]+=active&(dx>.1*dy)&(dy>.1*dx)
        stats[:,4]+=active&(np.abs((x+X)*.5)>.43*L)&(dy>D*.9)
        stats[:,5]+=active&(np.hypot(dx,dy)<220)
        j=np.flatnonzero(active)
        for t in np.linspace(0,1,17):
            ix=np.floor(abs((x[j]*(1-t)+X[j]*t)/L[j])*18).astype(int)
            iy=np.floor(abs((y[j]*(1-t)+Y[j]*t)/np.maximum(2000,D[j]*1.5))*18).astype(int)
            inside=(ix<12)&(iy<9)
            ink[j[inside],iy[inside]*12+ix[inside]]=1
    def box(x,y,w,h,mask=True):
        for s in [-.5,.5]:
            line(x-w/2,y+s*h,x+w/2,y+s*h,mask)
            line(x+s*w,y-h/2,x+s*w,y+h/2,mask)
    # Occluded rails, partial returns and single-line representations.
    broken=U(0,1)<.22
    single=(U(0,1)<.14) & (k<3)
    for s in [-.5,.5]:
        line(-L/2,s*D,np.where(broken,-.08,.5)*L,s*D,~single)
        line(.04*L,s*D,L/2,s*D,broken&~single)
    line(-L/2,0,L/2,0,single)
    clutter=U(0,1)<.18
    for i in range(9):
        x=U(-.6,.6)*L
        y=U(-800,800)
        line(x,y,x+U(60,600),y,clutter)
    if k==2:
        # Extra orthogonal nested cabinet returns.
        box(0,sign*D,L*.85,D*1.8,U(0,1)<.16)
    if k==0:
        tee=U(0,1)<.35
        for x in [-L/2,L/2]:
            h=U(500,1800)*sign
            use=U(0,1)<.77
            line(x,-D/2,x,D/2,~use)
            line(x,0,x,h,use)
            line(x-D,0,x-D,h,use&(U(0,1)<.78))
            line(x,-h,x,0,use&((U(0,1)<.4)|tee))
            line(x-D,-h*U(.4,1.2),x-D,0,use&tee)
        line(-L/2,0,L/2,0,U(0,1)<.48)
        line(-L/2,.36*D,L/2,.36*D,U(0,1)<.22)
    elif k==1:
        count=r.integers(1,7,n)
        free=U(0,1)<.36
        posts=(U(0,1)<(.48 if shift else .72))&~free
        for i in range(7):
            x=L*(i/count-.5)
            a=U(40,165)
            box(x,0,a,a,(i<=count)&posts)
            line(x,-D/2,x,D/2,(i<=count)&~posts&~free)
        line(-.12*L,-D,-.12*L,D,free&(U(0,1)<.36))
        # Open perimeter panels without visible posts. Random outside
        # returns, interruptions and a continuing rail on the opposite end.
        bent=(U(0,1)<.52)|free
        depth=U(500,3100)*sign
        side=r.choice([-1,1],n)
        x=side*L/2
        gap=np.where(U(0,1)<.7,0,U(35,270))
        line(x,sign*gap,x,depth,bent)
        delta=side*D*U(.75,1.25)
        line(x+delta,0,x+delta,depth*U(.68,1.12),bent)
        offset=D*r.choice([0.,-.5,.5],n)
        line(-x,offset,-x-side*U(300,2800),offset,bent&~posts)
        line(-x,-offset,-x-side*U(300,2800),-offset,free&(U(0,1)<.3))
        line(-x,0,-x,-depth,free&(U(0,1)<.18))
    elif k==2:
        # Stripes, guard housings, nested outlines, dense repetitive ladders.
        mode=r.choice([0,1,2,3,4],n,p=[.14,.16,.15,.15,.4])
        h=U(380,2400)*sign
        box(0,h/2,L,abs(h),mode==1)
        # Cabinets with paired returns can resemble an exterior wall.
        for x in [-L/2,L/2]:
            line(x,0,x,h,mode==4)
            delta=D*r.choice([-1,1],n)
            line(x+delta,0,x+delta,h,mode==4)
        line(-L/2,h,L/2,h,mode==4)
        line(-L/2,h*.8,L/2,h*.8,mode==4)
        line(-L/2,h*.72,L/2,h*.72,mode==1)
        for i in range(9):
            x=L*(i/8-.5)
            line(x,-650,x,650,mode==2)
            line(-L/2,(i-4)*110,L/2,(i-4)*110,mode==3)
    else:
        for x in [-L/2,L/2]:line(x,-D/2,x,D/2,U(0,1)<.94)
        if k==3:
            count=r.integers(6,19,n)
            for i in range(1,19):
                x=L*(i/count-.5)
                line(x,-.46*D,x,.46*D,i<count)
            for y in [-.4*D,.4*D]:line(-L/2,y,L/2,y)
        elif k==4:
            count=r.integers(2,6,n)
            for i in range(6):
                x=L*(i/count-.5)
                line(x,-D/2,x,D/2,i<=count)
                line(x,-D/2,x+L/count,D/2,(i<count)&(U(0,1)<.7))
            line(-L/2,0,L/2,0)
        elif k==5:
            for x in [-.42*L,.42*L]:
                for y in [-.38*D,.38*D]:box(x,y,L*.08,D*.11)
            box(0,0,L*.5,D*.4,U(0,1)<.45)
        elif k==6:
            # Segmented base and articulated arm in plan.
            x=U(-.24,.24)*L
            rad=U(.14,.32)*D
            m=9 if shift else 12
            for i in range(m):
                a=2*np.pi*i/m
                b=2*np.pi*(i+1)/m
                line(x+rad*np.cos(a),rad*np.sin(a),x+rad*np.cos(b),rad*np.sin(b))
            line(x,0,.24*L,.32*D*sign)
            line(.24*L,.32*D*sign,.48*L,0)
        else:
            box(-.14*L,0,.56*L,.74*D)
            box(.32*L,0,.23*L,.62*D)
            box(0,.32*D,.28*L,.2*D)
    clean=U(0,1)<(.04 if shift else .32)
    for _ in range(7 if shift else 4):
        x=U(-.65,.65)*L
        y=U(-900,900)
        line(x,y,x+U(-.4,.4)*L,y+U(-640,640),(U(0,1)<.53)&~clean)
    return np.c_[np.log(L/3000),np.log(D/120),dash,np.log1p(stats),ink],np.full(n,k)

def dataset(seed,total,shift=False):
    rng=np.random.default_rng(seed)
    assert total%8==0
    batches=[tiles(rng,k,min(5000,total//8-i),shift)
             for k in range(8) for i in range(0,total//8,5000)]
    return tuple(map(np.concatenate,zip(*batches)))

def forward(x,p,mode="both"):
    a=np.tanh(x[:,:9]@p[0]+p[1])
    b=np.tanh(x[:,9:]@p[2]+p[3])
    h=np.c_[a,b]
    gate=1/(1+np.exp(-np.clip(h@p[4]+p[5],-32,32)))
    if mode=="vector":gate[:]=1
    if mode=="image":gate[:]=0
    z=np.c_[a*gate,b*(1-gate)]
    out=z@p[6]+p[7]
    y=np.exp(out-out.max(1,keepdims=True))
    return y/y.sum(1,keepdims=True),z,h,gate

def train():
    rng=np.random.default_rng(18031)
    x,y=dataset(19001,400000)
    print("train",len(y),np.bincount(y),flush=True)
    mu=x.mean(0)
    sd=np.maximum(x.std(0),.16)
    x=((x-mu)/sd).astype("f")
    p=[]
    for n,m in [(9,32),(108,32),(64,1),(64,8)]:
        p.extend([rng.normal(0,np.sqrt(2/(m+n)),(n,m)).astype("f"),np.zeros(m,"f")])
    avg=[0]*8
    sq=[0]*8
    for epoch in range(16):
        loss=0
        for start,j in enumerate(np.array_split(rng.permutation(len(y)),400)):
            v=x[j]
            pred,z,h,g=forward(v,p,"vector" if start%10==0 else "image" if start%10==1 else "both")
            loss+=np.sum(pred.argmax(1)!=y[j])
            pred[np.arange(len(j)),y[j]]-=1
            dz=pred@p[6].T
            dg=(np.sum((dz*h)[:,:32]-(dz*h)[:,32:],1,keepdims=True))*g*(1-g)
            dh=(np.c_[dz[:,:32]*g,dz[:,32:]*(1-g)]+dg@p[4].T)*(1-h*h)
            for i,(u,d) in enumerate([(v[:,:9],dh[:,:32]),(v[:,9:],dh[:,32:]),(h,dg),(z,pred)]):
                for ix,grad in [(2*i,u.T@d),(2*i+1,d.sum(0))]:
                    avg[ix]=.9*avg[ix]+.1*grad
                    sq[ix]=.999*sq[ix]+.001*grad**2
                    p[ix]-=(.003 if epoch<12 else .001)*avg[ix]/(np.sqrt(sq[ix])+1e-6)
        print(epoch,loss,flush=True)
    for shift in (False,True):
        t,truth=dataset(18101+int(shift),16000,shift)
        for mode in ["vector","image","both"]:
            scores=forward((t-mu)/sd,p,mode)[0]
            pred=scores.argmax(1)
            print("shift",shift,mode,(pred==truth).mean(),"false walls",sum((pred==0)&(truth!=0)))
            if mode=="both":
                print(np.bincount(8*truth+pred,minlength=64).reshape(8,8))
    out=["// Generated by ai_bench/train_context.py from synthetic tiles only.",
         "namespace Cad2Vc;","internal static partial class AdaptiveNet","{"]
    for key,value in zip("Mean Scale Vw Vb Iw Ib Gate Bias Out Offset".split(),[mu,sd,*p]):
        out.append("    static readonly double[] "+key+"=[")
        a=value.flatten()
        for i in range(0,len(a),8):
            out.append("        "+",".join("%.9g"%v for v in a[i:i+8])+",")
        out.append("    ];")
    out.append("}")
    Path("engine/AdaptiveParameters.cs").write_text("\n".join(out)+"\n",encoding="utf8")

if __name__=="__main__":
    train()
