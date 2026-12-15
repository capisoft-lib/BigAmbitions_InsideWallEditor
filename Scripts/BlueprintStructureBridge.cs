using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using BAModAPI;
using BigAmbitions.BlueprintCreator;
using BigAmbitions.ModsInternal;
using BigAmbitions.InteriorDesigner.Tools;
using BigAmbitions.PlacementSystem;
using Buildings.Indoors.InteriorDesign;
using Blueprints;
using BusinessLayoutSets;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UI.InteriorDesigner;

namespace InsideWallEditor
{
    internal sealed class BlueprintStructureBridge : IDisposable
    {
        private const string PatchId = "capisoft.insidewalleditor.blueprints";
        private const BindingFlags Methods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private static ConditionalWeakTable<BusinessLayoutSet, BlueprintStructurePayload> Payloads
            = new ConditionalWeakTable<BusinessLayoutSet, BlueprintStructurePayload>();
        private readonly Dictionary<Assembly, object> _patchers = new Dictionary<Assembly, object>();
        private static string _loadedModId;
        private static readonly FieldInfo MovedItemIndex=typeof(HandRevertibleAction).GetField("_itemIndex",Methods);
        private static BlueprintStructureBridge Active;
        private readonly IModLogger _logger;
        private WallEditorRuntime _earlyRuntime;
        private bool _installed;

        internal BlueprintStructureBridge(string modId, IModLogger logger = null) { _loadedModId = modId; _logger = logger; }

        internal void Install()
        {
            if(_installed)return;
            _installed=true;
            Active=this;
            Patch(typeof(BlueprintCreatorSystem),"InitAsync",nameof(BeforeCreatorInit),false);
            Patch(typeof(BusinessLayoutSetHelper), "Collect", nameof(BeforeCollect), false);
            Patch(typeof(BusinessLayoutSetHelper), "Collect", nameof(AfterCollect), true);
            Patch(typeof(BusinessLayoutSetHelper), "Serialize", nameof(BeforeSerialize), false);
            Patch(typeof(BusinessLayoutSetHelper), "Serialize", nameof(AfterSerialize), true);
            Patch(typeof(BusinessLayoutSetHelper), "Deserialize", nameof(AfterDeserialize), true);
            Patch(typeof(BusinessLayoutSetHelper), "DeserializeAsync", nameof(AfterDeserializeAsync), true);
            var insert = typeof(BusinessLayoutSetHelper).GetMethod("InsertLayoutSet",
                new[] { typeof(BuildingRegistration), typeof(BusinessLayoutSet), typeof(bool), typeof(bool) });
            Patch(insert, nameof(BeforeInsert), false);
            Patch(insert, nameof(AfterInsert), true);
            Patch(typeof(BlueprintCreatorSystem), "PreviewBlueprintVersionAsync", nameof(BeforePreview), false);
            Patch(typeof(BlueprintCreatorSystem), "ApplyLayout", nameof(BeforePreviewLayout), false);
            Patch(typeof(BlueprintCreatorSystem), "ConfigureBlueprintBuilding", nameof(AfterConfigure), true);
            Patch(typeof(SaveBlueprintUI), "SaveLocalBlueprint", nameof(BeforeSaveLocal), false);
            Patch(typeof(Blueprint), "IsMissingMods", nameof(CheckPortableDependency), false);
            if(MovedItemIndex==null)throw new MissingFieldException(typeof(HandRevertibleAction).FullName,"_itemIndex");
            Patch(typeof(PlacementHelper),"ItemNotMovable",nameof(AllowRegisteredAnchor),false);
            Patch(typeof(InteriorDesignerController),"GetSelectedStructureItemControllerIndex",nameof(AllowAnchorSelection),true);
            Patch(typeof(HandRevertibleAction),"Do",nameof(AfterNativeMove),true);
            Patch(typeof(HandRevertibleAction),"Undo",nameof(AfterNativeMoveUndo),true);
            Patch(typeof(BuildingManager),"LoadItems",nameof(AfterItemsLoaded),true);
            Patch(typeof(BuildingManager), nameof(BuildingManager.SerializeInteriorDesign), nameof(AfterInteriorDesignSaved), true);
            Patch(typeof(BuildingManager), "ExitFromHamptonsBuilding", nameof(BeforeHamptonsExit), false);
            Patch(typeof(InteriorDesignerUI),"OnSaveBlueprintUIClosed",nameof(BeforeSavedBlueprintClosed),false);
            Patch(typeof(InteriorDesignerUI),"OnSaveBlueprintUIClosed",nameof(AfterSavedBlueprintClosed),true);
            Patch(typeof(LayoutScreenshotGenerator),"GenerateThumbnails",nameof(BeforeThumbnail),false);
            Patch(typeof(LayoutScreenshotGenerator),"GenerateThumbnails",nameof(AfterThumbnail),true);
            Patch(typeof(PlayerController), nameof(PlayerController.SetNewDestination), nameof(BeforeDestination), false);
            Patch(typeof(PlayerController), nameof(PlayerController.SetNewDestination), nameof(AfterDestination), true);
            Patch(typeof(PlayerController), "HandleWasdNavigation", nameof(BeforeManualNavigation), false);
            Patch(typeof(PlayerController), "HandleWasdNavigation", nameof(AfterManualNavigation), true);
            Patch(typeof(ViewBlockingEntity), nameof(ViewBlockingEntity.OnIoLeftClick), nameof(BeforeRoadClick), false);
        }

