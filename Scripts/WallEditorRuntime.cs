using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BAModAPI;
using BigAmbitions.InputSystem;
using BigAmbitions.InteriorDesigner;
using BigAmbitions.InteriorDesigner.InteriorElements;
using Buildings.Indoors.InteriorDesign;
using CameraControllers;
using Helpers;
using UI;
using UI.InteriorDesigner;
using UI.Notification;
using UnityEngine;
using UnityEngine.EventSystems;

namespace InsideWallEditor
{
    public sealed class WallEditorRuntime : MonoBehaviour
    {
        private enum WallPlacementFailure { None, OutsideInterior, MissingFloor, Blocked, TooLong }

        internal static WallEditorRuntime Current { get; private set; }
        private IModLogger _logger;
        private WallEditorSaveData _data;
        private bool _disposed;
        private bool _locked;
        private Transform _anchor;
        private string _address;
        private string _addressToken;
        private GameObject _structureRoot;
        private readonly List<InteriorElement> _elements = new List<InteriorElement>();
        private readonly List<NativeWallCutState> _nativeWallCuts = new List<NativeWallCutState>();
        private InteriorElement _wallTemplate;
        private InteriorDesignerUI _designer;
        private WallEditorUi _ui;
        private WallEditorMode _mode;
        private bool _dragging;
        private Vector3 _dragStart;
        private Vector3 _dragEnd;
        private float _dragHeight;
        private int _dragLevel;
        private GameObject _previewRoot;
        private GameObject _startHintRoot;
        private readonly List<WallCell> _previewCells = new List<WallCell>();
        private bool _previewValid;
        private Material _doorMaterial;
        private Material _glassMaterial;
        private Material _previewGood;
        private Material _previewBad;
        private PlacementCam _suspendedPlacementCamera;
        private bool _suspendedPlacementCameraWasEnabled;

        internal void Initialize(IModLogger logger)
        {
            if (Current != null) throw new InvalidOperationException("InsideWallEditor is already loaded.");
            Current = this;
            _logger = logger;
            try
            {
                string raw = null;
                SaveGameManager.Current?.modData?.TryGetValue(WallEditorSaveData.ModDataKey, out raw);
                try { _data = WallEditorSaveData.Read(raw); }
                catch (Exception exception) { _data = new WallEditorSaveData(); _locked = true; Report(exception); }
                InteriorDesignerUI.onOpenInteriorDesigner += OnEditorOpen;
                InteriorDesignerUI.onCloseInteriorDesigner += OnEditorClose;
                GlobalEvents.onSaveGame += SavePersistent;
                GlobalEvents.onExitBuilding += OnExitBuilding;
                _logger.Info("[InsideWallEditor] 0.2.2 preview loaded: larger vanilla-styled construction panel.");
            }
            catch { Dispose(); throw; }
        }

