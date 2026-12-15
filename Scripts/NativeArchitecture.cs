using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Blueprints;
using BigAmbitions.PlacementSystem;
using Extensions;
using UnityEngine;
using UnityEngine.AI;

namespace InsideWallEditor
{
    // References only. BuildingSizeResolver owns the Addressables handles and their lifetime.
    // The shipped meshes, materials, paint slots, WallGrids and door behaviour remain native.
    internal sealed class NativeArchitecture
    {
        private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo Exterior = typeof(InteriorElement).GetField("isExteriorWall", Hidden);
        private static readonly FieldInfo Level = typeof(InteriorElement).GetField("heightLevel", Hidden);
        private static readonly FieldInfo CutMin = typeof(InteriorElement).GetField("heightCutOutMin", Hidden);
        private static readonly FieldInfo CutMax = typeof(InteriorElement).GetField("heightCutOutMax", Hidden);
        private readonly InteriorElement[] _walls, _exteriorWalls, _frames, _windows;
        private readonly InteriorElement _wideWindow;
        private readonly InteriorElement _sixPaneWindow, _fullHeightWindow, _transomWindow;
        private readonly InteriorElement _doubleDoor, _garage;
        private readonly InteriorElement _floor;
        private readonly DoorController _door;
        internal NativeBuildingParts Parts {get;}

        private NativeArchitecture(GameObject low, GameObject high, GameObject office, GameObject commercial, GameObject townhouse10, GameObject straightHouse = null)
        {
            _walls = new[] { Find(low, "SM_Partition_1x3.5"), Find(high, "SM_Partition_1x4.5") };
            _exteriorWalls = new[] { Find(low, "SM_Perimeter_1x3.5"), Find(high, "SM_Perimeter_1x4.5") };
            _frames = new[] { Find(low, "SM_Partition_Door_1x3.5"), Find(high, "SM_Partition_Door_1x4.5") };
            _windows = new[] { Find(low, "SM_Perimeter_Window_2x3,5"), Find(office, "SM_Partition_LuxuriouWindow_NewYork Windows_4x4.5") };
            _wideWindow = Find(low, "SM_Perimeter_BigWindow_V1_4x3,5");
            _sixPaneWindow = Find(low, "SM_Perimeter_Window_4x3.5"); // Actual mesh width is 3 m.
            _fullHeightWindow = Find(office, "SM_Perimeter_LuxuriouWindow_4x4.5");
            _transomWindow = Find(townhouse10, "SM_Perimeter_BigWindow_V2_4x3,5");
            _doubleDoor = Find(commercial, "SM_Partition_DoubleDoor_3x4.5");
            _garage = low.transform.Find("FirstFloor/PerimeterWalls/Outside 4x3.5  Garage")?.GetComponent<InteriorElement>()
                ?? throw new InvalidOperationException("Missing vanilla garage module.");
            _floor = low.GetComponentsInChildren<InteriorElement>(true).First(e=>e.IsFloor&&e.meshFilter?.sharedMesh!=null
                &&e.meshFilter.sharedMesh.bounds.size.y<.02f&&Mathf.Abs(e.meshFilter.sharedMesh.bounds.size.x-1)<.02f
                &&Mathf.Abs(e.meshFilter.sharedMesh.bounds.size.z-1)<.02f&&e.materialData.Any(m=>m?.preset!=null));
            Parts = new NativeBuildingParts(low,straightHouse,_floor,_walls[0]);
            _door = low.transform.Find("FirstFloor/PerimeterWalls/Outside Door Frame 1x3.5/OutsideDoor")?.GetComponent<DoorController>();
            if (_door == null || _door.doorModel == null || Exterior == null || Level == null || CutMin == null || CutMax == null)
                throw new InvalidOperationException("The installed vanilla architecture contract has changed.");
        }

        internal static NativeArchitecture Capture(GameObject low, GameObject high, GameObject office, GameObject commercial, GameObject townhouse10, GameObject straightHouse = null)
            => new NativeArchitecture(low, high, office, commercial, townhouse10,straightHouse);

