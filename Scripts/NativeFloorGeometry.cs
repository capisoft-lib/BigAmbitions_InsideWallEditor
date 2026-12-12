using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BigAmbitions.InteriorDesigner.InteriorElements;
using UnityEngine;

namespace InsideWallEditor
{
    internal sealed class NativeFloorPiece : MonoBehaviour
    {
        internal string SourceUuid;
        internal int Mask;
        internal float Fraction;
    }

    internal sealed class NativeFloorGeometry : IDisposable
    {
        private sealed class Source
        {
            internal InteriorElement Element;
            internal string Prefix;
            internal Mesh Mesh;
            internal Vector3[][] Local, Points;
            internal int Level;
            internal bool CanSplit;
            internal Collider[] Colliders;
            internal FloorMeshSlices.Edge[] Nearby;
        }
        private sealed class Hidden
        {
            internal Renderer Renderer;
            internal bool Enabled;
            internal Collider[] Colliders;
            internal bool[] ColliderStates;
        }
        private sealed class Node
        {
            internal Source Source;
            internal InteriorElement Element;
            internal int Mask;
            internal FloorMeshSlices.Edge[] Edges;
            internal Bounds Bounds;
        }
        private sealed class Graph
        {
            internal InteriorElement Element;
            internal List<InteriorElement> Before, Owned;
        }

        private static readonly FieldInfo OriginalMaterials=typeof(InteriorElement).GetField("_originalMaterials",BindingFlags.Instance|BindingFlags.NonPublic);
        private readonly Transform _anchor;
        private readonly Source[] _originalSources;
        private Source[] _repairSources=Array.Empty<Source>();
        private IEnumerable<Source> _sources=>_originalSources.Concat(_repairSources);
        private readonly string _token;
        private readonly List<GameObject> _roots=new List<GameObject>();
        private readonly List<Mesh> _meshes=new List<Mesh>();
        private readonly List<InteriorElement> _pieces=new List<InteriorElement>();
        private readonly DynamicSurfaceRegistry _registered=new DynamicSurfaceRegistry();
        internal void RestorePaintRegistration() => _registered.RestoreForDesigner();
        private readonly List<Hidden> _hidden=new List<Hidden>();
        private readonly List<Graph> _graphs=new List<Graph>();
        private readonly HashSet<Collider> _disabledColliders = new HashSet<Collider>();
        private readonly List<(Collider collider,bool enabled)> _collisionStates=new List<(Collider,bool)>();
        private readonly List<(MeshCollider collider, int level, int originalLayer, bool wasEnabled, bool added)> _physicalFloors
            = new List<(MeshCollider, int, int, bool, bool)>();
        private readonly Collider[] _technicalColliders;
        private readonly Dictionary<string,SerializedInteriorDesign[]> _paints=new Dictionary<string,SerializedInteriorDesign[]>(StringComparer.Ordinal);
        private readonly Dictionary<string,int[]> _topology=new Dictionary<string,int[]>(StringComparer.Ordinal);
        private readonly Dictionary<(int x, int z), (Source source, int mask)> _builtCeiling =
            new Dictionary<(int, int), (Source, int)>();
        private bool _preserve=true;
        internal InteriorElement[] Floors {get;private set;}
        internal bool Managed {get;private set;}
        internal bool HasFragments=>_pieces.Count>0;
        internal void KeepSourcesHidden()
        {
            // Native floor visibility enables every cached renderer on that level,
            // including these unsplit sources hidden behind our painted fragments.
            foreach(var hidden in _hidden) {
                if(hidden.Renderer!=null)hidden.Renderer.enabled=false;
                foreach(var collider in hidden.Colliders)if(collider!=null)collider.enabled=false;
            }
            foreach(var entry in _collisionStates)if(entry.collider!=null)entry.collider.enabled=false;
            int level=InstanceBehavior<BuildingManager>.IsInitialized?InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController?.currentHeightIndex??0:0;
            foreach(var floor in _physicalFloors)if(floor.collider!=null) {
                floor.collider.enabled=true;
                floor.collider.gameObject.layer=floor.level<=level?GroundLayer():Helpers.LayerHelper.IgnoreRaycastLayerIndex;
            }
            foreach(var piece in _pieces)if(piece!=null)piece.gameObject.layer=NativeArchitecture.HeightLevel(piece)<=level?GroundLayer():Helpers.LayerHelper.IgnoreRaycastLayerIndex;
        }
        internal Dictionary<string,int[]> Snapshot()=>_sources.Where(s=>s.Element!=null).ToDictionary(s=>s.Element.UUID,
            s=>_topology.TryGetValue(s.Element.UUID,out var masks)?masks.ToArray():new[]{65535});

