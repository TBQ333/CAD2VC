namespace Cad2Vc;

internal sealed partial class Assembly3d
{
    static bool Periodic(Result.Group g)=>g.Kind=="column_grid"&&
        g.Evidence.Contains("non_collinear_lattice")&&g.Evidence.Contains("occupied_corners")&&
        g.Evidence.Contains("rack_spacing_veto");

    static bool ColumnTouchesObstruction(Body body,V[] obstruction)
    {
        // Every retained raw obstruction is a convex source SOLID or a
        // conservative uncertain INSERT rectangle. Absolute separation is
        // necessary; touching an uncertain boundary is not clearance.
        double tol=Assembly3dGeometry.Tol;
        if(obstruction.Length<3)return true;
        if(body.Cylinder is {} cylinder)
        {
            bool positive=false,negative=false;
            for(int i=0;i<obstruction.Length;i++)
            {
                V a=obstruction[i],b=obstruction[(i+1)%obstruction.Length];
                if(a.Distance(b)<1e-8)continue;
                var edge=new Seg(a,b,"");
                if(edge.Dist(cylinder.Center)<=cylinder.Radius+tol)return true;
                double sign=edge.D.Cross(cylinder.Center-a);
                positive|=sign>0;negative|=sign<0;
            }
            return !(positive&&negative);
        }
        var poly=body.Polygon!;
        foreach(var ring in new[]{poly,obstruction})
        for(int i=0;i<ring.Length;i++)
        {
            V a=ring[i],edge=ring[(i+1)%ring.Length]-a;
            if(edge.Length<1e-8)continue;
            V normal=edge.Unit.Left;
            double Project(V p)=>(p-a).Dot(normal);
            if(poly.Max(Project)+tol<obstruction.Min(Project)||obstruction.Max(Project)+tol<poly.Min(Project))return false;
        }
        return true;
    }

    void ReleasePeriodicColumnOwners()
    {
        if(partial||r.Source.HasFatalLoss||r.Source.PlotReviewOnly)return;
        const string verified="VERIFIED";
        var candidates=r.Groups.Select((g,i)=>(g,i)).Where(x=>Periodic(x.g)&&x.g.Status is ("VERIFIED" or Result.Preview)).ToArray();
        if(candidates.Length==0)return;
        var groups=r.Columns.Select((c,i)=>(c,i)).ToLookup(x=>x.c.GroupId);
        var activeWallOwners=r.Walls.Where(w=>w.Status!=Result.Red).Select(w=>w.Id).ToHashSet(StringComparer.Ordinal);
        var cuttingExistingWall=structureDependencies.Where(d=>activeWallOwners.Contains(d.Dependent))
            .Select(d=>d.Support).ToHashSet(StringComparer.Ordinal);
        Dictionary<string,string> changed=[];
        foreach(var (group,index) in candidates)
        {
            var members=groups[group.Id].ToArray();
            bool Effective(Result.Column c)=>r.StructuralPlanClear.Contains(c.Id)&&r.PreviewPlanClear.Contains(c.Id)&&
                (c.Status==verified||!cuttingExistingWall.Contains(c.Id));
            int safe=members.Count(x=>Effective(x.c));
            if((safe==0&&group.Status==Result.Preview)||(safe==members.Length&&group.Status==verified))continue;
            string yes=group.Id,no=group.Id;
            if(safe>0&&safe<members.Length)
            {
                if(r.Groups.Count>=8192)continue;
                string added=r.GroupId;
                if(group.Status==verified)
                {
                    no=added;
                    r.Groups[index]=group with {MemberCount=safe};
                    r.Groups.Add(group with {Id=no,Status=Result.Preview,MemberCount=members.Length-safe,
                        Label="周期柱网局部复核",Evidence=[..group.Evidence,"owner_local_hold"]});
                }
                else
                {
                    yes=added;
                    r.Groups[index]=group with {MemberCount=members.Length-safe};
                    r.Groups.Add(group with {Id=yes,Status=verified,MemberCount=safe,
                        Evidence=[..group.Evidence,"per_owner_physical_clearance"]});
                }
            }
            else r.Groups[index]=group with {Status=safe>0?verified:Result.Preview};
            foreach(var (c,i) in members)
            {
                bool pass=Effective(c);
                string status=pass?verified:Result.Preview;
                r.Columns[i]=c with {GroupId=pass?yes:no,Status=status};
                if(status!=c.Status)changed[c.Id]=status;
            }
        }
        Body Gate(Body b)=>changed.TryGetValue(b.OwnerId,out var status)?b with {Status=status}:b;
        for(int i=0;i<bodies.Count;i++)bodies[i]=Gate(bodies[i]);
        for(int i=0;i<clashes.Count;i++)clashes[i]=(Gate(clashes[i].Left),Gate(clashes[i].Right));
        for(int i=0;i<intrusions.Count;i++)intrusions[i]=(intrusions[i].Hole,Gate(intrusions[i].Solid));
    }

    bool ContainsWholeColumnMaterial(Body column,V[] wall)
    {
        if(column.ZMin>Floor||column.ZMax<WallTop) return false;
        if(column.Cylinder is {} circle)return wall.All(p=>p.Distance(circle.Center)<=circle.Radius+1e-7);
        var p=column.Polygon!;
        for(int i=0;i<p.Length;i++)
        {
            V a=p[i],edge=p[(i+1)%p.Length]-a;
            if(edge.Length<1e-8)continue;
            if(wall.Any(v=>edge.Cross(v-a)<-edge.Length*Assembly3dGeometry.Tol))return false;
        }
        return true;
    }

    string MarkSubsumedWall(int wallIndex,Result.Wall wall,bool remnant)
    {
        string reason=remnant?"WALL_COLUMN_EDGE_REMNANT":"WALL_SUBSUMED_BY_MEASURED_COLUMN";
        string label=remnant?"柱面边缘仅剩薄片，复核原墙线":"被实测柱体完全占据的墙段";
        int i=r.Groups.FindIndex(g=>g.Id==wall.GroupId);
        string groupId=wall.GroupId;
        if(i>=0)
        {
            var group=r.Groups[i];
            var evidence=group.Evidence.Append(remnant?"column_edge_remnant":"physically_subsumed_by_measured_column").ToArray();
            if(group.MemberCount==1)
                r.Groups[i]=group with {Status=Result.Red,Evidence=evidence,Label=label};
            else
            {
                groupId=r.GroupId;
                r.Groups[i]=group with {MemberCount=group.MemberCount-1};
                r.Groups.Add(group with {Id=groupId,Status=Result.Red,MemberCount=1,Focus=wall.Edge.Mid,
                    Evidence=evidence,Label=label});
            }
        }
        r.Track(groupId,wall.Sources,reason);
        r.Walls[wallIndex]=wall with {GroupId=groupId,Status=Result.Red};
        r.Warn("AMBIGUOUS_GEOMETRY",wall.Edge.Mid,groupId,detail:reason);
        for(int j=r.Openings.Count-1;j>=0;j--)
        {
            var opening=r.Openings[j];
            if(opening.HostId!=wall.Id&&opening.Peer!=wall.Id)continue;
            r.Warn("AMBIGUOUS_GEOMETRY",opening.Center,groupId,detail:"APERTURE_HOST_SUBSUMED_BY_COLUMN");
            r.Openings.RemoveAt(j);
        }
        return reason;
    }
}