        internal static NativeArchitecture Load()
        {
            GameObject Load(string size, int version = 1)
            {
                var handle = BuildingManager.Instance.BuildingSizeResolver.LoadBuildingAsync(new BuildingSizeInfo("ba:buildingsize_" + size, version));
                if (!handle.IsValid()) throw new InvalidOperationException("Native architecture unavailable: " + size);
                var prefab = handle.IsDone ? handle.Result : handle.WaitForCompletion();
                if (prefab == null) throw new InvalidOperationException("Native architecture failed to load: " + size);
                return prefab;
            }
            return Capture(Load("t"), Load("a"), Load("n"), Load("c"), Load("t", 10),Load("t",6));
        }

        private static InteriorElement Find(GameObject prefab, string mesh)
            => prefab.GetComponentsInChildren<InteriorElement>(true)
                .Where(e => e.IsWall && e.meshFilter?.sharedMesh?.name == mesh)
                .OrderBy(e => (int)Level.GetValue(e)).ThenBy(e => e.UUID, StringComparer.Ordinal).FirstOrDefault()
                ?? throw new InvalidOperationException("Missing vanilla module: " + mesh);

        internal static int WindowSpan(float height, WindowVariant variant = WindowVariant.Classic)
            => variant == WindowVariant.Classic ? (height > 4f ? 4 : 2) : variant == WindowVariant.SixPane ? 3 : 4;
        internal static bool WindowFitsHeight(WindowVariant variant, float height)
            => variant == WindowVariant.Classic || Mathf.Abs(height - (variant == WindowVariant.FullHeight ? 4.5f : 3.5f)) < .05f;
        internal static int HeightLevel(InteriorElement element)
        {
            int level=(int)Level.GetValue(element);
            // Native T1 upper slabs are authored with heightLevel=0. Flat floors
            // follow the same physical threshold as the house controller instead.
            if(element.IsFloor&&element.meshFilter?.sharedMesh!=null&&NativeWallRemoval.StaircaseRoot(element)==null) {
                var multi=element.GetComponentInParent<MultipleHeightsBuildingController>(true);
                if(multi!=null) {
                    float y=element.meshFilter.transform.TransformPoint(element.meshFilter.sharedMesh.bounds.center).y;
                    return y>=multi.heightToShowSecondFloor?1:0;
                }
            }
            return level;
        }
        internal static bool IsExterior(InteriorElement element) => (bool)Exterior.GetValue(element);

        internal Bounds[] DoorLeafBounds(DoorVariant variant)
        {
            if (variant != DoorVariant.DoubleOpen) return Array.Empty<Bounds>();
            return _doubleDoor.GetComponentsInChildren<MeshFilter>(true)
                .Where(f => f.sharedMesh != null && f.sharedMesh.name.StartsWith("SM_Doubledoor270", StringComparison.Ordinal))
                .Select(filter =>
                {
                    Bounds mesh = filter.sharedMesh.bounds;
                    var bounds = new Bounds(); bool first = true;
                    foreach (float x in new[] { -1f, 1f }) foreach (float y in new[] { -1f, 1f }) foreach (float z in new[] { -1f, 1f })
                    {
                        var point = _doubleDoor.transform.InverseTransformPoint(filter.transform.TransformPoint(mesh.center
                            + Vector3.Scale(mesh.extents, new Vector3(x, y, z)))) + Vector3.forward * .5f;
                        if (first) { bounds = new Bounds(point, Vector3.zero); first = false; } else bounds.Encapsulate(point);
                    }
                    return bounds;
                }).ToArray();
        }

        internal struct DoorLeafVolume
        {
            internal Vector3 Center, Extents;
            internal Quaternion Rotation;
        }

        internal DoorLeafVolume[] DoorLeafVolumes(DoorVariant variant)
        {
            if (variant != DoorVariant.DoubleOpen) return Array.Empty<DoorLeafVolume>();
            return _doubleDoor.GetComponentsInChildren<MeshFilter>(true)
                .Where(f => f.sharedMesh != null && f.sharedMesh.name.StartsWith("SM_Doubledoor270", StringComparison.Ordinal))
                .Select(filter =>
                {
                    var matrix = _doubleDoor.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                    var scale = new Vector3(matrix.MultiplyVector(Vector3.right).magnitude,
                        matrix.MultiplyVector(Vector3.up).magnitude, matrix.MultiplyVector(Vector3.forward).magnitude);
                    return new DoorLeafVolume {
                        Center = matrix.MultiplyPoint3x4(filter.sharedMesh.bounds.center) + Vector3.forward * .5f,
                        Extents = Vector3.Scale(filter.sharedMesh.bounds.extents, scale),
                        Rotation = Quaternion.LookRotation(matrix.MultiplyVector(Vector3.forward), matrix.MultiplyVector(Vector3.up))
                    };
                }).ToArray();
        }

