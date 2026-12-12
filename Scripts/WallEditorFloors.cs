using System;
using System.Collections.Generic;
using System.Linq;
using BigAmbitions.InputSystem;
using BigAmbitions.InteriorDesigner;
using Buildings;
using Helpers;
using UnityEngine;

namespace InsideWallEditor
{
    internal enum FloorEditKind { Draw, Opening, Remove }

    // A projected copy of the real native ground footprint. Bounds alone include
    // pools and missing corners; require actual triangles at every tile sample.
    internal sealed class FloorBuildGrid
    {
        private readonly HashSet<(int,int)> _plot=new HashSet<(int,int)>();
        internal readonly float UpperHeight;
        internal FloorBuildGrid(Transform anchor,IEnumerable<InteriorElement> originals)
        {
            var floors=originals.Where(e=>e!=null&&e.IsFloor&&e.meshFilter?.sharedMesh!=null).ToArray();
            UpperHeight=floors.Where(e=>NativeArchitecture.HeightLevel(e)==1&&e.meshFilter.sharedMesh.bounds.size.y<.02f)
                .Select(e=>anchor.InverseTransformPoint(e.meshFilter.transform.TransformPoint(e.meshFilter.sharedMesh.bounds.center)).y)
                .GroupBy(y=>Mathf.Round(y*100)/100).OrderByDescending(g=>g.Count()).Select(g=>g.Key).DefaultIfEmpty(3.5f).First();
            var buckets=new Dictionary<(int,int),List<Vector2[]>>();
            foreach(var e in floors) {
                var mesh=e.meshFilter.sharedMesh;if(!mesh.isReadable)continue;
                float y=anchor.InverseTransformPoint(e.meshFilter.transform.TransformPoint(mesh.bounds.center)).y;
                if(Mathf.Abs(y)>.12f||mesh.bounds.size.y>.12f)continue;
                var vertices=mesh.vertices.Select(p=>anchor.InverseTransformPoint(e.meshFilter.transform.TransformPoint(p))).ToArray();
                var indices=mesh.triangles;
                for(int i=0;i<indices.Length;i+=3) {
                    var triangle=new[]{vertices[indices[i]],vertices[indices[i+1]],vertices[indices[i+2]]}.Select(p=>new Vector2(p.x,p.z)).ToArray();
                    if(Mathf.Abs(Cross(triangle[1]-triangle[0],triangle[2]-triangle[0]))<.0001f)continue;
                    int x0=Mathf.FloorToInt(triangle.Min(p=>p.x)),x1=Mathf.CeilToInt(triangle.Max(p=>p.x))-1;
                    int z0=Mathf.FloorToInt(triangle.Min(p=>p.y)),z1=Mathf.CeilToInt(triangle.Max(p=>p.y))-1;
                    if(x1-x0>128||z1-z0>128)throw new InvalidOperationException("Unexpected native floor bounds.");
                    for(int x=x0;x<=x1;x++)for(int z=z0;z<=z1;z++) {
                        if(!buckets.TryGetValue((x,z),out var list))buckets[(x,z)]=list=new List<Vector2[]>();list.Add(triangle);
                    }
                }
            }
            foreach(var bucket in buckets) {
                var p=new Vector2(bucket.Key.Item1+.5f,bucket.Key.Item2+.5f);
                var samples=new[]{p,p+new Vector2(-.49f,-.49f),p+new Vector2(-.49f,.49f),p+new Vector2(.49f,-.49f),p+new Vector2(.49f,.49f)};
                if(samples.All(s=>bucket.Value.Any(t=>Contains(t,s))))_plot.Add(bucket.Key);
            }
        }
        internal bool Contains(int x,int z)=>_plot.Contains((x,z));
        internal float Height(int level)=>(level==0?0:UpperHeight)+.0125f;
        private static float Cross(Vector2 a,Vector2 b)=>a.x*b.y-a.y*b.x;
        private static bool Contains(Vector2[] t,Vector2 p) {
            float area=Cross(t[1]-t[0],t[2]-t[0]);
            float u=Cross(p-t[0],t[2]-t[0])/area,v=Cross(t[1]-t[0],p-t[0])/area;
            return u>=-.0001f&&v>=-.0001f&&u+v<=1.0001f;
        }
    }

