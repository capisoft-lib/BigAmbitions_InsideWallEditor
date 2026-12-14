using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.AI;

namespace InsideWallEditor
{
    // Keep original objects and their UUIDs intact: undo, changing buildings and
    // reload restore the exact native component hierarchy.
    internal sealed class NativeWallRemoval
    {
        internal readonly InteriorElement Source;
        private readonly bool _active;
        private readonly bool _connectNavigation;
        internal readonly GameObject RemovedRoot;
        internal bool IsStaircase => RemovedRoot != null && RemovedRoot != Source.gameObject;
        private GameObject _links;
        internal IReadOnlyList<OffMeshLink> Passages => _passages;
        private readonly List<OffMeshLink> _passages = new List<OffMeshLink>();
        private readonly List<(Renderer renderer,bool enabled,bool forced)> _renderers=new List<(Renderer,bool,bool)>();
        private readonly List<(GameObject door, bool active)> _doors = new List<(GameObject, bool)>();

        internal static bool CanRemove(InteriorElement source, bool house = false)
        {
            if (source == null || !source.IsWall || string.IsNullOrEmpty(source.UUID)
                || source.UUID.StartsWith("insidewalleditor:", StringComparison.Ordinal)
                || source.meshFilter?.sharedMesh == null) return false;
            var bounds = source.meshFilter.sharedMesh.bounds;
            if (bounds.size.x <= .01f || bounds.size.y <= .1f || bounds.size.z <= .001f) return false;
            // Demolition is not the same operation as inserting an opening.
            // Interior partitions include native corners and T junctions.
            // Perimeter/hall modules may host exterior windows but cannot be removed.
            return source.meshFilter.sharedMesh.name.StartsWith("SM_Partition_", StringComparison.Ordinal)
                || house;
        }

        internal static bool IsInteriorDoor(InteriorElement source)
        {
            if (!CanRemove(source) || NativeArchitecture.IsExterior(source)) return false;
            string mesh = source.meshFilter.sharedMesh.name;
            return mesh.StartsWith("SM_Partition_Door_1x", StringComparison.Ordinal)
                || mesh.StartsWith("SM_Partition_DoubleDoor_3x", StringComparison.Ordinal);
        }

        // Shop WC leaves are fixed-open siblings without a DoorController.
        // Match their hinge in frame space, independent of swing and building rotation.
        internal static IEnumerable<MeshFilter> LooseLeaves(InteriorElement frame)
        {
            if (!IsInteriorDoor(frame) || frame.doorController != null || frame.transform.parent == null
                || !frame.meshFilter.sharedMesh.name.StartsWith("SM_Partition_Door_1x", StringComparison.Ordinal))
                yield break;
            foreach (Transform child in frame.transform.parent)
            {
                if (!child.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null
                    || filter.sharedMesh.name != "InsideDoor" || child.GetComponent<DoorController>() != null
                    || child.GetComponent<InteriorElement>() != null) continue;
                var hinge = frame.transform.InverseTransformPoint(child.position);
                if (Mathf.Abs(hinge.y) < .06f && Mathf.Abs(hinge.z + .5f) < .1f
                    && Mathf.Abs(Mathf.Abs(hinge.x) - .44f) < .09f) yield return filter;
            }
        }

        internal static bool IsPerimeter(InteriorElement source)
            => source?.meshFilter?.sharedMesh != null
                && source.meshFilter.sharedMesh.name.StartsWith("SM_Perimeter_", StringComparison.Ordinal);

        internal static bool CanHostOpening(InteriorElement source, bool window, bool house = false)
            => source != null && source.IsWall && IsPlainModule(source)
                && (window ? NativeArchitecture.IsExterior(source) : CanRemove(source, house) && (house || !IsPerimeter(source)));

        internal static bool IsPlainModule(InteriorElement source)
        {
            if (source?.meshFilter?.sharedMesh == null) return false;
            if (source.meshFilter.sharedMesh.name.StartsWith("SM_Partition_0.5x", StringComparison.Ordinal))
            {
                var half = source.meshFilter.sharedMesh.bounds.size;
                return Mathf.Abs(half.x - .5f) <= .02f && half.z <= .2f;
            }
            var match = Regex.Match(source.meshFilter.sharedMesh.name, @"^SM_(Partition|Perimeter)_(\d+)x");
            if (!match.Success || !int.TryParse(match.Groups[2].Value, out int width)) return false;
            var bounds = source.meshFilter.sharedMesh.bounds;
            // Allow the small endpoint extension of our temporary miter mesh.
            // Native perimeter modules include facade trim: depth .375, centre z=-.6125.
            // Their structural centreline is still z=-.5, like the partition modules.
            return width >= 1 && width <= 4 && Mathf.Abs(bounds.size.x - width) <= .2f && bounds.size.z <= .4f;
        }

        internal static GameObject StaircaseRoot(InteriorElement source)
        {
            if(source==null)return null;
            foreach(var t in source.GetComponentsInParent<Transform>(true))
                if(t.name.StartsWith("SM_BH_",StringComparison.Ordinal)&&t.name.EndsWith("_Stairs",StringComparison.Ordinal))return t.gameObject;
            return null;
        }