        private static bool BeforeManualNavigation(PlayerController __instance, ref bool __state)
        {
            __state = WallEditorRuntime.Current?.ContinueManualPassage(__instance) == true;
            return !__state;
        }

        private static void AfterManualNavigation(PlayerController __instance, bool __state)
        {
            if (!__state)
                WallEditorRuntime.Current?.TryManualPassage(__instance);
        }

        private static bool BeforeRoadClick(ViewBlockingEntity __instance, ref bool __result)
        {
            if (!(__instance is Streets.BridgeController) || WallEditorRuntime.Current == null
                || !WallEditorRuntime.Current.ClickVillaRoad(__instance)) return true;
            __result = true;
            return false;
        }

        private static void BeforeDestination(PlayerController __instance, ref Vector3 target, bool showParticleEffect,
            bool removeGoal, out WallEditorRuntime.StreetWalk __state)
        {
            __state = showParticleEffect && removeGoal && WallEditorRuntime.Current != null
                ? WallEditorRuntime.Current.FindStreetWalk(__instance, target) : null;
            if (__state != null) target = __state.Gate;
        }

        private static void AfterDestination(PlayerController __instance, WallEditorRuntime.StreetWalk __state,
            Vector3 ____lastSafeTarget, Vector3 __result)
        {
            if (__state != null && __result.Equals(____lastSafeTarget)
                && (__result - __state.Gate).sqrMagnitude < 0.25f && !__instance.NavigationDisabled)
                WallEditorRuntime.Current?.BeginStreetWalk(__instance, __state);
        }

        private static void BeforeThumbnail(LayoutScreenshotGenerator __instance,out Action __state)
        {
            var restore=WallEditorRuntime.Current?.CaptureBlueprintView();
            if(restore==null){__state=null;return;}
            bool active=__instance.gameObject.activeSelf;
            __state=()=>{try {restore();}finally {if(__instance!=null)__instance.gameObject.SetActive(active);}};
        }
        private static void AfterThumbnail(Action __state,ref Task __result)
        {
            if(__state!=null)__result=RestoreThumbnailView(__result,__state);
        }
        private static async Task RestoreThumbnailView(Task native,Action restore)
        {
            try {await native;}
            finally {restore();}
        }

