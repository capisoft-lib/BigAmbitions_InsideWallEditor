using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Experimental.AI;
using Unity.Collections;
using Unity.AI.Navigation;
using BigAmbitions.InteriorDesigner.InteriorElements;

namespace InsideWallEditor
{
    internal enum BuildingPartKind { Staircase, Landing, Railing, Floor, FloorOpening }
    internal enum StairShape { WithLanding = 0, Straight = 1 }
    internal enum RailingStyle { WoodBalusters = 0, HorizontalMetal = 1, Glass = 2 }

    [Serializable]
    internal sealed class BuildingPart
    {
        public string id = Guid.NewGuid().ToString("N");
        public BuildingPartKind kind;
        public float x, y, z;
        public int level, turn;
        public float rise = 3.5f;
        public StairShape stairShape;
        public float width = 2;
        public RailingStyle railingStyle;
        [JsonIgnore] internal Vector3 Position => new Vector3(x,y,z);
        [JsonIgnore] internal Quaternion Rotation => Quaternion.Euler(0,turn*90,0);
        internal BuildingPart Clone() => (BuildingPart)MemberwiseClone();
        internal void Validate()
        {
            if (id == null || id.Length != 32 || !Guid.TryParseExact(id,"N",out _)
                || !Enum.IsDefined(typeof(BuildingPartKind),kind) || level<0 || level>8 || turn<0 || turn>3
                || !Enum.IsDefined(typeof(StairShape),stairShape) || !Enum.IsDefined(typeof(RailingStyle),railingStyle)
                || !Finite(width) || (width!=1 && width!=1.5f && width!=2 && width!=3)
                || (kind!=BuildingPartKind.Staircase && stairShape!=StairShape.WithLanding)
                || !Finite(x) || !Finite(y) || !Finite(z) || !Finite(rise)
                || Mathf.Abs(x)>10000 || Mathf.Abs(z)>10000 || Mathf.Abs(y)>1000 || rise<.25f || rise>6
                || x*2!=Math.Round(x*2) || z*2!=Math.Round(z*2))
                throw new InvalidOperationException("Invalid architectural part.");
            if((kind==BuildingPartKind.Floor||kind==BuildingPartKind.FloorOpening)
                &&(level>1||kind==BuildingPartKind.FloorOpening&&level!=1||width!=1||turn!=0||rise!=.25f
                    ||x-.5f!=Math.Round(x-.5f)||z-.5f!=Math.Round(z-.5f)
                    ||level==0&&Mathf.Abs(y)>.1f||level==1&&(y<2.2f||y>6)))
                throw new InvalidOperationException("Invalid floor tile or stair opening.");
        }
        private static bool Finite(float f)=>!float.IsInfinity(f)&&!float.IsNaN(f);
    }

    internal sealed class BuildingPartMarker : MonoBehaviour { internal BuildingPart Part; }