    public sealed partial class WallEditorRuntime
    {
        internal FloorEditKind SelectedFloorEdit {get;private set;}
        private FloorBuildGrid _floorBuildGrid;
        private InteriorElement[] _floorBuildSources;
        private bool _floorDragging;
        private Vector2Int _floorStart,_floorEnd;
        private string _floorPreviewSignature;
        private int _floorDrawLevel;
        private FloorBuildGrid BuildGrid {
            get {
                if(_floorBuildGrid==null||!ReferenceEquals(_floorBuildSources,_nativeElements)) {
                    _floorBuildGrid=new FloorBuildGrid(_anchor,_nativeElements);_floorBuildSources=_nativeElements;
                }
                return _floorBuildGrid;
            }
        }
        internal void SelectFloorEdit(FloorEditKind kind) {
            if(!IsHouse||!Enum.IsDefined(typeof(FloorEditKind),kind))return;
            CancelDrag();SelectedFloorEdit=kind;_ui?.SetMode(_mode);
        }
        internal void SelectBuildLevel(int level) {
            if(!IsHouse||level<0||level>1||!AttachedRegistrationIsCurrent)return;
            CancelDrag();
            InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController?.OnCurrentHeightChanged(level,true);
            _ui?.SetMode(_mode);
        }
        internal void SelectFloorFinish(){Deactivate(true);FindDesigner()?.ToggleTool(ToolName.Floor);}
        private void CancelFloorInput(){_floorDragging=false;_floorPreviewSignature=null;}

        private bool TryFloorDrawingPoint(out Vector2Int tile)
        {
            tile=default;if(_anchor==null||Camera.main==null||CurrentLevel>1)return false;
            var ray=Camera.main.ScreenPointToRay(InputActionHelper.GetCursorPosition());
            return TryFloorDrawingRay(ray,CurrentLevel,out tile);
        }
        internal bool TryFloorDrawingRay(Ray ray,int level,out Vector2Int tile)
        {
            tile=default;if(_anchor==null||level<0||level>1)return false;
            var plane=new Plane(_anchor.up,_anchor.TransformPoint(Vector3.up*BuildGrid.Height(level)));
            if(!plane.Raycast(ray,out float distance)||distance<0||distance>250)return false;
            var p=_anchor.InverseTransformPoint(ray.GetPoint(distance));tile=new Vector2Int(Mathf.FloorToInt(p.x),Mathf.FloorToInt(p.z));return true;
        }
        private void ProcessFloorInput(bool overUi)
        {
            if(!IsHouse)return;
            if(_floorDragging&&_floorDrawLevel!=CurrentLevel){CancelDrag();return;}
            if(overUi||!TryFloorDrawingPoint(out var tile)) {
                if(InputActionHelper.WasLeftClickReleasedThisFrame())CancelDrag();
                if(!_floorDragging){SafeDestroy(_previewRoot);_previewRoot=null;_floorPreviewSignature=null;}
                return;
            }
            if(!_floorDragging)_floorStart=tile;
            _floorEnd=tile;
            if(InputActionHelper.WasLeftClickPressedThisFrame()) {
                _floorStart=tile;_floorDragging=true;_floorDrawLevel=CurrentLevel;SuspendPlacementCamera();
            }
            int x0=Mathf.Min(_floorStart.x,_floorEnd.x),x1=Mathf.Max(_floorStart.x,_floorEnd.x);
            int z0=Mathf.Min(_floorStart.y,_floorEnd.y),z1=Mathf.Max(_floorStart.y,_floorEnd.y);
            bool valid=CanEditFloor(SelectedFloorEdit,CurrentLevel,x0,z0,x1,z1,out string reason);
            string signature=SelectedFloorEdit+":"+CurrentLevel+":"+x0+":"+z0+":"+x1+":"+z1+":"+valid;
            if(signature!=_floorPreviewSignature) {
                SafeDestroy(_previewRoot);_previewRoot=GameObject.CreatePrimitive(PrimitiveType.Cube);_previewRoot.name="Floor rectangle preview";
                _previewRoot.transform.SetParent(_anchor,false);_previewRoot.transform.localPosition=new Vector3((x0+x1+1)*.5f,BuildGrid.Height(CurrentLevel)+.025f,(z0+z1+1)*.5f);
                _previewRoot.transform.localScale=new Vector3(x1-x0+1,.025f,z1-z0+1);
                _previewRoot.GetComponent<Collider>().enabled=false;_previewRoot.GetComponent<Renderer>().sharedMaterial=valid?_previewGood:_previewBad;
                _floorPreviewSignature=signature;
                _ui?.SetStatus(valid?WallEditorText.Get("insidewalleditor_floor_drag","Drag a rectangle. Use the game's Floor tool for finishes."):reason,!valid);
            }
            if(InputActionHelper.WasLeftClickReleasedThisFrame()&&_floorDragging) {
                var action=BuildFloorEditAction(SelectedFloorEdit,CurrentLevel,x0,z0,x1,z1);CancelDrag();
                if(action!=null)_designer.ExecuteRevertibleAction(action);
            }
        }

