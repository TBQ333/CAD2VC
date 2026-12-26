namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A single dashed box is also a common machine envelope. A repeated
    // re-entrant shape around distinct islands can be offered for review,
    // but never promoted as a verified safety enclosure.
    sealed record GuardCell(Face Face,int Island);
    void ReviewGuardCells(List<GuardCell> cells)
    {
        if(cells.Count<2||cells.Count>512)return;
        var taken=r.Fences.Select(f=>f.Edge.Id).ToHashSet();
        int work=0;
        bool Matches(GuardCell a,GuardCell b)
        {
            if(a.Island==b.Island||a.Face.Bounds.Touch(b.Face.Bounds))return false;
            var p=a.Face.Ring;var q=b.Face.Ring;
            if(p.Length!=q.Length||Math.Abs(a.Face.Area-b.Face.Area)>.01*a.Face.Area||
               Surface(p[0].Id)!=Surface(q[0].Id))return false;
            if(a.Face.Bounds.Mid.Distance(b.Face.Bounds.Mid)>6*a.Face.Bounds.Size.Length)return false;
            // Compare the whole cycle under cyclic permutation and reflection.
            for(int j=0;j<p.Length;j++)
            foreach(int sign in new[]{1,-1})
            {
                bool match=true;
                for(int i=0;i<p.Length;i++)
                {
                    if(++work>250000)return false;
                    int k=(j+i*sign+p.Length)%p.Length;
                    var s=p[i];var t=q[k];
                    if(Math.Abs(s.Length-t.Length)>Math.Max(.1,.005*s.Length)||
                        Math.Abs(s.U.Cross(p[(i+1)%p.Length].U)-
                            sign*t.U.Cross(q[(k+sign+p.Length)%p.Length].U))>.001)
                        {match=false;break;}
                }
                if(match)return true;
            }
            return false;
        }
        foreach(var cell in cells)
        {
            if(work>250000||r.Groups.Count>=8192||r.Fences.Count>49000)return;
            var ring=cell.Face.Ring;
            if(!cells.Any(b=>Matches(cell,b))||ring.Any(t=>taken.Contains(t.Id)||
                excludedBorders.Contains(t.Id)||ambiguousIds.Contains(t.Id)||BlocksPassage(t with {Width=80})||
                CoversSwing(t with {Width=80})))continue;
            string id=r.GroupId;
            var points=new HashSet<V>();
            foreach(var s in ring)
            {
                r.Fences.Add(new($"F{r.Fences.Count+1}",id,s,points.Add(s.A),points.Add(s.B),$"D{cell.Island+1}"));
                fenceSource.Add(s.Id);taken.Add(s.Id);
            }
            r.Groups.Add(new(id,"fence_ring","重复凹形虚线围栏（须核实用途与入口）",ring.Length,
                ["outside_dense_leaf_or_cluster","supported_boundary","modular_perimeter","dashed_perimeter"],
                ring[0].Mid));
            plan.Info("REPEATED_RECESSED_GUARD");
        }
    }
}
