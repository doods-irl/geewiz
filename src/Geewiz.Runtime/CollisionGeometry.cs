using System.Numerics;
using JoltPhysicsSharp;

namespace Geewiz;

/// <summary>Validated local geometry, shared by the physics rebuild and the editor preview.</summary>
internal sealed class CollisionGeometry
{
    readonly Mesh _mesh;
    readonly int _version, _limit;
    internal readonly Vector3[] Points;
    internal readonly List<IndexedTriangle> Triangles=[];
    internal bool Valid => _limit>0 ? Points.Length>=4 : Triangles.Count>0;
    internal bool Matches(Mesh mesh,int limit) => _mesh==mesh && _version==mesh.Version && _limit==limit;

    internal CollisionGeometry(Mesh mesh,int limit)
    {
        (_mesh,_version,_limit)=(mesh,mesh.Version,limit);
        var vertices=mesh.Positions.ToArray();
        Points=[];
        if (vertices.Any(p=>!float.IsFinite(p.LengthSquared()))) return;
        if (limit>0)
        {
            Points=SupportPoints(vertices,limit);
            if (Points.Length>=4) Triangulate();
            return;
        }
        Points=vertices;
        var ids=mesh.Indices;
        for(int i=0;i+2<ids.Count;i+=3)
        {
            uint a=ids[i],b=ids[i+1],c=ids[i+2];
            if(a>=vertices.Length || b>=vertices.Length || c>=vertices.Length) continue;
            if(Vector3.Cross(vertices[b]-vertices[a],vertices[c]-vertices[a]).LengthSquared()>1e-16f)
                Triangles.Add(new(a,b,c));
        }
    }

    // Seed with a tetrahedron, then sample directional extremes. A flat
    // source cannot carry dynamic mass and is excluded before calling Jolt.
    static Vector3[] SupportPoints(Vector3[] vertices,int limit)
    {
        if(vertices.Length<4) return [];
        var a=vertices.MinBy(p=>p.X);
        var b=vertices.MaxBy(p=>Vector3.DistanceSquared(a,p));
        var c=vertices.MaxBy(p=>Vector3.Cross(b-a,p-a).LengthSquared());
        var normal=Vector3.Cross(b-a,c-a);
        if(normal.LengthSquared()<1e-16f) return [];
        normal=Vector3.Normalize(normal);
        var d=vertices.MaxBy(p=>Math.Abs(Vector3.Dot(normal,p-a)));
        if(Math.Abs(Vector3.Dot(normal,d-a))<1e-5f) return [];
        var unique=vertices.Distinct().ToArray();
        var result=new HashSet<Vector3> {a,b,c,d};
        if(unique.Length<=limit)
        {
            result.UnionWith(unique);
            return result.ToArray();
        }
        for(int i=0;i<limit*2 && result.Count<limit;i++)
        {
            float y=1-2*((i*.618034f)%1);
            float r=MathF.Sqrt(1-y*y);
            var (sin,cos)=MathF.SinCos(i*1.41421356f);
            Vector3 dir=new(r*cos,y,r*sin);
            result.Add(unique.MaxBy(p=>Vector3.Dot(p,dir)));
        }
        return result.ToArray();
    }

    // Expose the hull surface to gizmos and navigation without starting native physics.
    // Remove faces visible from a new point and join it to the exposed boundary.
    void Triangulate()
    {
        var inside=(Points[0]+Points[1]+Points[2]+Points[3])*.25f;
        Vector3 Normal(int a,int b,int c) => Vector3.Cross(Points[b]-Points[a],Points[c]-Points[a]);
        void Face(int a,int b,int c)
        {
            var n=Normal(a,b,c);
            if (n.LengthSquared()<1e-16f) return;
            if (Vector3.Dot(n,inside-Points[a])>0) (b,c)=(c,b);
            Triangles.Add(new((uint)a,(uint)b,(uint)c));
        }
        Face(0,1,2);
        Face(0,1,3);
        Face(0,2,3);
        Face(1,2,3);
        var edges=new HashSet<(int,int)>();
        void Edge(int a,int b) { if(!edges.Remove((b,a))) edges.Add((a,b)); }
        for(int i=4;i<Points.Length;i++)
        {
            edges.Clear();
            for(int k=Triangles.Count-1;k>=0;k--)
            {
                var face=Triangles[k];
                int a=(int)face.I1,b=(int)face.I2,c=(int)face.I3;
                var n=Normal(a,b,c);
                if(Vector3.Dot(n,Points[i]-Points[a])<=1e-6f*n.Length()) continue;
                Triangles.RemoveAt(k);
                Edge(a,b);
                Edge(b,c);
                Edge(c,a);
            }
            foreach(var (a,b) in edges) Face(a,b,i);
        }
    }

    internal Shape Create(Vector3 scale)
    {
        var points=Points.Select(p=>p*Vector3.Max(scale,new Vector3(.0001f))).ToArray();
        if(_limit>0)
        {
            using var hull=new ConvexHullShapeSettings(points,0);
            return hull.Create();
        }
        using var settings=new MeshShapeSettings(points,Triangles.ToArray());
        return settings.Create();
    }
}