        internal IRevertibleAction BuildFloorEditAction(FloorEditKind edit,int level,int minX,int minZ,int maxX,int maxZ)
        {
            if(!CanEditFloor(edit,level,minX,minZ,maxX,maxZ,out string reason)){_ui?.SetStatus(reason,true);return null;}
            var before=_data.GetParts(_address);var after=before.Select(p=>p.Clone()).ToList();
            bool InRect(BuildingPart part) => part.level == level && part.x >= minX && part.x < maxX + 1
                && part.z >= minZ && part.z < maxZ + 1;
            var removed = after.RemoveAll(part => InRect(part) &&
                (edit == FloorEditKind.Draw && part.kind == BuildingPartKind.FloorOpening
                || edit == FloorEditKind.Remove && part.kind == BuildingPartKind.Floor));
            var target = edit == FloorEditKind.Draw ? BuildingPartKind.Floor : BuildingPartKind.FloorOpening;
            var occupied = new HashSet<(int, int)>(after.Where(part => part.level == level && part.kind == target)
                .Select(part => (Mathf.FloorToInt(part.x), Mathf.FloorToInt(part.z))));
            int retained = after.Count;
            if (edit == FloorEditKind.Draw || level == 1) {
                for (int x = minX; x <= maxX; x++) for (int z = minZ; z <= maxZ; z++) {
                    if (occupied.Contains((x, z))) continue;
                    after.Add(new BuildingPart {kind=target, x=x+.5f, z=z+.5f, y=BuildGrid.Height(level), level=level, rise=.25f, width=1});
                }
            }
            if (removed == 0 && after.Count == retained) return null;
            var cells=_data.GetCells(_address);var registration=_attachedRegistration;string address=_address;
            var preflight=new DemolitionPreflightAction(()=>ReferenceEquals(registration,_attachedRegistration)&&address==_address
                &&CanEditFloor(edit,level,minX,minZ,maxX,maxZ,out _));
            return new CompositeRevertibleAction(new IRevertibleAction[]{preflight,new WallEditorAction(this,_address,cells,cells,partsBefore:before,partsAfter:after)});
        }

