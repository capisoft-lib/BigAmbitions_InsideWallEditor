using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace InsideWallEditor
{
    internal sealed class CountertopSlabMarker : MonoBehaviour
    {
        internal InteriorElement Wall;
        internal Mesh Mesh;
        private void OnDestroy()=>NativeArchitecture.Destroy(Mesh);
    }

    internal sealed class CounterWallMeshResources : MonoBehaviour
    {
        internal readonly List<Mesh> Meshes=new List<Mesh>();
        private void OnDestroy(){foreach(var mesh in Meshes)NativeArchitecture.Destroy(mesh);}
    }

    internal static class CounterWallSurfaces
    {
        internal static InteriorElement CreateTabletop(Transform parent,InteriorElement wall,InteriorElement floor,WallCell cell)
        {
            var slab=GameObject.CreatePrimitive(PrimitiveType.Cube);slab.SetActive(false);slab.name="Countertop slab";
            slab.transform.SetParent(parent,false);
            // Same construction frame as the preview, without the native wall's z=+0.5 offset.
            slab.transform.localPosition=Vector3.up*(cell.BodyHeight+WallGeometry.CountertopThickness/2);
            var size=WallGeometry.CountertopSize(cell);slab.transform.localScale=size;
            var floorCollider=floor.GetComponentsInChildren<Collider>(true).FirstOrDefault(c=>!c.isTrigger);
            slab.layer=floorCollider!=null?floorCollider.gameObject.layer:floor.gameObject.layer;
            var marker=slab.AddComponent<CountertopSlabMarker>();marker.Wall=wall;
            var filter=slab.GetComponent<MeshFilter>();var mesh=UnityEngine.Object.Instantiate(filter.sharedMesh);
            mesh.name="InsideWallEditor tabletop";marker.Mesh=mesh;filter.sharedMesh=mesh;
            var points=mesh.vertices;var normals=mesh.normals;var uv=new Vector2[points.Length];
            for(int i=0;i<points.Length;i++){
                var p=Vector3.Scale(points[i],size);
                uv[i]=Mathf.Abs(normals[i].y)>.5f?new Vector2(p.x,p.z):Mathf.Abs(normals[i].x)>.5f?new Vector2(p.z,p.y):new Vector2(p.x,p.y);
            }
            mesh.uv=uv;mesh.RecalculateTangents();
            var preset=floor.materialData.First(m=>m?.preset!=null);var renderer=slab.GetComponent<MeshRenderer>();
            renderer.sharedMaterial=preset.preset.material;
            renderer.renderingLayerMask=floor.elementRenderer.renderingLayerMask;
            renderer.shadowCastingMode=wall.elementRenderer.shadowCastingMode;renderer.receiveShadows=true;
            var element=slab.AddComponent<InteriorElement>();element.type=InteriorMaterialPreset.MaterialType.Floor;
            element.meshFilter=filter;element.elementRenderer=renderer;
            element.restOfColliders=new[]{slab.GetComponent<Collider>()};
            element.materialData=new[]{new MaterialIndexData {materialIndex=0,preset=preset.preset,colorIndex=preset.colorIndex,
                customForwardDirection=Vector3.up,wallNeighbors=new List<MaterialIndexData.NeighborInfo>()}};
            NativeArchitecture.Prepare(element,wall.UUID+":countertop",cell.level,wall,false);
            slab.SetActive(true);return element;
        }

        internal static void Crop(InteriorElement element,float height)
        {
            var resources=element.gameObject.AddComponent<CounterWallMeshResources>();
            var source=element.meshFilter.sharedMesh;
            element.meshFilter.sharedMesh=Clip(source,source.bounds.min.y+height);resources.Meshes.Add(element.meshFilter.sharedMesh);
            if(element.wallPaintingCollider?.sharedMesh!=null){
                var painting=element.wallPaintingCollider.sharedMesh;
                element.wallPaintingCollider.sharedMesh=Clip(painting,painting.bounds.min.y+height);resources.Meshes.Add(element.wallPaintingCollider.sharedMesh);
            }
            foreach(var box in (element.restOfColliders??Array.Empty<Collider>()).OfType<BoxCollider>()){
                var center=element.transform.InverseTransformPoint(box.transform.TransformPoint(box.center));
                var up=element.transform.InverseTransformVector(box.transform.TransformVector(Vector3.up));
                if(Mathf.Abs(up.y)<.0001f||Mathf.Abs(up.x)+Mathf.Abs(up.z)>.001f)throw new InvalidOperationException("Unexpected native counter-wall collider orientation.");
                float extent=Mathf.Abs(up.y)*box.size.y/2,low=center.y-extent,high=Mathf.Min(center.y+extent,source.bounds.min.y+height);
                if(high<=low){box.enabled=false;continue;}
                box.center+=Vector3.up*((low+high)/2-center.y)/up.y;
                var size=box.size;size.y=(high-low)/Mathf.Abs(up.y);box.size=size;
            }
        }

        // Clip native triangles at their real height, interpolating every UV channel.
        // Scaling a 3.5 m wall down would squeeze its complete wallpaper into 90 cm.
        private static Mesh Clip(Mesh source,float height)
        {
            var p=source.vertices;var n=source.normals;var t=source.tangents;var c=source.colors;
            var channels=new List<Vector4>[8];for(int u=0;u<8;u++){channels[u]=new List<Vector4>();source.GetUVs(u,channels[u]);}
            var input=p.Select((v,i)=>new FloorMeshSlices.Vertex{P=v,N=n.Length==p.Length?n[i]:Vector3.up,
                T=t.Length==p.Length?t[i]:new Vector4(1,0,0,1),C=c.Length==p.Length?c[i]:Color.white,
                Uv=channels.Select(ch=>ch.Count==p.Length?ch[i]:Vector4.zero).ToArray()}).ToArray();
            var output=new List<FloorMeshSlices.Vertex>();var submeshes=new List<int>[source.subMeshCount];
            for(int s=0;s<submeshes.Length;s++){
                var indices=submeshes[s]=new List<int>();var triangles=source.GetTriangles(s);
                for(int i=0;i<triangles.Length;i+=3){
                    var polygon=new List<FloorMeshSlices.Vertex>{input[triangles[i]],input[triangles[i+1]],input[triangles[i+2]]};
                    if(polygon.All(v=>Mathf.Abs(v.P.y-source.bounds.max.y)<.001f)){
                        polygon=polygon.Select(v=>{var copy=FloorMeshSlices.Vertex.Lerp(v,v,0);copy.P.y=height;return copy;}).ToList();
                    }else{
                        var clipped=new List<FloorMeshSlices.Vertex>();var previous=polygon[2];float old=height-previous.P.y;
                        foreach(var v in polygon){float side=height-v.P.y;bool was=old>=-.000001f,now=side>=-.000001f;
                            if(was!=now)clipped.Add(FloorMeshSlices.Vertex.Lerp(previous,v,old/(old-side)));
                            if(now)clipped.Add(v);previous=v;old=side;}
                        polygon=clipped;
                    }
                    for(int j=1;j+1<polygon.Count;j++){
                        var a=polygon[0];var b=polygon[j];var d=polygon[j+1];
                        if(Vector3.Cross(b.P-a.P,d.P-a.P).sqrMagnitude<.00000001f)continue;
                        int start=output.Count;output.Add(a);output.Add(b);output.Add(d);indices.Add(start);indices.Add(start+1);indices.Add(start+2);
                    }
                }
            }
            if(output.Count==0)throw new InvalidOperationException("Native counter-wall clipping produced an empty mesh.");
            var mesh=new Mesh{name=source.name};mesh.SetVertices(output.Select(v=>v.P).ToList());mesh.SetNormals(output.Select(v=>v.N.normalized).ToList());
            if(t.Length==p.Length)mesh.SetTangents(output.Select(v=>v.T).ToList());if(c.Length==p.Length)mesh.SetColors(output.Select(v=>v.C).ToList());
            for(int u=0;u<8;u++)if(channels[u].Count==p.Length)mesh.SetUVs(u,output.Select(v=>v.Uv[u]).ToList());
            mesh.subMeshCount=submeshes.Length;for(int s=0;s<submeshes.Length;s++)mesh.SetTriangles(submeshes[s],s);mesh.RecalculateBounds();return mesh;
        }
    }
}
