using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BigAmbitions.InteriorDesigner.InteriorElements;
using UnityEngine;

namespace InsideWallEditor
{
    internal sealed class NativeWallPaintPiece : MonoBehaviour
    {
        internal InteriorElement Source;
        internal float Fraction;
    }

    // Only painted skins are partitioned. Native frames, glass, facade materials,
    // structural colliders, doors and protected modules keep their original owner.
    internal sealed class NativeWallPaintGeometry : IDisposable
    {
        private sealed class Region {internal float Low,High;internal SerializedInteriorDesign Paint;}
        private sealed class Source
        {
            internal InteriorElement Element;internal Mesh Original,Mask;internal bool PaintingEnabled;
            internal Collider[] Colliders;internal bool[] ColliderStates;
            internal readonly List<(InteriorElement element,Region region)> Pieces=new List<(InteriorElement,Region)>();
        }
        private sealed class Face
        {
            internal InteriorElement Element;internal int Index,Room,Level;
            internal Vector3 Point,Normal;internal Vector3[] Vertices;
        }
        private static readonly FieldInfo OriginalMaterials=typeof(InteriorElement).GetField("_originalMaterials",BindingFlags.Instance|BindingFlags.NonPublic);
        private readonly Transform _anchor;
        private readonly string _token;
        private readonly List<Source> _sources=new List<Source>();
        private readonly List<GameObject> _roots=new List<GameObject>();
        private readonly List<Mesh> _meshes=new List<Mesh>();
        private readonly DynamicSurfaceRegistry _registered=new DynamicSurfaceRegistry();
        internal void RestorePaintRegistration() => _registered.RestoreForDesigner();
        private readonly Dictionary<string,List<Region>> _paints=new Dictionary<string,List<Region>>(StringComparer.Ordinal);
        private readonly Dictionary<string,int[]> _topology=new Dictionary<string,int[]>(StringComparer.Ordinal);
        private readonly List<Face> _faces=new List<Face>();
        private readonly Dictionary<InteriorElement,List<Face>> _facesBySource=new Dictionary<InteriorElement,List<Face>>();
        internal static NativeWallPaintGeometry Active {get;private set;}
        internal bool HasFragments=>_roots.Count>0;
        internal IEnumerable<InteriorElement> Pieces=>_sources.SelectMany(s=>s.Pieces.Select(p=>p.element));
        internal Dictionary<string,int[]> Snapshot()=>_topology.ToDictionary(p=>"wallpaint:"+p.Key,p=>p.Value.ToArray());
        internal NativeWallPaintGeometry(Transform anchor,string token){_anchor=anchor;_token=token;Active=this;}
        private static int Q(float value)=>Mathf.RoundToInt(value*10000);
        private string Prefix(InteriorElement source){
            string id=source.UUID;const string prefix="insidewalleditor:";
            if(id.StartsWith(prefix,StringComparison.Ordinal)){int end=id.IndexOf(':',prefix.Length);if(end>=0)id=prefix+"blueprint:"+id.Substring(end+1);}
            return prefix+_token+":wallpaint:"+WallEditorRuntime.HashAddress(id)+":";
        }
        private static bool Equal(SerializedInteriorDesign a,SerializedInteriorDesign b)=>a.materials.Length==b.materials.Length
            &&a.materials.All(m=>b.materials.Any(n=>m.MaterialIndex==n.MaterialIndex&&m.MaterialID==n.MaterialID&&m.ColorIndex==n.ColorIndex));

        // A slice may have fewer paintable submeshes than its original wall.
        // Sending the entire record to InteriorElement.Deserialize also resets
        // non-paintable slots, including the fixed exterior of shop windows.
        internal static void RestorePaint(InteriorElement target, SerializedInteriorDesign paint)
        {
            if (paint?.materials == null) return;
            foreach (var value in paint.materials)
            {
                if (string.IsNullOrEmpty(value.MaterialID) || value.MaterialIndex < 0
                    || !target.materialData.Any(slot => slot != null && slot.materialIndex == value.MaterialIndex)
                    || !InteriorElementsHelper.PresetsDictionary.TryGetValue(value.MaterialID, out var preset)
                    || preset == null || preset.material == null) continue;
                target.SetMaterialPreset(preset, value.MaterialIndex, value.ColorIndex);
            }
        }

