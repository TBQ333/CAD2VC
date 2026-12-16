using ACadSharp.Entities;
using CSMath;
using PathEdge = ACadSharp.Entities.Hatch.BoundaryPath;
using Flags = ACadSharp.Entities.BoundaryPathFlags;

namespace Cad2Vc;

// A filled strip is measured geometry, not a semantic wall verdict. The caller
// still owns machine/marking exclusions, track conflicts and provenance.
internal static class Fills
{
    const int Cap=4096;
    const double Tol=.0001; // millimetres; never used to bridge a missing edge
    const Flags Allowed=Flags.External|Flags.Polyline|Flags.Derived|Flags.Outermost;

    public static bool Try(Entity entity,Func<double,double,V> map,string id,out Seg axis)
        => Try(entity,map,id,out axis,out _);

    public static bool Try(Entity entity,Func<double,double,V> map,string id,out Seg axis,out string reason)
    {
        axis=default;
        reason="FILL_UNSUPPORTED";
        if(entity is not (Solid or Hatch)) return false;
        var n=entity is Solid s?s.Normal:((Hatch)entity).Normal;
        reason="FILL_PLANE";
        if(n.X!=0 || n.Y!=0 || Math.Abs(n.Z)!=1) return false;
        V At(double x,double y)=>map(n.Z*x,y); // OCS -Z mirrors local X, before INSERT

        // Decode supplies a composed affine frame (including units). Use long
        // basis probes to avoid subtracting near-identical translated points.
        reason="FILL_TRANSFORM";
        var o=map(0,0);
        var u=map(1e6,0)-o;
        var v=map(0,1e6)-o;
        if(!o.Valid || !(u.Length>0 && v.Length>0)
            || !(Math.Abs(u.Length/v.Length-1)<1e-7 && Math.Abs(u.Unit.Dot(v.Unit))<1e-7))
            return false;

        reason="FILL_PLANE";
        if(entity is Solid solid)
        {
            // DXF SOLID stores opposite corners at codes 10 and 13 (not 12).
            // Group 39 is extrusion, never the measured wall width.
            if(solid.Thickness!=0) return false;
            Span<XYZ> source=stackalloc XYZ[] {solid.FirstCorner,solid.SecondCorner,solid.FourthCorner,solid.ThirdCorner};
            Span<V> corners=stackalloc V[4];
            for(int i=0;i<4;i++)
            {
                if(source[i].Z!=0) return false;
                corners[i]=At(source[i].X,source[i].Y);
            }
            return Strip(corners,id,out axis,out reason);
        }

        var hatch=(Hatch)entity;
        if(hatch.Elevation!=0) return false;
        reason="FILL_LOOP_COUNT";
        if(hatch.Paths is not { Count:1 } || hatch.Paths[0] is not {} loop) return false;
        reason="FILL_PATH_FLAGS";
        if((loop.Flags&~Allowed)!=0) return false;
        var edges=loop.Edges;
        reason="FILL_EMPTY";
        if(edges is not { Count:>0 }) return false;
        reason="FILL_LIMIT";
        if(edges.Count>Cap) return false;
        if(edges.Count==1 && edges[0] is PathEdge.Polyline poly)
        {
            var points=poly.Vertices;
            reason="FILL_OPEN";
            if(!poly.IsClosed || points is not { Count:>=4 }) return false;
            reason="FILL_LIMIT";
            if(points.Count>Cap) return false;
            Span<V> ring=points.Count<=32 ? stackalloc V[points.Count] : new V[points.Count];
            reason="FILL_CURVED";
            for(int i=0;i<points.Count;i++)
            {
                var p=points[i];
                if(p.Z!=0) return false; // BoundaryPath.Polyline stores bulge in Z
                ring[i]=At(p.X,p.Y);
            }
            if(points[0].X==points[^1].X && points[0].Y==points[^1].Y) ring=ring[..^1];
            return Strip(ring,id,out axis,out reason);
        }

        Span<V> vertices=edges.Count<=32 ? stackalloc V[edges.Count] : new V[edges.Count];
        XY start=default, previous=default;
        for(int i=0;i<edges.Count;i++)
        {
            reason="FILL_NONLINEAR_PATH";
            if(edges[i] is not PathEdge.Line line) return false;
            reason="FILL_OPEN";
            if(i==0) start=line.Start;
            else if(previous.X!=line.Start.X || previous.Y!=line.Start.Y) return false;
            vertices[i]=At(line.Start.X,line.Start.Y);
            previous=line.End;
        }
        if(previous.X!=start.X || previous.Y!=start.Y) return false;
        return Strip(vertices,id,out axis,out reason);
    }

