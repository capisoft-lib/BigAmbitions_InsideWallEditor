using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace InsideWallEditor
{
    // Native house LODs and roof planes are independent ShadowsOnly renderers.
    // Their original silhouette must not survive removal of the real geometry.
    internal sealed class NativeHouseShadows
    {
        private sealed class Entry {internal Renderer Renderer;internal bool Forced;internal bool Roof;internal int Level;}
        private readonly Entry[] _entries;
        internal int HiddenCount {get;private set;}
        internal NativeHouseShadows(Transform anchor,InteriorElement[] originals)
        {
            var tops=originals.Where(e=>e!=null&&e.IsWall&&e.meshFilter?.sharedMesh!=null)
                .GroupBy(NativeArchitecture.HeightLevel).Select(g=>new {Level=g.Key,
                    Height=g.Select(e=>anchor.InverseTransformPoint(e.transform.TransformPoint(new Vector3(0,e.meshFilter.sharedMesh.bounds.max.y,0))).y)
                        .GroupBy(y=>Mathf.Round(y*100)/100).OrderByDescending(v=>v.Count()).First().Key}).ToArray();
            _entries=anchor.GetComponentsInChildren<Renderer>(true).Where(r=>r.shadowCastingMode==ShadowCastingMode.ShadowsOnly
                &&r.GetComponentInParent<InteriorElement>()==null).Select(r=>{
                    bool roof=r.GetComponentsInParent<Transform>(true).Any(t=>t.name.StartsWith("Roof",StringComparison.OrdinalIgnoreCase));
                    var mesh=r.GetComponent<MeshFilter>()?.sharedMesh;
                    bool lod=mesh!=null&&(mesh.name.IndexOf("_LOD",StringComparison.OrdinalIgnoreCase)>=0||r.name.IndexOf("_LOD",StringComparison.OrdinalIgnoreCase)>=0);
                    if(!roof&&!lod)return null;
                    float y=anchor.InverseTransformPoint(new Vector3(r.bounds.center.x,r.bounds.min.y,r.bounds.center.z)).y;
                    int level=tops.OrderBy(t=>Mathf.Abs(t.Height-y)).Select(t=>t.Level).DefaultIfEmpty(0).First();
                    return new Entry {Renderer=r,Forced=r.forceRenderingOff,Roof=roof,Level=level};
                }).Where(e=>e!=null).ToArray();
        }
        internal void Rebuild(bool changed,Func<int,bool> hasWalls)
        {
            HiddenCount=0;
            foreach(var entry in _entries)if(entry.Renderer!=null) {
                bool hide=changed&&(!entry.Roof||!hasWalls(entry.Level));
                entry.Renderer.forceRenderingOff=entry.Forced||hide;if(hide)HiddenCount++;
            }
        }
        internal void Restore(){foreach(var entry in _entries)if(entry.Renderer!=null)entry.Renderer.forceRenderingOff=entry.Forced;HiddenCount=0;}
    }
}
