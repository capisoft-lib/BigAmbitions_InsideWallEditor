using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BigAmbitions.InteriorDesigner;
using BigAmbitions.InteriorDesigner.InteriorElements;
using Buildings;
using Newtonsoft.Json.Linq;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine;
using Object = UnityEngine.Object;

public static class ResidentialValidation
{
    public static void Run() => ShopValidation.RunHomes();
}

public static partial class ShopValidation
{
    public static void RunHomes() => RunFixtures("-homes", ExerciseHome);

    static void ExerciseHome(string name, bool baseline)
    {
        PrefabSize = "ba:buildingsize_" + name[0];
        PrefabVersion = int.Parse(name.Substring(1));
        Prefab = (GameObject)typeof(InsideWallNativeValidation).GetMethod("LoadBuilding", All)
            .Invoke(null, new object[] { "buildingstructure" + name + ".prefab" });
        StartRuntime(true);
        Manager.exitZones = Root.GetComponentsInChildren<ExitZone>().ToList();
        bool house = name.StartsWith("t");
        Check((bool)Runtime.GetType().GetProperty("IsHouse", All).GetValue(Runtime) == house, name + " residential tools");
        if (house) CheckCeiling(name);
        else CheckApartment(name);
    }

    private static IRevertibleAction FloorAction(string kind, int level, int x, int z)
        => (IRevertibleAction)Call(Runtime, "BuildFloorEditAction", Enum.Parse(T("FloorEditKind"), kind), level, x, z, x, z);