        internal void Suspend(bool preserve)
        {
            if(!preserve)_paints.Clear();
            foreach(var source in _sources){
                var e=source.Element;if(e==null)continue;
                if(preserve){
                    _paints[e.UUID]=source.Pieces.Count>0?source.Pieces.Select(p=>new Region{Low=p.region.Low,High=p.region.High,Paint=p.element.Serialize()}).ToList()
                        :new List<Region>{new Region{Low=source.Original.bounds.min.x,High=source.Original.bounds.max.x,Paint=e.Serialize()}};
                }
                e.meshFilter.sharedMesh=source.Original;
                if(e.wallPaintingCollider!=null)e.wallPaintingCollider.enabled=source.PaintingEnabled;
                for(int i=0;i<source.Colliders.Length;i++)if(source.Colliders[i]!=null)source.Colliders[i].enabled=source.ColliderStates[i];
            }
            _registered.Clear();
            foreach(var root in _roots){if(root!=null)root.SetActive(false);NativeArchitecture.Destroy(root);}
            foreach(var mesh in _meshes)NativeArchitecture.Destroy(mesh);
            _roots.Clear();_meshes.Clear();_sources.Clear();_faces.Clear();_facesBySource.Clear();_topology.Clear();
        }

        internal void Rebuild(IEnumerable<InteriorElement> added,IEnumerable<InteriorElement> originals,
            Dictionary<string,SerializedInteriorDesign> saved,Dictionary<string,int[]> forced)
        {
            var all=originals.Concat(added).Where(e=>e!=null&&e.IsWall&&e.gameObject.activeInHierarchy&&e.meshFilter?.sharedMesh!=null
                &&e.meshFilter.sharedMesh.isReadable&&e.elementRenderer!=null).Distinct().ToArray();
            var cells=added.Select(e=>e.GetComponentInParent<StructuralCellMarker>(true)?.Cell).Where(c=>c!=null).Distinct().ToArray();
            var lines=cells.Select(c=>new FloorMeshSlices.Edge(c.Start,c.Start+c.Delta)).ToArray();
            foreach(var e in all){
                var original=e.meshFilter.sharedMesh;var bounds=original.bounds;
                var slots=new HashSet<int>(e.materialData.Where(m=>m?.preset!=null&&m.materialIndex>=0&&m.materialIndex<original.subMeshCount&&original.GetIndexCount(m.materialIndex)>0).Select(m=>m.materialIndex));
                if(slots.Count==0)continue;
                var colliders=(e.restOfColliders??Array.Empty<Collider>()).Where(c=>c!=null).ToArray();
                var source=new Source{Element=e,Original=original,PaintingEnabled=e.wallPaintingCollider!=null&&e.wallPaintingCollider.enabled,
                    Colliders=colliders,ColliderStates=colliders.Select(c=>c.enabled).ToArray()};_sources.Add(source);
                var barriers=new SortedSet<int>();
                float axisZ=original.name.StartsWith("SM_",StringComparison.Ordinal)&&bounds.size.z<=.4f?-.5f:bounds.center.z;
                foreach(var line in lines){
                    var a=e.meshFilter.transform.InverseTransformPoint(_anchor.TransformPoint(line.A));
                    var b=e.meshFilter.transform.InverseTransformPoint(_anchor.TransformPoint(line.B));
                    if(Mathf.Abs(a.y-bounds.min.y)>.12f||Mathf.Abs(b.y-bounds.min.y)>.12f||Mathf.Abs(b.z-a.z)<.001f)continue;
                    float t=(axisZ-a.z)/(b.z-a.z);if(t<-.001f||t>1.001f)continue;
                    float x=Mathf.LerpUnclamped(a.x,b.x,t);if(x>bounds.min.x+.002f&&x<bounds.max.x-.002f)barriers.Add(Q(x));
                }
                List<Region> paints=null;
                if(!_paints.TryGetValue(e.UUID,out paints)){
                    paints=new List<Region>();string prefix=Prefix(e);
                    if(saved!=null)foreach(var pair in saved)if(pair.Key.StartsWith(prefix,StringComparison.Ordinal)){
                        var range=pair.Key.Substring(prefix.Length).Split('_');
                        if(range.Length==2&&int.TryParse(range[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int low)
                            &&int.TryParse(range[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out int high)&&low<high)
                            paints.Add(new Region{Low=low/10000f,High=high/10000f,Paint=pair.Value});
                    }
                }
                var cuts=new SortedSet<int>(barriers){Q(bounds.min.x),Q(bounds.max.x)};
                int[] constraints=null;forced?.TryGetValue("wallpaint:"+e.UUID,out constraints);
                foreach(var p in paints){if(p.Low>bounds.min.x+.002f&&p.Low<bounds.max.x-.002f)cuts.Add(Q(p.Low));if(p.High>bounds.min.x+.002f&&p.High<bounds.max.x-.002f)cuts.Add(Q(p.High));}
                if(constraints!=null)foreach(int cut in constraints)if(cut>Q(bounds.min.x)&&cut<Q(bounds.max.x))cuts.Add(cut);
                var points=cuts.ToArray();var groups=new List<Region>();var baseline=e.Serialize();
                for(int i=0;i+1<points.Length;i++){
                    float low=points[i]/10000f,high=points[i+1]/10000f,mid=(low+high)/2;
                    var paint=paints.FirstOrDefault(p=>mid>=p.Low-.0001f&&mid<=p.High+.0001f)?.Paint??baseline;
                    // Saved and undo partitions keep their UUIDs even before native layout import applies paint.
                    bool keep=barriers.Contains(points[i])||(constraints!=null&&constraints.Contains(points[i]))
                        ||(saved!=null&&paints.Count>0&&!_paints.ContainsKey(e.UUID));
                    if(groups.Count>0&&!keep&&Equal(groups[groups.Count-1].Paint,paint))groups[groups.Count-1].High=high;
                    else groups.Add(new Region{Low=low,High=high,Paint=paint});
                }
                _topology[e.UUID]=groups.Select(g=>Q(g.Low)).Concat(new[]{Q(groups[groups.Count-1].High)}).ToArray();
                if(groups.Count==1){if(!Equal(e.Serialize(),groups[0].Paint))RestorePaint(e,groups[0].Paint);continue;}
                var mask=UnityEngine.Object.Instantiate(original);mask.name=original.name;
                foreach(int slot in slots)mask.SetTriangles(Array.Empty<int>(),slot,false);mask.bounds=original.bounds;
                source.Mask=mask;_meshes.Add(mask);e.meshFilter.sharedMesh=mask;
                foreach(var region in groups){
                    var mesh=WallPaintMesh.Slice(original,slots,region.Low,region.High);_meshes.Add(mesh);
                    if(mesh.vertexCount==0)continue;
                    var go=new GameObject("InsideWallEditor wall paint");go.SetActive(false);go.transform.SetParent(e.meshFilter.transform,false);_roots.Add(go);
                    go.layer=e.wallPaintingCollider!=null?e.wallPaintingCollider.gameObject.layer:e.gameObject.layer;
                    var visual=new GameObject("Paint surface");visual.transform.SetParent(go.transform,false);visual.layer=e.elementRenderer.gameObject.layer;
                    var filter=visual.AddComponent<MeshFilter>();filter.sharedMesh=mesh;
                    var renderer=visual.AddComponent<MeshRenderer>();renderer.sharedMaterials=((Material[])OriginalMaterials.GetValue(e)??e.elementRenderer.sharedMaterials).ToArray();
                    renderer.renderingLayerMask=e.elementRenderer.renderingLayerMask;renderer.receiveShadows=e.elementRenderer.receiveShadows;
                    renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                    // Native picking uses hit.transform.TryGetComponent<InteriorElement>.
                    // Keep the collider and InteriorElement on the same object.
                    var collider=go.AddComponent<MeshCollider>();collider.sharedMesh=mesh;
                    var piece=go.AddComponent<InteriorElement>();piece.type=e.type;piece.meshFilter=filter;piece.elementRenderer=renderer;
                    piece.wallPaintingCollider=collider;piece.restOfColliders=Array.Empty<Collider>();
                    piece.materialData=e.materialData.Where(m=>slots.Contains(m.materialIndex)&&mesh.GetIndexCount(m.materialIndex)>0).Select(m=>new MaterialIndexData{
                        materialIndex=m.materialIndex,preset=m.preset,colorIndex=m.colorIndex,customForwardDirection=m.customForwardDirection,
                        wallNeighbors=new List<MaterialIndexData.NeighborInfo>()}).ToArray();
                    NativeArchitecture.Prepare(piece,Prefix(e)+Q(region.Low)+"_"+Q(region.High),NativeArchitecture.HeightLevel(e),e,NativeArchitecture.IsExterior(e));
                    var marker=go.AddComponent<NativeWallPaintPiece>();marker.Source=e;marker.Fraction=(region.High-region.Low)/Mathf.Max(.0001f,bounds.size.x);
                    go.SetActive(true);NativeArchitecture.PaintDefaults(piece);RestorePaint(piece,region.Paint);
                    _registered.Register(piece);source.Pieces.Add((piece,region));
                }
            }
            NativePaintBaseline.Register(Pieces);BuildFaces();Physics.SyncTransforms();
        }

        internal void PrepareForPaint()
        {
            foreach(var source in _sources)if(source.Element!=null){
                if(source.Element.wallPaintingCollider!=null)source.Element.wallPaintingCollider.enabled=source.Pieces.Count==0;
                if(source.Pieces.Count>0||source.Element.wallPaintingCollider!=null)
                    foreach(var collider in source.Element.restOfColliders??Array.Empty<Collider>())if(collider!=null)collider.enabled=false;
                foreach(var piece in source.Pieces)piece.element.wallPaintingCollider.enabled=true;
            }
        }

        internal void RestorePaintColliders()
        {
            foreach(var source in _sources)if(source.Element!=null){
                if(source.Element.wallPaintingCollider!=null)source.Element.wallPaintingCollider.enabled=false;
                // Native wall paint always restores physical colliders on tool stop.
                // A snapshot taken during Undo with the brush open contains false.
                for(int i=0;i<source.Colliders.Length;i++)if(source.Colliders[i]!=null)
                    source.Colliders[i].enabled=source.Element.wallPaintingCollider!=null||source.ColliderStates[i];
                foreach(var piece in source.Pieces)if(piece.element!=null)piece.element.wallPaintingCollider.enabled=false;
            }
        }

        private void BuildFaces()
        {
            foreach(var element in _sources.SelectMany(s=>s.Pieces.Count>0?s.Pieces.Select(p=>p.element):new[]{s.Element})){
                var mesh=element.meshFilter.sharedMesh;var vertices=mesh.vertices;
                foreach(var slot in element.materialData){
                    var indices=mesh.GetTriangles(slot.materialIndex);if(indices.Length<3)continue;
                    var normal=element.GetForwardDirectionOfSubMesh(slot.materialIndex).normalized;if(Mathf.Abs(normal.y)>.2f)continue;
                    var positions=indices.Distinct().Select(i=>element.meshFilter.transform.TransformPoint(vertices[i])).ToArray();
                    var point=positions.Aggregate(Vector3.zero,(a,b)=>a+b)/positions.Length;
                    int level=NativeArchitecture.HeightLevel(element),room=NativeFloorBoundaries.Active?.RoomAt(point+normal*.16f,level)??0;
                    var face=new Face{Element=element,Index=slot.materialIndex,Normal=normal,Point=point,Vertices=positions,Room=room,Level=level};_faces.Add(face);
                    var owner=element.GetComponent<NativeWallPaintPiece>()?.Source??element;
                    if(!_facesBySource.TryGetValue(owner,out var faces))_facesBySource[owner]=faces=new List<Face>();faces.Add(face);
                }
            }
        }

        internal bool TrySelectWall(InteriorElement start,int index,out MaterialIndexData.NeighborInfo[] result)
        {
            result=null;var first=_faces.FirstOrDefault(f=>f.Element==start&&f.Index==index);if(first==null)return false;
            var tangent=Vector3.Cross(Vector3.up,first.Normal).normalized;
            var selected=new List<Face>{first};float low=first.Vertices.Min(v=>Vector3.Dot(v,tangent)),high=first.Vertices.Max(v=>Vector3.Dot(v,tangent));
            var remaining=_faces.Where(f=>f!=first&&first.Room!=0&&f.Room==first.Room&&f.Level==first.Level&&Vector3.Dot(f.Normal,first.Normal)>.999f
                &&Mathf.Abs(Vector3.Dot(f.Point-first.Point,first.Normal))<.04f).ToList();
            bool changed=true;while(changed){changed=false;for(int i=remaining.Count-1;i>=0;i--){
                var face=remaining[i];float a=face.Vertices.Min(v=>Vector3.Dot(v,tangent)),b=face.Vertices.Max(v=>Vector3.Dot(v,tangent));
                if(a>high+.025f||b<low-.025f)continue;
                selected.Add(face);low=Mathf.Min(low,a);high=Mathf.Max(high,b);remaining.RemoveAt(i);changed=true;
            }}
            result=selected.Where(f=>f.Element!=null&&f.Element.gameObject.activeInHierarchy
                &&InteriorElementsHelper.InteriorElementsCache.TryGetValue(f.Element.UUID,out var e)&&e==f.Element)
                .Select(f=>new MaterialIndexData.NeighborInfo(f.Element,f.Index)).ToArray();return true;
        }

        internal bool TrySelectPanAt(InteriorElement source,Vector3 point,Vector3 towardCamera,out MaterialIndexData.NeighborInfo[] result)
        {
            result=null;Face best=null;float score=float.PositiveInfinity;
            if(!_facesBySource.TryGetValue(source,out var candidates))return false;
            foreach(var face in candidates){
                var tangent=Vector3.Cross(Vector3.up,face.Normal).normalized;
                float at=Vector3.Dot(point,tangent),low=face.Vertices.Min(v=>Vector3.Dot(v,tangent)),high=face.Vertices.Max(v=>Vector3.Dot(v,tangent));
                float distance=Mathf.Abs(Vector3.Dot(point-face.Point,face.Normal))+Mathf.Max(low-at,Mathf.Max(at-high,0))*10
                    +(Vector3.Dot(face.Normal,towardCamera)<-.001f?1:0);
                if(distance<score){score=distance;best=face;}
            }
            return best!=null&&TrySelectWall(best.Element,best.Index,out result);
        }
        public void Dispose(){Suspend(false);if(ReferenceEquals(Active,this))Active=null;}
    }
}