        // The upper slab is hidden while editing downstairs. Use the same triangle
        // mask as the generated collider so openings still work with that slab hidden.
        internal bool TryGetBuiltCeiling(Vector3 position, out float? height)
        {
            height = null;
            var local = _anchor.InverseTransformPoint(position);
            bool insideTile = false;
            const float edge = .0001f;
            for (int x = Mathf.FloorToInt(local.x - edge); x <= Mathf.FloorToInt(local.x + edge); x++)
            for (int z = Mathf.FloorToInt(local.z - edge); z <= Mathf.FloorToInt(local.z + edge); z++)
            {
                if (!_builtCeiling.TryGetValue((x, z), out var tile)) continue;
                for (int i = 0; i < tile.source.Points.Length; i++)
                {
                    if (!FloorMeshSlices.ContainsPoint(tile.source.Points[i], local)) continue;
                    insideTile = true;
                    if ((tile.mask & (1 << i)) == 0) continue;
                    var mesh = tile.source.Element.meshFilter;
                    var underside = mesh.sharedMesh.bounds.center;
                    underside.y = mesh.sharedMesh.bounds.min.y;
                    height = mesh.transform.TransformPoint(underside).y;
                    return true;
                }
            }
            return insideTile;
        }

        internal NativeFloorGeometry(Transform anchor,IEnumerable<InteriorElement> originals,string token)
        {
            _anchor=anchor;_token=token;
            _originalSources=originals.Where(e=>e!=null&&e.IsFloor&&e.meshFilter?.sharedMesh!=null&&e.elementRenderer!=null)
                .Select(Describe).ToArray();
            _technicalColliders=anchor.GetComponentsInChildren<Collider>(true).Where(c=>c.GetComponentInParent<InteriorElement>()==null
                &&(c.name.StartsWith("GroundGridWithCollider",StringComparison.Ordinal)||c.name=="GroundPlane")).ToArray();
            Floors=_sources.Select(s=>s.Element).ToArray();
        }

        private Source Describe(InteriorElement e)
        {
            var mesh=e.meshFilter.sharedMesh;var bounds=mesh.bounds;var local=FloorMeshSlices.Cells(bounds);
            return new Source {Element=e,Mesh=mesh,Local=local,Level=NativeArchitecture.HeightLevel(e),
                Prefix="insidewalleditor:"+_token+":floor:"+WallEditorRuntime.HashAddress(e.UUID)+":",
                Colliders=e.GetComponentsInChildren<Collider>(true),
                Points=local.Select(poly=>poly.Select(p=>_anchor.InverseTransformPoint(e.meshFilter.transform.TransformPoint(p))).ToArray()).ToArray(),
                CanSplit=mesh.isReadable&&Mathf.Abs(bounds.size.x-1)<.02f&&Mathf.Abs(bounds.size.z-1)<.02f&&bounds.size.y<.02f};
        }