    static void CheckApartment(string name)
    {
        var perimeter = Native.Where(e => (bool)Static("NativeWallRemoval", "IsPerimeter", e)).ToArray();
        var exterior = perimeter.Where(e => e.gameObject.activeInHierarchy && (bool)Static("NativeArchitecture", "IsExterior", e)
            && (bool)Static("NativeWallRemoval", "IsPlainModule", e)).ToArray();
        var partitions = Native.Where(e => e.gameObject.activeInHierarchy && (bool)Call(Runtime, "CanRemoveNative", e)
            && (bool)Static("NativeWallRemoval", "IsPlainModule", e)).ToArray();
        var exits = Manager.exitZones.Select(e => e.transform.position).ToArray();
        Debug.Log("HOME " + name + " perimeter=" + perimeter.Length + " exterior=" + exterior.Length + " partitions=" + partitions.Length + " exits=" + exits.Length);
        Check(perimeter.Length > 0 && perimeter.All(e => !(bool)Call(Runtime, "CanRemoveNative", e)), name + " apartment perimeter protected");
        Check(FloorAction("Draw", 1, 0, 0) == null && Call(Runtime, "BuildHouseClearAction", true, 0) == null, name + " house tools refused");
        Mode("Door");
        Check(exterior.All(w => Plan(w) == null), name + " interior door refused on facade");
        var addDoor = partitions.Select(w => Plan(w)).FirstOrDefault(a => a != null);
        Check(addDoor != null, name + " compatible interior partition found");
        {
            Check(addDoor.Do() && Cells.Count(c => Kind(c) == "Door") == 1, name + " interior door placed");
            var opening = Cells.Single(c => Kind(c) == "Door");
            Vector3 center = (Vector3)opening.GetType().GetProperty("Center", All).GetValue(opening);
            var obstacle = new GameObject("Furniture in an apartment doorway");
            try
            {
                int mask = Helpers.LayerHelper.interactiveItemsAndOutlinedLayerMask;
                obstacle.layer = Enumerable.Range(0, 32).First(i => (mask & (1 << i)) != 0);
                obstacle.AddComponent<BoxCollider>().size = new Vector3(.3f, .5f, .3f);
                center.y = (float)Get(opening, "y") + .3f;
                obstacle.transform.position = Root.transform.TransformPoint(center);
                Physics.SyncTransforms();
                Check(!addDoor.Undo() && Cells.Any(c => Kind(c) == "Door"), name + " occupied doorway cannot be closed by undo");
                obstacle.SetActive(false);
                Check(addDoor.Undo() && Cells.Length == 0 && partitions.All(w => w.gameObject.activeSelf), name + " apartment door undone");
                obstacle.SetActive(true);
                Physics.SyncTransforms();
                Check(!addDoor.Do() && Cells.Length == 0, name + " occupied doorway cannot be recreated by redo");
            }
            finally { Object.DestroyImmediate(obstacle); }
            Check(addDoor.Do() && addDoor.Undo(), name + " redo resumes after moving the furniture");
        }
        Mode("Window");
        Check(partitions.All(w => Plan(w) == null), name + " window refused on interior partition");
        var add = exterior.Select(w => Plan(w)).FirstOrDefault(a => a != null);
        Check(add != null && add.Do(), name + " apartment window placed");
        var window = Cells.Single(c => Kind(c) == "Window");
        var move = exterior.Where(w => w.gameObject.activeInHierarchy).Reverse().Select(w => Plan(w, window)).FirstOrDefault(a => a != null);
        Check(move != null && move.Do() && Cells.Count(c => Kind(c) == "Window") == 1, name + " apartment window moved");
        Check(move.Undo() && move.Do(), name + " window undo and redo");
        Check(exits.SequenceEqual(Manager.exitZones.Select(e => e.transform.position)) && Manager.exitZones.All(e => e.gameObject.activeInHierarchy),
            name + " apartment exits preserved");
        var layout = new BusinessLayoutSet { BuildingSize = PrefabSize, BuildingVersion = PrefabVersion };
        var payload = Call(Runtime, "CaptureBlueprint", layout);
        var malformed = JObject.FromObject(payload).ToObject(payload.GetType());
        Set(((IEnumerable)Get(Get(malformed, "structure"), "cells")).Cast<object>().First(), "height", .1f);
        bool rejected = false;
        try { Call(Runtime, "ImportBlueprint", Address, malformed); }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is InvalidOperationException) { rejected = true; }
        Check(rejected && move.Undo() && add.Undo() && Cells.Length == 0, name + " rejected plan preserves undo and restores native wall");
        var pending = exterior.Select(w => Plan(w)).First(a => a != null);
        Call(Runtime, "ImportBlueprint", Address, payload);
        var saved = (string)Call(Data, "Write");
        Check(Cells.Count(c => Kind(c) == "Window") == 1, name + " apartment plan imported");
        bool staleDo = pending.Do();
        bool staleUndo = move.Undo();
        Check(!staleDo && !staleUndo && saved == (string)Call(Data, "Write"), name + " pre-import actions refused in the same room");
    }

    private static void LoadBuildingSizes()
    {
        var loader = typeof(InsideWallNativeValidation);
        var locator = (ResourceLocationMap)loader.GetField("locator", All).GetValue(null);
        var bundles = (Dictionary<string, AssetBundle>)loader.GetField("bundles", All).GetValue(null);
        var sizes = new List<BuildingSizeData>();
        if (!locator.Locate(BuildingSizeHelper.AddressableLabel, typeof(BuildingSizeData), out var locations))
            throw new Exception("Native building sizes missing");
        foreach (var location in locations)
        {
            loader.GetMethod("LoadBundle", All).Invoke(null, new object[] { location });
            var size = bundles.Values.Select(bundle => bundle.LoadAsset<BuildingSizeData>(location.InternalId)).FirstOrDefault(data => data != null);
            if (size != null) sizes.Add(size);
        }
        BuildingSizeHelper.OnBuildingSizesLoaded(sizes);
    }
    private static bool sizesLoaded;
    static void CheckCeiling(string name)
    {
        if (!sizesLoaded) { LoadBuildingSizes(); sizesLoaded = true; }
        var grid = Runtime.GetType().GetProperty("BuildGrid", All).GetValue(Runtime);
        var plot = ((IEnumerable)Get(grid, "_plot")).Cast<(int x, int z)>().ToHashSet();
        float ground = (float)Call(grid, "Height", 0);
        bool Clear((int x, int z) p) => (bool)Call(Runtime, "CanEditFloor", Enum.Parse(T("FloorEditKind"), "Opening"), 1, p.x, p.z, p.x, p.z, null);
        var spot = plot.First(p => plot.Contains((p.x+1,p.z)) && Clear(p) && Clear((p.x+1,p.z)));
        var draw = FloorAction("Draw", 1, spot.x, spot.z);
        Check(draw != null && draw.Do(), name + " added ceiling");
        var cursor = Root.transform.TransformPoint(new Vector3(spot.x+.5f,ground,spot.z+.5f));
        object[] args = {cursor, 2.5f, null};
        Check((bool)Runtime.GetType().GetMethod("TryGetBuiltCeiling", All).Invoke(Runtime, args) && args[2] != null, name + " overhead support exists");
        var item = ScriptableObject.CreateInstance<BigAmbitions.Items.Item>();
        var lamp = new GameObject("Downstairs ceiling light");
        var items = Manager.allItemControllers;
        ItemController controller = null;
        try
        {
            lamp.SetActive(false);
            item.snapToCeiling = true;
            var instance = (BigAmbitions.Items.ItemInstance)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(BigAmbitions.Items.ItemInstance));
            Set(instance, "_itemCached", item);
            controller = lamp.AddComponent<ItemController>();
            Set(controller, "_item", item);
            Set(controller, "_itemInstance", instance);
            items.Add(controller);
            lamp.transform.position = new Vector3(cursor.x, (float)args[2], cursor.z);
            Check(Clear((spot.x+1,spot.z)), name + " chandelier leaves adjacent tile editable");
            Check(FloorAction("Remove", 1, spot.x, spot.z) == null, name + " chandelier prevents ceiling removal");
            Check(FloorAction("Opening", 1, spot.x, spot.z) == null, name + " chandelier prevents floor opening");
            Check(!draw.Undo(), name + " chandelier prevents unsafe undo");
            item.snapToCeiling = false;
            Check(Clear(spot), name + " ordinary downstairs furniture allows ceiling edits");
        }
        finally
        {
            items?.Remove(controller);
            Object.DestroyImmediate(lamp);
            Object.DestroyImmediate(item);
        }
        Check(draw.Undo(), name + " freed tile can be removed");
        if (name != "t1" && name != "t5" && name != "t16") return;
        Check(draw.Do(), name + " freed tile can be recreated");
        var anchors = Call(Data, "GetAnchors", Address);
        var pose = Activator.CreateInstance(T("BuildingAnchorPose"), true);
        var previousMove = (IRevertibleAction)Activator.CreateInstance(T("AnchorMoveAction"), All, null,
            new[] { Runtime, Address, anchors, anchors, pose }, null);
        var layout = new BusinessLayoutSet { BuildingSize = PrefabSize, BuildingVersion = PrefabVersion };
        var blueprint = Call(Runtime, "CaptureBlueprint", layout);
        Call(Runtime, "ImportBlueprint", Address, blueprint);
        Check(!draw.Undo(), name + " previous floor action refused after plan change");
        Check(!previousMove.Do() && !previousMove.Undo(), name + " previous logistics action refused after plan change");
    }
}
