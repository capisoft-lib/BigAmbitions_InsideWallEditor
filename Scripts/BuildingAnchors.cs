using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BigAmbitions.InputSystem;
using BigAmbitions.InteriorDesigner;
using BigAmbitions.InteriorDesigner.Tools;
using BigAmbitions.PlacementSystem;
using Buildings.Indoors.InteriorDesign;
using Helpers;
using UnityEngine;
using UnityEngine.InputSystem;

namespace InsideWallEditor
{
    internal enum BuildingAnchorKind { HandTruck, Delivery }
    [Serializable]
    internal sealed class BuildingAnchorPose
    {
        public BuildingAnchorKind kind;
        public float x,y,z,yaw;
        internal BuildingAnchorPose Clone()=>(BuildingAnchorPose)MemberwiseClone();
        internal void Validate()
        {
            if(!Enum.IsDefined(typeof(BuildingAnchorKind),kind)||!Finite(x)||!Finite(y)||!Finite(z)||!Finite(yaw)
                ||Mathf.Abs(x)>10000||Mathf.Abs(z)>10000||Mathf.Abs(y)>1000||yaw<0||yaw>=360)
                throw new InvalidOperationException("Invalid building logistics position.");
        }
        private static bool Finite(float f)=>!float.IsNaN(f)&&!float.IsInfinity(f);
    }

    public sealed partial class WallEditorRuntime
    {
        internal BuildingAnchorKind SelectedAnchor {get;private set;}
        private readonly Dictionary<BuildingAnchorKind,ItemController> _anchorTargets=new Dictionary<BuildingAnchorKind,ItemController>();
        private ItemController _movingAnchor;
        private Vector3 _anchorInitialPosition;
        private Quaternion _anchorInitialRotation;
        private float _anchorYaw;
        private Bounds _anchorLocalBounds;
        private bool _anchorPreviewValid;
        private bool _anchorPlacementArmed;
        private Bounds _anchorPlot;
        private bool _anchorPlotReady;
        private string _anchorPreviewSignature;
        private sealed class NativeAnchorMoveSnapshot {internal int Attachment;internal BuildingRegistration Registration;internal ItemController Target;internal string Address;internal List<BuildingAnchorPose> Before;}
        private readonly ConditionalWeakTable<HandRevertibleAction,NativeAnchorMoveSnapshot> _nativeAnchorMoves
            =new ConditionalWeakTable<HandRevertibleAction,NativeAnchorMoveSnapshot>();

        internal bool HasAnchor(BuildingAnchorKind kind)=>IsHouse&&_anchorTargets.TryGetValue(kind,out var item)&&item!=null;
        internal void SelectAnchor(BuildingAnchorKind kind)
        {
            if(!Enum.IsDefined(typeof(BuildingAnchorKind),kind))return;
            CancelDrag();RefreshAnchorTargets();SelectedAnchor=kind;_anchorPlacementArmed=true;_ui?.SetMode(_mode);
        }

        private void AttachAnchors()
        {
            _anchorTargets.Clear();if(!IsHouse)return;
            RefreshAnchorTargets();
            var floors=_nativeElements.Where(e=>e!=null&&e.IsFloor&&e.meshFilter?.sharedMesh!=null&&NativeArchitecture.HeightLevel(e)==0).ToArray();
            _anchorPlotReady=floors.Length>0;
            if(_anchorPlotReady){_anchorPlot=new Bounds(_anchor.InverseTransformPoint(floors[0].elementRenderer.bounds.center),Vector3.zero);
                foreach(var e in floors)_anchorPlot.Encapsulate(_anchor.InverseTransformPoint(e.elementRenderer.bounds.center));_anchorPlot.Expand(1);}
            foreach(var pose in _data.GetAnchors(_address))ApplyAnchorPose(pose);
        }

        private static bool AnchorKind(ItemController item,out BuildingAnchorKind kind)
        {
            kind=BuildingAnchorKind.HandTruck;
            if(item==null)return false;
            if(item.itemName=="ba:itemname_handtruckspawner")return true;
            kind=BuildingAnchorKind.Delivery;
            return item.itemName=="ba:itemname_deliveryspot";
        }

        internal bool IsRegisteredAnchor(ItemController item)
        {
            if(_disposed||_locked||!IsHouse||!AttachedRegistrationIsCurrent||!AnchorKind(item,out _)
                ||!InstanceBehavior<BuildingManager>.IsInitialized)return false;
            var instance=item.ItemInstance;
            var registration=InstanceBehavior<BuildingManager>.Instance.buildingRegistration;
            return instance!=null&&!string.IsNullOrEmpty(instance.id)&&registration?.itemInstances!=null
                &&registration.itemInstances.TryGetValue(instance.id,out var stored)&&ReferenceEquals(instance,stored);
        }

