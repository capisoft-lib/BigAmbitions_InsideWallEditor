using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BigAmbitions.InteriorDesigner.InteriorElements;
using Helpers;
using UnityEngine;
using UnityEngine.AI;

namespace InsideWallEditor
{
    internal sealed class StructuralCellMarker : MonoBehaviour
    {
        internal string CellKey;
    }

    internal sealed class NativeWallSourceMarker : MonoBehaviour
    {
        internal string SourceUuid;
    }

    internal sealed class NativeWindowMarker : MonoBehaviour
    {
        internal string WindowKey;
    }

    internal sealed class NativeWallDescriptor
    {
        internal InteriorElement Source;
        internal Vector3 WorldCenter;
        internal Quaternion WorldRotation;
        internal float Length;
        internal float Height;
        internal float Thickness;
        internal float OpeningWidth => Mathf.Min(1f, Length - .2f);

        internal float ClampAlong(float along)
        {
            float margin = OpeningWidth / (2 * Length);
            return Mathf.Clamp(along, margin, 1 - margin);
        }

        internal float AlongFromWorldPoint(Vector3 point)
        {
            Vector3 local = Quaternion.Inverse(WorldRotation) * (point - WorldCenter);
            return ClampAlong(local.x / Length + .5f);
        }
    }

    internal sealed class NativeWallCutState
    {
        internal InteriorElement Source;
        internal Renderer SourceRenderer;
        internal bool SourceRendererEnabled;
        internal int HeightLevel;
        internal GameObject Root;
        internal readonly Dictionary<Collider, bool> ColliderStates = new Dictionary<Collider, bool>();
        internal readonly List<InteriorElement> ReplacementElements = new List<InteriorElement>();

        internal void Restore()
        {
            var painted = ReplacementElements.FirstOrDefault(element => element?.materialData != null
                && element.materialData.Length > 0 && element.materialData[0]?.preset != null);
            if (Source != null && Source.materialData != null && Source.materialData.Length > 0
                && Source.materialData[0] != null && painted != null)
            {
                Source.materialData[0].preset = painted.materialData[0].preset;
                Source.materialData[0].colorIndex = painted.materialData[0].colorIndex;
                if (SourceRenderer != null && painted.elementRenderer != null)
                    SourceRenderer.sharedMaterial = painted.elementRenderer.sharedMaterial;
            }
            if (SourceRenderer != null) SourceRenderer.enabled = SourceRendererEnabled;
            foreach (var pair in ColliderStates)
                if (pair.Key != null) pair.Key.enabled = pair.Value;
        }
    }

    internal sealed class WallGeometryResult
    {
        internal GameObject Root;
        internal readonly List<InteriorElement> Elements = new List<InteriorElement>();
        internal int WallGridCount;
        internal int ObstacleCount;
    }

