using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;

namespace InsideWallEditor
{
    internal enum WallPieceKind { Wall = 0, Door = 1, Window = 2 }

    [Serializable]
    internal sealed class WallCell
    {
        public int x;
        public int z;
        public int axis;
        public int level;
        public float y;
        public float height = 3f;
        public WallPieceKind kind;
        public bool flip;

        [JsonIgnore]
        internal string Key => level + ":" + x + ":" + z + ":" + axis;

        internal WallCell Clone() => new WallCell
        {
            x = x, z = z, axis = axis, level = level, y = y, height = height, kind = kind, flip = flip
        };

        internal void Validate()
        {
            if (axis < 0 || axis > 1 || level < 0 || level > 8 || x < -10000 || x > 10000 || z < -10000 || z > 10000
                || !Finite(y) || !Finite(height) || y < -1000 || y > 1000 || height < 2.2f || height > 6f
                || (int)kind < 0 || (int)kind > 2)
                throw new InvalidOperationException("Invalid structural wall cell.");
        }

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
        public List<NativeWallWindow> nativeWindows = new List<NativeWallWindow>();

        internal BuildingWallRecord Clone() => new BuildingWallRecord
        {
            address = address,
            cells = cells.Select(cell => cell.Clone()).ToList(),
            nativeWindows = nativeWindows.Select(window => window.Clone()).ToList()
        };
    }

    [Serializable]
    internal sealed class WallEditorSaveData
    {
        internal const string ModDataKey = "insidewalleditor.structures.v1";
        internal const int MaxJsonLength = 8 * 1024 * 1024;
        public int schema = 2;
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
            result.Validate();
            return result;
        }

        internal string Write()
        {
            Normalize();
            Validate();
            string json = JsonConvert.SerializeObject(this, Formatting.None);
            if (json.Length > MaxJsonLength) throw new InvalidOperationException("InsideWallEditor save exceeds the size limit.");
            return json;
        }

        internal List<WallCell> GetCells(string address)
        {
            var record = buildings.FirstOrDefault(item => item.address == address);
            return record == null ? new List<WallCell>() : record.cells.Select(cell => cell.Clone()).ToList();
        }

        internal void Replace(string address, IEnumerable<WallCell> cells)
        {
            if (string.IsNullOrWhiteSpace(address)) throw new InvalidOperationException("Missing building identity.");
            var windows = GetNativeWindows(address);
            buildings.RemoveAll(item => item.address == address);
            var copy = cells.Select(cell => cell.Clone()).OrderBy(cell => cell.Key, StringComparer.Ordinal).ToList();
            if (copy.Count > 0 || windows.Count > 0)
                buildings.Add(new BuildingWallRecord { address = address, cells = copy, nativeWindows = windows });
            buildings = buildings.OrderBy(item => item.address, StringComparer.Ordinal).ToList();
        }

        internal List<NativeWallWindow> GetNativeWindows(string address)
        {
            var record = buildings.FirstOrDefault(item => item.address == address);
            return record == null ? new List<NativeWallWindow>() : record.nativeWindows.Select(window => window.Clone()).ToList();
        }

        internal void ReplaceNativeWindows(string address, IEnumerable<NativeWallWindow> windows)
        {
            if (string.IsNullOrWhiteSpace(address)) throw new InvalidOperationException("Missing building identity.");
            var cells = GetCells(address);
            buildings.RemoveAll(item => item.address == address);
            var copy = windows.Select(window => window.Clone()).OrderBy(window => window.Key, StringComparer.Ordinal).ToList();
            if (cells.Count > 0 || copy.Count > 0)
                buildings.Add(new BuildingWallRecord { address = address, cells = cells, nativeWindows = copy });
            buildings = buildings.OrderBy(item => item.address, StringComparer.Ordinal).ToList();
        }

        private void Normalize()
        {
            buildings.RemoveAll(item => item == null || item.cells == null || item.nativeWindows == null
                || (item.cells.Count == 0 && item.nativeWindows.Count == 0));
            foreach (var building in buildings)
            {
                building.cells = building.cells.OrderBy(cell => cell.Key, StringComparer.Ordinal).ToList();
                building.nativeWindows = building.nativeWindows.OrderBy(window => window.Key, StringComparer.Ordinal).ToList();
            }
            buildings = buildings.OrderBy(item => item.address, StringComparer.Ordinal).ToList();
        }

        private void Validate()
        {
            if (schema != 2 || buildings == null || buildings.Count > 512)
                throw new InvalidOperationException("Unsupported InsideWallEditor save schema or building count.");
            var addresses = new HashSet<string>(StringComparer.Ordinal);
            int total = 0;
            foreach (var building in buildings)
            {
                if (building == null || string.IsNullOrWhiteSpace(building.address) || building.address.Length > 512
                    || !addresses.Add(building.address) || building.cells == null || building.cells.Count > 4096
                    || building.nativeWindows == null || building.nativeWindows.Count > 1024)
                    throw new InvalidOperationException("Invalid or duplicate InsideWallEditor building record.");
                total += building.cells.Count + building.nativeWindows.Count;
                if (total > 32768) throw new InvalidOperationException("InsideWallEditor structure count exceeds the limit.");
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var cell in building.cells)
                {
                    if (cell == null || !keys.Add(cell.Key)) throw new InvalidOperationException("Duplicate structural wall cell.");
                    cell.Validate();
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