        private static void BeforeCreatorInit(BlueprintCreatorSystem __instance)
        {
            if(__instance==null)return;
            var runtime=WallEditorRuntime.Current;
            if(runtime==null) {
                var bridge=Active??throw new InvalidOperationException("InsideWallEditor blueprint bridge is not active.");
                runtime=WallEditorModBase.CreateRuntime(bridge._logger,true,_loadedModId);
                bridge._earlyRuntime=runtime;
                Debug.Log("[InsideWallEditor] creator runtime started at native initialization, before blueprint import.");
            }
            if(!runtime.IsBlueprintCreatorRuntime)throw new InvalidOperationException("InsideWallEditor is still attached to a city context.");
            var owner=__instance.GetComponent<BlueprintRuntimeLifetime>()??__instance.gameObject.AddComponent<BlueprintRuntimeLifetime>();
            owner.Runtime=runtime;runtime.BlueprintLifetimeOwner=owner;
        }

        private static bool AllowRegisteredAnchor(IPlaceableItem target,ref bool __result)
        {
            if(!(target is ItemController item)||WallEditorRuntime.Current?.IsRegisteredAnchor(item)!=true)return true;
            __result=false;return false;
        }
        private static void AllowAnchorSelection(ref int __result)
        {
            if(__result<0||__result>=InteriorDesignerController.StructureItemControllersCache.Count)return;
            var item=InteriorDesignerController.StructureItemControllersCache[__result];
            if(WallEditorRuntime.Current?.IsRegisteredAnchor(item)==true&&InteriorDesignerController.ItemControllersCache.Contains(item))__result=-1;
        }
        private static void AfterNativeMove(HandRevertibleAction __instance,bool __result)
        {
            if(__result)WallEditorRuntime.Current?.RecordNativeAnchorMove(__instance,(int)MovedItemIndex.GetValue(__instance),false);
        }
        private static void AfterNativeMoveUndo(HandRevertibleAction __instance,bool __result)
        {
            if(__result)WallEditorRuntime.Current?.RecordNativeAnchorMove(__instance,(int)MovedItemIndex.GetValue(__instance),true);
        }
        private static void AfterItemsLoaded()=>WallEditorRuntime.Current?.RefreshAnchorTargets(true);

        private static void AfterInteriorDesignSaved(BuildingManager __instance)
            => WallEditorRuntime.Current?.RefreshSavedInteriorDesign(__instance);

        private static void BeforeHamptonsExit(BuildingManager __instance)
            => WallEditorRuntime.Current?.SavePaintBeforeHouseExit(__instance);
        private static void BeforeSavedBlueprintClosed(InteriorDesignerUI __instance,bool hasSaved,out bool __state)
        {
            __state=__instance.undoAllAfterBlueprintSave;
            // The file is already written. Vanilla otherwise undoes every paint and
            // structure action before leaving the creator, showing the old floor.
            if(hasSaved&&WallEditorRuntime.Current?.KeepSavedBlueprintPreview==true)__instance.undoAllAfterBlueprintSave=false;
        }
        private static void AfterSavedBlueprintClosed(InteriorDesignerUI __instance,bool __state)
            =>__instance.undoAllAfterBlueprintSave=__state;

        private void Patch(Type type, string name, string hook, bool postfix)
            => Patch(type.GetMethod(name, Methods) ?? throw new MissingMethodException(type.FullName, name), hook, postfix);

        private void Patch(MethodInfo target, string hook, bool postfix)
        {
            if (target == null) throw new MissingMethodException("Blueprint insertion API is missing.");
            var provider = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly =>
            {
                var info = assembly.GetType("HarmonyLib.Harmony")?.GetMethod("GetPatchInfo", new[] { typeof(MethodBase) })
                    ?.Invoke(null, new object[] { target });
                return info?.GetType().GetProperty("Owners")?.GetValue(info) is IEnumerable owners && owners.Cast<object>().Any();
            }) ?? typeof(Harmony).Assembly;
            if (!_patchers.TryGetValue(provider, out var patcher))
            {
                patcher = Activator.CreateInstance(provider.GetType("HarmonyLib.Harmony", true), new object[] { PatchId });
                _patchers.Add(provider, patcher);
            }
            var method = Activator.CreateInstance(provider.GetType("HarmonyLib.HarmonyMethod", true),
                new object[] { typeof(BlueprintStructureBridge).GetMethod(hook, Methods) });
            patcher.GetType().GetMethods().Single(m => m.Name == "Patch" && m.GetParameters().Length == 5)
                .Invoke(patcher, new[] { target, postfix ? null : method, postfix ? method : null, null, null });
        }

