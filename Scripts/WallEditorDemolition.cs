using System;
using System.Collections.Generic;
using System.Linq;
using BigAmbitions.InputSystem;
using BigAmbitions.InteriorDesigner;
using BigAmbitions.InteriorDesigner.InteriorElements;
using BigAmbitions.InteriorDesigner.Tools;
using Buildings.Indoors.InteriorDesign;
using Helpers;
using UnityEngine;

namespace InsideWallEditor
{
    public sealed partial class WallEditorRuntime
    {
        private Vector2? _demolitionHoverPointer;
        private Ray? _demolitionHoverRay;
        private string _demolitionHoverSignature;
        private bool _eraseGroupHeld;
        private Dictionary<string,WallCell> _eraseCellLookup;
        private readonly Dictionary<string,List<WallCell>> _eraseStagedNative=new Dictionary<string,List<WallCell>>(StringComparer.Ordinal);
        private readonly HashSet<string> _eraseWholeKeys=new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _eraseLegacyWindows=new HashSet<string>(StringComparer.Ordinal);
        private readonly List<InteriorElement> _eraseWindowSurfaces=new List<InteriorElement>();

        private void RefreshDemolitionHover(bool overUi)
        {
            if(overUi){if(_demolitionHoverPointer.HasValue)CancelDrag();return;}
            var pointer=InputActionHelper.GetCursorPosition();
            var camera=Camera.main;if(camera==null)return;var ray=camera.ScreenPointToRay(pointer);
            if(_demolitionHoverPointer.HasValue&&(pointer-_demolitionHoverPointer.Value).sqrMagnitude<.25f&&_eraseGroupHeld==ShiftHeld
                &&_demolitionHoverRay.HasValue&&(_demolitionHoverRay.Value.origin-ray.origin).sqrMagnitude<.00001f
                &&(_demolitionHoverRay.Value.direction-ray.direction).sqrMagnitude<.000001f)return;
            _eraseKeys.Clear();_eraseNativeIds.Clear();_eraseNativeWalls.Clear();_eraseStagedNative.Clear();
            _eraseWholeKeys.Clear();_eraseLegacyWindows.Clear();_eraseWindowSurfaces.Clear();_previewCells.Clear();_eraseLastPointer=null;
            _demolitionHoverPointer=pointer;_demolitionHoverRay=ray;_eraseGroupHeld=ShiftHeld;
            CollectDemolitionTarget(ray,ShiftHeld);
            string signature=string.Join("|",_eraseKeys.OrderBy(k=>k,StringComparer.Ordinal))+"#"+string.Join("|",_eraseNativeIds.OrderBy(k=>k,StringComparer.Ordinal))
                +"#"+string.Join("|",_eraseLegacyWindows.OrderBy(k=>k,StringComparer.Ordinal));
            if(signature==_demolitionHoverSignature)return;_demolitionHoverSignature=signature;
            if(_previewCells.Count>0||_eraseNativeWalls.Count>0||_eraseWindowSurfaces.Count>0)RefreshErasePreview();
            else{SafeDestroy(_previewRoot);_previewRoot=null;}
        }

