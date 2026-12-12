using System;
using System.Linq;
using System.Collections.Generic;
using BigAmbitions.InputSystem;
using Helpers;
using UnityEngine;
using UnityEngine.InputSystem;

namespace InsideWallEditor
{
    public sealed partial class WallEditorRuntime
    {
        internal BuildingPartKind SelectedPart {get;private set;}
        internal StairShape SelectedStairShape {get;private set;}
        internal float SelectedStairWidth {get;private set;}=2;
        internal RailingStyle SelectedRailingStyle {get;private set;}
        private int _partTurn;
        private float _landingHeight=1.75f;
        private string _partPreviewSignature;
        private BuildingPart _pendingPart;
        private HouseNavigation _houseNavigation;

        internal void SelectPart(BuildingPartKind kind)
        {
            if(!IsHouse||!Enum.IsDefined(typeof(BuildingPartKind),kind))return;
            CancelDrag();SelectedPart=kind;_ui?.SetMode(_mode);
        }

        internal void SelectStair(StairShape shape,float width)
        {
            if(!Enum.IsDefined(typeof(StairShape),shape)||(width!=1&&width!=1.5f&&width!=2&&width!=3))return;
            CancelDrag();SelectedStairShape=shape;SelectedStairWidth=width;_ui?.SetMode(_mode);
        }

        internal void SelectRailing(RailingStyle style)
        {
            if(!Enum.IsDefined(typeof(RailingStyle),style))return;
            CancelDrag();SelectedRailingStyle=style;_ui?.SetMode(_mode);
        }

        private void ProcessPartInput(bool overUi)
        {
            if(!IsHouse){CancelDrag();return;}
            var keyboard=Keyboard.current;
            if(keyboard!=null&&keyboard.rKey.wasPressedThisFrame){_partTurn=(_partTurn+1)%4;_partPreviewSignature=null;}
            if(SelectedPart==BuildingPartKind.Landing&&keyboard!=null) {
                if(keyboard.pageUpKey.wasPressedThisFrame)_landingHeight=Mathf.Min(3.5f,_landingHeight+.25f);
                if(keyboard.pageDownKey.wasPressedThisFrame)_landingHeight=Mathf.Max(.25f,_landingHeight-.25f);
            }
            if(overUi||!TryFloorPoint(out var point,out float height,out int level)) {
                SafeDestroy(_previewRoot);_previewRoot=null;_pendingPart=null;_partPreviewSignature=null;return;
            }
            var part=new BuildingPart {kind=SelectedPart,x=point.x,y=point.y,z=point.z,level=level,turn=_partTurn,
                rise=SelectedPart==BuildingPartKind.Landing?_landingHeight:height,
                stairShape=SelectedPart==BuildingPartKind.Staircase?SelectedStairShape:StairShape.WithLanding,
                width=SelectedStairWidth,railingStyle=SelectedRailingStyle};
            if(part.kind==BuildingPartKind.Staircase) {
                var upper=(_floorGeometry?.Floors??Array.Empty<InteriorElement>()).Where(e=>e!=null&&e.IsFloor&&e.meshFilter?.sharedMesh!=null
                    &&NativeArchitecture.HeightLevel(e)==level+1&&e.meshFilter.sharedMesh.bounds.size.y<.02f).ToArray();
                if(upper.Length>0)part.rise=upper.Select(e=>_anchor.InverseTransformPoint(e.meshFilter.transform.TransformPoint(e.meshFilter.sharedMesh.bounds.center)).y)
                    .GroupBy(y=>Mathf.Round(y*100)/100).OrderByDescending(g=>g.Count()).First().Key-part.y;
            }
            bool valid=CanPlacePart(part,out string reason);
            string signature=part.kind+":"+part.Position+":"+part.turn+":"+part.rise+":"+part.stairShape+":"+part.width+":"+part.railingStyle+":"+valid;
            if(signature!=_partPreviewSignature) {
                SafeDestroy(_previewRoot);_previewRoot=null;_partPreviewSignature=signature;
                var built=_architecture.Parts.Build(_anchor,part,_addressToken,_wallTemplate,_anchor);_previewRoot=built.Root;
                foreach(var collider in _previewRoot.GetComponentsInChildren<Collider>(true))collider.enabled=false;
                foreach(var obstacle in _previewRoot.GetComponentsInChildren<UnityEngine.AI.NavMeshObstacle>(true))obstacle.enabled=false;
                foreach(var transform in _previewRoot.GetComponentsInChildren<Transform>(true))transform.gameObject.layer=LayerHelper.IgnoreRaycastLayerIndex;
                foreach(var renderer in _previewRoot.GetComponentsInChildren<Renderer>(true))
                    renderer.sharedMaterials=renderer.sharedMaterials.Select(_=>valid?_previewGood:_previewBad).ToArray();
                _pendingPart=part;
            }
            if(!InputActionHelper.WasLeftClickPressedThisFrame())return;
            if(!valid){_ui?.SetStatus(reason,true);return;}
            var before=_data.GetParts(_address);var after=before.Select(p=>p.Clone()).ToList();after.Add(_pendingPart.Clone());
            var cells=_data.GetCells(_address);CancelDrag();
            _designer.ExecuteRevertibleAction(new WallEditorAction(this,_address,cells,cells,partsBefore:before,partsAfter:after));
        }