    // Keep the shipped stair mesh, collision ramps, landing, railing and paint surfaces together.
    internal sealed class NativeBuildingParts
    {
        private readonly GameObject _stairs, _straightStairs;
        private readonly InteriorElement _floor, _wall;
        private readonly Material _rail, _metal, _glass;
        private static readonly System.Reflection.FieldInfo FloorMaterials=typeof(InteriorElement).GetField("_originalMaterials",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
        internal NativeBuildingParts(GameObject house, GameObject straightHouse, InteriorElement floor, InteriorElement wall)
        {
            _stairs=house.transform.Find("FirstFloor/SM_BH_001_Stairs")?.gameObject
                ?? throw new InvalidOperationException("Missing native house staircase.");
            _straightStairs=straightHouse?.transform.Find("FirstFloor/SM_BH_006_Stairs")?.gameObject;
            _floor=floor;_wall=wall;
            _rail=_stairs.transform.Find("StairsHandle").GetComponent<Renderer>().sharedMaterial;
            var materials=(straightHouse??house).GetComponentsInChildren<Renderer>(true).SelectMany(r=>r.sharedMaterials)
                .Where(m=>m!=null).Distinct().ToArray();
            _metal=materials.FirstOrDefault(m=>m.name.StartsWith("M_AluminiumWindows",StringComparison.Ordinal))
                ?? materials.FirstOrDefault(m=>m.name.StartsWith("M_MetalWindows",StringComparison.Ordinal));
            _glass=materials.FirstOrDefault(m=>m.name.StartsWith("M_GlassTransparentBuildings",StringComparison.Ordinal))
                ?? materials.FirstOrDefault(m=>m.name.StartsWith("M_GlassWall",StringComparison.Ordinal));
        }

        internal Vector3 Size(BuildingPart part)=>part.kind==BuildingPartKind.Floor||part.kind==BuildingPartKind.FloorOpening?new Vector3(1,.025f,1):part.kind==BuildingPartKind.Staircase
            ?part.stairShape==StairShape.Straight?new Vector3(6.2f,part.rise+1.1f,part.width*1.16f+.04f)
                :new Vector3(6.2f,part.rise+1,8.5f):part.kind==BuildingPartKind.Landing
            ?new Vector3(2,part.rise,2):new Vector3(2.1f,1.05f,.15f);

        internal Vector3 UpperExit(BuildingPart part) => StairEnd(part, true);
        internal Vector3 LowerExit(BuildingPart part) => StairEnd(part, false);

        private Vector3 StairEnd(BuildingPart part, bool upper)
        {
            bool straight=part.stairShape==StairShape.Straight;var template=straight?_straightStairs:_stairs;
            var ramp=template.transform.Find(straight?"StairsFloor":"StairsFloors").GetComponent<MeshCollider>();
            var scale=straight?new Vector3(1,part.rise/3.5f,part.width/3.5f):new Vector3(1,part.rise/3.5f,1);
            var offset=straight?new Vector3(-3.0662f,0,.016621f*part.width/3.5f):new Vector3(3,0,4);
            var points=ramp.sharedMesh.vertices.Select(v=>part.Position+part.Rotation*(offset+Vector3.Scale(template.transform.InverseTransformPoint(ramp.transform.TransformPoint(v)),scale))).ToArray();
            float y=upper ? points.Max(p=>p.y) : points.Min(p=>p.y);
            var exits=points.Where(p=>Mathf.Abs(p.y-y)<=.02f).ToArray();
            return exits.Aggregate(Vector3.zero,(a,b)=>a+b)/exits.Length;
        }

        internal WallGeometryResult Build(Transform parent,BuildingPart part,string token,InteriorElement context,Transform anchor)
        {
            part.Validate();
            var root=new GameObject("InsideWallEditor "+part.kind);root.SetActive(false);
            root.transform.SetParent(parent,false);root.transform.localPosition=part.Position;root.transform.localRotation=part.Rotation;
            root.AddComponent<BuildingPartMarker>().Part=part.Clone();
            var result=new WallGeometryResult {Root=root};
            try {
                if(part.kind==BuildingPartKind.Staircase) {
                    bool straight=part.stairShape==StairShape.Straight;
                    var template=straight?_straightStairs:_stairs;
                    if(template==null)throw new InvalidOperationException("Missing native straight staircase.");
                    var clone=UnityEngine.Object.Instantiate(template,root.transform,false);
                    clone.transform.localPosition=straight?new Vector3(-3.0662f,0,.016621f*part.width/3.5f):new Vector3(3,0,4);
                    clone.transform.localRotation=Quaternion.identity;
                    clone.transform.localScale=straight?new Vector3(1,part.rise/3.5f,part.width/3.5f):new Vector3(1,part.rise/3.5f,1);
                    if(straight) {
                        var originalHandle=clone.transform.Find("StairsHandle");if(originalHandle!=null)originalHandle.gameObject.SetActive(false);
                        foreach(float side in new[]{-1f,1f}) {
                            float z=side*(part.width/2+.035f);
                            BuildRailing(root.transform,new Vector3(-2.9f,.3f*part.rise/3.5f,z),new Vector3(2.9f,part.rise,z),part.railingStyle);
                        }
                    }
                    var elements=clone.GetComponentsInChildren<InteriorElement>(true);
                    for(int i=0;i<elements.Length;i++) {
                        NativeArchitecture.Prepare(elements[i],"insidewalleditor:"+token+":part:"+part.id+":"+i,part.level,context,false);
                        // These colliders also carry the walking ramp. Preserve them, even
                        // though they are not all listed in the prefab's restOfColliders.
                        foreach(var collider in elements[i].GetComponents<Collider>())if(!collider.isTrigger&&collider!=elements[i].wallPaintingCollider)collider.enabled=true;
                        result.Elements.Add(elements[i]);
                    }
                    var ramp=clone.transform.Find(straight?"StairsFloor":"StairsFloors").GetComponent<MeshCollider>();
                    root.AddComponent<StairOpening>().Initialize(ramp,part,anchor);
                } else if(part.kind==BuildingPartKind.Landing) {
                    var body=Cube(root.transform,new Vector3(0,part.rise/2-.03f,0),new Vector3(2,part.rise-.06f,2),
                        _wall.elementRenderer.sharedMaterials[0]);
                    body.name="Landing body";
                    int index=0;
                    for(int x=0;x<2;x++)for(int z=0;z<2;z++) {
                        var tile=UnityEngine.Object.Instantiate(_floor.gameObject,root.transform,false);
                        tile.name="Landing floor";tile.transform.localRotation=Quaternion.identity;tile.transform.localScale=Vector3.one;
                        var element=tile.GetComponent<InteriorElement>();var b=element.meshFilter.sharedMesh.bounds;
                        tile.transform.localPosition=new Vector3(x-.5f,part.rise,z-.5f)-b.center;
                        NativeArchitecture.Prepare(element,"insidewalleditor:"+token+":part:"+part.id+":"+index++,part.level,context,false);
                        foreach(var c in tile.GetComponents<Collider>())if(!c.isTrigger)c.enabled=true;
                        result.Elements.Add(element);
                    }
                } else if(part.kind==BuildingPartKind.Floor) {
                    // Copy the native resources into a fresh renderer. Donor player
                    // prefabs can retain static-batch links to the original house.
                    var tile=new GameObject("Constructed floor");tile.transform.SetParent(root.transform,false);tile.layer=_floor.gameObject.layer;
                    var filter=tile.AddComponent<MeshFilter>();filter.sharedMesh=_floor.meshFilter.sharedMesh;
                    tile.transform.localPosition=-filter.sharedMesh.bounds.center;
                    var renderer=tile.AddComponent<MeshRenderer>();renderer.sharedMaterials=_floor.elementRenderer.sharedMaterials.ToArray();
                    renderer.shadowCastingMode=part.level>0?UnityEngine.Rendering.ShadowCastingMode.TwoSided:_floor.elementRenderer.shadowCastingMode;renderer.receiveShadows=_floor.elementRenderer.receiveShadows;
                    renderer.renderingLayerMask=_floor.elementRenderer.renderingLayerMask;
                    var collider=tile.AddComponent<MeshCollider>();collider.sharedMesh=filter.sharedMesh;
                    var element=tile.AddComponent<InteriorElement>();element.type=_floor.type;element.stepSound=_floor.stepSound;
                    element.meshFilter=filter;element.elementRenderer=renderer;element.restOfColliders=new Collider[]{collider};
                    var finish=InteriorElementsHelper.PresetsDictionary.Values.FirstOrDefault(p=>p.name=="Floor_Default");
                    if(finish==null)throw new InvalidOperationException("Native floor finish missing.");
                    element.materialData=_floor.materialData.Select(slot=>new MaterialIndexData {materialIndex=slot.materialIndex,preset=finish,colorIndex=0,
                        customForwardDirection=slot.customForwardDirection,wallNeighbors=new List<MaterialIndexData.NeighborInfo>()}).ToArray();
                    NativeArchitecture.Prepare(element,"insidewalleditor:"+token+":part:"+part.id+":0",part.level,context,false);
                    FloorMaterials?.SetValue(element,renderer.sharedMaterials.ToArray());
                    result.Elements.Add(element);
                } else if(part.kind==BuildingPartKind.FloorOpening) {
                    root.AddComponent<StairOpening>().InitializeRectangle(part.Position,Vector2.one);
                } else {
                    BuildRailing(root.transform,new Vector3(-1,0,0),new Vector3(1,0,0),part.railingStyle);
                }
                root.SetActive(true);
                foreach(var element in result.Elements)NativeArchitecture.PaintDefaults(element);
                foreach(var renderer in root.GetComponentsInChildren<Renderer>(true).Where(r=>r.GetComponent<InteriorElement>()==null)) {
                    var properties=new MaterialPropertyBlock();renderer.GetPropertyBlock(properties);
                    properties.SetFloat("_heightLevel",part.level);properties.SetFloat("_IsExteriorWall",0);
                    renderer.SetPropertyBlock(properties);
                }
                return result;
            } catch {NativeArchitecture.Destroy(root);throw;}
        }

        private void BuildRailing(Transform parent,Vector3 start,Vector3 end,RailingStyle style)
        {
            var material=style==RailingStyle.WoodBalusters?_rail:_metal;
            if(material==null||(style==RailingStyle.Glass&&_glass==null))
                throw new InvalidOperationException("Missing native railing material.");
            Beam(parent,start+Vector3.up,end+Vector3.up,.08f,.1f,material);
            float run=new Vector2(end.x-start.x,end.z-start.z).magnitude;
            int bays=Mathf.Max(1,Mathf.CeilToInt(run/(style==RailingStyle.WoodBalusters?.33f:1)));
            for(int i=0;i<=bays;i++) {
                var basePoint=Vector3.Lerp(start,end,(float)i/bays);
                Cube(parent,basePoint+Vector3.up*.49f,new Vector3(.055f,.98f,.055f),material);
            }
            if(style==RailingStyle.HorizontalMetal) {
                foreach(float y in new[]{.3f,.55f,.8f})
                    Beam(parent,start+Vector3.up*y,end+Vector3.up*y,.035f,.035f,material);
            } else if(style==RailingStyle.Glass) {
                for(int i=0;i<bays;i++) {
                    var a=Vector3.Lerp(start,end,(i+.04f)/bays);
                    var b=Vector3.Lerp(start,end,(i+.96f)/bays);
                    GlassPanel(parent,a,b,_glass);
                }
            }
        }

        private static void Beam(Transform parent,Vector3 start,Vector3 end,float height,float depth,Material material)
        {
            var beam=Cube(parent,(start+end)/2,new Vector3((end-start).magnitude,height,depth),material);
            beam.transform.localRotation=Quaternion.FromToRotation(Vector3.right,end-start);
        }

        private static void GlassPanel(Transform parent,Vector3 start,Vector3 end,Material material)
        {
            // A sheared prism keeps the panel posts vertical on an inclined flight.
            // Rotating a rectangular cube would push its lower corners through steps.
            var corners=new[]{start+Vector3.up*.12f,end+Vector3.up*.12f,end+Vector3.up*.92f,start+Vector3.up*.92f};
            var vertices=new List<Vector3>();var triangles=new List<int>();var uv=new List<Vector2>();
            void Face(Vector3 a,Vector3 b,Vector3 c,Vector3 d) {
                int n=vertices.Count;vertices.AddRange(new[]{a,b,c,d});
                uv.AddRange(new[]{Vector2.zero,Vector2.right,Vector2.one,Vector2.up});
                triangles.AddRange(new[]{n,n+1,n+2,n,n+2,n+3});
            }
            var offset=Vector3.forward*.0125f;
            Face(corners[0]+offset,corners[1]+offset,corners[2]+offset,corners[3]+offset);
            Face(corners[1]-offset,corners[0]-offset,corners[3]-offset,corners[2]-offset);
            for(int i=0;i<4;i++) {
                var a=corners[i];var b=corners[(i+1)%4];Face(a-offset,b-offset,b+offset,a+offset);
            }
            var mesh=new Mesh {name="InsideWallEditor glass railing"};
            mesh.SetVertices(vertices);mesh.SetTriangles(triangles,0);mesh.SetUVs(0,uv);mesh.RecalculateNormals();mesh.RecalculateBounds();
            var resources=parent.GetComponent<BuildingPartResources>()??parent.gameObject.AddComponent<BuildingPartResources>();
            resources.Meshes.Add(mesh);
            var go=new GameObject("Glass infill");go.transform.SetParent(parent,false);
            var filter=go.AddComponent<MeshFilter>();filter.sharedMesh=mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial=material;
            go.AddComponent<MeshCollider>().sharedMesh=mesh;
            int mask=Helpers.LayerHelper.wallsLayerMask;int layer=0;while(layer<31&&(mask&(1<<layer))==0)layer++;
            go.layer=layer<31?layer:parent.gameObject.layer;
        }

        private static GameObject Cube(Transform parent,Vector3 center,Vector3 size,Material material)
        {
            var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);cube.transform.SetParent(parent,false);
            cube.transform.localPosition=center;cube.transform.localScale=size;
            cube.GetComponent<Renderer>().sharedMaterial=material;
            int mask=Helpers.LayerHelper.wallsLayerMask;int layer=0;while(layer<31&&(mask&(1<<layer))==0)layer++;
            cube.layer=layer<31?layer:parent.gameObject.layer;
            if(parent.GetComponent<BuildingPartMarker>()?.Part.kind==BuildingPartKind.Railing) {
                var obstacle=cube.AddComponent<NavMeshObstacle>();obstacle.shape=NavMeshObstacleShape.Box;
                obstacle.size=Vector3.one;obstacle.carving=true;obstacle.carveOnlyStationary=true;
            }
            return cube;
        }
    }