        internal WallGeometryResult Build(Transform parent, WallCell cell, string addressToken, InteriorElement context, bool exterior = false,
            bool alignToSource = false)
        {
            cell.Validate();
            exterior |= cell.wallVariant == WallVariant.Exterior;
            int index = cell.height > 4f ? 1 : 0;
            if (!cell.IsFullHeight && exterior)
                throw new InvalidOperationException("Counter-height walls cannot replace exterior wall sections.");
            InteriorElement template = cell.kind == WallPieceKind.Wall
                ? cell.IsFullHeight ? (exterior ? _exteriorWalls[index] : _walls[index]) : _walls[0]
                : cell.kind == WallPieceKind.Window ? _windows[index] : _frames[index];
            if (cell.kind == WallPieceKind.Window)
                template = cell.windowVariant switch {
                    WindowVariant.SixPane => _sixPaneWindow,
                    WindowVariant.Bay => _wideWindow,
                    WindowVariant.FullHeight => _fullHeightWindow,
                    WindowVariant.Transom => _transomWindow,
                    _ => index == 0 && cell.span == 4 ? _wideWindow : _windows[index]
                };
            if (cell.kind == WallPieceKind.Door && cell.doorVariant == DoorVariant.DoubleOpen) template = _doubleDoor;
            if (cell.kind == WallPieceKind.Door && cell.doorVariant == DoorVariant.Garage) template = _garage;
            var root = new GameObject("InsideWallEditor " + cell.Key);
            root.SetActive(false);
            root.transform.SetParent(parent, false);
            root.transform.localPosition = cell.Start + cell.Delta / 2;
            root.transform.localRotation = Quaternion.Euler(0, cell.Yaw + (cell.flip ? 180 : 0), 0);
            if (alignToSource)
                root.transform.SetPositionAndRotation(context.transform.TransformPoint(new Vector3(0, 0, -.5f)), context.transform.rotation);
            var marker = root.AddComponent<StructuralCellMarker>(); marker.CellKey = cell.Key; marker.Cell = cell.Clone();
            var result = new WallGeometryResult { Root = root };
            try
            {
                var clone = UnityEngine.Object.Instantiate(template.gameObject, root.transform, false);
                clone.name = template.name;
                float nativeWidth = cell.kind == WallPieceKind.Window ? (template == _wideWindow ? 4 : WindowSpan(cell.height, cell.windowVariant))
                    : cell.kind == WallPieceKind.Door ? (cell.doorVariant == DoorVariant.DoubleEmptyFrame ? 1 : WallCell.DoorSpan(cell.doorVariant)) : 1;
                // Older previews stored 1 m windows and arbitrary heights. Fit only those legacy
                // records into their original footprint; new placements keep the native dimensions.
                float templateHeight = template == _doubleDoor ? 4.5f
                    : template == _garage ? GarageDoorRules.ModuleHeight
                    : !cell.IsFullHeight || index == 0 ? 3.5f : 4.5f;
                var scale = new Vector3(cell.Length / nativeWidth, cell.IsFullHeight ? cell.BodyHeight / templateHeight : 1, 1);
                clone.transform.localScale = scale;
                clone.transform.localRotation = Quaternion.identity;
                clone.transform.localPosition = new Vector3(template == _garage ? 1 : 0, 0, .5f);
                var element = clone.GetComponent<InteriorElement>();
                if (template == _fullHeightWindow)
                {
                    // This native model exposes only its interior paint slot (2).
                    // Register exterior skin 0 temporarily for finish inheritance;
                    // ConfigureExteriorFinish removes it again for a fixed facade.
                    var interior = element.materialData.First();
                    element.materialData = element.materialData.Concat(new[] { new MaterialIndexData {
                        materialIndex = 0, preset = interior.preset, colorIndex = interior.colorIndex
                    } }).ToArray();
                }
                foreach (var grid in clone.GetComponentsInChildren<Transform>(true).Where(t => t.CompareTag("WallGrid")))
                    grid.gameObject.SetActive(false);
                // Different window meshes have different paint indices. Keep their
                // serialized paints separate while retaining every legacy UUID.
                string variantId = cell.kind == WallPieceKind.Window && cell.windowVariant != WindowVariant.Classic
                    ? ":window:" + (int)cell.windowVariant : "";
                Prepare(element, "insidewalleditor:" + addressToken + ":" + cell.Key + ":native:" + (int)cell.kind + variantId,
                    cell.level, context, exterior);
                if (!cell.IsFullHeight) CounterWallSurfaces.Crop(element,cell.BodyHeight);
                InteriorElement countertop=null;
                if (cell.wallVariant == WallVariant.CounterHeightWithTabletop)
                {
                    countertop=CounterWallSurfaces.CreateTabletop(root.transform,element,_floor,cell);
                }
                // Empty frames and the commercial double door retain their native opening.
                // The double door's leaves are fixed open in the shipped prefab.
                element.doorController = null;
                if (cell.kind == WallPieceKind.Door && cell.doorVariant == DoorVariant.Hinged)
                {
                    var door = UnityEngine.Object.Instantiate(_door, clone.transform, false);
                    door.name = "Vanilla door";
                    // Both native frame families have the same 2.2 m opening. Legacy fitting
                    // scales frame and leaf together, so the leaf never intersects its lintel.
                    element.doorController = door;
                }
                if (cell.kind == WallPieceKind.Door && cell.doorVariant == DoorVariant.DoubleOpen)
                {
                    // Fixed leaves have no DoorController to assign their floor. Apply the
                    // same native shader parameters per instance, preserving shared assets.
                    foreach (var filter in clone.GetComponentsInChildren<MeshFilter>(true)
                        .Where(f => f.sharedMesh != null && f.sharedMesh.name.StartsWith("SM_Doubledoor270", StringComparison.Ordinal)))
                    {
                        var renderer = filter.GetComponent<Renderer>();
                        var properties = new MaterialPropertyBlock(); renderer.GetPropertyBlock(properties);
                        properties.SetFloat("_heightLevel", cell.level);
                        properties.SetFloat("_IsExteriorWall", exterior ? 1 : 0);
                        properties.SetVector("_HeightCut_Min_Max", new Vector4((float)CutMin.GetValue(element), (float)CutMax.GetValue(element), 0, 0));
                        renderer.SetPropertyBlock(properties);
                    }
                }
                result.Elements.Add(element);
                if(countertop!=null)result.Elements.Add(countertop);
                AddNavigation(result, element);
                result.WallGridCount = clone.GetComponentsInChildren<Transform>(true).Count(t => t.CompareTag("WallGrid"));
                ConfigureExteriorFinish(context, element, cell.sourceUuid != null || alignToSource,
                    cell.kind == WallPieceKind.Wall);
                root.SetActive(true); // Awake also captures the inherited fixed facade in _originalMaterials.
                PaintDefaults(element);
                if(countertop!=null)PaintDefaults(countertop);
                if (element.doorController != null)
                    root.AddComponent<NativeDoorResources>().Materials = element.doorController.doorModel.GetComponent<MeshRenderer>().sharedMaterials;
                return result;
            }
            catch { Destroy(root); throw; }
        }