        internal void Suspend(bool preserve)
        {
            _builtCeiling.Clear();
            _preserve=preserve;
            if(preserve&&Managed) {
                var bySource=_pieces.Where(p=>p!=null).ToLookup(p=>p.GetComponent<NativeFloorPiece>().SourceUuid);
                foreach(var source in _sources) {
                    if(source.Element==null)continue;
                    var state=Enumerable.Repeat(source.Element.Serialize(),16).ToArray();
                    foreach(var piece in bySource[source.Element.UUID]) {
                        var marker=piece.GetComponent<NativeFloorPiece>();
                        var paint=piece.Serialize();for(int i=0;i<16;i++)if((marker.Mask&(1<<i))!=0)state[i]=paint;
                    }
                    _paints[source.Element.UUID]=state;
                }
            } else if(!preserve) _paints.Clear();
            foreach(var graph in _graphs)if(graph.Element!=null&&ReferenceEquals(graph.Element.floorNeighbors,graph.Owned)) {
                foreach(var extra in graph.Owned.Where(e=>e!=null&&!Floors.Contains(e)&&!graph.Before.Contains(e)))graph.Before.Add(extra);
                graph.Element.floorNeighbors=graph.Before;
            }
            _graphs.Clear();
            _registered.Clear();
            _pieces.Clear();
            foreach(var hidden in _hidden) {
                if(hidden.Renderer!=null)hidden.Renderer.enabled=hidden.Enabled;
                for(int i=0;i<hidden.Colliders.Length;i++)if(hidden.Colliders[i]!=null)hidden.Colliders[i].enabled=hidden.ColliderStates[i];
            }
            _hidden.Clear();
            foreach(var entry in _collisionStates)if(entry.collider!=null)entry.collider.enabled=entry.enabled;
            _collisionStates.Clear();_disabledColliders.Clear();
            foreach(var floor in _physicalFloors)if(floor.collider!=null) {
                floor.collider.gameObject.layer=floor.originalLayer;
                floor.collider.enabled=floor.wasEnabled;
                if(floor.added)NativeArchitecture.Destroy(floor.collider);
            }
            _physicalFloors.Clear();
            foreach(var root in _roots){if(root!=null)root.SetActive(false);NativeArchitecture.Destroy(root);} _roots.Clear();
            foreach(var mesh in _meshes)NativeArchitecture.Destroy(mesh);_meshes.Clear();
            _repairSources=Array.Empty<Source>();
            Floors=_sources.Where(s=>s.Element!=null).Select(s=>s.Element).ToArray(); Managed=false;
        }

