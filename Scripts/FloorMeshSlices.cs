using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace InsideWallEditor
{
    internal static class FloorMeshSlices
    {
        internal struct Edge { internal Vector3 A, B; internal Edge(Vector3 a, Vector3 b) { A = a; B = b; } }
        internal sealed class BarrierIndex
        {
            private readonly Dictionary<(int,int,int),List<Edge>> _buckets=new Dictionary<(int,int,int),List<Edge>>();
            internal BarrierIndex(IEnumerable<Edge> walls){
                foreach(var edge in walls){
                    int y=Mathf.FloorToInt(edge.A.y);
                    for(int x=Mathf.FloorToInt(Mathf.Min(edge.A.x,edge.B.x)-.004f);x<=Mathf.FloorToInt(Mathf.Max(edge.A.x,edge.B.x)+.004f);x++)
                    for(int z=Mathf.FloorToInt(Mathf.Min(edge.A.z,edge.B.z)-.004f);z<=Mathf.FloorToInt(Mathf.Max(edge.A.z,edge.B.z)+.004f);z++){
                        var key=(y,x,z);if(!_buckets.TryGetValue(key,out var bucket))_buckets[key]=bucket=new List<Edge>();bucket.Add(edge);
                    }
                }
            }
            internal Edge[] Near(Bounds bounds){
                var found=new HashSet<Edge>();
                for(int y=Mathf.FloorToInt(bounds.min.y-.15f);y<=Mathf.FloorToInt(bounds.max.y+.15f);y++)
                for(int x=Mathf.FloorToInt(bounds.min.x-.004f);x<=Mathf.FloorToInt(bounds.max.x+.004f);x++)
                for(int z=Mathf.FloorToInt(bounds.min.z-.004f);z<=Mathf.FloorToInt(bounds.max.z+.004f);z++)
                    if(_buckets.TryGetValue((y,x,z),out var bucket))foreach(var edge in bucket)found.Add(edge);
                return found.ToArray();
            }
        }
        internal sealed class Vertex
        {
            internal Vector3 P, N;
            internal Vector4 T;
            internal Color C;
            internal Vector4[] Uv;
            internal static Vertex Lerp(Vertex a, Vertex b, float t) => new Vertex {
                P = Vector3.LerpUnclamped(a.P,b.P,t), N = Vector3.LerpUnclamped(a.N,b.N,t),
                T = Vector4.LerpUnclamped(a.T,b.T,t), C = Color.LerpUnclamped(a.C,b.C,t),
                Uv = a.Uv.Select((u,i)=>Vector4.LerpUnclamped(u,b.Uv[i],t)).ToArray()
            };
        }

        // Sixteen micro-triangles cover both diagonals on the half-metre grid.
        // Connected regions are emitted as ONE mesh, not sixteen scene objects.
        internal static Vector3[][] Cells(Bounds bounds)
        {
            var result = new List<Vector3[]>(); float y = bounds.center.y;
            for (int z=0;z<2;z++) for(int x=0;x<2;x++) {
                float x0=Mathf.Lerp(bounds.min.x,bounds.max.x,x*.5f), x1=Mathf.Lerp(bounds.min.x,bounds.max.x,(x+1)*.5f);
                float z0=Mathf.Lerp(bounds.min.z,bounds.max.z,z*.5f), z1=Mathf.Lerp(bounds.min.z,bounds.max.z,(z+1)*.5f);
                var a=new Vector3(x0,y,z0); var b=new Vector3(x1,y,z0); var c=new Vector3(x1,y,z1); var d=new Vector3(x0,y,z1); var m=(a+c)*.5f;
                result.Add(new[]{a,b,m}); result.Add(new[]{b,c,m}); result.Add(new[]{c,d,m}); result.Add(new[]{d,a,m});
            }
            return result.ToArray();
        }

        internal static bool ContainsPoint(Vector3[] triangle, Vector3 point)
        {
            var a = triangle[1] - triangle[0];
            var b = triangle[2] - triangle[0];
            var offset = point - triangle[0];
            float area = Cross(a, b);
            if (Mathf.Abs(area) < .000001f) return false;
            float u = Cross(offset, b) / area;
            float v = Cross(a, offset) / area;
            return u >= -.0001f && v >= -.0001f && u + v <= 1.0001f;
        }

        internal static bool Shared(Edge a, Edge b, out Edge shared)
        {
            shared=default; var d=a.B-a.A; d.y=0; float length=d.magnitude;
            if(length<.0001f)return false; d/=length;
            if(Mathf.Abs(Cross(d,b.A-a.A))>.002f || Mathf.Abs(Cross(d,b.B-a.A))>.002f)return false;
            float t0=Vector3.Dot(b.A-a.A,d),t1=Vector3.Dot(b.B-a.A,d);
            float lo=Mathf.Max(0,Mathf.Min(t0,t1)),hi=Mathf.Min(length,Mathf.Max(t0,t1));
            if(hi-lo<.002f)return false; shared=new Edge(a.A+d*lo,a.A+d*hi); return true;
        }

        internal static bool Open(Edge portal, IEnumerable<Edge> walls)
        {
            var ranges=new List<Vector2>(); var d=portal.B-portal.A; d.y=0; float length=d.magnitude;
            if(length<.002f)return false; d/=length;
            foreach(var wall in walls) {
                if(Mathf.Abs(wall.A.y-portal.A.y)>.15f || Mathf.Abs(Cross(d,wall.A-portal.A))>.002f
                    || Mathf.Abs(Cross(d,wall.B-portal.A))>.002f)continue;
                float a=Vector3.Dot(wall.A-portal.A,d),b=Vector3.Dot(wall.B-portal.A,d);
                float lo=Mathf.Max(0,Mathf.Min(a,b)),hi=Mathf.Min(length,Mathf.Max(a,b));
                if(hi>lo)ranges.Add(new Vector2(lo,hi));
            }
            float covered=0;
            foreach(var r in ranges.OrderBy(r=>r.x)) { if(r.x>covered+.002f)return true; covered=Mathf.Max(covered,r.y); }
            return covered<length-.002f;
        }

        internal static IEnumerable<Edge> Edges(Vector3[][] cells, int mask)
        {
            for(int i=0;i<16;i++) if((mask&(1<<i))!=0) for(int e=0;e<3;e++) {
                var edge=new Edge(cells[i][e],cells[i][(e+1)%3]); bool inside=false;
                for(int j=0;j<16&&!inside;j++) if(j!=i&&(mask&(1<<j))!=0) for(int f=0;f<3;f++)
                    if(Shared(edge,new Edge(cells[j][f],cells[j][(f+1)%3]),out var overlap)
                        && Vector3.Distance(overlap.A,overlap.B)>=Vector3.Distance(edge.A,edge.B)-.002f) {inside=true;break;}
                if(!inside)yield return edge;
            }
        }

        private static float Cross(Vector3 a,Vector3 b)=>a.x*b.z-a.z*b.x;

        internal static Mesh Build(Mesh original, Vector3[][] cells, int mask, out Vector3 pivot, out float fraction)
        {
            var positions=original.vertices; var normals=original.normals; var tangents=original.tangents; var colors=original.colors;
            var channels=new List<Vector4>[8]; for(int i=0;i<8;i++){channels[i]=new List<Vector4>();original.GetUVs(i,channels[i]);}
            var input=new Vertex[positions.Length];
            for(int i=0;i<input.Length;i++)input[i]=new Vertex {P=positions[i], N=normals.Length==input.Length?normals[i]:Vector3.up,
                T=tangents.Length==input.Length?tangents[i]:new Vector4(1,0,0,1), C=colors.Length==input.Length?colors[i]:Color.white,
                Uv=channels.Select(c=>c.Count==input.Length?c[i]:Vector4.zero).ToArray()};
            var vertices=new List<Vertex>(); var submeshes=new List<int>[original.subMeshCount];
            float fullArea=0,area=0; Vector3 center=Vector3.zero;
            for(int s=0;s<submeshes.Length;s++) {
                submeshes[s]=new List<int>(); var triangles=original.GetTriangles(s);
                for(int t=0;t<triangles.Length;t+=3) {
                    var a=input[triangles[t]];var b=input[triangles[t+1]];var c=input[triangles[t+2]];
                    fullArea+=Vector3.Cross(b.P-a.P,c.P-a.P).magnitude*.5f;
                    for(int cell=0;cell<16;cell++) if((mask&(1<<cell))!=0) {
                        var polygon=new List<Vertex>{a,b,c};
                        for(int edge=0;edge<3&&polygon.Count>0;edge++) {
                            var p=cells[cell][edge]; var d=cells[cell][(edge+1)%3]-p; var next=new List<Vertex>();
                            var previous=polygon[polygon.Count-1]; float old=Cross(d,previous.P-p);
                            foreach(var v in polygon) {
                                float side=Cross(d,v.P-p); bool was=old>=-.000001f,now=side>=-.000001f;
                                if(was!=now)next.Add(Vertex.Lerp(previous,v,old/(old-side)));
                                if(now)next.Add(v); previous=v;old=side;
                            }
                            polygon=next;
                        }
                        for(int n=1;n+1<polygon.Count;n++) {
                            var p=polygon[0];var q=polygon[n];var r=polygon[n+1]; float size=Vector3.Cross(q.P-p.P,r.P-p.P).magnitude*.5f;
                            if(size<.0000001f)continue; int offset=vertices.Count; vertices.Add(p);vertices.Add(q);vertices.Add(r);
                            submeshes[s].Add(offset);submeshes[s].Add(offset+1);submeshes[s].Add(offset+2);
                            area+=size;center+=(p.P+q.P+r.P)*(size/3);
                        }
                    }
                }
            }
            if(area<.000001f)throw new InvalidOperationException("Empty floor slice.");
            pivot=center/area; fraction=area/Mathf.Max(.000001f,fullArea); var origin=pivot;
            var mesh=new Mesh {name=original.name+" InsideWallEditor floor "+mask.ToString("X4")};
            mesh.SetVertices(vertices.Select(v=>v.P-origin).ToList()); mesh.SetNormals(vertices.Select(v=>v.N.normalized).ToList());
            mesh.SetTangents(vertices.Select(v=>v.T).ToList());
            if(colors.Length==input.Length)mesh.SetColors(vertices.Select(v=>v.C).ToList());
            for(int u=0;u<8;u++)if(channels[u].Count==input.Length)mesh.SetUVs(u,vertices.Select(v=>v.Uv[u]).ToList());
            mesh.subMeshCount=submeshes.Length;for(int s=0;s<submeshes.Length;s++)mesh.SetTriangles(submeshes[s],s);
            mesh.RecalculateBounds(); return mesh;
        }
    }
}
