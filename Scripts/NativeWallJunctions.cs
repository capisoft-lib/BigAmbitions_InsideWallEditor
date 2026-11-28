using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace InsideWallEditor
{
    // Miter the native meshes in memory. Preserve their submeshes, UVs, paint slots,
    // identities and physics; restore every original mesh before rebuilding/leaving.
    internal sealed class NativeWallJunctions : IDisposable
    {
        private sealed class Edited
        {
            internal InteriorElement Wall;
            internal Mesh Original, Copy, Painting;
        }
        private readonly Dictionary<InteriorElement, Edited> _edited = new Dictionary<InteriorElement, Edited>();

        internal NativeWallJunctions(Transform parent, InteriorElement[] added, InteriorElement[] originals, bool house = false)
        {
            try { Build(parent, added, originals, house); }
            catch { Dispose(); throw; }
        }

        private void Build(Transform parent, InteriorElement[] added, InteriorElement[] originals, bool house)
        {
            var candidates = added.Concat(originals).Where(Straight).Distinct().ToArray();
            var completed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var owner in added)
            {
                if (!Straight(owner)) continue;
                var cell = owner.GetComponentInParent<StructuralCellMarker>()?.Cell;
                if (cell == null || cell.kind == WallPieceKind.Window) continue;
                for (int end = 0; end < 2; end++)
                {
                    Vector3 point = parent.TransformPoint(cell.Start + cell.Delta * end);
                    var contacts = candidates.Where(wall => NativeArchitecture.HeightLevel(wall) == cell.level
                        && ContainsLinePoint(wall, point)).ToArray();
                    // An L has exactly two terminating arms. T/cross intersections already
                    // bury their end caps in the through-wall and must not be cut diagonally.
                    if (contacts.Length != 2) continue;
                    var other = contacts.FirstOrDefault(wall => wall != owner);
                    if (other == null || Mathf.Abs(Vector3.Dot(owner.transform.right, other.transform.right)) > .999f
                        || !TryEnd(owner, point, out bool ownerLeft) || !TryEnd(other, point, out bool otherLeft)) continue;
                    if (originals.Contains(other) && !NativeWallRemoval.CanRemove(other,house)) continue;
                    string key = string.CompareOrdinal(owner.UUID, other.UUID) < 0
                        ? owner.UUID + "|" + other.UUID : other.UUID + "|" + owner.UUID;
                    if (!completed.Add(key)) continue;
                    Vector3 intoOwner = owner.transform.right * (ownerLeft ? 1 : -1);
                    Vector3 intoOther = other.transform.right * (otherLeft ? 1 : -1);
                    // Account for different wall thicknesses: both outer edges meet
                    // at the same corner, with one shared plane through the centre.
                    float ownerWidth = owner.meshFilter.sharedMesh.bounds.size.z * Mathf.Abs(owner.transform.lossyScale.z);
                    float otherWidth = other.meshFilter.sharedMesh.bounds.size.z * Mathf.Abs(other.transform.lossyScale.z);
                    Vector3 normal = (intoOwner * ownerWidth - intoOther * otherWidth).normalized;
                    Cut(owner, point, normal, ownerLeft);
                    Cut(other, point, normal, otherLeft);
                }
            }
        }

        private static bool Straight(InteriorElement wall)
        {
            if (wall == null || !wall.IsWall || !wall.gameObject.activeInHierarchy
                || wall.meshFilter?.sharedMesh == null || !wall.meshFilter.sharedMesh.isReadable) return false;
            var b = wall.meshFilter.sharedMesh.bounds;
            return b.size.x >= .49f && b.size.z <= .4f;
        }

        internal Bounds OriginalBounds(InteriorElement wall)
            => _edited.TryGetValue(wall, out var edit) ? edit.Original.bounds : wall.meshFilter.sharedMesh.bounds;

        private bool ContainsLinePoint(InteriorElement wall, Vector3 point)
        {
            var b = OriginalBounds(wall);
            var p = wall.transform.InverseTransformPoint(point);
            return Mathf.Abs(p.z - b.center.z) <= .02f && Mathf.Abs(p.y - b.min.y) <= .06f
                && p.x >= b.min.x - .015f && p.x <= b.max.x + .015f;
        }

        private bool TryEnd(InteriorElement wall, Vector3 point, out bool left)
        {
            var b = OriginalBounds(wall);
            float x = wall.transform.InverseTransformPoint(point).x;
            left = Mathf.Abs(x - b.min.x) < Mathf.Abs(x - b.max.x);
            return Mathf.Abs(x - (left ? b.min.x : b.max.x)) <= .015f;
        }

        private void Cut(InteriorElement wall, Vector3 point, Vector3 normal, bool left)
        {
            if (!_edited.TryGetValue(wall, out var edit))
            {
                edit = new Edited { Wall = wall, Original = wall.meshFilter.sharedMesh,
                    Painting = wall.wallPaintingCollider?.sharedMesh };
                edit.Copy = UnityEngine.Object.Instantiate(edit.Original);
                edit.Copy.name = edit.Original.name; // Native geometry classification remains valid.
                _edited.Add(wall, edit);
                wall.meshFilter.sharedMesh = edit.Copy;
            }
            var vertices = edit.Copy.vertices;
            var original = edit.Original.vertices;
            float endpoint = left ? edit.Original.bounds.min.x : edit.Original.bounds.max.x;
            float divisor = Vector3.Dot(normal, wall.transform.TransformVector(Vector3.right));
            if (Mathf.Abs(divisor) < .001f) return;
            for (int i = 0; i < vertices.Length; i++)
            {
                if (Mathf.Abs(original[i].x - endpoint) > .012f) continue;
                var p = vertices[i];
                p.x -= Vector3.Dot(normal, wall.transform.TransformPoint(p) - point) / divisor;
                vertices[i] = p;
            }
            edit.Copy.vertices = vertices;
            edit.Copy.RecalculateBounds();
            // Paint raycasts must see the visible shape. Do not replace a distinct
            // custom collider with a render mesh (which could close a doorway).
            if (wall.wallPaintingCollider != null && edit.Painting == edit.Original)
                wall.wallPaintingCollider.sharedMesh = edit.Copy;
        }

        public void Dispose()
        {
            foreach (var edit in _edited.Values)
            {
                if (edit.Wall != null)
                {
                    edit.Wall.meshFilter.sharedMesh = edit.Original;
                    if (edit.Wall.wallPaintingCollider != null && edit.Wall.wallPaintingCollider.sharedMesh == edit.Copy)
                        edit.Wall.wallPaintingCollider.sharedMesh = edit.Painting;
                }
                NativeArchitecture.Destroy(edit.Copy);
            }
            _edited.Clear();
        }
    }
}