        internal void Rebuild(IEnumerable<InteriorElement> added,IEnumerable<InteriorElement> originals,
            bool changed,Dictionary<string,SerializedInteriorDesign> saved,Dictionary<string,int[]> forced=null,IEnumerable<StairOpening> stairOpenings=null,IEnumerable<Transform> removedStructures=null,IEnumerable<InteriorElement> repairedFloors=null)
        {
            _repairSources=(repairedFloors??Enumerable.Empty<InteriorElement>()).Select(Describe).ToArray();
            var cells=added.Where(e=>e!=null).Select(e=>e.GetComponentInParent<StructuralCellMarker>(true)?.Cell).Where(c=>c!=null).Distinct().ToArray();
            var walls=new FloorMeshSlices.BarrierIndex(Barriers(cells,originals)); var nodes=new List<Node>();
            bool stored=saved!=null&&saved.Keys.Any(id=>id!=null&&id.Contains(":floor:"));
            Managed=changed||stored||_paints.Count>0;
            _topology.Clear();if(!Managed)return;
            foreach(var collider in _technicalColliders)DisableCollision(collider);
            var openings=(stairOpenings??Enumerable.Empty<StairOpening>()).ToArray();
            var removed = new HashSet<Transform>(removedStructures ?? Enumerable.Empty<Transform>());
            bool IsRemoved(Transform floor) {
                if (removed.Count == 0) return false;
                for (var node = floor; node != null; node = node.parent)
                    if (removed.Contains(node)) return true;
                return false;
            }
            foreach(var source in _sources) {
                if(source.Element==null||!source.Element.gameObject.activeSelf||IsRemoved(source.Element.transform))continue;
                int allowedMask=65535;
                if(source.CanSplit)for(int i=0;i<16;i++)if(openings.Any(o=>o.Cuts((source.Points[i][0]+source.Points[i][1]+source.Points[i][2])/3)))allowedMask&=~(1<<i);
                var part = source.Element.GetComponentInParent<BuildingPartMarker>(true)?.Part;
                if (part != null && part.kind == BuildingPartKind.Floor && part.level == 1)
                    _builtCeiling[(Mathf.FloorToInt(part.x), Mathf.FloorToInt(part.z))] = (source, allowedMask);
                int[] constraints=null;if(forced!=null)forced.TryGetValue(source.Element.UUID,out constraints);
                if(!_preserve||!_paints.TryGetValue(source.Element.UUID,out var state)) {
                    var original=source.Element.Serialize();
                    // An imported layout is authoritative, including uncut native
                    // tiles. Their source may still carry the preview's old finish.
                    if(!_preserve&&saved!=null&&saved.TryGetValue(source.Element.UUID,out var imported))original=imported;
                    state=Enumerable.Repeat(original,16).ToArray();
                    var loaded=new List<int>();
                    if(saved!=null)foreach(var pair in saved)if(pair.Key.StartsWith(source.Prefix,StringComparison.Ordinal)
                        &&int.TryParse(pair.Key.Substring(source.Prefix.Length),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int mask)&&mask>0&&mask<=65535) {
                        loaded.Add(mask);
                        for(int i=0;i<16;i++)if((mask&(1<<i))!=0)state[i]=pair.Value;
                    }
                    // Native layout import can apply its colours after our geometry
                    // rebuild. Keep every serialized UUID alive, even for equal colours.
                    if(constraints==null&&ValidMasks(loaded,allowedMask))constraints=loaded.ToArray();
                    _paints[source.Element.UUID]=state;
                }
                if(constraints!=null&&!ValidMasks(constraints,allowedMask))throw new InvalidOperationException("Invalid floor undo partition.");
                var groups=new List<int>(); var unvisited=new HashSet<int>(Enumerable.Range(0,16).Where(i=>(allowedMask&(1<<i))!=0));
                var area=new Bounds(source.Points[0][0],Vector3.zero);foreach(var point in source.Points.SelectMany(p=>p))area.Encapsulate(point);
                var relevant=source.Nearby=walls.Near(area).Where(w=>Mathf.Abs(w.A.y-source.Points[0][0].y)<.15f).ToArray();
                if (source.CanSplit && allowedMask == 65535 && relevant.Length == 0
                    && (constraints == null || constraints.Length == 1 && constraints[0] == 65535)
                    && state.All(p => ReferenceEquals(p, state[0]) || Equal(p, state[0]))) {
                    groups.Add(65535);
                    unvisited.Clear();
                }
                while(unvisited.Count>0) {
                    int first=unvisited.First(),mask=0;var pending=new Stack<int>();pending.Push(first);unvisited.Remove(first);
                    while(pending.Count>0) {
                        int current=pending.Pop();mask|=1<<current;
                        foreach(int next in unvisited.ToArray())if((constraints==null||constraints.Any(m=>(m&(1<<current))!=0&&(m&(1<<next))!=0))
                            &&Equal(state[current],state[next])&&Adjacent(source.Points[current],source.Points[next],relevant)) {
                            unvisited.Remove(next);pending.Push(next);
                        }
                    }
                    groups.Add(mask);
                }
                _topology[source.Element.UUID]=groups.ToArray();
                if((groups.Count==1&&groups[0]==65535)||!source.CanSplit) {
                    if(groups.Count==1)Apply(source.Element,state[0]);
                    if(source.CanSplit||!source.Colliders.Any(c=>c!=null&&c.enabled&&!c.isTrigger)) {
                        InstallFloorCollider(source);
                    }
                    nodes.Add(NodeFor(source,source.Element,65535));
                    continue;
                }
                var colliders=source.Colliders.Where(c=>c!=null).ToArray();
                _hidden.Add(new Hidden {Renderer=source.Element.elementRenderer,Enabled=source.Element.elementRenderer.enabled,
                    Colliders=colliders,ColliderStates=colliders.Select(c=>c.enabled).ToArray()});
                source.Element.elementRenderer.enabled=false;foreach(var collider in colliders)collider.enabled=false;
                foreach(int mask in groups) {
                    var paint=state[Enumerable.Range(0,16).First(i=>(mask&(1<<i))!=0)];
                    var piece=Create(source,mask,paint);_pieces.Add(piece);nodes.Add(NodeFor(source,piece,mask));
                }
            }
            Floors=nodes.Select(n=>n.Element).ToArray();
            BuildGraph(nodes);
            NativePaintBaseline.Register(_pieces);
            KeepSourcesHidden();
            Physics.SyncTransforms();
        }

