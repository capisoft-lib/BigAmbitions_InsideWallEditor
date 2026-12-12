using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BigAmbitions.InteriorDesigner.Tools;
using BigAmbitions.InteriorDesigner;
using BigAmbitions.InteriorDesigner.InteriorElements;
using BigAmbitions.Items;
using BigAmbitions.PlacementSystem;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;
using System.Runtime.CompilerServices;

namespace InsideWallEditor
{
    internal sealed class NativeFloorToolBridge : IDisposable
    {
        private const string PatchId = "capisoft.insidewalleditor.floor-rooms";
        private readonly Dictionary<Assembly, object> _patchers = new Dictionary<Assembly, object>();
        private static readonly FieldInfo Selected=typeof(InteriorElementTool).GetField("_selectedInteriorElementsIds",BindingFlags.Instance|BindingFlags.NonPublic);
        private static readonly FieldInfo Performing=typeof(InteriorElementTool).GetField("_isPerformingAction",BindingFlags.Instance|BindingFlags.NonPublic);
        private static readonly FieldInfo Group=typeof(InteriorElementTool).GetField("_isPaintingInGroup",BindingFlags.Instance|BindingFlags.NonPublic);
        private static readonly MethodInfo RefreshHover=typeof(InteriorElementTool).GetMethod("ProcessHover",BindingFlags.Instance|BindingFlags.NonPublic);
        private sealed class ShiftState {internal bool Held;}
        private static readonly ConditionalWeakTable<InteriorElementTool,ShiftState> ShiftStates=new ConditionalWeakTable<InteriorElementTool,ShiftState>();

        internal void Install()
        {
            Patch("GetFloorElementsBetweenTwoPoints", nameof(Rectangle));
            Patch("GetInteriorElementsNeighborsWithSamePresetColorAndDirection", nameof(Room));
            Patch("CalculateInteriorElementChangePrice",nameof(Price),true);
            Patch("HoverInteriorElement",nameof(HoverPrice),true);
            Patch("ProcessAction",nameof(BeforeAction));
            Patch("ProcessAction",nameof(BeforeEyedropper),false,typeof(EyedropperTool));
            Patch("TryPlaceItemOnRoof", nameof(Roof), targetType: typeof(PlacementSystem));
            InteriorElementTool.onToolStop+=RestorePaintColliders;
            EyedropperTool.onToolStop+=RestorePaintColliders;
        }

        private void Patch(string targetName, string prefixName,bool postfix=false,Type targetType=null)
        {
            var target = (targetType??typeof(InteriorElementTool)).GetMethod(targetName, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new MissingMethodException(typeof(InteriorElementTool).FullName, targetName);
            var hook = typeof(NativeFloorToolBridge).GetMethod(prefixName, BindingFlags.Static | BindingFlags.NonPublic);
            var provider = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly => HasPatches(assembly, target))
                ?? typeof(Harmony).Assembly;
            var harmonyType = provider.GetType("HarmonyLib.Harmony", true);
            var methodType = provider.GetType("HarmonyLib.HarmonyMethod", true);
            if (!_patchers.TryGetValue(provider, out var patcher))
            {
                patcher = Activator.CreateInstance(harmonyType, new object[] { PatchId });
                _patchers.Add(provider, patcher);
            }
            var patch = harmonyType.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5);
            var harmonyMethod = Activator.CreateInstance(methodType, new object[] { hook });
            patch.Invoke(patcher, new[] { target, postfix?null:harmonyMethod, postfix?harmonyMethod:null, null, null });
        }

        private static bool HasPatches(Assembly assembly, MethodBase target)
        {
            var type = assembly.GetType("HarmonyLib.Harmony");
            var info = type?.GetMethod("GetPatchInfo", new[] { typeof(MethodBase) })?.Invoke(null, new object[] { target });
            return info?.GetType().GetProperty("Owners")?.GetValue(info) is IEnumerable owners && owners.Cast<object>().Any();
        }

        private static bool Roof(ref Vector3 itemPosition, Item ___ItemCached, ref bool ___IsNewItemPlacementValid, ref bool __result)
        {
            if (___ItemCached == null || !___ItemCached.snapToCeiling || WallEditorRuntime.Current == null
                || !WallEditorRuntime.Current.TryGetBuiltCeiling(itemPosition, ___ItemCached.buildingHeightRequirement, out var support))
                return true;
            __result = support.HasValue;
            if (support.HasValue) itemPosition.y = support.Value;
            else ___IsNewItemPlacementValid = false;
            // The native caller still validates ground, snapping and item collisions.
            return false;
        }

        private static bool Rectangle(InteriorElement start, InteriorElement end, ref List<InteriorElement> __result)
        {
            var active = NativeFloorBoundaries.Active;
            if (active == null || !active.TrySelectRectangle(start, end, out var result)) return true;
            __result = result;
            return false;
        }

