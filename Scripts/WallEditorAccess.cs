using System;
using System.Collections.Generic;
using System.Linq;
using BigAmbitions.InputSystem;
using BigAmbitions.InteriorDesigner.InteriorElements;
using Buildings.Indoors;
using Helpers;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.EventSystems;

namespace InsideWallEditor
{
    public sealed partial class WallEditorRuntime
    {
        private InteriorAccessMap _access;
        private AccessDrawing _drawing;
        private int _scannedLevel = -1;
        private float _resampleAt, _navigationSettlesAt;
        private bool _accessDirty, _accessWarning;
        private int _lastRoutePoint = -2;
        internal bool ShowRoutes { get; private set; }

        private void MarkBlocker(Bounds bounds)
        {
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.name = "Construction obstruction";
            marker.transform.SetParent(_previewRoot.transform, false);
            marker.transform.position = bounds.center;
            marker.transform.rotation = Quaternion.identity;
            marker.transform.localScale = bounds.size + Vector3.one * .035f;
            marker.layer = LayerHelper.IgnoreRaycastLayerIndex;
            var collider = marker.GetComponent<Collider>();
            collider.enabled = false;
            SafeDestroy(collider);
            var renderer = marker.GetComponent<Renderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.sharedMaterial = _previewBad;
        }

        internal void ToggleRoutes()
        {
            ShowRoutes = !ShowRoutes;
            ResetAccess();
            _ui?.SetMode(_mode);
            if (ShowRoutes) UpdateRouteCursor();
        }

        private void ResetAccess()
        {
            _access = null;
            _scannedLevel = -1;
            _resampleAt = float.PositiveInfinity;
            _accessWarning = false;
            _accessDirty = false;
            _lastRoutePoint = -2;
            _drawing?.Hide();
        }

        private void UpdateRouteCursor()
        {
            if (!ShowRoutes || _dragging || _floorDragging || _anchor == null) return;
            if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()) return;
            if (NeedsAccessScan(CurrentLevel))
            {
                CachedAccess(CurrentLevel);
                _lastRoutePoint = -2;
                if (_access == null || !_access.HasExit)
                {
                    _drawing?.Hide();
                    _ui?.SetStatus(WallEditorText.Get("insidewalleditor_no_route_map",
                        "No exit or stair landing was found on this floor."), true);
                    _lastRoutePoint = -3;
                    return;
                }
            }
            if (_access == null || !_access.HasExit) return;
            var camera = Camera.main;
            if (camera == null) return;
            var ray = camera.ScreenPointToRay(InputActionHelper.GetCursorPosition());
            var plane = new Plane(_anchor.up, _anchor.TransformPoint(_access.Origin));
            int start = plane.Raycast(ray,out float distance)
                ? _access.Nearest(_anchor.InverseTransformPoint(ray.GetPoint(distance)), .65f) : -1;
            if (start == _lastRoutePoint && !_accessDirty) return;
            _lastRoutePoint = start;
            if (_accessDirty) { _access.Evaluate(Array.Empty<WallCell>()); _accessDirty = false; }
            DrawAccess(_access, start, true);
        }

        private bool NeedsAccessScan(int level) => _scannedLevel != level || Time.unscaledTime >= _resampleAt;

        // A structural rebuild, leaving the tool or changing floors invalidates
        // the topology. Check moving people separately at commit time.
        private InteriorAccessMap CachedAccess(int level)
        {
            if (NeedsAccessScan(level))
            {
                _access = ScanAccess(level);
                _scannedLevel = level;
                _accessDirty = false;
                _lastRoutePoint = -2;
                _resampleAt = _access == null || !_access.HasExit ? Time.unscaledTime + 2f
                    : Time.unscaledTime < _navigationSettlesAt ? _navigationSettlesAt : float.PositiveInfinity;
            }
            return _access;
        }

