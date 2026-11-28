using System;
using System.Collections.Generic;
using System.Linq;
using BigAmbitions.InteriorDesigner;
using BigAmbitions.InteriorDesigner.InteriorElements;
using Helpers;
using UI;
using UnityEngine;

namespace InsideWallEditor
{
    public sealed partial class WallEditorRuntime
    {
        internal void RequestHouseClear(bool wholePlot)
        {
            CancelDrag();
            if(!IsHouse||_locked||_disposed||_anchor==null||HudConfirm.isOpen)return;
            if (!CanRazeFromPlayerPosition()) return;
            string address=_address;int level=CurrentLevel;var registration=_attachedRegistration;
            HudConfirm.Show(wholePlot?"insidewalleditor_clear_plot_title":"insidewalleditor_raze_level_title",
                wholePlot?"insidewalleditor_clear_plot_confirm":"insidewalleditor_raze_level_confirm",()=>{
                    if(_disposed||_locked||_address!=address||!ReferenceEquals(registration,_attachedRegistration)||!AttachedRegistrationIsCurrent
                        ||CurrentLevel!=level||!UI.InteriorDesigner.InteriorDesignerUI.IsOpen||_mode!=WallEditorMode.Demolish)return;
                    try{CommitHouseClear(wholePlot,level);}catch(Exception e){Report(e);_ui?.SetStatus(WallEditorText.Get("insidewalleditor_runtime_error","Clearing failed. See Player.log."),true);}
                },()=>{},"insidewalleditor_confirm_delete","insidewalleditor_cancel_delete",false,true);
        }

        private bool CanRazeFromPlayerPosition()
        {
            if (_blueprintCreator || !InstanceBehavior<GameManager>.IsInitialized) return true;
            var multi = InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController;
            var player = InstanceBehavior<GameManager>.Instance.playerController;
            if (multi == null || player != null && player.transform.position.y < multi.heightToShowSecondFloor) return true;
            _ui?.SetStatus(WallEditorText.Get("insidewalleditor_clear_from_ground","Go downstairs before razing a house floor or clearing its plot."), true);
            return false;
        }

        private void CommitHouseClear(bool wholePlot,int level)
        {
            var action=BuildHouseClearAction(wholePlot,level);
            if(action==null)return;
            try {
                _designer.ExecuteRevertibleAction(action);
                if(wholePlot&&_data.GetClearedLevels(_address).Contains(0))
                    InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController?.OnCurrentHeightChanged(0);
            }
            finally{_mountedBoundsFrame=-1;}
            _logger?.Info("[InsideWallEditor] house clear submitted: wholePlot="+wholePlot+" level="+level);
        }

        internal IRevertibleAction BuildHouseClearAction(bool wholePlot,int level)
        {
            if(!IsHouse||_houseClear==null||_locked||_disposed||!AttachedRegistrationIsCurrent)return null;
            bool InScope(int l)=>wholePlot||l==level;
            var cells=_data.GetCells(_address);var parts=_data.GetParts(_address);
            var windows=_data.GetNativeWindows(_address);var removed=_data.GetRemovedNativeWalls(_address);
            var cleared=_data.GetClearedLevels(_address);
            var levels=wholePlot?_nativeElements.Where(e=>e!=null).Select(NativeArchitecture.HeightLevel).Append(0).Distinct().ToArray():new[]{level};
            var native=_nativeElements.Where(e=>e!=null&&_houseClear.IsBuildingFloor(e)&&CanRemoveNative(e)
                &&(InScope(NativeArchitecture.HeightLevel(e))||!wholePlot&&level>0&&NativeWallRemoval.StaircaseRoot(e)!=null
                    &&NativeArchitecture.HeightLevel(e)+1==level)).ToArray();
            var afterCells=cells.Where(c=>!InScope(c.level)).ToList();
            var afterParts=parts.Where(p=>!InScope(p.level)&&!(level>0&&!wholePlot&&p.kind==BuildingPartKind.Staircase&&p.level+1==level)).ToList();
            var afterWindows=windows.Where(w=>{var source=_nativeElements.FirstOrDefault(e=>e!=null&&e.UUID==w.sourceUuid);
                return source==null||!InScope(NativeArchitecture.HeightLevel(source));}).ToList();
            var afterRemoved=removed.Concat(native.Select(e=>e.UUID)).Distinct(StringComparer.Ordinal).ToList();
            var afterCleared=cleared.Concat(levels).Distinct().OrderBy(l=>l).ToList();
            var furniture=FurnitureDemolition(wholePlot?-1:level,out bool blocked,out _,out var canReplay);if(blocked)return null;
            var actions=new List<IRevertibleAction> { new DemolitionPreflightAction(CanRazeFromPlayerPosition) };
            if(furniture!=null)actions.Add(furniture);
            actions.Add(new DemolitionPreflightAction(()=>{
                _mountedBoundsFrame=-1;Physics.SyncTransforms();
                if(native.Any(HasNativeMountedItem)||cells.Where(c=>InScope(c.level)).Any(HasMountedItem)) {
                    _ui?.SetStatus(WallEditorText.Get("insidewalleditor_wall_item_blocked","Remove attached items first."),true);return false;
                }
                return true;
            }));
            if(InScope(0)) {
                var paint=BuildGroundReset();if(paint==null)return null;actions.Add(paint);
            }
            actions.Add(new WallEditorAction(this,_address,cells,afterCells,removed,afterRemoved,windows,afterWindows,parts,afterParts,cleared,afterCleared));
            return new BuildingDemolitionAction(this, actions, canReplay);
        }