        private static bool Room(InteriorElement startElement, int materialIndex, Vector3 direction, Vector3 frontPosition, ref MaterialIndexData.NeighborInfo[] __result)
        {
            var active = NativeFloorBoundaries.Active;
            if(active==null)return true;
            if(active.TrySelectRoom(startElement,materialIndex,out var result)){__result=result;return false;}
            if(NativeWallPaintGeometry.Active?.TrySelectWall(startElement,materialIndex,out result)==true){__result=result;return false;}
            if(!active.HasChanges||startElement==null||!startElement.IsWall)return true;
            // Native wallNeighbors still reference demolished modules. Native Init
            // drops these inactive UUIDs from the cache, so including them in a
            // group preview throws before mouse-release can finish the paint stroke.
            var selected=new List<MaterialIndexData.NeighborInfo>();var pending=new Stack<MaterialIndexData.NeighborInfo>();
            var seen=new HashSet<(InteriorElement,int)>();
            var initial=startElement.materialData.FirstOrDefault(m=>m.materialIndex==materialIndex);
            if(initial?.preset==null){__result=Array.Empty<MaterialIndexData.NeighborInfo>();return false;}
            pending.Push(new MaterialIndexData.NeighborInfo(startElement,materialIndex));
            while(pending.Count>0){
                var info=pending.Pop();var element=info?.neighborElement;
                if(element==null||!seen.Add((element,info.materialIndex))||!element.IsWall||!element.gameObject.activeInHierarchy
                    ||!InteriorElementsHelper.InteriorElementsCache.TryGetValue(element.UUID,out var registered)||registered!=element)continue;
                var slot=element.materialData.FirstOrDefault(m=>m.materialIndex==info.materialIndex);
                if(slot?.preset==null||slot.preset.uuid!=initial.preset.uuid||slot.colorIndex!=initial.colorIndex
                    ||(element!=startElement&&!element.IsValidMaterialDataInDirection(slot,frontPosition,direction)))continue;
                selected.Add(info);
                foreach(var neighbor in slot.wallNeighbors??new List<MaterialIndexData.NeighborInfo>())pending.Push(neighbor);
            }
            __result=selected.ToArray();return false;
        }

        private static void BeforeAction(InteriorElementTool __instance,ref ToolInputAction action)
        {
            if(NativeFloorBoundaries.Active==null)return;
            NativeWallPaintGeometry.Active?.PrepareForPaint();
            if(InteriorElementTool.selectedPresetId==null)return;
            bool shift=Keyboard.current?.shiftKey.isPressed==true;
            var state=ShiftStates.GetValue(__instance,_=>new ShiftState());
            if(!(bool)Performing.GetValue(__instance)&&state.Held!=shift){
                __instance.UnHoverCurrentInteriorElement();Group.SetValue(__instance,shift);state.Held=shift;
                // Populate the block before mouse-down, including a fast Shift-click
                // without an intervening hover frame (same sequence as native special behavior).
                RefreshHover.Invoke(__instance,null);
            }
            if(shift&&(action==ToolInputAction.StartSpecialBehavior||action==ToolInputAction.StopSpecialBehavior))action=ToolInputAction.Hover;
        }
        private static void BeforeEyedropper()=>NativeWallPaintGeometry.Active?.PrepareForPaint();
        private static void RestorePaintColliders()=>NativeWallPaintGeometry.Active?.RestorePaintColliders();

        private static void Price(InteriorElementTool __instance,int interiorElementIndex,ref float __result)
        {
            var ids=(List<string>)Selected.GetValue(__instance);
            if(interiorElementIndex<0||interiorElementIndex>=ids.Count||!InteriorElementsHelper.InteriorElementsCache.TryGetValue(ids[interiorElementIndex],out var element))return;
            __result*=PaintFraction(element);
        }

        private static void HoverPrice(InteriorElementTool __instance,string interiorElementId,MaterialIndexData interiorElementMaterialData)
        {
            if((bool)Performing.GetValue(__instance)||(bool)Group.GetValue(__instance)
                ||!InteriorElementsHelper.InteriorElementsCache.TryGetValue(interiorElementId,out var element))return;
            float fraction=PaintFraction(element);
            if(fraction!=1&&InteriorElementsHelper.PresetsDictionary.TryGetValue(InteriorElementTool.selectedPresetId,out var selected))
                IInteriorDesignerTool.showMoneyAmountOverlay?.Invoke(element.transform,selected.price*fraction);
        }
        private static float PaintFraction(InteriorElement element)=>element.GetComponent<NativeFloorPiece>()?.Fraction
            ??element.GetComponent<NativeWallPaintPiece>()?.Fraction??1;

        public void Dispose()
        {
            InteriorElementTool.onToolStop-=RestorePaintColliders;
            EyedropperTool.onToolStop-=RestorePaintColliders;
            foreach (var patcher in _patchers.Values)
                patcher.GetType().GetMethod("UnpatchAll", new[] { typeof(string) }).Invoke(patcher, new object[] { PatchId });
            _patchers.Clear();
        }
    }
}