        // Blueprint furniture is instantiated under IndoorItemContainer after the
        // structure preview. Prefer those live controllers over donor prefab items.
        internal void RefreshAnchorTargets(bool applySaved=false)
        {
            if(!IsHouse||!AttachedRegistrationIsCurrent||_movingAnchor!=null)return;
            var manager=InstanceBehavior<BuildingManager>.Instance;
            var candidates=(manager.allItemControllers??new List<ItemController>()).Where(IsRegisteredAnchor)
                .Concat(_anchor.GetComponentsInChildren<ItemController>(true)).Where(i=>i!=null).Distinct()
                .OrderByDescending(IsRegisteredAnchor).ToArray();
            _anchorTargets.Clear();
            foreach(var item in candidates)if(AnchorKind(item,out var kind)&&!_anchorTargets.ContainsKey(kind))_anchorTargets[kind]=item;
            if(applySaved)foreach(var pose in _data.GetAnchors(_address))ApplyAnchorPose(pose);
        }

        private bool StartNativeAnchorPlacement(ItemController target)
        {
            if(!IsRegisteredAnchor(target))return false;
            int index=InteriorDesignerController.ItemControllersCache.IndexOf(target);
            if(index<0)return false;
            Deactivate(true);
            if(InteriorDesignerController.CurrentToolName!=ToolName.Hand)_designer.ToggleTool(ToolName.Hand);
            ((HandTool)InteriorDesignerController.CurrentTool).SelectItem(index,null);
            _logger?.Info("[InsideWallEditor] logistics native hand selected: kind="+SelectedAnchor+" index="+index);
            return true;
        }

        internal void RecordNativeAnchorMove(HandRevertibleAction action,int index,bool undo)
        {
            if(action == null || !AttachedRegistrationIsCurrent || index<0||index>=InteriorDesignerController.ItemControllersCache.Count)return;
            var item=InteriorDesignerController.ItemControllersCache[index];
            if(!IsRegisteredAnchor(item)||!AnchorKind(item,out var kind))return;
            if(undo) {
                if(!_nativeAnchorMoves.TryGetValue(action,out var previous)||!IsCurrentAttachment(previous.Attachment)||previous.Address!=_address
                    ||!ReferenceEquals(previous.Registration,_attachedRegistration)||previous.Target!=item)return;
                _data.ReplaceAnchors(_address,previous.Before);SavePersistent();QueueShadowRefresh();
                _logger?.Info("[InsideWallEditor] logistics native move undone: kind="+kind);
                return;
            }
            var snapshot=_nativeAnchorMoves.GetValue(action,_=>new NativeAnchorMoveSnapshot {Attachment=AttachmentId,Address=_address,Registration=_attachedRegistration,Target=item,Before=_data.GetAnchors(_address)});
            if(!IsCurrentAttachment(snapshot.Attachment)||snapshot.Address!=_address||!ReferenceEquals(snapshot.Registration,_attachedRegistration)||snapshot.Target!=item)return;
            var position=action.newPosition;float worldYaw=action.newYRotation;
            var local=_anchor.InverseTransformPoint(position);
            var pose=new BuildingAnchorPose {kind=kind,x=local.x,y=local.y,z=local.z,
                yaw=Mathf.Repeat((Quaternion.Inverse(_anchor.rotation)*Quaternion.Euler(0,worldYaw,0)).eulerAngles.y,360)};
            var poses=_data.GetAnchors(_address).Where(p=>p.kind!=kind).ToList();poses.Add(pose);
            _data.ReplaceAnchors(_address,poses);SavePersistent();QueueShadowRefresh();
            _logger?.Info("[InsideWallEditor] logistics native position saved: kind="+kind+" local="+local);
        }

        private BuildingAnchorPose Pose(BuildingAnchorKind kind,ItemController target)
        {
            var p=_anchor.InverseTransformPoint(target.transform.position);
            float yaw=(_anchor.rotation==Quaternion.identity?target.transform.rotation:Quaternion.Inverse(_anchor.rotation)*target.transform.rotation).eulerAngles.y;
            return new BuildingAnchorPose {kind=kind,x=p.x,y=p.y,z=p.z,yaw=Mathf.Repeat(yaw,360)};
        }

