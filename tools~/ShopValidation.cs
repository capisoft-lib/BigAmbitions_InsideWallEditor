using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using BigAmbitions.InteriorDesigner;
using BigAmbitions.InteriorDesigner.Tools;
using Buildings.Indoors.InteriorDesign;
using BigAmbitions.InteriorDesigner.InteriorElements;
using UnityEngine.AddressableAssets.ResourceLocators;

public static partial class ShopValidation
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static Assembly Mod;
    private static readonly List<string> Checks = new List<string>();
    private static GameObject Root, ManagerHost;
    private static Component Runtime;
    private static BuildingManager Manager;
    private static object Architecture;
    private static GameObject Prefab;
    private static int PrefabVersion;
    private static string PrefabSize;
    private static Type T(string name) => Mod.GetType("InsideWallEditor." + name, true);
    private static string Arg(string key) { var a = Environment.GetCommandLineArgs(); return a[Array.IndexOf(a, key) + 1]; }
    private static object Get(object obj, string key) => obj.GetType().GetField(key, All).GetValue(obj);
    private static void Set(object obj, string key, object value) => obj.GetType().GetField(key, All).SetValue(obj, value);
    private static object Call(object obj, string name, params object[] args)
    {
        var method = obj.GetType().GetMethod(name, All); var parameters = method.GetParameters();
        var values = new object[parameters.Length]; Array.Copy(args, values, args.Length);
        for (int i = args.Length; i < values.Length; i++) values[i] = Type.Missing;
        return method.Invoke(obj, values);
    }
    private static object Static(string type, string name, params object[] args) => T(type).GetMethod(name, All).Invoke(null, args);
    private static void Check(bool value, string name) { if (!value) throw new Exception(name); Checks.Add(name); Debug.Log("SHOP PASS " + name); }
    private static InteriorElement[] Native => (InteriorElement[])Get(Runtime, "_nativeElements");
    private static IEnumerable<InteriorElement> Dynamic => ((IEnumerable)Get(Runtime, "_elements")).Cast<InteriorElement>();

    private const string Address = "InsideWallEditor blueprint workspace";
    private static object Payload(BusinessLayoutSet layout)
    {
        var table = T("BlueprintStructureBridge").GetField("Payloads", All).GetValue(null); var args = new object[] { layout, null };
        Check((bool)table.GetType().GetMethod("TryGetValue").Invoke(table, args), "structural blueprint payload read and validated"); return args[1];
    }
    private static void StartRuntime(bool residential = false)
    {
        InteriorElementsHelper.InteriorElementsCache.Clear();
        Root = UnityEngine.Object.Instantiate(Prefab); Root.name = "Shop integration fixture";
        var building = ScriptableObject.CreateInstance<Buildings.Building>(); building.BuildingSize = PrefabSize; building.BuildingVersion = PrefabVersion; building.BuildingType = residential ? "ba:buildingtype_residential" : "ba:buildingtype_retail";
        Manager.building = building; Manager.buildingRegistration = new BuildingRegistration { BuildingCached = building, RentedByPlayer = true };
        Manager.currentBuildingVersion = Root.transform; Manager.multipleHeightsBuildingController = Root.GetComponent<MultipleHeightsBuildingController>(); if (Manager.multipleHeightsBuildingController != null) Manager.multipleHeightsBuildingController.currentHeightIndex = 0;
        foreach (var e in Root.GetComponentsInChildren<InteriorElement>(true)) InteriorElementsHelper.InteriorElementsCache[e.UUID] = e;
        Runtime = (Component)Static("WallEditorModBase", "CreateRuntime", null, true, "fixture"); ((Behaviour)Runtime).enabled = false;
        Set(Runtime, "_architecture", Architecture); Call(Runtime, "AttachBuilding", Root.transform, Address);
        Check(Get(Runtime, "_anchor") != null, PrefabSize + PrefabVersion + " runtime attached without game-scene services");
    }
    private static void StopRuntime()
    {
        if (Runtime != null) { var host = Runtime.gameObject; Call(Runtime, "Dispose"); UnityEngine.Object.DestroyImmediate(host); Runtime = null; }
        if (Root != null) { UnityEngine.Object.DestroyImmediate(Root); Root = null; }
        if (Manager != null && Manager.building != null) UnityEngine.Object.DestroyImmediate(Manager.building);
    }
    private static void LoadNativeAssets()
    {
        string game = Arg("-nativeGame"); var raw = File.ReadAllText(Path.Combine(game, "Big Ambitions_Data/StreamingAssets/aa/catalog.json"))
            .Replace("{UnityEngine.AddressableAssets.Addressables.RuntimePath}", Path.Combine(game, "Big Ambitions_Data/StreamingAssets/aa").Replace('\\', '/'));
        var loader = typeof(InsideWallNativeValidation); var locator = JsonUtility.FromJson<ContentCatalogData>(raw).CreateLocator(); loader.GetField("locator", All).SetValue(null, locator);
        GameObject Load(string key) => (GameObject)loader.GetMethod("LoadBuilding", All).Invoke(null, new object[] { key });
        Prefab = Load("buildingstructuret1.prefab");
        Architecture = Static("NativeArchitecture", "Capture", Prefab, Load("buildingstructurea1.prefab"), Load("buildingstructuren1.prefab"), Load("buildingstructurec1.prefab"), Load("buildingstructuret10.prefab"), Load("buildingstructuret6.prefab"));
        var presets = new Dictionary<string, InteriorMaterialPreset>();
        if (!locator.Locate("InteriorMaterialPresets", typeof(InteriorMaterialPreset), out var locations)) throw new Exception("Native material preset catalog missing");
        var bundles = (Dictionary<string, AssetBundle>)loader.GetField("bundles", All).GetValue(null);
        foreach (var location in locations)
        {
            loader.GetMethod("LoadBundle", All).Invoke(null, new object[] { location });
            foreach (var bundle in bundles.Values) { var preset = bundle.LoadAsset<InteriorMaterialPreset>(location.InternalId); if (preset != null) { presets[preset.uuid] = preset; break; } }
        }
        typeof(InteriorElementsHelper).GetProperty("PresetsDictionary", All).SetValue(null, presets);
    }
    static string MeshName(InteriorElement wall) => wall.meshFilter?.sharedMesh?.name ?? "";
    static void Mode(string mode) => Set(Runtime, "_mode", Enum.Parse(T("WallEditorMode"), mode));
    static object Data => Get(Runtime, "_data");
    static object[] Cells => ((IEnumerable)Call(Data, "GetCells", Address)).Cast<object>().ToArray();
    static string Kind(object cell) => Get(cell, "kind").ToString();
    static IRevertibleAction Plan(InteriorElement wall, object moved = null, InteriorElement source = null)
        => (IRevertibleAction)Call(Runtime, "PlanOpening", null, wall, wall.transform.TransformPoint(new Vector3(0, 1, -.5f)), moved, source);
    private static void CheckObstructions(string name, InteriorElement frame, object door, InteriorElement target)
    {
        // Put a real box on a furniture physics layer after selecting the door.
        // Rechecking both ends at commit time must reject the entire action.
        int mask = Helpers.LayerHelper.interactiveItemsAndOutlinedLayerMask;
        var blocker = new GameObject("Shop fixture obstacle");
        try
        {
            blocker.layer = Enumerable.Range(0, 32).First(i => (mask & (1 << i)) != 0);
            blocker.AddComponent<BoxCollider>().size = Vector3.one * .25f;
            foreach (var wall in new[] { frame, target })
            {
                var bounds = wall.elementRenderer.bounds;
                blocker.transform.position = new Vector3(bounds.center.x, bounds.min.y + 1, bounds.center.z);
                Physics.SyncTransforms();
                Check(Plan(target, door, frame) == null && Cells.Length == 0 && frame.gameObject.activeSelf,
                    name + (wall == frame ? " occupied source" : " occupied destination") + " rejected without mutation");
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(blocker);
            Physics.SyncTransforms();
        }
    }

    // Bake two unconnected strips in the coordinate system of the actual
    // relocated door. The runtime alone has to bridge the old pre-baked gap.
    private static void CheckPassage(string name, InteriorElement door)
    {
        var settings = NavMesh.GetSettingsByID(0);
        settings.agentRadius = .15f;
        settings.agentHeight = 1.8f;
        settings.overrideVoxelSize = true;
        settings.voxelSize = .04f;
        var sources = new List<NavMeshBuildSource>();
        foreach (float z in new[] { -.9f, .9f })
            sources.Add(new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Box,
                size = new Vector3(1.4f, .1f, 1.4f),
                transform = Matrix4x4.Translate(new Vector3(0, -.05f, z))
            });
        var nav = NavMeshBuilder.BuildNavMeshData(settings, sources, new Bounds(Vector3.zero, new Vector3(5, 6, 6)), Vector3.zero, Quaternion.identity);
        Vector3 center = door.transform.TransformPoint(new Vector3(0, 0, -.5f));
        Vector3 a = center + door.transform.forward * .9f, b = center - door.transform.forward * .9f;
        var surfaces = Root.GetComponentsInChildren<Unity.AI.Navigation.NavMeshSurface>();
        var instance = default(NavMeshDataInstance);
        bool PathExists(Vector3 from, Vector3 to)
        {
            var path = new NavMeshPath();
            return NavMesh.CalculatePath(from, to, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete
                && path.corners.All(point => Vector3.Distance(point, center) < 1.25f);
        }
        try
        {
            var filter = new NavMeshQueryFilter { agentTypeID = 0, areaMask = NavMesh.AllAreas };
            bool sampleA = NavMesh.SamplePosition(a, out var aHit, .6f, filter);
            bool sampleB = NavMesh.SamplePosition(b, out var bHit, .6f, filter);
            bool Connected(Vector3 from, Vector3 to)
            {
                var path = new NavMeshPath();
                return NavMesh.CalculatePath(from, to, filter, path) && path.status == NavMeshPathStatus.PathComplete;
            }
            Debug.Log("ROUTE " + name + " center=" + center + " surfaces=" + surfaces.Length + " exits=" + Manager.exitZones.Count);
            Check(sampleA && sampleB && PathExists(aHit.position, bHit.position) && PathExists(bHit.position, aHit.position),
                name + " both sides connected directly on the native floor");
            Check(Manager.exitZones.Any(exit => NavMesh.SamplePosition(exit.transform.position, out var hit, 1.5f, filter)
                && Connected(aHit.position, hit.position) && Connected(bHit.position, hit.position)),
                name + " both sides reach a common store exit");
            foreach (var s in surfaces) s.RemoveData();
            Call(Runtime, "RefreshPassages");
            instance = NavMesh.AddNavMeshData(nav, center, door.transform.rotation);
            Check(!PathExists(a, b), name + " unbridged floor gap");
            Call(Runtime, "RefreshPassages");
            Check(PathExists(a, b) && PathExists(b, a), name + " relocated door has a two-way navigation path");
            var blocker = new GameObject("Movable low counter");
            try
            {
                int mask = Helpers.LayerHelper.interactiveItemsAndOutlinedLayerMask;
                blocker.layer = Enumerable.Range(0, 32).First(i => (mask & (1 << i)) != 0);
                blocker.transform.position = center + Vector3.up * .4f;
                blocker.transform.rotation = door.transform.rotation;
                blocker.AddComponent<BoxCollider>().size = new Vector3(.9f, .8f, .25f);
                Call(Runtime, "RefreshPassages");
                Check(!PathExists(a, b) && !PathExists(b, a), name + " furniture blocks relocated door in both directions");
            }
            finally { UnityEngine.Object.DestroyImmediate(blocker); }
            Call(Runtime, "RefreshPassages");
            Check(PathExists(a, b) && PathExists(b, a), name + " moving furniture away restores passage");
        }
        finally
        {
            if (instance.valid) instance.Remove();
            UnityEngine.Object.DestroyImmediate(nav);
            foreach (var s in surfaces) s.AddData();
        }
    }

    static void Exercise(string name, bool baseline)
    {
        PrefabSize = "ba:buildingsize_" + name[0];
        PrefabVersion = int.Parse(name.Substring(1));
        Prefab = (GameObject)typeof(InsideWallNativeValidation).GetMethod("LoadBuilding", All).Invoke(null, new object[] { "buildingstructure" + name + ".prefab" });
        StartRuntime();
        Manager.exitZones = Root.GetComponentsInChildren<ExitZone>().ToList();
        var frames = Native.Where(e => e.gameObject.activeInHierarchy && MeshName(e).StartsWith("SM_Partition_Door_")).ToArray();
        var leaves = Root.GetComponentsInChildren<MeshFilter>().Where(e => e.sharedMesh?.name == "InsideDoor").ToArray();
        var walls = Native.Where(e => e.gameObject.activeInHierarchy && MeshName(e).StartsWith("SM_Partition_") && (bool)Static("NativeWallRemoval", "IsPlainModule", e)).ToArray();
        var outside = Native.Where(e => e.gameObject.activeInHierarchy && MeshName(e).StartsWith("SM_Perimeter_") && (bool)Static("NativeWallRemoval", "IsPlainModule", e) && (bool)Static("NativeArchitecture", "IsExterior", e)).ToArray();
        Debug.Log("SHOP " + name + " frames=" + frames.Length + " leaves=" + leaves.Length + " partitions=" + walls.Length + " ext=" + outside.Length + " exits=" + Manager.exitZones.Count);
        foreach (var frame in frames) Debug.Log("FRAME " + frame.name + " " + Root.transform.InverseTransformPoint(frame.transform.TransformPoint(new Vector3(0, 0, -.5f))).ToString("F4") + " " + string.Join(",", leaves.Where(l => l.transform.parent == frame.transform.parent).Select(l => frame.transform.InverseTransformPoint(l.transform.position).ToString("F3"))));
        Check(frames.Length > 0 && leaves.Length >= frames.Length, name + " native WC fixtures present");
        var empty = Call(Data, "GetCells", Address);
        foreach (var frame in frames)
        {
            var action = (IRevertibleAction)Activator.CreateInstance(T("WallEditorAction"), All, null, new object[] { Runtime, Address, empty, empty, new string[0], new[] { frame.UUID }, null, null, null, null, null, null }, null);
            Check(action.Do() && !frame.gameObject.activeSelf, name + " frame removed");
            int remaining = leaves.Count(l => l.gameObject.activeInHierarchy);
            Debug.Log("LEAVES " + name + " " + remaining + "/" + leaves.Length);
            Check(remaining == leaves.Length - (baseline ? 0 : 1), name + (baseline ? " 1.0.3 reproduces floating leaf" : " exactly one matching leaf removed"));
            Check(action.Undo() && frame.gameObject.activeSelf && leaves.All(l => l.gameObject.activeInHierarchy), name + " original restored");
        }
        if (baseline) return;
        var exits = Manager.exitZones.Select(e => e.transform.position).ToArray();
        Check(frames.Length > 0 && walls.Length > 0 && outside.Length >= 4, name + " representative targets exist");
        Mode("Door");
        foreach (var frame in frames)
        {
            var leaf = leaves.Single(l => l.transform.parent == frame.transform.parent && Mathf.Abs(frame.transform.InverseTransformPoint(l.transform.position).x) < .55f && Mathf.Abs(frame.transform.InverseTransformPoint(l.transform.position).z + .5f) < .1f);
            var center = leaf.transform.TransformPoint(leaf.sharedMesh.bounds.center);
            Ray exposed = default;
            bool Pick(Vector3 direction)
            {
                var pickArgs = new object[] { new Ray(center - direction * .22f, direction), null, null };
                bool hit = (bool)Runtime.GetType().GetMethod("TrySelectWall", All).Invoke(Runtime, pickArgs);
                Debug.Log("PICK " + name + " " + frame.name + " from " + direction + " hit " + ((InteriorElement)pickArgs[1])?.name);
                if (!hit || (InteriorElement)pickArgs[1] != frame) return false;
                exposed = (Ray)pickArgs[0];
                return true;
            }
            Check(Pick(leaf.transform.forward) | Pick(-leaf.transform.forward), name + " pick the loose leaf from an exposed side");
            Check((bool)Call(Runtime, "CollectDemolitionTarget", exposed, false)
                && ((IEnumerable)Get(Runtime, "_eraseNativeWalls")).Cast<InteriorElement>().Single() == frame, name + " demolition selects only the matching frame");
            Call(Runtime, "CancelDrag");
            Call(Runtime, "SelectDoorMove");
            Call(Runtime, "ClickDoorMove", outside.First(), outside.First().transform.position);
            Check(Get(Runtime, "_movingDoor") == null, name + " perimeter cannot be picked as a door");
            Call(Runtime, "ClickDoorMove", frame, center);
            Call(Runtime, "ClickDoorMove", outside.First(), outside.First().transform.position);
            Check(Get(Runtime, "_movingDoor") != null && Cells.Length == 0, name + " invalid destination keeps the selection");
            Call(Runtime, "CancelDrag");
            Check(Get(Runtime, "_movingDoor") == null && Get(Runtime, "_previewRoot") == null && leaf.gameObject.activeSelf && frame.gameObject.activeSelf && Cells.Length == 0, name + " cancelled move leaves original intact");
            Call(Runtime, "ClickDoorMove", frame, center);
            var door = Get(Runtime, "_movingDoor");
            Check(door != null && Get(Runtime, "_previewRoot") != null, name + " select native WC door");
            Check(Plan(outside.First(), door, frame) == null && Cells.Length == 0 && frame.gameObject.activeSelf, name + " exterior target rejected without mutation");
            var target = walls.First(w => Plan(w, door, frame) != null);
            CheckObstructions(name, frame, door, target);
            var move = Plan(target, door, frame);
            Check(move != null && move.Do(), name + " move native door");
            Check(!leaf.gameObject.activeSelf && !frame.gameObject.activeSelf && Cells.Count(c => Kind(c) == "Door") == 1 && Cells.Any(c => Kind(c) == "Wall"), name + " old opening filled");
            Check(Dynamic.Count(e => e.doorController != null) == 1 && Dynamic.Any(e => MeshName(e) == "SM_Partition_1x4.5"), name + " real frame, leaf and new wall");
            var placed = Dynamic.Single(e => e.doorController != null);
            var threshold = placed.transform.TransformPoint(new Vector3(0, 0, -.5f));
            var normal = placed.transform.forward;
            CheckPassage(name, placed);
            Check(move.Undo() && leaf.gameObject.activeSelf && frame.gameObject.activeSelf && Cells.Length == 0, name + " undo native move");
            Check(!Root.GetComponentsInChildren<OffMeshLink>().Any(), name + " no stale passage after undo");
            var obstruction = new GameObject("Obstacle on approach");
            try
            {
                int mask = Helpers.LayerHelper.interactiveItemsAndOutlinedLayerMask;
                obstruction.layer = Enumerable.Range(0, 32).First(i => (mask & (1 << i)) != 0);
                obstruction.AddComponent<BoxCollider>().size = Vector3.one * .25f;
                foreach (float offset in new[] { -.65f, .65f })
                {
                    obstruction.transform.position = threshold + normal * offset + Vector3.up * .4f;
                    Physics.SyncTransforms();
                    Check(Plan(target, door, frame) == null && Cells.Length == 0,
                        name + " low obstacle on approach " + offset + " prevents move");
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(obstruction);
                Physics.SyncTransforms();
            }
            Check(move.Do() && !leaf.gameObject.activeSelf, name + " redo native move");
            var added = Dynamic.Single(e => e.doorController != null);
            Call(Runtime, "ClickDoorMove", added, added.transform.position);
            var again = Get(Runtime, "_movingDoor");
            var moveAgain = walls.Where(w => w.gameObject.activeInHierarchy).Select(w => Plan(w, again)).FirstOrDefault(a => a != null);
            Check(again != null && moveAgain != null && moveAgain.Do() && Cells.Count(c => Kind(c) == "Door") == 1 && moveAgain.Undo(), name + " move a placed door and undo");
            Check(move.Undo() && Cells.Length == 0, name + " complete undo chain");
        }
        var doubleDoors = Native.Where(e => e.gameObject.activeInHierarchy && MeshName(e).StartsWith("SM_Partition_DoubleDoor_")).ToArray();
        if (name == "c1" || name == "c2" || name == "m1") Check(doubleDoors.Length > 0, name + " double door fixture present");
        foreach (var frame in doubleDoors)
        {
            Call(Runtime, "SelectDoorMove");
            Call(Runtime, "ClickDoorMove", frame, frame.transform.position);
            var door = Get(Runtime, "_movingDoor");
            Check(door != null && (int)Get(door, "span") == 3, name + " select native double door");
            var move = walls.Select(w => Plan(w, door, frame)).FirstOrDefault(a => a != null);
            Check(move != null && move.Do() && !frame.gameObject.activeSelf && Cells.Count(c => Kind(c) == "Door" && (int)Get(c, "span") == 3) == 1
                && Dynamic.Count(e => MeshName(e).StartsWith("SM_Partition_DoubleDoor_")) == 1, name + " move native double door");
            Check(move.Undo() && frame.gameObject.activeSelf && Cells.Length == 0, name + " undo double door");
        }
        var firstDoor = frames.First();
        var moveDoor = walls.Select(w => Plan(w, Call(Runtime, "DescribeNativeDoor", firstDoor), firstDoor)).First(a => a != null);
        Check(moveDoor.Do(), name + " door before combined export");
        Mode("Window");
        var add = outside.Select(w => Plan(w)).FirstOrDefault(a => a != null);
        Check(add != null && add.Do(), name + " add window on shop exterior");
        var window = Cells.Single(c => Kind(c) == "Window");
        var moveWindow = outside.Where(w => w.gameObject.activeInHierarchy).Reverse().Select(w => Plan(w, window)).FirstOrDefault(a => a != null);
        Check(moveWindow != null && moveWindow.Do() && Cells.Count(c => Kind(c) == "Window") == 1, name + " move shop window");
        Check(moveWindow.Undo() && moveWindow.Do(), name + " undo and redo window");
        Check(exits.SequenceEqual(Manager.exitZones.Select(e => e.transform.position)) && Manager.exitZones.All(e => e.gameObject.activeInHierarchy), name + " street exits intact");
        var raw = (string)Call(Data, "Write");
        Check((string)Call(Static("WallEditorSaveData", "Read", raw), "Write") == raw, name + " save record round trip");
        Manager.SerializeInteriorDesign();
        var layout = new BusinessLayoutSet { BuildingSize = PrefabSize, BuildingVersion = PrefabVersion, interiorDesigns = Manager.buildingRegistration.interiorDesigns };
        var payload = Call(Runtime, "CaptureBlueprint", layout);
        var json = JObject.FromObject(layout); json["InsideWallEditor"] = JObject.FromObject(payload);
        var path = Path.Combine(Path.GetDirectoryName(Arg("-logFile")), "shop-layout.json");
        File.WriteAllText(path, json.ToString());
        StopRuntime(); StartRuntime();
        var loaded = JsonConvert.DeserializeObject<BusinessLayoutSet>(File.ReadAllText(path));
        Static("BlueprintStructureBridge", "ReadExtension", path, loaded);
        var imported = Payload(loaded);
        Manager.buildingRegistration.interiorDesigns = ((BusinessLayoutSet)Call(imported, "ForDestination", loaded, Address)).interiorDesigns;
        Call(Runtime, "ImportBlueprint", Address, imported);
        Check(Cells.Count(c => Kind(c) == "Door") == 1 && Cells.Count(c => Kind(c) == "Window") == 1 && Dynamic.Count(e => e.doorController != null) == 1, name + " reopen blueprint");
        Check(Root.GetComponentsInChildren<MeshFilter>().Count(l => l.sharedMesh?.name == "InsideDoor" && !l.transform.IsChildOf(((GameObject)Get(Runtime, "_structureRoot")).transform)) == leaves.Length - 1, name + " no orphan on reload");
        Check(!moveDoor.Undo(), name + " stale undo rejected");
        var prior = (string)Call(Data, "Write");
        var malformed = JObject.FromObject(imported).ToObject(imported.GetType());
        Set(((IEnumerable)Get(Get(malformed, "structure"), "cells")).Cast<object>().First(), "height", .1f);
        bool rejected = false;
        try { Call(Runtime, "ImportBlueprint", Address, malformed); }
        catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { rejected = true; }
        Check(rejected && (string)Call(Data, "Write") == prior && Dynamic.Count(e => e.doorController != null) == 1,
            name + " invalid blueprint leaves existing structure intact");
        File.WriteAllText(path, "{\"Items\":[{\"InsideWallEditor\":{}}]}");
        Static("BlueprintStructureBridge", "ReadExtension", path, loaded);
        var table = T("BlueprintStructureBridge").GetField("Payloads", All).GetValue(null);
        Check(!(bool)table.GetType().GetMethod("TryGetValue").Invoke(table, new object[] { loaded, null }),
            name + " plain blueprint cannot inherit an old or nested extension");
    }

    public static void Run() => RunFixtures("-shops", Exercise);

    public static void RunPaintPersistence() => RunFixtures("-paintCases", CheckPaintPersistence);

    private static void CheckPaintPersistence(string name, bool baseline)
    {
        PrefabSize = "ba:buildingsize_" + name[0];
        PrefabVersion = int.Parse(name.Substring(1));
        Prefab = (GameObject)typeof(InsideWallNativeValidation).GetMethod("LoadBuilding", All)
            .Invoke(null, new object[] { "buildingstructure" + name + ".prefab" });
        StartRuntime(name.StartsWith("b") || name.StartsWith("t"));
        var reg = Manager.buildingRegistration;
        var wall = Native.First(e => e.IsWall && e.gameObject.activeInHierarchy && e.elementRenderer != null
            && e.materialData.Count(m => m?.preset != null) > 1);
        var left = wall.materialData.First(m => m?.preset != null);
        var right = wall.materialData.First(m => m?.preset != null && m.materialIndex != left.materialIndex);
        var fresh = InteriorElementsHelper.PresetsDictionary.Values.First(p => p.type.HasFlag(wall.type)
            && p.uuid != left.preset.uuid && p.material != null && p.variants.Count > 0);
        string otherSide = right.preset.uuid;
        int otherColor = right.colorIndex;
        int color = fresh.variants.Count > 1 ? 1 : 0;
        var prior = wall.Serialize();
        bool IsNew(SerializedInteriorDesign design) => design?.materials.Any(m => m.MaterialIndex == left.materialIndex
            && m.MaterialID == fresh.uuid && m.ColorIndex == color) == true;

        Manager.SerializeInteriorDesign();
        reg.GenerateInteriorDesignerLookup();
        wall.SetMaterialPreset(fresh, left.materialIndex, color);
        Manager.SerializeInteriorDesign();
        Check(IsNew(reg.interiorDesigns.Single(p => p.UUID == wall.UUID)), name + " native list has current paint");
        Check(!IsNew(reg.GetInteriorDesignerLookup()[wall.UUID]), name + " reproduced stale native lookup");
        Call(Runtime, "ReleaseBuilding", false);
        Set(Runtime, "_blueprintCreator", false);
        BuildingManager.ApplyInteriorDesign(new List<SerializedInteriorDesign> { prior }, new[] { wall });
        Check(!IsNew(wall.Serialize()), name + " old native lookup can reset a wall");
        Call(Runtime, "AttachBuilding", Root.transform, Address);
        Check(IsNew(wall.Serialize()), name + " reattach loads saved preset and colour on original face");
        Check(right.preset.uuid == otherSide && right.colorIndex == otherColor, name + " opposite face stays intact");

        // A subsequent native save should immediately replace the lookup used
        // on the next entry, without requiring the designer to open again.
        wall.Deserialize(prior);
        Manager.SerializeInteriorDesign();
        Call(Runtime, "RefreshSavedInteriorDesign", Manager);
        Check(!IsNew(reg.GetInteriorDesignerLookup()[wall.UUID]), name + " lookup follows subsequent save");
        if (name.StartsWith("t"))
        {
            wall.SetMaterialPreset(fresh, left.materialIndex, color);
            Call(Runtime, "SavePaintBeforeHouseExit", Manager);
            Check(IsNew(reg.interiorDesigns.Single(p => p.UUID == wall.UUID)), name + " house paint saved before registration clears");
            CheckConstructedUpperWallPaint(reg);
            CheckPaintableFacade(reg);
        }
        if (name == "b1") CheckPaintFragments(reg);
        if (name == "a2") CheckFixedFacade();
    }

    private static void CheckConstructedUpperWallPaint(BuildingRegistration reg)
    {
        var cell = Activator.CreateInstance(T("WallCell"), true);
        Set(cell, "x", 3f);
        Set(cell, "z", 4f);
        Set(cell, "y", 3.5f);
        Set(cell, "level", 1);
        Set(cell, "height", 3.5f);
        var cells = Array.CreateInstance(T("WallCell"), 1);
        cells.SetValue(cell, 0);
        Call(Data, "Replace", Address, cells);
        var heights = Manager.multipleHeightsBuildingController;
        heights.currentHeightIndex = 1;
        Call(Runtime, "RebuildStructures");
        var wall = Dynamic.Single(e => e.IsWall);
        string wallId = wall.UUID;
        int cut = Mathf.RoundToInt(wall.meshFilter.sharedMesh.bounds.center.x * 10000);
        Call(Runtime, "SetFloorTopology", new Dictionary<string, int[]> { ["wallpaint:" + wallId] = new[] { cut } });
        Call(Runtime, "RebuildStructures");
        var marker = T("NativeWallPaintPiece");
        InteriorElement[] Pieces() => Root.GetComponentsInChildren<InteriorElement>(true)
            .Where(e => e.GetComponent(marker) is Component piece
                && ((InteriorElement)Get(piece, "Source")).UUID == wallId).ToArray();
        var parts = Pieces();
        Check(parts.Length == 2, "t12 constructed upper wall has two fragments");
        var painted = parts[0];
        var slot = painted.materialData.First(m => m.preset != null);
        var alternate = InteriorElementsHelper.PresetsDictionary.Values.First(p => p.type.HasFlag(painted.type)
            && p.uuid != slot.preset.uuid && p.material != null && p.variants.Count > 0);
        painted.SetMaterialPreset(alternate, slot.materialIndex, 0);
        string id = painted.UUID;
        int index = slot.materialIndex;
        heights.currentHeightIndex = 0;
        Call(Runtime, "SyncNativeWallVisibility");
        Call(Runtime, "SavePaintBeforeHouseExit", Manager);
        Check(reg.interiorDesigns.Any(p => p.UUID == id && p.materials.Any(m => m.MaterialID == alternate.uuid)),
            "t12 hidden upper fragment is serialized");

        Call(Runtime, "ReleaseBuilding", false);
        Call(Runtime, "AttachBuilding", Root.transform, Address);
        var restored = Pieces();
        Check(restored.Length == 2 && restored.All(e => !e.gameObject.activeInHierarchy),
            "t12 reconstructs its upper wall fragments while the player is downstairs");
        Check(restored.Single(p => p.UUID == id).materialData.Any(m => m.materialIndex == index && m.preset == alternate),
            "t12 hidden fragment restores the selected paint");
        heights.currentHeightIndex = 1;
        Call(Runtime, "SyncNativeWallVisibility");
        Check(restored.All(e => e.gameObject.activeInHierarchy), "t12 restored fragments are visible upstairs");
    }

    private static int OutsideSlot(InteriorElement element)
    {
        var outward = element.transform.TransformDirection(Vector3.back);
        var mesh = element.meshFilter.sharedMesh;
        return Enumerable.Range(0, Math.Min(mesh.subMeshCount, element.elementRenderer.sharedMaterials.Length))
            .Where(i => mesh.GetIndexCount(i) >= 3 && Vector3.Dot(element.GetForwardDirectionOfSubMesh(i).normalized, outward) > .95f)
            .DefaultIfEmpty(-1).First();
    }

    private static void CheckFixedFacade()
    {
        var source = Native.First(e => e.IsWall && e.meshFilter?.sharedMesh != null && e.elementRenderer != null
            && (bool)Static("NativeArchitecture", "IsExterior", e) && OutsideSlot(e) >= 0
            && e.materialData.All(m => m.materialIndex != OutsideSlot(e)));
        var cell = Activator.CreateInstance(T("WallCell"), true);
        Set(cell, "height", 4.5f);
        var result = Call(Architecture, "Build", Root.transform, cell, "fixed-facade-fixture", source, true);
        try
        {
            var wall = ((IEnumerable<InteriorElement>)Get(result, "Elements")).Single();
            var finish = wall.GetComponent(T("NativeExteriorFinish"));
            Check(finish != null && (bool)Get(finish, "Fixed"), "a2 native fixed facade stays protected");
            var slots = (int[])Get(finish, "Slots");
            Check(wall.materialData.All(m => !slots.Contains(m.materialIndex)), "a2 protected facade has no paint slots");
            var outerMaterial = source.elementRenderer.sharedMaterials[OutsideSlot(source)];
            Call(finish, "Apply");
            Check(slots.All(i => wall.elementRenderer.sharedMaterials[i] == outerMaterial),
                "a2 fixed facade inherits its original material");
        }
        finally { UnityEngine.Object.DestroyImmediate((GameObject)Get(result, "Root")); }
    }

    private static void CheckPaintableFacade(BuildingRegistration reg)
    {
        var source = Native.First(e => e.IsWall && (int)Static("NativeArchitecture", "HeightLevel", e) == 0
            && MeshName(e) == "SM_Perimeter_1x3.5" && (bool)Static("NativeArchitecture", "IsExterior", e)
            && e.materialData.Any(m => m.materialIndex == OutsideSlot(e)));
        var cell = Activator.CreateInstance(T("WallCell"), true);
        Set(cell, "x", 3f);
        Set(cell, "z", 4f);
        Set(cell, "height", 3.5f);
        Set(cell, "axis", Mathf.Abs(Root.transform.InverseTransformDirection(source.transform.right).x) > .5f ? 0 : 1);
        Set(cell, "wallVariant", Enum.Parse(T("WallVariant"), "Exterior"));
        Set(cell, "sourceUuid", source.UUID);
        var cells = Array.CreateInstance(T("WallCell"), 1);
        cells.SetValue(cell, 0);
        Call(Data, "Replace", Address, cells);
        Call(Data, "ReplaceRemovedNativeWalls", Address, new[] { source.UUID });
        Manager.multipleHeightsBuildingController.currentHeightIndex = 0;
        Call(Runtime, "RebuildStructures");
        var wall = Dynamic.Single(e => e.IsWall);
        var finish = wall.GetComponent(T("NativeExteriorFinish"));
        Check(finish != null && !(bool)Get(finish, "Fixed"), "t12 replicated facade has a paintable exterior");
        var slots = (int[])Get(finish, "Slots");
        var outer = wall.materialData.First(m => slots.Contains(m.materialIndex) && m.preset != null);
        int outerIndex = outer.materialIndex;
        var originalMaterial = wall.elementRenderer.sharedMaterials[outerIndex];
        var fresh = InteriorElementsHelper.PresetsDictionary.Values.First(p => p.type.HasFlag(wall.type)
            && p.uuid != outer.preset.uuid && p.material != null && p.material != outer.preset.material && p.variants.Count > 0);
        wall.SetMaterialPreset(fresh, outerIndex, 0);
        var paintedMaterial = wall.elementRenderer.sharedMaterials[outerIndex];
        Check(paintedMaterial != originalMaterial, "t12 facade is visibly repainted");
        Call(Runtime, "SavePaintBeforeHouseExit", Manager);
        Check(reg.interiorDesigns.Any(p => p.UUID == wall.UUID && p.materials.Any(m => m.MaterialID == fresh.uuid
            && m.MaterialIndex == outerIndex)), "t12 painted facade is saved");
        Call(Runtime, "ReleaseBuilding", false);
        Call(Runtime, "AttachBuilding", Root.transform, Address);
        var restored = Dynamic.Single(e => e.IsWall);
        Check(restored.materialData.Any(m => m.materialIndex == outerIndex && m.preset == fresh),
            "t12 facade paint record is restored on return");
        Check(restored.elementRenderer.sharedMaterials[outerIndex] == paintedMaterial,
            "t12 inherited facade materials do not cover the restored paint");
    }

    private static void CheckPaintFragments(BuildingRegistration reg)
    {
        var source = Native.First(e => e.IsWall && e.gameObject.activeInHierarchy && e.meshFilter?.sharedMesh != null
            && MeshName(e).StartsWith("SM_Partition_") && e.materialData.Any(m => m?.preset != null));
        int cut = Mathf.RoundToInt(source.meshFilter.sharedMesh.bounds.center.x * 10000);
        Call(Runtime, "SetFloorTopology", new Dictionary<string, int[]> { ["wallpaint:" + source.UUID] = new[] { cut } });
        Call(Runtime, "RebuildStructures");
        InteriorElement[] Pieces()
        {
            var geometry = Get(Runtime, "_wallPaintGeometry");
            return ((IEnumerable<InteriorElement>)geometry.GetType().GetProperty("Pieces", All).GetValue(geometry)).ToArray();
        }
        var pieces = Pieces();
        Check(pieces.Length == 2, "b1 wall has two fragments");
        var paint = pieces[0].materialData.First(m => m.preset != null);
        var preset = InteriorElementsHelper.PresetsDictionary.Values.First(p => p.type.HasFlag(source.type)
            && p.uuid != paint.preset.uuid && p.material != null && p.variants.Count > 0);
        pieces[0].SetMaterialPreset(preset, paint.materialIndex, 0);
        string id = pieces[0].UUID;
        Manager.SerializeInteriorDesign();
        Check(reg.interiorDesigns.Any(e => e.UUID == id), "b1 fragment row serialized");
        Call(Runtime, "ReleaseBuilding", false);
        reg.StreetName = "ba:street_test";
        reg.StreetNumber = 1;
        Manager.enteringBuilding = true;
        Call(Runtime, "RefreshBuilding");
        Check(Get(Runtime, "_anchor") == null, "b1 waits while the native layout is loading");
        Manager.enteringBuilding = false;
        Manager.exitingBuilding = true;
        Call(Runtime, "RefreshBuilding");
        Check(Get(Runtime, "_anchor") == null, "b1 waits while the native layout is unloading");
        Manager.exitingBuilding = false;
        Root.SetActive(false);
        Call(Runtime, "RefreshBuilding");
        Check(Get(Runtime, "_anchor") == null, "b1 ignores the deactivated previous interior");
        Root.SetActive(true);
        Call(Runtime, "AttachBuilding", Root.transform, Address);
        var restored = Pieces();
        Check(restored.Length == 2, "b1 saved fragment ranges rebuild with no forced cuts");
        Check(restored.Single(p => p.UUID == id).materialData.Any(m => m.materialIndex == paint.materialIndex && m.preset == preset),
            "b1 saved fragment keeps paint after returning");
    }

    public static void RunCollision() => RunFixtures("-shops", ExerciseCollision);

    private static void ExerciseCollision(string name, bool baseline)
    {
        PrefabSize = "ba:buildingsize_" + name[0];
        PrefabVersion = int.Parse(name.Substring(1));
        Prefab = (GameObject)typeof(InsideWallNativeValidation).GetMethod("LoadBuilding", All)
            .Invoke(null, new object[] { "buildingstructure" + name + ".prefab" });
        StartRuntime();
        foreach (var surface in Root.GetComponentsInChildren<Unity.AI.Navigation.NavMeshSurface>())
            surface.AddData();
        Manager.exitZones = Root.GetComponentsInChildren<ExitZone>().ToList();
        var empty = Call(Data, "GetCells", Address);
        var filter = new NavMeshQueryFilter { agentTypeID = 0, areaMask = NavMesh.AllAreas };
        int examined = 0, physicallyClear = 0, direct = 0, linked = 0, manual = 0;
        foreach (var wall in Native.Where(e => e.gameObject.activeInHierarchy
                     && MeshName(e).StartsWith("SM_Partition_")
                     && (bool)Static("NativeWallRemoval", "IsPlainModule", e)).ToArray())
        {
            var mesh = wall.meshFilter.sharedMesh.bounds;
            Vector3 center = wall.transform.TransformPoint(new Vector3(mesh.center.x, mesh.min.y, mesh.center.z));
            Vector3 across = wall.transform.forward;
            if (!NavMesh.SamplePosition(center - across * .85f, out var a, .45f, filter)
                || !NavMesh.SamplePosition(center + across * .85f, out var b, .45f, filter)) continue;
            if (!NavMesh.Raycast(a.position, b.position, out _, filter)) continue;
            var action = (IRevertibleAction)Activator.CreateInstance(T("WallEditorAction"), All, null,
                new object[] { Runtime, Address, empty, empty, Array.Empty<string>(), new[] { wall.UUID },
                    null, null, null, null, null, null }, null);
            if (!action.Do()) continue;
            examined++;
            Physics.SyncTransforms();
            if ((bool)Static("NativeWallRemoval", "PassageIsClear", a.position, b.position, null))
            {
                physicallyClear++;
                if (!NavMesh.Raycast(a.position, b.position, out _, filter)) direct++;
                var path = new NavMeshPath();
                if (NavMesh.CalculatePath(a.position, b.position, filter, path)
                    && path.status == NavMeshPathStatus.PathComplete
                    && path.corners.All(p => Vector3.Distance(p, center) < 2f))
                {
                    linked++;
                    if (Runtime.GetType().GetMethod("TryStartManualPassage", All) != null)
                        manual += CheckManualCrossing(name, center, filter);
                }
                else Debug.Log("MISSING " + name + " " + MeshName(wall) + " center=" + center);
            }
            else
            {
                var hits = Physics.OverlapBox((a.position + b.position) * .5f + Vector3.up * .95f,
                    new Vector3(.16f, .84f, Vector3.Distance(a.position, b.position) * .5f),
                    Quaternion.LookRotation(b.position - a.position),
                    Helpers.LayerHelper.wallsLayerMask | Helpers.LayerHelper.interactiveItemsAndOutlinedLayerMask,
                    QueryTriggerInteraction.Ignore);
                Debug.Log("BLOCKERS " + name + " " + MeshName(wall) + " " + string.Join(",",
                    hits.Select(c => c.name + ":belongs=" + (wall.restOfColliders?.Contains(c) == true))));
            }
            Check(action.Undo() && wall.gameObject.activeSelf, name + " collision audit restores original wall");
        }
        Debug.Log("COLLISION " + name + " examined=" + examined + " clear=" + physicallyClear
            + " direct=" + direct + " linked=" + linked + " manual=" + manual);
        Check(examined > 0 && physicallyClear > 0, name + " native collision fixtures exercised");
        if (Runtime.GetType().GetMethod("TryStartManualPassage", All) != null)
            Check(linked == physicallyClear && manual == linked * 2, name + " every clear opening works in both directions");
    }

    private static int CheckManualCrossing(string name, Vector3 center, NavMeshQueryFilter filter)
    {
        var link = Root.GetComponentsInChildren<OffMeshLink>().Where(l => l.activated)
            .OrderBy(l => Vector3.Distance((l.startTransform.position + l.endTransform.position) * .5f, center)).FirstOrDefault();
        if (link == null) return 0;
        int crossed = 0;
        foreach (bool reversed in new[] { false, true })
        {
            var near = (reversed ? link.endTransform : link.startTransform).position;
            var far = (reversed ? link.startTransform : link.endTransform).position;
            var heading = Vector3.ProjectOnPlane(far - near, Vector3.up).normalized;
            if (!NavMesh.Raycast(near, far, out var edge, filter)) { crossed++; continue; }
            var start = edge.position - heading * .07f;
            var args = new object[] { start, heading, filter, null, null };
            var method = Runtime.GetType().GetMethod("FindManualPassage", All);
            if ((bool)method.Invoke(Runtime, args)) crossed++;
            else
            {
                var testPath = new NavMeshPath();
                NavMesh.CalculatePath(start, far, filter, testPath);
                Debug.Log("MANUAL MISS " + name + " near=" + near + " edge=" + edge.position
                    + " return blocked=" + NavMesh.Raycast(start, near, out _, filter)
                    + " clear=" + Static("NativeWallRemoval", "PassageIsClear", near, far, null)
                    + " path=" + testPath.status + " corners=" + string.Join(" ", testPath.corners.Select(p => p.ToString("F3"))));
            }
        }
        return crossed;
    }
    private static void RunFixtures(string selection, Action<string, bool> exercise)
    {
        var errors = new List<string>();
        var dll = Arg("-modDll");
        try
        {
            Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(dll), "Dependencies/InsideWallEditor.Harmony.dll"));
            Mod = Assembly.LoadFrom(dll);
            LoadNativeAssets();
            ManagerHost = new GameObject("Shop harness"); Manager = ManagerHost.AddComponent<BuildingManager>(); Manager.enabled = false;
            bool baseline = Environment.GetCommandLineArgs().Contains("-baseline");
            foreach (string name in Arg(selection).Split(','))
            {
                try { exercise(name, baseline); }
                catch (Exception e) { errors.Add(name + " " + e); Debug.LogError(name + " " + e); }
                finally { StopRuntime(); }
            }
        }
        catch (Exception e) { errors.Add(e.ToString()); Debug.LogException(e); }
        finally
        {
            if (ManagerHost != null) UnityEngine.Object.DestroyImmediate(ManagerHost);
            using var hash = System.Security.Cryptography.SHA256.Create();
            File.WriteAllText(Arg("-shopReport"), JsonConvert.SerializeObject(new { passed = Checks.Count, failed = errors.Count, errors, checks = Checks, dllSha256 = BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(dll))).Replace("-", "") }, Formatting.Indented));
            EditorApplication.Exit(errors.Count == 0 ? 0 : 1);
        }
    }
}