        private void InstallFloorCollider(Source source)
        {
            // The game's Floor tool looks for InteriorElement on hit.transform itself.
            // A mesh collider on a child lets the player walk but cannot receive a finish.
            var owner=source.Element.gameObject;
            var surface=source.Colliders.OfType<MeshCollider>().FirstOrDefault(c=>c!=null && c.enabled && !c.isTrigger
                && c.gameObject==owner && c.sharedMesh==source.Mesh && source.Element.meshFilter.gameObject==owner);
            foreach(var collider in source.Colliders)if(collider!=surface)DisableCollision(collider);
            bool added=surface==null;
            if(added) {
                var mesh=source.Mesh;
                if(source.Element.meshFilter.gameObject!=owner) {
                    // Express the render mesh in the element's local space, preserving submesh indices.
                    var frame=owner.transform.worldToLocalMatrix*source.Element.meshFilter.transform.localToWorldMatrix;
                    if(!mesh.isReadable) {
                        // Retain the native transform for non-readable collision-only assets.
                        owner=new GameObject("InsideWallEditor floor collision");
                        owner.transform.SetParent(source.Element.meshFilter.transform,false);
                        _roots.Add(owner);
                    } else {
                        mesh=UnityEngine.Object.Instantiate(mesh);
                        mesh.vertices=mesh.vertices.Select(frame.MultiplyPoint3x4).ToArray();
                        mesh.RecalculateBounds();
                        _meshes.Add(mesh);
                    }
                }
                surface=owner.AddComponent<MeshCollider>();
                surface.sharedMesh=mesh;
            }
            _physicalFloors.Add((surface,source.Level,owner.layer,!added&&surface.enabled,added));
        }

        private void DisableCollision(Collider collider) {
            if(collider==null||!_disabledColliders.Add(collider))return;
            _collisionStates.Add((collider,collider.enabled));collider.enabled=false;
        }
        private static int GroundLayer(){int mask=Helpers.LayerHelper.groundLayerMask;for(int i=0;i<32;i++)if((mask&(1<<i))!=0)return i;return 0;}