        internal NativeWallRemoval(InteriorElement source, bool connectNavigation = true)
        {
            Source = source;
            _connectNavigation = connectNavigation;
            RemovedRoot = StaircaseRoot(source) ?? source.gameObject;
            _active = RemovedRoot.activeSelf;
            foreach (var leaf in LooseLeaves(source))
            {
                _doors.Add((leaf.gameObject, leaf.gameObject.activeSelf));
                leaf.gameObject.SetActive(false);
            }
            foreach (var door in source.GetComponentsInChildren<DoorController>(true)
                .Concat(new[] { source.doorController }).Where(door => door != null).Distinct())
            {
                // Some vanilla doors are referenced siblings, not children of the frame.
                if (door.gameObject == source.gameObject) continue;
                _doors.Add((door.gameObject, door.gameObject.activeSelf));
                door.gameObject.SetActive(false);
            }
            foreach(var renderer in RemovedRoot.GetComponentsInChildren<Renderer>(true)) {
                _renderers.Add((renderer,renderer.enabled,renderer.forceRenderingOff));
                renderer.enabled=false;renderer.forceRenderingOff=true;
            }
            RemovedRoot.SetActive(false);
        }

        internal void ConnectNavigation(Transform parent)
        {
            ClearPassages();
            if (!_connectNavigation || IsStaircase || Source == null || Source.meshFilter?.sharedMesh == null
                || RemovedRoot == null || RemovedRoot.activeSelf || parent == null) return;
            // Native floors have pre-baked navigation around the original walls.
            // Bridge only floor-to-floor gaps whose physics path is now clear.
            var mesh = Source.meshFilter.sharedMesh.bounds;
            ConnectAcross(parent, mesh, false);
            if (mesh.size.z > .35f && !IsPerimeter(Source)) ConnectAcross(parent, mesh, true);
        }

        private void ConnectAcross(Transform parent, Bounds mesh, bool alongZ)
        {
            int count = Mathf.Clamp(Mathf.CeilToInt(alongZ
                ? mesh.size.z * Mathf.Abs(Source.transform.lossyScale.z)
                : mesh.size.x * Mathf.Abs(Source.transform.lossyScale.x)), 1, 64);
            for (int i = 0; i < count; i++)
            {
                float t = (i + .5f) / count;
                Vector3 local = alongZ
                    ? new Vector3(mesh.center.x, mesh.min.y, Mathf.Lerp(mesh.min.z, mesh.max.z, t))
                    : new Vector3(Mathf.Lerp(mesh.min.x, mesh.max.x, t), mesh.min.y, mesh.center.z);
                Vector3 offset = alongZ ? Vector3.right * (mesh.extents.x + .65f) : Vector3.forward * (mesh.extents.z + .65f);
                Vector3 a = Source.transform.TransformPoint(local - offset);
                Vector3 b = Source.transform.TransformPoint(local + offset);
                // OffMeshLink uses the default pedestrian agent. Sampling a nearby
                // vehicle/sidewalk mesh can otherwise attach the link to the wrong side.
                var filter = new NavMeshQueryFilter { agentTypeID = 0, areaMask = NavMesh.AllAreas };
                if (!NavMesh.SamplePosition(a, out var from, .45f, filter)
                    || !NavMesh.SamplePosition(b, out var to, .45f, filter)
                    || Mathf.Abs(from.position.y - a.y) > .25f || Mathf.Abs(to.position.y - b.y) > .25f
                    || Mathf.Abs(from.position.y - to.position.y) > .25f
                    || Vector3.Dot(to.position - from.position, (b - a).normalized) < .5f
                    || !PassageIsClear(from.position, to.position)) continue;
                if (_links == null)
                {
                    _links = new GameObject("InsideWallEditor removed wall passages");
                    _links.transform.SetParent(parent, false);
                }
                var start = new GameObject("Start").transform; start.SetParent(_links.transform); start.position = from.position;
                var end = new GameObject("End").transform; end.SetParent(_links.transform); end.position = to.position;
                var link = start.gameObject.AddComponent<OffMeshLink>();
                link.enabled = false;
                link.startTransform = start; link.endTransform = end;
                link.biDirectional = true; link.autoUpdatePositions = true;
                link.area = 0; link.activated = true; link.enabled = true;
                link.UpdatePositions();
                _passages.Add(link);
            }
        }

        internal static bool PassageIsClear(Vector3 a, Vector3 b, Func<Collider, bool> ignore = null)
        {
            // Check the walker's volume. A ray at waist height misses counters
            // and low sills, and can pass beside a jamb with no room to walk.
            Vector3 direction = Vector3.ProjectOnPlane(b - a, Vector3.up);
            if (direction.sqrMagnitude < .01f) return false;
            var center = (a + b) * .5f;
            center.y = Mathf.Max(a.y, b.y) + .95f;
            int mask = Helpers.LayerHelper.wallsLayerMask | Helpers.LayerHelper.interactiveItemsAndOutlinedLayerMask;
            var halfExtents = new Vector3(.16f, .84f, direction.magnitude * .5f);
            var rotation = Quaternion.LookRotation(direction);
            if (ignore == null)
                return !Physics.CheckBox(center, halfExtents, rotation, mask, QueryTriggerInteraction.Ignore);
            return Physics.OverlapBox(center, halfExtents, rotation, mask, QueryTriggerInteraction.Ignore).All(ignore);
        }

        private void ClearPassages()
        {
            _passages.Clear();
            if (_links == null) return;
            _links.SetActive(false);
            NativeArchitecture.Destroy(_links);
            _links = null;
        }

        internal void Restore()
        {
            ClearPassages();
            if (RemovedRoot != null) RemovedRoot.SetActive(_active);
            foreach(var state in _renderers)if(state.renderer!=null){state.renderer.forceRenderingOff=state.forced;state.renderer.enabled=state.enabled;}
            foreach (var state in _doors)
                if (state.door != null) state.door.SetActive(state.active);
        }
    }
}