        internal InteriorElement BuildFloorTile(Transform parent,Vector3 center,int level,string uuid,InteriorElement finish)
        {
            var root=new GameObject("InsideWallEditor repaired floor");root.SetActive(false);root.transform.SetParent(parent,false);
            var clone=UnityEngine.Object.Instantiate(_floor.gameObject,root.transform,false);
            clone.transform.localRotation=Quaternion.identity;clone.transform.localScale=Vector3.one;
            var element=clone.GetComponent<InteriorElement>();
            clone.transform.localPosition=center-element.meshFilter.sharedMesh.bounds.center;
            Prepare(element,uuid,level,finish,false);
            foreach(var collider in clone.GetComponents<Collider>())if(!collider.isTrigger)collider.enabled=true;
            root.SetActive(true);PaintDefaults(element);if(finish!=null)CopyPaint(finish,element);
            return element;
        }

        internal static void Prepare(InteriorElement element, string uuid, int level, InteriorElement context, bool exterior)
        {
            element.UUID = uuid;
            Level.SetValue(element, level);
            Exterior.SetValue(element, exterior);
            if (context != null)
            {
                CutMin.SetValue(element, CutMin.GetValue(context));
                CutMax.SetValue(element, CutMax.GetValue(context));
            }
            // Neighbours in the donor building must never be recoloured by this construction.
            element.floorNeighbors = new List<InteriorElement>();
            foreach (var data in element.materialData)
                data.wallNeighbors = new List<MaterialIndexData.NeighborInfo>();
            if (element.wallPaintingCollider != null) element.wallPaintingCollider.enabled = false;
            foreach (var collider in element.restOfColliders ?? Array.Empty<Collider>()) if (collider != null) collider.enabled = true;
        }

