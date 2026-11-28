using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace InsideWallEditor
{
    internal enum WallPieceKind { Wall = 0, Door = 1, Window = 2 }
    internal enum WallVariant { FullHeight = 0, CounterHeight = 1, CounterHeightWithTabletop = 2, Exterior = 3 }
    internal enum DoorVariant { Hinged = 0, EmptyFrame = 1, DoubleOpen = 2, DoubleEmptyFrame = 3, Garage = 4 }
    internal enum WindowVariant { Classic = 0, SixPane = 1, Bay = 2, FullHeight = 3, Transom = 4 }

    [Serializable]
    internal sealed class WallCell
    {
        public float x;
        public float z;
        public int axis;
        public int level;
        public float y;
        public float height = 3f;
        public WallPieceKind kind;
        public WallVariant wallVariant;
        public DoorVariant doorVariant;
        public WindowVariant windowVariant;
        public bool flip;
        public int span = 1;
        public bool half; // Half a grid step; legacy records remain one metre.
        public float diagonalLength; // Physical metres for diagonal openings and their remaining wall sections.
        public string sourceUuid; // Original vanilla module replaced by this section, if any.

        [JsonIgnore]
        internal string Key => CellKey(x, z);
        [JsonIgnore] internal float Run => diagonalLength > 0 ? diagonalLength / Mathf.Sqrt(2) : half ? .5f : span;
        [JsonIgnore] internal Vector3 Step => axis == 0 ? Vector3.right : axis == 1 ? Vector3.forward
            : new Vector3(1, 0, axis == 2 ? 1 : -1);
        [JsonIgnore] internal Vector3 Delta => Step * Run;
        [JsonIgnore] internal float Length => Delta.magnitude;
        [JsonIgnore] internal float Yaw => axis == 0 ? 0 : axis == 1 ? -90 : axis == 2 ? -45 : 45;
        [JsonIgnore] internal Vector3 Start => new Vector3(x, y, z);
        [JsonIgnore] internal bool IsFullHeight => wallVariant == WallVariant.FullHeight || wallVariant == WallVariant.Exterior;
        [JsonIgnore] internal float BodyHeight => IsFullHeight ? height : WallGeometry.CounterWallHeight;
        [JsonIgnore] internal float PhysicalHeight => BodyHeight
            + (wallVariant == WallVariant.CounterHeightWithTabletop ? WallGeometry.CountertopThickness : 0);
        [JsonIgnore] internal Vector3 Center => Start + Delta / 2 + Vector3.up * PhysicalHeight / 2;

        private string CellKey(float px, float pz) => level + ":" + px.ToString("0.#####", CultureInfo.InvariantCulture)
            + ":" + pz.ToString("0.#####", CultureInfo.InvariantCulture) + ":" + axis;

        internal WallCell Clone() => new WallCell
        {
            x = x, z = z, axis = axis, level = level, y = y, height = height, kind = kind, wallVariant = wallVariant,
            doorVariant = doorVariant, flip = flip, span = span,
            sourceUuid = sourceUuid, windowVariant = windowVariant, half = half, diagonalLength = diagonalLength
        };

        internal IEnumerable<string> OccupiedKeys()
        {
            for (float offset = 0; offset < Run; offset += .5f)
                yield return CellKey(x + Step.x * offset, z + Step.z * offset);
        }

        internal IEnumerable<WallCell> SplitWall()
        {
            if (axis > 1) {
                for (float offset = 0; offset < Length - .001f; offset += .5f)
                    yield return WallSlice(offset, Mathf.Min(.5f, Length - offset));
                yield break;
            }
            if (half) { yield return Clone(); yield break; }
            for (int i = 0; i < span; i++)
            {
                var part = Clone(); part.x += axis == 0 ? i : 0; part.z += axis == 1 ? i : 0;
                part.span = 1; part.kind = WallPieceKind.Wall; part.doorVariant = DoorVariant.Hinged;
                part.windowVariant = WindowVariant.Classic; part.flip = false; yield return part;
            }
        }

        internal IEnumerable<WallCell> HalfSections()
        {
            if (axis > 1) { foreach (var part in SplitWall()) yield return part; yield break; }
            for (float offset = 0; offset < Run; offset += .5f)
            {
                var part = Clone();
                part.x += Step.x * offset; part.z += Step.z * offset;
                part.span = 1; part.half = true; part.kind = WallPieceKind.Wall;
                part.doorVariant = DoorVariant.Hinged; part.windowVariant = WindowVariant.Classic; part.flip = false;
                yield return part;
            }
        }

        internal WallCell WallSlice(float offset, float length)
        {
            var part = Clone();
            var start = Start + Step.normalized * offset;
            part.x = start.x; part.z = start.z; part.diagonalLength = length;
            part.span = 1; part.half = false; part.kind = WallPieceKind.Wall;
            part.doorVariant = DoorVariant.Hinged; part.windowVariant = WindowVariant.Classic; part.flip = false;
            return part;
        }

        internal bool SameLine(WallCell other) => other != null && axis == other.axis && level == other.level
            && Mathf.Abs(y - other.y) < .01f
            && Vector3.Cross(other.Start - Start, Step.normalized).magnitude < .001f;

        internal bool Overlaps(WallCell other)
        {
            if (!SameLine(other)) return false;
            float start = Vector3.Dot(other.Start - Start, Step.normalized);
            return Mathf.Min(Length, start + other.Length) - Mathf.Max(0, start) > .001f;
        }

        internal void Validate()
        {
            if (axis < 0 || axis > 3 || level < 0 || level > 8 || x < -10000 || x > 10000 || z < -10000 || z > 10000
                || !Finite(x) || !Finite(z) || (axis < 2 && (x * 2 != Math.Round(x * 2) || z * 2 != Math.Round(z * 2)))
                || !Finite(y) || !Finite(height) || y < -1000 || y > 1000 || height < 2.2f || height > 6f
                || (int)kind < 0 || (int)kind > 2 || span < 1 || span > 6
                || (int)wallVariant < 0 || (int)wallVariant > 3
                || (!IsFullHeight && (kind != WallPieceKind.Wall || sourceUuid != null))
                || (int)doorVariant < 0 || (int)doorVariant > 4
                || (kind != WallPieceKind.Door && doorVariant != DoorVariant.Hinged)
                || (kind == WallPieceKind.Wall && span != 1)
                || (half && (span != 1 || kind != WallPieceKind.Wall))
                || !Finite(diagonalLength) || diagonalLength < 0 || diagonalLength > 6.001f
                || (diagonalLength > 0 && (axis < 2 || diagonalLength < .001f || half))
                || (axis > 1 && kind != WallPieceKind.Wall && Mathf.Abs(diagonalLength - span) > .001f)
                || (kind == WallPieceKind.Door && span != DoorSpan(doorVariant))
                || (int)windowVariant < 0 || (int)windowVariant > 4
                || (kind != WallPieceKind.Window && windowVariant != WindowVariant.Classic)
                || (kind == WallPieceKind.Window && windowVariant != WindowVariant.Classic
                    && (span != NativeArchitecture.WindowSpan(height, windowVariant)
                        || !NativeArchitecture.WindowFitsHeight(windowVariant, height)))
                || (sourceUuid != null && (string.IsNullOrWhiteSpace(sourceUuid) || sourceUuid.Length > 512
                    || sourceUuid.StartsWith("insidewalleditor:", StringComparison.Ordinal))))
                throw new InvalidOperationException("Invalid structural wall cell.");
        }

        internal static int DoorSpan(DoorVariant variant) => variant == DoorVariant.DoubleOpen ? 3 : variant == DoorVariant.DoubleEmptyFrame ? 2 : variant == DoorVariant.Garage ? GarageDoorRules.Width : 1;
        internal float OpeningHeight => doorVariant == DoorVariant.DoubleOpen ? 2.7f * height / 4.5f
            : doorVariant == DoorVariant.Garage ? GarageDoorRules.OpeningHeight(height) : 2.2f;
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

    [Serializable]
    internal sealed class NativeWallWindow
    {
        public string sourceUuid;
        public float along;

        [JsonIgnore]
        internal string Key => sourceUuid + ":" + Math.Round(along, 4).ToString("0.0000", CultureInfo.InvariantCulture);

        internal NativeWallWindow Clone() => new NativeWallWindow { sourceUuid = sourceUuid, along = along };

        internal void Validate()
        {
            if (string.IsNullOrWhiteSpace(sourceUuid) || sourceUuid.Length > 512 || !Finite(along) || along < 0 || along > 1)
                throw new InvalidOperationException("Invalid native wall window.");
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

    [Serializable]
    internal sealed class BuildingWallRecord
    {
        public string address;
        public List<WallCell> cells = new List<WallCell>();
        public List<BuildingPart> parts = new List<BuildingPart>();
        public List<BuildingAnchorPose> anchors = new List<BuildingAnchorPose>();
        public List<NativeWallWindow> nativeWindows = new List<NativeWallWindow>();
        public List<string> removedNativeWalls = new List<string>();
        public List<int> clearedLevels = new List<int>();

        internal BuildingWallRecord Clone() => new BuildingWallRecord
        {
            address = address,
            cells = cells.Select(cell => cell.Clone()).ToList(),
            parts = parts.Select(part => part.Clone()).ToList(),
            anchors = anchors.Select(pose => pose.Clone()).ToList(),
            nativeWindows = nativeWindows.Select(window => window.Clone()).ToList(),
            removedNativeWalls = new List<string>(removedNativeWalls), clearedLevels = new List<int>(clearedLevels)
        };
    }

    [Serializable]
    internal sealed class WallEditorSaveData
    {
        internal const string ModDataKey = "insidewalleditor.structures.v1";
        internal const int MaxJsonLength = 8 * 1024 * 1024;
        public int schema = 16;
        public List<BuildingWallRecord> buildings = new List<BuildingWallRecord>();

        internal static WallEditorSaveData Read(string json)
        {
            if (json == null) return new WallEditorSaveData();
            if (json.Length == 0 || json.Length > MaxJsonLength)
                throw new InvalidOperationException("InsideWallEditor save is empty or exceeds the size limit.");
            var result = JsonConvert.DeserializeObject<WallEditorSaveData>(json, new JsonSerializerSettings
            {
                TypeNameHandling = TypeNameHandling.None,
                MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
                MissingMemberHandling = MissingMemberHandling.Error,
                MaxDepth = 16
            });
            if (result == null) throw new InvalidOperationException("Null InsideWallEditor save.");
            if (result.schema == 1)
            {
                result.schema = 2;
                foreach (var building in result.buildings ?? new List<BuildingWallRecord>())
                    if (building != null && building.nativeWindows == null) building.nativeWindows = new List<NativeWallWindow>();
            }
            if (result.schema == 2) result.schema = 3; // Existing cells retain their exact footprint and all native edit records.
            if (result.schema == 3) result.schema = 4; // Half-metre coordinates; legacy integer positions and keys stay unchanged.
            if (result.schema == 4) result.schema = 5; // Missing doorVariant defaults to the original hinged door.
            if (result.schema == 5) result.schema = 6; // Native demolition is stored separately from added cells.
            if (result.schema == 6) result.schema = 7; // Native replacement sections retain their original module identity.
            if (result.schema == 7) result.schema = 8; // Missing windowVariant preserves the previous model selection.
            if (result.schema == 8) result.schema = 9; // Missing half preserves legacy lengths and keys.
            if (result.schema == 9) result.schema = 10; // Explicit metric lengths for diagonal openings.
            if (result.schema == 10) result.schema = 11; // Optional wall variant defaults old cells to full height.
            if (result.schema == 11) result.schema = 12; // House shells and native architectural parts.
            if (result.schema == 12) result.schema = 13; // Straight stair widths and railing styles default to previous geometry.
            if (result.schema == 13) result.schema = 14; // Portable native logistics positions.
            if (result.schema == 14) result.schema = 15; // Optional cleared floor levels; old layouts keep every native slab.
            if (result.schema == 15) result.schema = 16; // Floor and floor-opening architectural parts.
            result.Validate();
            return result;
        }

        internal string Write()
        {
            Validate();
            // Invalid records must fail without being silently removed by cleanup.
            Normalize();
            string json = JsonConvert.SerializeObject(this, Formatting.None);
            if (json.Length > MaxJsonLength) throw new InvalidOperationException("InsideWallEditor save exceeds the size limit.");
            return json;
        }

        internal List<WallCell> GetCells(string address)
        {
            var record = buildings.FirstOrDefault(item => item.address == address);
            return record == null ? new List<WallCell>() : record.cells.Select(cell => cell.Clone()).ToList();
        }

        internal bool HasPlanChanges(string address)=>HasGeometryChanges(address)||GetAnchors(address).Count>0;

        internal bool HasGeometryChanges(string address)
        {
            var record = buildings.FirstOrDefault(item => item.address == address);
            return record != null && (record.clearedLevels.Count > 0 || record.parts.Count > 0 || record.cells.Count > 0 || record.nativeWindows.Count > 0 || record.removedNativeWalls.Count > 0);
        }

        internal void Replace(string address, IEnumerable<WallCell> cells)
        {
            if (string.IsNullOrWhiteSpace(address)) throw new InvalidOperationException("Missing building identity.");
            var anchors = GetAnchors(address);
            var parts = GetParts(address);
            var windows = GetNativeWindows(address);
            var removed = GetRemovedNativeWalls(address);
            var cleared = GetClearedLevels(address);
            buildings.RemoveAll(item => item.address == address);
            var copy = cells.Select(cell => cell.Clone()).OrderBy(cell => cell.Key, StringComparer.Ordinal).ToList();
            if (cleared.Count > 0 || anchors.Count > 0 || parts.Count > 0 || copy.Count > 0 || windows.Count > 0 || removed.Count > 0)
                buildings.Add(new BuildingWallRecord { address = address, anchors = anchors, parts = parts, cells = copy, nativeWindows = windows, removedNativeWalls = removed, clearedLevels = cleared });
            buildings = buildings.OrderBy(item => item.address, StringComparer.Ordinal).ToList();
        }

        internal List<BuildingAnchorPose> GetAnchors(string address)
            => buildings.FirstOrDefault(b=>b.address==address)?.anchors.Select(p=>p.Clone()).ToList()??new List<BuildingAnchorPose>();

        internal void ReplaceAnchors(string address,IEnumerable<BuildingAnchorPose> anchors)
        {
            if(string.IsNullOrWhiteSpace(address))throw new InvalidOperationException("Missing building identity.");
            var record=buildings.FirstOrDefault(b=>b.address==address);
            if(record==null){record=new BuildingWallRecord {address=address};buildings.Add(record);}
            record.anchors=anchors.Select(p=>p.Clone()).OrderBy(p=>p.kind).ToList();
        }

        internal List<BuildingPart> GetParts(string address)
            => buildings.FirstOrDefault(b => b.address == address)?.parts.Select(p => p.Clone()).ToList() ?? new List<BuildingPart>();

        internal void ReplaceParts(string address, IEnumerable<BuildingPart> parts)
        {
            if (string.IsNullOrWhiteSpace(address)) throw new InvalidOperationException("Missing building identity.");
            var record = buildings.FirstOrDefault(b => b.address == address);
            if (record == null) { record = new BuildingWallRecord { address = address }; buildings.Add(record); }
            record.parts = parts.Select(p => p.Clone()).ToList();
        }

        internal List<NativeWallWindow> GetNativeWindows(string address)
        {
            var record = buildings.FirstOrDefault(item => item.address == address);
            return record == null ? new List<NativeWallWindow>() : record.nativeWindows.Select(window => window.Clone()).ToList();
        }

        internal void ReplaceNativeWindows(string address, IEnumerable<NativeWallWindow> windows)
        {
            if (string.IsNullOrWhiteSpace(address)) throw new InvalidOperationException("Missing building identity.");
            var anchors = GetAnchors(address);
            var parts = GetParts(address);
            var cells = GetCells(address);
            var removed = GetRemovedNativeWalls(address);
            var cleared = GetClearedLevels(address);
            buildings.RemoveAll(item => item.address == address);
            var copy = windows.Select(window => window.Clone()).OrderBy(window => window.Key, StringComparer.Ordinal).ToList();
            if (cleared.Count > 0 || anchors.Count > 0 || parts.Count > 0 || cells.Count > 0 || copy.Count > 0 || removed.Count > 0)
                buildings.Add(new BuildingWallRecord { address = address, anchors = anchors, parts = parts, cells = cells, nativeWindows = copy, removedNativeWalls = removed, clearedLevels = cleared });
            buildings = buildings.OrderBy(item => item.address, StringComparer.Ordinal).ToList();
        }

        internal List<string> GetRemovedNativeWalls(string address)
            => new List<string>(buildings.FirstOrDefault(item => item.address == address)?.removedNativeWalls ?? new List<string>());

        internal List<int> GetClearedLevels(string address)
            => new List<int>(buildings.FirstOrDefault(item=>item.address==address)?.clearedLevels??new List<int>());
        internal void ReplaceClearedLevels(string address,IEnumerable<int> levels)
        {
            if(string.IsNullOrWhiteSpace(address))throw new InvalidOperationException("Missing building identity.");
            var record=buildings.FirstOrDefault(b=>b.address==address);
            if(record==null){record=new BuildingWallRecord {address=address};buildings.Add(record);}
            record.clearedLevels=levels.OrderBy(l=>l).ToList();
        }

        internal void ReplaceRemovedNativeWalls(string address, IEnumerable<string> removed)
        {
            if (string.IsNullOrWhiteSpace(address)) throw new InvalidOperationException("Missing building identity.");
            var record = buildings.FirstOrDefault(item => item.address == address);
            if (record == null) { record = new BuildingWallRecord { address = address }; buildings.Add(record); }
            record.removedNativeWalls = removed.OrderBy(id => id, StringComparer.Ordinal).ToList();
        }

        private void Normalize()
        {
            buildings.RemoveAll(item => item == null || item.cells == null || item.nativeWindows == null || item.removedNativeWalls == null
                || (item.clearedLevels.Count == 0 && item.anchors.Count == 0 && item.parts.Count == 0 && item.cells.Count == 0 && item.nativeWindows.Count == 0 && item.removedNativeWalls.Count == 0));
            foreach (var building in buildings)
            {
                building.cells = building.cells.OrderBy(cell => cell.Key, StringComparer.Ordinal).ToList();
                building.nativeWindows = building.nativeWindows.OrderBy(window => window.Key, StringComparer.Ordinal).ToList();
            }
            buildings = buildings.OrderBy(item => item.address, StringComparer.Ordinal).ToList();
        }

        private void Validate()
        {
            if (schema != 16 || buildings == null || buildings.Count > 512)
                throw new InvalidOperationException("Unsupported InsideWallEditor save schema or building count.");
            var addresses = new HashSet<string>(StringComparer.Ordinal);
            int total = 0;
            foreach (var building in buildings)
            {
                if (building == null || string.IsNullOrWhiteSpace(building.address) || building.address.Length > 512
                    || !addresses.Add(building.address) || building.cells == null || building.cells.Count > 4096
                    || building.clearedLevels == null || building.clearedLevels.Count > 9
                    || building.anchors == null || building.anchors.Count > 2
                    || building.parts == null || building.parts.Count > 8192
                    || building.nativeWindows == null || building.nativeWindows.Count > 1024 || building.removedNativeWalls == null || building.removedNativeWalls.Count > 4096)
                    throw new InvalidOperationException("Invalid or duplicate InsideWallEditor building record.");
                if(building.clearedLevels.Any(l=>l<0||l>8)||building.clearedLevels.Distinct().Count()!=building.clearedLevels.Count)
                    throw new InvalidOperationException("Invalid or duplicate cleared floor level.");
                if (building.removedNativeWalls.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 512 || id.StartsWith("insidewalleditor:", StringComparison.Ordinal))
                    || building.removedNativeWalls.Distinct(StringComparer.Ordinal).Count() != building.removedNativeWalls.Count)
                    throw new InvalidOperationException("Invalid or duplicate native wall removal.");
                var anchorKinds=new HashSet<BuildingAnchorKind>();
                foreach(var pose in building.anchors){if(pose==null||!anchorKinds.Add(pose.kind))throw new InvalidOperationException("Duplicate logistics position.");pose.Validate();}
                var partIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var part in building.parts) { if (part == null || !partIds.Add(part.id)) throw new InvalidOperationException("Invalid building part identity."); part.Validate(); }
                var floorKeys=new HashSet<string>(StringComparer.Ordinal);
                foreach(var part in building.parts.Where(p=>p.kind==BuildingPartKind.Floor||p.kind==BuildingPartKind.FloorOpening))
                    if(!floorKeys.Add(part.kind+":"+part.level+":"+part.x.ToString(CultureInfo.InvariantCulture)+":"+part.z.ToString(CultureInfo.InvariantCulture)))
                        throw new InvalidOperationException("Duplicate floor tile or opening.");
                total += building.anchors.Count + building.parts.Count + building.cells.Count + building.nativeWindows.Count + building.removedNativeWalls.Count;
                if (total > 32768) throw new InvalidOperationException("InsideWallEditor structure count exceeds the limit.");
                var keys = new HashSet<string>(StringComparer.Ordinal);
                var diagonalCells = new List<WallCell>();
                foreach (var cell in building.cells)
                {
                    if (cell == null) throw new InvalidOperationException("Null structural wall cell.");
                    cell.Validate();
                    if (cell.axis > 1) {
                        if (diagonalCells.Any(cell.Overlaps)) throw new InvalidOperationException("Overlapping diagonal wall cells.");
                        diagonalCells.Add(cell);
                    } else foreach (var key in cell.OccupiedKeys())
                            if (!keys.Add(key)) throw new InvalidOperationException("Overlapping structural wall cells.");
                }
                var windowKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var window in building.nativeWindows)
                {
                    if (window == null || !windowKeys.Add(window.Key))
                        throw new InvalidOperationException("Duplicate native wall window.");
                    window.Validate();
                }
            }
        }
    }

    internal static class WallAddress
    {
        internal static string Create(string streetName, int streetNumber)
        {
            if (string.IsNullOrWhiteSpace(streetName) || streetName.Length > 480 || streetNumber < 0 || streetNumber > 1000000)
                throw new InvalidOperationException("Invalid building address for InsideWallEditor.");
            return streetName.Trim() + "\n" + streetNumber;
        }
    }
}
