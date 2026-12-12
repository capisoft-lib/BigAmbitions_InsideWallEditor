using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace InsideWallEditor
{
    // One non-interactive mesh per editor, reused as the pointer moves. No
    // physics bodies, paint surfaces, saved geometry or per-tile scene objects.
    internal sealed class AccessDrawing
    {
        private readonly GameObject _root;
        private readonly Mesh _mesh;
        private readonly List<Vector3> _points = new List<Vector3>();
        private readonly List<int> _route = new List<int>(), _blocked = new List<int>();

        internal AccessDrawing(Transform parent, Material path, Material warning)
        {
            _root = new GameObject("InsideWallEditor routes");
            _root.transform.SetParent(parent,false);
            _root.layer = LayerMask.NameToLayer("Ignore Raycast");
            _mesh = new Mesh {name="Construction access markers", indexFormat=IndexFormat.UInt32};
            _mesh.MarkDynamic();
            _root.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var renderer = _root.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = new[] {path,warning};
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        private void Stroke(Vector3 a,Vector3 b,float width,List<int> indices)
        {
            Vector3 side = Vector3.Cross(Vector3.up,b-a).normalized * (width*.5f);
            int i = _points.Count;
            _points.Add(a-side); _points.Add(b-side); _points.Add(b+side); _points.Add(a+side);
            indices.Add(i); indices.Add(i+1); indices.Add(i+2);
            indices.Add(i); indices.Add(i+2); indices.Add(i+3);
        }

        internal void Draw(InteriorAccessMap map,int start,bool all)
        {
            _points.Clear(); _route.Clear(); _blocked.Clear();
            var x = Vector3.right*.13f; var z = Vector3.forward*.13f;
            for (int i=0;i<map.Count;i++)
            {
                if (map.Tiles[i]==0) continue;
                var p = map.SurfacePoint(i) + Vector3.up*.067f;
                if (map.Routes[i]==InteriorAccessMap.Unreachable && (all || map.Original[i]>=0))
                    Stroke(p-x-z,p+x+z,.065f,_blocked);
                else if (all && map.Tiles[i]==2)
                {
                    Stroke(p-x-z,p+x+z,.07f,_blocked);
                    Stroke(p-x+z,p+x-z,.07f,_blocked);
                }
                else if (all && map.IsExit(i) && map.Routes[i]>=0)
                {
                    Stroke(p-x-z,p+x-z,.075f,_route); Stroke(p-x+z,p+x+z,.075f,_route);
                    Stroke(p-x-z,p-x+z,.075f,_route); Stroke(p+x-z,p+x+z,.075f,_route);
                }
            }
            int next = start;
            for (int count=0; next>=0 && count<map.Count; ++count)
            {
                int previous = next;
                next = map.Routes[previous];
                if (next < 0 || next == previous) break;
                Vector3 p = map.SurfacePoint(previous)+Vector3.up*.08f;
                Vector3 delta = map.SurfacePoint(next) - map.SurfacePoint(previous);
                Vector3 d = delta.normalized*.12f;
                Vector3 side = Vector3.Cross(Vector3.up,d);
                int steps = Mathf.Max(1,Mathf.RoundToInt(delta.magnitude*2));
                for (int n=0;n<steps;n++)
                {
                    Vector3 middle = p+delta*((float)n/steps);
                    Stroke(middle-d+side,middle+d,.072f,_route);
                    Stroke(middle-d-side,middle+d,.072f,_route);
                }
            }
            _mesh.Clear();
            _mesh.SetVertices(_points);
            _mesh.subMeshCount=2;
            _mesh.SetTriangles(_route,0,false); _mesh.SetTriangles(_blocked,1,false);
            _mesh.RecalculateBounds();
            _root.SetActive(_points.Count!=0);
        }
        internal void Hide() { if (_root!=null) _root.SetActive(false); }
        internal void Dispose()
        {
            Hide();
            NativeArchitecture.Destroy(_mesh);
            NativeArchitecture.Destroy(_root);
        }
    }
}
