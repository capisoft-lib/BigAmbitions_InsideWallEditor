using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using BigAmbitions.InteriorDesigner;
using Localizor;
using UI.InteriorDesigner;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace InsideWallEditor
{
    internal enum WallEditorMode { None = 0, Wall = 1, Door = 2, Window = 3, Demolish = 4, Structure = 5, Logistics = 6, Floor = 7 }

    internal static class WallEditorText
    {
        internal static string Get(string key, string fallback)
        {
            try
            {
                string value = key.GetLocalization();
                if (!string.IsNullOrWhiteSpace(value) && value != key) return value;
            }
            catch { }
            return fallback;
        }

        internal static string Title => Get("insidewalleditor_title", "CONSTRUCTION");
        internal static string Toolbar => Get("insidewalleditor_toolbar", "BUILD");
        internal static string Wall => Get("insidewalleditor_wall", "WALL");
        internal static string Door => Get("insidewalleditor_door", "DOOR");
        internal static string Demolish => Get("insidewalleditor_demolish", "DEMOLISH");
        internal static string Done => Get("insidewalleditor_done", "RETURN TO HAND TOOL");
        internal static string Ready => Get("insidewalleditor_ready", "Construction is free. Use Apply and Undo in the designer.");
        internal static string DoorName(DoorVariant variant) => variant switch
        {
            DoorVariant.EmptyFrame => Get("insidewalleditor_door_empty", "EMPTY · 1 m"),
            DoorVariant.DoubleOpen => Get("insidewalleditor_door_double", "DOUBLE · 3 m"),
            _ => Get("insidewalleditor_door_hinged", "HINGED · 1 m")
        };
        internal static string DoorHint(DoorVariant variant) => variant switch
        {
            DoorVariant.EmptyFrame => Get("insidewalleditor_hint_empty", "Click an added wall or door to create an empty frame."),
            DoorVariant.DoubleOpen => Get("insidewalleditor_hint_double", "Click the centre of three added wall sections. Fixed open leaves; 4.5 m walls required."),
            _ => Hint(WallEditorMode.Door)
        };
        internal static string Hint(WallEditorMode mode) => mode switch
        {
            WallEditorMode.Wall => Get("insidewalleditor_hint_wall", "Drag to build. Shift: room, reusing existing walls. Ctrl + drag: demolish. Right-click: cancel."),
            WallEditorMode.Door => Get("insidewalleditor_hint_opening", "Click one of your walls to add a door. Click it again to reverse the swing."),
            WallEditorMode.Window => Get("insidewalleditor_hint_window", "Click consecutive added walls: 2 m for low walls, 4 m for tall walls. Click again to reverse the window."),
            WallEditorMode.Demolish => Get("insidewalleditor_hint_demolish", "Click a wall, door or window created by this mod."),
            WallEditorMode.Floor => Get("insidewalleditor_floor_drag", "Drag a rectangle. Use the game's Floor tool for finishes."),
            _ => Get("insidewalleditor_hint_opening", "Click one of your walls to add a door. Click it again to reverse the swing.")
        };
    }

    internal sealed class WallEditorUi
    {
        private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly WallEditorRuntime _runtime;
        private readonly InteriorDesignerUI _designer;
        private readonly Dictionary<WallEditorMode, Button> _buttons = new Dictionary<WallEditorMode, Button>();
        private readonly Dictionary<WallEditorMode, GameObject> _selectedModeBackgrounds = new Dictionary<WallEditorMode, GameObject>();
        private readonly Dictionary<BuildingPartKind, GameObject> _selectedPartBackgrounds = new Dictionary<BuildingPartKind, GameObject>();
        private GameObject _partPicker,_stairPicker,_railingPicker,_anchorPicker;
        private GameObject _floorPicker,_floorLevelPicker;
        private readonly Dictionary<FloorEditKind,GameObject> _floorSelections=new Dictionary<FloorEditKind,GameObject>();
        private readonly Dictionary<int,GameObject> _floorLevels=new Dictionary<int,GameObject>();
        private Button _floorOpeningButton;
        private readonly Dictionary<BuildingAnchorKind,Button> _anchorButtons=new Dictionary<BuildingAnchorKind,Button>();
        private readonly Dictionary<BuildingAnchorKind,GameObject> _anchorSelections=new Dictionary<BuildingAnchorKind,GameObject>();
        private readonly List<(StairShape shape,float width,GameObject selected)> _stairSelections=new List<(StairShape,float,GameObject)>();
        private readonly Dictionary<RailingStyle,GameObject> _railingSelections=new Dictionary<RailingStyle,GameObject>();
        private readonly Dictionary<DoorVariant, Button> _doorButtons = new Dictionary<DoorVariant, Button>();
        private readonly Dictionary<DoorVariant, GameObject> _selectedDoorBackgrounds = new Dictionary<DoorVariant, GameObject>();
        private readonly Dictionary<WallVariant, Button> _wallButtons = new Dictionary<WallVariant, Button>();
        private readonly Dictionary<WallVariant, GameObject> _selectedWallBackgrounds = new Dictionary<WallVariant, GameObject>();
        private readonly Dictionary<WindowVariant, GameObject> _selectedWindowBackgrounds = new Dictionary<WindowVariant, GameObject>();
        private GameObject _moveWindowSelected, _moveDoorSelected;
        private Image _vanillaPanelStyle, _vanillaButtonStyle, _vanillaDivider;
        private Button _vanillaButtonControl;
        private GameObject _vanillaSelectedBackground, _toolbarRoot, _toolbarSelected, _panel, _wallPicker, _doorPicker, _windowPicker, _demolitionPicker,_demolitionBrushSelected, _notice, _nativeInfoPanel;
        private Button _toolbarButton;
        private Button _razeLevel,_clearPlot;
        private Text _status;
        private GameObject _routesSelected;
        private Font _font;
        private Vector2 _cellSize;
        private float _barGap, _dividerWidth;
        private bool _infoWasVisible;
        private float _noticeUntil;
        private WallEditorMode _mode;

        private WallEditorUi(WallEditorRuntime runtime, InteriorDesignerUI designer) { _runtime = runtime; _designer = designer; }
        internal static WallEditorUi Create(WallEditorRuntime runtime, InteriorDesignerUI designer)
        {
            var ui = new WallEditorUi(runtime, designer); ui.Build(); return ui;
        }

        private void Build()
        {
            var toolbar = typeof(InteriorDesignerUI).GetField("toolbar", Hidden)?.GetValue(_designer) as GameObject;
            var source = toolbar?.GetComponentsInChildren<ToolButton>(true).FirstOrDefault(b => b.toolName == ToolName.Wall);
            if (source == null) throw new InvalidOperationException("Native wall toolbar button was not found.");
            LayoutRebuilder.ForceRebuildLayoutImmediate(toolbar.GetComponent<RectTransform>());
            _vanillaPanelStyle = FindToolbarBackground(source.transform.parent.gameObject);
            _vanillaButtonControl = typeof(ToolButton).GetField("button", Hidden)?.GetValue(source) as Button;
            _vanillaButtonStyle = source.GetComponent<Image>();
            _vanillaSelectedBackground = typeof(ToolButton).GetField("selectedBackground", Hidden)?.GetValue(source) as GameObject;
            var divider = typeof(ToolButton).GetField("dividerObj", Hidden)?.GetValue(source) as GameObject;
            _vanillaDivider = divider?.GetComponent<Image>();
            _cellSize = source.GetComponent<RectTransform>().rect.size;
            if (_cellSize.x <= 0 || _cellSize.y <= 0 || _vanillaPanelStyle == null || _vanillaButtonControl == null)
                throw new InvalidOperationException("Native toolbar layout is unavailable.");
            _dividerWidth = Mathf.Max(0, divider?.GetComponent<RectTransform>()?.rect.width ?? 0);
            // Background padding belongs to the bar itself, not the gap between rows.
            _barGap = Mathf.Max(2f, _cellSize.y * .06f);
            _font = _designer.GetComponentInChildren<Text>(true)?.font ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _nativeInfoPanel = (typeof(InteriorDesignerUI).GetField("infoPanelUI", Hidden)?.GetValue(_designer) as Component)?.gameObject;
            BuildEntryButton(source.transform.parent);
            LayoutRebuilder.ForceRebuildLayoutImmediate(toolbar.GetComponent<RectTransform>());
        }

        private void BuildEntryButton(Transform parent)
        {
            _toolbarButton = IconButton(parent, "Construction", ConstructionGlyph.Kind.Build,
                "insidewalleditor_title", "insidewalleditor_toggle_hint", () =>
                {
                    if (_mode == WallEditorMode.None) _runtime.Activate(WallEditorMode.Wall); else _runtime.DeactivateToHand();
                }, out _toolbarSelected);
            _toolbarRoot = _toolbarButton.gameObject;
            _toolbarRoot.transform.SetAsLastSibling();
            BuildSubBars();
            _toolbarRoot.AddComponent<ConstructionBarFeedback>().Ui = this;
        }

        private void BuildSubBars()
        {
            _panel = Bar(_toolbarRoot.transform, "Construction tools", 8);
            var modes = new[] { WallEditorMode.Wall, WallEditorMode.Door, WallEditorMode.Window, WallEditorMode.Floor, WallEditorMode.Structure, WallEditorMode.Logistics, WallEditorMode.Demolish };
            var glyphs = new[] { ConstructionGlyph.Kind.Wall, ConstructionGlyph.Kind.Door, ConstructionGlyph.Kind.Window, ConstructionGlyph.Kind.Floor, ConstructionGlyph.Kind.Stairs, ConstructionGlyph.Kind.MoveAnchor, ConstructionGlyph.Kind.Demolish };
            var titles = new[] { "insidewalleditor_wall", "insidewalleditor_door", "insidewalleditor_window", "insidewalleditor_floor", "insidewalleditor_structure", "insidewalleditor_logistics", "insidewalleditor_demolish" };
            var hints = new[] { "insidewalleditor_hint_wall", "insidewalleditor_hint_door_tool", "insidewalleditor_hint_window", "insidewalleditor_floor_drag", "insidewalleditor_hint_structure", "insidewalleditor_hint_logistics", "insidewalleditor_hint_demolish" };
            for (int i = 0; i < modes.Length; i++)
            {
                var mode = modes[i];
                _buttons[mode] = IconButton(_panel.transform, mode.ToString(), glyphs[i], titles[i], hints[i],
                    () => _runtime.Activate(mode), out var selected);
                _selectedModeBackgrounds[mode] = selected;
                PositionCell(_buttons[mode], i);
                if (i < modes.Length - 1) AddDivider(_panel.transform, i);
            }
            AddDivider(_panel.transform, 6);
            var routes = IconButton(_panel.transform, "Routes", ConstructionGlyph.Kind.Routes,
                "insidewalleditor_routes", "insidewalleditor_routes_hint", _runtime.ToggleRoutes, out _routesSelected);
            PositionCell(routes,7);
            _floorPicker=Bar(_panel.transform,"Floor tools",4);
            var floorKinds=new[]{FloorEditKind.Draw,FloorEditKind.Opening,FloorEditKind.Remove};
            var floorGlyphs=new[]{ConstructionGlyph.Kind.Floor,ConstructionGlyph.Kind.FloorOpening,ConstructionGlyph.Kind.Demolish};
            var floorKeys=new[]{"draw","opening","remove"};
            for(int i=0;i<floorKinds.Length;i++) {
                var kind=floorKinds[i];var button=IconButton(_floorPicker.transform,"Floor "+kind,floorGlyphs[i],
                    "insidewalleditor_floor_"+floorKeys[i],"insidewalleditor_floor_hint_"+floorKeys[i],()=>_runtime.SelectFloorEdit(kind),out var selected);
                _floorSelections[kind]=selected;PositionCell(button,i);if(kind==FloorEditKind.Opening)_floorOpeningButton=button;AddDivider(_floorPicker.transform,i);
            }
            var floorFinish=IconButton(_floorPicker.transform,"Floor finish",ConstructionGlyph.Kind.FloorFinish,"insidewalleditor_floor_finish","insidewalleditor_floor_finish_hint",()=>_runtime.SelectFloorFinish(),out _);
            PositionCell(floorFinish,3);
            _floorLevelPicker=Bar(_floorPicker.transform,"Floor level",2);
            for(int i=0;i<2;i++) {
                int level=i;var button=IconButton(_floorLevelPicker.transform,"Build level "+level,level==0?ConstructionGlyph.Kind.GroundLevel:ConstructionGlyph.Kind.UpperLevel,
                    level==0?"insidewalleditor_floor_ground":"insidewalleditor_floor_upper","insidewalleditor_floor_level_hint",()=>_runtime.SelectBuildLevel(level),out var selected);
                _floorLevels[level]=selected;PositionCell(button,i);Caption(button,level==0?WallEditorText.Get("insidewalleditor_floor_ground_short","RDC"):WallEditorText.Get("insidewalleditor_floor_upper_short","1"));if(i==0)AddDivider(_floorLevelPicker.transform,i);
            }
            _wallPicker = Bar(_panel.transform, "Wall variants", 4);
            var wallVariants = new[] { WallVariant.FullHeight, WallVariant.CounterHeight, WallVariant.CounterHeightWithTabletop, WallVariant.Exterior };
            var wallGlyphs = new[] { ConstructionGlyph.Kind.Wall, ConstructionGlyph.Kind.CounterWall, ConstructionGlyph.Kind.Countertop, ConstructionGlyph.Kind.ThickWall };
            var wallKeys = new[] { "full", "counter", "countertop", "exterior" };
            for (int i = 0; i < wallVariants.Length; i++)
            {
                var variant = wallVariants[i];
                _wallButtons[variant] = IconButton(_wallPicker.transform, variant.ToString(), wallGlyphs[i],
                    "insidewalleditor_wall_" + wallKeys[i], "insidewalleditor_hint_wall_" + wallKeys[i],
                    () => _runtime.SelectWallVariant(variant), out var selected);
                _selectedWallBackgrounds[variant] = selected;
                PositionCell(_wallButtons[variant], i);
                if (i < wallVariants.Length - 1) AddDivider(_wallPicker.transform, i);
            }
            _doorPicker = Bar(_panel.transform, "Door variants", 6);
            var variants = new[] { DoorVariant.EmptyFrame, DoorVariant.Hinged, DoorVariant.DoubleOpen, DoorVariant.DoubleEmptyFrame, DoorVariant.Garage };
            var doorGlyphs = new[] { ConstructionGlyph.Kind.Empty, ConstructionGlyph.Kind.Hinged, ConstructionGlyph.Kind.Double, ConstructionGlyph.Kind.WideEmpty, ConstructionGlyph.Kind.Garage };
            var doorTitles = new[] { "insidewalleditor_door_empty", "insidewalleditor_door_hinged", "insidewalleditor_door_double", "insidewalleditor_door_double_empty", "insidewalleditor_door_garage" };
            var doorHints = new[] { "insidewalleditor_hint_empty", "insidewalleditor_hint_opening", "insidewalleditor_hint_double", "insidewalleditor_hint_double_empty", "insidewalleditor_hint_garage" };
            for (int i = 0; i < variants.Length; i++)
            {
                var variant = variants[i];
                _doorButtons[variant] = IconButton(_doorPicker.transform, variant.ToString(), doorGlyphs[i], doorTitles[i], doorHints[i],
                    () => _runtime.SelectDoorVariant(variant), out var selected);
                _selectedDoorBackgrounds[variant] = selected;
                PositionCell(_doorButtons[variant], i);
                AddDivider(_doorPicker.transform, i);
            }
            var moveDoor = IconButton(_doorPicker.transform, "Move door", ConstructionGlyph.Kind.MoveAnchor,
                "insidewalleditor_move_door", "insidewalleditor_hint_move_door", _runtime.SelectDoorMove, out _moveDoorSelected);
            PositionCell(moveDoor, variants.Length);
            _windowPicker = Bar(_panel.transform, "Window tools", 6);
            var windowVariants = new[] { WindowVariant.Classic, WindowVariant.SixPane, WindowVariant.Bay, WindowVariant.Transom, WindowVariant.FullHeight };
            var windowGlyphs = new[] { ConstructionGlyph.Kind.ArchedWindow, ConstructionGlyph.Kind.SixPaneWindow,
                ConstructionGlyph.Kind.BayWindow, ConstructionGlyph.Kind.TransomWindow, ConstructionGlyph.Kind.TallWindow };
            var windowKeys = new[] { "classic", "sixpane", "bay", "transom", "fullheight" };
            for (int i = 0; i < windowVariants.Length; i++)
            {
                var variant = windowVariants[i];
                var button = IconButton(_windowPicker.transform, variant.ToString(), windowGlyphs[i],
                    "insidewalleditor_window_" + windowKeys[i], "insidewalleditor_hint_window_" + windowKeys[i],
                    () => _runtime.SelectWindowVariant(variant), out var selected);
                _selectedWindowBackgrounds[variant] = selected;
                PositionCell(button, i);
                AddDivider(_windowPicker.transform, i);
            }
            var moveWindow = IconButton(_windowPicker.transform, "Move window", ConstructionGlyph.Kind.MoveAnchor,
                "insidewalleditor_move_window", "insidewalleditor_hint_move_window", _runtime.SelectWindowMove, out _moveWindowSelected);
            PositionCell(moveWindow, windowVariants.Length);
            _partPicker=Bar(_panel.transform,"House structures",3);
            var partKinds=new[]{BuildingPartKind.Staircase,BuildingPartKind.Landing,BuildingPartKind.Railing};
            var partGlyphs=new[]{ConstructionGlyph.Kind.Stairs,ConstructionGlyph.Kind.Landing,ConstructionGlyph.Kind.Railing};
            var partKeys=new[]{"stairs","landing","railing"};
            for(int i=0;i<partKinds.Length;i++) {
                var kind=partKinds[i];
                var button=IconButton(_partPicker.transform,kind.ToString(),partGlyphs[i],"insidewalleditor_"+partKeys[i],
                    "insidewalleditor_hint_"+partKeys[i],()=>_runtime.SelectPart(kind),out var selected);
                _selectedPartBackgrounds[kind]=selected;PositionCell(button,i);if(i<2)AddDivider(_partPicker.transform,i);
            }
            _stairPicker=Bar(_partPicker.transform,"Staircase widths",5);
            var widths=new[]{2f,1f,1.5f,2f,3f};
            var widthKeys=new[]{"landing","1","15","2","3"};
            for(int i=0;i<widths.Length;i++) {
                var shape=i==0?StairShape.WithLanding:StairShape.Straight;float width=widths[i];
                var button=IconButton(_stairPicker.transform,"Stair "+widthKeys[i],i==0?ConstructionGlyph.Kind.StairsLanding:ConstructionGlyph.Kind.Stairs,
                    "insidewalleditor_stairs_"+widthKeys[i],"insidewalleditor_hint_stairs_"+widthKeys[i],
                    ()=>_runtime.SelectStair(shape,width),out var selected);
                _stairSelections.Add((shape,width,selected));PositionCell(button,i);if(i<4)AddDivider(_stairPicker.transform,i);
                if(i>0)WidthCaption(button,width);
            }
            _railingPicker=Bar(_partPicker.transform,"Railing styles",3);
            var railingStyles=new[]{RailingStyle.WoodBalusters,RailingStyle.HorizontalMetal,RailingStyle.Glass};
            var railingGlyphs=new[]{ConstructionGlyph.Kind.Railing,ConstructionGlyph.Kind.MetalRailing,ConstructionGlyph.Kind.GlassRailing};
            var railingKeys=new[]{"wood","metal","glass"};
            for(int i=0;i<railingStyles.Length;i++) {
                var style=railingStyles[i];
                var button=IconButton(_railingPicker.transform,style.ToString(),railingGlyphs[i],"insidewalleditor_railing_"+railingKeys[i],
                    "insidewalleditor_hint_railing_"+railingKeys[i],()=>_runtime.SelectRailing(style),out var selected);
                _railingSelections[style]=selected;PositionCell(button,i);if(i<2)AddDivider(_railingPicker.transform,i);
            }
            _anchorPicker=Bar(_panel.transform,"Move logistics",2);
            var anchorKinds=new[]{BuildingAnchorKind.HandTruck,BuildingAnchorKind.Delivery};
            var anchorGlyphs=new[]{ConstructionGlyph.Kind.HandTruck,ConstructionGlyph.Kind.DeliverySpot};
            var anchorKeys=new[]{"handtruck","delivery"};
            for(int i=0;i<anchorKinds.Length;i++) {
                var kind=anchorKinds[i];
                var button=IconButton(_anchorPicker.transform,kind.ToString(),anchorGlyphs[i],"insidewalleditor_move_"+anchorKeys[i],
                    "insidewalleditor_hint_move_"+anchorKeys[i],()=>_runtime.SelectAnchor(kind),out var selected);
                _anchorButtons[kind]=button;_anchorSelections[kind]=selected;PositionCell(button,i);if(i==0)AddDivider(_anchorPicker.transform,i);
            }
            _anchorPicker.SetActive(false);
            _partPicker.SetActive(false);
            _demolitionPicker=Bar(_panel.transform,"Demolition modes",5);
            var brush=IconButton(_demolitionPicker.transform,"Demolition brush",ConstructionGlyph.Kind.DemolitionBrush,
                "insidewalleditor_delete_brush","insidewalleditor_hint_delete_brush",()=>_runtime.SelectDemolitionBrush(),out _demolitionBrushSelected);
            PositionCell(brush,0);AddDivider(_demolitionPicker.transform,0);
            var interior=IconButton(_demolitionPicker.transform,"Remove interior walls",ConstructionGlyph.Kind.DeleteInterior,
                "insidewalleditor_delete_interior_title","insidewalleditor_hint_delete_interior",()=>_runtime.RequestMassDemolition(false),out _);
            PositionCell(interior,1);AddDivider(_demolitionPicker.transform,1);
            var all=IconButton(_demolitionPicker.transform,"Clear floor structures",ConstructionGlyph.Kind.DeleteAll,
                "insidewalleditor_delete_all_title","insidewalleditor_hint_delete_all",()=>_runtime.RequestMassDemolition(true),out _);
            PositionCell(all,2);AddDivider(_demolitionPicker.transform,2);
            _razeLevel=IconButton(_demolitionPicker.transform,"Raze current level",ConstructionGlyph.Kind.RazeLevel,
                "insidewalleditor_raze_level_title","insidewalleditor_hint_raze_level",()=>_runtime.RequestHouseClear(false),out _);
            PositionCell(_razeLevel,3);AddDivider(_demolitionPicker.transform,3);
            _clearPlot=IconButton(_demolitionPicker.transform,"Clear house plot",ConstructionGlyph.Kind.ClearPlot,
                "insidewalleditor_clear_plot_title","insidewalleditor_hint_clear_plot",()=>_runtime.RequestHouseClear(true),out _);
            PositionCell(_clearPlot,4);
            _demolitionPicker.SetActive(false);_wallPicker.SetActive(false); _windowPicker.SetActive(false); _doorPicker.SetActive(false); _panel.SetActive(false);
        }

        private void WidthCaption(Button button,float width)
            =>Caption(button,width.ToString("0.#",System.Globalization.CultureInfo.CurrentCulture)+" m");
        private void Caption(Button button,string value)
        {
            var icon=button.transform.Find("Icon").GetComponent<RectTransform>();
            icon.anchorMin=icon.anchorMax=new Vector2(.5f,.63f);icon.sizeDelta=Vector2.one*Mathf.Min(_cellSize.x,_cellSize.y)*.44f;
            var go=new GameObject("Width",typeof(RectTransform),typeof(Text));go.transform.SetParent(button.transform,false);go.layer=button.gameObject.layer;
            var rect=go.GetComponent<RectTransform>();rect.anchorMin=rect.anchorMax=new Vector2(.5f,.2f);
            rect.sizeDelta=new Vector2(_cellSize.x*.9f,_cellSize.y*.25f);
            var text=go.GetComponent<Text>();text.font=_font;text.fontSize=Mathf.Clamp(Mathf.RoundToInt(_cellSize.y*.18f),10,14);
            text.alignment=TextAnchor.MiddleCenter;text.color=Color.white;text.raycastTarget=false;
            text.text=value;
        }

        private GameObject Bar(Transform parent, string name, int count)
        {
            var bar = new GameObject(name, typeof(RectTransform)); bar.transform.SetParent(parent, false);
            bar.layer = parent.gameObject.layer;
            var rect = (RectTransform)bar.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, 0); rect.pivot = new Vector2(.5f, 1);
            rect.sizeDelta = new Vector2(count * _cellSize.x + (count - 1) * _dividerWidth, _cellSize.y);
            rect.anchoredPosition = new Vector2(0, -_barGap);
            var background = UnityEngine.Object.Instantiate(_vanillaPanelStyle.gameObject, bar.transform, false);
            background.name = "Vanilla toolbar background"; background.transform.SetAsFirstSibling();
            foreach (var graphic in background.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
            return bar;
        }

        private Button IconButton(Transform parent, string name, ConstructionGlyph.Kind glyph, string titleKey, string descriptionKey,
            UnityAction action, out GameObject selected)
        {
            var obj = new GameObject("InsideWallEditor " + name, typeof(RectTransform), typeof(Image), typeof(Button));
            obj.transform.SetParent(parent, false); obj.layer = parent.gameObject.layer; ((RectTransform)obj.transform).sizeDelta = _cellSize;
            var image = obj.GetComponent<Image>(); CopyImageStyle(_vanillaButtonStyle, image); image.raycastTarget = true;
            var button = obj.GetComponent<Button>(); button.targetGraphic = image;
            button.transition = _vanillaButtonControl.transition; button.colors = _vanillaButtonControl.colors;
            button.spriteState = _vanillaButtonControl.spriteState; button.animationTriggers = _vanillaButtonControl.animationTriggers;
            button.navigation = _vanillaButtonControl.navigation; button.onClick.AddListener(action);
            selected = UnityEngine.Object.Instantiate(_vanillaSelectedBackground, obj.transform, false);
            selected.name = "Vanilla Selected Background"; selected.transform.SetAsFirstSibling();
            foreach (var graphic in selected.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
            selected.SetActive(false);
            var icon = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(ConstructionGlyph)); icon.transform.SetParent(obj.transform, false);
            icon.layer = obj.layer;
            var iconRect = (RectTransform)icon.transform;
            iconRect.anchorMin = iconRect.anchorMax = iconRect.pivot = new Vector2(.5f,.5f);
            iconRect.sizeDelta = Vector2.one * Mathf.Min(_cellSize.x, _cellSize.y) * .56f;
            var drawing = icon.GetComponent<ConstructionGlyph>(); drawing.Symbol = glyph; drawing.color = Color.white; drawing.raycastTarget = false;
            var tooltip = obj.AddComponent<BasicTooltip>(); tooltip.titleKey = titleKey; tooltip.descriptionKey = descriptionKey;
            return button;
        }

        private void PositionCell(Button button, int index)
        {
            var rect = button.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(0,.5f); rect.pivot = new Vector2(.5f,.5f);
            rect.anchoredPosition = new Vector2(_cellSize.x * (index + .5f) + _dividerWidth * index, 0);
        }

        private void AddDivider(Transform parent, int index)
        {
            if (_vanillaDivider == null || _dividerWidth <= 0) return;
            var obj = new GameObject("Vanilla divider", typeof(RectTransform), typeof(Image)); obj.transform.SetParent(parent, false);
            obj.layer = parent.gameObject.layer;
            var image = obj.GetComponent<Image>(); CopyImageStyle(_vanillaDivider, image); image.raycastTarget = false;
            var rect = (RectTransform)obj.transform; rect.anchorMin = rect.anchorMax = new Vector2(0,.5f);
            rect.sizeDelta = new Vector2(_dividerWidth, _cellSize.y);
            rect.anchoredPosition = new Vector2(_cellSize.x * (index + 1) + _dividerWidth * (index + .5f),0);
        }

        private static Image FindToolbarBackground(GameObject section)
        {
            foreach (Transform child in section.transform)
                if (child.name == "Background" && child.TryGetComponent<Image>(out var background)) return background;
            return section.GetComponent<Image>();
        }

        internal static bool CopyImageStyle(Image source, Image destination)
        {
            if (source == null || destination == null) return false;
            destination.sprite = source.sprite; destination.overrideSprite = source.overrideSprite;
            destination.material = source.material; destination.color = source.color; destination.type = source.type;
            destination.preserveAspect = source.preserveAspect; destination.fillCenter = source.fillCenter;
            destination.fillMethod = source.fillMethod; destination.fillOrigin = source.fillOrigin;
            destination.fillAmount = source.fillAmount; destination.fillClockwise = source.fillClockwise;
            destination.pixelsPerUnitMultiplier = source.pixelsPerUnitMultiplier; destination.raycastTarget = source.raycastTarget;
            return true;
        }

        internal void Show(WallEditorMode mode)
        {
            if (!_panel.activeSelf && _nativeInfoPanel != null) { _infoWasVisible = _nativeInfoPanel.activeSelf; _nativeInfoPanel.SetActive(false); }
            _panel.SetActive(true); _toolbarSelected.SetActive(true); SetMode(mode);
        }

        internal void Hide()
        {
            _mode = WallEditorMode.None;
            if (_panel != null) _panel.SetActive(false);
            if (_toolbarSelected != null) _toolbarSelected.SetActive(false);
            if (_notice != null) _notice.SetActive(false);
            if (_nativeInfoPanel != null && InteriorDesignerUI.IsOpen && _infoWasVisible) _nativeInfoPanel.SetActive(true);
        }

        internal void SetMode(WallEditorMode mode)
        {
            if(_razeLevel!=null)_razeLevel.interactable=_runtime.IsHouse;
            if(_clearPlot!=null)_clearPlot.interactable=_runtime.IsHouse;
            _mode = mode;
            _buttons[WallEditorMode.Floor].interactable=_runtime.IsHouse;
            _floorPicker.SetActive(mode==WallEditorMode.Floor);_floorLevelPicker.SetActive(mode==WallEditorMode.Floor);
            foreach(var pair in _floorSelections)pair.Value.SetActive(pair.Key==_runtime.SelectedFloorEdit);
            foreach(var pair in _floorLevels)pair.Value.SetActive(pair.Key==_runtime.CurrentLevel);
            _floorOpeningButton.interactable=_runtime.CurrentLevel==1;
            foreach (var pair in _selectedModeBackgrounds) pair.Value.SetActive(pair.Key == mode);
            if (_wallButtons.TryGetValue(WallVariant.Exterior, out var exteriorButton)) exteriorButton.interactable = _runtime.IsHouse;
            if (_doorButtons.TryGetValue(DoorVariant.Garage, out var garageButton)) garageButton.interactable = _runtime.CanUseGarageDoor;
            foreach (var pair in _selectedWallBackgrounds) pair.Value.SetActive(pair.Key == _runtime.SelectedWallVariant);
            foreach (var pair in _selectedDoorBackgrounds) pair.Value.SetActive(!_runtime.MovingDoors && pair.Key == _runtime.SelectedDoorVariant);
            _moveDoorSelected.SetActive(_runtime.MovingDoors);
            _routesSelected.SetActive(_runtime.ShowRoutes);
            foreach (var pair in _selectedWindowBackgrounds)
                pair.Value.SetActive(!_runtime.MovingWindows && pair.Key == _runtime.SelectedWindowVariant);
            _moveWindowSelected.SetActive(_runtime.MovingWindows);
            _wallPicker.SetActive(mode == WallEditorMode.Wall);
            _buttons[WallEditorMode.Structure].interactable=_runtime.IsHouse;
            _partPicker.SetActive(mode==WallEditorMode.Structure);
            _buttons[WallEditorMode.Logistics].interactable=_runtime.IsHouse;
            _anchorPicker.SetActive(mode==WallEditorMode.Logistics);
            foreach(var pair in _anchorButtons)pair.Value.interactable=_runtime.HasAnchor(pair.Key);
            foreach(var pair in _anchorSelections)pair.Value.SetActive(pair.Key==_runtime.SelectedAnchor);
            foreach(var pair in _selectedPartBackgrounds)pair.Value.SetActive(pair.Key==_runtime.SelectedPart);
            bool stairs=_runtime.SelectedPart==BuildingPartKind.Staircase;
            _stairPicker.SetActive(stairs);
            foreach(var choice in _stairSelections)choice.selected.SetActive(choice.shape==_runtime.SelectedStairShape
                &&(choice.shape==StairShape.WithLanding||choice.width==_runtime.SelectedStairWidth));
            _railingPicker.transform.SetParent(stairs?_stairPicker.transform:_partPicker.transform,false);
            ((RectTransform)_railingPicker.transform).anchoredPosition=new Vector2(0,-_barGap);
            _railingPicker.SetActive(_runtime.SelectedPart==BuildingPartKind.Railing||(stairs&&_runtime.SelectedStairShape==StairShape.Straight));
            foreach(var pair in _railingSelections)pair.Value.SetActive(pair.Key==_runtime.SelectedRailingStyle);
            _doorPicker.SetActive(mode == WallEditorMode.Door);
            _windowPicker.SetActive(mode == WallEditorMode.Window);
            _demolitionPicker.SetActive(mode==WallEditorMode.Demolish);
            _demolitionBrushSelected.SetActive(mode==WallEditorMode.Demolish);
            if (_notice != null) _notice.SetActive(false);
        }

        internal void SetTemporaryDemolition(bool active)
        {
            var effectiveMode = active ? WallEditorMode.Demolish : _mode;
            foreach (var pair in _selectedModeBackgrounds)
                if (pair.Value != null) pair.Value.SetActive(pair.Key == effectiveMode);
        }

        internal void ShowMeasure(Vector3 start, Vector3 end, bool rectangle, float length)
        {
            string label = rectangle ? Mathf.Abs(end.x-start.x).ToString("0.#") + " × " + Mathf.Abs(end.z-start.z).ToString("0.#") + " m"
                : length.ToString("0.##") + " m";
            ShowNotice(label, false);
        }

        internal void SetStatus(string text, bool error = false)
        {
            if (!error) { if (_notice != null) _notice.SetActive(false); return; }
            ShowNotice(text,true);
        }

        private void ShowNotice(string text, bool error)
        {
            if (_notice == null)
            {
                _notice = Bar(_panel.transform, "Construction feedback", 4);
                var rect = (RectTransform)_notice.transform; rect.sizeDelta = new Vector2(rect.sizeDelta.x, _cellSize.y * 1.35f);
                var label = new GameObject("Message", typeof(RectTransform), typeof(Text)); label.transform.SetParent(_notice.transform, false);
                label.layer = _notice.layer;
                var labelRect = (RectTransform)label.transform;
                labelRect.anchorMin = Vector2.zero; labelRect.anchorMax = Vector2.one;
                labelRect.offsetMin = Vector2.one * 12; labelRect.offsetMax = Vector2.one * -12;
                _status = label.GetComponent<Text>(); _status.font = _font; _status.fontSize = Mathf.RoundToInt(_cellSize.y * .23f);
                _status.alignment = TextAnchor.MiddleLeft; _status.color = new Color(1,.65f,.6f,1); _status.raycastTarget = false;
            }
            _notice.transform.SetParent(_wallPicker.activeSelf ? _wallPicker.transform
                : _doorPicker.activeSelf ? _doorPicker.transform
                : _windowPicker.activeSelf ? _windowPicker.transform
                : _demolitionPicker.activeSelf?_demolitionPicker.transform:_panel.transform, false);
            _status.color = error ? new Color(1f,.72f,.66f) : Color.white;
            _status.alignment = error ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
            _status.resizeTextForBestFit = true;
            _status.resizeTextMinSize = 10;
            _status.resizeTextMaxSize = Mathf.Max(12, Mathf.RoundToInt(_cellSize.y * (error ? .23f : .28f)));
            _status.text = text; _notice.SetActive(true); _noticeUntil = Time.unscaledTime + 4f;
        }

        internal void Tick() { if (_notice != null && _notice.activeSelf && Time.unscaledTime >= _noticeUntil) _notice.SetActive(false); }

        internal void Destroy()
        {
            Hide(); if (_toolbarRoot != null) UnityEngine.Object.Destroy(_toolbarRoot);
            _buttons.Clear(); _doorButtons.Clear(); _selectedModeBackgrounds.Clear(); _selectedDoorBackgrounds.Clear();
            _selectedWindowBackgrounds.Clear();
            _toolbarRoot = null; _panel = null; _doorPicker = null; _notice = null;
        }
    }

    internal sealed class ConstructionBarFeedback : MonoBehaviour
    {
        internal WallEditorUi Ui;
        private void Update() => Ui?.Tick();
    }

    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class ConstructionGlyph : MaskableGraphic
    {
        internal enum Kind { Build, Wall, Door, Demolish, Empty, Hinged, Double, Window,
            ArchedWindow, SixPaneWindow, BayWindow, TallWindow, TransomWindow, CounterWall, Countertop,
            DemolitionBrush,DeleteInterior,DeleteAll, ThickWall, WideEmpty, Garage, Stairs, Landing, Railing, StairsLanding, MetalRailing, GlassRailing, MoveAnchor, HandTruck, DeliverySpot, RazeLevel, ClearPlot, Floor, FloorOpening, GroundLevel, UpperLevel, FloorFinish, Routes }
        internal Kind Symbol;
        private VertexHelper _mesh;
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear(); _mesh = mesh;
            if (Symbol == Kind.Routes)
            {
                Line(.12f,.18f,.32f,.18f); Line(.32f,.18f,.32f,.38f);
                Line(.32f,.38f,.12f,.38f); Line(.12f,.38f,.12f,.18f);
                Line(.32f,.28f,.68f,.28f); Line(.68f,.28f,.68f,.86f);
                Line(.46f,.64f,.68f,.86f); Line(.90f,.64f,.68f,.86f);
            }
            else if (Symbol == Kind.Build || Symbol == Kind.Wall)
            {
                Line(.14f,.2f,.14f,.76f); Line(.14f,.76f,.74f,.92f); Line(.74f,.92f,.74f,.36f);
                Line(.74f,.36f,.14f,.2f); Line(.43f,.28f,.43f,.84f);
                if (Symbol == Kind.Build) { Line(.74f,.92f,.9f,.78f); Line(.9f,.78f,.9f,.22f); Line(.9f,.22f,.74f,.36f); }
            }
            else if(Symbol==Kind.Floor||Symbol==Kind.FloorOpening||Symbol==Kind.GroundLevel||Symbol==Kind.UpperLevel||Symbol==Kind.FloorFinish)
            {
                Line(.12f,.35f,.7f,.35f);Line(.7f,.35f,.9f,.65f);Line(.9f,.65f,.3f,.65f);Line(.3f,.65f,.12f,.35f);
                if(Symbol==Kind.Floor){Line(.41f,.35f,.61f,.65f);Line(.21f,.5f,.8f,.5f);}
                if(Symbol==Kind.FloorOpening){Line(.38f,.44f,.62f,.44f);Line(.62f,.44f,.7f,.56f);Line(.7f,.56f,.46f,.56f);Line(.46f,.56f,.38f,.44f);}
                if(Symbol==Kind.GroundLevel){Line(.5f,.88f,.5f,.74f);Line(.5f,.74f,.42f,.82f);Line(.5f,.74f,.58f,.82f);}
                if(Symbol==Kind.UpperLevel){Line(.5f,.74f,.5f,.92f);Line(.5f,.92f,.42f,.84f);Line(.5f,.92f,.58f,.84f);}
                if(Symbol==Kind.FloorFinish){Line(.45f,.58f,.76f,.92f);Line(.76f,.92f,.86f,.82f);Line(.86f,.82f,.55f,.48f);}
            }
            else if(Symbol==Kind.Stairs || Symbol==Kind.StairsLanding)
            {
                Line(.12f,.15f,.12f,.35f);Line(.12f,.35f,.35f,.35f);Line(.35f,.35f,.35f,.57f);
                Line(.35f,.57f,.58f,.57f);Line(.58f,.57f,.58f,.8f);Line(.58f,.8f,.88f,.8f);
                Line(.12f,.57f,.77f,.97f);Line(.12f,.57f,.12f,.78f);Line(.77f,.97f,.77f,.8f);
                if(Symbol==Kind.StairsLanding){Line(.58f,.57f,.88f,.57f);Line(.88f,.57f,.88f,.8f);}
            }
            else if(Symbol==Kind.MoveAnchor)
            {
                Line(.5f,.08f,.5f,.92f);Line(.08f,.5f,.92f,.5f);
                Line(.5f,.92f,.36f,.77f);Line(.5f,.92f,.64f,.77f);Line(.5f,.08f,.36f,.23f);Line(.5f,.08f,.64f,.23f);
                Line(.08f,.5f,.23f,.36f);Line(.08f,.5f,.23f,.64f);Line(.92f,.5f,.77f,.36f);Line(.92f,.5f,.77f,.64f);
            }
            else if(Symbol==Kind.HandTruck)
            {
                Line(.27f,.16f,.27f,.9f);Line(.27f,.9f,.15f,.9f);Line(.65f,.16f,.65f,.9f);Line(.65f,.9f,.76f,.9f);
                Line(.27f,.35f,.65f,.35f);Line(.27f,.55f,.65f,.55f);Line(.27f,.75f,.65f,.75f);Line(.27f,.16f,.84f,.16f);
                Line(.2f,.12f,.2f,.24f);Line(.2f,.24f,.32f,.24f);Line(.32f,.24f,.32f,.12f);Line(.32f,.12f,.2f,.12f);
            }
            else if(Symbol==Kind.DeliverySpot)
            {
                Line(.08f,.15f,.92f,.15f);Line(.08f,.15f,.08f,.28f);Line(.92f,.15f,.92f,.28f);
                Line(.2f,.33f,.2f,.74f);Line(.2f,.74f,.5f,.9f);Line(.5f,.9f,.8f,.74f);Line(.8f,.74f,.8f,.33f);
                Line(.8f,.33f,.5f,.18f);Line(.5f,.18f,.2f,.33f);Line(.2f,.74f,.5f,.58f);Line(.5f,.58f,.8f,.74f);Line(.5f,.58f,.5f,.18f);
            }
            else if(Symbol==Kind.Landing)
            {
                Line(.1f,.3f,.7f,.3f);Line(.7f,.3f,.9f,.54f);Line(.9f,.54f,.3f,.54f);Line(.3f,.54f,.1f,.3f);
                Line(.1f,.3f,.1f,.16f);Line(.1f,.16f,.7f,.16f);Line(.7f,.16f,.7f,.3f);Line(.7f,.16f,.9f,.4f);Line(.9f,.4f,.9f,.54f);
            }
            else if(Symbol==Kind.Railing)
            {
                Line(.08f,.82f,.92f,.82f);for(int i=0;i<5;i++){float x=.16f+i*.17f;Line(x,.8f,x,.18f);}
            }
            else if(Symbol==Kind.MetalRailing)
            {
                for(int i=0;i<3;i++){float x=.12f+i*.38f;Line(x,.16f,x,.87f);}
                for(int i=0;i<3;i++){float y=.3f+i*.25f;Line(.08f,y,.92f,y);}
            }
            else if(Symbol==Kind.GlassRailing)
            {
                Line(.08f,.86f,.92f,.86f);Line(.12f,.16f,.12f,.86f);Line(.88f,.16f,.88f,.86f);
                Line(.18f,.22f,.82f,.22f);Line(.18f,.22f,.18f,.78f);Line(.82f,.22f,.82f,.78f);
                Line(.35f,.38f,.52f,.6f);Line(.5f,.38f,.67f,.6f);
            }
            else if (Symbol == Kind.ThickWall)
            {
                Line(.12f,.2f,.12f,.76f); Line(.12f,.76f,.67f,.9f); Line(.67f,.9f,.9f,.72f);
                Line(.9f,.72f,.9f,.16f); Line(.9f,.16f,.67f,.34f); Line(.67f,.34f,.12f,.2f); Line(.67f,.34f,.67f,.9f);
            }
            else if (Symbol == Kind.Garage)
            {
                Line(.08f,.12f,.08f,.9f);Line(.08f,.9f,.92f,.9f);Line(.92f,.9f,.92f,.12f);
                for(int i=0;i<5;i++)Line(.15f,.22f+i*.13f,.85f,.22f+i*.13f);
            }
            else if (Symbol == Kind.CounterWall || Symbol == Kind.Countertop)
            {
                Line(.24f,.17f,.24f,.49f); Line(.24f,.49f,.5f,.59f); Line(.5f,.59f,.5f,.27f);
                Line(.5f,.27f,.24f,.17f); Line(.5f,.59f,.78f,.49f); Line(.78f,.49f,.78f,.17f); Line(.78f,.17f,.5f,.27f);
                if (Symbol == Kind.Countertop)
                {
                    Line(.12f,.59f,.5f,.74f); Line(.5f,.74f,.88f,.59f); Line(.88f,.59f,.5f,.45f); Line(.5f,.45f,.12f,.59f);
                    Line(.12f,.59f,.12f,.54f); Line(.12f,.54f,.5f,.68f); Line(.5f,.68f,.88f,.54f); Line(.88f,.54f,.88f,.59f);
                }
            }
            else if (Symbol == Kind.ArchedWindow)
            {
                Line(.22f,.12f,.22f,.7f); Line(.22f,.7f,.32f,.85f); Line(.32f,.85f,.5f,.92f);
                Line(.5f,.92f,.68f,.85f); Line(.68f,.85f,.78f,.7f); Line(.78f,.7f,.78f,.12f);
                Line(.15f,.12f,.85f,.12f); Line(.5f,.12f,.5f,.88f); Line(.22f,.48f,.78f,.48f);
            }
            else if (Symbol == Kind.SixPaneWindow || Symbol == Kind.BayWindow || Symbol == Kind.TallWindow || Symbol == Kind.TransomWindow)
            {
                float bottom = Symbol == Kind.SixPaneWindow ? .27f : .12f;
                Line(.1f,bottom,.1f,.88f); Line(.1f,.88f,.9f,.88f); Line(.9f,.88f,.9f,bottom); Line(.9f,bottom,.1f,bottom);
                if (Symbol == Kind.BayWindow) Line(.5f,bottom,.5f,.88f);
                else
                {
                    Line(.35f,bottom,.35f,.88f); Line(.65f,bottom,.65f,.88f);
                    if (Symbol == Kind.SixPaneWindow) Line(.1f,.56f,.9f,.56f);
                    if (Symbol == Kind.TransomWindow) Line(.35f,.35f,.65f,.35f);
                }
            }
            else if (Symbol == Kind.Window)
            {
                Line(.14f,.18f,.14f,.86f); Line(.14f,.86f,.86f,.86f);
                Line(.86f,.86f,.86f,.18f); Line(.86f,.18f,.14f,.18f);
                Line(.5f,.18f,.5f,.86f); Line(.14f,.52f,.86f,.52f);
                Line(.08f,.12f,.92f,.12f);
            }
            else if(Symbol==Kind.DemolitionBrush)
            {
                Line(.42f,.48f,.78f,.88f);Line(.78f,.88f,.89f,.77f);Line(.89f,.77f,.52f,.37f);
                Line(.42f,.48f,.26f,.46f);Line(.26f,.46f,.1f,.16f);Line(.1f,.16f,.37f,.12f);
                Line(.37f,.12f,.54f,.32f);Line(.54f,.32f,.42f,.48f);Line(.23f,.19f,.35f,.37f);Line(.34f,.18f,.44f,.31f);
            }
            else if(Symbol==Kind.DeleteInterior)
            {
                Line(.14f,.18f,.14f,.81f);Line(.14f,.81f,.83f,.81f);Line(.48f,.81f,.48f,.52f);
                Line(.48f,.52f,.83f,.52f);Line(.33f,.22f,.65f,.54f);Line(.33f,.54f,.65f,.22f);
            }
            else if(Symbol==Kind.RazeLevel)
            {
                Line(.1f,.2f,.8f,.2f);Line(.8f,.2f,.93f,.34f);Line(.93f,.34f,.23f,.34f);Line(.23f,.34f,.1f,.2f);
                Line(.26f,.86f,.73f,.46f);Line(.26f,.46f,.73f,.86f);
            }
            else if(Symbol==Kind.ClearPlot)
            {
                Line(.08f,.2f,.7f,.08f);Line(.7f,.08f,.92f,.35f);Line(.92f,.35f,.3f,.47f);Line(.3f,.47f,.08f,.2f);
                Line(.28f,.86f,.72f,.53f);Line(.28f,.53f,.72f,.86f);
                Line(.4f,.19f,.4f,.31f);Line(.4f,.26f,.32f,.3f);Line(.62f,.2f,.69f,.3f);
            }
            else if(Symbol==Kind.DeleteAll)
            {
                Line(.12f,.18f,.12f,.82f);Line(.12f,.82f,.88f,.82f);Line(.88f,.82f,.88f,.18f);Line(.88f,.18f,.12f,.18f);
                Line(.29f,.31f,.71f,.69f);Line(.29f,.69f,.71f,.31f);
            }
            else if (Symbol == Kind.Demolish)
            {
                // Familiar delete silhouette: lid, handle and tapered bin.
                Line(.14f,.78f,.86f,.78f);
                Line(.36f,.78f,.36f,.91f); Line(.36f,.91f,.64f,.91f); Line(.64f,.91f,.64f,.78f);
                Line(.23f,.71f,.29f,.13f); Line(.29f,.13f,.71f,.13f); Line(.71f,.13f,.77f,.71f);
                Line(.41f,.63f,.43f,.25f); Line(.59f,.63f,.57f,.25f);
            }
            else
            {
                float left = Symbol == Kind.Double || Symbol == Kind.WideEmpty ? .05f : .2f, right = Symbol == Kind.Double || Symbol == Kind.WideEmpty ? .95f : .8f;
                Line(left,.1f,left,.9f); Line(left,.9f,right,.9f); Line(right,.9f,right,.1f);
                if (Symbol == Kind.Double)
                {
                    Line(left,.1f,.36f,.25f); Line(.36f,.25f,.36f,.79f); Line(.36f,.79f,left,.9f);
                    Line(right,.1f,.64f,.25f); Line(.64f,.25f,.64f,.79f); Line(.64f,.79f,right,.9f);
                }
                else if (Symbol != Kind.Empty && Symbol != Kind.WideEmpty)
                {
                    Line(left,.1f,.64f,.23f); Line(.64f,.23f,.64f,.78f); Line(.64f,.78f,left,.9f);
                    Line(.51f,.47f,.56f,.47f);
                }
            }
            _mesh = null;
        }
        private void Line(float ax,float ay,float bx,float by)
        {
            var rect = GetPixelAdjustedRect();
            var a = rect.min + Vector2.Scale(rect.size,new Vector2(ax,ay));
            var b = rect.min + Vector2.Scale(rect.size,new Vector2(bx,by));
            var delta = b-a; var normal = new Vector2(-delta.y,delta.x).normalized * Mathf.Min(rect.width,rect.height) * .025f;
            int index = _mesh.currentVertCount;
            foreach(var point in new[]{a-normal,a+normal,b+normal,b-normal})
            { var vertex=UIVertex.simpleVert; vertex.position=point;vertex.color=color; _mesh.AddVert(vertex); }
            _mesh.AddTriangle(index,index+1,index+2);_mesh.AddTriangle(index,index+2,index+3);
        }
    }
}