        private static void BeforeCollect()=>WallEditorRuntime.Current?.BeforeBlueprintCollect();

        private static void AfterCollect(BusinessLayoutSet __result)
        {
            if (__result == null) return;
            var payload = WallEditorRuntime.Current?.CaptureBlueprint(__result);
            if (payload != null) Payloads.Add(__result, payload);
        }

        private static void BeforeSaveLocal(BusinessLayoutSet layoutSet)
        {
            // Only our structural layouts need a portable dependency. In
            // particular, preserve unknown dependencies of plain blueprints.
            if (layoutSet == null || !Payloads.TryGetValue(layoutSet, out var payload)) return;
            var required = layoutSet.requiredModIds ?? (layoutSet.requiredModIds = new List<string>());
            required.RemoveAll(id => id == "InsideWallEditor");
            // Local ModIds are absolute paths. Never publish those: use a stable portable alias.
            string dependency = ulong.TryParse(_loadedModId, out var steamId) && steamId != 0
                ? _loadedModId : "InsideWallEditor";
            if (!required.Contains(dependency)) required.Add(dependency);
            bool anotherLocalMod = ModLifecycleLoader.ActiveModIdsByScope.Values.SelectMany(ids => ids)
                .Any(id => id != _loadedModId && !id.All(char.IsDigit));
            // A loaded/shared layout may depend on an absent local mod. Its
            // unknown dependency cannot be attributed to our current session.
            if (payload.CollectedLocally && !anotherLocalMod) required.RemoveAll(id => id == "unknown");
        }

        private static bool CheckPortableDependency(Blueprint __instance, ref bool __result)
        {
            var required = __instance.metadata?.requiredModIds;
            if (required == null || !required.Contains("InsideWallEditor")) return true;
            var otherMods = required.Where(id => id != "InsideWallEditor").ToList();
            __result = otherMods.Count > 0 && !ModDiscoveryRegistry.IsDiscovered(otherMods);
            return false;
        }

        private static void BeforeSerialize(ref string path, BusinessLayoutSet layoutSet, out string __state)
        {
            __state = null;
            if (!Payloads.TryGetValue(layoutSet, out var payload)) return;
            payload.Validate(layoutSet);
            __state = path;
            path += ".iwe-native-" + Guid.NewGuid().ToString("N") + ".tmp";
        }

        private static void AfterSerialize(string path, BusinessLayoutSet layoutSet, string __state, ref Task __result)
        {
            if (__state != null && Payloads.TryGetValue(layoutSet, out var payload))
                __result = WriteExtension(__result, path, __state, payload);
        }