        private void ApplyAnchorPose(BuildingAnchorPose pose)
        {
            if(!AttachedRegistrationIsCurrent||!_anchorTargets.TryGetValue(pose.kind,out var target)||target==null)return;
            var position=_anchor.TransformPoint(new Vector3(pose.x,pose.y,pose.z));
            var rotation=_anchor.rotation*Quaternion.Euler(0,pose.yaw,0);
            if(IsRegisteredAnchor(target)) {
                // Restoring a saved pose also updates the native item and its children.
                // The hand tool's drop callback requires an active placement session.
                PlacementSystem.SetItemPosition(target,position,rotation,rotation.eulerAngles.y,null,null,false);
            } else {
                target.transform.SetPositionAndRotation(position,rotation);
                var instance=target.ItemInstance;
                if(instance!=null){instance.position=target.transform.position;instance.yRotation=target.transform.eulerAngles.y;}
            }
            Physics.SyncTransforms();target.UpdateNavMeshTargets();
        }

        private void CancelAnchorPreview()
        {
            if(_movingAnchor!=null)_movingAnchor.transform.SetPositionAndRotation(_anchorInitialPosition,_anchorInitialRotation);
            _movingAnchor=null;_anchorPreviewValid=false;_anchorPlacementArmed=false;_anchorPreviewSignature=null;
        }

        private void ProcessAnchorInput(bool overUi)
        {
            if(!_anchorPlacementArmed)return;
            if(_movingAnchor==null)RefreshAnchorTargets();
            if(!HasAnchor(SelectedAnchor)||CurrentLevel!=0){CancelDrag();return;}
            var target=_anchorTargets[SelectedAnchor];
            if(_movingAnchor==null&&StartNativeAnchorPlacement(target))return;
            if(_movingAnchor==null) {
                _movingAnchor=target;_anchorInitialPosition=target.transform.position;_anchorInitialRotation=target.transform.rotation;
                _anchorYaw=Pose(SelectedAnchor,target).yaw;
                _anchorLocalBounds=AnchorBounds(target);
            }
            if(Keyboard.current?.rKey.wasPressedThisFrame==true)_anchorYaw=Mathf.Repeat(_anchorYaw+90,360);
            if(overUi||!TryFloorPoint(out var point,out _,out _)) {
                target.transform.SetPositionAndRotation(_anchorInitialPosition,_anchorInitialRotation);
                SafeDestroy(_previewRoot);_previewRoot=null;_anchorPreviewValid=false;return;
            }
            target.transform.SetPositionAndRotation(_anchor.TransformPoint(point),_anchor.rotation*Quaternion.Euler(0,_anchorYaw,0));
            Physics.SyncTransforms();
            _anchorPreviewValid=AnchorFits(target,point);
            string signature=point+":"+_anchorYaw+":"+_anchorPreviewValid;
            if(_previewRoot==null||signature!=_anchorPreviewSignature) {
            _anchorPreviewSignature=signature;SafeDestroy(_previewRoot);
            _previewRoot=GameObject.CreatePrimitive(PrimitiveType.Cube);_previewRoot.name="Logistics placement footprint";
            _previewRoot.transform.position=target.transform.TransformPoint(new Vector3(_anchorLocalBounds.center.x,.025f,_anchorLocalBounds.center.z));
            _previewRoot.transform.rotation=target.transform.rotation;
            _previewRoot.transform.localScale=new Vector3(_anchorLocalBounds.size.x,.03f,_anchorLocalBounds.size.z);
            _previewRoot.layer=LayerHelper.IgnoreRaycastLayerIndex;SafeDestroy(_previewRoot.GetComponent<Collider>());
            _previewRoot.GetComponent<Renderer>().sharedMaterial=_anchorPreviewValid?_previewGood:_previewBad;
            }
            if(!InputActionHelper.WasLeftClickPressedThisFrame())return;
            if(!_anchorPreviewValid){_ui?.SetStatus(WallEditorText.Get("insidewalleditor_anchor_blocked","Choose a clear ground-floor position within the plot."),true);return;}
            var before=_data.GetAnchors(_address);var after=before.Where(p=>p.kind!=SelectedAnchor).ToList();
            var placed=Pose(SelectedAnchor,target);after.Add(placed);
            var initialPoint=_anchor.InverseTransformPoint(_anchorInitialPosition);
            var fallback=new BuildingAnchorPose {kind=SelectedAnchor,x=initialPoint.x,y=initialPoint.y,z=initialPoint.z,
                yaw=Mathf.Repeat((Quaternion.Inverse(_anchor.rotation)*_anchorInitialRotation).eulerAngles.y,360)};
            CancelDrag();
            _designer.ExecuteRevertibleAction(new AnchorMoveAction(this,_address,before,after,fallback));
        }

