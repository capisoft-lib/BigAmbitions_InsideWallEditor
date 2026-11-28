using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace InsideWallEditor
{
    // Portable geometry only: never export the player's addresses or other buildings.
    internal sealed class BlueprintStructurePayload
    {
        internal const string JsonField = "InsideWallEditor";
        internal const string PortableToken = "blueprint";
        public int schema = 12;
        public string buildingSize;
        public int buildingVersion;
        public BuildingWallRecord structure;
        [JsonIgnore] internal bool CollectedLocally;

        internal static BlueprintStructurePayload Capture(WallEditorSaveData data, string address,
            string sourceToken, BusinessLayoutSet layout)
        {
            var result = new BlueprintStructurePayload
            {
                CollectedLocally = true,
                buildingSize = layout.BuildingSize,
                buildingVersion = layout.BuildingVersion,
                structure = new BuildingWallRecord
                {
                    address = PortableToken, cells = data.GetCells(address), parts = data.GetParts(address), anchors = data.GetAnchors(address),
                    nativeWindows = data.GetNativeWindows(address), removedNativeWalls = data.GetRemovedNativeWalls(address), clearedLevels = data.GetClearedLevels(address)
                }
            };
            result.Validate(layout);
            layout.interiorDesigns = RemapPaint(layout.interiorDesigns, sourceToken, PortableToken);
            if (layout.requiredModIds == null) layout.requiredModIds = new List<string>();
            if (!layout.requiredModIds.Contains("InsideWallEditor")) layout.requiredModIds.Add("InsideWallEditor");
            return result;
        }

        internal void Validate(BusinessLayoutSet layout)
        {
            if ((schema < 1 || schema > 12) || structure == null || structure.address != PortableToken
                || string.IsNullOrWhiteSpace(buildingSize) || buildingSize != layout.BuildingSize
                || buildingVersion != layout.BuildingVersion)
                throw new InvalidOperationException("Unsupported or mismatched InsideWallEditor blueprint.");
            // Use the exact same bounded geometry/UUID validator as city saves.
            var check = new WallEditorSaveData { buildings = new List<BuildingWallRecord> { structure } };
            WallEditorSaveData.Read(JsonConvert.SerializeObject(check));
        }

        internal void ApplyTo(WallEditorSaveData data, string address)
        {
            data.Replace(address, structure.cells);
            data.ReplaceParts(address, structure.parts);
            data.ReplaceAnchors(address, structure.anchors);
            data.ReplaceNativeWindows(address, structure.nativeWindows);
            data.ReplaceRemovedNativeWalls(address, structure.removedNativeWalls);
            data.ReplaceClearedLevels(address, structure.clearedLevels);
        }

        internal static List<SerializedInteriorDesign> RemapPaint(List<SerializedInteriorDesign> paints,
            string sourceToken, string targetToken)
        {
            string prefix = "insidewalleditor:" + sourceToken + ":";
            return paints?.Select(paint => paint == null ? null : new SerializedInteriorDesign
            {
                UUID = paint.UUID != null && paint.UUID.StartsWith(prefix, StringComparison.Ordinal)
                    ? "insidewalleditor:" + targetToken + ":" + paint.UUID.Substring(prefix.Length) : paint.UUID,
                materials = paint.materials?.ToArray()
            }).ToList();
        }

        internal BusinessLayoutSet ForDestination(BusinessLayoutSet source, string address)
            => new BusinessLayoutSet
            {
                Items = source.Items, BusinessType = source.BusinessType, BuildingSize = source.BuildingSize,
                BuildingVersion = source.BuildingVersion, LayoutName = source.LayoutName, buildNumber = source.buildNumber,
                requiredModIds = source.requiredModIds?.ToList(),
                interiorDesigns = RemapPaint(source.interiorDesigns, PortableToken, WallEditorRuntime.HashAddress(address))
            };
    }
}
