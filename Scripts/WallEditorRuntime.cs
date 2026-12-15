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
using Buildings.Indoors;
using CameraControllers;
using Helpers;
using UI;
using UI.InteriorDesigner;
using UI.Notification;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace InsideWallEditor
{
    [DefaultExecutionOrder(-100)]
    public sealed partial class WallEditorRuntime : MonoBehaviour
    {
        private enum WallPlacementFailure { None, OutsideInterior, MissingFloor, Blocked, Access, TooLong, Exit }

        internal static WallEditorRuntime Current { get; private set; }
        private IModLogger _logger;
        private WallEditorSaveData _data;
        private DesignerServiceGuard _designerServiceGuard;
        private NativeFloorToolBridge _floorToolBridge;
        private bool _blueprintCreator;
        private bool _creatorReady;
        internal BlueprintRuntimeLifetime BlueprintLifetimeOwner;
        private Transform _blueprintAnchor;
        internal const string BlueprintAddress = "InsideWallEditor blueprint workspace";
        private bool _disposed;
        private bool _locked;
        private string _compatibilityWarning;
        private string _placementBlocker;
        private Transform _anchor;
        internal bool IsHouse { get; private set; }
        private bool CanRemoveNative(InteriorElement wall) => NativeWallRemoval.CanRemove(wall, IsHouse);
        private bool SupportsGarageDoorBuilding
        {
            get
            {
                var building = InstanceBehavior<BuildingManager>.IsInitialized
                    ? InstanceBehavior<BuildingManager>.Instance.building : null;
                return IsHouse || building != null && building.BuildingType == "ba:buildingtype_residential";
            }
        }
        internal bool CanUseGarageDoor => SupportsGarageDoorBuilding;

        private float NativeWallHeight(InteriorElement wall)
        {
            var bounds = _junctions?.OriginalBounds(wall) ?? wall.meshFilter.sharedMesh.bounds;
            return _anchor.InverseTransformVector(wall.transform.TransformVector(Vector3.up * bounds.size.y)).magnitude;
        }

        private bool CanHostGaragePerimeter(InteriorElement wall)
            => SupportsGarageDoorBuilding && wall != null && NativeWallRemoval.IsPerimeter(wall)
                && NativeWallRemoval.IsPlainModule(wall)
                && GarageDoorRules.IsCompatible(true, NativeArchitecture.IsExterior(wall), NativeWallHeight(wall));

        private HashSet<string> GarageDoorSourceIds(IEnumerable<WallCell> cells)
        {
            var doors = (cells ?? Enumerable.Empty<WallCell>())
                .Where(cell => cell.kind == WallPieceKind.Door && cell.doorVariant == DoorVariant.Garage
                    && cell.IsFullHeight && GarageDoorRules.IsCompatible(true, ExteriorCell(cell), cell.height))
                .ToArray();
            var result = new HashSet<string>(StringComparer.Ordinal);
            if (!SupportsGarageDoorBuilding || doors.Length == 0) return result;
            foreach (var source in (_nativeElements ?? Array.Empty<InteriorElement>()).Where(NativeWallRemoval.IsPerimeter))
            {
                if (!CanHostGaragePerimeter(source)) continue;
                var sections = NativeSections(source, false, false, true);
                if (sections != null && sections.Any(section => doors.Any(door => door.level == section.level
                    && Mathf.Abs(door.height - section.height) < .01f && door.Overlaps(section))))
                    result.Add(source.UUID);
            }
            return result;
        }
        private string _address;
        private string _addressToken;
        private GameObject _structureRoot;
        private readonly List<InteriorElement> _elements = new List<InteriorElement>();
        private readonly DynamicSurfaceRegistry _registeredSurfaces = new DynamicSurfaceRegistry();
        private readonly List<NativeWallRemoval> _nativeRemovals = new List<NativeWallRemoval>();
        private readonly HashSet<string> _eraseNativeIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<InteriorElement> _eraseNativeWalls = new List<InteriorElement>();
        private readonly List<NativeWallCutState> _nativeWallCuts = new List<NativeWallCutState>();
        private InteriorElement _wallTemplate;
        private NativeArchitecture _architecture;
        private NativeWallGrids _wallGrids;
        private NativeWallJunctions _junctions;
        private NativeFloorBoundaries _floorBoundaries;
        private NativeFloorGeometry _floorGeometry;
        private NativeStairRepairs _stairRepairs;
        private NativeHouseShadows _houseShadows;
        private NativeHouseClear _houseClear;
        private NativeWallPaintGeometry _wallPaintGeometry;
        private Dictionary<string,int[]> _floorTopologyOverride;
        internal Dictionary<string,int[]> CaptureFloorTopology(){
            var result=_floorGeometry?.Snapshot()??new Dictionary<string,int[]>();
            if(_wallPaintGeometry!=null)foreach(var pair in _wallPaintGeometry.Snapshot())result[pair.Key]=pair.Value;
            return result;
        }
        internal void SetFloorTopology(Dictionary<string,int[]> topology)=>_floorTopologyOverride=topology;
        private InteriorElement[] _nativeElements;
        private Dictionary<string, InteriorElement> _nativeByUuid;
        internal int AttachmentId { get; private set; }
        internal bool IsCurrentAttachment(int id) => AttachmentId == id && !_locked && !_disposed && AttachedRegistrationIsCurrent;
        private BuildingRegistration _attachedRegistration;
        private Transform _failedAnchor;
        private float _retryAttachmentAfter;
        private string _attachedSize;
        private int _attachedVersion;
        private bool AttachedRegistrationIsCurrent
        {
            get {
                if(_anchor==null||_attachedRegistration==null||!InstanceBehavior<BuildingManager>.IsInitialized)return false;
                var manager=InstanceBehavior<BuildingManager>.Instance;
                return ReferenceEquals(manager.buildingRegistration,_attachedRegistration)
                    && (_blueprintCreator || manager.currentBuildingVersion == _anchor)
                    &&manager.building!=null&&manager.building.BuildingSize==_attachedSize&&manager.building.BuildingVersion==_attachedVersion;
            }
        }
        private WallSelection.Index _selectionIndex;
        internal int CurrentLevel=>InstanceBehavior<BuildingManager>.IsInitialized
            ?Mathf.Max(0,InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController?.currentHeightIndex??0):0;
        private readonly Dictionary<string, SerializedInteriorDesign> _paintHistory = new Dictionary<string, SerializedInteriorDesign>();
        private InteriorDesignerUI _designer;
        private WallEditorUi _ui;
        private WallEditorMode _mode;
        internal WallVariant SelectedWallVariant { get; private set; } = WallVariant.FullHeight;
        internal DoorVariant SelectedDoorVariant { get; private set; } = DoorVariant.Hinged;
        internal WindowVariant SelectedWindowVariant { get; private set; } = WindowVariant.Classic;
        internal bool MovingWindows { get; private set; }
        internal bool MovingDoors { get; private set; }
        private WallCell _movingDoor;
        private InteriorElement _movingDoorFrame;
        private WallCell _movingWindow;
        private InteriorElement _movingLegacyWindow;

        internal void SelectWallVariant(WallVariant variant)
        {
            if (!Enum.IsDefined(typeof(WallVariant), variant)) return;
            if (variant == WallVariant.Exterior && !IsHouse) return;
            SelectedWallVariant = variant;
            _ui?.SetMode(_mode);
            if (_dragging) RefreshPreview();
        }

        internal void SelectWindowVariant(WindowVariant variant)
        {
            if (!Enum.IsDefined(typeof(WindowVariant), variant)) return;
            if (MovingWindows) CancelDrag();
            MovingWindows = false;
            SelectedWindowVariant = variant;
            _ui?.SetMode(_mode);
        }

        internal void SelectWindowMove()
        {
            CancelDrag();
            MovingWindows = true;
            _ui?.SetMode(_mode);
        }

        internal void SelectDoorVariant(DoorVariant variant)
        {
            if (!Enum.IsDefined(typeof(DoorVariant), variant)) return;
            if (MovingDoors) CancelDrag();
            MovingDoors = false;
            SelectedDoorVariant = variant;
            _ui?.SetMode(_mode);
            _ui?.SetStatus(_compatibilityWarning ?? WallEditorText.Ready, _compatibilityWarning != null);
        }
        private bool _dragging;
        private bool _dragRectangle;
        private bool _dragDemolish;
        private Vector2? _eraseLastPointer;
        private readonly HashSet<string> _eraseKeys = new HashSet<string>(StringComparer.Ordinal);
        private Vector3 _dragStart;
        private Vector3 _dragEnd;
        private float _dragHeight;
        private int _dragLevel;
        private GameObject _previewRoot;
        private GameObject _startHintRoot;
        private readonly List<WallCell> _previewCells = new List<WallCell>();
        private bool _previewValid;
        private Material _previewGood;
        private Material _previewBad;
        private PlacementCam _suspendedPlacementCamera;
        private bool _suspendedPlacementCameraWasEnabled;

        internal void Initialize(IModLogger logger, bool blueprintCreator = false, string modId = null)
        {
            if (Current != null) throw new InvalidOperationException("InsideWallEditor is already loaded.");
            Current = this;
            _logger = logger;
            _blueprintCreator = blueprintCreator;
            try
            {
                string raw = null;
                if (!_blueprintCreator) SaveGameManager.Current?.modData?.TryGetValue(WallEditorSaveData.ModDataKey, out raw);
                try { _data = WallEditorSaveData.Read(raw); }
                catch (Exception exception) { _data = new WallEditorSaveData(); _locked = true; Report(exception); }
                _designerServiceGuard = new DesignerServiceGuard();
                _designerServiceGuard.Install();
                _floorToolBridge = new NativeFloorToolBridge();
                _floorToolBridge.Install();
                InteriorDesignerUI.onOpenInteriorDesigner += OnEditorOpen;
                InteriorDesignerUI.onCloseInteriorDesigner += OnEditorClose;
                GlobalEvents.onSaveGame += SavePersistent;
                GlobalEvents.onExitBuilding += OnExitBuilding;
                GlobalEvents.onCurrentHeightChanged += SyncNativeWallVisibility;
                _logger?.Info("[InsideWallEditor] " + typeof(WallEditorRuntime).Assembly.GetName().Version.ToString(3) + " loaded; blueprint creator=" + _blueprintCreator);
            }
            catch { Dispose(); throw; }
        }

        private void Update()
        {
            if (_disposed) return;
            RefreshBuilding();
            CheckStreetWalk();
            if (_mode == WallEditorMode.None || !InteriorDesignerUI.IsOpen) return;
            if (InteriorDesignerController.CurrentToolName != ToolName.None)
            {
                // The native tool has already selected its own cursor/restrictions. Keep them intact.
                Deactivate(true);
                return;
            }
            if (_locked || _anchor == null || _designer == null) return;
            if(HudConfirm.isOpen)return;
            if (!Application.isFocused) { CancelDrag(); return; }
            // Let the native undo/redo shortcuts run, without retaining an obsolete preview.
            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard.ctrlKey.isPressed
                && (keyboard.zKey.wasPressedThisFrame || keyboard.yKey.wasPressedThisFrame))
            { CancelDrag(); return; }
            if(_mode!=WallEditorMode.Demolish&&!ControlHeld&&!_dragDemolish&&_demolitionHoverPointer.HasValue)CancelDrag();
            _ui?.SetTemporaryDemolition(_dragDemolish || ControlHeld);
            if (InputActionHelper.WasRightClickPressedThisFrame())
            {
                CancelDrag();
                _ui?.SetStatus(WallEditorText.Hint(_mode));
                return;
            }
            try
            {
                if (keyboard != null && keyboard.nKey.wasPressedThisFrame && !GameManager.HasInputSelected())
                    ToggleRoutes();
                UpdateRouteCursor();
                ProcessInput();
            }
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
            if (_blueprintCreator && !_creatorReady) return;
            if (!BuildingManager.IsInsideBuilding || !InstanceBehavior<BuildingManager>.IsInitialized)
            {
                _failedAnchor = null;
                if (_address != null) DetachBuilding();
                return;
            }
            var manager = InstanceBehavior<BuildingManager>.Instance;
            // The city sets the next registration before the asynchronous
            // layout load replaces currentBuildingVersion.
            if (!_blueprintCreator && (manager.enteringBuilding || manager.exitingBuilding)) return;
            // The creator previews another variant before LoadBuilding updates currentBuildingVersion.
            var anchor = _blueprintCreator ? _blueprintAnchor : manager.currentBuildingVersion;
            if (anchor == null || manager.buildingRegistration == null
                || (!_blueprintCreator && (!anchor.gameObject.activeInHierarchy || !manager.buildingRegistration.HasValidAddress)))
                return;
            string address;
            try { address = _blueprintCreator ? BlueprintAddress : WallAddress.Create(manager.buildingRegistration.StreetName, manager.buildingRegistration.StreetNumber); }
            catch { return; }
            if (_anchor == anchor && _address == address && AttachedRegistrationIsCurrent) return;
            if (_failedAnchor == anchor && Time.realtimeSinceStartup < _retryAttachmentAfter) return;
            _failedAnchor = null;
            DetachBuilding();
            AttachBuilding(anchor, address);
        }

        private void AttachBuilding(Transform anchor, string address)
        {
            AttachmentId++;
            _anchor = anchor;
            var manager=InstanceBehavior<BuildingManager>.Instance;
            _attachedRegistration=manager.buildingRegistration;
            _attachedSize=manager.building?.BuildingSize;
            _attachedVersion=manager.building?.BuildingVersion??0;
            // Native house identity covers every version; never infer it from the version number.
            IsHouse = anchor.GetComponentInChildren<HamptonsHouse>(true) != null
                || InstanceBehavior<BuildingManager>.Instance.building?.IsHamptonsHouse()==true;
            if (!IsHouse && SelectedWallVariant == WallVariant.Exterior) SelectedWallVariant = WallVariant.FullHeight;
            _address = address;
            _addressToken = HashAddress(address);
            try
            {
                InteriorElementsHelper.Init();
                _architecture = _architecture ?? NativeArchitecture.Load();
                // Destroy is deferred until frame end. A reattachment to a reused
                // prefab must not adopt the previous runtime's dying surfaces.
                _nativeElements = anchor.GetComponentsInChildren<InteriorElement>(true)
                    .Where(e=>e.UUID==null||!e.UUID.StartsWith("insidewalleditor:",StringComparison.Ordinal)).ToArray();
                RestoreOriginalWallPaint();
                _floorBoundaries = new NativeFloorBoundaries(anchor, _nativeElements);
                _floorGeometry = new NativeFloorGeometry(anchor,_nativeElements,_addressToken);
                if(IsHouse){_stairRepairs=new NativeStairRepairs(anchor,_nativeElements,_architecture,_addressToken);_houseShadows=new NativeHouseShadows(anchor,_nativeElements);_houseClear=new NativeHouseClear(anchor,_nativeElements);}
                AttachAnchors();
                _wallPaintGeometry = new NativeWallPaintGeometry(anchor,_addressToken);
                _wallTemplate = _nativeElements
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
                _failedAnchor = anchor;
                _retryAttachmentAfter = Time.realtimeSinceStartup + 5f;
                Report(exception);
                // Never serialize the partially assembled room over the original design.
                ReleaseBuilding(false);
            }
        }

        private void DetachBuilding() => ReleaseBuilding(true);

        private void RestoreOriginalWallPaint()
        {
            if (_blueprintCreator || !_attachedRegistration.RentedByPlayer) return;
            _attachedRegistration.GenerateInteriorDesignerLookup();
            var saved = _attachedRegistration.GetInteriorDesignerLookup();
            // Apply the original faces before they are replaced or split. The
            // game may have applied the previous lookup to the reused layout.
            foreach (var wall in _nativeElements)
                if (wall != null && wall.IsWall && !string.IsNullOrEmpty(wall.UUID)
                    && saved.TryGetValue(wall.UUID, out var paint))
                    NativeWallPaintGeometry.RestorePaint(wall, paint);
        }

        internal void RefreshSavedInteriorDesign(BuildingManager manager)
        {
            if (!_blueprintCreator && AttachedRegistrationIsCurrent && manager.buildingRegistration.RentedByPlayer)
                manager.buildingRegistration.GenerateInteriorDesignerLookup();
        }

        internal void SavePaintBeforeHouseExit(BuildingManager manager)
        {
            // Unlike other interiors, the house exit clears the registration
            // without calling SerializeInteriorDesign.
            if (_blueprintCreator || !IsHouse || !AttachedRegistrationIsCurrent
                || !manager.buildingRegistration.RentedByPlayer) return;
            try { manager.SerializeInteriorDesign(); }
            catch (Exception exception) { Report(exception); }
        }

        private void ReleaseBuilding(bool serialize)
        {
            CancelDrag();
            ResetAccess();
            _drawing?.Dispose();
            _drawing = null;
            _wallHeights.Clear();
            _nativeWalls = null;
            _houseNavigation?.Dispose();_houseNavigation=null;
            if (serialize && (_elements.Count > 0 || _floorGeometry?.HasFragments == true || _wallPaintGeometry?.HasFragments==true) && AttachedRegistrationIsCurrent)
            {
                try { InstanceBehavior<BuildingManager>.Instance.SerializeInteriorDesign(); }
                catch (Exception exception) { Report(exception); }
            }
            _wallPaintGeometry?.Dispose();_wallPaintGeometry=null;
            _stairRepairs?.Restore();_stairRepairs=null;
            _houseShadows?.Restore();_houseShadows=null;
            _anchorTargets.Clear();_anchorPlotReady=false;
            RestoreNativeWalls();
            RemoveRegisteredElements();
            _floorGeometry?.Dispose();
            _floorGeometry=null;
            _houseClear?.Restore();_houseClear=null;
            SafeDestroy(_structureRoot);
            _structureRoot = null;
            _floorBoundaries?.Dispose();
            _floorBoundaries = null;
            SafeDestroy(_startHintRoot);
            _startHintRoot = null;
            DestroyMaterial(ref _previewGood);
            DestroyMaterial(ref _previewBad);
            _wallTemplate = null;
            _nativeElements = null;
            _nativeByUuid = null;
            _floorBuildGrid = null;
            _floorBuildSources = null;
            _paintHistory.Clear();
            _anchor = null;
            _attachedRegistration=null;_attachedSize=null;_attachedVersion=0;
            _address = null;
            _addressToken = null;
        }

        internal void Activate(WallEditorMode mode)
        {
            if (mode != WallEditorMode.Wall && mode != WallEditorMode.Door && mode != WallEditorMode.Window && mode != WallEditorMode.Demolish && mode != WallEditorMode.Structure && mode != WallEditorMode.Logistics && mode != WallEditorMode.Floor) return;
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
            if (_designer == null) _designer = FindDesigner();
            if (_designer == null) return;
            CancelDrag();
            if (_mode == WallEditorMode.None) _designer.ToggleTool(ToolName.None);
            _mode = mode;
            MovingWindows = false;
            MovingDoors = false;
            _ui?.Show(mode);
            _ui?.SetMode(mode);
            _ui?.SetStatus(_compatibilityWarning ?? WallEditorText.Ready, _compatibilityWarning != null);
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
            ShowRoutes = false;
            ResetAccess();
            MovingWindows = false;
            MovingDoors = false;
            _ui?.Hide();
            if (!editorClosing) MouseController.Reset();
        }

        private void OnEditorOpen()
        {
            CancelStreetWalk();
            try
            {
                _designer = FindDesigner();
                if (_designer != null && _ui == null) _ui = WallEditorUi.Create(this, _designer);
                _ui?.Hide();
                RefreshBuilding();
                _registeredSurfaces.RestoreForDesigner();
                _floorGeometry?.RestorePaintRegistration();
                _wallPaintGeometry?.RestorePaintRegistration();
                RefreshAnchorTargets(true);
            }
            catch (Exception exception) { Report(exception); }
        }

        private void OnEditorClose()
        {
            Deactivate(true);
            SavePersistent();
            // Furniture may have moved after the last wall edit.
            if (AttachedRegistrationIsCurrent && _structureRoot != null) RefreshPassages();
        }

        private void OnExitBuilding(Address address)
        {
            var walker = _streetWalker;
            bool continueWalk = walker != null && address == _streetOrigin;
            var destination = _streetDestination;
            CancelStreetWalk();
            Deactivate(true);
            DetachBuilding();
            if (continueWalk && CanWalk(walker) && !VehicleHelper.IsInsideVehicle()
                && walker.Character.navmeshAgent.agentTypeID == CityPedestrianAgent)
                walker.SetNewDestination(destination, false);
        }

        private void ProcessInput()
        {
            bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            if(_mode==WallEditorMode.Floor){ProcessFloorInput(overUi);return;}
            if (_mode == WallEditorMode.Logistics && !ControlHeld) { ProcessAnchorInput(overUi); return; }
            if (_mode == WallEditorMode.Logistics && ControlHeld && _movingAnchor!=null) CancelDrag();
            if (_mode == WallEditorMode.Structure && !ControlHeld) { ProcessPartInput(overUi); return; }
            if ((_mode == WallEditorMode.Demolish || ControlHeld) && !overUi && InputActionHelper.WasLeftClickPressedThisFrame() && DeletePointedPart()) { CancelDrag(); return; }
            if (_mode==WallEditorMode.Demolish||_dragDemolish || ControlHeld)
            {
                // A modifier pressed during a build cancels that preview; it cannot commit a different action.
                if ((_dragging && !_dragDemolish) || _movingWindow != null || _movingDoor != null) CancelDrag();
                HideStartHint();
                if(!_dragging)RefreshDemolitionHover(overUi);
                if (!_dragging && InputActionHelper.WasLeftClickPressedThisFrame() && !overUi)
                {
                    SuspendPlacementCamera();
                    _dragging = _dragDemolish = true;
                    _dragLevel=CurrentLevel;
                }
                if (_dragDemolish) ProcessEraseDrag(overUi);
                return;
            }
            if (_mode == WallEditorMode.Wall)
            {
                if (!_dragging)
                {
                    if (!overUi && TryFloorPoint(out var hoverPoint, out var hoverHeight, out _))
                        ShowStartHint(hoverPoint, hoverHeight);
                    else
                        HideStartHint();
                }
                if (!_dragging && InputActionHelper.WasLeftClickPressedThisFrame() && !overUi)
                {
                    // PlacementCam consumes the same raw left-drag and resets PlayerAction.Click after panning.
                    // Suspend it before the pointer moves so the wall gesture remains owned by this tool.
                    SuspendPlacementCamera();
                    if (TryFloorPoint(out var local, out var height, out var level))
                    {
                        _dragging = true;
                        _dragRectangle = ShiftHeld;
                        _dragStart = _dragEnd = local;
                        _dragHeight = height;
                        _dragLevel = level;
                        ShowStartHint(local, height);
                        RefreshPreview();
                    }
                }
                if (_dragging && !overUi && TryFloorPoint(out var current, out _, out var currentLevel)
                    && currentLevel == _dragLevel)
                {
                    if ((current - _dragEnd).sqrMagnitude > .01f || _dragRectangle != ShiftHeld)
                    {
                        _dragEnd = current;
                        _dragRectangle = ShiftHeld;
                        RefreshPreview();
                    }
                }
                if (InputActionHelper.WasLeftClickReleasedThisFrame())
                {
                    if (overUi) CancelDrag();
                    else if (_dragging) CommitPreview();
                    else RestorePlacementCamera();
                }
                return;
            }
            if (InputActionHelper.WasLeftClickPressedThisFrame() && !overUi) ModifyClickedCell();
        }

        private static bool ControlHeld => Keyboard.current != null && Keyboard.current.ctrlKey.isPressed;
        private static bool ShiftHeld => Keyboard.current != null && Keyboard.current.shiftKey.isPressed;

        private void ProcessEraseDrag(bool overUi)
        {
            if(_dragLevel!=CurrentLevel){CancelDrag();return;}
            if (overUi) _eraseLastPointer = null;
            else
            {
                var pointer = InputActionHelper.GetCursorPosition();
                var previous = _eraseLastPointer ?? pointer;
                int samples = Mathf.Clamp(Mathf.CeilToInt(Vector2.Distance(previous, pointer) / 4f), 1, 512);
                bool changed = false;
                var camera = Camera.main;
                if (camera != null&&(_eraseLastPointer==null||(pointer-previous).sqrMagnitude>.25f||_eraseGroupHeld!=ShiftHeld))
                {
                    for (int i = 1; i <= samples; i++)
                    {
                        var nativeRay = camera.ScreenPointToRay(Vector2.Lerp(previous, pointer, i / (float)samples));
                        changed|=CollectDemolitionTarget(nativeRay,ShiftHeld);
                    }
                }
                _eraseLastPointer = pointer;
                _eraseGroupHeld=ShiftHeld;
                if (changed) RefreshErasePreview();
            }
            if (InputActionHelper.WasLeftClickReleasedThisFrame())
            {
                if (overUi) CancelDrag(); else CommitErasePreview();
            }
        }

        private StructuralCellMarker SelectAddedStructure(Ray ray)
        {
            bool hitWall = TrySelectWall(ray, out var wall, out var hit);
            var door = SelectDoor(ray, hitWall ? hit.distance : 100f);
            return door ?? wall?.GetComponentInParent<StructuralCellMarker>();
        }

        private bool TrySelectWall(Ray ray, out InteriorElement wall, out RaycastHit hit)
        {
            if(_selectionIndex==null)_selectionIndex=new WallSelection.Index((_nativeElements??Array.Empty<InteriorElement>()).Concat(_elements));
            return WallSelection.TryPick(ray,_selectionIndex,CurrentLevel,out wall,out hit);
        }

        private void RefreshErasePreview()
        {
            SafeDestroy(_previewRoot); _previewRoot = null;
            _previewValid = true; // Obstructions are checked once, when committing the gesture.
            _previewRoot = new GameObject("InsideWallEditor demolition preview");
            _previewRoot.transform.SetParent(_anchor, false);
            foreach (var cell in _previewCells)
                AddCellPreview(cell, _previewBad);
            foreach (var wall in _eraseNativeWalls.Concat(_eraseWindowSurfaces))
            {
                if (wall == null||_eraseStagedNative.ContainsKey(wall.UUID)) continue;
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = "Original wall demolition preview";
                cube.transform.SetParent(_previewRoot.transform, false);
                var bounds = wall.meshFilter.sharedMesh.bounds;
                cube.transform.position = wall.transform.TransformPoint(bounds.center);
                cube.transform.rotation = wall.transform.rotation;
                cube.transform.localScale = Vector3.Scale(bounds.size, wall.transform.lossyScale) + new Vector3(.02f, .02f, .035f);
                cube.layer = LayerHelper.IgnoreRaycastLayerIndex;
                cube.GetComponent<Renderer>().sharedMaterial = _previewBad;
                cube.GetComponent<Collider>().enabled = false;
                SafeDestroy(cube.GetComponent<Collider>());
            }
        }

        private void AddCellPreview(WallCell cell, Material material)
        {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_previewRoot.transform, false);
            cube.transform.localPosition = CellCenter(cell);
            cube.transform.localRotation = Quaternion.Euler(0, cell.Yaw, 0);
            cube.transform.localScale = new Vector3(cell.Length, cell.PhysicalHeight,
                cell.wallVariant == WallVariant.CounterHeightWithTabletop ? WallGeometry.CountertopDepth : WallGeometry.Thickness + .035f);
            cube.layer = LayerHelper.IgnoreRaycastLayerIndex;
            cube.GetComponent<Renderer>().sharedMaterial = material;
            var collider = cube.GetComponent<Collider>();
            collider.enabled = false;
            SafeDestroy(collider);
        }

        private static float NativeWallLength(InteriorElement wall)
            => wall == null ? 0 : wall.meshFilter.sharedMesh.bounds.size.x * Mathf.Abs(wall.transform.lossyScale.x);

        private bool HasNativeMountedItem(InteriorElement wall)
        {
            if (wall == null) return false;
            var bounds = wall.meshFilter.GetComponent<Renderer>().bounds;
            bounds.Expand(.45f);
            return MountedItemBounds().Any(b=>b.Intersects(bounds));
        }

        private void DemolishNativeWall(InteriorElement wall)
        {
            if(wall==null||NativeArchitecture.HeightLevel(wall)!=CurrentLevel)return;
            if (!CanRemoveNative(wall))
            {
                _logger?.Info("[InsideWallEditor] demolition rejected: protected native mesh=" + (wall?.meshFilter?.sharedMesh?.name ?? "none"));
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_native_wall_protected", "This wall assembly is protected. Select a plain wall section or a door."), true); return;
            }
            if (HasNativeMountedItem(wall))
            { _ui?.SetStatus(WallEditorText.Get("insidewalleditor_wall_item_blocked", "Remove wall-mounted items before changing this section."), true); return; }
            var before = _data.GetRemovedNativeWalls(_address);
            if (before.Contains(wall.UUID)) return;
            var after = before.Concat(new[] { wall.UUID }).ToList();
            var cells = _data.GetCells(_address);
            _ui?.SetStatus(WallEditorText.Ready);
            _designer.ExecuteRevertibleAction(new WallEditorAction(this, _address, cells, cells, before, after));
            _logger?.Info("[InsideWallEditor] native demolition requested mesh=" + wall.meshFilter.sharedMesh.name);
        }

        private void CommitErasePreview()
        {
            var before = _data.GetCells(_address);
            var staged=before.Concat(_eraseStagedNative.Values.SelectMany(c=>c)).ToList();
            var selected = staged.Where(cell => _eraseKeys.Contains(cell.Key)&&cell.level==CurrentLevel).ToList();
            string error = null;
            if (selected.Count == 0 && _eraseNativeIds.Count == 0&&_eraseLegacyWindows.Count==0)
                error = WallEditorText.Get("insidewalleditor_select_mod_wall", "Select a wall created by Inside Wall Editor.");
            else if(selected.Any(c=>!CanDemolishCell(c))||_eraseNativeWalls.Any(w=>NativeArchitecture.HeightLevel(w)!=CurrentLevel||!CanRemoveNative(w)))
                error=WallEditorText.Get("insidewalleditor_native_wall_protected","This wall is protected.");
            else if (selected.Any(HasMountedItem) || _eraseNativeWalls.Concat(_eraseWindowSurfaces).Any(HasNativeMountedItem))
                error = WallEditorText.Get("insidewalleditor_wall_item_blocked", "Remove wall-mounted items before changing this section.");
            else if (selected.Any(cell => cell.kind == WallPieceKind.Door && !_eraseWholeKeys.Contains(cell.Key)
                && AccessPoints().Any(p => OccupiesPassage(cell, p))))
                error = PlacementFailureText(WallPlacementFailure.Access);
            else if (selected.Any(cell => cell.kind != WallPieceKind.Wall && HasFurnitureInOpening(cell)))
                error = WallEditorText.Get("insidewalleditor_furniture_blocked", "Move furniture away from this opening first.");
            var after = error == null ? BuildDemolitionBatch(staged.Where(c=>!_eraseWholeKeys.Contains(c.Key)), _eraseKeys) : null;
            var removedBefore = _data.GetRemovedNativeWalls(_address);
            var removedAfter = removedBefore.Concat(_eraseNativeIds).Distinct(StringComparer.Ordinal).ToList();
            var windowsBefore=_data.GetNativeWindows(_address);
            var windowsAfter=windowsBefore.Where(w=>!_eraseLegacyWindows.Contains(w.Key)).ToList();
            if(error==null)PreserveStagedNativePaint(after);
            CancelDrag();
            if (error != null) { _ui?.SetStatus(error, true); return; }
            _ui?.SetStatus(WallEditorText.Ready);
            _designer.ExecuteRevertibleAction(new WallEditorAction(this, _address, before, after, removedBefore, removedAfter,windowsBefore,windowsAfter));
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
            local.x = SnapWallIntersection(local.x);
            local.z = SnapWallIntersection(local.z);
            local.y = Mathf.Round(local.y * 100f) / 100f;
            var multi = InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController;
            level = Mathf.Max(0, multi == null ? 0 : multi.currentHeightIndex);
            var surface=hit.collider.GetComponentInParent<InteriorElement>();
            if(surface!=null&&surface.IsFloor&&NativeArchitecture.HeightLevel(surface)!=level)return false;
            height = ResolveWallHeight(hit.point.y);
            return true;
        }

        private readonly Dictionary<int,float> _wallHeights = new Dictionary<int,float>();
        private InteriorElement[] _nativeWalls;
        private InteriorElement[] NativeWalls => _nativeWalls ??= (_nativeElements ?? Array.Empty<InteriorElement>())
            .Where(e=>e != null && e.IsWall).ToArray();

        private float ResolveWallHeight(float floorWorldY)
        {
            int key = Mathf.RoundToInt(floorWorldY * 10);
            if (_wallHeights.TryGetValue(key, out var cached)) return cached;
            // Use the prevalent complete wall on this floor, not the tallest wall of the building.
            return _wallHeights[key] = NativeWalls
                .Where(e => e != null && e.elementRenderer != null
                    && Mathf.Abs(e.elementRenderer.bounds.min.y - floorWorldY) < .25f)
                .Select(e => e.elementRenderer.bounds.size.y).Where(h => Mathf.Abs(h - 3.5f) < .05f || Mathf.Abs(h - 4.5f) < .05f)
                .GroupBy(h => h > 4 ? 4.5f : 3.5f).OrderByDescending(g => g.Count()).Select(g => g.Key).DefaultIfEmpty(3.5f).First();
        }

        private void RefreshPreview()
        {
            SafeDestroy(_previewRoot);
            _previewRoot = null;
            _previewCells.Clear();
            if (!_dragging || _anchor == null) return;
            _previewCells.AddRange(_dragRectangle
                ? BuildRoomPath(_dragStart, _dragEnd, _dragHeight, _dragLevel, SelectedWallVariant)
                : BuildPath(_dragStart, _dragEnd, _dragHeight, _dragLevel, SelectedWallVariant));
            _drawing?.Hide();
            if (_previewCells.Count == 0) { _ui?.SetStatus(WallEditorText.Ready); return; }
            var existing = _data.GetCells(_address);
            var proposed = _previewCells.Where(c=>!IsCoveredByAddedWalls(c,existing) && !IsCoveredByNativeWall(c)).ToList();
            var rejected = new HashSet<WallCell>();
            var obstacles = new HashSet<Collider>();
            float length = _previewCells.Sum(cell => cell.Length);
            WallPlacementFailure firstFailure = length > 64 ? WallPlacementFailure.TooLong : WallPlacementFailure.None;
            foreach (var cell in proposed)
            {
                var failure = InspectPlacement(cell,existing);
                if (failure == WallPlacementFailure.None) continue;
                rejected.Add(cell);
                if (_placementCollider != null) obstacles.Add(_placementCollider);
                if (firstFailure == WallPlacementFailure.None) firstFailure=failure;
            }
            _accessWarning = false;
            if (firstFailure == WallPlacementFailure.None && proposed.Count != 0)
            {
                if (!AccessAllows(CachedAccess(_dragLevel),proposed,null,null,true)) firstFailure=WallPlacementFailure.Access;
            }
            _previewValid = firstFailure == WallPlacementFailure.None;
            if (!_accessWarning)
            {
                if (!_previewValid) _ui?.SetStatus(PlacementFailureText(firstFailure),true);
                else if (proposed.Count == 0)
                    _ui?.SetStatus(WallEditorText.Get("insidewalleditor_existing", "Every selected cell already contains a wall."),true);
                else _ui?.ShowMeasure(_dragStart,_dragEnd,_dragRectangle,length);
            }
            _previewRoot = new GameObject("InsideWallEditor preview");
            _previewRoot.transform.SetParent(_anchor, false);
            foreach (var obstacle in obstacles) MarkBlocker(obstacle.bounds);
            foreach (var cell in proposed)
            {
                var tint = rejected.Contains(cell) || (rejected.Count == 0 && !_previewValid) ? _previewBad : _previewGood;
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.name = "Wall preview";
                cube.transform.SetParent(_previewRoot.transform, false);
                cube.transform.localPosition = cell.Start + cell.Delta / 2 + Vector3.up * (cell.BodyHeight / 2);
                cube.transform.localRotation = Quaternion.Euler(0, cell.Yaw, 0);
                cube.transform.localScale = new Vector3(cell.Length, cell.BodyHeight, cell.wallVariant==WallVariant.Exterior?.375f:WallGeometry.Thickness);
                cube.layer = LayerHelper.IgnoreRaycastLayerIndex;
                var view = cube.GetComponent<Renderer>();
                view.sharedMaterial = tint;
                view.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                view.receiveShadows = false;
                var collider = cube.GetComponent<Collider>();
                collider.enabled = false;
                SafeDestroy(collider);
                if (cell.wallVariant == WallVariant.CounterHeightWithTabletop)
                {
                    var top = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    top.name = "Countertop preview";
                    top.transform.SetParent(_previewRoot.transform, false);
                    top.transform.localPosition = WallGeometry.CountertopCenter(cell);
                    top.transform.localRotation = Quaternion.Euler(0, cell.Yaw, 0);
                    top.transform.localScale = WallGeometry.CountertopSize(cell);
                    top.layer = LayerHelper.IgnoreRaycastLayerIndex;
                    top.GetComponent<Renderer>().sharedMaterial = tint;
                    SafeDestroy(top.GetComponent<Collider>());
                }
            }
        }

        // Half-metre endpoints preserve the old borders and add the intermediate points.
        internal static float SnapWallIntersection(float coordinate) => Mathf.Round(coordinate * 2) / 2;

        internal static List<WallCell> BuildPath(Vector3 start, Vector3 end, float height, int level)
            => BuildPath(start, end, height, level, WallVariant.FullHeight);

        internal static List<WallCell> BuildPath(Vector3 start, Vector3 end, float height, int level, WallVariant wallVariant)
        {
            start.x = SnapWallIntersection(start.x); start.z = SnapWallIntersection(start.z);
            end.x = SnapWallIntersection(end.x); end.z = SnapWallIntersection(end.z);
            float dx = end.x - start.x, dz = end.z - start.z;
            float ax = Mathf.Abs(dx), az = Mathf.Abs(dz);
            bool diagonal = Mathf.Min(ax, az) > Mathf.Max(ax, az) * .41421356f;
            int axis = diagonal ? (dx * dz > 0 ? 2 : 3) : ax >= az ? 0 : 1;
            var step = axis == 0 ? Vector3.right : axis == 1 ? Vector3.forward : new Vector3(1,0,axis == 2 ? 1 : -1);
            float run = diagonal ? SnapWallIntersection((ax + az) / 2) : Mathf.Max(ax, az);
            var origin = start;
            if ((axis == 1 ? dz : dx) < 0) origin -= step * run;
            var cells = new List<WallCell>();
            for (float offset = 0; offset < run && cells.Count < 129; offset += .5f)
            {
                var point = origin + step * offset;
                cells.Add(new WallCell { x = point.x, z = point.z, axis = axis, half = true,
                    level = level, y = start.y, height = height, kind = WallPieceKind.Wall, wallVariant = wallVariant });
            }
            return cells;
        }

        internal static List<WallCell> BuildRoomPath(Vector3 start, Vector3 end, float height, int level)
            => BuildRoomPath(start, end, height, level, WallVariant.FullHeight);

        internal static List<WallCell> BuildRoomPath(Vector3 start, Vector3 end, float height, int level, WallVariant wallVariant)
        {
            // A flat rectangle remains a line. Cap the entire perimeter before allocating previews.
            if (Mathf.Abs(start.x - end.x) < .01f || Mathf.Abs(start.z - end.z) < .01f)
                return BuildPath(start, end, height, level, wallVariant);
            var corner = new Vector3(end.x, start.y, start.z);
            var opposite = new Vector3(start.x, start.y, end.z);
            var corners = new[] { start, corner, new Vector3(end.x, start.y, end.z), opposite, start };
            var cells = new List<WallCell>();
            for (int i = 0; i < 4 && cells.Count < 129; i++)
                cells.AddRange(BuildPath(corners[i], corners[i + 1], height, level, wallVariant).Take(129 - cells.Count));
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
            // Geometry, furniture or the player may have changed since the last
            // pointer movement. The release must validate the current scene.
            _mountedBoundsFrame = -1;
            Physics.SyncTransforms();
            var before = _data.GetCells(_address);
            WallCell rejected = null;
            WallPlacementFailure failure = _previewCells.Sum(cell => cell.Length) > 64 ? WallPlacementFailure.TooLong : WallPlacementFailure.None;
            if (failure == WallPlacementFailure.None)
            {
                foreach (var cell in _previewCells)
                {
                    failure = InspectPlacement(cell,before);
                    if (failure != WallPlacementFailure.None) { rejected = cell; break; }
                }
            }
            if (failure != WallPlacementFailure.None)
            {
                _ui?.SetStatus(PlacementFailureText(failure), true);
                _logger?.Info("[InsideWallEditor] wall placement rejected token=" + _addressToken
                    + " cell=" + (rejected == null ? "n/a" : rejected.Key) + " reason=" + failure
                    + " detail=" + _placementBlocker);
                CancelDrag();
                return;
            }
            var nativeKeys = _previewCells.Where(IsCoveredByNativeWall).Select(cell => cell.Key);
            var after = BuildWallAdditionState(before, _previewCells, nativeKeys);
            int addedCount = after.Count - before.Count;
            if (addedCount == 0)
            {
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_existing", "Every selected cell already contains a wall."), true);
                CancelDrag();
                return;
            }
            CancelDrag();
            _ui?.SetStatus(WallEditorText.Ready);
            _designer.ExecuteRevertibleAction(new WallEditorAction(this, _address, before, after));
        }

        internal static List<WallCell> BuildWallAdditionState(IEnumerable<WallCell> cells, IEnumerable<WallCell> planned,
            IEnumerable<string> nativeCoveredKeys)
        {
            var after = cells.Select(cell => cell.Clone()).ToList();
            var occupied = new HashSet<string>(after.SelectMany(cell => cell.OccupiedKeys()), StringComparer.Ordinal);
            occupied.UnionWith(nativeCoveredKeys);
            foreach (var cell in planned)
                if (occupied.Add(cell.Key) && !IsCoveredByAddedWalls(cell, after)) after.Add(cell.Clone());
            return after;
        }

        private static Vector2 AddedWallCoverage(WallCell cell, WallCell existing)
        {
            if (existing.level != cell.level || existing.axis != cell.axis || Mathf.Abs(existing.y - cell.y) > .05f
                || existing.PhysicalHeight + .01f < cell.PhysicalHeight) return Vector2.zero;
            var direction = cell.Step.normalized;
            var offset = existing.Start - cell.Start;
            if (Vector3.Cross(offset, direction).magnitude > .01f) return Vector2.zero;
            float start = Vector3.Dot(offset, direction) / cell.Length;
            return new Vector2(Mathf.Clamp01(start), Mathf.Clamp01(start + existing.Length / cell.Length));
        }

        private static bool IsCoveredByAddedWalls(WallCell cell, IEnumerable<WallCell> existing)
            => HasCompleteCoverage(existing.Select(wall => AddedWallCoverage(cell, wall)));

        private static bool HasCompleteCoverage(IEnumerable<Vector2> ranges)
        {
            float end = 0;
            foreach (var interval in ranges.Where(i => i.y > i.x).OrderBy(i => i.x))
            {
                if (interval.x > end + .01f) return false;
                end = Mathf.Max(end, interval.y);
                if (end >= .99f) return true;
            }
            return false;
        }

        private void ModifyClickedCell()
        {
            var camera = Camera.main;
            if (camera == null) return;
            var ray = camera.ScreenPointToRay(InputActionHelper.GetCursorPosition());
            bool hitWall = TrySelectWall(ray, out var selectedWall, out var hit);
            // Vanilla door leaves intentionally have no solid collider. Select their opening
            // without adding an invisible physical barrier or changing the native trigger.
            var door = SelectDoor(ray, hitWall ? hit.distance : 100f);
            if (_mode == WallEditorMode.Door && MovingDoors)
            {
                var surface = door != null
                    ? door.GetComponentsInChildren<InteriorElement>(true).FirstOrDefault(e => e.IsWall)
                    : selectedWall;
                ClickDoorMove(surface, hit.point);
                return;
            }
            if (_mode == WallEditorMode.Window && MovingWindows)
            {
                if (door == null && hitWall) ClickWindowMove(selectedWall, hit.point);
                else ShowWindowMoveTarget();
                return;
            }
            if (door != null) { ModifyStructuralCell(door); return; }
            if (!hitWall)
            {
                _logger?.Info("[InsideWallEditor] construction selection missed: mode=" + _mode
                    + " nativeSurfaces=" + (_nativeElements?.Length ?? 0));
                _ui?.SetStatus(WallEditorText.Get("insidewalleditor_select_wall",
                    "Select an added wall or door."), true);
                return;
            }
            var nativeWindow = selectedWall.GetComponentInParent<NativeWindowMarker>();
            if (nativeWindow != null && _mode == WallEditorMode.Demolish)
            {
                RemoveNativeWindow(nativeWindow.WindowKey);
                return;
            }
            var marker = selectedWall.GetComponentInParent<StructuralCellMarker>();
            if (marker != null && !string.IsNullOrEmpty(marker.CellKey))
            {
                ModifyStructuralCell(marker);
                return;
            }
            if (_mode == WallEditorMode.Door || _mode == WallEditorMode.Window)
            {
                ModifyOpening(null, selectedWall, hit.point);
                return;
            }
            if (_mode == WallEditorMode.Demolish)
            {
                var sourceMarker = selectedWall.GetComponentInParent<NativeWallSourceMarker>();
                if (sourceMarker != null && RemoveNativeWindowAt(sourceMarker.SourceUuid, hit.point)) return;
                if (sourceMarker != null || selectedWall.IsWall)
                {
                    DemolishNativeWall(selectedWall);
                    return;
                }
            }
            _ui?.SetStatus(WallEditorText.Get("insidewalleditor_select_mod_wall",
                "Doors and demolition apply to structures created by Inside Wall Editor."), true);
        }

        private StructuralCellMarker SelectDoor(Ray ray, float maximumDistance)
        {
            StructuralCellMarker nearest = null;
            foreach (var element in _elements)
            {
                if (element == null || !element.gameObject.activeInHierarchy||NativeArchitecture.HeightLevel(element)!=CurrentLevel) continue;
                var marker = element.GetComponentInParent<StructuralCellMarker>();
                if (marker?.Cell?.kind != WallPieceKind.Door) continue;
                var localRay = new Ray(marker.transform.InverseTransformPoint(ray.origin), marker.transform.InverseTransformDirection(ray.direction));
                float openingHeight = marker.Cell.OpeningHeight;
                if (!new Bounds(new Vector3(0,openingHeight/2,0),new Vector3(marker.Cell.span,openingHeight,.15f)).IntersectRay(localRay,out var distance)) continue;
                var point = marker.transform.TransformPoint(localRay.GetPoint(distance));
                float worldDistance = Vector3.Distance(ray.origin,point);
                if (worldDistance >= maximumDistance) continue;
                maximumDistance = worldDistance; nearest = marker;
            }
            return nearest;
        }

        internal void SelectDoorMove()
        {
            CancelDrag();
            MovingDoors = true;
            _ui?.SetMode(_mode);
        }

        private void ClickDoorMove(InteriorElement wall, Vector3 hitPoint)
        {
            if (wall == null || NativeArchitecture.HeightLevel(wall) != CurrentLevel)
            {
                ShowDoorMoveTarget();
                return;
            }
            var cell = wall.GetComponentInParent<StructuralCellMarker>()?.Cell;
            if (_movingDoor != null)
            {
                if (cell != null && cell.kind != WallPieceKind.Wall || wall.GetComponentInParent<NativeWindowMarker>() != null)
                {
                    ShowDoorMoveTarget();
                    return;
                }
                var action = PlanOpening(cell, cell == null ? wall : null, hitPoint, _movingDoor, _movingDoorFrame);
                if (action == null) return;
                _ui?.SetStatus(WallEditorText.Ready);
                _designer.ExecuteRevertibleAction(action);
                return;
            }
            var frame = cell == null ? wall : null;
            if (frame != null) cell = DescribeNativeDoor(frame);
            if (cell?.kind != WallPieceKind.Door || cell.doorVariant == DoorVariant.Garage || ExteriorCell(cell))
            {
                ShowDoorMoveTarget();
                return;
            }
            if (!CanCloseOpening(cell, frame)) return;
            _movingDoor = cell;
            _movingDoorFrame = frame;
            _previewRoot = new GameObject("InsideWallEditor door to move");
            _previewRoot.transform.SetParent(_anchor, false);
            AddCellPreview(cell, _previewGood);
            _ui?.SetStatus(WallEditorText.Ready);
        }

        private void ShowDoorMoveTarget()
        {
            if (_movingDoor == null)
                OpeningFailure("insidewalleditor_move_door_source", "Select an interior door or doorway.");
            else
                OpeningFailure("insidewalleditor_move_door_destination", "Choose a clear partition of the same height.");
        }

        private WallCell DescribeNativeDoor(InteriorElement frame)
        {
            if (!NativeWallRemoval.IsInteriorDoor(frame) || !frame.gameObject.activeInHierarchy
                || !_nativeElements.Contains(frame) || NativeArchitecture.HeightLevel(frame) != CurrentLevel) return null;
            var sections = ModuleSections(frame);
            bool wide = frame.meshFilter.sharedMesh.name.StartsWith("SM_Partition_DoubleDoor_", StringComparison.Ordinal);
            if (sections == null || sections.Count != (wide ? 3 : 1) || sections[0].half) return null;
            var cell = sections[0];
            cell.kind = WallPieceKind.Door;
            cell.doorVariant = wide ? DoorVariant.DoubleOpen : DoorVariant.Hinged;
            cell.span = sections.Count;
            if (cell.axis > 1) cell.diagonalLength = sections.Count;
            return cell;
        }

        private void ClickWindowMove(InteriorElement wall, Vector3 hitPoint)
        {
            var cell = wall.GetComponentInParent<StructuralCellMarker>()?.Cell;
            var legacy = wall.GetComponentInParent<NativeWindowMarker>();
            if (_movingWindow != null)
            {
                if (legacy != null || cell != null && cell.kind != WallPieceKind.Wall)
                {
                    ShowWindowMoveTarget();
                    return;
                }
                var action = PlanOpening(cell, cell == null ? wall : null, hitPoint, _movingWindow, _movingLegacyWindow);
                if (action == null) return;
                _ui?.SetStatus(WallEditorText.Ready);
                _designer.ExecuteRevertibleAction(action);
                return;
            }

            if (legacy != null)
            {
                string uuid = wall.GetComponentInParent<NativeWallSourceMarker>()?.SourceUuid;
                var native = NativeElement(uuid);
                cell = DescribeLegacyWindow(native);
            }
            if (cell?.kind != WallPieceKind.Window || cell.level != CurrentLevel)
            {
                ShowWindowMoveTarget();
                return;
            }
            var legacySurface = legacy == null ? null : wall;
            if (!CanCloseOpening(cell, legacySurface)) return;
            _movingWindow = cell;
            _movingLegacyWindow = legacySurface;
            _previewRoot = new GameObject("InsideWallEditor window to move");
            _previewRoot.transform.SetParent(_anchor, false);
            AddCellPreview(cell, _previewGood);
            _ui?.SetStatus(WallEditorText.Ready);
        }

        private WallCell DescribeLegacyWindow(InteriorElement native)
        {
            if (native == null) return null;
            var sections = NativeSections(native, NativeArchitecture.IsExterior(native), false);
            if (sections == null) return null;
            var cell = sections[0];
            cell.kind = WallPieceKind.Window;
            cell.span = sections.Count;
            if (cell.axis > 1) cell.diagonalLength = sections.Count;
            return cell;
        }

        private bool CanCloseOpening(WallCell cell, InteriorElement nativeSurface)
        {
            if (nativeSurface != null ? HasNativeMountedItem(nativeSurface) : HasMountedItem(cell))
            {
                OpeningFailure("insidewalleditor_wall_item_blocked", "Remove wall-mounted items before changing this section.");
                return false;
            }
            if (cell.kind == WallPieceKind.Door && AccessPoints().Any(p => OccupiesPassage(cell, p)))
            {
                _ui?.SetStatus(PlacementFailureText(WallPlacementFailure.Access), true);
                return false;
            }
            if (!HasFurnitureInOpening(cell)) return true;
            OpeningFailure("insidewalleditor_furniture_blocked", "Move furniture away from this opening first.");
            return false;
        }

        private void ShowWindowMoveTarget()
        {
            if (_movingWindow == null)
                OpeningFailure("insidewalleditor_move_window_source", "Select a window placed with Inside Wall Editor.");
            else
                OpeningFailure("insidewalleditor_move_window_destination", "Choose a clear exterior wall of the same height.");
        }

        private void ModifyStructuralCell(StructuralCellMarker marker)
        {
            var before = _data.GetCells(_address);
            var selected = before.FirstOrDefault(cell => cell.Key == marker.CellKey);
            if (selected == null||selected.level!=CurrentLevel) return;
            if (_mode == WallEditorMode.Demolish && !CanDemolishCell(selected))
            {
                OpeningFailure("insidewalleditor_native_wall_protected", "This perimeter wall is protected. Only exterior windows can be added here.");
                return;
            }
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
                ModifyOpening(selected, null, Vector3.zero);
                return;
            }
            _designer.ExecuteRevertibleAction(new WallEditorAction(this, _address, before, after));
            _ui?.SetStatus(WallEditorText.Ready);
        }

        private InteriorElement NativeSource(WallCell cell) => NativeElement(cell?.sourceUuid);

        private InteriorElement NativeElement(string id)
        {
            if (id == null || _nativeElements == null) return null;
            // Keep the first native owner, as in the original hierarchy scan.
            // A large house can have thousands of floor pieces for a few walls.
            if (_nativeByUuid == null)
            {
                _nativeByUuid = new Dictionary<string, InteriorElement>(StringComparer.Ordinal);
                foreach (var element in _nativeElements)
                    if (element != null && element.UUID != null && !_nativeByUuid.ContainsKey(element.UUID))
                        _nativeByUuid.Add(element.UUID, element);
            }
            return _nativeByUuid.TryGetValue(id, out var owner) && owner != null ? owner : null;
        }

        private bool ExteriorCell(WallCell cell)
        {
            var source = NativeSource(cell);
            return cell?.wallVariant == WallVariant.Exterior || source != null && NativeArchitecture.IsExterior(source);
        }

        private bool CanDemolishCell(WallCell cell)
            => IsHouse || !NativeWallRemoval.IsPerimeter(NativeSource(cell)) || cell.kind == WallPieceKind.Window
                || SupportsGarageDoorBuilding && cell.kind == WallPieceKind.Door && cell.doorVariant == DoorVariant.Garage
                    && ExteriorCell(cell) && GarageDoorRules.SupportsWallHeight(cell.height);

        private HashSet<string> PerimeterWindowSources(IEnumerable<WallCell> cells)
        {
            var windows = cells.Where(cell => cell.kind == WallPieceKind.Window && ExteriorCell(cell)).ToArray();
            var result = new HashSet<string>(StringComparer.Ordinal);
            if (windows.Length == 0) return result;
            foreach (var source in _nativeElements.Where(NativeWallRemoval.IsPerimeter))
            {
                var sections = NativeSections(source, true, false);
                if (sections != null && sections.Any(section => windows.Any(window =>
                    window.Overlaps(section)))) result.Add(source.UUID);
            }
            return result;
        }

        private void RestoreProtectedPerimeterEdits()
        {
            if (IsHouse) return;
            var cells = _data.GetCells(_address);
            var allowed = PerimeterWindowSources(cells);
            allowed.UnionWith(GarageDoorSourceIds(cells));
            var protectedIds = new HashSet<string>(_nativeElements.Where(NativeWallRemoval.IsPerimeter)
                .Where(wall => !allowed.Contains(wall.UUID)).Select(wall => wall.UUID));
            var removed = _data.GetRemovedNativeWalls(_address);
            var repaired = cells.Where(cell => cell.sourceUuid != null && protectedIds.Contains(cell.sourceUuid)).ToArray();
            // Preserve the footprint as walls when an old forbidden door was next to
            // a retained window; never recreate a door in a protected perimeter.
            var forbiddenDoors = cells.Where(cell => cell.kind == WallPieceKind.Door
                && NativeWallRemoval.IsPerimeter(NativeSource(cell)) && !allowed.Contains(cell.sourceUuid)).ToArray();
            if (repaired.Length == 0 && forbiddenDoors.Length == 0 && !removed.Any(protectedIds.Contains)) return;
            cells.RemoveAll(cell => repaired.Contains(cell) || forbiddenDoors.Contains(cell));
            foreach (var door in forbiddenDoors.Where(door => !protectedIds.Contains(door.sourceUuid))) cells.AddRange(door.SplitWall());
            _data.Replace(_address, cells);
            _data.ReplaceRemovedNativeWalls(_address, removed.Where(id => !protectedIds.Contains(id)));
            _logger?.Info("[InsideWallEditor] restored protected perimeter edits: cells=" + repaired.Length + " doors=" + forbiddenDoors.Length);
        }

        // Stage complete native modules as metre sections. Only modules actually
        // consumed by the opening are replaced; unused neighbours stay native.
        private List<WallCell> NativeSections(InteriorElement wall, bool forWindow = false, bool requireActive = true,
            bool allowGaragePerimeter = false)
        {
            if ((!NativeWallRemoval.CanHostOpening(wall, forWindow, IsHouse)
                    && !(allowGaragePerimeter && CanHostGaragePerimeter(wall)))
                || (requireActive && !wall.gameObject.activeInHierarchy)) return null;
            return ModuleSections(wall);
        }

        private List<WallCell> ModuleSections(InteriorElement wall)
        {
            var bounds = _junctions?.OriginalBounds(wall) ?? wall.meshFilter.sharedMesh.bounds;
            // The native module pivot is .5 m off the construction line. Facade trim
            // shifts the mesh bounds centre; it must not shift that construction line.
            Vector3 start = _anchor.InverseTransformPoint(wall.transform.TransformPoint(new Vector3(bounds.min.x, bounds.min.y, -.5f)));
            Vector3 end = _anchor.InverseTransformPoint(wall.transform.TransformPoint(new Vector3(bounds.max.x, bounds.min.y, -.5f)));
            var delta = end - start;
            bool diagonal = Mathf.Abs(delta.x) > .02f && Mathf.Abs(delta.z) > .02f;
            int axis = diagonal ? (delta.x * delta.z > 0 ? 2 : 3) : Mathf.Abs(delta.x) > Mathf.Abs(delta.z) ? 0 : 1;
            if ((diagonal ? Mathf.Abs(Mathf.Abs(delta.x) - Mathf.Abs(delta.z))
                : Mathf.Abs(axis == 0 ? delta.z : delta.x)) > .02f || Mathf.Abs(delta.y) > .02f) return null;
            bool half = !diagonal && Mathf.Abs(delta.magnitude - .5f) <= .02f;
            int span = half ? 1 : Mathf.RoundToInt(delta.magnitude);
            if (span < 1 || span > 4 || !half && Mathf.Abs(delta.magnitude - span) > .02f) return null;
            if ((axis == 1 ? delta.z : delta.x) < 0) { var swap = start; start = end; end = swap; }
            float x = diagonal ? start.x : Mathf.Round(start.x * 2) / 2, z = diagonal ? start.z : Mathf.Round(start.z * 2) / 2;
            if (Mathf.Abs(x - start.x) > .02f || Mathf.Abs(z - start.z) > .02f) return null;
            float height = _anchor.InverseTransformVector(wall.transform.TransformVector(Vector3.up * bounds.size.y)).magnitude;
            var result = new List<WallCell>();
            var step = axis == 0 ? Vector3.right : axis == 1 ? Vector3.forward
                : new Vector3(1, 0, axis == 2 ? 1 : -1).normalized;
            for (int i = 0; i < span; i++) result.Add(new WallCell {
                x = x + step.x * i, z = z + step.z * i, y = start.y, diagonalLength = diagonal ? 1 : 0,
                axis = axis, level = NativeArchitecture.HeightLevel(wall), height = height,
                sourceUuid = wall.UUID, kind = WallPieceKind.Wall, half = half,
                wallVariant = NativeArchitecture.IsExterior(wall) ? WallVariant.Exterior : WallVariant.FullHeight
            });
            return result;
        }

        private void OpeningFailure(string key, string fallback)
        {
            _logger?.Info("[InsideWallEditor] opening rejected: mode=" + _mode + " variant="
                + (_mode == WallEditorMode.Window ? SelectedWindowVariant.ToString() : SelectedDoorVariant.ToString()) + " reason=" + key);
            _ui?.SetStatus(WallEditorText.Get(key, fallback), true);
        }

        private void ModifyOpening(WallCell selected, InteriorElement original, Vector3 hitPoint)
        {
            var action = PlanOpening(selected, original, hitPoint);
            if (action == null) return;
            _ui?.SetStatus(WallEditorText.Ready);
            _designer.ExecuteRevertibleAction(action);
        }

        private WallEditorAction PlanOpening(WallCell selected, InteriorElement original, Vector3 hitPoint,
            WallCell moved = null, InteriorElement movingSurface = null)
        {
            bool window = _mode == WallEditorMode.Window;
            var doorVariant = moved?.doorVariant ?? SelectedDoorVariant;
            bool garageDoor = !window && doorVariant == DoorVariant.Garage;
            var before = _data.GetCells(_address);
            string legacyKey = window ? movingSurface?.GetComponentInParent<NativeWindowMarker>()?.WindowKey : null;
            var legacySource = legacyKey == null ? null : NativeSource(moved);
            var nativeDoor = !window && movingSurface != null ? DescribeNativeDoor(movingSurface) : null;
            if (movingSurface != null && legacyKey == null && (nativeDoor == null || nativeDoor.Key != moved?.Key)) return null;
            if (moved != null && movingSurface == null)
            {
                string sourceKey = moved.Key;
                var kind = window ? WallPieceKind.Window : WallPieceKind.Door;
                moved = before.FirstOrDefault(cell => cell.Key == sourceKey && cell.kind == kind && cell.level == CurrentLevel);
                if (moved == null) return null;
            }
            if (moved != null && !window && (garageDoor || ExteriorCell(moved))) return null;
            if (moved != null && !CanCloseOpening(moved, movingSurface)) return null;
            var variant = moved?.windowVariant ?? SelectedWindowVariant;
            var staged = moved != null && movingSurface == null ? BuildDemolitionState(before, moved.Key)
                : before.Select(cell => cell.Clone()).ToList();
            if (nativeDoor != null) staged.AddRange(nativeDoor.SplitWall());
            var stagedModules = new Dictionary<string, List<WallCell>>(StringComparer.Ordinal);
            if (original != null)
            {
                if (window && !NativeArchitecture.IsExterior(original))
                { OpeningFailure("insidewalleditor_window_exterior", "Windows can only be placed on exterior walls."); return null; }
                var sections = NativeSections(original, window, true, garageDoor);
                if (sections == null)
                {
                    var mesh = original.meshFilter?.sharedMesh;
                    _logger?.Info("[InsideWallEditor] native opening target rejected: mesh=" + (mesh?.name ?? "none")
                        + " bounds=" + (mesh?.bounds.ToString() ?? "none")
                        + " localPosition=" + _anchor.InverseTransformPoint(original.transform.position)
                        + " localScale=" + original.transform.localScale + " exterior=" + NativeArchitecture.IsExterior(original)
                        + " plainModule=" + NativeWallRemoval.IsPlainModule(original));
                    OpeningFailure("insidewalleditor_native_wall_protected", "This wall assembly is protected. Select a plain wall section."); return null;
                }
                var localHit = _anchor.InverseTransformPoint(hitPoint);
                selected = sections.OrderBy(cell => Mathf.Abs(Vector3.Dot(localHit - cell.Start, cell.Step.normalized) - cell.Length / 2)).First();
            }
            if (selected == null || selected.level != CurrentLevel) return null;
            if (!selected.IsFullHeight)
            { OpeningFailure("insidewalleditor_counter_no_openings", "Counter-height walls do not accept doors or windows."); return null; }
            if (window && !ExteriorCell(selected))
            { OpeningFailure("insidewalleditor_window_exterior", "Windows can only be placed on exterior walls."); return null; }
            if (moved != null && (selected.kind != WallPieceKind.Wall || Mathf.Abs(moved.height - selected.height) > .05f
                || !window && ExteriorCell(selected)))
            {
                if (window) ShowWindowMoveTarget(); else ShowDoorMoveTarget();
                return null;
            }
            if (window && !NativeArchitecture.WindowFitsHeight(variant, selected.height))
            {
                OpeningFailure(variant == WindowVariant.FullHeight
                    ? "insidewalleditor_window_tall_required" : "insidewalleditor_window_low_required",
                    "This window requires walls matching its native height.");
                return null;
            }
            if (garageDoor && !SupportsGarageDoorBuilding)
            {
                OpeningFailure("insidewalleditor_garage_building", "Garage doors can only be added to residential buildings."); return null;
            }
            if (garageDoor && !ExteriorCell(selected))
            {
                OpeningFailure("insidewalleditor_garage_exterior", "Garage doors require an exterior wall."); return null;
            }
            if (garageDoor && !GarageDoorRules.SupportsWallHeight(selected.height))
            {
                _logger?.Info("[InsideWallEditor] garage door wall height unsupported: height=" + selected.height
                    + " buildingType=" + (InstanceBehavior<BuildingManager>.IsInitialized
                        ? InstanceBehavior<BuildingManager>.Instance.building?.BuildingType ?? "none" : "none"));
                OpeningFailure("insidewalleditor_garage_height", "Garage doors support 3.5 m and 4.5 m exterior walls."); return null;
            }
            if (!window && !IsHouse && NativeWallRemoval.IsPerimeter(NativeSource(selected)) && !garageDoor)
            { OpeningFailure("insidewalleditor_native_wall_protected", "This perimeter wall is protected. Only exterior windows can be added here."); return null; }
            bool exterior = ExteriorCell(selected);
            foreach (var source in _nativeElements)
            {
                var sections = NativeSections(source, window, source != legacySource, garageDoor);
                if (sections == null || NativeArchitecture.IsExterior(source) != exterior
                    || sections[0].axis != selected.axis || sections[0].level != selected.level
                    || Mathf.Abs(sections[0].y - selected.y) > .01f || Mathf.Abs(sections[0].height - selected.height) > .01f
                    || !selected.SameLine(sections[0])
                    || sections.Any(cell => staged.Any(cell.Overlaps))) continue;
                stagedModules[source.UUID] = sections;
                staged.AddRange(sections);
            }
            int span = window ? moved?.span ?? NativeArchitecture.WindowSpan(selected.height, variant) : WallCell.DoorSpan(doorVariant);
            string reason = window ? "insidewalleditor_window_space"
                : garageDoor ? "insidewalleditor_garage_required" : "insidewalleditor_door_space";
            // Some stores (C2) use only half-metre modules. Try both halves
            // of a metre so the last section in a run is also selectable.
            var offsets = Enumerable.Range(0, span).OrderBy(i => Mathf.Abs(i - span / 2)).Select(i => (float)i);
            if (selected.half && !window) offsets = offsets.Concat(offsets.Select(i => i + .5f));
            foreach (float offset in offsets)
            {
                var after = window ? BuildWindowOpening(staged, selected.Key, (int)offset, variant, span)
                    : BuildDoorAtOffset(staged, selected.Key, doorVariant, offset);
                if (after == null) continue;
                var opening = after.First(cell => cell.kind == (window ? WallPieceKind.Window : WallPieceKind.Door) && cell.Overlaps(selected));
                var affected = staged.Where(cell => cell.Overlaps(opening) || cell.Overlaps(selected)).ToArray();
                var changedKeys = new HashSet<string>(affected.Select(cell => cell.Key));
                if (affected.Any(cell => ExteriorCell(cell) != exterior)) continue;
                var consumedIds = new HashSet<string>(affected.Where(cell => cell.sourceUuid != null && stagedModules.ContainsKey(cell.sourceUuid)).Select(cell => cell.sourceUuid));
                var consumedWalls = _nativeElements.Where(wall => wall != null && consumedIds.Contains(wall.UUID)).ToArray();
                if (affected.Any(HasMountedItem) || consumedWalls.Any(HasNativeMountedItem))
                { reason = "insidewalleditor_wall_item_blocked"; continue; }
                if (HasFurnitureInOpening(opening))
                { reason = "insidewalleditor_furniture_blocked"; continue; }
                var replacedWalls = consumedWalls;
                if (moved != null)
                {
                    opening.flip = moved.flip;
                    if (moved.Overlaps(opening))
                    {
                        if (movingSurface != null) replacedWalls = consumedWalls.Append(movingSurface).ToArray();
                        else changedKeys.Add(moved.Key);
                    }
                }
                if (HasObstructingWall(opening, changedKeys, replacedWalls))
                { reason = "insidewalleditor_door_wall_blocked"; continue; }
                after.RemoveAll(cell => cell.sourceUuid != null && stagedModules.ContainsKey(cell.sourceUuid) && !consumedIds.Contains(cell.sourceUuid));
                if (legacyKey == null && SameDoorState(before, after)) return null;
                var removedBefore = _data.GetRemovedNativeWalls(_address);
                var removedAfter = removedBefore.Concat(consumedIds).Distinct().ToList();
                if (nativeDoor != null) removedAfter.Add(nativeDoor.sourceUuid);
                var windowsBefore = legacyKey == null ? null : _data.GetNativeWindows(_address);
                var windowsAfter = windowsBefore?.Where(entry => entry.Key != legacyKey);
                return new WallEditorAction(this, _address, before, after, removedBefore, removedAfter, windowsBefore, windowsAfter);
            }
            OpeningFailure(reason, "The opening needs enough clear, consecutive wall sections of the same height.");
            return null;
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
                after.Remove(target);
                after.AddRange(target.SplitWall());
            }
            return after;
        }

        internal static List<WallCell> BuildDemolitionBatch(IEnumerable<WallCell> cells, IEnumerable<string> cellKeys)
        {
            var keys = new HashSet<string>(cellKeys, StringComparer.Ordinal);
            var after = new List<WallCell>();
            foreach (var cell in cells)
            {
                if (!keys.Contains(cell.Key)) after.Add(cell.Clone());
                else if (cell.kind != WallPieceKind.Wall) after.AddRange(cell.SplitWall());
            }
            return after;
        }

        // A wide opening is centred on the clicked section. Narrowing it restores its
        // outer wall sections; the central opening stays at the same location.
        internal static List<WallCell> BuildDoorState(IEnumerable<WallCell> cells, string cellKey, DoorVariant variant, int? preferredOffset = null)
            => BuildDoorAtOffset(cells, cellKey, variant, preferredOffset);

        private static List<WallCell> BuildDoorAtOffset(IEnumerable<WallCell> cells, string cellKey, DoorVariant variant, float? preferredOffset)
        {
            if (!Enum.IsDefined(typeof(DoorVariant), variant)) return null;
            var after = cells.Select(cell => cell.Clone()).ToList();
            var selected = after.FirstOrDefault(cell => cell.Key == cellKey);
            if (selected == null || selected.kind == WallPieceKind.Window || !selected.IsFullHeight) return null;
            if (selected.kind == WallPieceKind.Door && selected.doorVariant == variant)
            {
                if (variant != DoorVariant.EmptyFrame) selected.flip = !selected.flip;
                return after;
            }
            if (selected.axis > 1) return BuildDiagonalOpening(after, selected, WallPieceKind.Door,
                WallCell.DoorSpan(variant), variant, WindowVariant.Classic, (int)(preferredOffset ?? WallCell.DoorSpan(variant) / 2));
            after.Remove(selected);
            var wallParts = selected.SplitWall().ToList();
            after.AddRange(wallParts);
            var centre = wallParts[wallParts.Count / 2];
            int span = WallCell.DoorSpan(variant);
            foreach (float offset in preferredOffset.HasValue ? new[] { preferredOffset.Value } : new float[] { span / 2, 0, span - 1 }.Distinct())
            {
                var opening = centre.Clone();
                opening.x -= opening.axis == 0 ? offset : 0;
                opening.z -= opening.axis == 1 ? offset : 0;
                opening.kind = WallPieceKind.Door; opening.doorVariant = variant; opening.span = span; opening.half = false;
                var keys = new HashSet<string>(opening.OccupiedKeys());
                var consumed = after.Where(cell => cell.OccupiedKeys().Any(keys.Contains)).ToArray();
                if (!ConsumeOpeningSections(after, consumed, keys, opening)) continue;
                opening.Validate(); after.Add(opening);
                return after;
            }
            return null;
        }

        private static bool SameDoorState(List<WallCell> before, List<WallCell> after)
            => before.Count == after.Count && before.All(a => after.Any(b => a.Key == b.Key && a.kind == b.kind
                && a.span == b.span && a.half == b.half && a.diagonalLength == b.diagonalLength
                && a.doorVariant == b.doorVariant && a.windowVariant == b.windowVariant && a.flip == b.flip));

        private static List<WallCell> BuildDiagonalOpening(List<WallCell> cells, WallCell selected,
            WallPieceKind kind, int width, DoorVariant door, WindowVariant window, int offset)
        {
            cells.Remove(selected);
            cells.AddRange(selected.SplitWall());
            var direction = selected.Step.normalized;
            // Use physical metres along the wall, independent of the half-metre X/Z grid.
            float preferred = selected.kind == WallPieceKind.Wall ? -offset : (selected.Length - width) / 2;
            var candidates = new[] { preferred, selected.Length - width }
                .Concat(cells.Where(selected.SameLine).Select(cell => Vector3.Dot(cell.Start - selected.Start, direction)))
                .Distinct().OrderBy(distance => Mathf.Abs(distance - preferred));
            foreach (float distance in candidates)
            {
                var opening = selected.Clone();
                var start = selected.Start + direction * distance;
                opening.x = start.x; opening.z = start.z; opening.half = false;
                opening.diagonalLength = width; opening.span = width;
                opening.kind = kind; opening.doorVariant = door; opening.windowVariant = window; opening.flip = false;
                if (!opening.Overlaps(selected)) continue;
                var consumed = cells.Where(opening.Overlaps).ToArray();
                if (consumed.Any(cell => cell.kind != WallPieceKind.Wall || !cell.IsFullHeight
                    || Mathf.Abs(cell.height - opening.height) > .01f)
                    || !HasCompleteCoverage(consumed.Select(cell => AddedWallCoverage(opening, cell)))) continue;
                var after = cells.Except(consumed).Select(cell => cell.Clone()).ToList();
                foreach (var cell in consumed)
                {
                    float cutStart = Vector3.Dot(opening.Start - cell.Start, direction);
                    float cutEnd = cutStart + width;
                    if (cutStart > .001f) after.Add(cell.WallSlice(0, cutStart));
                    if (cell.Length - cutEnd > .001f) after.Add(cell.WallSlice(cutEnd, cell.Length - cutEnd));
                }
                opening.Validate(); after.Add(opening);
                return after;
            }
            return null;
        }

        private static bool ConsumeOpeningSections(List<WallCell> after, WallCell[] consumed, HashSet<string> keys, WallCell opening)
        {
            if (consumed.Any(cell => cell.kind != WallPieceKind.Wall || !cell.IsFullHeight || cell.axis != opening.axis
                || Mathf.Abs(cell.y - opening.y) > .01f || Mathf.Abs(cell.height - opening.height) > .01f)) return false;
            var covered = new HashSet<string>(consumed.SelectMany(cell => cell.OccupiedKeys()));
            if (!keys.All(covered.Contains)) return false;
            foreach (var cell in consumed)
            {
                after.Remove(cell);
                // Keep the part outside the opening, including half of a legacy metre wall.
                after.AddRange(cell.HalfSections().Where(part => !keys.Contains(part.Key)));
            }
            return true;
        }

        internal static List<WallCell> BuildWindowState(IEnumerable<WallCell> cells, string cellKey, int? preferredOffset = null,
            WindowVariant variant = WindowVariant.Classic)
            => BuildWindowOpening(cells, cellKey, preferredOffset, variant, null);

        private static List<WallCell> BuildWindowOpening(IEnumerable<WallCell> cells, string cellKey, int? preferredOffset,
            WindowVariant variant, int? width)
        {
            if (!Enum.IsDefined(typeof(WindowVariant), variant)) return null;
            var after = cells.Select(cell => cell.Clone()).ToList();
            var selected = after.FirstOrDefault(cell => cell.Key == cellKey);
            if (selected == null || selected.kind == WallPieceKind.Door || !selected.IsFullHeight
                || !NativeArchitecture.WindowFitsHeight(variant, selected.height)) return null;
            if (selected.kind == WallPieceKind.Window && selected.windowVariant == variant)
            {
                selected.flip = !selected.flip;
                return after;
            }
            int span = width ?? NativeArchitecture.WindowSpan(selected.height, variant);
            if (selected.axis > 1) return BuildDiagonalOpening(after, selected, WallPieceKind.Window,
                span, DoorVariant.Hinged, variant, preferredOffset ?? span / 2);
            after.Remove(selected);
            var parts = selected.SplitWall().ToList();
            after.AddRange(parts);
            var centre = parts[parts.Count / 2];
            foreach (int offset in preferredOffset.HasValue ? new[] { preferredOffset.Value } : Enumerable.Range(0, span).OrderBy(i => Mathf.Abs(i - span / 2)).ToArray())
            {
                var opening = centre.Clone();
                opening.x -= opening.axis == 0 ? offset : 0;
                opening.z -= opening.axis == 1 ? offset : 0;
                opening.kind = WallPieceKind.Window; opening.span = span; opening.half = false; opening.flip = false; opening.windowVariant = variant;
                var keys = new HashSet<string>(opening.OccupiedKeys());
                var consumed = after.Where(cell => cell.OccupiedKeys().Any(keys.Contains)).ToArray();
                if (!ConsumeOpeningSections(after, consumed, keys, opening)) continue;
                opening.Validate(); after.Add(opening);
                return after;
            }
            return null;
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

        private Collider _placementCollider;
        private WallPlacementFailure GetPlacementFailure(WallCell cell) => InspectPlacement(cell, _data.GetCells(_address));

        private WallPlacementFailure InspectPlacement(WallCell cell, List<WallCell> existingCells)
        {
            _placementBlocker = null;
            _placementCollider = null;
            if (IsCoveredByAddedWalls(cell, existingCells)) return WallPlacementFailure.None;
            if (IsCoveredByNativeWall(cell)) return WallPlacementFailure.None;
            if (existingCells.Select(existing => AddedWallCoverage(cell, existing)).Any(range => range.y - range.x > .001f))
            { _placementBlocker = "partial added-wall overlap"; return WallPlacementFailure.Blocked; }
            var manager = InstanceBehavior<BuildingManager>.Instance;
            Vector3 center = _anchor.TransformPoint(CellCenter(cell));
            var bounds = manager.interiorBounds;
            bounds.Expand(.35f);
            // BuildingManager builds these bounds from floor-element positions, not
            // a room volume. Their Y extent does not describe the ceiling height.
            Vector3 normal = _anchor.TransformDirection(Vector3.Cross(cell.Step, Vector3.up)).normalized;
            float baseWorldY = _anchor.TransformPoint(new Vector3(0, cell.y, 0)).y;
            // Pivots alone omit the outer half of border tiles. Require actual floor
            // on both sides, along the whole segment, including outside those pivot bounds.
            foreach (float t in new[] { .08f, .5f, .92f })
            {
                var point = _anchor.TransformPoint(cell.Start + cell.Delta * t);
                bool floorA = HasFloor(point + normal * .22f, baseWorldY), floorB = HasFloor(point - normal * .22f, baseWorldY);
                if (cell.wallVariant == WallVariant.Exterior ? !IsHouse || !(floorA || floorB) : !(floorA && floorB))
                {
                    _placementBlocker = "floor at=" + point + " bounds=" + bounds;
                    return IsInsideFloorFootprint(bounds, point) ? WallPlacementFailure.MissingFloor : WallPlacementFailure.OutsideInterior;
                }
            }
            if (AccessPoints().Any(point => OccupiesPassage(cell, point)))
            {
                _placementBlocker = "occupied passage";
                return WallPlacementFailure.Access;
            }
            // Exit triggers are deliberately absent from the physical-wall mask.
            // Preserve an approach corridor as well as the entrance itself.
            foreach (var zone in manager.exitZones ?? new List<ExitZone>())
                if (zone != null && zone.GetComponentsInChildren<Collider>(true).Any(c =>
                    { var b = c.bounds; b.Expand(.6f); return b.Intersects(CellWorldBounds(cell, .4f)); }))
                { _placementBlocker = "exit corridor " + zone.name; return WallPlacementFailure.Exit; }
            Quaternion rotation = _anchor.rotation * Quaternion.Euler(0, cell.Yaw, 0);
            int mask = LayerHelper.wallsLayerMask | LayerHelper.interactiveItemsAndOutlinedLayerMask;
            float verticalInset = cell.IsFullHeight ? .12f : .02f;
            float depth = cell.wallVariant == WallVariant.CounterHeightWithTabletop
                ? WallGeometry.CountertopDepth / 2 : .045f;
            foreach (var collider in Physics.OverlapBox(center, new Vector3(Mathf.Max(.03f, cell.Length / 2 - .08f),
                         Mathf.Max(.03f, cell.PhysicalHeight / 2 - verticalInset), depth), rotation, mask, QueryTriggerInteraction.Ignore))
            {
                if (collider == null) continue;
                var nativeWall = collider.GetComponentInParent<InteriorElement>();
                if (IsPerpendicularEndContact(cell, nativeWall)) continue;
                _placementCollider = collider;
                _placementBlocker = "collider=" + collider.name + " mesh=" + (nativeWall?.meshFilter?.sharedMesh?.name ?? "none");
                return WallPlacementFailure.Blocked;
            }
            return WallPlacementFailure.None;
        }

        private bool IsPerpendicularEndContact(WallCell cell, InteriorElement wall)
        {
            if (wall == null || !wall.IsWall || wall.meshFilter?.sharedMesh == null
                || NativeArchitecture.HeightLevel(wall) != cell.level) return false;
            var bounds = wall.meshFilter.sharedMesh.bounds;
            var meshName = wall.meshFilter.sharedMesh.name;
            bool tee = meshName.StartsWith("SM_Partition_Tintersection_1x1x", StringComparison.Ordinal);
            bool corner = meshName.StartsWith("SM_Partition_Corner_1x1x", StringComparison.Ordinal);
            if (tee || corner)
            {
                // These native modules contain two wall runs and are 1.075 m deep.
                // Their bounding box is not a solid rectangle or a single straight wall.
                var junctionStart = wall.transform.InverseTransformPoint(_anchor.TransformPoint(cell.Start));
                var junctionEnd = wall.transform.InverseTransformPoint(_anchor.TransformPoint(cell.Start + cell.Delta));
                return Mathf.Abs(junctionStart.y - bounds.min.y) < .06f
                    && Mathf.Abs(junctionEnd.y - bounds.min.y) < .06f
                    && bounds.size.x < 1.2f && bounds.size.z < 1.2f
                    && IsJunctionEndContact(junctionStart, junctionEnd, tee);
            }
            if (bounds.size.z > 1f) return false;
            var axis = cell.Step.normalized;
            if (Mathf.Abs(Vector3.Dot(wall.transform.right, _anchor.TransformDirection(axis))) > .999f) return false;
            var start = _anchor.TransformPoint(new Vector3(cell.x, cell.y, cell.z));
            var end = start + _anchor.TransformVector(cell.Delta);
            var a = wall.transform.InverseTransformPoint(start);
            var b = wall.transform.InverseTransformPoint(end);
            // Permit only an endpoint on the wall's centreline, never a wall that
            // crosses through the middle of another wall or its doorway.
            bool Touches(Vector3 p) => Mathf.Abs(p.z + .5f) < .03f
                && p.x >= bounds.min.x - .01f && p.x <= bounds.max.x + .01f
                && Mathf.Abs(p.y - bounds.min.y) < .06f
                && (!(wall.meshFilter.sharedMesh.name.IndexOf("Door", StringComparison.OrdinalIgnoreCase) >= 0
                    || wall.meshFilter.sharedMesh.name.IndexOf("Window", StringComparison.OrdinalIgnoreCase) >= 0)
                    || SolidWallColumn(wall, p.x - .06f) && SolidWallColumn(wall, p.x) && SolidWallColumn(wall, p.x + .06f));
            return (Touches(a) && Mathf.Abs(b.z + .5f) > .25f)
                || (Touches(b) && Mathf.Abs(a.z + .5f) > .25f);
        }

        internal static bool IsJunctionEndContact(Vector3 start, Vector3 end, bool tee)
        {
            // Verified native footprints: horizontal run z=-.5, x=-.5..+.5;
            // the return runs z=-.5..+.5 at x=0 (T) or x=-.5 (corner).
            float returnX = tee ? 0 : -.5f;
            bool Touches(Vector3 p) =>
                (Mathf.Abs(p.z + .5f) < .03f && p.x >= -.53f && p.x <= .53f)
                || (Mathf.Abs(p.x - returnX) < .03f && p.z >= -.53f && p.z <= .53f);
            if (!Touches(start) && !Touches(end)) return false;
            float length = Vector3.Distance(start, end);
            if (length < .4f) return false;
            // Permit only the endpoint seam: native half-thickness .075 m plus
            // our placement corridor .045 m needs <.18 m even at a 45-degree join.
            // Check BOTH branches so touching one cannot excuse crossing the other.
            var a = Vector3.Lerp(start, end, .18f / length);
            var b = Vector3.Lerp(start, end, 1 - .18f / length);
            return !Intersects(-.62f, .62f, -.62f, -.38f)
                && !Intersects(returnX - .12f, returnX + .12f, -.62f, .62f);

            bool Intersects(float minX, float maxX, float minZ, float maxZ)
            {
                float enter = 0, leave = 1;
                bool Clip(float origin, float delta, float min, float max)
                {
                    if (Mathf.Abs(delta) < .00001f) return origin >= min && origin <= max;
                    float t0 = (min - origin) / delta, t1 = (max - origin) / delta;
                    enter = Mathf.Max(enter, Mathf.Min(t0, t1));
                    leave = Mathf.Min(leave, Mathf.Max(t0, t1));
                    return enter <= leave;
                }
                return Clip(a.x, b.x - a.x, minX, maxX) && Clip(a.z, b.z - a.z, minZ, maxZ);
            }
        }

        private static bool SolidWallColumn(InteriorElement wall, float x)
        {
            var mesh = wall.meshFilter.sharedMesh;
            var bounds = mesh.bounds;
            // At the module boundary the adjacent solid module supplies the other half.
            if (x < bounds.min.x || x > bounds.max.x) return true;
            var vertices = mesh.vertices;
            var intervals = new List<Vector2>();
            foreach (var data in wall.materialData)
            {
                // Paintable wall skins exclude the glass, frame and decorative trim.
                if (Mathf.Abs(Vector3.Dot(wall.GetForwardDirectionOfSubMesh(data.materialIndex).normalized,
                    wall.transform.forward)) < .95f) continue;
                var triangles = mesh.GetTriangles(data.materialIndex);
                for (int i = 0; i < triangles.Length; i += 3)
                {
                    var a = vertices[triangles[i]]; var b = vertices[triangles[i + 1]]; var c = vertices[triangles[i + 2]];
                    float low = float.PositiveInfinity, high = float.NegativeInfinity;
                    void Edge(Vector3 p, Vector3 q) {
                        if (x < Mathf.Min(p.x, q.x) - .0001f || x > Mathf.Max(p.x, q.x) + .0001f) return;
                        if (Mathf.Abs(p.x - q.x) < .0001f) {
                            low = Mathf.Min(low, Mathf.Min(p.y, q.y)); high = Mathf.Max(high, Mathf.Max(p.y, q.y)); return;
                        }
                        float y = Mathf.Lerp(p.y, q.y, (x - p.x) / (q.x - p.x));
                        low = Mathf.Min(low, y); high = Mathf.Max(high, y);
                    }
                    Edge(a, b); Edge(b, c); Edge(c, a);
                    if (high > low) intervals.Add(new Vector2(Mathf.Clamp01((low - bounds.min.y) / bounds.size.y),
                        Mathf.Clamp01((high - bounds.min.y) / bounds.size.y)));
                }
            }
            return HasCompleteCoverage(intervals);
        }

        private bool IsCoveredByNativeWall(WallCell cell)
        {
            if (_anchor == null) return false;
            var intervals = new List<Vector2>();
            foreach (var wall in NativeWalls)
            {
                if (wall == null || !wall.gameObject.activeInHierarchy || !wall.IsWall
                    || wall.meshFilter?.sharedMesh == null || NativeArchitecture.HeightLevel(wall) != cell.level) continue;
                var coverage = NativeWallCoverage(_anchor, wall.transform, wall.meshFilter.sharedMesh.bounds, cell);
                if (coverage.y > coverage.x) intervals.Add(coverage);
            }
            return HasCompleteCoverage(intervals);
        }

        internal static Vector2 NativeWallCoverage(Transform anchor, Transform wall, Bounds mesh, WallCell cell)
        {
            // Reuse an existing straight wall or opening in place; never reshape a native module.
            // Its projected footprint must cover this cell on the same line and at the same height.
            if (mesh.size.z > .5f || mesh.size.x < .1f
                || Vector3.Dot(wall.up, anchor.up) < .999f) return Vector2.zero;
            var direction = cell.Delta;
            if (Mathf.Abs(Vector3.Dot(wall.right, anchor.TransformDirection(direction).normalized)) < .999f)
                return Vector2.zero;
            var local = wall.InverseTransformPoint(anchor.TransformPoint(new Vector3(cell.x, cell.y, cell.z)));
            var top = wall.InverseTransformPoint(anchor.TransformPoint(new Vector3(cell.x, cell.y + cell.PhysicalHeight, cell.z)));
            var other = wall.InverseTransformPoint(anchor.TransformPoint(new Vector3(cell.x, cell.y, cell.z) + direction));
            if (Mathf.Abs(local.z - mesh.center.z) > .025f || Mathf.Abs(other.z - mesh.center.z) > .025f
                || Mathf.Abs(local.y - mesh.min.y) > .05f || top.y > mesh.max.y + .05f) return Vector2.zero;
            float scale = other.x - local.x;
            if (Mathf.Abs(scale) < .001f) return Vector2.zero;
            float a = (mesh.min.x - local.x) / scale, b = (mesh.max.x - local.x) / scale;
            return new Vector2(Mathf.Clamp01(Mathf.Min(a, b)), Mathf.Clamp01(Mathf.Max(a, b)));
        }

        internal static bool IsInsideFloorFootprint(Bounds bounds, Vector3 point) =>
            point.x >= bounds.min.x && point.x <= bounds.max.x
            && point.z >= bounds.min.z && point.z <= bounds.max.z;

        private static string PlacementFailureText(WallPlacementFailure failure) => failure switch
        {
            WallPlacementFailure.OutsideInterior => WallEditorText.Get("insidewalleditor_outside",
                "The wall would extend outside this interior."),
            WallPlacementFailure.MissingFloor => WallEditorText.Get("insidewalleditor_missing_floor",
                "A floor tile is required on both sides of an interior wall."),
            WallPlacementFailure.Access => WallEditorText.Get("insidewalleditor_access",
                "Keep the stairs clear and move your character away from the wall or doorway."),
            WallPlacementFailure.Exit => WallEditorText.Get("insidewalleditor_exit_blocked", "Leave the exit and its approach clear."),
            WallPlacementFailure.Blocked => WallEditorText.Get("insidewalleditor_blocked",
                "An existing wall or piece of furniture blocks this wall."),
            WallPlacementFailure.TooLong => WallEditorText.Get("insidewalleditor_too_long",
                "A single wall drag is limited to 64 metres."),
            _ => WallEditorText.Get("insidewalleditor_invalid", "This structure cannot be placed here.")
        };

        // All coordinates are in building space, including on rotated plots.
        // Test a finite segment, not the bounding rectangle of a diagonal wall.
        internal static bool OccupiesPassage(WallCell cell, Vector3 feet)
        {
            if (feet.y < cell.y - .35f || feet.y >= cell.y + cell.PhysicalHeight) return false;
            var offset = feet - cell.Start;
            offset.y = 0;
            var direction = cell.Step.normalized;
            float along = Mathf.Clamp(Vector3.Dot(offset, direction), 0, cell.Length);
            float clearance = cell.wallVariant == WallVariant.CounterHeightWithTabletop
                ? WallGeometry.CountertopDepth * .5f + .2f : .32f;
            return (offset - direction * along).sqrMagnitude < clearance * clearance;
        }

        private IEnumerable<Vector3> AccessPoints(IEnumerable<BuildingPart> parts = null)
        {
            if (!_blueprintCreator && InstanceBehavior<GameManager>.IsInitialized)
            {
                var player = InstanceBehavior<GameManager>.Instance.playerController;
                if (player != null) yield return _anchor.InverseTransformPoint(player.transform.position);
            }
            if (!IsHouse) yield break;
            // Keep the immutable stair endpoints for the lifetime of the built
            // hierarchy. Avoid cloning every floor tile for every preview cell.
            if (parts == null && _stairAccess == null)
                _stairAccess = StairAccess(_data.GetParts(_address)).ToArray();
            foreach (var point in parts == null ? _stairAccess : StairAccess(parts))
                yield return point;
        }

        private Vector3[] _stairAccess;

        private IEnumerable<Vector3> StairAccess(IEnumerable<BuildingPart> parts)
        {
            foreach (var stair in parts)
            {
                if (stair.kind != BuildingPartKind.Staircase) continue;
                yield return _architecture.Parts.LowerExit(stair);
                yield return _architecture.Parts.UpperExit(stair);
            }
        }

        private bool HasFloor(Vector3 center, float baseWorldY)
        {
            var origin = new Vector3(center.x, baseWorldY + .35f, center.z);
            return Physics.Raycast(origin, Vector3.down, out var hit, .8f, LayerHelper.groundLayerMask, QueryTriggerInteraction.Ignore)
                && Mathf.Abs(hit.point.y - baseWorldY) < .2f && hit.transform.IsChildOf(_anchor);
        }

        private bool HasMountedItem(WallCell cell)
        {
            Bounds wall = CellWorldBounds(cell, .42f);
            return MountedItemBounds().Any(b=>b.Intersects(wall));
        }

        private int _mountedBoundsFrame=-1;
        private readonly List<Bounds> _mountedBounds=new List<Bounds>();
        private List<Bounds> MountedItemBounds(){
            if(_mountedBoundsFrame==Time.frameCount)return _mountedBounds;
            _mountedBoundsFrame=Time.frameCount;_mountedBounds.Clear();
            var items=InstanceBehavior<BuildingManager>.Instance.allItemControllers;
            if(items!=null)foreach(var item in items){
                if(item?.ItemInstance?.ItemCached?.wallMounted!=true)continue;
                foreach(var collider in item.GetComponentsInChildren<Collider>(true))_mountedBounds.Add(collider.bounds);
            }
            return _mountedBounds;
        }

        private bool HasFurnitureInOpening(WallCell cell)
        {
            float openingHeight = cell.kind == WallPieceKind.Door ? cell.OpeningHeight : cell.height;
            Vector3 center = _anchor.TransformPoint(CellCenter(cell) + Vector3.down * (cell.height / 2 - openingHeight / 2));
            Quaternion rotation = _anchor.rotation * Quaternion.Euler(0, cell.Yaw, 0);
            foreach (var collider in Physics.OverlapBox(center, new Vector3(Mathf.Max(.05f, cell.Length / 2f - .13f), openingHeight / 2 - .1f, .35f), rotation,
                         LayerHelper.interactiveItemsAndOutlinedLayerMask, QueryTriggerInteraction.Ignore))
                if (collider != null && (_structureRoot == null || !collider.transform.IsChildOf(_structureRoot.transform))) return true;
            return false;
        }

        private bool CanReplayDoorChanges(IList<WallCell> before, IList<WallCell> next)
        {
            // A history entry may be replayed after furniture or the player moved.
            // Check only changed passages, including doors reverting to native walls.
            if (!before.Any(c => c.kind == WallPieceKind.Door) && !next.Any(c => c.kind == WallPieceKind.Door)) return true;
            var oldDoors = before.Where(c => c.kind == WallPieceKind.Door).ToArray();
            var newDoors = next.Where(c => c.kind == WallPieceKind.Door).ToArray();
            var oldKeys = new HashSet<(string, DoorVariant)>(oldDoors.Select(c => (c.Key, c.doorVariant)));
            var newKeys = new HashSet<(string, DoorVariant)>(newDoors.Select(c => (c.Key, c.doorVariant)));
            if (oldKeys.SetEquals(newKeys)) return true;
            Physics.SyncTransforms();
            _mountedBoundsFrame = -1;
            foreach (var door in oldDoors)
                if (!newKeys.Contains((door.Key, door.doorVariant)) && !CanCloseOpening(door, null)) return false;
            foreach (var door in newDoors)
                if (!oldKeys.Contains((door.Key, door.doorVariant)) && HasFurnitureInOpening(door))
                {
                    OpeningFailure("insidewalleditor_furniture_blocked", "Move furniture away from this opening first.");
                    return false;
                }
            return true;
        }

        private static bool ReplacedCollider(Collider collider, HashSet<string> keys, InteriorElement[] natives)
            => keys.Contains(collider.GetComponentInParent<StructuralCellMarker>()?.CellKey ?? "")
                || (natives?.Any(wall => collider.transform.IsChildOf(wall.transform)
                    || wall.wallPaintingCollider == collider || (wall.restOfColliders?.Contains(collider) ?? false)) ?? false);

        private bool HasObstructingWall(WallCell opening, HashSet<string> replacedKeys, InteriorElement[] replacedNative = null)
        {
            float openingHeight = opening.kind == WallPieceKind.Window ? opening.height : opening.OpeningHeight;
            Vector3 center = _anchor.TransformPoint(CellCenter(opening) + Vector3.down * (opening.height / 2 - openingHeight / 2));
            Quaternion rotation = _anchor.rotation * Quaternion.Euler(0, opening.Yaw, 0);
            var blocker = Physics.OverlapBox(center, new Vector3(opening.Length / 2f - .13f, openingHeight / 2 - .1f, .06f),
                rotation, LayerHelper.wallsLayerMask, QueryTriggerInteraction.Ignore).FirstOrDefault(collider =>
                !ReplacedCollider(collider, replacedKeys, replacedNative));
            if (blocker == null)
            {
                if (opening.kind != WallPieceKind.Door || opening.doorVariant == DoorVariant.Garage) return false;
                // Check the approach as well as the cut. In M1 a fixed open leaf
                // can occupy the route even when the frame itself fits.
                Vector3 foot = _anchor.TransformPoint(opening.Start + opening.Delta / 2);
                Vector3 approach = rotation * Vector3.forward * .78f;
                return !NativeWallRemoval.PassageIsClear(foot - approach, foot + approach,
                    collider => ReplacedCollider(collider, replacedKeys, replacedNative));
            }
            _logger?.Info("[InsideWallEditor] opening passage blocked: collider=" + blocker.name
                + " mesh=" + (blocker.GetComponentInParent<InteriorElement>()?.meshFilter?.sharedMesh?.name ?? "none")
                + " cell=" + opening.Key);
            return true;
        }

        private Bounds CellWorldBounds(WallCell cell, float depth)
        {
            Vector3 center = _anchor.TransformPoint(CellCenter(cell));
            Vector3 x = _anchor.TransformVector(cell.Delta);
            Vector3 z = _anchor.TransformVector(Vector3.Cross(cell.Step.normalized, Vector3.up) * depth);
            return new Bounds(center, new Vector3(Mathf.Abs(x.x) + Mathf.Abs(z.x), cell.PhysicalHeight, Mathf.Abs(x.z) + Mathf.Abs(z.z)));
        }

        private static Vector3 CellCenter(WallCell cell) => cell.Center;

        private void CancelDrag()
        {
            _movingDoor = null;
            _movingDoorFrame = null;
            _movingWindow = null;
            _movingLegacyWindow = null;
            CancelFloorInput();
            CancelAnchorPreview();
            _pendingPart=null;_partPreviewSignature=null;
            _dragging = false;
            _dragRectangle = _dragDemolish = false;
            _eraseKeys.Clear();
            _eraseNativeIds.Clear(); _eraseNativeWalls.Clear(); _eraseLastPointer = null;
            _eraseStagedNative.Clear();_demolitionHoverPointer=null;_demolitionHoverRay=null;_demolitionHoverSignature=null;
            _eraseWholeKeys.Clear();_eraseLegacyWindows.Clear();_eraseWindowSurfaces.Clear();
            _ui?.SetTemporaryDemolition(false);
            _previewCells.Clear();
            _drawing?.Hide();
            _lastRoutePoint = -2;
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
            var renderer = part.GetComponent<Renderer>();
            renderer.sharedMaterial = _previewGood;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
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

        internal bool ApplyState(string address, IEnumerable<WallCell> cells, IEnumerable<string> removedNativeWalls = null,IEnumerable<NativeWallWindow> nativeWindows=null,IEnumerable<BuildingPart> parts=null,IEnumerable<int> clearedLevels=null)
        {
            if (_disposed || _locked || _data == null || address != _address || !AttachedRegistrationIsCurrent) return false;
            var before = _data.GetCells(address);
            var removedBefore = _data.GetRemovedNativeWalls(address);
            var windowsBefore=_data.GetNativeWindows(address);
            var partsBefore=_data.GetParts(address);
            var clearedBefore=_data.GetClearedLevels(address);
            // Undo and redo can run after the player moved into a previously
            // open doorway. Only reject newly blocked points, never an old layout.
            var next = cells as IList<WallCell> ?? cells.ToList();
            var nextParts = parts as IList<BuildingPart> ?? parts?.ToList();
            if (!CanReplayDoorChanges(before, next)) return false;
            if (!CanRemoveStairs(partsBefore,nextParts,removedBefore,removedNativeWalls)) return false;
            if (clearedLevels == null && !CheckAccessChange(before,next,partsBefore,nextParts)) return false;
            if (RemovesCeilingSupport(partsBefore, nextParts))
            {
                _ui?.SetStatus(CeilingOccupied, true);
                return false;
            }
            foreach (var point in AccessPoints(nextParts))
            {
                bool Blocked(WallCell c) => c.kind != WallPieceKind.Door && OccupiesPassage(c, point);
                if (next.Any(Blocked) && !before.Any(Blocked))
                {
                    _ui?.SetStatus(PlacementFailureText(WallPlacementFailure.Access), true);
                    return false;
                }
            }
            string oldRaw = null;
            if (!_blueprintCreator) SaveGameManager.Current?.modData?.TryGetValue(WallEditorSaveData.ModDataKey, out oldRaw);
            try
            {
                if (_elements.Count > 0) InstanceBehavior<BuildingManager>.Instance.SerializeInteriorDesign();
                _data.Replace(address, next);
                if (removedNativeWalls != null) _data.ReplaceRemovedNativeWalls(address, removedNativeWalls);
                if(nativeWindows!=null)_data.ReplaceNativeWindows(address,nativeWindows);
                if(nextParts!=null)_data.ReplaceParts(address,nextParts);
                if(clearedLevels!=null)_data.ReplaceClearedLevels(address,clearedLevels);
                RestoreProtectedPerimeterEdits();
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
                    _data.ReplaceRemovedNativeWalls(address, removedBefore);
                    _data.ReplaceNativeWindows(address,windowsBefore);
                    _data.ReplaceParts(address,partsBefore);
                    _data.ReplaceClearedLevels(address,clearedBefore);
                    if (!_blueprintCreator && SaveGameManager.Current?.modData != null)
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
            if (_disposed || _locked || _data == null || address != _address || !AttachedRegistrationIsCurrent) return false;
            var before = _data.GetNativeWindows(address);
            string oldRaw = null;
            if (!_blueprintCreator) SaveGameManager.Current?.modData?.TryGetValue(WallEditorSaveData.ModDataKey, out oldRaw);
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
                    if (!_blueprintCreator && SaveGameManager.Current?.modData != null)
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

        private void RebuildStructures() => RebuildStructuresWithPaint(true);

        private void RebuildStructuresWithPaint(bool preservePaint)
        {
            if (_anchor == null || _wallTemplate == null || !AttachedRegistrationIsCurrent) return;
            ResetAccess();
            // Unity applies carving changes after the frame that moved the wall.
            _navigationSettlesAt = Time.unscaledTime + .5f;
            var rebuildClock=System.Diagnostics.Stopwatch.StartNew();
            _selectionIndex=null;
            _eraseCellLookup=null;
            _compatibilityWarning = null;
            RestoreProtectedPerimeterEdits();
            var cells = _data.GetCells(_address);
            var perimeterWindows = PerimeterWindowSources(cells);
            var garageDoorSources = GarageDoorSourceIds(cells);
            _wallPaintGeometry?.Suspend(preservePaint);
            var previousElements = _elements.Where(e => e != null).ToArray();
            // Rebuild destroys the old hierarchy immediately in Editor and at the
            // frame boundary in the player. Copy finish values while it is alive.
            var previousWalls=preservePaint?previousElements.Where(e=>e.GetComponentInParent<StructuralCellMarker>()?.Cell!=null)
                .Select(e=>new {Cell=e.GetComponentInParent<StructuralCellMarker>().Cell.Clone(),
                    Faces=e.materialData.Select(m=>new {Direction=e.GetForwardDirectionOfSubMesh(m.materialIndex).normalized,m.preset,m.colorIndex}).ToArray()}).ToArray():null;
            if (preservePaint)
                foreach (var element in previousElements) _paintHistory[element.UUID] = element.Serialize();
            _floorBoundaries?.Restore();
            _floorGeometry?.Suspend(preservePaint);
            _houseClear?.Restore();
            _stairRepairs?.Restore();
            RestoreNativeWalls();
            RemoveRegisteredElements();
            SafeDestroy(_structureRoot);
            _structureRoot = new GameObject("InsideWallEditor structures " + _addressToken);
            _structureRoot.transform.SetParent(_anchor, false);
            var removedIds = _data.GetRemovedNativeWalls(_address);
            var removedSet = new HashSet<string>(removedIds, StringComparer.Ordinal);
            var removedRootsSeen = new HashSet<GameObject>();
            foreach (var id in removedIds)
            {
                var source = NativeElement(id);
                if (CanRemoveNative(source) || (source != null && (perimeterWindows.Contains(source.UUID)
                    || garageDoorSources.Contains(source.UUID)))) {
                    var root=NativeWallRemoval.StaircaseRoot(source)??source.gameObject;
                    if (removedRootsSeen.Add(root))
                        _nativeRemovals.Add(new NativeWallRemoval(source, !garageDoorSources.Contains(source.UUID)
                            && !perimeterWindows.Contains(source.UUID)));
                }
                else if (source != null)
                {
                    _compatibilityWarning = WallEditorText.Get("insidewalleditor_native_restored",
                        "A protected wall assembly has been restored. Its old removal record is retained but will no longer be applied.");
                    _ui?.SetStatus(_compatibilityWarning, true);
                }
            }
            var levelTemplates = new Dictionary<int, InteriorElement>();
            foreach (var cell in cells)
            {
                if (!levelTemplates.TryGetValue(cell.level, out var context))
                {
                    context = _nativeElements.FirstOrDefault(e => e != null && e.IsWall && NativeArchitecture.HeightLevel(e) == cell.level) ?? _wallTemplate;
                    levelTemplates.Add(cell.level, context);
                }
                var source = NativeSource(cell);
                if (cell.sourceUuid != null && (source == null || !(NativeWallRemoval.IsPlainModule(source) || NativeWallRemoval.IsInteriorDoor(source))
                    || !removedSet.Contains(cell.sourceUuid))) continue;
                var fitted = cell.Clone();
                if (source != null)
                {
                    var direction = _anchor.InverseTransformDirection(source.transform.right);
                    // Preserve the original facade side; flip remains the user's relative choice.
                    if (Vector3.Dot(cell.Step, direction) < 0) fitted.flip = !fitted.flip;
                }
                var result = _architecture.Build(_structureRoot.transform, fitted, _addressToken, source ?? context,
                    ExteriorCell(cell));
                if (source != null) NativeArchitecture.CopyPaint(source, result.Elements[0]);
                var prior = previousWalls?.FirstOrDefault(p=>p.Cell.Overlaps(cell));
                if(prior!=null)foreach(var slot in result.Elements[0].materialData) {
                    var direction=result.Elements[0].GetForwardDirectionOfSubMesh(slot.materialIndex).normalized;
                    var face=prior.Faces.FirstOrDefault(f=>f.preset!=null&&Vector3.Dot(f.Direction,direction)>.95f);
                    if(face!=null)result.Elements[0].SetMaterialPreset(face.preset,slot.materialIndex,face.colorIndex);
                }
                _elements.AddRange(result.Elements);
            }
            RebuildParts();
            foreach (var group in _data.GetNativeWindows(_address).GroupBy(window => window.sourceUuid, StringComparer.Ordinal))
            {
                var source = NativeElement(group.Key);
                if (source == null || removedSet.Contains(group.Key) || group.Count() != 1 || !WallGeometry.TryDescribeNativeWall(source, out _))
                {
                    _logger?.Info("[InsideWallEditor] legacy native edit retained but not applied; no equivalent complete module. token=" + _addressToken
                        + " source=" + HashAddress(group.Key));
                    _compatibilityWarning = WallEditorText.Get("insidewalleditor_legacy_native", "An old window edit has no compatible vanilla module. Its data is retained; the original wall is shown.");
                    _ui?.SetStatus(_compatibilityWarning, true);
                    continue;
                }
                var result = WallGeometry.BuildNativeWindow(_architecture, _structureRoot.transform, source, group.Single(), _addressToken, out var cutState);
                NativeArchitecture.CopyPaint(source, result.Elements[0]);
                _nativeWallCuts.Add(cutState);
                _elements.AddRange(result.Elements);
            }
            var cleared=_data.GetClearedLevels(_address);
            _stairRepairs?.Rebuild(_structureRoot.transform,_nativeRemovals,cleared);
            if(_stairRepairs!=null)_elements.AddRange(_stairRepairs.Floors);
            var registration = InstanceBehavior<BuildingManager>.Instance.buildingRegistration;
            registration.GenerateInteriorDesignerLookup();
            var lookup = registration.GetInteriorDesignerLookup();
            foreach (var element in _elements)
            {
                _registeredSurfaces.Register(element);
                if (_paintHistory.TryGetValue(element.UUID, out var saved) || lookup.TryGetValue(element.UUID, out saved))
                {
                    if (element.IsWall) NativeWallPaintGeometry.RestorePaint(element, saved);
                    else element.Deserialize(saved);
                }
                else if(element.IsWall && element.UUID.Contains(":native:"))
                {
                    // 0.2.x painted one procedural surface. Preserve that colour on both native faces.
                    string prefix = element.UUID.Substring(0, element.UUID.LastIndexOf(":native:", StringComparison.Ordinal));
                    var legacy = lookup.FirstOrDefault(p => p.Key.StartsWith(prefix + ":", StringComparison.Ordinal)
                        && p.Key.IndexOf(":native:", StringComparison.Ordinal) < 0).Value;
                    if (legacy?.materials?.Length > 0 && InteriorElementsHelper.PresetsDictionary.TryGetValue(legacy.materials[0].MaterialID, out var preset))
                        element.SetMaterialPreset(preset, -1, legacy.materials[0].ColorIndex);
                }
            }
            foreach (var element in _elements)
            {
                var cell = element.GetComponentInParent<StructuralCellMarker>()?.Cell;
                var source = NativeSource(cell);
                var legacy = element.GetComponentInParent<NativeWallSourceMarker>();
                if (source == null && legacy != null) source = NativeElement(legacy.SourceUuid);
                NativeArchitecture.CopyExteriorFinish(source, element);
                var finish = element.GetComponent<NativeExteriorFinish>();
                if (cell?.kind == WallPieceKind.Window && finish != null)
                    _logger?.Info("[InsideWallEditor] window facade: sourceMesh=" + finish.Source.meshFilter.sharedMesh.name
                        + " sourceSlot=" + finish.SourceIndex + " targetSlots=" + string.Join(",", finish.Slots)
                        + " material=" + finish.Source.elementRenderer.sharedMaterials[finish.SourceIndex].name
                        + " fixed=" + finish.Fixed);
            }
            _junctions = new NativeWallJunctions(_structureRoot.transform, _elements.ToArray(), _nativeElements,IsHouse);
            NativePaintBaseline.Register(_elements);
            _wallGrids = new NativeWallGrids(_anchor, _elements);
            SyncNativeWallVisibility();
            Physics.SyncTransforms();
            long structureMs=rebuildClock.ElapsedMilliseconds;
            _houseClear?.Rebuild(cleared);
            var removedFloorRoots=_nativeRemovals.Where(r=>r.IsStaircase).Select(r=>r.RemovedRoot.transform)
                .Concat(_houseClear?.RemovedFloors(cleared)??Array.Empty<Transform>());
            _floorGeometry?.Rebuild(_elements,_nativeElements,_data.HasGeometryChanges(_address),lookup,_floorTopologyOverride,_structureRoot.GetComponentsInChildren<StairOpening>(true),removedFloorRoots,(_stairRepairs?.Floors??Enumerable.Empty<InteriorElement>()).Concat(ConstructedFloors()));
            if(_floorGeometry!=null)_floorBoundaries?.SetFloors(_floorGeometry.Floors);
            int floorLinks = _floorBoundaries?.Rebuild(_elements, _nativeRemovals.Select(r => r.Source), _nativeElements,_floorGeometry?.Managed==true) ?? 0;
            long floorsMs=rebuildClock.ElapsedMilliseconds;
            RebuildWallPaint(lookup);
            _floorTopologyOverride=null;
            if(IsHouse) {
                _houseNavigation=_houseNavigation??new HouseNavigation(_anchor);
                // Include all constructed floors in navigation, then apply editor visibility.
                foreach(var marker in _structureRoot.GetComponentsInChildren<BuildingPartMarker>(true))marker.gameObject.SetActive(true);
                _houseNavigation.Rebuild(_anchor,_data.GetParts(_address),_floorGeometry?.Floors,_nativeRemovals.Where(r=>r.IsStaircase).Select(r=>r.Source.UUID),
                    _data.GetCells(_address),_data.GetRemovedNativeWalls(_address),cleared);
                SyncNativeWallVisibility();
            }
            if(_houseShadows!=null) {
                var removedRoots=_nativeRemovals.Select(r=>r.RemovedRoot.transform).ToArray();
                var remaining=_nativeElements.Concat(_elements).Where(e=>e!=null&&e.IsWall&&e.gameObject.activeSelf
                    &&!removedRoots.Any(t=>e.transform.IsChildOf(t))).Select(NativeArchitecture.HeightLevel).ToHashSet();
                _houseShadows.Rebuild(_data.HasGeometryChanges(_address),level=>remaining.Contains(level)&&!cleared.Contains(1));
                _logger?.Info("[InsideWallEditor] house shadow proxies hidden="+_houseShadows.HiddenCount);
            }
            foreach(var pose in _data.GetAnchors(_address))ApplyAnchorPose(pose);
            RefreshPassages();
            QueueShadowRefresh();
            if(_stairRepairs!=null)_logger?.Info("[InsideWallEditor] stair floor repair: hiddenLandingTiles="+_stairRepairs.HiddenLandings+" infillTiles="+_stairRepairs.Floors.Count);
            _logger?.Info("[InsideWallEditor] floor room boundaries updated: token=" + _addressToken
                + " cutLinks=" + floorLinks + " joinedLinks=" + (_floorBoundaries?.JoinedLinks ?? 0));
            _logger?.Info("[InsideWallEditor] rebuild timings: level="+CurrentLevel+" structuresMs="+structureMs
                +" floorsMs="+(floorsMs-structureMs)+" wallPaintMs="+(rebuildClock.ElapsedMilliseconds-floorsMs)
                +" totalMs="+rebuildClock.ElapsedMilliseconds+" nativeSurfaces="+(_nativeElements?.Length??0)+" added="+_elements.Count);
        }

        private void RebuildWallPaint(Dictionary<string, SerializedInteriorDesign> saved)
        {
            if (_wallPaintGeometry == null) return;

            // A villa can load while the upper storey is hidden. Initialize its
            // constructed paint fragments before applying the floor visibility.
            var hiddenWalls = _elements.Where(element => element != null && element.IsWall)
                .Select(element => element.transform.parent.gameObject)
                .Where(root => !root.activeSelf && root.GetComponent<StructuralCellMarker>() != null)
                .Distinct().ToArray();
            try
            {
                foreach (var root in hiddenWalls) root.SetActive(true);
                _wallPaintGeometry.Rebuild(_elements, _nativeElements, saved, _floorTopologyOverride);
            }
            finally
            {
                foreach (var root in hiddenWalls) root.SetActive(false);
            }
        }

        private void RemoveRegisteredElements()
        {
            _stairAccess = null;
            _selectionIndex=null;
            _eraseCellLookup=null;_mountedBoundsFrame=-1;
            _floorBoundaries?.Restore();
            _junctions?.Dispose();
            _junctions = null;
            _wallGrids?.Dispose();
            _wallGrids = null;
            _registeredSurfaces.Clear();
            _elements.Clear();
            if (_structureRoot != null) _structureRoot.SetActive(false);
        }

        private void RefreshPassages()
        {
            // A rebuilt house already includes the openings. Never bridge its old
            // pre-baked gaps over new walls, stairs or a removed upper floor.
            if (_nativeRemovals.Count == 0 || _houseNavigation?.HasCustomSurface == true) return;
            Physics.SyncTransforms();
            foreach (var removal in _nativeRemovals) removal.ConnectNavigation(_structureRoot.transform);
        }

        private void RestoreNativeWalls()
        {
            foreach (var removal in _nativeRemovals) removal.Restore();
            _nativeRemovals.Clear();
            foreach (var cut in _nativeWallCuts) cut?.Restore();
            _nativeWallCuts.Clear();
        }

        private void SyncNativeWallVisibility()
        {
            if(!AttachedRegistrationIsCurrent)return;
            _floorGeometry?.KeepSourcesHidden();
            _houseClear?.KeepHidden();
            CancelDrag();
            var multi = InstanceBehavior<BuildingManager>.IsInitialized
                ? InstanceBehavior<BuildingManager>.Instance.multipleHeightsBuildingController : null;
            int level = multi == null ? 0 : Mathf.Max(0, multi.currentHeightIndex);
            if(level==0&&SelectedFloorEdit==FloorEditKind.Opening)SelectedFloorEdit=FloorEditKind.Draw;
            if(_mode==WallEditorMode.Floor)_ui?.SetMode(_mode);
            foreach(var marker in _structureRoot?.GetComponentsInChildren<BuildingPartMarker>(true)??Array.Empty<BuildingPartMarker>())
                marker.gameObject.SetActive(marker.Part.level<=level);
            foreach (var element in _elements)
            {
                if (element == null) continue;
                if(element.GetComponentInParent<BuildingPartMarker>(true)!=null)continue;
                var root = element.transform.parent.gameObject;
                bool visible = NativeArchitecture.HeightLevel(element) <= level;
                if (root.activeSelf != visible) root.SetActive(visible);
            }
        }

        private void CreateMaterials(Material wall)
        {
            DestroyMaterial(ref _previewGood);
            DestroyMaterial(ref _previewBad);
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
            if (_disposed || _locked || _data == null) return;
            // The creator has no city save, but edits must obey the same format
            // limits before they enter the undo stack or alter the live geometry.
            string raw = _data.Write();
            if (_blueprintCreator || SaveGameManager.Current == null) return;
            if (SaveGameManager.Current.modData == null) SaveGameManager.Current.modData = new Dictionary<string, string>();
            SaveGameManager.Current.modData[WallEditorSaveData.ModDataKey] = raw;
            Debug.Log("[InsideWallEditor] save prepared buildings=" + _data.buildings.Count + " chars=" + raw.Length);
        }

        internal static string HashAddress(string address)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(address))).Replace("-", "").ToLowerInvariant().Substring(0, 24);
        }

        internal bool HasPlanChanges(Address address)
        {
            if (_disposed || address == null) return false;
            if (_locked || _data == null) return true;
            string key=WallAddress.Create(address.streetName,address.streetNumber);
            return _data.HasPlanChanges(key)||(key==_address&&(_floorGeometry?.HasFragments==true||_wallPaintGeometry?.HasFragments==true));
        }

        private static InteriorDesignerUI FindDesigner()
            => (InstanceBehavior<UIs>.IsInitialized ? InstanceBehavior<UIs>.Instance.interiorDesignerUI : null)
                ?? UnityEngine.Object.FindObjectOfType<InteriorDesignerUI>(true);

        internal BlueprintStructurePayload CaptureBlueprint(BusinessLayoutSet layout)
        {
            if (_locked) throw new InvalidOperationException("Cannot export locked InsideWallEditor data.");
            if(!AttachedRegistrationIsCurrent)return null;
            if (_address == null || (!_data.HasPlanChanges(_address) && _floorGeometry?.HasFragments != true && _wallPaintGeometry?.HasFragments!=true)) return null;
            return BlueprintStructurePayload.Capture(_data, _address, _addressToken, layout);
        }

        internal void BeforeBlueprintCollect()
        {
            if(!AttachedRegistrationIsCurrent)return;
            // Fallback placement moves a real prefab object during preview. Return
            // it before native Collect reads transforms, never export an unplaced pose.
            CancelDrag();
        }

        internal Action CaptureBlueprintView()
        {
            if(_disposed||!AttachedRegistrationIsCurrent)return null;
            var registration=_attachedRegistration;var anchor=_anchor;
            var manager=InstanceBehavior<BuildingManager>.Instance;
            var levels=manager.multipleHeightsBuildingController;
            int level=levels?.currentHeightIndex??0;
            var walls=WallsVisibilityHelper.currentWallsVisibility;
            _logger?.Info("[InsideWallEditor] blueprint thumbnail view captured: level="+level+" walls="+walls);
            return ()=>{
                if(_disposed||!AttachedRegistrationIsCurrent||!ReferenceEquals(registration,_attachedRegistration)||anchor!=_anchor)return;
                if(levels!=null&&ReferenceEquals(levels,manager.multipleHeightsBuildingController)&&levels.currentHeightIndex!=level)
                    levels.OnCurrentHeightChanged(level);
                if(WallsVisibilityHelper.currentWallsVisibility!=walls)WallsVisibilityHelper.ToggleWalls(walls);
                _floorGeometry?.KeepSourcesHidden();
                _logger?.Info("[InsideWallEditor] blueprint thumbnail view restored: level="+level+" walls="+walls);
            };
        }

        internal bool KeepSavedBlueprintPreview=>_blueprintCreator&&_address!=null
            &&(_data.HasPlanChanges(_address)||_floorGeometry?.HasFragments==true||_wallPaintGeometry?.HasFragments==true);

        internal bool IsBlueprintCreatorRuntime=>_blueprintCreator&&!_disposed;

        internal void ResetBlueprintPreview()
        {
            if (!_blueprintCreator) return;
            Deactivate(true);
            DetachBuilding();
            _creatorReady = false;
            _blueprintAnchor = null;
            _data = new WallEditorSaveData();
        }

        internal void ShowBlueprintPreview(Transform anchor)
        {
            if (!_blueprintCreator || anchor == null) return;
            _creatorReady = true;
            _blueprintAnchor = anchor;
            if (_anchor == anchor && AttachedRegistrationIsCurrent) return;
            DetachBuilding();
            AttachBuilding(anchor, BlueprintAddress);
        }

        internal void BlueprintBuildingReady()
        {
            if (!_blueprintCreator) return;
            _creatorReady = true;
            _blueprintAnchor = InstanceBehavior<BuildingManager>.Instance.currentBuildingVersion;
            RefreshBuilding();
        }

        internal string BlueprintTargetAddress(BuildingRegistration registration, bool creator)
        {
            if (creator != _blueprintCreator || _locked || _disposed)
                throw new InvalidOperationException("InsideWallEditor blueprint context is unavailable.");
            return creator ? BlueprintAddress : WallAddress.Create(registration.StreetName, registration.StreetNumber);
        }

        private WallEditorSaveData StageBlueprint(string address, BlueprintStructurePayload payload)
        {
            if (_disposed || _locked || _data == null)
                throw new InvalidOperationException("InsideWallEditor blueprint context is unavailable.");
            var staged = new WallEditorSaveData { buildings = _data.buildings.Select(record => record.Clone()).ToList() };
            payload.ApplyTo(staged, address);
            staged.Write();
            return staged;
        }

        internal void ValidateBlueprintImport(string address, BlueprintStructurePayload payload)
            => StageBlueprint(address, payload);

        internal void ImportBlueprint(string address, BlueprintStructurePayload payload)
        {
            var staged = StageBlueprint(address, payload);
            bool attached = _address == address && _anchor != null && AttachedRegistrationIsCurrent;
            var previous = _data;
            var paint = attached ? new Dictionary<string, SerializedInteriorDesign>(_paintHistory) : null;
            try
            {
                if (attached) CancelDrag();
                _data = staged;
                if (attached)
                {
                    _paintHistory.Clear();
                    RebuildStructuresWithPaint(false);
                }
                SavePersistent();
                // A same-room import replaces the layout without changing the
                // native registration. Old undo snapshots now belong to another
                // plan. Leave the history valid if staging or rebuilding failed.
                if (attached) AttachmentId++;
            }
            catch
            {
                _data = previous;
                if (attached)
                {
                    _paintHistory.Clear();
                    foreach (var pair in paint) _paintHistory.Add(pair.Key, pair.Value);
                    try { RebuildStructuresWithPaint(false); }
                    catch (Exception rollback) { Report(rollback); _locked = true; }
                }
                throw;
            }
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
            CancelStreetWalk();
            _logger?.Info("[InsideWallEditor] runtime disposing; blueprint creator="+_blueprintCreator+" scene="+gameObject.scene.name);
            _designerServiceGuard?.Dispose();
            _designerServiceGuard = null;
            _floorToolBridge?.Dispose();
            _floorToolBridge = null;
            InteriorDesignerUI.onOpenInteriorDesigner -= OnEditorOpen;
            InteriorDesignerUI.onCloseInteriorDesigner -= OnEditorClose;
            GlobalEvents.onSaveGame -= SavePersistent;
            GlobalEvents.onExitBuilding -= OnExitBuilding;
            GlobalEvents.onCurrentHeightChanged -= SyncNativeWallVisibility;
            Deactivate(true);
            DetachBuilding();
            _ui?.Destroy();
            _ui = null;
            _designer = null;
            _architecture = null;
            if (Current == this) Current = null;
        }

        private void OnDestroy() => Dispose();
    }
}