        private GroundFinishAction BuildGroundReset()
        {
            var grass=InteriorElementsHelper.PresetsDictionary.Values.FirstOrDefault(p=>p!=null&&p.name=="Floor_DefaultGrass");
            if(grass==null)throw new InvalidOperationException("The native grass floor preset is unavailable.");
            var surfaces=_nativeElements.Concat(_elements).Concat(_floorGeometry?.Floors??Array.Empty<InteriorElement>())
                .Where(e=>e!=null&&_houseClear.IsGround(e)).GroupBy(e=>e.UUID).Select(g=>g.First()).ToArray();
            if(surfaces.Length==0)throw new InvalidOperationException("No native building ground floor was identified; the fixed exterior is preserved.");
            var before=surfaces.Select(e=>e.Serialize()).ToArray();
            var after=before.Select(p=>new SerializedInteriorDesign {UUID=p.UUID,
                materials=p.materials.Select(m=>new SerializedInteriorDesign.SerializableInteriorMaterial {
                    MaterialIndex=m.MaterialIndex,MaterialID=grass.uuid,ColorIndex=0}).ToArray()}).ToArray();
            return new GroundFinishAction(this,_address,_attachedRegistration,before,after);
        }

        internal bool ApplyGroundFinish(string address,BuildingRegistration registration,IEnumerable<SerializedInteriorDesign> paints)
        {
            if(_disposed||_locked||_address!=address||!ReferenceEquals(registration,_attachedRegistration)||!AttachedRegistrationIsCurrent)return false;
            var surfaces=_nativeElements.Concat(_elements).Concat(_floorGeometry?.Floors??Array.Empty<InteriorElement>())
                .Where(e=>e!=null).GroupBy(e=>e.UUID).ToDictionary(g=>g.Key,g=>g.First());
            var changes=paints.Where(p=>p!=null&&surfaces.ContainsKey(p.UUID)).ToArray();
            var old=changes.Select(p=>surfaces[p.UUID].Serialize()).ToArray();
            try {
                foreach(var paint in changes)surfaces[paint.UUID].Deserialize(paint);
                InstanceBehavior<BuildingManager>.Instance.SerializeInteriorDesign();
                return true;
            } catch(Exception e) {
                Report(e);foreach(var paint in old)surfaces[paint.UUID].Deserialize(paint);return false;
            }
        }
    }

    internal sealed class GroundFinishAction:IRevertibleAction
    {
        private readonly WallEditorRuntime _runtime;private readonly string _address;private readonly BuildingRegistration _registration;
        private readonly SerializedInteriorDesign[] _before,_after;
        internal GroundFinishAction(WallEditorRuntime runtime,string address,BuildingRegistration registration,SerializedInteriorDesign[] before,SerializedInteriorDesign[] after)
        {_runtime=runtime;_address=address;_registration=registration;_before=before;_after=after;}
        public bool Do()=>_runtime.ApplyGroundFinish(_address,_registration,_after);
        public bool Undo()=>_runtime.ApplyGroundFinish(_address,_registration,_before);
    }
}
