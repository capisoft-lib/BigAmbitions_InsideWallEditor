using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace InsideWallEditor
{
    // Floor-local samples keep the same alignment on rotated and translated plots.
    // Edges come from the pedestrian surface and verified physical gaps.
    internal sealed class InteriorAccessMap
    {
        internal const float Step = .5f;
        internal readonly int Width, Depth, Level;
        internal readonly Vector3 Origin;
        internal readonly byte[] Tiles; // 0 off the floor, 1 walkable, 2 real obstruction
        private readonly byte[] _edges;
        private float[] _surfaceOffsets;
        private Bounds? _interior;
        internal void SetInterior(Bounds bounds)
        {
            bounds.Expand(new Vector3(0,1,0));
            _interior = bounds;
        }
        private readonly Dictionary<int,List<int>> _links = new Dictionary<int,List<int>>();
        private readonly HashSet<int> _exits = new HashSet<int>();
        private readonly int[] _queue, _destinations;
        internal int[] Original { get; private set; }
        internal int[] Routes { get; private set; }
        internal int Lost { get; private set; }
        internal int Reached { get; private set; }
        internal int OriginalReached { get; private set; }
        internal bool LastExitLost { get; private set; }
        internal bool HasExit => _exits.Count != 0;
        internal bool IsExit(int i) => _exits.Contains(i);
        internal int Count => Tiles.Length;
        internal const int Unreachable = -1, Blocked = -2;

        internal InteriorAccessMap(int width, int depth, Vector3 origin, int level)
        {
            if (width <= 0 || depth <= 0 || (long)width * depth > 131072) throw new ArgumentOutOfRangeException();
            Width = width; Depth = depth; Origin = origin; Level = level;
            Tiles = new byte[width * depth]; _edges = new byte[Tiles.Length];
            _queue = new int[Tiles.Length]; _destinations = new int[Tiles.Length]; Routes = new int[Tiles.Length];
        }

        internal Vector3 Point(int index) => Origin + new Vector3(index % Width * Step, 0, index / Width * Step);

        // Keep wall tests on the construction plane. The arrows follow the
        // actual ramp instead of disappearing beneath the driveway.
        internal Vector3 SurfacePoint(int index) => Point(index) + Vector3.up * (_surfaceOffsets?[index] ?? 0f);

        internal bool AcceptSurface(int index, Vector3 offset, bool gateApproach)
        {
            if (Mathf.Abs(offset.y) > (gateApproach ? HouseNavigation.GateHeightTolerance : .23f)
                || offset.x * offset.x + offset.z * offset.z > .29f * .29f) return false;
            if (gateApproach)
            {
                _surfaceOffsets ??= new float[Count];
                _surfaceOffsets[index] = offset.y;
            }
            Tiles[index] = 1;
            return true;
        }
        internal void Connect(int a, int b)
        {
            if (b == a + 1 && a / Width == b / Width) { _edges[a] |= 1; _edges[b] |= 2; }
            else if (b == a + Width) { _edges[a] |= 4; _edges[b] |= 8; }
            else { Link(a,b); Link(b,a); }
        }
        private void Link(int from,int to)
        {
            if (!_links.TryGetValue(from, out var links)) _links[from] = links = new List<int>();
            if (!links.Contains(to)) links.Add(to);
        }
        internal int Nearest(Vector3 p, float radius, bool requireRoute = false)
        {
            int best = -1;
            float limit = radius * radius;
            int x0 = Mathf.Max(0, Mathf.CeilToInt((p.x - radius - Origin.x) / Step));
            int x1 = Mathf.Min(Width - 1, Mathf.FloorToInt((p.x + radius - Origin.x) / Step));
            int z0 = Mathf.Max(0, Mathf.CeilToInt((p.z - radius - Origin.z) / Step));
            int z1 = Mathf.Min(Depth - 1, Mathf.FloorToInt((p.z + radius - Origin.z) / Step));
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                int i = z * Width + x;
                if (Tiles[i] != 1 || requireRoute && Routes[i] < 0) continue;
                float distance = (Point(i).x - p.x) * (Point(i).x - p.x) + (Point(i).z - p.z) * (Point(i).z - p.z);
                if (distance > limit) continue;
                limit = distance; best = i;
            }
            return best;
        }
        internal void AddExit(Vector3 position, float radius)
        {
            int i = Nearest(position, radius);
            if (i >= 0) _exits.Add(i);
        }
        internal void Seal()
        {
            Evaluate(Array.Empty<WallCell>());
            Original = (int[])Routes.Clone();
            OriginalReached = Reached;
        }
        internal void Evaluate(IList<WallCell> walls, IList<Bounds> obstacles = null, IList<WallCell> openings = null)
        {
            for (int i = 0; i < Count; ++i) Routes[i] = Tiles[i] == 1 ? Unreachable : Blocked;
            foreach (var wall in walls)
            {
                if (wall.kind == WallPieceKind.Door || wall.level != Level) continue;
                var area = new Bounds(wall.Start, Vector3.zero);
                area.Encapsulate(wall.Start + wall.Delta);
                area.Expand(1.5f);
                BlockArea(area, wall);
            }
            if (obstacles != null) foreach (var bounds in obstacles) BlockArea(bounds, null);
            // A relocated opening can give a room a new way out in the very
            // operation that fills its previous door. Model both changes together.
            Dictionary<int, List<int>> added = null;
            if (openings != null) foreach (var door in openings)
            {
                if (door.level != Level || door.kind != WallPieceKind.Door) continue;
                Vector3 center = door.Start + door.Delta * .5f;
                Vector3 side = Quaternion.Euler(0,door.Yaw,0) * Vector3.forward * .8f;
                int a = Nearest(center - side, .58f), b = Nearest(center + side, .58f);
                if (a < 0 || b < 0 || a == b) continue;
                added ??= new Dictionary<int, List<int>>();
                if (!added.TryGetValue(a,out var aLinks)) added[a] = aLinks = new List<int>();
                if (!added.TryGetValue(b,out var bLinks)) added[b] = bLinks = new List<int>();
                aLinks.Add(b); bLinks.Add(a);
            }
            int head = 0, tail = 0;
            void Visit(int index, int previous)
            {
                if (Routes[index] != Unreachable) return;
                Routes[index] = previous;
                _destinations[index] = previous == index ? index : _destinations[previous];
                _queue[tail++] = index;
            }
            foreach (int i in _exits) Visit(i,i);
            while (head < tail)
            {
                int i = _queue[head++];
                byte edges = _edges[i];
                if ((edges & 1) != 0) Visit(i+1,i);
                if ((edges & 2) != 0) Visit(i-1,i);
                if ((edges & 4) != 0) Visit(i+Width,i);
                if ((edges & 8) != 0) Visit(i-Width,i);
                if (_links.TryGetValue(i,out var links))
                    foreach (int other in links)
                    {
                        if (Routes[other] != Unreachable) continue;
                        var a = Point(i); var b = Point(other);
                        if (walls.Any(w=>w.level==Level && w.kind!=WallPieceKind.Door
                            && NativeFloorBoundaries.CrossesBoundary(a,b,w.Start,w.Start+w.Delta))) continue;
                        if (obstacles != null && obstacles.Any(box=>box.Contains((a+b)*.5f))) continue;
                        Visit(other,i);
                    }
                if (added != null && added.TryGetValue(i,out var extra)) foreach (int other in extra) Visit(other,i);
            }
            Reached = tail;
            Lost = 0;
            if (Original != null)
                for (int i = 0; i < Count; ++i)
                    if (Original[i] >= 0 && Routes[i] == Unreachable) Lost++;
            // An exit whose trigger is still reachable only from its own tiny
            // recess no longer serves the rest of the floor.
            // A communal hall may be much longer than the recess around an
            // exit. A route must still reach the actual building interior.
            LastExitLost = OriginalReached > 0 && (Reached == 0 || Lost >= 4);
            if (LastExitLost)
                for (int i = 0; i < Count; ++i)
                    if (Routes[i] >= 0 && (!_interior.HasValue || _interior.Value.Contains(Point(i)))
                        && (Point(i) - Point(_destinations[i])).sqrMagnitude > 2.25f)
                    {
                        LastExitLost = false;
                        break;
                    }
        }
        private void BlockArea(Bounds b, WallCell wall)
        {
            int x0 = Mathf.Max(0, Mathf.CeilToInt((b.min.x - Origin.x) / Step));
            int x1 = Mathf.Min(Width-1, Mathf.FloorToInt((b.max.x - Origin.x) / Step));
            int z0 = Mathf.Max(0, Mathf.CeilToInt((b.min.z - Origin.z) / Step));
            int z1 = Mathf.Min(Depth-1, Mathf.FloorToInt((b.max.z - Origin.z) / Step));
            for (int z=z0;z<=z1;z++)
            for (int x=x0;x<=x1;x++)
            {
                int i = z * Width + x;
                if (wall == null || WallEditorRuntime.OccupiesPassage(wall, Point(i))) Routes[i] = Blocked;
            }
        }
        internal bool Traps(Vector3 occupant)
        {
            if (!HasExit || Mathf.Abs(occupant.y - Origin.y) > .65f) return false;
            int i = Nearest(occupant,.72f);
            if (i < 0 || Original[i] < 0) return false;
            return Routes[i] < 0 && (Routes[i] != Blocked || Nearest(occupant,.42f,true) < 0);
        }
    }
}