    internal sealed class BuildingPartResources : MonoBehaviour
    {
        internal readonly List<Mesh> Meshes=new List<Mesh>();
        private void OnDestroy(){foreach(var mesh in Meshes)NativeArchitecture.Destroy(mesh);}
    }

    internal sealed class StairOpening : MonoBehaviour
    {
        private Vector3[][] _triangles;
        private float _floor;
        private bool _manual;
        private Vector2 _center,_size;
        internal void InitializeRectangle(Vector3 center,Vector2 size){_manual=true;_floor=center.y;_center=new Vector2(center.x,center.z);_size=size;}
        internal void Initialize(MeshCollider ramp,BuildingPart part,Transform anchor)
        {
            var mesh=ramp.sharedMesh;var vertices=mesh.vertices;var indices=mesh.triangles;
            var triangles=new List<Vector3[]>();_floor=part.y+part.rise;
            for(int i=0;i<indices.Length;i+=3) {
                var points=new[]{vertices[indices[i]],vertices[indices[i+1]],vertices[indices[i+2]]}
                    .Select(v=>anchor.InverseTransformPoint(ramp.transform.TransformPoint(v))).ToArray();
                var normal=Vector3.Cross(points[1]-points[0],points[2]-points[0]);
                // Vertical side faces and the underside do not define a stairwell.
                if(normal.y<=.001f || points.Average(p=>p.y)<=part.y+.05f || points.Min(p=>p.y)>=_floor-.15f)continue;
                triangles.Add(points);
            }
            _triangles=triangles.ToArray();
        }
        internal bool Cuts(Vector3 point)
        {
            if(Mathf.Abs(point.y-_floor)>.15f)return false;
            if(_manual)return Mathf.Abs(point.x-_center.x)<_size.x/2+.0001f&&Mathf.Abs(point.z-_center.y)<_size.y/2+.0001f;
            foreach(var triangle in _triangles) {
                var a=new Vector2(triangle[0].x,triangle[0].z);var b=new Vector2(triangle[1].x,triangle[1].z);
                var c=new Vector2(triangle[2].x,triangle[2].z);var p=new Vector2(point.x,point.z);
                float Cross(Vector2 u,Vector2 v)=>u.x*v.y-u.y*v.x;
                float area=Cross(b-a,c-a);if(Mathf.Abs(area)<.0001f)continue;
                float u=Cross(p-a,c-a)/area,v=Cross(b-a,p-a)/area;
                if(u>=-.0001f&&v>=-.0001f&&u+v<=1.0001f)return true;
            }
            return false;
        }
    }