        private bool CollectDemolitionTarget(Ray ray,bool wholePan)
        {
            bool found=TrySelectWall(ray,out var wall,out var hit);
            if(IsHouse&&_stairRepairs!=null) {
                var closest=Physics.RaycastAll(ray,found?hit.distance+.001f:100f,LayerHelper.wallsLayerMask|LayerHelper.groundLayerMask,QueryTriggerInteraction.Ignore)
                    .OrderBy(h=>h.distance).FirstOrDefault();
                var owner=closest.collider!=null?_stairRepairs.OwnerFor(closest.collider.transform):null;
                if(owner!=null){wall=owner;hit=closest;found=true;}
            }
            var door=SelectDoor(ray,found?hit.distance:100f);
            if(door!=null)wall=door.GetComponentsInChildren<InteriorElement>(true).FirstOrDefault(e=>e.IsWall)??wall;
            if(wall==null||NativeArchitecture.HeightLevel(wall)!=CurrentLevel)return false;
            _eraseCellLookup=_eraseCellLookup??_data.GetCells(_address).ToDictionary(c=>c.Key);
            if(wholePan&&_wallPaintGeometry!=null&&_wallPaintGeometry.TrySelectPanAt(wall,
                found?hit.point:wall.elementRenderer.bounds.center,-ray.direction,out var pan)){
                bool changed=false;
                foreach(var face in pan){
                    var element=face.neighborElement;var source=element.GetComponent<NativeWallPaintPiece>()?.Source??element;
                    if(NativeArchitecture.HeightLevel(source)!=CurrentLevel)continue;
                    var marker=source.GetComponentInParent<StructuralCellMarker>();
                    if(marker?.Cell!=null){changed|=AddEraseCell(marker.CellKey,true);continue;}
                    var legacy=source.GetComponentInParent<NativeWindowMarker>();
                    if(legacy!=null){changed|=AddEraseWindow(source,legacy.WindowKey);continue;}
                    if(!CanRemoveNative(source))continue;
                    // A native module can straddle a new room boundary. Stage its
                    // metre/half-metre sections so Shift keeps the other room intact.
                    var sections=NativeSections(source);
                    if(sections==null){changed|=AddEraseNative(source);continue;}
                    if(_eraseNativeIds.Contains(source.UUID)&&!_eraseStagedNative.ContainsKey(source.UUID))continue;
                    if(!_eraseStagedNative.TryGetValue(source.UUID,out var staged)){
                        staged=sections.SelectMany(c=>c.HalfSections()).ToList();_eraseStagedNative.Add(source.UUID,staged);
                        _eraseNativeIds.Add(source.UUID);_eraseNativeWalls.Add(source);
                    }
                    var box=element.meshFilter.sharedMesh.bounds;
                    float a=source.transform.InverseTransformPoint(element.meshFilter.transform.TransformPoint(new Vector3(box.min.x,box.center.y,box.center.z))).x;
                    float b=source.transform.InverseTransformPoint(element.meshFilter.transform.TransformPoint(new Vector3(box.max.x,box.center.y,box.center.z))).x;
                    float low=Mathf.Min(a,b),high=Mathf.Max(a,b);
                    foreach(var cell in staged){
                        float center=source.transform.InverseTransformPoint(_anchor.TransformPoint(cell.Center)).x;
                        if(center<low-.002f||center>high+.002f||!_eraseKeys.Add(cell.Key))continue;
                        _eraseWholeKeys.Add(cell.Key);_previewCells.Add(cell.Clone());changed=true;
                    }
                }
                return changed;
            }
            var selected=door??wall.GetComponentInParent<StructuralCellMarker>();
            if(selected?.Cell!=null)return AddEraseCell(selected.CellKey,false);
            var window=wall.GetComponentInParent<NativeWindowMarker>();
            return window!=null?AddEraseWindow(wall,window.WindowKey):AddEraseNative(wall);
        }

        private bool AddEraseCell(string key,bool whole)
        {
            if(!_eraseCellLookup.TryGetValue(key,out var cell)||cell.level!=CurrentLevel||!CanDemolishCell(cell))return false;
            bool changed=_eraseKeys.Add(key);
            if(whole&&(IsHouse||!ExteriorCell(cell)&&!NativeWallRemoval.IsPerimeter(NativeSource(cell)))&&_eraseWholeKeys.Add(key))changed=true;
            if(changed&&!_previewCells.Any(c=>c.Key==key))_previewCells.Add(cell.Clone());return changed;
        }
        private bool AddEraseNative(InteriorElement wall)
        {
            if(!CanRemoveNative(wall)||NativeArchitecture.HeightLevel(wall)!=CurrentLevel||!_eraseNativeIds.Add(wall.UUID))return false;
            _eraseNativeWalls.Add(wall);return true;
        }
        private bool AddEraseWindow(InteriorElement wall,string key)
        {
            if(!_eraseLegacyWindows.Add(key))return false;_eraseWindowSurfaces.Add(wall);return true;
        }