        private void DrawAccess(InteriorAccessMap map, int start, bool all)
        {
            if (_previewGood == null || _previewBad == null) return;
            _drawing ??= new AccessDrawing(_anchor, _previewGood, _previewBad);
            _drawing.Draw(map, start, all);
        }

        // Sample actual pedestrian surfaces. The projected floor triangles are a
        // fallback in the blueprint editor where some variants have no NavMesh.
        private InteriorAccessMap ScanAccess(int level) => ReadAccess(level, null, null);

        private InteriorAccessMap ReadAccess(int level, HashSet<string> removedParts, HashSet<GameObject> removedStairs)
        {
            if (!AttachedRegistrationIsCurrent || _floorGeometry == null) return null;
            var floors = _floorGeometry.Floors;
            if (floors == null) return null;
            var bounds = new Bounds();
            bool found = false;
            foreach (var floor in floors)
            {
                if (floor == null || floor.meshFilter?.sharedMesh == null || NativeArchitecture.HeightLevel(floor) != level) continue;
                var box = floor.meshFilter.sharedMesh.bounds;
                var m = _anchor.worldToLocalMatrix * floor.meshFilter.transform.localToWorldMatrix;
                for (int c = 0; c < 4; c++)
                {
                    var p = m.MultiplyPoint3x4(new Vector3((c&1)==0 ? box.min.x : box.max.x, box.center.y, (c&2)==0 ? box.min.z : box.max.z));
                    if (!found) { bounds = new Bounds(p,Vector3.zero); found = true; }
                    else bounds.Encapsulate(p);
                }
            }
            if (!found) return null;
            float y = level == 0 ? 0f : BuildGrid.Height(level);
            var manager = InstanceBehavior<BuildingManager>.Instance;
            var exits = new List<Vector3>();
            if (manager.exitZones != null) foreach (var zone in manager.exitZones)
            {
                if (zone == null || !zone.gameObject.activeInHierarchy) continue;
                Vector3 p = _anchor.InverseTransformPoint(zone.transform.position);
                if (Mathf.Abs(p.y-y) < 1.8f) exits.Add(p);
            }
            int firstGate = exits.Count;
            if (level == 0 && IsHouse && manager.cityBuildingController is CityHamptonsHouseController house && house.entranceDoors != null)
                foreach (var gate in house.entranceDoors)
                    if (gate != null && gate.doorTransform != null) exits.Add(_anchor.InverseTransformPoint(gate.doorTransform.position));
            int gateEnd = exits.Count;
            if (level > 0)
            {
                foreach (var part in _data.GetParts(_address))
                    if (part.kind == BuildingPartKind.Staircase && part.level+1 == level && removedParts?.Contains(part.id) != true)
                        exits.Add(_architecture.Parts.UpperExit(part));
                var seen = new HashSet<GameObject>();
                foreach (var surface in _nativeElements)
                {
                    if (surface == null) continue;
                    var stairs = NativeWallRemoval.StaircaseRoot(surface);
                    if (stairs == null || !stairs.activeSelf || !seen.Add(stairs) || removedStairs?.Contains(stairs) == true) continue;
                    foreach (var ramp in stairs.GetComponentsInChildren<MeshCollider>(true))
                    {
                        if (ramp.sharedMesh == null || !ramp.sharedMesh.isReadable || ramp.sharedMesh.bounds.size.y < 1) continue;
                        var top = ramp.sharedMesh.vertices.Select(v=>_anchor.InverseTransformPoint(ramp.transform.TransformPoint(v)))
                            .Where(p=>Mathf.Abs(p.y-y)<.15f).ToArray();
                        if (top.Length > 0) exits.Add(top.Aggregate(Vector3.zero,(a,b)=>a+b)/top.Length);
                    }
                }
            }
            // Detached house blueprints have no city gate. Their reachable
            // destination is the outside edge of the lot, never an inner courtyard.
            bool plotEdge = level == 0 && IsHouse && _blueprintCreator && exits.Count == 0;
            if (exits.Count == 0 && !plotEdge) return null;
            Bounds interior = bounds;
            // Apartment stairs and elevators are in the shared hall, several
            // metres beyond the editable floor. Sample the hall's own NavMesh.
            foreach (var exit in exits)
            {
                if (bounds.SqrDistance(exit) > 144f) continue;
                bounds.Encapsulate(exit - new Vector3(1,0,1));
                bounds.Encapsulate(exit + new Vector3(1,0,1));
            }
            int width = Mathf.CeilToInt((bounds.max.x - Mathf.Floor(bounds.min.x))*2);
            int depth = Mathf.CeilToInt((bounds.max.z - Mathf.Floor(bounds.min.z))*2);
            if (width <= 0 || depth <= 0 || (long)width * depth > 131072) return null;
            var map = new InteriorAccessMap(width,depth,new Vector3(Mathf.Floor(bounds.min.x)+.25f,y,Mathf.Floor(bounds.min.z)+.25f),level);
            if (!IsHouse) map.SetInterior(interior);
            Physics.SyncTransforms();
            var pedestrian = new NavMeshQueryFilter {agentTypeID=0,areaMask=NavMesh.AllAreas};
            var positions = new Vector3[map.Count];
            int mask = LayerHelper.wallsLayerMask | LayerHelper.interactiveItemsAndOutlinedLayerMask;
            int sampled = 0;
            for (int i=0;i<map.Count;i++)
            {
                var point = map.Point(i);
                var world = _anchor.TransformPoint(point);
                // T12 rises by 51 cm at the street. Only sample higher near
                // real plot gates, without widening the horizontal snap.
                bool gateApproach = false;
                for (int g = firstGate; g < gateEnd; g++)
                {
                    var delta = point - exits[g];
                    if (delta.x * delta.x + delta.z * delta.z <= 12f * 12f) { gateApproach = true; break; }
                }
                if (!NavMesh.SamplePosition(world,out var hit,gateApproach ? .72f : .29f,pedestrian)
                    || !map.AcceptSurface(i,hit.position-world,gateApproach)) continue;
                positions[i] = hit.position;
                sampled++;
            }
            bool fallback = sampled == 0 && _blueprintCreator && _floorBoundaries != null;
            if (sampled == 0 && !fallback) return null;
            var path = new NavMeshPath();
            var corners = new Vector3[8];
            bool IsClear(int i, int j)
            {
                if (map.Tiles[j] != 1) return false;
                var a = positions[i]; var b = positions[j];
                var lift = Vector3.up * .74f;
                if (Physics.Linecast(a+lift,b+lift,mask,QueryTriggerInteraction.Ignore)) return false;
                if (fallback || !NavMesh.Raycast(a,b,out _,pedestrian)) return true;
                // The straight query stops on seams and native links. Only
                // accept a complete pedestrian path local to this pair of samples.
                if (!NavMesh.CalculatePath(a,b,pedestrian,path) || path.status != NavMeshPathStatus.PathComplete) return false;
                int n = path.GetCornersNonAlloc(corners);
                if (n == 0 || n >= corners.Length) return false;
                float length = 0;
                for (int k = 1; k < n; k++) length += Vector3.Distance(corners[k-1],corners[k]);
                return length <= Vector3.Distance(a,b)+.15f;
            }
            for (int i=0;i<map.Count;i++)
            {
                if (fallback)
                {
                    positions[i] = _anchor.TransformPoint(map.Point(i));
                    var p = map.Point(i);
                    if (plotEdge && BuildGrid.Contains(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.z))
                        || _floorBoundaries.SupportsAt(positions[i], level)) map.Tiles[i] = 1;
                }
                if (map.Tiles[i] == 0) continue;
                if (Physics.CheckBox(positions[i]+Vector3.up*.92f,new Vector3(.13f,.8f,.13f),_anchor.rotation,mask,QueryTriggerInteraction.Ignore))
                { map.Tiles[i]=2; continue; }
                if (i%width!=0 && IsClear(i,i-1)) map.Connect(i-1,i);
                if (i>=width && IsClear(i,i-width)) map.Connect(i-width,i);
            }
            foreach (var bridge in _anchor.GetComponentsInChildren<OffMeshLink>())
                {
                    if (!bridge.activated || !bridge.enabled || bridge.startTransform==null || bridge.endTransform==null) continue;
                    var a = _anchor.InverseTransformPoint(bridge.startTransform.position);
                    var b = _anchor.InverseTransformPoint(bridge.endTransform.position);
                    if (Mathf.Abs(a.y-y)>.3f || Mathf.Abs(b.y-y)>.3f) continue;
                    int first=map.Nearest(a,.55f), last=map.Nearest(b,.55f);
                    if (first>=0 && last>=0 && first!=last) map.Connect(first,last);
                }
            if (plotEdge)
                for (int i=0;i<map.Count;i++)
                {
                    if (map.Tiles[i] != 1) continue;
                    var point = map.Point(i);
                    if (point.x <= bounds.min.x+.75f || point.x >= bounds.max.x-.75f
                        || point.z <= bounds.min.z+.75f || point.z >= bounds.max.z-.75f)
                        map.AddExit(point,.1f);
                }
            foreach (var p in exits) map.AddExit(p,IsHouse ? 2.5f : 1.65f);
            map.Seal();
            return map;
        }

        private bool AccessAllows(InteriorAccessMap map, IList<WallCell> walls, IList<Bounds> blocked, IList<WallCell> openings, bool preview)
        {
            if (map == null || !map.HasExit) return true;
            map.Evaluate(walls,blocked,openings);
            bool trapped = map.LastExitLost;
            if (!trapped && (map.Lost > 0 || map.Reached < map.OriginalReached))
            {
                foreach (var point in AccessPoints())
                    if (map.Traps(point)) { trapped=true; break; }
                if (!trapped && !_blueprintCreator && !preview)
                {
                    foreach (var agent in UnityEngine.Object.FindObjectsOfType<NavMeshAgent>())
                    {
                        if (!agent.isActiveAndEnabled || !agent.isOnNavMesh || agent.agentTypeID != 0) continue;
                        if (map.Traps(_anchor.InverseTransformPoint(agent.transform.position))) { trapped=true; break; }
                    }
                }
            }
            bool isolated = map.Lost >= 4;
            _accessDirty = true;
            if (preview)
            {
                if (isolated || trapped || ShowRoutes)
                    DrawAccess(map,map.Nearest(_dragStart,1.5f,true),ShowRoutes);
                else _drawing?.Hide();
            }
            if (trapped || isolated)
            {
                _accessWarning = true;
                _ui?.SetStatus(trapped
                    ? WallEditorText.Get("insidewalleditor_last_exit", "Keep a route to an exit or the stairs open.")
                    : WallEditorText.Get("insidewalleditor_room_cut", "This area needs a door to reach an exit."), true);
            }
            if (!preview && (trapped || isolated))
                Debug.Log("[InsideWallEditor] access level="+map.Level+" before="+map.OriginalReached+" after="+map.Reached+" isolated="+map.Lost+" refused="+trapped);
            return !trapped;
        }

        // Undoing a staircase can remove the destination itself, even when
        // no wall or floor has changed. Check the surviving landings only.
        internal static bool SafeAfterStairRemoval(Vector3 feet, float upper, InteriorAccessMap remaining)
        {
            if (feet.y <= .18f) return true;
            if (Mathf.Abs(feet.y-upper) > .3f || remaining == null || !remaining.HasExit) return false;
            int tile = remaining.Nearest(feet,.6f);
            return tile >= 0 && remaining.Routes[tile] >= 0;
        }

        private bool CanRemoveStairs(IList<BuildingPart> before, IList<BuildingPart> after,
            IList<string> removedBefore, IEnumerable<string> removedAfter)
        {
            if (!IsHouse || _blueprintCreator || !InstanceBehavior<GameManager>.IsInitialized) return true;
            var parts = new HashSet<string>();
            if (after != null)
                foreach (var stair in before)
                    if (stair.kind == BuildingPartKind.Staircase && !after.Any(p => p.id == stair.id))
                        parts.Add(stair.id);
            var roots = new HashSet<GameObject>();
            if (removedAfter != null)
            {
                var newlyRemoved = new HashSet<string>(removedAfter.Except(removedBefore));
                if (newlyRemoved.Count > 0)
                    foreach (var wall in NativeWalls)
                    {
                        if (wall == null || !newlyRemoved.Contains(wall.UUID)) continue;
                        var root = NativeWallRemoval.StaircaseRoot(wall);
                        if (root != null) roots.Add(root);
                    }
            }
            if (parts.Count == 0 && roots.Count == 0) return true;
            var occupants = new List<Vector3>();
            var player = InstanceBehavior<GameManager>.Instance.playerController;
            if (player != null) occupants.Add(_anchor.InverseTransformPoint(player.transform.position));
            foreach (var agent in UnityEngine.Object.FindObjectsOfType<NavMeshAgent>())
            {
                if (!agent.isActiveAndEnabled || !agent.isOnNavMesh || agent.agentTypeID != 0) continue;
                var p = _anchor.InverseTransformPoint(agent.transform.position);
                if (p.y > .18f && p.y <= BuildGrid.UpperHeight + .3f && BuildGrid.Contains(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.z)))
                    occupants.Add(p);
            }
            if (!occupants.Any(p=>p.y > .18f)) return true;
            var remaining = ReadAccess(1,parts,roots);
            if (occupants.All(p=>SafeAfterStairRemoval(p,BuildGrid.UpperHeight,remaining))) return true;
            _ui?.SetStatus(WallEditorText.Get("insidewalleditor_stairs_occupied",
                "Someone still needs these stairs. Have them go downstairs first."),true);
            Debug.Log("[InsideWallEditor] Stair removal refused because someone would lose access to the ground floor.");
            return false;
        }

        private bool CheckAccessChange(IList<WallCell> before, IList<WallCell> next, IList<BuildingPart> oldParts, IList<BuildingPart> newParts)
        {
            var existing = new HashSet<(string,WallPieceKind,float)>(before.Select(c=>(c.Key,c.kind,c.Length)));
            var changed = next.Where(c=>!existing.Contains((c.Key,c.kind,c.Length))).ToArray();
            var added = changed.Where(c=>c.kind != WallPieceKind.Door).ToArray();
            var opened = changed.Where(c=>c.kind == WallPieceKind.Door).ToArray();
            var blockers = new Dictionary<int,List<Bounds>>();
            void Block(int level,Bounds box)
            {
                if (!blockers.TryGetValue(level,out var list)) blockers[level]=list=new List<Bounds>();
                list.Add(box);
            }
            if (newParts != null)
            {
                var prior = new HashSet<string>(oldParts.Select(p=>p.id));
                var retained = new HashSet<string>(newParts.Select(p=>p.id));
                foreach (var part in newParts)
                {
                    if (prior.Contains(part.id) || part.kind == BuildingPartKind.Floor || part.kind == BuildingPartKind.Staircase) continue;
                    var b = PartBounds(part);
                    b.Expand(.44f); Block(part.level,b);
                }
                foreach (var part in oldParts)
                    if (part.level > 0 && part.kind == BuildingPartKind.Floor && !retained.Contains(part.id))
                        Block(part.level,new Bounds(part.Position,Vector3.one));
            }
            // A whole-floor reset has no remaining room to protect.
            foreach (var level in added.Select(w=>w.level).Concat(blockers.Keys).Distinct())
            {
                blockers.TryGetValue(level,out var boxes);
                if (!AccessAllows(CachedAccess(level),added,boxes,opened,false)) return false;
            }
            return true;
        }
    }
}
