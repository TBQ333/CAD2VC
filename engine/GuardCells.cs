namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A single dashed box is also a common machine envelope. A repeated
    // re-entrant shape around distinct islands can be offered for review,
    // but never promoted as a verified safety enclosure.
    sealed record GuardCell(Face Face,int Island,Seg[] Outline);
    // Collapse only contiguous collinear survey splits for comparing cycles.
    // The actual panels and all occlusion tests still use the measured edges.
    static Seg[] GuardOutline(Seg[] ring)
    {
        if(ring.Length is <5 or >48)return [];
        var sides=new List<Seg>();
        foreach(var s in ring)
        {
            if(s.Length<180)return [];
            if(sides.Count>0&&Join(sides[^1],s))
                sides[^1]=sides[^1] with {B=s.B};
            else sides.Add(s);
        }
        if(sides.Count>1&&Join(sides[^1],sides[0]))
        {
            sides[0]=sides[0] with {A=sides[^1].A};
            sides.RemoveAt(sides.Count-1);
        }
        if(sides.Count is <5 or >16||sides.Any(s=>s.Length<650))return [];
        var turns=sides.Select((s,i)=>s.U.Cross(sides[(i+1)%sides.Count].U)).ToArray();
        if(turns.Any(t=>Math.Abs(t)<.5)||!turns.Any(t=>t<-.5)||!turns.Any(t=>t>.5))return [];
        return sides.ToArray();
        static bool Join(Seg a,Seg b)=>a.B.Distance(b.A)<.01&&a.U.Dot(b.U)>0&&
            Math.Abs(a.U.Cross(b.U))<1e-7&&Math.Abs(a.U.Cross(b.B-a.A))<.01;
    }
    void ReviewGuardCells(List<GuardCell> cells)
    {
        if(cells.Count<2||cells.Count>512)return;
        var taken=r.Fences.Select(f=>f.Edge.Id).ToHashSet();
        int work=0;
        bool Matches(GuardCell a,GuardCell b)
        {
            if(a.Island==b.Island||a.Face.Bounds.Touch(b.Face.Bounds))return false;
            var p=a.Outline;var q=b.Outline;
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
                    if(Math.Abs(s.U.Dot(p[(i+1)%p.Length].U)-t.U.Dot(q[(k+sign+p.Length)%p.Length].U))>.001||
                        Math.Abs(s.Length-t.Length)>Math.Max(.1,.005*s.Length)||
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
