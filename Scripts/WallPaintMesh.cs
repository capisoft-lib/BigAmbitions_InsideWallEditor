using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace InsideWallEditor
{
    internal static class WallPaintMesh
    {
        internal static Mesh Slice(Mesh source,ISet<int> slots,float low,float high)
        {
            var p=source.vertices;var n=source.normals;var t=source.tangents;var c=source.colors;
            var channels=new List<Vector4>[8];for(int u=0;u<8;u++){channels[u]=new List<Vector4>();source.GetUVs(u,channels[u]);}
            var input=p.Select((v,i)=>new FloorMeshSlices.Vertex{P=v,N=n.Length==p.Length?n[i]:Vector3.up,
                T=t.Length==p.Length?t[i]:new Vector4(1,0,0,1),C=c.Length==p.Length?c[i]:Color.white,
                Uv=channels.Select(ch=>ch.Count==p.Length?ch[i]:Vector4.zero).ToArray()}).ToArray();
            var output=new List<FloorMeshSlices.Vertex>();var submeshes=new List<int>[source.subMeshCount];
            for(int s=0;s<submeshes.Length;s++){
                var indices=submeshes[s]=new List<int>();if(!slots.Contains(s))continue;var triangles=source.GetTriangles(s);
                for(int i=0;i<triangles.Length;i+=3){
                    var polygon=new List<FloorMeshSlices.Vertex>{input[triangles[i]],input[triangles[i+1]],input[triangles[i+2]]};
                    for(int sideIndex=0;sideIndex<2&&polygon.Count>0;sideIndex++){
                        var clipped=new List<FloorMeshSlices.Vertex>();var previous=polygon[polygon.Count-1];
                        float Distance(FloorMeshSlices.Vertex v)=>sideIndex==0?v.P.x-low:high-v.P.x;
                        float old=Distance(previous);
                        foreach(var v in polygon){float side=Distance(v);bool was=old>=-.000001f,now=side>=-.000001f;
                            if(was!=now)clipped.Add(FloorMeshSlices.Vertex.Lerp(previous,v,old/(old-side)));
                            if(now)clipped.Add(v);previous=v;old=side;}
                        polygon=clipped;
                    }
                    for(int j=1;j+1<polygon.Count;j++){
                        var a=polygon[0];var b=polygon[j];var d=polygon[j+1];
                        if(Vector3.Cross(b.P-a.P,d.P-a.P).sqrMagnitude<.000000001f)continue;
                        int start=output.Count;output.Add(a);output.Add(b);output.Add(d);indices.Add(start);indices.Add(start+1);indices.Add(start+2);
                    }
                }
            }
            var mesh=new Mesh{name=source.name+" paint slice"};mesh.SetVertices(output.Select(v=>v.P).ToList());mesh.SetNormals(output.Select(v=>v.N.normalized).ToList());
            if(t.Length==p.Length)mesh.SetTangents(output.Select(v=>v.T).ToList());if(c.Length==p.Length)mesh.SetColors(output.Select(v=>v.C).ToList());
            for(int u=0;u<8;u++)if(channels[u].Count==p.Length)mesh.SetUVs(u,output.Select(v=>v.Uv[u]).ToList());
            mesh.subMeshCount=submeshes.Length;for(int s=0;s<submeshes.Length;s++)mesh.SetTriangles(submeshes[s],s);mesh.RecalculateBounds();return mesh;
        }
    }
}
