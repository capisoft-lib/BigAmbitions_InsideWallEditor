using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BigAmbitions.InteriorDesigner.Tools;

namespace InsideWallEditor
{
    // Vanilla captures this dictionary when the designer opens. Construction can add
    // surfaces afterwards: append only missing entries, preserving session prices.
    internal static class NativePaintBaseline
    {
        private static readonly FieldInfo Originals = typeof(InteriorElementTool).GetField(
            "OriginalInteriorElementsData", BindingFlags.Static | BindingFlags.NonPublic);

        internal static void Register(IEnumerable<InteriorElement> elements)
        {
            if (Originals == null) throw new MissingFieldException("InteriorElementTool.OriginalInteriorElementsData");
            var dictionary = (IDictionary)Originals.GetValue(null);
            var recordType = Originals.FieldType.GetGenericArguments()[1];
            var slotsField = recordType.GetField("materialIndicesData");
            var slotType = slotsField.FieldType.GetElementType();
            foreach (var element in elements)
            {
                if (element == null || dictionary.Contains(element.UUID)) continue;
                var floor=element.GetComponent<NativeFloorPiece>();
                if(floor!=null&&dictionary.Contains(floor.SourceUuid)) {dictionary.Add(element.UUID,dictionary[floor.SourceUuid]);continue;}
                var wall=element.GetComponent<NativeWallPaintPiece>();
                if(wall?.Source!=null&&dictionary.Contains(wall.Source.UUID)){dictionary.Add(element.UUID,dictionary[wall.Source.UUID]);continue;}
                var materials = element.materialData.Where(data => data?.preset != null).ToArray();
                var slots = Array.CreateInstance(slotType, materials.Length);
                for (int i = 0; i < materials.Length; i++)
                {
                    var slot = Activator.CreateInstance(slotType);
                    slotType.GetField("materialIndex").SetValue(slot, materials[i].materialIndex);
                    slotType.GetField("presetId").SetValue(slot, materials[i].preset.uuid);
                    slotType.GetField("colorIndex").SetValue(slot, materials[i].colorIndex);
                    slots.SetValue(slot, i);
                }
                var record = Activator.CreateInstance(recordType);
                slotsField.SetValue(record, slots);
                dictionary.Add(element.UUID, record);
            }
        }
    }
}
