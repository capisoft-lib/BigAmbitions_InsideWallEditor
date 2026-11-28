using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace InsideWallEditor
{
    // Some native landings are individual floor tiles outside the staircase
    // hierarchy. Keep their identity and state for undo, and repair only the
    // original stair footprint rather than filling arbitrary holes in a house.
    internal sealed class NativeStairRepairs
    {
        private sealed class Stair
        {
            internal GameObject Root;
            internal string Owner;
            internal int Level;
            internal Bounds Bounds;
            internal Vector3[][] Footprint;
            internal InteriorElement[] Landings;
            internal GameObject[] ExtraRails;
        }
        private readonly Transform _anchor;
        private readonly NativeArchitecture _architecture;
        private readonly string _token;
        private readonly InteriorElement[] _flat;
        private readonly Stair[] _stairs;
        private readonly Dictionary<GameObject,bool> _hidden=new Dictionary<GameObject,bool>();
        internal IReadOnlyList<InteriorElement> Floors=>_floors;
        private readonly List<InteriorElement> _floors=new List<InteriorElement>();
        internal int HiddenLandings {get;private set;}

        internal NativeStairRepairs(Transform anchor,InteriorElement[] originals,NativeArchitecture architecture,string token)
        {
            _anchor=anchor;_architecture=architecture;_token=token;
            _flat=originals.Where(e=>e!=null&&e.IsFloor&&e.meshFilter?.sharedMesh!=null
                &&e.meshFilter.sharedMesh.bounds.size.y<.02f&&e.meshFilter.sharedMesh.bounds.size.x<1.02f
                &&e.meshFilter.sharedMesh.bounds.size.z<1.02f).ToArray();
            _stairs=originals.Where(e=>e!=null&&e.IsWall).Select(NativeWallRemoval.StaircaseRoot).Where(r=>r!=null).Distinct()
                .Select(root=>Describe(root,originals)).Where(s=>s!=null).ToArray();
        }

        private Vector3 Center(InteriorElement e)=>_anchor.InverseTransformPoint(e.meshFilter.transform.TransformPoint(e.meshFilter.sharedMesh.bounds.center));
        private float FloorY(int level)=>_flat.Where(e=>NativeArchitecture.HeightLevel(e)==level)
            .Select(e=>Center(e).y).GroupBy(y=>Mathf.Round(y*100)/100).OrderByDescending(g=>g.Count()).Select(g=>g.Key).DefaultIfEmpty(float.NaN).First();

        private Stair Describe(GameObject root,InteriorElement[] originals)
        {
            var owner=root.GetComponentsInChildren<InteriorElement>(true).FirstOrDefault(e=>e.IsWall);
            var floor=root.GetComponentsInChildren<InteriorElement>(true).FirstOrDefault(e=>e.IsFloor);
            var collider=floor?.GetComponent<MeshCollider>();
            if(owner==null||collider?.sharedMesh==null||!collider.sharedMesh.isReadable)return null;
            var mesh=collider.sharedMesh;var vertices=mesh.vertices;var indices=mesh.triangles;var footprint=new List<Vector3[]>();
            for(int i=0;i<indices.Length;i+=3) {
                var triangle=new[]{vertices[indices[i]],vertices[indices[i+1]],vertices[indices[i+2]]}
                    .Select(p=>_anchor.InverseTransformPoint(collider.transform.TransformPoint(p))).ToArray();
                if(Vector3.Cross(triangle[1]-triangle[0],triangle[2]-triangle[0]).y>.0001f)footprint.Add(triangle);
            }
            if(footprint.Count==0)return null;
            var bounds=new Bounds(footprint[0][0],Vector3.zero);foreach(var p in footprint.SelectMany(t=>t))bounds.Encapsulate(p);
            int level=NativeArchitecture.HeightLevel(owner);float low=FloorY(level),high=FloorY(level+1);
            var stair=new Stair {Root=root,Owner=owner.UUID,Level=level,Bounds=bounds,Footprint=footprint.ToArray()};
            stair.Landings=_flat.Where(e=>!e.transform.IsChildOf(root.transform)&&NativeArchitecture.HeightLevel(e)==level)
                .Where(e=>{var p=Center(e);return p.y>low+.15f&&(float.IsNaN(high)||p.y<high-.15f)&&Contains(stair,p);}).ToArray();
            stair.ExtraRails=_anchor.GetComponentsInChildren<MeshFilter>(true)
                .Where(f=>!f.transform.IsChildOf(root.transform)&&f.sharedMesh!=null
                    &&f.sharedMesh.name.IndexOf("Stair",StringComparison.OrdinalIgnoreCase)>=0
                    &&f.GetComponent<InteriorElement>()==null&&f.GetComponent<Renderer>()!=null)
                .Where(f=>{var p=_anchor.InverseTransformPoint(f.transform.TransformPoint(f.sharedMesh.bounds.center));
                    var b=bounds;b.Expand(1);return p.x>=b.min.x&&p.x<=b.max.x&&p.z>=b.min.z&&p.z<=b.max.z
                        &&p.y>=bounds.min.y-.15f&&p.y<=bounds.max.y+1.25f;})
                .Select(f=>f.gameObject).Distinct().ToArray();
            return stair;
        }

        private static bool Contains(Stair stair,Vector3 point)
        {
            foreach(var t in stair.Footprint) {
                float Cross(Vector3 a,Vector3 b)=>a.x*b.z-a.z*b.x;
                float area=Cross(t[1]-t[0],t[2]-t[0]);if(Mathf.Abs(area)<.0001f)continue;
                float u=Cross(point-t[0],t[2]-t[0])/area,v=Cross(t[1]-t[0],point-t[0])/area;
                if(u>=-.005f&&v>=-.005f&&u+v<=1.005f)return true;
            }
            return false;
        }

        internal void Rebuild(Transform parent,IEnumerable<NativeWallRemoval> removals,IEnumerable<int> clearedLevels=null)
        {
            _floors.Clear();HiddenLandings=0;
            var removed=new HashSet<GameObject>(removals.Where(r=>r.IsStaircase).Select(r=>r.RemovedRoot));
            var occupied=new HashSet<(int,int,int)>();
            var cleared=new HashSet<int>(clearedLevels??Enumerable.Empty<int>());
            foreach(var stair in _stairs.Where(s=>removed.Contains(s.Root))) {
                foreach(var landing in stair.Landings){Hide(landing.gameObject);HiddenLandings++;}
                foreach(var rail in stair.ExtraRails)Hide(rail);
                foreach(int level in new[]{stair.Level,stair.Level+1}) {
                    if(level>0&&cleared.Contains(level))continue;
                    float y=FloorY(level);if(float.IsNaN(y))continue;
                    var candidates=_flat.Where(e=>NativeArchitecture.HeightLevel(e)==level&&Mathf.Abs(Center(e).y-y)<.05f).ToArray();
                    if(candidates.Length==0)continue;
                    var origin=Center(candidates[0]);float ox=Mathf.Repeat(Mathf.Round(origin.x*2)/2,1),oz=Mathf.Repeat(Mathf.Round(origin.z*2)/2,1);
                    var present=new HashSet<(int,int)>(candidates.Select(e=>{var p=Center(e);return (Mathf.RoundToInt(p.x-ox),Mathf.RoundToInt(p.z-oz));}));
                    var bounds=stair.Bounds;
                    if((bounds.size.x+2)*(bounds.size.z+2)>512)throw new InvalidOperationException("Native stair footprint exceeds repair limit.");
                    for(int x=Mathf.CeilToInt(bounds.min.x-ox-.01f);x<=Mathf.FloorToInt(bounds.max.x-ox+.01f);x++)
                    for(int z=Mathf.CeilToInt(bounds.min.z-oz-.01f);z<=Mathf.FloorToInt(bounds.max.z-oz+.01f);z++) {
                        var point=new Vector3(x+ox,y,z+oz);
                        if(!Contains(stair,point)||present.Contains((x,z))||!occupied.Add((level,Mathf.RoundToInt(point.x*2),Mathf.RoundToInt(point.z*2))))continue;
                        var finish=candidates.OrderBy(e=>(Center(e)-point).sqrMagnitude).First();
                        string uuid="insidewalleditor:"+_token+":repair:"+WallEditorRuntime.HashAddress(stair.Owner)+":"+level+":"+x+":"+z;
                        _floors.Add(_architecture.BuildFloorTile(parent,point,level,uuid,finish));
                    }
                }
            }
        }

        private void Hide(GameObject go){if(!_hidden.ContainsKey(go))_hidden.Add(go,go.activeSelf);go.SetActive(false);}
        internal InteriorElement OwnerFor(Transform hit)
        {
            var stair=_stairs.FirstOrDefault(s=>s.Root!=null&&s.Root.activeSelf&&(hit.IsChildOf(s.Root.transform)
                ||s.Landings.Any(e=>hit.IsChildOf(e.transform))||s.ExtraRails.Any(go=>hit.IsChildOf(go.transform))));
            return stair?.Root.GetComponentsInChildren<InteriorElement>(true).FirstOrDefault(e=>e.UUID==stair.Owner);
        }
        internal void Restore(){foreach(var pair in _hidden)if(pair.Key!=null)pair.Key.SetActive(pair.Value);_hidden.Clear();_floors.Clear();}
    }
}