        internal static async Task WriteExtension(Task nativeWrite, string staging, string destination, BlueprintStructurePayload payload)
        {
            string temporary = staging + ".complete";
            try
            {
                await nativeWrite;
                var json = JObject.Parse(await File.ReadAllTextAsync(staging));
                json[BlueprintStructurePayload.JsonField] = JObject.FromObject(payload);
                // Publish the complete layout atomically, preserving the old one on write failure.
                await File.WriteAllTextAsync(temporary, json.ToString(Formatting.Indented));
                if (File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
                if (File.Exists(staging)) File.Delete(staging);
            }
        }

        private static void AfterDeserialize(string path, BusinessLayoutSet __result) => ReadExtension(path, __result);

        private static void AfterDeserializeAsync(string path, ref Task<BusinessLayoutSet> __result)
            => __result = ReadExtensionAsync(__result, path);

        private static async Task<BusinessLayoutSet> ReadExtensionAsync(Task<BusinessLayoutSet> nativeRead, string path)
        {
            var layout = await nativeRead;
            ReadExtension(path, layout);
            return layout;
        }

        internal static void ReadExtension(string path, BusinessLayoutSet layout)
        {
            if (layout == null) return;
            // Layouts also contain furniture; bound the whole file before parsing untrusted Workshop JSON.
            if (new FileInfo(path).Length > 64L * 1024 * 1024)
                throw new InvalidOperationException("Blueprint layout exceeds the supported size.");
            // This hook also runs on the game's entire business catalogue.
            // Skip furniture without materialising a second copy of every layout.
            Payloads.Remove(layout);
            JToken token = null;
            using (var stream = File.OpenText(path))
            using (var reader = new JsonTextReader(stream) { MaxDepth = 64 })
            {
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.PropertyName || reader.Depth != 1) continue;
                    bool extension = (string)reader.Value == BlueprintStructurePayload.JsonField;
                    if (!reader.Read()) throw new InvalidDataException("Incomplete blueprint property.");
                    if (extension) token = JToken.ReadFrom(reader);
                    else reader.Skip();
                }
            }
            if (token == null) return; // Older/plain blueprints remain native.
            string raw = token.ToString(Formatting.None);
            if (raw.Length > WallEditorSaveData.MaxJsonLength)
                throw new InvalidOperationException("InsideWallEditor blueprint exceeds the size limit.");
            var payload = JsonConvert.DeserializeObject<BlueprintStructurePayload>(raw, new JsonSerializerSettings
            {
                TypeNameHandling = TypeNameHandling.None, MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
                MissingMemberHandling = MissingMemberHandling.Error, MaxDepth = 16
            });
            if (payload == null) throw new InvalidOperationException("Missing InsideWallEditor blueprint data.");
            payload.Validate(layout);
            Payloads.Add(layout, payload);
        }

        private sealed class ImportState
        {
            internal string Address;
            internal BlueprintStructurePayload Payload;
            internal WallEditorRuntime Owner;
        }

        private static void BeforeInsert(BuildingRegistration buildingRegistration, ref BusinessLayoutSet layoutSet,
            bool isBlueprintCreator, out ImportState __state)
        {
            __state = null;
            if (layoutSet == null || !Payloads.TryGetValue(layoutSet, out var payload)) return;
            payload.Validate(layoutSet);
            var building = buildingRegistration?.BuildingCached;
            if (building == null || building.BuildingSize != payload.buildingSize || building.BuildingVersion != payload.buildingVersion)
                throw new InvalidOperationException("This structural blueprint requires the same building size and version.");
            var runtime = WallEditorRuntime.Current ?? throw new InvalidOperationException("InsideWallEditor is not active.");
            string address = runtime.BlueprintTargetAddress(buildingRegistration, isBlueprintCreator);
            runtime.ValidateBlueprintImport(address, payload);
            layoutSet = payload.ForDestination(layoutSet, address);
            __state = new ImportState { Address = address, Payload = payload, Owner = runtime };
        }

        private static void AfterInsert(ImportState __state)
        {
            if (__state?.Owner != null && __state.Owner == WallEditorRuntime.Current)
                __state.Owner.ImportBlueprint(__state.Address, __state.Payload);
        }

        private static void BeforePreview() => WallEditorRuntime.Current?.ResetBlueprintPreview();
        private static void AfterConfigure() => WallEditorRuntime.Current?.BlueprintBuildingReady();
        private static void BeforePreviewLayout(BlueprintCreatorSystem __instance)
        {
            // Attach before insertion so its postfix can rebuild walls before native LoadItems.
            var root = (Transform)typeof(BlueprintCreatorSystem).GetProperty("BuildingTransform", Methods).GetValue(__instance);
            WallEditorRuntime.Current?.ShowBlueprintPreview(root);
        }

        public void Dispose()
        {
            if(!_installed)return;
            _installed=false;
            if(_earlyRuntime!=null) {
                _earlyRuntime.Dispose();NativeArchitecture.Destroy(_earlyRuntime.gameObject);_earlyRuntime=null;
            }
            foreach (var patcher in _patchers.Values)
                patcher.GetType().GetMethod("UnpatchAll", new[] { typeof(string) }).Invoke(patcher, new object[] { PatchId });
            _patchers.Clear();
            Payloads = new ConditionalWeakTable<BusinessLayoutSet, BlueprintStructurePayload>();
            if(ReferenceEquals(Active,this))Active=null;
            _loadedModId = null;
        }
    }
}