        private InteriorElement Create(Source source,int mask,SerializedInteriorDesign paint)
        {
            var mesh=FloorMeshSlices.Build(source.Mesh,source.Local,mask,out var pivot,out float fraction);_meshes.Add(mesh);
            var go=new GameObject("InsideWallEditor floor "+mask.ToString("X4"));go.SetActive(false);_roots.Add(go);
            go.transform.SetParent(source.Element.meshFilter.transform,false);go.transform.localPosition=pivot;
            var sourceCollider=source.Colliders.FirstOrDefault(c=>c!=null&&!c.isTrigger);
            go.layer=sourceCollider!=null?sourceCollider.gameObject.layer:source.Element.gameObject.layer;
            var filter=go.AddComponent<MeshFilter>();filter.sharedMesh=mesh;
            var renderer=go.AddComponent<MeshRenderer>();var original=source.Element.elementRenderer;
            renderer.sharedMaterials=((Material[])OriginalMaterials?.GetValue(source.Element)??original.sharedMaterials).ToArray();
            renderer.shadowCastingMode=original.shadowCastingMode;renderer.receiveShadows=original.receiveShadows;
            renderer.renderingLayerMask=original.renderingLayerMask;renderer.lightProbeUsage=original.lightProbeUsage;
            renderer.reflectionProbeUsage=original.reflectionProbeUsage;renderer.lightmapIndex=original.lightmapIndex;renderer.lightmapScaleOffset=original.lightmapScaleOffset;
            var collider=go.AddComponent<MeshCollider>();collider.sharedMesh=mesh;
            var element=go.AddComponent<InteriorElement>();element.type=source.Element.type;element.elementRenderer=renderer;element.meshFilter=filter;
            element.stepSound=source.Element.stepSound;element.restOfColliders=new Collider[]{collider};
            element.materialData=source.Element.materialData.Select(m=>new MaterialIndexData {materialIndex=m.materialIndex,preset=m.preset,colorIndex=m.colorIndex,
                customForwardDirection=m.customForwardDirection,wallNeighbors=new List<MaterialIndexData.NeighborInfo>()}).ToArray();
            NativeArchitecture.Prepare(element,source.Prefix+mask.ToString("X4"),source.Level,source.Element,false);
            OriginalMaterials?.SetValue(element,renderer.sharedMaterials.ToArray());
            foreach(var slot in paint.materials??Array.Empty<SerializedInteriorDesign.SerializableInteriorMaterial>()) {
                var target=element.materialData.FirstOrDefault(m=>m.materialIndex==slot.MaterialIndex);
                if(target!=null&&InteriorElementsHelper.PresetsDictionary.TryGetValue(slot.MaterialID,out var preset)){target.preset=preset;target.colorIndex=slot.ColorIndex;}
            }
            var marker=go.AddComponent<NativeFloorPiece>();marker.SourceUuid=source.Element.UUID;marker.Mask=mask;marker.Fraction=fraction;
            go.SetActive(true);NativeArchitecture.PaintDefaults(element);
            _registered.Register(element);return element;
        }

        private Node NodeFor(Source source,InteriorElement element,int mask)
        {
            var points=Enumerable.Range(0,16).Where(i=>(mask&(1<<i))!=0).SelectMany(i=>source.Points[i]).ToArray();
            var bounds=new Bounds(points[0],Vector3.zero);foreach(var p in points)bounds.Encapsulate(p);
            return new Node {Source=source,Element=element,Mask=mask,Bounds=bounds,Edges=FloorMeshSlices.Edges(source.Points,mask).ToArray()};
        }

        private void BuildGraph(List<Node> nodes)
        {
            var buckets=new Dictionary<(int,int,int),List<int>>();
            for(int i=0;i<nodes.Count;i++) {
                var node=nodes[i];var links=new List<InteriorElement>();
                _graphs.Add(new Graph {Element=node.Element,Before=node.Element.floorNeighbors??new List<InteriorElement>(),Owned=links});node.Element.floorNeighbors=links;
                var b=node.Bounds; b.Expand(.004f);
                for(int x=Mathf.FloorToInt(b.min.x);x<=Mathf.FloorToInt(b.max.x);x++)for(int z=Mathf.FloorToInt(b.min.z);z<=Mathf.FloorToInt(b.max.z);z++) {
                    var key=(node.Source.Level,x,z);if(!buckets.TryGetValue(key,out var list))buckets[key]=list=new List<int>();list.Add(i);
                }
            }
            var tested=new HashSet<long>();
            foreach(var bucket in buckets.Values)for(int i=0;i<bucket.Count;i++)for(int j=i+1;j<bucket.Count;j++) {
                int a=Mathf.Min(bucket[i],bucket[j]),b=Mathf.Max(bucket[i],bucket[j]);if(!tested.Add(((long)a<<32)|(uint)b))continue;
                var left=nodes[a];var right=nodes[b];if(Mathf.Abs(left.Bounds.center.y-right.Bounds.center.y)>.15f)continue;
                bool open=left.Edges.Any(e=>right.Edges.Any(f=>FloorMeshSlices.Shared(e,f,out var portal)&&FloorMeshSlices.Open(portal,left.Source.Nearby)));
                if(open){left.Element.floorNeighbors.Add(right.Element);right.Element.floorNeighbors.Add(left.Element);}
            }
        }

