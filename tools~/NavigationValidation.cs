using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BigAmbitions.InteriorDesigner.InteriorElements;
using Newtonsoft.Json;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using Object = UnityEngine.Object;

// Regression cases use the installed game's components and the built player DLL.
// Each fixture owns its navigation data and hierarchy. No scenes or saves are written.
public static class NavigationValidation
{
    const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static Assembly mod;
    static readonly List<string> checks = new List<string>();
    static readonly List<string> errors = new List<string>();
    static Type T(string name) => mod.GetType("InsideWallEditor." + name, true);
    static string Arg(string key)
    {
        var args = Environment.GetCommandLineArgs();
        return args[Array.IndexOf(args, key) + 1];
    }
    static void Check(bool success, string label)
    {
        (success ? checks : errors).Add(label);
        Debug.Log((success ? "PASS " : "FAIL ") + label);
    }
    static void Test(Action body)
    {
        try { body(); }
        catch (Exception ex) { errors.Add(ex.GetBaseException().ToString()); Debug.LogException(ex); }
    }
    static object Call(object owner, string method, params object[] args) =>
        owner.GetType().GetMethod(method, Flags).Invoke(owner, args);
    static object New(string type, params object[] args) =>
        Activator.CreateInstance(T(type), Flags, null, args, null);
    static void Set(object owner, string name, object value) => owner.GetType().GetField(name, Flags).SetValue(owner, value);
    static IList ListOf(string type, params object[] items)
    {
        var result = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(T(type)));
        foreach (var item in items) result.Add(item);
        return result;
    }
    static GameObject Child(Transform parent, string name, Vector3 offset)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = offset;
        return go;
    }
    static BoxCollider Box(GameObject go, Vector3 size, Vector3 center)
    {
        var box = go.AddComponent<BoxCollider>();
        box.size = size;
        box.center = center;
        return box;
    }
    static bool Path(Vector3 a, Vector3 b)
    {
        var path = new NavMeshPath();
        return NavMesh.CalculatePath(a, b, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete;
    }

    // Two floor islands separated by a removed 1 m partition. The doorway
    // should restore a real path while preserving the original bake on undo.
    static void Passage(string name, float height, float x, bool furniture, bool trigger, bool expected, bool rotate = false)
    {
        var root = new GameObject("Shop passage");
        var mesh = new Mesh { name = "SM_Partition_1x4.5" };
        var nav = default(NavMeshData);
        var instance = default(NavMeshDataInstance);
        try
        {
            if (rotate) root.transform.SetPositionAndRotation(new Vector3(15, 4, 8), Quaternion.Euler(0, 37, 0));
            Vector3 World(float z) => root.transform.TransformPoint(new Vector3(0, 0, z));
            var sources = new List<NavMeshBuildSource>();
            foreach (float z in new[] { -1.65f, 1.65f })
                sources.Add(new NavMeshBuildSource
                {
                    shape = NavMeshBuildSourceShape.Box,
                    size = new Vector3(4, .1f, 2.9f),
                    transform = Matrix4x4.Translate(new Vector3(0, -.05f, z))
                });
            var settings = NavMesh.GetSettingsByID(0);
            settings.agentRadius = .15f; settings.agentHeight = 1.8f; settings.overrideVoxelSize = true; settings.voxelSize = .04f;
            nav = NavMeshBuilder.BuildNavMeshData(settings, sources, new Bounds(Vector3.zero, new Vector3(8, 6, 9)), Vector3.zero, Quaternion.identity);
            instance = NavMesh.AddNavMeshData(nav, root.transform.position, root.transform.rotation);
            var wall = Child(root.transform, "Removed wall", Vector3.zero);
            var e = wall.AddComponent<InteriorElement>();
            e.type = InteriorMaterialPreset.MaterialType.Wall; e.UUID = "probe";
            mesh.bounds = new Bounds(new Vector3(0, 2.25f, 0), new Vector3(1, 4.5f, .15f));
            e.meshFilter = wall.AddComponent<MeshFilter>(); e.meshFilter.sharedMesh = mesh;
            var removal = New("NativeWallRemoval", e, true);
            if (height > 0)
            {
                var o = Child(root.transform, "Obstacle", new Vector3(x, 0, 0));
                int mask = furniture ? Helpers.LayerHelper.interactiveItemsAndOutlinedLayerMask : Helpers.LayerHelper.wallsLayerMask;
                o.layer = Enumerable.Range(0, 32).First(i => (mask & (1 << i)) != 0);
                Box(o, new Vector3(.3f, height, .12f), Vector3.up * height / 2).isTrigger = trigger;
            }
            Physics.SyncTransforms();
            Check(NavMesh.SamplePosition(World(-1.6f), out _, .25f, NavMesh.AllAreas) && NavMesh.SamplePosition(World(1.6f), out _, .25f, NavMesh.AllAreas), name + " two valid walkable sides");
            Check(!Path(World(-1.6f), World(1.6f)), name + " isolated before link");
            Call(removal, "ConnectNavigation", root.transform);
            int links = root.GetComponentsInChildren<OffMeshLink>().Length;
            Check(links == (expected ? 1 : 0), name + " created links " + links);
            Check(Path(World(-1.6f), World(1.6f)) == expected, name + " forward path");
            Check(Path(World(1.6f), World(-1.6f)) == expected, name + " reverse path");
            Call(removal, "ConnectNavigation", root.transform);
            Check(root.GetComponentsInChildren<OffMeshLink>().Length == (expected ? 1 : 0), name + " idempotent");
            Call(removal, "Restore");
            Check(wall.activeSelf && !root.GetComponentsInChildren<OffMeshLink>().Any() && !Path(World(-1.6f), World(1.6f)), name + " undo");
        }
        finally
        {
            Object.DestroyImmediate(root); Object.DestroyImmediate(mesh);
            if (instance.valid) instance.Remove();
            if (nav != null) Object.DestroyImmediate(nav);
        }
    }

    static void House()
    {
        var root = new GameObject("Rotated house");
        root.transform.SetPositionAndRotation(new Vector3(23, 1, -17), Quaternion.Euler(0, 61, 0));
        object nav = null;
        const string id = "insidewalleditor:review:wall";
        var cache = InteriorElementsHelper.InteriorElementsCache;
        cache.TryGetValue(id, out var prior);
        try
        {
            var surface = root.AddComponent<NavMeshSurface>();
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.SetParent(root.transform, false);
            floor.transform.localPosition = Vector3.down * .05f;
            floor.transform.localScale = new Vector3(12, .1f, 4);
            var e = floor.AddComponent<InteriorElement>();
            e.type = InteriorMaterialPreset.MaterialType.Floor;
            var parent = Child(root.transform, "Prior structure", Vector3.zero);
            var wall = Child(parent.transform, "Wall", Vector3.zero);
            var obstacle = Box(wall, new Vector3(.3f, 3.5f, 6), Vector3.up * 1.75f);
            var w = wall.AddComponent<InteriorElement>();
            w.type = InteriorMaterialPreset.MaterialType.Wall; w.UUID = id;
            w.restOfColliders = new Collider[] { obstacle };
            var stale = Child(root.transform, "Replacement", Vector3.right * 20).AddComponent<InteriorElement>();
            stale.UUID = id; cache[id] = stale;
            var parts = ListOf("BuildingPart", New("BuildingPart"));
            nav = New("HouseNavigation", root.transform);
            int revision = 0;
            void Bake() => Call(nav, "Rebuild", root.transform, parts, new[] { e }, Array.Empty<string>(),
                ListOf("WallCell"), new[] { (++revision).ToString() }, Array.Empty<int>());
            Vector3 World(float x) => root.transform.TransformPoint(new Vector3(x, 0, 0));
            bool Across() => Path(World(-4), World(4));
            parent.SetActive(false); Bake();
            Check(NavMesh.SamplePosition(World(-4), out _, .25f, NavMesh.AllAreas) && NavMesh.SamplePosition(World(4), out _, .25f, NavMesh.AllAreas), "both sides of rotated floor have navigation");
            Check(Across(), "house ignores obsolete inactive hierarchy");
            cache.Remove(id); Bake();
            Check(Across(), "house ignores a removed wall awaiting destruction without a replacement");
            cache[id] = w; Bake();
            Check(!Across(), "house includes a registered wall on a hidden storey");
            cache[id] = stale; parent.SetActive(true); Bake();
            Check(Across(), "house ignores obsolete duplicate UUID");
            cache[id] = w; Bake();
            Check(!Across(), "house registered structural wall blocks route");
            w.restOfColliders = Array.Empty<Collider>(); Bake();
            Check(!Across(), "house wall without a collider list still blocks route");
            obstacle.enabled = false;
            w.wallPaintingCollider = wall.AddComponent<MeshCollider>();
            w.wallPaintingCollider.sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            w.restOfColliders = new Collider[] { w.wallPaintingCollider };
            Bake();
            Check(Across(), "paint collider never blocks a passage");
            Object.DestroyImmediate(w.wallPaintingCollider); w.wallPaintingCollider = null;
            obstacle.enabled = true;
            w.restOfColliders = new Collider[] { obstacle };
            wall.SetActive(false); Bake();
            Check(Across(), "house restored passage after removal");

            // Keep every other input identical to exercise the bake signature.
            var railing = New("BuildingPart");
            Set(railing, "kind", Enum.Parse(T("BuildingPartKind"), "Railing"));
            var rail = Child(root.transform, "Railing", Vector3.zero);
            Set(rail.AddComponent(T("BuildingPartMarker")), "Part", railing);
            Box(rail, new Vector3(.3f, 1.3f, 6), Vector3.up * .65f);
            void UpdateRail() => Call(nav, "Rebuild", root.transform, parts, new[] { e }, Array.Empty<string>(),
                ListOf("WallCell"), new[] { revision.ToString() }, Array.Empty<int>());
            parts.Add(railing); UpdateRail();
            Check(!Across(), "new railing invalidates the house navigation");
            parts.Remove(railing); rail.SetActive(false); UpdateRail();
            Check(Across(), "removed railing restores the route");
            Call(nav, "Dispose"); nav = null;
            Check(surface.navMeshData == null && !Across(), "house disposed navigation");
        }
        finally
        {
            if (nav != null) Call(nav, "Dispose");
            if (prior != null) cache[id] = prior; else cache.Remove(id);
            Object.DestroyImmediate(root);
        }
    }

    static void Clearances()
    {
        var matches = T("WallEditorRuntime").GetMethod("MatchesManualPassage", Flags);
        bool Aligned(Vector3 position, Vector3 heading) => (bool)matches.Invoke(null,
            new object[] { position, heading, Vector3.zero, Vector3.forward });
        Check(Aligned(Vector3.forward * .3f, Vector3.forward), "keyboard can enter a cleared passage");
        Check(!Aligned(Vector3.zero, Vector3.right), "walking past the passage does not trigger a crossing");
        Check(!Aligned(Vector3.zero, Vector3.back), "walking away does not trigger a crossing");
        Check(!Aligned(Vector3.up * 3.5f, Vector3.forward), "passage on another floor cannot capture input");
        Check(!Aligned(Vector3.right * .5f, Vector3.forward), "adjacent wall cannot capture input");

        var cell = New("WallCell");
        bool Blocks(float x, float y, float z) => (bool)T("WallEditorRuntime").GetMethod("OccupiesPassage", Flags)
            .Invoke(null, new object[] { cell, new Vector3(x, y, z) });
        Check(Blocks(.5f, 0, .1f), "player in doorway protected");
        Check(Blocks(1.1f, 0, 0), "landing on wall endpoint protected");
        Check(!Blocks(1.5f, 0, 0), "clear of wall endpoint");
        Check(!Blocks(.5f, 3.5f, 0), "same location on floor above remains editable");
        Set(cell, "axis", 1);
        Check(Blocks(.1f, 0, .5f) && !Blocks(.7f, 0, .4f), "perpendicular wall checks local distance");
        Set(cell, "axis", 2);
        Check(Blocks(.73f, 0, .72f) && !Blocks(.1f, 0, .95f), "diagonal clearance follows wall");
        Set(cell, "axis", 3);
        Check(Blocks(.64f, 0, -.7f) && !Blocks(.8f, 0, .2f), "opposite diagonal clearance");
        Set(cell, "axis", 0);
        Set(cell, "half", true);
        Check(Blocks(.5f, 0, .1f) && !Blocks(.95f, 0, 0), "half module protected only along its own length");
        Check(!(bool)T("WallEditorRuntime").GetMethod("CanWalk", Flags).Invoke(null, new object[] { null }), "no street route after player disposal");
    }

    public static void Run()
    {
        string dll = Arg("-modDll");
        try
        {
            Assembly.LoadFrom(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dll), "Dependencies/InsideWallEditor.Harmony.dll"));
            mod = Assembly.LoadFrom(dll);
            Test(House);
            Test(Clearances);
            Test(() => Passage("free", 0, 0, false, false, true));
            Test(() => Passage("rotated", 0, 0, false, false, true, true));
            Test(() => Passage("counter", .9f, 0, false, false, false));
            Test(() => Passage("wall", 3, 0, false, false, false));
            Test(() => Passage("furniture", 1.3f, 0, true, false, false));
            Test(() => Passage("side obstruction", 1.2f, .21f, false, false, false));
            Test(() => Passage("trigger", 2, 0, false, true, true));
        }
        catch (Exception ex) { errors.Add(ex.ToString()); }
        using var hash = System.Security.Cryptography.SHA256.Create();
        var report = new
        {
            passed = checks.Count,
            failed = errors.Count,
            errors,
            checks,
            dllSha256 = BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(dll))).Replace("-", "")
        };
        File.WriteAllText(Arg("-reviewReport"), JsonConvert.SerializeObject(report, Formatting.Indented));
        EditorApplication.Exit(errors.Count == 0 ? 0 : 1);
    }
}