        internal static void PaintDefaults(InteriorElement element)
        {
            foreach (var data in element.materialData)
                if (data.preset != null) element.SetMaterialPreset(data.preset, data.materialIndex, data.colorIndex);
        }

        internal static void CopyPaint(InteriorElement source, InteriorElement target)
        {
            foreach (var data in target.materialData)
            {
                // The native API already returns world space unless inLocalSpace=true.
                var direction = target.GetForwardDirectionOfSubMesh(data.materialIndex).normalized;
                var previous = source.materialData.FirstOrDefault(d => d.preset != null
                    && Vector3.Dot(source.GetForwardDirectionOfSubMesh(d.materialIndex).normalized, direction) > .95f);
                if (previous != null && (data.preset != previous.preset || data.colorIndex != previous.colorIndex))
                    target.SetMaterialPreset(previous.preset, data.materialIndex, previous.colorIndex);
            }
        }

        private static void ConfigureExteriorFinish(InteriorElement source, InteriorElement target, bool matchSourceSide, bool solid)
        {
            if (source == null || !IsExterior(source) || !IsExterior(target)) return;
            // materialData contains ONLY paintable faces. Ordinary perimeter walls
            // have the brick facade in submesh 2, but only submesh 1 in materialData.
            // Inspect the actual mesh, not the painting catalogue.
            var outward = source.transform.TransformDirection(Vector3.back);
            var sourceMaterials = source.elementRenderer.sharedMaterials;
            int sourceIndex = -1;
            for (int index = 0; index < source.meshFilter.sharedMesh.subMeshCount && index < sourceMaterials.Length; index++)
            {
                if (Vector3.Dot(source.GetForwardDirectionOfSubMesh(index).normalized, outward) <= .95f) continue;
                sourceIndex = index;
                break;
            }
            if (sourceIndex < 0)
                throw new InvalidOperationException("No exterior face in native wall " + source.meshFilter.sharedMesh.name);
            // Donor paint slots identify the wall skin without touching glass,
            // window frames or trim, which can also face outwards.
            var targetOutward = matchSourceSide ? outward : target.transform.TransformDirection(Vector3.back);
            var candidates = solid
                ? Enumerable.Range(0, Math.Min(target.meshFilter.sharedMesh.subMeshCount, target.elementRenderer.sharedMaterials.Length))
                : target.materialData.Select(data => data.materialIndex);
            var slots = candidates.Where(index =>
                Vector3.Dot(target.GetForwardDirectionOfSubMesh(index).normalized, targetOutward) > .95f).ToArray();
            if (slots.Length == 0)
                throw new InvalidOperationException("No matching exterior skin in native module " + target.meshFilter.sharedMesh.name);
            var finish = target.gameObject.AddComponent<NativeExteriorFinish>();
            finish.Source = source;
            finish.SourceIndex = sourceIndex;
            finish.Target = target;
            finish.Slots = slots;
            finish.Fixed = !source.materialData.Any(data => data.materialIndex == sourceIndex);
            if (finish.Fixed)
                target.materialData = target.materialData.Where(data => !slots.Contains(data.materialIndex)).ToArray();
            // Before Awake: the native renderer's original materials must contain
            // the facade. Old saved white presets then fall back to this material
            // for a non-paintable slot instead of reviving the donor's plaster.
            finish.Apply();
        }