        private void PreserveStagedNativePaint(IEnumerable<WallCell> remaining)
        {
            var pieces=(_wallPaintGeometry?.Pieces??Enumerable.Empty<InteriorElement>())
                .ToLookup(p=>p.GetComponent<NativeWallPaintPiece>().Source.UUID);
            foreach(var cell in remaining){
                if(cell.sourceUuid==null||!_eraseStagedNative.ContainsKey(cell.sourceUuid))continue;
                var source=NativeSource(cell);if(source==null)continue;
                var point=_anchor.TransformPoint(cell.Center);
                var painted=pieces[source.UUID].FirstOrDefault(p=>{
                    var local=p.meshFilter.transform.InverseTransformPoint(point);var b=p.meshFilter.sharedMesh.bounds;
                    return local.x>=b.min.x-.001f&&local.x<=b.max.x+.001f;
                })??source;
                _paintHistory["insidewalleditor:"+_addressToken+":"+cell.Key+":native:0"]=painted.Serialize();
            }
        }

        internal void SelectDemolitionBrush(){Activate(WallEditorMode.Demolish);CancelDrag();}

        private IRevertibleAction FurnitureDemolition(int level,out bool blocked,out int count,out Func<bool,bool> canReplay)
        {
            blocked=false;count=0;canReplay=null;
            var cache=InteriorDesignerController.ItemControllersCache;
            if(cache.Count==0)return null;
            var tool=InteriorDesignerController.GetTool<SellTool>(ToolName.Sell);
            if(tool==null||tool.getItemsToSellIndices==null||tool.getSellPrice==null||tool.getIsOccupied==null||tool.sellableDespitePrice==null){
                blocked=true;_ui?.SetStatus(WallEditorText.Get("insidewalleditor_delete_items_unavailable","The native furniture removal tool is unavailable."),true);return null;
            }
            var protectedItems=new HashSet<ItemController>(InteriorDesignerController.StructureItemControllersCache.Where(item=>item!=null));
            protectedItems.UnionWith(cache.Where(IsRegisteredAnchor));
            var sold=new HashSet<int>(InteriorDesignerController.SoldItemIndexes);
            var selected=new HashSet<int>();
            var multi=InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController;
            int Floor(ItemController item)=>multi==null?0:multi.GetItemHeightIndex(item);
            for(int i=0;i<cache.Count;i++){
                var item=cache[i];
                if(item==null||protectedItems.Contains(item)||(level>=0&&!item.gameObject.activeInHierarchy)||sold.Contains(i)||selected.Contains(i)||(level>=0&&Floor(item)!=level))continue;
                var group=tool.getItemsToSellIndices(i);
                if(group==null||group.Length==0)continue;
                if(group.Any(index=>index<0||index>=cache.Count||cache[index]==null||sold.Contains(index))){blocked=true;break;}
                if(group.Any(index=>protectedItems.Contains(cache[index])))continue;
                float value=group.Sum(index=>tool.getSellPrice(index));
                bool allowed=value>0||tool.sellableDespitePrice(i)
                    ||(tool.isInDevMode?.Invoke()==true&&tool.isInBlueprintCreator?.Invoke()==true);
                if(!allowed)continue; // Same eligibility as the native Sell tool.
                if(level>=0&&group.Any(index=>Floor(cache[index])!=level)){
                    blocked=true;_ui?.SetStatus(WallEditorText.Get("insidewalleditor_delete_items_other_floor","An attached furniture group crosses floors. Separate it before clearing this floor."),true);return null;
                }
                if(group.Any(index=>tool.getIsOccupied(index))){
                    blocked=true;_ui?.SetStatus(WallEditorText.Get("insidewalleditor_delete_items_occupied","Some furniture is occupied. Free it before clearing this floor."),true);return null;
                }
                foreach(int index in group)selected.Add(index);
            }
            if(blocked){_ui?.SetStatus(WallEditorText.Get("insidewalleditor_delete_items_unavailable","The native furniture removal tool is unavailable."),true);return null;}
            if(selected.Count==0)return null;
            // Parents precede their attached items, as in SellTool's native group.
            int Depth(int index){int depth=0;var seen=new HashSet<ItemController>();var parent=cache[index].parentItemController;
                while(parent!=null&&seen.Add(parent)){depth++;parent=parent.parentItemController;}return depth;}
            var indices=selected.OrderBy(Depth).ThenBy(i=>i).ToArray();count=indices.Length;
            var originalItems = indices.Select(index => cache[index]).ToArray();
            canReplay = undo => {
                for (int i = 0; i < indices.Length; i++) {
                    int index = indices[i];
                    if (index >= cache.Count || originalItems[i] == null || !ReferenceEquals(cache[index], originalItems[i])
                        || InteriorDesignerController.SoldItemIndexes.Contains(index) != undo) return false;
                    if (!undo && tool.getIsOccupied(index)) {
                        _ui?.SetStatus(WallEditorText.Get("insidewalleditor_delete_items_occupied","Some furniture is occupied. Free it before clearing this floor."),true);
                        return false;
                    }
                }
                return true;
            };
            return new SellRevertibleAction(indices.Sum(index=>tool.getSellPrice(index)),indices);
        }

