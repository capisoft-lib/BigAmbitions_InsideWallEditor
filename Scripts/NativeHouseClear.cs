using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace InsideWallEditor
{
    internal sealed class NativeHouseClear
    {
        private sealed class Hidden
        {
            internal Renderer Renderer; internal bool Enabled, Forced;
            internal Collider[] Colliders; internal bool[] States;
        }
        private readonly InteriorElement[] _floors;
        private readonly Transform[] _buildingFloors;
        private readonly Transform _anchor;
        private readonly Transform[] _pillars;
        private readonly List<Hidden> _hidden=new List<Hidden>();
        internal NativeHouseClear(Transform anchor,IEnumerable<InteriorElement> originals)
        {
            _anchor=anchor;
            _floors=originals.Where(e=>e!=null&&e.IsFloor&&e.meshFilter?.sharedMesh!=null).ToArray();
            var multi=anchor.GetComponent<MultipleHeightsBuildingController>();
            _buildingFloors=anchor.GetComponentsInChildren<Transform>(true).Where(t=>t.name=="FirstFloor"||t.name=="SecondFloor").ToArray();
            if(_buildingFloors.Length==0)
                _buildingFloors=(multi?.GetFloorsParents()??Array.Empty<GameObject>()).Where(go=>go!=null).Select(go=>go.transform).ToArray();
            // T4/T6/T10/T11 also contain structural columns without InteriorElement.
            // Keep the scope inside the house floors, excluding pool/garden objects.
            _pillars=anchor.GetComponentsInChildren<MeshFilter>(true).Where(m=>m.sharedMesh!=null
                &&(m.sharedMesh.name.StartsWith("SM_Pillar",StringComparison.Ordinal)||m.name.StartsWith("SM_Pillar",StringComparison.Ordinal))
                &&m.GetComponentInParent<InteriorElement>()==null&&_buildingFloors.Any(p=>m.transform.IsChildOf(p)))
                .Select(m=>{
                    var root=m.transform;
                    while(root.parent!=null&&!_buildingFloors.Contains(root.parent)
                        &&root.parent.name.StartsWith("SM_Pillar",StringComparison.Ordinal))root=root.parent;
                    return root;
                }).Distinct().ToArray();
        }
        internal bool IsBuildingFloor(InteriorElement e)=>e!=null&&(_buildingFloors.Any(t=>e.transform.IsChildOf(t))
            ||e.UUID?.StartsWith("insidewalleditor:",StringComparison.Ordinal)==true&&e.UUID.Contains(":repair:"));
        internal bool IsGround(InteriorElement e)=>IsBuildingFloor(e)&&e.IsFloor&&NativeArchitecture.HeightLevel(e)==0
            &&Mathf.Abs(_anchor.InverseTransformPoint(e.meshFilter.transform.TransformPoint(e.meshFilter.sharedMesh.bounds.center)).y)<.12f;
        internal Transform[] RemovedFloors(IEnumerable<int> levels)
        {
            var cleared=new HashSet<int>(levels.Where(l=>l>0));
            return _floors.Where(e=>e!=null&&IsBuildingFloor(e)&&cleared.Contains(NativeArchitecture.HeightLevel(e))).Select(e=>e.transform).ToArray();
        }
        internal void Rebuild(IEnumerable<int> levels)
        {
            Restore();
            var cleared=new HashSet<int>(levels);
            foreach(var transform in RemovedFloors(cleared)) {
                var e=transform.GetComponent<InteriorElement>();var renderer=e.elementRenderer;
                if(renderer==null)continue;
                var colliders=e.GetComponentsInChildren<Collider>(true);
                _hidden.Add(new Hidden {Renderer=renderer,Enabled=renderer.enabled,Forced=renderer.forceRenderingOff,
                    Colliders=colliders,States=colliders.Select(c=>c.enabled).ToArray()});
            }
            var multi=_anchor.GetComponent<MultipleHeightsBuildingController>();
            foreach(var pillar in _pillars) {
                var renderers=pillar.GetComponentsInChildren<Renderer>(true);
                if(renderers.Length==0)continue;
                int level=multi!=null&&renderers[0].bounds.center.y>=multi.heightToShowSecondFloor?1:0;
                if(!cleared.Contains(level))continue;
                var colliders=pillar.GetComponentsInChildren<Collider>(true);
                for(int i=0;i<renderers.Length;i++) {
                    var owned=i==0?colliders:Array.Empty<Collider>();var renderer=renderers[i];
                    _hidden.Add(new Hidden {Renderer=renderer,Enabled=renderer.enabled,Forced=renderer.forceRenderingOff,
                        Colliders=owned,States=owned.Select(c=>c.enabled).ToArray()});
                }
            }
            KeepHidden();
        }
        internal void KeepHidden()
        {
            foreach(var hidden in _hidden){if(hidden.Renderer!=null){hidden.Renderer.enabled=false;hidden.Renderer.forceRenderingOff=true;}
                foreach(var collider in hidden.Colliders)if(collider!=null)collider.enabled=false;}
        }
        internal void Restore()
        {
            foreach(var hidden in _hidden){if(hidden.Renderer!=null){hidden.Renderer.enabled=hidden.Enabled;hidden.Renderer.forceRenderingOff=hidden.Forced;}
                for(int i=0;i<hidden.Colliders.Length;i++)if(hidden.Colliders[i]!=null)hidden.Colliders[i].enabled=hidden.States[i];}
            _hidden.Clear();
        }
    }
}