        private static void AddNavigation(WallGeometryResult result, InteriorElement element)
        {
            // Vanilla interiors have baked navigation. Only newly placed blockers need carving.
            // Native lintels are overhead; carving their whole bounds would seal the doorway.
            foreach (var box in (element.restOfColliders ?? Array.Empty<Collider>()).OfType<BoxCollider>())
            {
                if (box.isTrigger || box.GetComponent<CountertopSlabMarker>() != null
                    || box.center.y - box.size.y / 2 >= 2.1f) continue;
                var node = new GameObject("Dynamic navigation");
                node.transform.SetParent(box.transform, false);
                var obstacle = node.AddComponent<NavMeshObstacle>();
                obstacle.shape = NavMeshObstacleShape.Box; obstacle.center = box.center; obstacle.size = box.size;
                obstacle.carving = true; obstacle.carveOnlyStationary = true;
                result.ObstacleCount++;
            }
        }

        internal static void Destroy(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj); else UnityEngine.Object.DestroyImmediate(obj);
        }
    }

    internal sealed class NativeExteriorFinish : MonoBehaviour
    {
        internal InteriorElement Source, Target;
        internal int SourceIndex;
        internal int[] Slots;
        internal bool Fixed;

        internal void Apply()
        {
            var materials = Target.elementRenderer.sharedMaterials;
            var original = Source.elementRenderer.sharedMaterials[SourceIndex];
            var properties = new MaterialPropertyBlock();
            Source.elementRenderer.GetPropertyBlock(properties, SourceIndex);
            if (properties.isEmpty) Source.elementRenderer.GetPropertyBlock(properties);
            foreach (int slot in Slots)
            {
                // Paintable slots already have a finish supplied by the editor.
                // Inherit only the facade materials that cannot be repainted.
                if (Target.materialData.Any(data => data.materialIndex == slot)) continue;
                materials[slot] = original;
                Target.elementRenderer.SetPropertyBlock(properties, slot);
            }
            Target.elementRenderer.sharedMaterials = materials;
        }
    }

    // Register added grids in the native owner's lists so its existing ShowGrid/HideGrid
    // handles placement tools and floors. No parallel visibility loop or Harmony patch.
    internal sealed class NativeWallGrids : IDisposable
    {
        private static readonly FieldInfo Single = typeof(BuildingGrid).GetField("wallGrids", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo Multiple = typeof(BuildingGridWithDifferentHeights).GetField("wallGridsByHeight", BindingFlags.Instance | BindingFlags.NonPublic);
        private Action _remove;

        internal NativeWallGrids(Transform building, IEnumerable<InteriorElement> elements)
        {
            var grids = elements.SelectMany(e => e.GetComponentsInChildren<Transform>(true)
                .Where(t => t.CompareTag("WallGrid")).Select(t => (grid: t.gameObject, level: NativeArchitecture.HeightLevel(e)))).ToArray();
            if (grids.Length == 0) return;
            var owned = new HashSet<GameObject>(grids.Select(g => g.grid));
            if (building.TryGetComponent<BuildingGrid>(out var single))
            {
                var original = (GameObject[])Single.GetValue(single) ?? Array.Empty<GameObject>();
                Single.SetValue(single, original.Concat(owned).ToArray());
                _remove = () => { if (single != null) Single.SetValue(single, ((GameObject[])Single.GetValue(single)).Where(g => !owned.Contains(g)).ToArray()); };
            }
            else if (building.TryGetComponent<BuildingGridWithDifferentHeights>(out var multi))
            {
                var levels = (ListWrapper<GameObject>[])Multiple.GetValue(multi);
                if (levels == null || grids.Any(g => g.level < 0 || g.level >= levels.Length || levels[g.level]?.list == null))
                    throw new InvalidOperationException("Native placement grid has no matching floor.");
                foreach (var g in grids) levels[g.level].list.Add(g.grid);
                _remove = () => { foreach (var level in levels) level?.list?.RemoveAll(g => owned.Contains(g)); };
            }
            else throw new InvalidOperationException("Unsupported native building placement grid.");
        }

        public void Dispose() { _remove?.Invoke(); _remove = null; }
    }

    // Native DoorController creates per-door material instances but assumes a long-lived building.
    // A construction preview can be rebuilt/undone; dispose only these owned instances.
    internal sealed class NativeDoorResources : MonoBehaviour
    {
        internal Material[] Materials;
        private void OnDestroy()
        {
            foreach (var material in Materials ?? Array.Empty<Material>()) NativeArchitecture.Destroy(material);
        }
    }

}