        private bool CanPlacePart(BuildingPart part,out string reason)
        {
            reason=WallEditorText.Get("insidewalleditor_part_blocked","Clear the whole structure footprint before placing it.");
            if(!IsHouse||part.rise<.25f||part.rise>6)return false;
            var size=_architecture.Parts.Size(part);var rotation=_anchor.rotation*part.Rotation;
            // Verify actual floors under the footprint, not the building's pivot bounds.
            foreach(float x in new[]{-.45f,0,.45f})foreach(float z in new[]{-.45f,0,.45f}) {
                var p=_anchor.TransformPoint(part.Position+part.Rotation*new Vector3(x*size.x,0,z*size.z));
                if(!HasFloor(p,p.y))return false;
            }
            var center=_anchor.TransformPoint(part.Position+Vector3.up*size.y/2);
            foreach(var collider in Physics.OverlapBox(center,new Vector3(size.x/2-.03f,size.y/2-.03f,size.z/2-.03f),rotation,
                LayerHelper.wallsLayerMask|LayerHelper.interactiveItemsAndOutlinedLayerMask,QueryTriggerInteraction.Ignore)) {
                if(collider==null||(_previewRoot!=null&&collider.transform.IsChildOf(_previewRoot.transform)))continue;
                var element=collider.GetComponentInParent<InteriorElement>();
                if(element!=null&&element.IsFloor)continue;
                return false;
            }
            foreach(var other in _data.GetParts(_address)) {
                if(other.kind==BuildingPartKind.Floor||other.kind==BuildingPartKind.FloorOpening)continue;
                if(other.level!=part.level)continue;
                if(part.kind==BuildingPartKind.Railing&&other.kind==BuildingPartKind.Landing&&Mathf.Abs(part.y-other.y-other.rise)<.1f)continue;
                var a=PartBounds(part);var b=PartBounds(other);if(a.Intersects(b))return false;
            }
            if(part.kind==BuildingPartKind.Staircase) {
                // A stairway must lead to an existing editable upper level. The
                // floor itself is cut during rebuild to produce a real stairwell.
                bool upper=HasUpperFloor(part.level+1);
                if(!upper){reason=WallEditorText.Get("insidewalleditor_stairs_upper","A staircase requires an existing upper floor.");return false;}
                var exit=_architecture.Parts.UpperExit(part);
                var foot=_architecture.Parts.LowerExit(part);
                if (_data.GetCells(_address).Any(c => c.kind != WallPieceKind.Door
                    && (OccupiesPassage(c, exit) || OccupiesPassage(c, foot))))
                {
                    reason=PlacementFailureText(WallPlacementFailure.Access);
                    return false;
                }
                if(_floorBoundaries?.SupportsAt(_anchor.TransformPoint(exit),part.level+1)!=true){
                    reason=WallEditorText.Get("insidewalleditor_stairs_exit_floor","Build a floor at the staircase's upper exit first.");return false;
                }
                if(_anchor.GetComponentInChildren<Unity.AI.Navigation.NavMeshSurface>(true)==null) {
                    reason=WallEditorText.Get("insidewalleditor_stairs_navigation","This house has no compatible native navigation surface.");return false;
                }
            }
            return true;
        }

        private Bounds PartBounds(BuildingPart part)
        {
            var size=_architecture.Parts.Size(part);if(part.turn%2!=0){float x=size.x;size.x=size.z;size.z=x;}
            return new Bounds(part.Position+Vector3.up*size.y/2,size-Vector3.one*.04f);
        }

        private bool DeletePointedPart()
        {
            if(!IsHouse||Camera.main==null)return false;
            var ray=Camera.main.ScreenPointToRay(InputActionHelper.GetCursorPosition());
            var hit=Physics.RaycastAll(ray,100f,LayerHelper.wallsLayerMask|LayerHelper.groundLayerMask|LayerHelper.interactiveItemsAndOutlinedLayerMask,QueryTriggerInteraction.Ignore).OrderBy(h=>h.distance)
                .FirstOrDefault();
            var marker=hit.collider?.GetComponentInParent<BuildingPartMarker>();
            if(marker?.Part==null) {
                var original=hit.collider!=null?_stairRepairs?.OwnerFor(hit.collider.transform):null;
                if(original==null||NativeArchitecture.HeightLevel(original)!=CurrentLevel)return false;
                DemolishNativeWall(original);return true;
            }
            if(marker.Part.level!=CurrentLevel)return false;
            if(marker.Part.kind==BuildingPartKind.Floor) {
                int x=Mathf.FloorToInt(marker.Part.x),z=Mathf.FloorToInt(marker.Part.z);
                var action=BuildFloorEditAction(FloorEditKind.Remove,CurrentLevel,x,z,x,z);
                if(action!=null)_designer.ExecuteRevertibleAction(action);return true;
            }
            var before=_data.GetParts(_address);var after=before.Where(p=>p.id!=marker.Part.id).ToList();
            var cells=_data.GetCells(_address);
            _designer.ExecuteRevertibleAction(new WallEditorAction(this,_address,cells,cells,partsBefore:before,partsAfter:after));
            return true;
        }

        private void RebuildParts()
        {
            if(!IsHouse)return;
            var contexts = new Dictionary<int, InteriorElement>();
            foreach(var part in _data.GetParts(_address)) {
                if (!contexts.TryGetValue(part.level, out var context)) {
                    context = _nativeElements.FirstOrDefault(e=>e!=null&&e.IsWall&&NativeArchitecture.HeightLevel(e)==part.level)??_wallTemplate;
                    contexts.Add(part.level, context);
                }
                var built=_architecture.Parts.Build(_structureRoot.transform,part,_addressToken,context,_anchor);
                _elements.AddRange(built.Elements);
            }
        }
    }
}
