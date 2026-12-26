namespace Cad2Vc;

internal sealed partial class Spatial
{
    // A shared side belongs to one physical wall. Review complete labelled
    // neighbours together so that de-duplication cannot strand half a room.
    IEnumerable<(Face face,string kind)> ConnectedRooms()
    {
        if(!plan.Review)return rooms;
        int n=rooms.Count;
        var parent=Enumerable.Range(0,n).ToArray();
        int Root(int a)
        {
            while(parent[a]!=a){parent[a]=parent[parent[a]];a=parent[a];}
            return a;
        }
        var sides=new Dictionary<(V,V),int>();
        int total=0;
        for(int i=0;i<n;i++)
        {
            var (face,kind)=rooms[i];
            if(kind!="single_line_room"||face.Ring.Length is <3 or >64||
               face.Ring.Any(s=>s.Id[0]=='~'||s.Length<500||s.Width!=0||plan.Dashed.Contains(s.Id)||
                   markings.Contains(s.Id)||ambiguousIds.Contains(s.Id)||leafStrokes.Contains(s.Id)))continue;
            if((total+=face.Ring.Length)>100000)return rooms;
            foreach(var e in face.Ring)
            {
                if(sides.TryGetValue((e.B,e.A),out int j))
                {
                    int a=Root(i),b=Root(j);
                    parent[Math.Max(a,b)]=Math.Min(a,b);
                }
                sides[(e.A,e.B)]=i;
            }
        }
        var result=new List<(Face,string)>();
        foreach(var group in Enumerable.Range(0,n).GroupBy(Root))
        {
            if(group.Count() is <2 or >12)
            {foreach(int i in group)result.Add(rooms[i]);continue;}
            var unique=new HashSet<(V,V)>();
            var segments=new List<Seg>();
            foreach(int i in group)
            foreach(var e in rooms[i].face.Ring)
                if(!unique.Contains((e.B,e.A))&&unique.Add((e.A,e.B)))segments.Add(e);
            result.Add((new(segments.ToArray(),group.Sum(i=>rooms[i].face.Area),
                Box.Around(segments.SelectMany(e=>new[]{e.A,e.B}))),"single_line_room"));
            plan.Info("SHARED_ROOM_NETWORK");
        }
        return result;
    }
}