        private void Update()
        {
            if (_disposed) return;
            RefreshBuilding();
            SyncNativeWallVisibility();
            if (_mode == WallEditorMode.None || !InteriorDesignerUI.IsOpen) return;
            if (InteriorDesignerController.CurrentToolName != ToolName.None)
            {
                // The native tool has already selected its own cursor/restrictions. Keep them intact.
                Deactivate(true);
                return;
            }
            if (_locked || _anchor == null || _designer == null) return;
            if (InputActionHelper.WasRightClickPressedThisFrame())
            {
                CancelDrag();
                _ui?.SetStatus(WallEditorText.Hint(_mode));
                return;
            }
            try { ProcessInput(); }
            catch (Exception exception)
            {
                CancelDrag();
                Report(exception);
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_runtime_error",
                    "Wall construction stopped after an unexpected error. See Player.log."), true);
            }
        }

        private void RefreshBuilding()
        {
            if (!BuildingManager.IsInsideBuilding || !InstanceBehavior<BuildingManager>.IsInitialized)
            {
                if (_anchor != null) DetachBuilding();
                return;
            }
            var manager = InstanceBehavior<BuildingManager>.Instance;
            if (manager.currentBuildingVersion == null || manager.buildingRegistration == null || !manager.buildingRegistration.HasValidAddress)
                return;
            string address;
            try { address = WallAddress.Create(manager.buildingRegistration.StreetName, manager.buildingRegistration.StreetNumber); }
            catch { return; }
            if (_anchor == manager.currentBuildingVersion && _address == address) return;
            DetachBuilding();
            AttachBuilding(manager.currentBuildingVersion, address);
        }

        private void AttachBuilding(Transform anchor, string address)
        {
            _anchor = anchor;
            _address = address;
            _addressToken = HashAddress(address);
            try
            {
                InteriorElementsHelper.Init();
                _wallTemplate = anchor.GetComponentsInChildren<InteriorElement>(true)
                    .FirstOrDefault(element => element.IsWall && element.materialData != null
                        && element.materialData.Any(data => data?.preset != null && data.preset.material != null));
                if (_wallTemplate == null)
                {
                    _ui?.SetStatus(WallEditorText.Get("insidewalleditor_no_surface", "No compatible native wall material was found in this interior."), true);
                    return;
                }
                CreateMaterials(_wallTemplate.materialData.First(data => data?.preset?.material != null).preset.material);
                RebuildStructures();
            }
            catch (Exception exception)
            {
                Report(exception);
                DetachBuilding();
            }
        }

        private void DetachBuilding()
        {
            CancelDrag();
            if (_elements.Count > 0 && InstanceBehavior<BuildingManager>.IsInitialized)
            {
                try { InstanceBehavior<BuildingManager>.Instance.SerializeInteriorDesign(); }
                catch (Exception exception) { Report(exception); }
            }
            RestoreNativeWalls();
            RemoveRegisteredElements();
            SafeDestroy(_structureRoot);
            _structureRoot = null;
            SafeDestroy(_startHintRoot);
            _startHintRoot = null;
            DestroyMaterial(ref _doorMaterial);
            DestroyMaterial(ref _glassMaterial);
            DestroyMaterial(ref _previewGood);
            DestroyMaterial(ref _previewBad);
            _wallTemplate = null;
            _anchor = null;
            _address = null;
            _addressToken = null;
        }

        internal void Activate(WallEditorMode mode)
        {
            if (_disposed || _locked)
            {
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_save_error", "Inside Wall Editor locked its data after a save validation error."), true);
                return;
            }
            RefreshBuilding();
            if (_anchor == null || _wallTemplate == null)
            {
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_no_surface", "No compatible native wall material was found in this interior."), true);
                return;
            }
            if (_designer == null) _designer = InstanceBehavior<UIs>.Instance?.interiorDesignerUI;
            if (_designer == null) return;
            CancelDrag();
            if (_mode == WallEditorMode.None) _designer.ToggleTool(ToolName.None);
            _mode = mode;
            _ui?.Show(mode);
            _ui?.SetMode(mode);
            _ui?.SetStatus(WallEditorText.Ready);
        }

        internal void DeactivateToHand()
        {
            Deactivate(false);
            if (InteriorDesignerUI.IsOpen && _designer != null) _designer.ToggleTool(ToolName.Hand);
        }

        private void Deactivate(bool editorClosing)
        {
            CancelDrag();
            _mode = WallEditorMode.None;
            _ui?.Hide();
            if (!editorClosing) MouseController.Reset();
        }

        private void OnEditorOpen()
        {
            try
            {
                _designer = InstanceBehavior<UIs>.Instance?.interiorDesignerUI;
                if (_designer != null && _ui == null) _ui = WallEditorUi.Create(this, _designer);
                _ui?.Hide();
                RefreshBuilding();
            }
            catch (Exception exception) { Report(exception); }
        }

        private void OnEditorClose()
        {
            Deactivate(true);
            SavePersistent();
        }

        private void OnExitBuilding(Address unused)
        {
            Deactivate(true);
            DetachBuilding();
        }

        private void ProcessInput()
        {
            bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            if (_mode == WallEditorMode.Wall)
            {
                if (!_dragging)
                {
                    if (!overUi && TryFloorPoint(out var hoverPoint, out var hoverHeight, out _))
                        ShowStartHint(hoverPoint, hoverHeight);
                    else
                        HideStartHint();
                }
                if (PlayerAction.Click.Pressed() && !overUi)
                {
                    // PlacementCam consumes the same raw left-drag and resets PlayerAction.Click after panning.
                    // Suspend it before the pointer moves so the wall gesture remains owned by this tool.
                    SuspendPlacementCamera();
                    if (TryFloorPoint(out var local, out var height, out var level))
                    {
                        _dragging = true;
                        _dragStart = _dragEnd = local;
                        _dragHeight = height;
                        _dragLevel = level;
                        ShowStartHint(local, height);
                        RefreshPreview();
                    }
                }
                if (_dragging && TryFloorPoint(out var current, out _, out _))
                {
                    if ((current - _dragEnd).sqrMagnitude > .01f)
                    {
                        _dragEnd = current;
                        RefreshPreview();
                    }
                }
                if (PlayerAction.Click.Released())
                {
                    if (_dragging) CommitPreview();
                    else RestorePlacementCamera();
                }
                return;
            }
            if (PlayerAction.Click.Pressed() && !overUi) ModifyClickedCell();
        }

        private bool TryFloorPoint(out Vector3 local, out float height, out int level)
        {
            local = default;
            height = 3f;
            level = 0;
            var camera = Camera.main;
            if (camera == null || _anchor == null) return false;
            var ray = camera.ScreenPointToRay(InputActionHelper.GetCursorPosition());
            if (!Physics.Raycast(ray, out var hit, 100f, LayerHelper.groundLayerMask, QueryTriggerInteraction.Ignore)) return false;
            local = _anchor.InverseTransformPoint(hit.point);
            local.x = Mathf.Round(local.x);
            local.z = Mathf.Round(local.z);
            local.y = Mathf.Round(local.y * 100f) / 100f;
            var multi = InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController;
            level = Mathf.Max(0, multi == null ? 0 : multi.currentHeightIndex);
            height = ResolveWallHeight(hit.point.y);
            return true;
        }

        private float ResolveWallHeight(float floorWorldY)
        {
            if (_anchor == null) return 3f;
            float best = 0;
            foreach (var element in _anchor.GetComponentsInChildren<InteriorElement>(true))
            {
                if (!element.IsWall || element.UUID.StartsWith("insidewalleditor:", StringComparison.Ordinal)) continue;
                var renderer = element.elementRenderer;
                if (renderer == null) continue;
                var bounds = renderer.bounds;
                if (bounds.min.y <= floorWorldY + .25f && bounds.max.y >= floorWorldY + 2.2f)
                    best = Mathf.Max(best, bounds.size.y);
            }
            return Mathf.Clamp(best > 2.2f ? best : 3f, 2.2f, 4.5f);
        }

        private void RefreshPreview()
        {
            SafeDestroy(_previewRoot);
            _previewRoot = null;
            _previewCells.Clear();
            if (!_dragging || _anchor == null) return;
            _previewCells.AddRange(BuildPath(_dragStart, _dragEnd, _dragHeight, _dragLevel));
            if (_previewCells.Count == 0) return;
            _previewValid = _previewCells.Count <= 64 && _previewCells.All(CanPlaceWall);
            _previewRoot = new GameObject("InsideWallEditor preview");
            _previewRoot.transform.SetParent(_anchor, false);
            foreach (var cell in _previewCells)
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = "Wall preview";
                cube.transform.SetParent(_previewRoot.transform, false);
                cube.transform.localPosition = CellCenter(cell);
                cube.transform.localRotation = Quaternion.Euler(0, cell.axis == 0 ? 0 : 90, 0);
                cube.transform.localScale = new Vector3(1, cell.height, WallGeometry.Thickness);
                cube.layer = LayerHelper.IgnoreRaycastLayerIndex;
                cube.GetComponent<Renderer>().sharedMaterial = _previewValid ? _previewGood : _previewBad;
                SafeDestroy(cube.GetComponent<Collider>());
            }
        }

        internal static List<WallCell> BuildPath(Vector3 start, Vector3 end, float height, int level)
        {
            var cells = new List<WallCell>();
            int sx = Mathf.RoundToInt(start.x), sz = Mathf.RoundToInt(start.z);
            int ex = Mathf.RoundToInt(end.x), ez = Mathf.RoundToInt(end.z);
            bool horizontal = Mathf.Abs(ex - sx) >= Mathf.Abs(ez - sz);
            if (horizontal)
            {
                int fixedZ = sz;
                int min = Math.Min(sx, ex), max = Math.Max(sx, ex);
                for (int x = min; x < max && cells.Count < 65; x++) cells.Add(new WallCell
                    { x = x, z = fixedZ, axis = 0, level = level, y = start.y, height = height, kind = WallPieceKind.Wall });
            }
            else
            {
                int fixedX = sx;
                int min = Math.Min(sz, ez), max = Math.Max(sz, ez);
                for (int z = min; z < max && cells.Count < 65; z++) cells.Add(new WallCell
                    { x = fixedX, z = z, axis = 1, level = level, y = start.y, height = height, kind = WallPieceKind.Wall });
            }
            return cells;
        }

        private void CommitPreview()
        {
            if (_previewCells.Count == 0)
            {
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_empty", "Drag across at least one grid cell."), true);
                CancelDrag();
                return;
            }
            if (!_previewValid)
            {
                WallCell rejected = null;
                WallPlacementFailure failure = _previewCells.Count > 64 ? WallPlacementFailure.TooLong : WallPlacementFailure.None;
                if (failure == WallPlacementFailure.None)
                {
                    foreach (var cell in _previewCells)
                    {
                        failure = GetPlacementFailure(cell);
                        if (failure != WallPlacementFailure.None) { rejected = cell; break; }
                    }
                }
                _ui?.SetStatus(PlacementFailureText(failure), true);
                _logger?.Info("[InsideWallEditor] wall placement rejected token=" + _addressToken
                    + " cell=" + (rejected == null ? "n/a" : rejected.Key) + " reason=" + failure);
                CancelDrag();
                return;
            }
            var before = _data.GetCells(_address);
            var keys = new HashSet<string>(before.Select(cell => cell.Key), StringComparer.Ordinal);
            var added = _previewCells.Where(cell => keys.Add(cell.Key)).Select(cell => cell.Clone()).ToList();
            if (added.Count == 0)
            {
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_existing", "Every selected cell already contains a wall."), true);
                CancelDrag();
                return;
            }
            var after = before.Concat(added).ToList();
            CancelDrag();
            _designer.ExecuteRevertibleAction(new WallEditorAction(this, _address, before, after));
            _logger?.Info("[InsideWallEditor] wall placement committed token=" + _addressToken + " cells=" + added.Count);
            _ui?.SetStatus(WallEditorText.Ready);
        }

        private void ModifyClickedCell()
        {
            var camera = Camera.main;
            if (camera == null) return;
            var ray = camera.ScreenPointToRay(InputActionHelper.GetCursorPosition());
            if (!Physics.Raycast(ray, out var hit, 100f, LayerHelper.wallsLayerMask, QueryTriggerInteraction.Ignore))
            {
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_select_wall",
                    "Select a wall, or select the glass to remove a native window."), true);
                return;
            }
            var nativeWindow = hit.collider.GetComponentInParent<NativeWindowMarker>();
            if (nativeWindow != null && _mode == WallEditorMode.Demolish)
            {
                RemoveNativeWindow(nativeWindow.WindowKey);
                return;
            }
            var marker = hit.collider.GetComponentInParent<StructuralCellMarker>();
            if (marker != null)
            {
                ModifyStructuralCell(marker);
                return;
            }
            if (_mode == WallEditorMode.Window)
            {
                var sourceMarker = hit.collider.GetComponentInParent<NativeWallSourceMarker>();
                var sourceElement = hit.collider.GetComponentInParent<InteriorElement>();
                string sourceUuid = sourceMarker?.SourceUuid ?? sourceElement?.UUID;
                AddNativeWindow(sourceUuid, hit.point);
                return;
            }
            if (_mode == WallEditorMode.Demolish)
            {
                var sourceMarker = hit.collider.GetComponentInParent<NativeWallSourceMarker>();
                if (sourceMarker != null && RemoveNativeWindowAt(sourceMarker.SourceUuid, hit.point)) return;
                if (sourceMarker != null || hit.collider.GetComponentInParent<InteriorElement>()?.IsWall == true)
                {
                    _ui?.SetStatus(WallEditorText.Get("insidewalleditor_native_wall_protected",
                        "Native and exterior building walls cannot be demolished."), true);
                    return;
                }
            }
            _ui?.SetStatus(WallEditorText.Get("insidewalleditor_select_mod_wall",
                "Doors and demolition apply to structures created by Inside Wall Editor."), true);
        }

        private void ModifyStructuralCell(StructuralCellMarker marker)
        {
            var before = _data.GetCells(_address);
            var selected = before.FirstOrDefault(cell => cell.Key == marker.CellKey);
            if (selected == null) return;
            if (HasMountedItem(selected))
            {
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_wall_item_blocked", "Remove wall-mounted items before changing this section."), true);
                return;
            }
            List<WallCell> after;
            if (_mode == WallEditorMode.Demolish)
            {
                if (selected.kind != WallPieceKind.Wall && HasFurnitureInOpening(selected))
                {
                    _ui?.SetStatus(WallEditorText.Get("insidewalleditor_furniture_blocked", "Move furniture away from this opening first."), true);
                    return;
                }
                after = BuildDemolitionState(before, selected.Key);
            }
            else
            {
                after = before.Select(cell => cell.Clone()).ToList();
                var target = after.First(cell => cell.Key == selected.Key);
                if (HasFurnitureInOpening(selected))
                {
                    _ui?.SetStatus(WallEditorText.Get("insidewalleditor_furniture_blocked", "Move furniture away from this opening first."), true);
                    return;
                }
                var requested = _mode == WallEditorMode.Door ? WallPieceKind.Door : WallPieceKind.Window;
                if (target.kind == requested)
                {
                    _ui?.SetStatus(WallEditorText.Ready);
                    return;
                }
                target.kind = requested;
                target.flip = false;
            }
            _designer.ExecuteRevertibleAction(new WallEditorAction(this, _address, before, after));
            _ui?.SetStatus(WallEditorText.Ready);
        }

        internal static List<WallCell> BuildDemolitionState(IEnumerable<WallCell> cells, string cellKey)
        {
            var after = cells?.Where(cell => cell != null).Select(cell => cell.Clone()).ToList()
                ?? throw new ArgumentNullException(nameof(cells));
            var target = after.FirstOrDefault(cell => cell.Key == cellKey);
            if (target == null) return after;
            if (target.kind == WallPieceKind.Wall) after.Remove(target);
            else
            {
                target.kind = WallPieceKind.Wall;
                target.flip = false;
            }
            return after;
        }

        private void AddNativeWindow(string sourceUuid, Vector3 hitPoint)
        {
            var source = string.IsNullOrWhiteSpace(sourceUuid) ? null : _anchor.GetComponentsInChildren<InteriorElement>(true)
                .FirstOrDefault(element => element.UUID == sourceUuid);
            if (!WallGeometry.TryDescribeNativeWall(source, out var wall))
            {
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_native_window_unsupported",
                    "This wall is not a supported rectangular native wall."), true);
                return;
            }
            float along = wall.AlongFromWorldPoint(hitPoint);
            var before = _data.GetNativeWindows(_address);
            if (before.Where(window => window.sourceUuid == sourceUuid)
                .Any(window => Mathf.Abs(window.along - along) * wall.Length < wall.OpeningWidth + .12f))
            {
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_native_window_overlap",
                    "Move the new window farther from the existing window or wall edge."), true);
                return;
            }
            Vector3 center = wall.WorldCenter + wall.WorldRotation * new Vector3((along - .5f) * wall.Length, 0, 0);
            if (Physics.OverlapBox(center, new Vector3(wall.OpeningWidth / 2, wall.Height / 2 - .15f, wall.Thickness / 2 + .12f),
                    wall.WorldRotation, LayerHelper.interactiveItemsAndOutlinedLayerMask, QueryTriggerInteraction.Ignore).Length > 0)
            {
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_native_window_blocked",
                    "Move furniture and wall-mounted items away from this window first."), true);
                return;
            }
            var after = before.Select(window => window.Clone()).ToList();
            after.Add(new NativeWallWindow { sourceUuid = sourceUuid, along = along });
            _designer.ExecuteRevertibleAction(new NativeWindowAction(this, _address, before, after));
            _logger?.Info("[InsideWallEditor] native window added token=" + _addressToken
                + " source=" + HashAddress(sourceUuid) + " along=" + along.ToString("0.000"));
            _ui?.SetStatus(WallEditorText.Ready);
        }

        private void RemoveNativeWindow(string windowKey)
        {
            var before = _data.GetNativeWindows(_address);
            var after = before.Where(window => window.Key != windowKey).Select(window => window.Clone()).ToList();
            if (after.Count == before.Count) return;
            _designer.ExecuteRevertibleAction(new NativeWindowAction(this, _address, before, after));
            _logger?.Info("[InsideWallEditor] native window removed token=" + _addressToken);
            _ui?.SetStatus(WallEditorText.Ready);
        }

        private bool RemoveNativeWindowAt(string sourceUuid, Vector3 hitPoint)
        {
            if (string.IsNullOrWhiteSpace(sourceUuid)) return false;
            var source = _anchor.GetComponentsInChildren<InteriorElement>(true)
                .FirstOrDefault(element => element.UUID == sourceUuid);
            if (!WallGeometry.TryDescribeNativeWall(source, out var wall)) return false;
            float along = wall.AlongFromWorldPoint(hitPoint);
            var nearest = _data.GetNativeWindows(_address).Where(window => window.sourceUuid == sourceUuid)
                .OrderBy(window => Mathf.Abs(window.along - along)).FirstOrDefault();
            if (nearest == null || Mathf.Abs(nearest.along - along) > wall.OpeningWidth / (2 * wall.Length) + .025f)
                return false;
            RemoveNativeWindow(nearest.Key);
            return true;
        }

        private bool CanPlaceWall(WallCell cell) => GetPlacementFailure(cell) == WallPlacementFailure.None;

        private WallPlacementFailure GetPlacementFailure(WallCell cell)
        {
            if (_data.GetCells(_address).Any(existing => existing.Key == cell.Key)) return WallPlacementFailure.None;
            var manager = InstanceBehavior<BuildingManager>.Instance;
            Vector3 center = _anchor.TransformPoint(CellCenter(cell));
            var bounds = manager.interiorBounds;
            bounds.Expand(.35f);
            if (!bounds.Contains(center + Vector3.down * (cell.height / 2 - .1f)) || !bounds.Contains(center + Vector3.up * (cell.height / 2 - .1f)))
                return WallPlacementFailure.OutsideInterior;
            Vector3 normal = _anchor.TransformDirection(cell.axis == 0 ? Vector3.forward : Vector3.right).normalized;
            float baseWorldY = _anchor.TransformPoint(new Vector3(0, cell.y, 0)).y;
            if (!HasFloor(center + normal * .22f, baseWorldY) || !HasFloor(center - normal * .22f, baseWorldY))
                return WallPlacementFailure.MissingFloor;
            Quaternion rotation = _anchor.rotation * Quaternion.Euler(0, cell.axis == 0 ? 0 : 90, 0);
            int mask = LayerHelper.wallsLayerMask | LayerHelper.interactiveItemsAndOutlinedLayerMask;
            foreach (var collider in Physics.OverlapBox(center, new Vector3(.42f, cell.height / 2 - .12f, .045f), rotation, mask, QueryTriggerInteraction.Ignore))
            {
                if (collider == null || (_structureRoot != null && collider.transform.IsChildOf(_structureRoot.transform))) continue;
                return WallPlacementFailure.Blocked;
            }
            return WallPlacementFailure.None;
        }

        private static string PlacementFailureText(WallPlacementFailure failure) => failure switch
        {
            WallPlacementFailure.OutsideInterior => WallEditorText.Get("insidewalleditor_outside",
                "The wall would extend outside this interior."),
            WallPlacementFailure.MissingFloor => WallEditorText.Get("insidewalleditor_missing_floor",
                "A floor tile is required on both sides of an interior wall."),
            WallPlacementFailure.Blocked => WallEditorText.Get("insidewalleditor_blocked",
                "An existing wall or piece of furniture blocks this wall."),
            WallPlacementFailure.TooLong => WallEditorText.Get("insidewalleditor_too_long",
                "A single wall drag is limited to 64 metres."),
            _ => WallEditorText.Get("insidewalleditor_invalid", "This structure cannot be placed here.")
        };

        private bool HasFloor(Vector3 center, float baseWorldY)
        {
            var origin = new Vector3(center.x, baseWorldY + .35f, center.z);
            return Physics.Raycast(origin, Vector3.down, out var hit, .8f, LayerHelper.groundLayerMask, QueryTriggerInteraction.Ignore)
                && Mathf.Abs(hit.point.y - baseWorldY) < .2f;
        }

        private bool HasMountedItem(WallCell cell)
        {
            var manager = InstanceBehavior<BuildingManager>.Instance;
            if (manager.allItemControllers == null) return false;
            Bounds wall = CellWorldBounds(cell, .42f);
            foreach (var item in manager.allItemControllers)
            {
                if (item?.ItemInstance?.ItemCached?.wallMounted != true) continue;
                foreach (var collider in item.GetComponentsInChildren<Collider>(true))
                    if (collider.bounds.Intersects(wall)) return true;
            }
            return false;
        }

        private bool HasFurnitureInOpening(WallCell cell)
        {
            Vector3 center = _anchor.TransformPoint(CellCenter(cell) + Vector3.down * (cell.height / 2 - 1.1f));
            Quaternion rotation = _anchor.rotation * Quaternion.Euler(0, cell.axis == 0 ? 0 : 90, 0);
            foreach (var collider in Physics.OverlapBox(center, new Vector3(.37f, 1f, .24f), rotation,
                         LayerHelper.interactiveItemsAndOutlinedLayerMask, QueryTriggerInteraction.Ignore))
                if (collider != null && (_structureRoot == null || !collider.transform.IsChildOf(_structureRoot.transform))) return true;
            return false;
        }

        private Bounds CellWorldBounds(WallCell cell, float depth)
        {
            Vector3 center = _anchor.TransformPoint(CellCenter(cell));
            Vector3 size = cell.axis == 0 ? new Vector3(1, cell.height, depth) : new Vector3(depth, cell.height, 1);
            return new Bounds(center, size);
        }

        private static Vector3 CellCenter(WallCell cell) => cell.axis == 0
            ? new Vector3(cell.x + .5f, cell.y + cell.height / 2, cell.z)
            : new Vector3(cell.x, cell.y + cell.height / 2, cell.z + .5f);

        private void CancelDrag()
        {
            _dragging = false;
            _previewCells.Clear();
            SafeDestroy(_previewRoot);
            _previewRoot = null;
            HideStartHint();
            RestorePlacementCamera();
        }

        internal void ShowStartHint(Vector3 localIntersection, float wallHeight)
        {
            if (_anchor == null || _previewGood == null) return;
            if (_startHintRoot == null)
            {
                _startHintRoot = new GameObject("InsideWallEditor start intersection hint");
                _startHintRoot.transform.SetParent(_anchor, false);
                CreateStartHintPart(PrimitiveType.Cylinder, "Start post", _startHintRoot.transform,
                    new Vector3(.11f, 1f, .11f));
                CreateStartHintPart(PrimitiveType.Cube, "Intersection X", _startHintRoot.transform,
                    new Vector3(.72f, .035f, .075f));
                CreateStartHintPart(PrimitiveType.Cube, "Intersection Z", _startHintRoot.transform,
                    new Vector3(.075f, .035f, .72f));
            }

            float postHeight = Mathf.Clamp(wallHeight * .5f, 1.25f, 1.75f);
            var post = _startHintRoot.transform.Find("Start post");
            post.localPosition = new Vector3(0, postHeight / 2f, 0);
            post.localScale = new Vector3(.11f, postHeight / 2f, .11f);
            _startHintRoot.transform.Find("Intersection X").localPosition = new Vector3(0, .025f, 0);
            _startHintRoot.transform.Find("Intersection Z").localPosition = new Vector3(0, .025f, 0);
            _startHintRoot.transform.localPosition = localIntersection;
            _startHintRoot.transform.localRotation = Quaternion.identity;
            _startHintRoot.SetActive(true);
        }

        internal void HideStartHint()
        {
            if (_startHintRoot != null) _startHintRoot.SetActive(false);
        }

        private void CreateStartHintPart(PrimitiveType type, string name, Transform parent, Vector3 scale)
        {
            var part = GameObject.CreatePrimitive(type);
            part.name = name;
            part.transform.SetParent(parent, false);
            part.transform.localScale = scale;
            part.layer = LayerHelper.IgnoreRaycastLayerIndex;
            part.GetComponent<Renderer>().sharedMaterial = _previewGood;
            var collider = part.GetComponent<Collider>();
            if (collider != null)
            {
                collider.enabled = false;
                SafeDestroy(collider);
            }
        }

        internal void SuspendPlacementCamera()
        {
            if (_suspendedPlacementCamera != null) return;
            var placementCamera = InteriorDesignerHelper.PlacementCam;
            if (placementCamera == null) return;
            _suspendedPlacementCamera = placementCamera;
            _suspendedPlacementCameraWasEnabled = placementCamera.enabled;
            if (_suspendedPlacementCameraWasEnabled) placementCamera.enabled = false;
        }

        internal void RestorePlacementCamera()
        {
            if (_suspendedPlacementCamera != null && _suspendedPlacementCameraWasEnabled)
                _suspendedPlacementCamera.enabled = true;
            _suspendedPlacementCamera = null;
            _suspendedPlacementCameraWasEnabled = false;
        }

        internal bool ApplyState(string address, IEnumerable<WallCell> cells)
        {
            if (_locked || _data == null || address != _address) return false;
            var before = _data.GetCells(address);
            string oldRaw = null;
            SaveGameManager.Current?.modData?.TryGetValue(WallEditorSaveData.ModDataKey, out oldRaw);
            try
            {
                if (_elements.Count > 0) InstanceBehavior<BuildingManager>.Instance.SerializeInteriorDesign();
                _data.Replace(address, cells);
                SavePersistent();
                RebuildStructures();
                return true;
            }
            catch (Exception exception)
            {
                Report(exception);
                try
                {
                    _data.Replace(address, before);
                    if (SaveGameManager.Current?.modData != null)
                    {
                        if (oldRaw == null) SaveGameManager.Current.modData.Remove(WallEditorSaveData.ModDataKey);
                        else SaveGameManager.Current.modData[WallEditorSaveData.ModDataKey] = oldRaw;
                    }
                    RebuildStructures();
                }
                catch (Exception rollback) { Report(rollback); _locked = true; }
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_save_error", "Inside Wall Editor locked its data after a save validation error."), true);
                return false;
            }
        }

        internal bool ApplyNativeWindows(string address, IEnumerable<NativeWallWindow> windows)
        {
            if (_locked || _data == null || address != _address) return false;
            var before = _data.GetNativeWindows(address);
            string oldRaw = null;
            SaveGameManager.Current?.modData?.TryGetValue(WallEditorSaveData.ModDataKey, out oldRaw);
            try
            {
                if (_elements.Count > 0) InstanceBehavior<BuildingManager>.Instance.SerializeInteriorDesign();
                _data.ReplaceNativeWindows(address, windows);
                SavePersistent();
                RebuildStructures();
                return true;
            }
            catch (Exception exception)
            {
                Report(exception);
                try
                {
                    _data.ReplaceNativeWindows(address, before);
                    if (SaveGameManager.Current?.modData != null)
                    {
                        if (oldRaw == null) SaveGameManager.Current.modData.Remove(WallEditorSaveData.ModDataKey);
                        else SaveGameManager.Current.modData[WallEditorSaveData.ModDataKey] = oldRaw;
                    }
                    RebuildStructures();
                }
                catch (Exception rollback) { Report(rollback); _locked = true; }
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_save_error",
                    "Inside Wall Editor locked its data after a save validation error."), true);
                return false;
            }
        }

        private void RebuildStructures()
        {
            if (_anchor == null || _wallTemplate == null) return;
            RestoreNativeWalls();
            RemoveRegisteredElements();
            SafeDestroy(_structureRoot);
            _structureRoot = new GameObject("InsideWallEditor structures " + _addressToken);
            _structureRoot.transform.SetParent(_anchor, false);
            var preset = _wallTemplate.materialData.First(data => data?.preset?.material != null).preset;
            foreach (var cell in _data.GetCells(_address))
            {
                var result = WallGeometry.BuildCell(_structureRoot.transform, cell, preset, preset.material,
                    _doorMaterial, _glassMaterial, _addressToken);
                _elements.AddRange(result.Elements);
            }
            foreach (var group in _data.GetNativeWindows(_address).GroupBy(window => window.sourceUuid, StringComparer.Ordinal))
            {
                var source = _anchor.GetComponentsInChildren<InteriorElement>(true)
                    .FirstOrDefault(element => element.UUID == group.Key);
                if (source == null)
                {
                    _logger?.Info("[InsideWallEditor] native window source unavailable token=" + _addressToken
                        + " source=" + HashAddress(group.Key));
                    continue;
                }
                var result = WallGeometry.BuildNativeWindows(_structureRoot.transform, source, group,
                    _glassMaterial, _addressToken, out var cutState);
                _nativeWallCuts.Add(cutState);
                _elements.AddRange(result.Elements);
            }
            var registration = InstanceBehavior<BuildingManager>.Instance.buildingRegistration;
            registration.GenerateInteriorDesignerLookup();
            var lookup = registration.GetInteriorDesignerLookup();
            foreach (var element in _elements)
            {
                if (InteriorElementsHelper.InteriorElementsCache.ContainsKey(element.UUID))
                    throw new InvalidOperationException("Duplicate dynamic interior surface id: " + element.UUID);
                InteriorElementsHelper.InteriorElementsCache.Add(element.UUID, element);
                if (lookup.TryGetValue(element.UUID, out var saved)) element.Deserialize(saved);
            }
        }

        private void RemoveRegisteredElements()
        {
            foreach (var element in _elements)
                if (element != null && InteriorElementsHelper.InteriorElementsCache.TryGetValue(element.UUID, out var current)
                    && current == element) InteriorElementsHelper.InteriorElementsCache.Remove(element.UUID);
            _elements.Clear();
            if (_structureRoot != null) _structureRoot.SetActive(false);
        }

        private void RestoreNativeWalls()
        {
            foreach (var cut in _nativeWallCuts) cut?.Restore();
            _nativeWallCuts.Clear();
        }

        private void SyncNativeWallVisibility()
        {
            if (_nativeWallCuts.Count == 0) return;
            var multi = InstanceBehavior<BuildingManager>.IsInitialized
                ? InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController : null;
            foreach (var cut in _nativeWallCuts)
            {
                if (cut?.Root == null || cut.SourceRenderer == null) continue;
                bool visible = multi == null || cut.HeightLevel <= multi.currentHeightIndex;
                cut.SourceRendererEnabled = visible;
                if (cut.SourceRenderer.enabled) cut.SourceRenderer.enabled = false;
                if (cut.Root.activeSelf != visible) cut.Root.SetActive(visible);
            }
        }

        private void CreateMaterials(Material wall)
        {
            DestroyMaterial(ref _doorMaterial);
            DestroyMaterial(ref _glassMaterial);
            DestroyMaterial(ref _previewGood);
            DestroyMaterial(ref _previewBad);
            _doorMaterial = new Material(wall) { name = "InsideWallEditor door" };
            SetColor(_doorMaterial, new Color(.36f, .18f, .075f, 1));
            var glassShader = Shader.Find("HDRP/Lit") ?? wall.shader;
            _glassMaterial = new Material(glassShader) { name = "InsideWallEditor glass", renderQueue = 3000 };
            SetColor(_glassMaterial, new Color(.72f, .92f, 1f, .08f));
            ConfigureTransparentMaterial(_glassMaterial, true);
            if (_glassMaterial.HasProperty("_Smoothness")) _glassMaterial.SetFloat("_Smoothness", .9f);
            var previewShader = Shader.Find("HDRP/Unlit") ?? Shader.Find("Unlit/Color") ?? wall.shader;
            _previewGood = new Material(previewShader) { name = "InsideWallEditor valid preview", renderQueue = 3000 };
            _previewBad = new Material(previewShader) { name = "InsideWallEditor invalid preview", renderQueue = 3000 };
            SetColor(_previewGood, new Color(.03f, 1f, .32f, .72f));
            SetColor(_previewBad, new Color(1f, .12f, .08f, .48f));
            ConfigureTransparentMaterial(_previewGood, true);
            ConfigureTransparentMaterial(_previewBad, true);
            if (_previewGood.HasProperty("_EmissiveColor"))
                _previewGood.SetColor("_EmissiveColor", new Color(.03f, 1.6f, .38f, 1));
        }

        private static void SetColor(Material material, Color color)
        {
            foreach (string property in new[] { "_BaseColor", "_UnlitColor", "_Color" })
                if (material.HasProperty(property)) material.SetColor(property, color);
        }

        private static void ConfigureTransparentMaterial(Material material, bool doubleSided)
        {
            material.SetOverrideTag("RenderType", "Transparent");
            material.renderQueue = 3000;
            if (material.HasProperty("_SurfaceType")) material.SetFloat("_SurfaceType", 1);
            if (material.HasProperty("_BlendMode")) material.SetFloat("_BlendMode", 0);
            if (material.HasProperty("_Mode")) material.SetFloat("_Mode", 3);
            if (material.HasProperty("_SrcBlend")) material.SetFloat("_SrcBlend", 5);
            if (material.HasProperty("_DstBlend")) material.SetFloat("_DstBlend", 10);
            if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 0);
            if (material.HasProperty("_AlphaCutoffEnable")) material.SetFloat("_AlphaCutoffEnable", 0);
            if (material.HasProperty("_CullMode")) material.SetFloat("_CullMode", doubleSided ? 0 : 2);
            if (material.HasProperty("_DoubleSidedEnable")) material.SetFloat("_DoubleSidedEnable", doubleSided ? 1 : 0);
            material.DisableKeyword("_SURFACE_TYPE_OPAQUE");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.EnableKeyword("_BLENDMODE_ALPHA");
            if (doubleSided) material.EnableKeyword("_DOUBLESIDED_ON");
        }

        private void SavePersistent()
        {
            if (_disposed || _locked || _data == null || SaveGameManager.Current == null) return;
            if (SaveGameManager.Current.modData == null) SaveGameManager.Current.modData = new Dictionary<string, string>();
            SaveGameManager.Current.modData[WallEditorSaveData.ModDataKey] = _data.Write();
        }

        private static string HashAddress(string address)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(address))).Replace("-", "").ToLowerInvariant().Substring(0, 24);
        }

        private void Report(Exception exception)
        {
            Debug.LogException(exception);
            _logger?.Info("[InsideWallEditor] ERROR " + exception.GetType().Name + ": " + exception.Message);
        }

        private static void SafeDestroy(UnityEngine.Object value)
        {
            if (value == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(value); else UnityEngine.Object.DestroyImmediate(value);
        }

        private static void DestroyMaterial(ref Material material)
        {
            if (material != null) SafeDestroy(material);
            material = null;
        }

        internal void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            InteriorDesignerUI.onOpenInteriorDesigner -= OnEditorOpen;
            InteriorDesignerUI.onCloseInteriorDesigner -= OnEditorClose;
            GlobalEvents.onSaveGame -= SavePersistent;
            GlobalEvents.onExitBuilding -= OnExitBuilding;
            Deactivate(true);
            DetachBuilding();
            _ui?.Destroy();
            _ui = null;
            _designer = null;
            if (Current == this) Current = null;
        }

        private void OnDestroy() => Dispose();
    }
}