        private bool CanEditFloor(FloorEditKind edit,int level,int minX,int minZ,int maxX,int maxZ,out string reason)
        {
            reason=WallEditorText.Get("insidewalleditor_floor_outside","Draw inside the buildable ground area; pools remain clear.");
            if(!IsHouse||_locked||_disposed||_anchor==null||!AttachedRegistrationIsCurrent||!Enum.IsDefined(typeof(FloorEditKind),edit)
                ||level<0||level>1||minX>maxX||minZ>maxZ||minX< -10000||minZ< -10000||maxX>10000||maxZ>10000)return false;
            if(((long)maxX-minX+1)*((long)maxZ-minZ+1)>4096){reason=WallEditorText.Get("insidewalleditor_floor_too_large","Limit one floor rectangle to 4096 square metres.");return false;}
            if(edit==FloorEditKind.Opening&&level==0){reason=WallEditorText.Get("insidewalleditor_floor_opening_upper","Stair openings are created on the upper floor.");return false;}
            for(int x=minX;x<=maxX;x++)for(int z=minZ;z<=maxZ;z++)if(!BuildGrid.Contains(x,z))return false;
            if(edit==FloorEditKind.Draw)return true;
            var rect=new Bounds(new Vector3((minX+maxX+1)*.5f,BuildGrid.Height(level),(minZ+maxZ+1)*.5f),
                new Vector3(maxX-minX+.94f,.22f,maxZ-minZ+.94f));
            bool Overlap(Bounds b)=>b.max.x>rect.min.x&&b.min.x<rect.max.x&&b.max.z>rect.min.z&&b.min.z<rect.max.z;
            reason=WallEditorText.Get("insidewalleditor_floor_occupied","Remove the walls, stairs or furniture supported by this floor first.");
            if(_data.GetCells(_address).Any(c=>c.level==level&&Overlap(new Bounds(c.Center,new Vector3(Mathf.Abs(c.Delta.x)+.15f,c.height,Mathf.Abs(c.Delta.z)+.15f)))))return false;
            if(_nativeElements.Any(e=>e!=null&&e.IsWall&&NativeArchitecture.HeightLevel(e)==level&&e.gameObject.activeInHierarchy
                &&e.elementRenderer!=null&&Overlap(LocalFloorBounds(e.elementRenderer.bounds))))return false;
            if(_data.GetParts(_address).Any(p=>(p.kind==BuildingPartKind.Staircase&&(p.level==level||p.level+1==level)
                ||p.level==level&&(p.kind==BuildingPartKind.Landing||p.kind==BuildingPartKind.Railing))&&Overlap(PartBounds(p))))return false;
            // A stair may end exactly at a tile edge, outside its visible bounds.
            foreach (var stair in _data.GetParts(_address).Where(p => p.kind == BuildingPartKind.Staircase))
            {
                if (stair.level != level && stair.level + 1 != level) continue;
                var end = stair.level == level ? _architecture.Parts.LowerExit(stair) : _architecture.Parts.UpperExit(stair);
                if (Overlap(new Bounds(end, new Vector3(.64f, .1f, .64f)))) return false;
            }
            var multi=InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController;
            foreach(var item in InstanceBehavior<BuildingManager>.Instance.allItemControllers??new List<ItemController>()) {
                if (item == null || IsRegisteredAnchor(item)) continue;
                var itemLevel = multi?.GetItemHeightIndex(item) ?? 0;
                // Lights are assigned to the room below their supporting slab.
                // Their mount, not the renderer (which can be hidden), determines support.
                if (level == 1 && itemLevel == 0 && item.ItemInstance?.ItemCached?.snapToCeiling == true)
                {
                    var mount = _anchor.InverseTransformPoint(item.transform.position);
                    if (OnSlab(mount, minX, minZ, maxX, maxZ))
                    {
                        reason = CeilingOccupied;
                        return false;
                    }
                }
                if (itemLevel != level) continue;
                var renderers=item.GetComponentsInChildren<Renderer>(true);
                if(renderers.Any(r=>Overlap(LocalFloorBounds(r.bounds))))return false;
            }
            var player = !_blueprintCreator && InstanceBehavior<GameManager>.IsInitialized
                ? InstanceBehavior<GameManager>.Instance.playerController : null;
            if(player!=null) {
                var p=_anchor.InverseTransformPoint(player.transform.position);
                if(Mathf.Abs(p.y-BuildGrid.Height(level))<.4f&&p.x>=minX&&p.x<=maxX+1&&p.z>=minZ&&p.z<=maxZ+1)return false;
            }
            return true;
        }
        private static string CeilingOccupied => WallEditorText.Get("insidewalleditor_ceiling_occupied",
            "Move the ceiling fixture downstairs before changing its support.");

