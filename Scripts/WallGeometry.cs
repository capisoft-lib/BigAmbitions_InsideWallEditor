using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace InsideWallEditor
{
    internal static class GarageDoorRules
    {
        internal const int Width = 6;
        internal const float ModuleHeight = 3.5f;
        internal const float OpeningHeightAtModuleHeight = 2.8f;

        internal static bool SupportsWallHeight(float height)
            => Mathf.Abs(height - 3.5f) < .05f || Mathf.Abs(height - 4.5f) < .05f;

        internal static bool IsCompatible(bool residential, bool exterior, float height)
            => residential && exterior && SupportsWallHeight(height);

        internal static float OpeningHeight(float wallHeight)
            => OpeningHeightAtModuleHeight * wallHeight / ModuleHeight;
    }

    internal sealed class StructuralCellMarker : MonoBehaviour { internal string CellKey; internal WallCell Cell; }
    internal sealed class NativeWallSourceMarker : MonoBehaviour { internal string SourceUuid; }
    internal sealed class NativeWindowMarker : MonoBehaviour { internal string WindowKey; }
    internal sealed class WallGeometryResult
    {
        internal GameObject Root;
        internal readonly List<InteriorElement> Elements = new List<InteriorElement>();
        internal int WallGridCount, ObstacleCount;
    }

    internal sealed class NativeWallDescriptor
    {
        internal InteriorElement Source;
        internal Vector3 WorldCenter;
        internal Quaternion WorldRotation;
        internal float Length, Height, Thickness;
        internal float OpeningWidth => Length;
        internal float AlongFromWorldPoint(Vector3 point) => .5f;
    }

    internal sealed class NativeWallCutState
    {
        internal InteriorElement Source;
        internal bool SourceActive;
        internal int HeightLevel;
        internal GameObject Root;
        internal void Restore()
        {
            if (Source != null) Source.gameObject.SetActive(SourceActive);
            if (Root != null) { Root.SetActive(false); NativeArchitecture.Destroy(Root); }
        }
    }

    internal static class WallGeometry
    {
        internal const float Thickness = .15f;
        internal const float CounterWallHeight = .9f;
        internal const float CountertopThickness = .06f;
        internal const float CountertopDepth = .6f;
        internal static Vector3 CountertopCenter(WallCell cell)=>cell.Start+cell.Delta/2+Vector3.up*(cell.BodyHeight+CountertopThickness/2);
        internal static Vector3 CountertopSize(WallCell cell)=>new Vector3(cell.Length,CountertopThickness,CountertopDepth);

        // Only replace a complete plain native module with an equal-sized native window.
        // A bounding box alone cannot prove a wall has no opening, cornice, junction or trim.
        internal static bool TryDescribeNativeWall(InteriorElement source, out NativeWallDescriptor descriptor)
        {
            descriptor = null;
            if (source == null || !source.IsWall || !NativeWallRemoval.IsPlainModule(source) || string.IsNullOrWhiteSpace(source.UUID)
                || source.UUID.StartsWith("insidewalleditor:", StringComparison.Ordinal)
                || source.meshFilter?.sharedMesh == null || source.doorController != null
                || source.GetComponentsInChildren<DoorController>(true).Length != 0) return false;
            string mesh = source.meshFilter.sharedMesh.name;
            if (!(mesh.StartsWith("SM_Partition_", StringComparison.Ordinal) || mesh.StartsWith("SM_Perimeter_", StringComparison.Ordinal))) return false;
            string dimensions = mesh.Substring(mesh.IndexOf('_', 3) + 1);
            if (dimensions.Length == 0 || !char.IsDigit(dimensions[0])) return false;
            if ((source.transform.lossyScale - Vector3.one).sqrMagnitude > .0001f) return false;
            var b = source.meshFilter.sharedMesh.bounds;
            int span = Mathf.RoundToInt(b.size.x);
            float height = b.size.y > 4 ? 4.5f : 3.5f;
            if (height == 3.5f ? (span != 2 && span != 4) : span != 4) return false;
            if (Mathf.Abs(b.size.x - span) > .03f || Mathf.Abs(b.size.y - height) > .03f || b.size.z > .5f) return false;
            descriptor = new NativeWallDescriptor { Source = source, WorldCenter = source.transform.TransformPoint(b.center),
                WorldRotation = source.transform.rotation, Length = span, Height = height, Thickness = b.size.z };
            return true;
        }

        internal static WallGeometryResult BuildNativeWindow(NativeArchitecture architecture, Transform parent,
            InteriorElement source, NativeWallWindow window, string addressToken, out NativeWallCutState state)
        {
            state = null;
            if (!TryDescribeNativeWall(source, out var wall)) throw new InvalidOperationException("No equivalent complete vanilla window module.");
            string token;
            using (var sha = SHA256.Create()) token = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(source.UUID))).Replace("-", "");
            var result = architecture.Build(parent, new WallCell { height = wall.Height, span = (int)wall.Length,
                kind = WallPieceKind.Window, level = NativeArchitecture.HeightLevel(source) }, addressToken + ":replacement:" + token,
                source, NativeArchitecture.IsExterior(source), alignToSource: true);
            result.Root.GetComponent<StructuralCellMarker>().CellKey = null;
            result.Root.AddComponent<NativeWindowMarker>().WindowKey = window.Key;
            result.Root.AddComponent<NativeWallSourceMarker>().SourceUuid = source.UUID;
            state = new NativeWallCutState { Source = source, SourceActive = source.gameObject.activeSelf,
                Root = result.Root, HeightLevel = NativeArchitecture.HeightLevel(source) };
            source.gameObject.SetActive(false);
            return result;
        }
    }

}