    // Replace only this house's own native surface; restore its exact original
    // data on detach. No global NavMesh.RemoveAllNavMeshData call is allowed.
    internal sealed class HouseNavigation : IDisposable
    {
        internal const float GateHeightTolerance = .65f;

        internal static bool NearGate(Vector3 point, List<Vector3> gates)
        {
            if (gates == null) return false;
            for (int i = 0; i < gates.Count; i++)
            {
                var delta = point - gates[i];
                if (delta.x * delta.x + delta.z * delta.z <= 12f * 12f) return true;
            }
            return false;
        }

        private static bool KeepPlotVertex(Vector3 point, List<Vector3> gates)
            => Mathf.Abs(point.y) <= .35f || (Mathf.Abs(point.y) <= GateHeightTolerance && NearGate(point, gates));

        private readonly NavMeshSurface _surface;
        private readonly NavMeshData _original;
        private NavMeshData _owned;
        private Mesh _plotGround;
        private string _signature;
        internal bool HasCustomSurface => _owned != null;

        internal HouseNavigation(Transform anchor)
        {
            _surface=anchor.GetComponentInChildren<NavMeshSurface>(true);
            _original=_surface!=null?_surface.navMeshData:null;
        }
        internal void Rebuild(Transform anchor,IEnumerable<BuildingPart> parts,IEnumerable<InteriorElement> floors,IEnumerable<string> removedStairs,
            IEnumerable<WallCell> walls=null,IEnumerable<string> removedWalls=null,IEnumerable<int> clearedLevels=null)
        {
            var navigationParts=parts.OrderBy(p=>p.id,StringComparer.Ordinal).ToArray();
            var stairsRemoved=removedStairs.OrderBy(id=>id,StringComparer.Ordinal).ToArray();
            var cleared=(clearedLevels??Enumerable.Empty<int>()).OrderBy(l=>l).ToArray();
            // A railing alone can carve the original surface. Once we bake floors,
            // its colliders also enter the bake and must invalidate it on removal.
            if(!navigationParts.Any(p=>p.kind!=BuildingPartKind.Railing) && stairsRemoved.Length==0
                && !(_surface!=null && cleared.Any(l=>l>0))){Restore();_signature=null;return;}
            // Walls and stair geometry both change the bake. IDs alone leave an
            // obsolete path through a new wall, or omit a newly opened passage.
            // Serialize separate fields to avoid concatenation collisions, and
            // omit paint state so repainting does not trigger an expensive bake.
            string signature=JsonConvert.SerializeObject(new {
                parts=navigationParts,removedStairs=stairsRemoved,
                walls=(walls??Enumerable.Empty<WallCell>()).OrderBy(c=>c.Key,StringComparer.Ordinal).ToArray(),
                removedWalls=(removedWalls??Enumerable.Empty<string>()).OrderBy(id=>id,StringComparer.Ordinal).ToArray(),
                clearedLevels=cleared
            });
            if(signature==_signature)return;
            if(_surface==null)throw new InvalidOperationException("This house has no native navigation surface.");
            var floorSet=new HashSet<InteriorElement>(floors??Enumerable.Empty<InteriorElement>());
            var sources=new List<NavMeshBuildSource>();
            // The native city bake extends beyond the editable floors to the street.
            // Keep the ground reached from the property's entrances, including its
            // gaps around fences and pools. The editable storeys are baked below.
            if (_owned == null && _plotGround == null && _original != null
                && anchor.GetComponentInParent<CityHamptonsHouseController>(true) is CityHamptonsHouseController house
                && house.entranceDoors != null)
                _plotGround = ReadPlotGround(house);
            if (_plotGround != null)
                sources.Add(new NavMeshBuildSource { shape=NavMeshBuildSourceShape.Mesh, sourceObject=_plotGround,
                    transform=Matrix4x4.TRS(_surface.transform.position, _surface.transform.rotation, Vector3.one) });
            foreach(var collider in anchor.GetComponentsInChildren<Collider>(true)) {
                if(collider.isTrigger)continue;
                var element=collider.GetComponentInParent<InteriorElement>(true);
                // Old objects can survive until Unity finishes the frame. A hidden
                // storey, in contrast, still owns its registered surfaces.
                if (element != null && !string.IsNullOrEmpty(element.UUID)
                    && element.UUID.StartsWith("insidewalleditor:", StringComparison.Ordinal))
                {
                    InteriorElementsHelper.InteriorElementsCache.TryGetValue(element.UUID, out var current);
                    if (current != null ? current != element : !element.gameObject.activeInHierarchy) continue;
                }
                bool floor=element!=null&&floorSet.Contains(element);
                var nativeStairs=NativeWallRemoval.StaircaseRoot(element);
                bool wall=element!=null&&element.IsWall&&element.gameObject.activeSelf&&(nativeStairs==null||nativeStairs.activeSelf);
                // Door selection boxes and placement grids can cover the entire aperture.
                // Only the module's structural colliders belong in the wall bake.
                if (wall)
                {
                    if (element.restOfColliders?.Length > 0)
                    {
                        if (!element.restOfColliders.Contains(collider)) continue;
                    }
                    else if (!(collider is BoxCollider) || collider.gameObject != element.gameObject
                        || !collider.enabled || element.doorController != null
                        || element.GetComponentInParent<StructuralCellMarker>(true)?.Cell?.kind == WallPieceKind.Door)
                        continue;
                }
                if(!floor&&!wall&&(!collider.enabled||!collider.gameObject.activeInHierarchy))continue;
                if(element!=null&&element.IsFloor&&!floor&&collider.GetComponentInParent<BuildingPartMarker>()==null)continue;
                if(element==null&&collider.GetComponentInParent<BuildingPartMarker>()==null)continue;
                if(element!=null&&collider==element.wallPaintingCollider)continue;
                var source=new NavMeshBuildSource {transform=collider.transform.localToWorldMatrix,area=0};
                if(collider is MeshCollider mesh&&mesh.sharedMesh!=null){source.shape=NavMeshBuildSourceShape.Mesh;source.sourceObject=mesh.sharedMesh;}
                else if(collider is BoxCollider box){source.shape=NavMeshBuildSourceShape.Box;source.size=box.size;source.transform*=Matrix4x4.Translate(box.center);}
                else continue;
                sources.Add(source);
            }
            var bounds=new Bounds(_surface.transform.InverseTransformPoint(anchor.position),Vector3.one);
            if (_plotGround != null) bounds.Encapsulate(_plotGround.bounds);
            // Hidden renderers and selection meshes do not define the walkable plot.
            var worldToBake = Matrix4x4.TRS(_surface.transform.position, _surface.transform.rotation, Vector3.one).inverse;
            foreach (var source in sources)
            {
                var box = source.sourceObject is Mesh mesh ? mesh.bounds : new Bounds(Vector3.zero, source.size);
                var toBake = worldToBake * source.transform;
                for (int i = 0; i < 8; i++)
                    bounds.Encapsulate(toBake.MultiplyPoint3x4(new Vector3(
                        (i & 1) == 0 ? box.min.x : box.max.x, (i & 2) == 0 ? box.min.y : box.max.y,
                        (i & 4) == 0 ? box.min.z : box.max.z)));
            }
            bounds.Expand(4);
            var settings=_surface.GetBuildSettings();settings.agentClimb=Mathf.Max(settings.agentClimb,.3f);
            var local=NavMeshBuilder.BuildNavMeshData(settings,sources,bounds,_surface.transform.position,_surface.transform.rotation);
            if(local==null)throw new InvalidOperationException("Cannot build house staircase navigation.");
            _surface.RemoveData();var previous=_owned;_owned=local;_surface.navMeshData=local;_surface.AddData();
            NativeArchitecture.Destroy(previous);_signature=signature;
        }
        private void Restore(){if(_surface!=null&&_owned!=null){_surface.RemoveData();_surface.navMeshData=_original;_surface.AddData();}NativeArchitecture.Destroy(_owned);_owned=null;}
        private Mesh ReadPlotGround(CityHamptonsHouseController house)
        {
            var frame = Matrix4x4.TRS(_surface.transform.position, _surface.transform.rotation, Vector3.one);
            var inverse = frame.inverse;
            var points = new List<Vector3>();
            var triangles = new List<int>();
            using var query = new NavMeshQuery(NavMeshWorld.GetDefaultWorld(), Allocator.TempJob);
            using var vertices = new NativeArray<Vector3>(6, Allocator.Temp);
            using var neighbors = new NativeArray<PolygonId>(64, Allocator.Temp);
            var queue = new Queue<PolygonId>();
            var visited = new HashSet<PolygonId>();
            var gates = new List<Vector3>();
            foreach (var door in house.entranceDoors)
            {
                if (door == null || door.doorTransform == null) continue;
                gates.Add(inverse.MultiplyPoint3x4(door.doorTransform.position));
                var seed = query.MapLocation(door.doorTransform.position, new Vector3(2,1,2), _surface.agentTypeID);
                if (query.IsValid(seed.polygon)) queue.Enqueue(seed.polygon);
            }
            while (queue.Count != 0)
            {
                var polygon = queue.Dequeue();
                if (!visited.Add(polygon) || query.GetPolygonType(polygon) != NavMeshPolyTypes.Ground
                    || query.PolygonLocalToWorldMatrix(polygon) != frame) continue;
                var status = query.GetEdgesAndNeighbors(polygon, vertices, neighbors, default, out int count, out int adjacent);
                if ((status & PathQueryStatus.Success) == 0) continue;
                for (int i=0; i<Math.Min(neighbors.Length,adjacent); i++) queue.Enqueue(neighbors[i]);
                // The upper deck and the original stairs must disappear when demolished.
                int start = points.Count;
                for (int i=0; i<count; i++)
                {
                    var point = inverse.MultiplyPoint3x4(vertices[i]);
                    if (!KeepPlotVertex(point, gates)) break;
                    points.Add(point);
                }
                if (points.Count - start != count) { points.RemoveRange(start,points.Count-start); continue; }
                for (int i=2; i<count; i++) { triangles.Add(start); triangles.Add(start+i-1); triangles.Add(start+i); }
            }
            if (triangles.Count == 0) return null;
            var mesh = new Mesh { name="InsideWallEditor native plot ground", indexFormat=UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.SetVertices(points); mesh.SetTriangles(triangles,0);
            return mesh;
        }
        public void Dispose(){Restore();NativeArchitecture.Destroy(_plotGround);_plotGround=null;}
    }
}