        internal void RequestMassDemolition(bool all)
        {
            CancelDrag();if(HudConfirm.isOpen||_locked||_anchor==null)return;
            int attachment=AttachmentId;int level=CurrentLevel;
            // These keys describe the scope in the native confirmation dialog.
            HudConfirm.Show(all?"insidewalleditor_delete_all_title":"insidewalleditor_delete_interior_title",
                all?(IsHouse?"insidewalleditor_delete_house_all_confirm":"insidewalleditor_delete_all_confirm"):"insidewalleditor_delete_interior_confirm",
                ()=>{
                    if(!IsCurrentAttachment(attachment)||CurrentLevel!=level||!UI.InteriorDesigner.InteriorDesignerUI.IsOpen||_mode!=WallEditorMode.Demolish)return;
                    try{CommitMassDemolition(all,level);}catch(Exception ex){Report(ex);_ui?.SetStatus(WallEditorText.Get("insidewalleditor_runtime_error","Demolition failed. See Player.log."),true);}
                },()=>{},"insidewalleditor_confirm_delete","insidewalleditor_cancel_delete",false,true);
        }

        private void CommitMassDemolition(bool all,int level)
        {
            var before=_data.GetCells(_address);var removedBefore=_data.GetRemovedNativeWalls(_address);
            var windowsBefore=_data.GetNativeWindows(_address);
            var selected=before.Where(c=>c.level==level&&CanDemolishCell(c)&&(all||!ExteriorCell(c)&&!NativeWallRemoval.IsPerimeter(NativeSource(c)))).ToArray();
            var natives=(_nativeElements??Array.Empty<InteriorElement>()).Where(w=>w!=null&&w.gameObject.activeInHierarchy
                &&NativeArchitecture.HeightLevel(w)==level&&CanRemoveNative(w)
                &&(all||!NativeArchitecture.IsExterior(w)&&!NativeWallRemoval.IsPerimeter(w)&&NativeWallRemoval.StaircaseRoot(w)==null)).ToArray();
            var keys=new HashSet<string>(selected.Select(c=>c.Key),StringComparer.Ordinal);
            var after=new List<WallCell>();
            foreach(var cell in before){
                if(!keys.Contains(cell.Key))after.Add(cell.Clone());
                else if(!IsHouse&&(ExteriorCell(cell)||NativeWallRemoval.IsPerimeter(NativeSource(cell))))after.AddRange(cell.SplitWall()); // Refill exterior openings; protect their wall.
            }
            var windowsAfter=all?windowsBefore.Where(w=>{
                var source=_nativeElements.FirstOrDefault(e=>e!=null&&e.UUID==w.sourceUuid);
                return source==null||NativeArchitecture.HeightLevel(source)!=level;
            }).ToList():windowsBefore;
            var removedAfter=removedBefore.Concat(natives.Select(w=>w.UUID)).Distinct(StringComparer.Ordinal).ToList();
            var refillKeys=new HashSet<string>(windowsBefore.Select(w=>w.Key).Except(windowsAfter.Select(w=>w.Key)),StringComparer.Ordinal);
            var partsBefore=_data.GetParts(_address);
            var partsAfter=all?partsBefore.Where(p=>p.level!=level||p.kind==BuildingPartKind.Floor||p.kind==BuildingPartKind.FloorOpening).ToList():partsBefore;
            bool structural=selected.Length>0||natives.Length>0||windowsAfter.Count!=windowsBefore.Count||partsAfter.Count!=partsBefore.Count;
            var actions=new List<IRevertibleAction>();int furnitureCount=0;Func<bool,bool> canReplay=null;
            if(all){var furniture=FurnitureDemolition(level,out bool blocked,out furnitureCount,out canReplay);if(blocked)return;if(furniture!=null)actions.Add(furniture);}
            if(!structural&&actions.Count==0){
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_delete_empty","There are no removable structures on this floor."),true);return;
            }
            if(structural){
                // Run AFTER native item removal: sold wall-mounted items no longer
                // block their wall. A failed preflight rolls back the native sale.
                actions.Add(new DemolitionPreflightAction(()=>{
                    _mountedBoundsFrame=-1;Physics.SyncTransforms();
                    if(selected.Any(HasMountedItem)||natives.Any(HasNativeMountedItem)
                        ||_elements.Any(e=>e!=null&&refillKeys.Contains(e.GetComponentInParent<NativeWindowMarker>()?.WindowKey??"")&&HasNativeMountedItem(e))){
                        _ui?.SetStatus(WallEditorText.Get("insidewalleditor_wall_item_blocked","Remove wall-mounted items before changing these walls."),true);return false;
                    }
                    if(!IsHouse&&selected.Any(c=>(ExteriorCell(c)||NativeWallRemoval.IsPerimeter(NativeSource(c)))&&c.kind!=WallPieceKind.Wall&&HasFurnitureInOpening(c))){
                        _ui?.SetStatus(WallEditorText.Get("insidewalleditor_furniture_blocked","Move furniture away from this opening first."),true);return false;
                    }
                    return true;
                }));
                actions.Add(new WallEditorAction(this,_address,before,after,removedBefore,removedAfter,windowsBefore,windowsAfter,partsBefore,partsAfter));
            }
            _ui?.SetStatus(WallEditorText.Ready);
            try{_designer.ExecuteRevertibleAction(new BuildingDemolitionAction(this, actions, canReplay));}
            finally{_mountedBoundsFrame=-1;}
            _logger?.Info("[InsideWallEditor] bulk demolition submitted: level="+level+" all="+all+" added="+selected.Length+" native="+natives.Length+" furniture="+furnitureCount);
        }
    }