        private static bool Adjacent(Vector3[] a,Vector3[] b,FloorMeshSlices.Edge[] walls)
        {
            for(int i=0;i<3;i++)for(int j=0;j<3;j++)if(FloorMeshSlices.Shared(new FloorMeshSlices.Edge(a[i],a[(i+1)%3]),
                new FloorMeshSlices.Edge(b[j],b[(j+1)%3]),out var portal)&&FloorMeshSlices.Open(portal,walls))return true;
            return false;
        }

        private IEnumerable<FloorMeshSlices.Edge> Barriers(WallCell[] cells,IEnumerable<InteriorElement> originals)
        {
            foreach(var cell in cells)yield return new FloorMeshSlices.Edge(cell.Start,cell.Start+cell.Delta);
            foreach(var wall in originals.Where(e=>e!=null&&e.IsWall&&e.gameObject.activeInHierarchy&&e.meshFilter?.sharedMesh!=null)) {
                var mesh=wall.meshFilter.sharedMesh;var b=mesh.bounds;
                Vector3 Point(float x,float z)=>_anchor.InverseTransformPoint(wall.transform.TransformPoint(new Vector3(x,b.min.y,z)));
                if(b.size.z<=.4f){yield return new FloorMeshSlices.Edge(Point(b.min.x,-.5f),Point(b.max.x,-.5f));continue;}
                bool tee=mesh.name.StartsWith("SM_Partition_Tintersection_1x1x",StringComparison.Ordinal),corner=mesh.name.StartsWith("SM_Partition_Corner_1x1x",StringComparison.Ordinal);
                if(tee||corner){yield return new FloorMeshSlices.Edge(Point(-.5f,-.5f),Point(.5f,-.5f));yield return new FloorMeshSlices.Edge(Point(tee?0:-.5f,-.5f),Point(tee?0:-.5f,.5f));continue;}
                yield return new FloorMeshSlices.Edge(Point(b.min.x,b.min.z),Point(b.max.x,b.min.z));
                yield return new FloorMeshSlices.Edge(Point(b.max.x,b.min.z),Point(b.max.x,b.max.z));
                yield return new FloorMeshSlices.Edge(Point(b.max.x,b.max.z),Point(b.min.x,b.max.z));
                yield return new FloorMeshSlices.Edge(Point(b.min.x,b.max.z),Point(b.min.x,b.min.z));
            }
        }

        private static bool Equal(SerializedInteriorDesign a,SerializedInteriorDesign b)=>a.materials.Length==b.materials.Length
            &&a.materials.All(m=>b.materials.Any(n=>m.MaterialIndex==n.MaterialIndex&&m.MaterialID==n.MaterialID&&m.ColorIndex==n.ColorIndex));
        private static void Apply(InteriorElement element,SerializedInteriorDesign paint) {if(!Equal(element.Serialize(),paint))element.Deserialize(paint);}
        private static bool ValidMasks(IEnumerable<int> masks,int required=65535) {int all=0;foreach(int mask in masks){if(mask<=0||mask>65535||(all&mask)!=0)return false;all|=mask;}return (all&required)==required;}
        public void Dispose()=>Suspend(false);
    }
}