    internal static class WallGeometry
    {
        internal const float Thickness = .12f;
        internal const float DoorHeight = 2.2f;
        private const float FrameWidth = .09f;
        private static readonly FieldInfo ExteriorField = typeof(InteriorElement).GetField("isExteriorWall", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo HeightLevelField = typeof(InteriorElement).GetField("heightLevel", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo HeightMinField = typeof(InteriorElement).GetField("heightCutOutMin", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo HeightMaxField = typeof(InteriorElement).GetField("heightCutOutMax", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static WallGeometryResult BuildCell(Transform parent, WallCell cell, InteriorMaterialPreset preset,
            Material wallMaterial, Material doorMaterial, Material glassMaterial, string addressToken)
        {
            if (parent == null || cell == null || preset == null || wallMaterial == null)
                throw new InvalidOperationException("Incomplete structural wall geometry request.");
            cell.Validate();
            var result = new WallGeometryResult();
            var root = new GameObject("InsideWallEditor " + cell.Key);
            root.SetActive(false);
            root.transform.SetParent(parent, false);
            root.transform.localPosition = cell.axis == 0
                ? new Vector3(cell.x + .5f, cell.y, cell.z)
                : new Vector3(cell.x, cell.y, cell.z + .5f);
            root.transform.localRotation = Quaternion.Euler(0, cell.axis == 0 ? 0 : 90, 0);
            root.AddComponent<StructuralCellMarker>().CellKey = cell.Key;
            result.Root = root;

            switch (cell.kind)
            {
                case WallPieceKind.Wall:
                    Solid(result, root.transform, "wall", new Vector3(0, cell.height / 2, 0),
                        new Vector3(1, cell.height, Thickness), cell, preset, wallMaterial, addressToken, true);
                    break;
                case WallPieceKind.Door:
                    BuildDoor(result, root.transform, cell, preset, wallMaterial, doorMaterial ?? wallMaterial, addressToken);
                    break;
                case WallPieceKind.Window:
                    BuildWindow(result, root.transform, cell, preset, wallMaterial, glassMaterial ?? wallMaterial, addressToken);
                    break;
                default:
                    throw new InvalidOperationException("Unsupported structural piece kind.");
            }

            LinkNeighbors(result.Elements);
            root.SetActive(true);
            return result;
        }

        internal static bool TryDescribeNativeWall(InteriorElement source, out NativeWallDescriptor descriptor)
        {
            descriptor = null;
            if (source == null || !source.IsWall || string.IsNullOrWhiteSpace(source.UUID)
                || source.UUID.StartsWith("insidewalleditor:", StringComparison.Ordinal)
                || source.elementRenderer == null || source.meshFilter == null || source.meshFilter.sharedMesh == null)
                return false;
            var bounds = source.meshFilter.sharedMesh.bounds;
            Vector3 worldX = source.transform.TransformVector(Vector3.right * bounds.size.x);
            Vector3 worldY = source.transform.TransformVector(Vector3.up * bounds.size.y);
            Vector3 worldZ = source.transform.TransformVector(Vector3.forward * bounds.size.z);
            float x = worldX.magnitude, height = worldY.magnitude, z = worldZ.magnitude;
            bool longX = x >= z;
            float length = longX ? x : z;
            float thickness = longX ? z : x;
            if (height < 2.2f || height > 6f || length < 1.2f || thickness <= .01f || thickness > .5f)
                return false;
            Vector3 along = (longX ? worldX : worldZ).normalized;
            Vector3 up = worldY.normalized;
            Vector3 normal = Vector3.Cross(along, up).normalized;
            if (along.sqrMagnitude < .9f || up.sqrMagnitude < .9f || normal.sqrMagnitude < .9f) return false;
            descriptor = new NativeWallDescriptor
            {
                Source = source,
                WorldCenter = source.transform.TransformPoint(bounds.center),
                WorldRotation = Quaternion.LookRotation(normal, up),
                Length = length,
                Height = height,
                Thickness = thickness
            };
            return true;
        }

        internal static WallGeometryResult BuildNativeWindows(Transform parent, InteriorElement source,
            IEnumerable<NativeWallWindow> requestedWindows, Material glassMaterial, string addressToken,
            out NativeWallCutState state)
        {
            state = null;
            if (parent == null || glassMaterial == null || !TryDescribeNativeWall(source, out var wall))
                throw new InvalidOperationException("The selected native wall is not a supported rectangular wall.");
            var windows = requestedWindows.Where(window => window != null && window.sourceUuid == source.UUID)
                .Select(window => window.Clone()).OrderBy(window => window.along).ToList();
            if (windows.Count == 0) throw new InvalidOperationException("No native window was requested for this wall.");
            foreach (var window in windows) { window.Validate(); window.along = wall.ClampAlong(window.along); }
            float openingWidth = wall.OpeningWidth;
            var gaps = windows.Select(window => new
            {
                Window = window,
                Center = Mathf.Lerp(-wall.Length / 2, wall.Length / 2, window.along),
                Start = Mathf.Lerp(-wall.Length / 2, wall.Length / 2, window.along) - openingWidth / 2,
                End = Mathf.Lerp(-wall.Length / 2, wall.Length / 2, window.along) + openingWidth / 2
            }).ToList();
            for (int i = 1; i < gaps.Count; i++)
                if (gaps[i].Start - gaps[i - 1].End < .12f)
                    throw new InvalidOperationException("Native wall windows overlap or leave an unsafe wall sliver.");

            var result = new WallGeometryResult();
            var cutState = new NativeWallCutState
            {
                Source = source,
                SourceRenderer = source.elementRenderer,
                SourceRendererEnabled = source.elementRenderer.enabled,
                HeightLevel = HeightLevelField == null ? 0 : (int)HeightLevelField.GetValue(source)
            };
            state = cutState;
            foreach (var collider in source.GetComponentsInChildren<Collider>(true))
            {
                cutState.ColliderStates[collider] = collider.enabled;
                collider.enabled = false;
            }
            source.elementRenderer.enabled = false;

            var root = new GameObject("InsideWallEditor native windows " + StableToken(source.UUID));
            root.transform.SetPositionAndRotation(wall.WorldCenter, wall.WorldRotation);
            root.transform.SetParent(parent, true);
            root.SetActive(cutState.SourceRendererEnabled);
            root.AddComponent<NativeWallSourceMarker>().SourceUuid = source.UUID;
            cutState.Root = root;
            result.Root = root;
            try
            {
                var materialData = source.materialData?.FirstOrDefault(data => data?.preset?.material != null);
                if (materialData == null) throw new InvalidOperationException("Native wall material data is unavailable.");
                var wallMaterial = source.elementRenderer.sharedMaterial ?? materialData.preset.material;
                float bottom = Mathf.Min(.9f, wall.Height * .32f);
                float top = Mathf.Min(2.15f, wall.Height - .25f);
                float openingHeight = Mathf.Max(.7f, top - bottom);
                float baseY = -wall.Height / 2;
                string sourceToken = StableToken(source.UUID);

                NativeSolid(result, root.transform, source, sourceToken, "sill",
                    new Vector3(0, baseY + bottom / 2, 0), new Vector3(wall.Length, bottom, wall.Thickness),
                    materialData.preset, wallMaterial, addressToken);
                NativeSolid(result, root.transform, source, sourceToken, "header",
                    new Vector3(0, baseY + top + (wall.Height - top) / 2, 0),
                    new Vector3(wall.Length, wall.Height - top, wall.Thickness), materialData.preset, wallMaterial, addressToken);

                float segmentStart = -wall.Length / 2;
                int segmentIndex = 0;
                foreach (var gap in gaps)
                {
                    float length = gap.Start - segmentStart;
                    if (length > .02f)
                        NativeSolid(result, root.transform, source, sourceToken, "middle-" + segmentIndex++,
                            new Vector3(segmentStart + length / 2, baseY + bottom + openingHeight / 2, 0),
                            new Vector3(length, openingHeight, wall.Thickness), materialData.preset, wallMaterial, addressToken);
                    segmentStart = gap.End;
                    NativeGlass(result, root.transform, source.UUID, gap.Window.Key,
                        new Vector3(gap.Center, baseY + bottom + openingHeight / 2, 0),
                        new Vector3(openingWidth, openingHeight, .025f), glassMaterial);
                }
                float finalLength = wall.Length / 2 - segmentStart;
                if (finalLength > .02f)
                    NativeSolid(result, root.transform, source, sourceToken, "middle-" + segmentIndex,
                        new Vector3(segmentStart + finalLength / 2, baseY + bottom + openingHeight / 2, 0),
                        new Vector3(finalLength, openingHeight, wall.Thickness), materialData.preset, wallMaterial, addressToken);

                LinkNeighbors(result.Elements);
                cutState.ReplacementElements.AddRange(result.Elements);
                return result;
            }
            catch
            {
                cutState.Restore();
                if (Application.isPlaying) UnityEngine.Object.Destroy(root); else UnityEngine.Object.DestroyImmediate(root);
                state = null;
                throw;
            }
        }

        private static void NativeSolid(WallGeometryResult result, Transform parent, InteriorElement source,
            string sourceToken, string pieceName, Vector3 position, Vector3 size, InteriorMaterialPreset preset,
            Material material, string addressToken)
        {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            obj.name = "native-window-" + pieceName;
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = position;
            obj.transform.localScale = size;
            obj.layer = LayerHelper.WallsLayerIndex;
            var renderer = obj.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            var physicalCollider = obj.GetComponent<BoxCollider>();
            var paintCollider = obj.AddComponent<MeshCollider>();
            paintCollider.sharedMesh = obj.GetComponent<MeshFilter>().sharedMesh;
            paintCollider.enabled = false;
            var element = obj.AddComponent<InteriorElement>();
            element.UUID = "insidewalleditor:" + addressToken + ":native:" + sourceToken + ":" + pieceName;
            element.type = InteriorMaterialPreset.MaterialType.Wall;
            element.elementRenderer = renderer;
            element.meshFilter = obj.GetComponent<MeshFilter>();
            element.wallPaintingCollider = paintCollider;
            element.restOfColliders = new Collider[] { physicalCollider };
            element.materialData = new[]
            {
                new MaterialIndexData { materialIndex = 0, preset = preset, colorIndex = 0,
                    wallNeighbors = new List<MaterialIndexData.NeighborInfo>() }
            };
            if (ExteriorField != null) ExteriorField.SetValue(element, ExteriorField.GetValue(source));
            if (HeightLevelField != null) HeightLevelField.SetValue(element, HeightLevelField.GetValue(source));
            if (HeightMinField != null) HeightMinField.SetValue(element, HeightMinField.GetValue(source));
            if (HeightMaxField != null) HeightMaxField.SetValue(element, HeightMaxField.GetValue(source));
            result.Elements.Add(element);
            AddObstacle(obj, result);
            WallGrid(result, parent, pieceName + "-front", position, size, Vector3.forward);
            WallGrid(result, parent, pieceName + "-back", position, size, Vector3.back);
        }

        private static void NativeGlass(WallGeometryResult result, Transform parent, string sourceUuid, string windowKey,
            Vector3 position, Vector3 size, Material material)
        {
            var glass = GameObject.CreatePrimitive(PrimitiveType.Cube);
            glass.name = "Native window glass";
            glass.transform.SetParent(parent, false);
            glass.transform.localPosition = position;
            glass.transform.localScale = size;
            glass.layer = LayerHelper.WallsLayerIndex;
            glass.GetComponent<Renderer>().sharedMaterial = material;
            glass.AddComponent<NativeWindowMarker>().WindowKey = windowKey;
            AddObstacle(glass, result);
        }

        private static string StableToken(string value)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant().Substring(0, 16);
        }

        private static void BuildDoor(WallGeometryResult result, Transform root, WallCell cell, InteriorMaterialPreset preset,
            Material wallMaterial, Material doorMaterial, string addressToken)
        {
            float doorHeight = Mathf.Min(DoorHeight, cell.height - .25f);
            Solid(result, root, "door-header", new Vector3(0, doorHeight + (cell.height - doorHeight) / 2, 0),
                new Vector3(1, cell.height - doorHeight, Thickness), cell, preset, wallMaterial, addressToken, true);
        }

        private static void BuildWindow(WallGeometryResult result, Transform root, WallCell cell, InteriorMaterialPreset preset,
            Material wallMaterial, Material glassMaterial, string addressToken)
        {
            float bottom = Mathf.Min(.9f, cell.height * .32f);
            float top = Mathf.Min(2.15f, cell.height - .25f);
            float openingHeight = Mathf.Max(.7f, top - bottom);
            Solid(result, root, "window-sill", new Vector3(0, bottom / 2, 0),
                new Vector3(1, bottom, Thickness), cell, preset, wallMaterial, addressToken, true);
            Solid(result, root, "window-header", new Vector3(0, top + (cell.height - top) / 2, 0),
                new Vector3(1, cell.height - top, Thickness), cell, preset, wallMaterial, addressToken, true);
            Solid(result, root, "window-left", new Vector3(-.5f + FrameWidth / 2, bottom + openingHeight / 2, 0),
                new Vector3(FrameWidth, openingHeight, Thickness), cell, preset, wallMaterial, addressToken, true);
            Solid(result, root, "window-right", new Vector3(.5f - FrameWidth / 2, bottom + openingHeight / 2, 0),
                new Vector3(FrameWidth, openingHeight, Thickness), cell, preset, wallMaterial, addressToken, true);

            var glass = GameObject.CreatePrimitive(PrimitiveType.Cube);
            glass.name = "Window glass";
            glass.transform.SetParent(root, false);
            glass.transform.localPosition = new Vector3(0, bottom + openingHeight / 2, 0);
            glass.transform.localScale = new Vector3(1 - FrameWidth * 2, openingHeight, .025f);
            glass.layer = LayerHelper.WallsLayerIndex;
            glass.GetComponent<Renderer>().sharedMaterial = glassMaterial;
            AddObstacle(glass, result);
        }

        private static void Solid(WallGeometryResult result, Transform parent, string pieceName, Vector3 position, Vector3 size,
            WallCell cell, InteriorMaterialPreset preset, Material material, string addressToken, bool wallGrids)
        {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            obj.name = pieceName;
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = position;
            obj.transform.localScale = size;
            obj.layer = LayerHelper.WallsLayerIndex;
            var renderer = obj.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            var physicalCollider = obj.GetComponent<BoxCollider>();
            var paintCollider = obj.AddComponent<MeshCollider>();
            paintCollider.sharedMesh = obj.GetComponent<MeshFilter>().sharedMesh;
            paintCollider.enabled = false;

            var element = obj.AddComponent<InteriorElement>();
            element.UUID = "insidewalleditor:" + addressToken + ":" + cell.Key + ":" + pieceName;
            element.type = InteriorMaterialPreset.MaterialType.Wall;
            element.elementRenderer = renderer;
            element.meshFilter = obj.GetComponent<MeshFilter>();
            element.wallPaintingCollider = paintCollider;
            element.restOfColliders = new Collider[] { physicalCollider };
            element.materialData = new[]
            {
                new MaterialIndexData
                {
                    materialIndex = 0,
                    preset = preset,
                    colorIndex = 0,
                    wallNeighbors = new List<MaterialIndexData.NeighborInfo>()
                }
            };
            ExteriorField?.SetValue(element, true);
            HeightLevelField?.SetValue(element, cell.level);
            float worldBase = parent.TransformPoint(Vector3.zero).y;
            HeightMinField?.SetValue(element, worldBase - .4f);
            HeightMaxField?.SetValue(element, worldBase + cell.height + .1f);
            result.Elements.Add(element);
            AddObstacle(obj, result);

            if (wallGrids)
            {
                WallGrid(result, parent, pieceName + "-front", position, size, Vector3.forward);
                WallGrid(result, parent, pieceName + "-back", position, size, Vector3.back);
            }
        }

        private static void WallGrid(WallGeometryResult result, Transform parent, string name, Vector3 position, Vector3 size, Vector3 normal)
        {
            int layer = LayerMask.NameToLayer("WallPlacementLayer");
            if (layer < 0) throw new InvalidOperationException("Native wall-placement layer is unavailable.");
            var grid = new GameObject(name);
            grid.transform.SetParent(parent, false);
            grid.transform.localPosition = position + normal * (size.z / 2 + .006f);
            grid.transform.localRotation = Quaternion.LookRotation(Vector3.up, normal);
            grid.transform.localScale = new Vector3(size.x, .02f, size.y);
            grid.layer = layer;
            grid.tag = "WallGrid";
            grid.AddComponent<BoxCollider>();
            result.WallGridCount++;
        }

        private static void AddObstacle(GameObject obj, WallGeometryResult result)
        {
            var obstacle = obj.AddComponent<NavMeshObstacle>();
            obstacle.shape = NavMeshObstacleShape.Box;
            obstacle.carving = true;
            obstacle.carveOnlyStationary = true;
            result.ObstacleCount++;
        }

        private static void LinkNeighbors(List<InteriorElement> elements)
        {
            foreach (var current in elements)
            foreach (var other in elements)
                if (current != other)
                    current.materialData[0].wallNeighbors.Add(new MaterialIndexData.NeighborInfo(other, 0));
        }
    }

    internal sealed class StructuralDoor : MonoBehaviour
    {
        private readonly HashSet<Collider> _occupants = new HashSet<Collider>();
        private Transform _hinge;
        private bool _flip;

        internal void Configure(Transform hinge, bool flip) { _hinge = hinge; _flip = flip; }
        internal void Enter(Collider other) { if (other != null) _occupants.Add(other); }
        internal void Exit(Collider other) { if (other != null) _occupants.Remove(other); }

        private void Update()
        {
            if (_hinge == null) return;
            _occupants.RemoveWhere(item => item == null);
            float angle = _occupants.Count == 0 ? 0 : (_flip ? -90 : 90);
            _hinge.localRotation = Quaternion.RotateTowards(_hinge.localRotation, Quaternion.Euler(0, angle, 0), 180 * Time.deltaTime);
        }

        private void OnDisable()
        {
            _occupants.Clear();
            if (_hinge != null) _hinge.localRotation = Quaternion.identity;
        }
    }

    internal sealed class StructuralDoorTrigger : MonoBehaviour
    {
        private StructuralDoor _door;
        internal void Configure(StructuralDoor door) => _door = door;
        private void OnTriggerEnter(Collider other) => _door?.Enter(other);
        private void OnTriggerExit(Collider other) => _door?.Exit(other);
    }
}
