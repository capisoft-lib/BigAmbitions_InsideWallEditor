using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace InsideWallEditor
{
    // Floor painting traverses the prefab's baked floorNeighbors graph. Keep that
    // graph and remove only links crossing our new room boundaries, reversibly.
    internal sealed class NativeFloorBoundaries : IDisposable
    {
        private sealed class Cut
        {
            internal InteriorElement From, To;
            internal List<InteriorElement> List;
            internal int Index;
        }

        private readonly Transform _anchor;
        private InteriorElement[] _floors;
        private HashSet<InteriorElement> _floorSet;
        private readonly List<Cut> _cuts = new List<Cut>();
        private readonly List<Cut> _joins = new List<Cut>();
        private bool _hasChanges;
        private readonly Dictionary<InteriorElement,int> _rooms=new Dictionary<InteriorElement,int>();
        private Dictionary<(int,int,int),List<InteriorElement>> _floorBuckets;
        private readonly Dictionary<Mesh,(Vector3[] vertices,int[] triangles)> _floorMeshes=new Dictionary<Mesh,(Vector3[],int[])>();
        internal static NativeFloorBoundaries Active { get; private set; }
        internal int JoinedLinks => _joins.Count;
        internal bool HasChanges=>_hasChanges;

        internal NativeFloorBoundaries(Transform anchor, IEnumerable<InteriorElement> elements)
        {
            _anchor = anchor;
            _floors = elements.Where(e => e != null && e.IsFloor).Distinct().ToArray();
            _floorSet = new HashSet<InteriorElement>(_floors);
            Active = this;
        }

        internal void SetFloors(IEnumerable<InteriorElement> floors)
        {
            Restore();_floors=floors.Where(f=>f!=null&&f.IsFloor).Distinct().ToArray();_floorSet=new HashSet<InteriorElement>(_floors);
        }

        internal int Rebuild(IEnumerable<InteriorElement> added, IEnumerable<InteriorElement> removedNative = null,
            IEnumerable<InteriorElement> originals = null, bool geometryManaged = false)
        {
            Restore();
            var cells = added.Where(e => e != null)
                .Select(e => e.GetComponentInParent<StructuralCellMarker>(true)?.Cell)
                .Where(c => c != null).Distinct().ToArray();
            var removed = (removedNative ?? Array.Empty<InteriorElement>()).Where(w => w != null).Distinct().ToArray();
            _hasChanges = geometryManaged || cells.Length > 0 || removed.Length > 0;
            if (!_hasChanges) return 0;
            if(geometryManaged)return 0; // Visible fragments already have their exact shared-edge graph.
            var centers = _floors.Where(f => f != null).ToDictionary(f => f,
                f => _anchor.InverseTransformPoint(f.meshFilter?.sharedMesh != null
                    ? f.meshFilter.transform.TransformPoint(f.meshFilter.sharedMesh.bounds.center) : f.transform.position));
            if (removed.Length > 0) ReconnectRemovedWalls(centers, cells, removed, originals ?? Array.Empty<InteriorElement>());
            foreach (var floor in _floors)
            {
                if (floor == null || floor.floorNeighbors == null) continue;
                var links = floor.floorNeighbors;
                var a = centers[floor];
                int level = NativeArchitecture.HeightLevel(floor);
                for (int i = links.Count - 1; i >= 0; i--)
                {
                    var neighbor = links[i];
                    if (neighbor == null || !centers.TryGetValue(neighbor, out var b)) continue;
                    // Doorways (including empty frames) delimit rooms for flooring,
                    // irrespective of whether their leaves are open. Windows do too.
                    if (!cells.Any(c => c.level == level
                        && Mathf.Abs(a.y - c.y) < .15f && Mathf.Abs(b.y - c.y) < .15f
                        && CrossesBoundary(a, b, c.Start, c.Start + c.Delta))) continue;
                    _cuts.Add(new Cut { From = floor, To = neighbor, List = links, Index = i });
                    links.RemoveAt(i);
                }
            }
            return _cuts.Count;
        }

        private void ReconnectRemovedWalls(Dictionary<InteriorElement, Vector3> centers, WallCell[] cells,
            InteriorElement[] removed, IEnumerable<InteriorElement> originals)
        {
            var removedSet = new HashSet<InteriorElement>(removed);
            var remaining = originals.Where(w => w != null && w.IsWall && w.gameObject.activeSelf
                && !removedSet.Contains(w) && w.meshFilter?.sharedMesh != null).ToArray();
            // Shipped floor tiles are one-metre modules. Use spatial buckets rather
            // than comparing every pair in large buildings. Never invent distant links.
            var buckets = new Dictionary<(int, int, int), List<InteriorElement>>();
            foreach (var pair in centers)
            {
                var key = (NativeArchitecture.HeightLevel(pair.Key), Mathf.FloorToInt(pair.Value.x + .01f), Mathf.FloorToInt(pair.Value.z + .01f));
                if (!buckets.TryGetValue(key, out var bucket)) buckets[key] = bucket = new List<InteriorElement>();
                bucket.Add(pair.Key);
            }
            foreach (var pair in centers)
            {
                var floor = pair.Key; var a = pair.Value;
                int level = NativeArchitecture.HeightLevel(floor), x = Mathf.FloorToInt(a.x + .01f), z = Mathf.FloorToInt(a.z + .01f);
                for (int dx = -1; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
                {
                    if (!buckets.TryGetValue((level, x + dx, z + dz), out var bucket)) continue;
                    foreach (var neighbor in bucket)
                    {
                        if (floor == neighbor || floor.floorNeighbors == null || floor.floorNeighbors.Contains(neighbor)) continue;
                        var b = centers[neighbor]; float ax = Mathf.Abs(a.x - b.x), az = Mathf.Abs(a.z - b.z);
                        if (Mathf.Abs(a.y - b.y) > .15f || !((Mathf.Abs(ax - 1) < .01f && az < .01f)
                            || (Mathf.Abs(az - 1) < .01f && ax < .01f))) continue;
                        if (!removed.Any(w => CrossesNative(a, b, level, w))
                            || remaining.Any(w => CrossesNative(a, b, level, w))
                            || cells.Any(c => c.level == level && Mathf.Abs(a.y - c.y) < .15f
                                && CrossesBoundary(a, b, c.Start, c.Start + c.Delta))) continue;
                        var list = floor.floorNeighbors;
                        _joins.Add(new Cut { From = floor, To = neighbor, List = list, Index = list.Count });
                        list.Add(neighbor);
                    }
                }
            }
        }

        private bool CrossesNative(Vector3 a, Vector3 b, int level, InteriorElement wall)
        {
            if (NativeArchitecture.HeightLevel(wall) != level) return false;
            var mesh = wall.meshFilter.sharedMesh; var bounds = mesh.bounds;
            var p = wall.transform.InverseTransformPoint(_anchor.TransformPoint(a));
            var q = wall.transform.InverseTransformPoint(_anchor.TransformPoint(b));
            if (Mathf.Abs(p.y - bounds.min.y) > .15f || Mathf.Abs(q.y - bounds.min.y) > .15f) return false;
            if (bounds.size.z <= .4f)
                return CrossesBoundary(p, q, new Vector3(bounds.min.x, 0, -.5f), new Vector3(bounds.max.x, 0, -.5f));
            bool tee = mesh.name.StartsWith("SM_Partition_Tintersection_1x1x", StringComparison.Ordinal);
            bool corner = mesh.name.StartsWith("SM_Partition_Corner_1x1x", StringComparison.Ordinal);
            if (tee || corner)
                return CrossesBoundary(p, q, new Vector3(-.5f, 0, -.5f), new Vector3(.5f, 0, -.5f))
                    || CrossesBoundary(p, q, new Vector3(tee ? 0 : -.5f, 0, -.5f), new Vector3(tee ? 0 : -.5f, 0, .5f));
            // Unknown assemblies remain conservative barriers, especially hall modules.
            bool Inside(Vector3 point) => point.x >= bounds.min.x && point.x <= bounds.max.x
                && point.z >= bounds.min.z && point.z <= bounds.max.z;
            var lo = new Vector3(bounds.min.x, 0, bounds.min.z); var hi = new Vector3(bounds.max.x, 0, bounds.max.z);
            return Inside(p) || Inside(q) || CrossesBoundary(p, q, lo, new Vector3(hi.x, 0, lo.z))
                || CrossesBoundary(p, q, new Vector3(hi.x, 0, lo.z), hi)
                || CrossesBoundary(p, q, hi, new Vector3(lo.x, 0, hi.z))
                || CrossesBoundary(p, q, new Vector3(lo.x, 0, hi.z), lo);
        }

        internal bool TrySelectRectangle(InteriorElement start, InteriorElement end, out List<InteriorElement> result)
        {
            result = null;
            if (!_hasChanges || start == null || end == null || !_floorSet.Contains(start) || !_floorSet.Contains(end)
                || NativeArchitecture.HeightLevel(start) != NativeArchitecture.HeightLevel(end)) return false;
            var bounds = new Bounds(start.transform.position, Vector3.zero);
            bounds.Encapsulate(end.transform.position); bounds.size += new Vector3(.01f, 1, .01f);
            // The vanilla helper starts from END, which paints the opposite room
            // when the pointer crosses a boundary. Keep the user's original anchor.
            result = CollectRoom(start, f => bounds.Contains(f.transform.position));
            return true;
        }

        internal bool TrySelectRoom(InteriorElement start, int materialIndex, out MaterialIndexData.NeighborInfo[] result)
        {
            result = null;
            if (start == null || !_floorSet.Contains(start)) return false;
            // A reunited room can retain different old finishes. Group flooring
            // follows room boundaries rather than stopping at the former colours.
            result = CollectRoom(start, f => true)
                .Where(f => f.materialData != null && f.materialData.Any(m => m != null && m.materialIndex == materialIndex && m.preset != null))
                .Select(f => new MaterialIndexData.NeighborInfo(f, materialIndex)).ToArray();
            return true;
        }

        private List<InteriorElement> CollectRoom(InteriorElement start, Func<InteriorElement, bool> within)
        {
            var result = new List<InteriorElement>(); var seen = new HashSet<InteriorElement>();
            var pending = new Stack<InteriorElement>(); pending.Push(start);
            int level = NativeArchitecture.HeightLevel(start);
            while (pending.Count > 0)
            {
                var floor = pending.Pop();
                if (floor == null || !seen.Add(floor) || !_floorSet.Contains(floor)
                    || NativeArchitecture.HeightLevel(floor) != level || !within(floor)) continue;
                result.Add(floor);
                foreach (var next in floor.floorNeighbors ?? new List<InteriorElement>()) if (next != null && !seen.Contains(next)) pending.Push(next);
            }
            return result;
        }

        internal int RoomAt(Vector3 worldPoint,int level)
            =>FindRoom(worldPoint,level,false);
        internal bool SupportsAt(Vector3 worldPoint,int level)=>FindRoom(worldPoint,level,true)>0;
        private int FindRoom(Vector3 worldPoint,int level,bool includeHidden)
        {
            if(_floorBuckets==null){
                _floorBuckets=new Dictionary<(int,int,int),List<InteriorElement>>();
                foreach(var f in _floors){
                    if(f==null||f.meshFilter?.sharedMesh==null)continue;
                    var box=f.meshFilter.sharedMesh.bounds;var t=f.meshFilter.transform;
                    var bounds=new Bounds(t.TransformPoint(box.center),Vector3.zero);
                    foreach(float x in new[]{box.min.x,box.max.x})foreach(float y in new[]{box.min.y,box.max.y})foreach(float z in new[]{box.min.z,box.max.z})bounds.Encapsulate(t.TransformPoint(new Vector3(x,y,z)));
                    int height=NativeArchitecture.HeightLevel(f);
                    for(int x=Mathf.FloorToInt(bounds.min.x-.002f);x<=Mathf.FloorToInt(bounds.max.x+.002f);x++)
                    for(int z=Mathf.FloorToInt(bounds.min.z-.002f);z<=Mathf.FloorToInt(bounds.max.z+.002f);z++){
                        var key=(height,x,z);if(!_floorBuckets.TryGetValue(key,out var bucket))_floorBuckets[key]=bucket=new List<InteriorElement>();bucket.Add(f);
                    }
                }
            }
            if(!_floorBuckets.TryGetValue((level,Mathf.FloorToInt(worldPoint.x),Mathf.FloorToInt(worldPoint.z)),out var candidates))return 0;
            foreach(var floor in candidates){
                if(floor==null||!includeHidden&&!floor.gameObject.activeInHierarchy||NativeArchitecture.HeightLevel(floor)!=level)continue;
                var filter=floor.meshFilter;var mesh=filter?.sharedMesh;
                if(mesh==null||!mesh.isReadable)continue;
                var point=filter.transform.InverseTransformPoint(worldPoint);var bounds=mesh.bounds;
                if(point.x<bounds.min.x-.001f||point.x>bounds.max.x+.001f||point.z<bounds.min.z-.001f||point.z>bounds.max.z+.001f)continue;
                if(!_floorMeshes.TryGetValue(mesh,out var data))_floorMeshes[mesh]=data=(mesh.vertices,mesh.triangles);
                var vertices=data.vertices;var triangles=data.triangles;bool inside=false;
                for(int i=0;i+2<triangles.Length&&!inside;i+=3){
                    var a=vertices[triangles[i]];var b=vertices[triangles[i+1]];var c=vertices[triangles[i+2]];
                    float Cross(Vector3 u,Vector3 v)=>u.x*v.z-u.z*v.x;
                    float area=Cross(b-a,c-a);if(Mathf.Abs(area)<.000001f)continue;
                    float u=Cross(b-point,c-point)/area,v=Cross(c-point,a-point)/area,w=1-u-v;
                    inside=u>=-.001f&&v>=-.001f&&w>=-.001f;
                }
                if(!inside)continue;
                if(!_rooms.TryGetValue(floor,out int room)){
                    room=_rooms.Count+1;foreach(var neighbor in CollectRoom(floor,f=>true))_rooms[neighbor]=room;
                }
                return room;
            }
            return 0;
        }

        internal void Restore()
        {
            _rooms.Clear();
            _floorBuckets=null;_floorMeshes.Clear();
            // Restore only our own removals. Never replace a neighbor list or
            // overwrite additions from another system while the editor is open.
            for (int i = _cuts.Count - 1; i >= 0; i--)
            {
                var cut = _cuts[i];
                if (cut.From == null || cut.To == null || !ReferenceEquals(cut.From.floorNeighbors, cut.List)
                    || cut.List.Contains(cut.To)) continue;
                cut.List.Insert(Mathf.Min(cut.Index, cut.List.Count), cut.To);
            }
            _cuts.Clear();
            for (int i = _joins.Count - 1; i >= 0; i--)
            {
                var join = _joins[i];
                if (join.From != null && ReferenceEquals(join.From.floorNeighbors, join.List)) join.List.Remove(join.To);
            }
            _joins.Clear();
            _hasChanges = false;
        }

        internal static bool CrossesBoundary(Vector3 a, Vector3 b, Vector3 start, Vector3 end)
        {
            var run = end - start; run.y = 0;
            float length = run.magnitude;
            if (length < .001f) return false;
            var direction = run / length;
            var normal = new Vector3(-direction.z, 0, direction.x);
            float sideA = Vector3.Dot(a - start, normal), sideB = Vector3.Dot(b - start, normal);
            // A diagonal or half-metre wall can run through a native tile centre.
            // Assign ties consistently to one side; do not isolate that whole row
            // or allow traversal through it into both rooms. Tiles stay indivisible.
            if (Mathf.Abs(sideA) < .0001f) sideA = .0001f;
            if (Mathf.Abs(sideB) < .0001f) sideB = .0001f;
            if ((sideA > 0) == (sideB > 0)) return false;
            float t = sideA / (sideA - sideB);
            float along = Vector3.Dot(Vector3.Lerp(a, b, t) - start, direction);
            return along >= -.001f && along <= length + .001f;
        }

        public void Dispose() { Restore(); if (ReferenceEquals(Active, this)) Active = null; }
    }
}