    // O(n), no pair enumeration, no bounding-box guesses. Four monotone
    // straight runs and matching opposite sides must explain every vertex.
    static bool Strip(ReadOnlySpan<V> ring,string id,out Seg axis,out string reason)
    {
        axis=default;
        reason="FILL_NOT_RECTANGLE";
        int n=ring.Length;
        if(n<4) return false;
        Span<int> turn=stackalloc int[4];
        int count=0;
        for(int i=0;i<n;i++)
        {
            if(!ring[i].Valid) return false;
            V before=ring[i]-ring[(i+n-1)%n], after=ring[(i+1)%n]-ring[i];
            if(!(before.Length>Tol && after.Length>Tol)) return false;
            if(before.Dot(after)>0 && Math.Abs(before.Unit.Cross(after.Unit))<1e-6) continue;
            if(count==4) return false;
            turn[count++]=i;
        }
        if(count!=4) return false;
        Span<V> side=stackalloc V[4];
        for(int k=0;k<4;k++)
        {
            int first=turn[k], last=k==3?n+turn[0]:turn[k+1];
            var origin=ring[first];
            var delta=side[k]=ring[last%n]-origin;
            if(delta.Length<=Tol) return false;
            var dir=delta.Unit;
            for(int i=first+1;i<=last;i++)
                if(Math.Abs(dir.Cross(ring[i%n]-origin))>Tol || dir.Dot(ring[i%n]-ring[(i-1)%n])<=0)
                    return false;
        }
        int a=side[0].Length>side[1].Length?0:1;
        var along=side[a].Unit;
        if((side[0]+side[2]).Length>Tol || (side[1]+side[3]).Length>Tol
            || Math.Abs(along.Dot(side[a+1]))>Tol || Math.Abs(along.Dot(side[(a+3)%4]))>Tol)
            return false;
        var p=ring[turn[a]]+side[(a+3)%4]*(-.5);
        var q=ring[turn[a+1]]+side[a+1]*.5;
        double width=(side[a+1].Length+side[(a+3)%4].Length)*.5;
        reason="FILL_NOT_STRIP";
        if(width<80-Tol || width>550+Tol || p.Distance(q)+Tol<Math.Max(600,3*width)) return false;
        if(p.X>q.X || (p.X==q.X && p.Y>q.Y)) (p,q)=(q,p);
        axis=new(p,q,id,width);
        reason="";
        return true;
    }

    public static bool Selftest()
    {
        static V Identity(double x,double y)=>new(x,y);
        static V Rotate(double x,double y)=>new(500-20*y,300+20*x);
        static void Check(bool pass) { if(!pass) throw new InvalidDataException("fill geometry"); }
        var s=new Solid(new XYZ(0,0,0),new XYZ(100,0,0),new XYZ(0,10,0),new XYZ(100,10,0));
        Check(Try(s,Rotate,"solid",out var a) && a==new Seg(new(400,300),new(400,2300),"solid",200));
        s.Normal=new XYZ(0,0,-1);
        Check(Try(s,Rotate,"mirror",out a) && a.A==new V(400,-1700) && a.B==new V(400,300));
        Check(!Try(s,(x,y)=>new V(10*x,20*y),"scale",out _));
        s.ThirdCorner=s.FourthCorner;
        Check(!Try(s,Rotate,"tri",out _));

        var h=new Hatch { IsSolid=true };
        var path=new PathEdge();
        h.Paths.Add(path);
        var poly=new PathEdge.Polyline { IsClosed=true };
        path.Edges.Add(poly);
        poly.Vertices.AddRange([new(800,600,0),new(1600,1200,0),new(1480,1360,0),
            new(-120,160,0),new(0,0,0)]);
        Check(Try(h,Identity,"hatch",out a) && Math.Abs(a.Width-200)<Tol
            && a.A.Distance(new(-60,80))<Tol && a.B.Distance(new(1540,1280))<Tol);
        h.Paths.Add(new PathEdge());
        Check(!Try(h,Identity,"island",out _));
        h.Paths.RemoveAt(1);
        poly.Vertices[0]=new XYZ(800,600,.1);
        Check(!Try(h,Identity,"bulge",out _));
        poly.Vertices[0]=new XYZ(800,601,0);
        Check(!Try(h,Identity,"kink",out _));
        poly.Vertices.AddRange(new XYZ[Cap]);
        Check(!Try(h,Identity,"budget",out _,out var tag) && tag=="FILL_LIMIT");

        path=new PathEdge();
        h.Paths[0]=path;
        XY[] points=[new(0,0),new(0,150),new(1200,150),new(1200,0)];
        for(int i=0;i<4;i++) path.Edges.Add(new PathEdge.Line {Start=points[i],End=points[(i+1)%4]});
        Check(Try(h,Identity,"lines",out a) && a==new Seg(new(0,75),new(1200,75),"lines",150));
        ((PathEdge.Line)path.Edges[3]).End=new XY(1,0);
        Check(!Try(h,Identity,"open",out _));
        return true;
    }
}