        private static bool OnSlab(Vector3 point, int minX, int minZ, int maxX, int maxZ)
            => point.x >= minX - .0001f && point.x <= maxX + 1.0001f
                && point.z >= minZ - .0001f && point.z <= maxZ + 1.0001f;

        // Undo, redo and clearing a storey may bypass the rectangle preview.
        // Compare the old and new tiles and test only mounts losing support.
        private bool RemovesCeilingSupport(IList<BuildingPart> before, IList<BuildingPart> after)
        {
            if (!IsHouse || after == null) return false;
            var manager = InstanceBehavior<BuildingManager>.Instance;
            var items = manager.allItemControllers;
            if (items == null || items.Count == 0) return false;
            var multi = manager.multipleHeightsBuildingController;
            HashSet<(int x, int z)> removed = null;
            foreach (var item in items)
            {
                if (item == null || item.ItemInstance?.ItemCached?.snapToCeiling != true
                    || (multi?.GetItemHeightIndex(item) ?? 0) != 0) continue;
                if (removed == null)
                {
                    IEnumerable<(int, int)> Tiles(IList<BuildingPart> parts, BuildingPartKind kind)
                        => parts.Where(p => p.level == 1 && p.kind == kind)
                            .Select(p => (Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.z)));
                    removed = new HashSet<(int, int)>(Tiles(before, BuildingPartKind.Floor));
                    removed.ExceptWith(Tiles(after, BuildingPartKind.Floor));
                    removed.UnionWith(Tiles(after, BuildingPartKind.FloorOpening)
                        .Except(Tiles(before, BuildingPartKind.FloorOpening)));
                    if (removed.Count == 0) return false;
                }
                var mount = _anchor.InverseTransformPoint(item.transform.position);
                for (int x = Mathf.FloorToInt(mount.x - .0001f); x <= Mathf.FloorToInt(mount.x + .0001f); x++)
                    for (int z = Mathf.FloorToInt(mount.z - .0001f); z <= Mathf.FloorToInt(mount.z + .0001f); z++)
                        if (removed.Contains((x, z))) return true;
            }
            return false;
        }

        private Bounds LocalFloorBounds(Bounds world) {
            var b=new Bounds(_anchor.InverseTransformPoint(world.center),Vector3.zero);
            foreach(float x in new[]{-1f,1f})foreach(float z in new[]{-1f,1f})b.Encapsulate(_anchor.InverseTransformPoint(world.center+Vector3.Scale(world.extents,new Vector3(x,0,z))));
            return b;
        }
        private IEnumerable<InteriorElement> ConstructedFloors()=>_elements.Where(e=>e!=null&&e.IsFloor&&e.GetComponentInParent<BuildingPartMarker>(true)?.Part.kind==BuildingPartKind.Floor);
        private bool HasUpperFloor(int level)=>(_floorGeometry?.Floors??Array.Empty<InteriorElement>()).Any(e=>e!=null&&e.IsFloor&&NativeArchitecture.HeightLevel(e)==level);

        internal bool TryGetBuiltCeiling(Vector3 position, float requiredHeight, out float? support)
        {
            support = null;
            if (!IsHouse || _locked || _disposed || CurrentLevel != 0 || !AttachedRegistrationIsCurrent
                || _floorGeometry == null || !_floorGeometry.TryGetBuiltCeiling(position, out var height)) return false;
            float floor = _anchor.TransformPoint(Vector3.up * BuildGrid.Height(0)).y;
            if (height.HasValue && height.Value - floor + .001f >= requiredHeight)
            {
                // Native tier/visibility code expects a downstairs chandelier below
                // the default roof line, including when a tile sits just above it.
                float roof = BuildingSizeHelper.GetBuildingRoofPosition(_attachedSize, 0);
                support = Mathf.Min(height.Value, roof) - .001f;
            }
            return true;
        }
    }
}
