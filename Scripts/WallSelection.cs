using System;
using System.Collections.Generic;
using System.Linq;
using Helpers;
using UnityEngine;

namespace InsideWallEditor
{
    internal static class WallSelection
    {
        internal sealed class Index
        {
            internal readonly HashSet<InteriorElement> Members;
            internal readonly Dictionary<Collider,InteriorElement> Owners=new Dictionary<Collider,InteriorElement>();
            internal readonly Dictionary<InteriorElement,MeshFilter[]> Doors=new Dictionary<InteriorElement,MeshFilter[]>();
            internal readonly Dictionary<Mesh,(Vector3[] vertices,int[] indices)> Meshes=new Dictionary<Mesh,(Vector3[],int[])>();
            private readonly Dictionary<int,InteriorElement[]> _levels;
            internal Index(IEnumerable<InteriorElement> elements){
                Members=new HashSet<InteriorElement>(elements.Where(e=>e!=null));
                _levels=Members.GroupBy(NativeArchitecture.HeightLevel).ToDictionary(g=>g.Key,g=>g.ToArray());
                foreach(var e in Members){
                    foreach(var c in e.restOfColliders??Array.Empty<Collider>())if(c!=null)Owners[c]=e;
                    if(e.wallPaintingCollider!=null)Owners[e.wallPaintingCollider]=e;
                    if (!e.IsWall) continue;
                    var leaves = e.GetComponentsInChildren<DoorController>(true).Concat(new[] { e.doorController })
                        .Where(d => d != null && d.doorModel != null).Select(d => d.doorModel.GetComponent<MeshFilter>())
                        .Concat(NativeWallRemoval.LooseLeaves(e));
                    if (NativeWallRemoval.IsInteriorDoor(e))
                        leaves = leaves.Concat(e.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null
                            && f.sharedMesh.name.StartsWith("SM_Doubledoor270", StringComparison.Ordinal)));
                    Doors[e] = leaves.Where(f => f != null).Distinct().ToArray();
                }
            }
            internal InteriorElement[] AtLevel(int level)=>_levels.TryGetValue(level,out var elements)?elements:Array.Empty<InteriorElement>();
        }
        internal static bool TryPick(Ray ray, InteriorElement[] surfaces, int level,
            out InteriorElement selected, out RaycastHit selectedHit)
            =>TryPick(ray,new Index(surfaces),level,out selected,out selectedHit);

