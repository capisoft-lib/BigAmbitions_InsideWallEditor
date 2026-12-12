using System;
using System.Collections.Generic;
using BigAmbitions.InteriorDesigner.InteriorElements;

namespace InsideWallEditor
{
    // Keep the UUID independently of the Unity object: it becomes fake-null
    // after scene destruction, while the native global cache can still hold it.
    internal sealed class DynamicSurfaceRegistry
    {
        private readonly Dictionary<string,InteriorElement> _owned=new Dictionary<string,InteriorElement>(StringComparer.Ordinal);
        internal void Register(InteriorElement element)
        {
            if(element==null||string.IsNullOrEmpty(element.UUID))throw new InvalidOperationException("Missing dynamic surface identity.");
            RegisterInGame(element);
            _owned[element.UUID]=element;
        }

        // The game repopulates its cache from active objects when loading a villa,
        // which excludes added surfaces on floors currently hidden from view.
        internal void RestoreForDesigner()
        {
            if (_owned.Count == 0) return;
            foreach (var element in _owned.Values)
                if (element != null) RegisterInGame(element);
            NativePaintBaseline.Register(_owned.Values);
        }

        private static void RegisterInGame(InteriorElement element)
        {
            var cache=InteriorElementsHelper.InteriorElementsCache;
            if(cache.TryGetValue(element.UUID,out var previous)&&previous!=null&&!ReferenceEquals(previous,element))
                throw new InvalidOperationException("Duplicate live dynamic interior surface id: "+element.UUID);
            cache[element.UUID]=element;
        }
        internal void Clear()
        {
            var cache=InteriorElementsHelper.InteriorElementsCache;
            foreach(var pair in _owned)
                if(cache.TryGetValue(pair.Key,out var current)&&ReferenceEquals(current,pair.Value))cache.Remove(pair.Key);
            _owned.Clear();
        }
    }
}