        private Bounds AnchorBounds(ItemController item)
        {
            var bounds=new Bounds(new Vector3(0,.5f,0),new Vector3(.6f,1,.6f));bool first=true;
            foreach(var box in item.GetComponentsInChildren<BoxCollider>(true).Where(c=>!c.isTrigger&&c.enabled)) {
                foreach(float x in new[]{-1f,1f})foreach(float y in new[]{-1f,1f})foreach(float z in new[]{-1f,1f}) {
                    var p=item.transform.InverseTransformPoint(box.transform.TransformPoint(box.center+Vector3.Scale(box.size/2,new Vector3(x,y,z))));
                    if(first){bounds=new Bounds(p,Vector3.zero);first=false;}else bounds.Encapsulate(p);
                }
            }
            return bounds;
        }

        private bool AnchorFits(ItemController target,Vector3 point)
        {
            if(!_anchorPlotReady)return false;var plot=_anchorPlot;
            foreach(float x in new[]{-.5f,.5f})foreach(float z in new[]{-.5f,.5f}) {
                var corner=_anchor.InverseTransformPoint(target.transform.TransformPoint(_anchorLocalBounds.center
                    +new Vector3(_anchorLocalBounds.size.x*x,0,_anchorLocalBounds.size.z*z)));
                if(corner.x<plot.min.x||corner.x>plot.max.x||corner.z<plot.min.z||corner.z>plot.max.z)return false;
            }
            var center=target.transform.TransformPoint(_anchorLocalBounds.center);
            var half=_anchorLocalBounds.extents-Vector3.one*.015f;half=Vector3.Max(half,Vector3.one*.02f);
            foreach(var hit in Physics.OverlapBox(center,half,target.transform.rotation,
                LayerHelper.wallsLayerMask|LayerHelper.interactiveItemsAndOutlinedLayerMask,QueryTriggerInteraction.Ignore)) {
                if(hit.transform.IsChildOf(target.transform))continue;
                if(_previewRoot!=null&&hit.transform.IsChildOf(_previewRoot.transform))continue;
                var surface=hit.GetComponentInParent<InteriorElement>();if(surface!=null&&surface.IsFloor)continue;
                return false;
            }
            return HasFloor(_anchor.TransformPoint(point),_anchor.TransformPoint(point).y);
        }

        internal bool ApplyAnchors(string address,IEnumerable<BuildingAnchorPose> poses,BuildingAnchorPose reset=null)
        {
            if(_disposed||_locked||address!=_address||!IsHouse||!AttachedRegistrationIsCurrent)return false;
            RefreshAnchorTargets();
            if (reset != null && !_anchorTargets.ContainsKey(reset.kind)) return false;
            var before=_data.GetAnchors(address);var oldPoses=_anchorTargets.ToDictionary(p=>p.Key,p=>Pose(p.Key,p.Value));
            try {
                _data.ReplaceAnchors(address,poses);SavePersistent();
                if(reset!=null&&!_data.GetAnchors(address).Any(p=>p.kind==reset.kind))ApplyAnchorPose(reset);
                foreach(var pose in _data.GetAnchors(address))ApplyAnchorPose(pose);
                QueueShadowRefresh();_logger?.Info("[InsideWallEditor] logistics positions applied: count="+_data.GetAnchors(address).Count);
                return true;
            } catch(Exception e) {
                Report(e);_data.ReplaceAnchors(address,before);SavePersistent();foreach(var pose in oldPoses.Values)ApplyAnchorPose(pose);return false;
            }
        }
    }

    internal sealed class AnchorMoveAction : IRevertibleAction
    {
        private readonly WallEditorRuntime _runtime;private readonly string _address;
        private readonly int _attachment;
        private readonly List<BuildingAnchorPose> _before,_after;private readonly BuildingAnchorPose _initial;
        internal AnchorMoveAction(WallEditorRuntime runtime,string address,IEnumerable<BuildingAnchorPose> before,IEnumerable<BuildingAnchorPose> after,BuildingAnchorPose initial)
        {_runtime=runtime;_attachment=runtime.AttachmentId;_address=address;_before=before.Select(p=>p.Clone()).ToList();_after=after.Select(p=>p.Clone()).ToList();_initial=initial.Clone();}
        public bool Do() => _runtime.IsCurrentAttachment(_attachment) && _runtime.ApplyAnchors(_address, _after);
        public bool Undo() => _runtime.IsCurrentAttachment(_attachment) && _runtime.ApplyAnchors(_address, _before, _initial);
    }
}
