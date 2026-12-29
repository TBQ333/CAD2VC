"""Independent axis-aligned span diagnostic. No inferred edge enters placement."""
from collections import defaultdict
from math import atan2


def closed_faces(edges):
    # Input is already projected into a chosen local frame. Keep openings.
    horizontal,vertical=[],[]
    for (x,y),(u,v) in edges:
        if abs(y-v)<.01 and abs(x-u)>.01:
            horizontal.append((y,min(x,u),max(x,u)))
        elif abs(x-u)<.01 and abs(y-v)>.01:
            vertical.append((x,min(y,v),max(y,v)))
    if len(horizontal)*len(vertical)>1000000:
        raise ValueError("partition the survey first")
    graph=defaultdict(set)
    for ix,(a,b) in enumerate(((horizontal,vertical),(vertical,horizontal))):
        for k,lo,hi in a:
            nodes=sorted({(t,k) if ix==0 else (k,t) for t,i,j in b if lo<=t<=hi and i<=k<=j})
            for left,right in zip(nodes,nodes[1:]):
                graph[left].add(right)
                graph[right].add(left)
    order={p:sorted(nn,key=lambda q:atan2(q[1]-p[1],q[0]-p[0])) for p,nn in graph.items()}
    seen=set()
    for p,links in order.items():
        for q in links:
            a,b=p,q
            ring=[]
            while (a,b) not in seen:
                seen.add((a,b))
                ring.append(a)
                a,b=b,order[b][order[b].index(a)-1]
            if (a,b)==(p,q) and len(ring)>=4 and sum(x*v-y*u for (x,y),(u,v) in zip(ring,ring[1:]+ring[:1]))>0:
                yield ring