    // Guard the whole composite before native sales or their undo can touch the item cache.
    internal sealed class BuildingDemolitionAction : IRevertibleAction
    {
        private readonly WallEditorRuntime _runtime;
        private readonly int _attachment;
        private readonly CompositeRevertibleAction _action;
        private readonly Func<bool,bool> _canReplayFurniture;

        internal BuildingDemolitionAction(WallEditorRuntime runtime, List<IRevertibleAction> actions, Func<bool,bool> canReplayFurniture)
        {
            _runtime = runtime;
            _canReplayFurniture = canReplayFurniture;
            _attachment = runtime.AttachmentId;
            _action = new CompositeRevertibleAction(actions.ToArray());
        }

        public bool Do() => _runtime.IsCurrentAttachment(_attachment) && (_canReplayFurniture?.Invoke(false) ?? true) && _action.Do();
        public bool Undo() => _runtime.IsCurrentAttachment(_attachment) && (_canReplayFurniture?.Invoke(true) ?? true) && _action.Undo();
    }

    internal sealed class DemolitionPreflightAction:IRevertibleAction
    {
        private readonly Func<bool> _validate;
        internal DemolitionPreflightAction(Func<bool> validate){_validate=validate;}
        public bool Do()=>_validate();
        public bool Undo()=>true;
    }
}