        internal static bool TryPick(Ray ray,Index index,int level,out InteriorElement selected,out RaycastHit selectedHit)
        {
            var surfaces=index.AtLevel(level);
            selected = null;
            selectedHit = default;
            float nearest = 100f;
            // Like the native painter, ignore decorative/non-surface hits instead of
            // letting the first collider prevent selection of the actual wall.
            foreach (var hit in Physics.RaycastAll(ray, nearest, LayerHelper.wallsLayerMask, QueryTriggerInteraction.Ignore))
            {
                var owner = hit.collider.GetComponentInParent<InteriorElement>();
                var paintOwner=owner!=null?owner.GetComponent<NativeWallPaintPiece>():null;
                if(paintOwner!=null)owner=paintOwner.Source;
                if (owner == null)
                    index.Owners.TryGetValue(hit.collider,out owner);
                if (!Selectable(owner, level) || hit.distance >= nearest || !index.Members.Contains(owner)) continue;
                selected = owner; selectedHit = hit; nearest = hit.distance;
            }
            // Tabletops are native floor-paint surfaces. Construction still treats
            // a click on their slab as a click on the supporting counter wall.
            foreach(var surface in surfaces){
                var slab=surface!=null?surface.GetComponent<CountertopSlabMarker>():null;
                if(slab==null||!Selectable(slab.Wall,level)||!index.Members.Contains(slab.Wall))continue;
                var collider=surface.GetComponent<Collider>();
                if(collider!=null&&collider.enabled&&collider.gameObject.activeInHierarchy&&collider.Raycast(ray,out var hit,nearest)){
                    selected=slab.Wall;selectedHit=hit;nearest=hit.distance;
                }
            }
            // Construction selects ToolName.None, which disables the native painting
            // mesh. Query its exact shape briefly, restoring its state in the same call.
            // Bounds are only a broad-phase filter, never the selected geometry.
            foreach (var wall in surfaces)
            {
                if (!Selectable(wall, level) || wall.wallPaintingCollider == null
                    || wall.wallPaintingCollider.sharedMesh == null
                    || !wall.wallPaintingCollider.gameObject.activeInHierarchy
                    || !wall.elementRenderer.bounds.IntersectRay(ray, out float entry) || entry > nearest) continue;
                var collider = wall.wallPaintingCollider;
                bool wasEnabled = collider.enabled;
                try
                {
                    collider.enabled = true;
                    if (!collider.Raycast(ray, out var hit, nearest) || hit.distance >= nearest) continue;
                    selected = wall; selectedHit = hit; nearest = hit.distance;
                }
                finally { collider.enabled = wasEnabled; }
            }
            // Some native painting colliders are missing, disabled on another node,
            // or one-sided. Query the rendered triangles from both sides in that case.
            foreach (var wall in surfaces)
            {
                if (!Selectable(wall, level) || wall == selected || wall.meshFilter?.sharedMesh == null
                    || !wall.meshFilter.sharedMesh.isReadable
                    || !wall.elementRenderer.bounds.IntersectRay(ray,out float entry)||entry>nearest) continue;
                if (!PickMesh(ray, wall.meshFilter, index, nearest, out var hit)) continue;
                selected = wall; selectedHit = hit; nearest = hit.distance;
            }
            // Vanilla door leaves need no physical collider. Their native render mesh
            // bounds provide a thin oriented pick volume, tied to the owning frame.
            foreach (var wall in surfaces)
            {
                if (!Selectable(wall, level)) continue;
                foreach (var filter in index.Doors[wall])
                {
                    if (filter == null || filter.sharedMesh == null || !filter.gameObject.activeInHierarchy) continue;
                    var localRay = new Ray(filter.transform.InverseTransformPoint(ray.origin),
                        filter.transform.InverseTransformVector(ray.direction).normalized);
                    if (!filter.sharedMesh.bounds.IntersectRay(localRay, out float distance)) continue;
                    var point = filter.transform.TransformPoint(localRay.GetPoint(distance));
                    float worldDistance = Vector3.Distance(ray.origin, point);
                    if (worldDistance >= nearest) continue;
                    nearest = worldDistance;
                    selected = wall;
                    selectedHit = new RaycastHit { distance = worldDistance, point = point };
                }
            }
            return selected != null;
        }

        private static bool PickMesh(Ray ray, MeshFilter filter, Index index, float maximumDistance, out RaycastHit hit)
        {
            hit = default;
            var mesh = filter.sharedMesh;
            var localRay = new Ray(filter.transform.InverseTransformPoint(ray.origin),
                filter.transform.InverseTransformVector(ray.direction).normalized);
            if (!mesh.bounds.IntersectRay(localRay)) return false;
            if(!index.Meshes.TryGetValue(mesh,out var data))index.Meshes[mesh]=data=(mesh.vertices,mesh.triangles);
            var vertices = data.vertices;
            var indices = data.indices;
            bool found = false;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                var a = vertices[indices[i]];
                var edge1 = vertices[indices[i + 1]] - a;
                var edge2 = vertices[indices[i + 2]] - a;
                var p = Vector3.Cross(localRay.direction, edge2);
                float determinant = Vector3.Dot(edge1, p);
                if (Mathf.Abs(determinant) < .000001f) continue;
                var t = localRay.origin - a;
                float u = Vector3.Dot(t, p) / determinant;
                if (u < 0 || u > 1) continue;
                var q = Vector3.Cross(t, edge1);
                float v = Vector3.Dot(localRay.direction, q) / determinant;
                if (v < 0 || u + v > 1) continue;
                float distance = Vector3.Dot(edge2, q) / determinant;
                if (distance < 0) continue;
                var point = filter.transform.TransformPoint(localRay.GetPoint(distance));
                float worldDistance = Vector3.Distance(ray.origin, point);
                if (worldDistance >= maximumDistance) continue;
                maximumDistance = worldDistance; found = true;
                hit = new RaycastHit { point = point, distance = worldDistance,
                    normal = filter.transform.TransformDirection(Vector3.Cross(edge1, edge2).normalized) };
            }
            return found;
        }

        private static bool Selectable(InteriorElement wall, int level)
            => wall != null && wall.IsWall && wall.gameObject.activeInHierarchy
                && wall.elementRenderer != null && wall.elementRenderer.enabled
                && NativeArchitecture.HeightLevel(wall) == level
                // Junction caps are finishing geometry, not independently editable walls.
                && !(wall.UUID?.Contains(":join:") ?? false);
    }
}
