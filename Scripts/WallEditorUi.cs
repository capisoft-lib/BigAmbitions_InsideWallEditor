using System;
using System.Collections.Generic;
using System.Reflection;
using BigAmbitions.InteriorDesigner;
using Localizor;
using UI.InteriorDesigner;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace InsideWallEditor
{
    internal enum WallEditorMode { None, Wall, Door, Window, Demolish }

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

        internal static string Title => Get("insidewalleditor_title", "INSIDE WALL EDITOR");
        internal static string Toolbar => Get("insidewalleditor_toolbar", "BUILD");
        internal static string Wall => Get("insidewalleditor_wall", "WALL");
        internal static string Door => Get("insidewalleditor_door", "DOOR");
        internal static string Window => Get("insidewalleditor_window", "WINDOW");
        internal static string Demolish => Get("insidewalleditor_demolish", "DEMOLISH");
        internal static string Done => Get("insidewalleditor_done", "RETURN TO HAND TOOL");
        internal static string Ready => Get("insidewalleditor_ready", "Ready. Construction is free in this preview.");
        internal static string Hint(WallEditorMode mode) => mode switch
        {
            WallEditorMode.Wall => Get("insidewalleditor_hint_wall", "Drag across the floor grid to build walls. Right-click cancels."),
            WallEditorMode.Door => Get("insidewalleditor_hint_opening", "Click a wall created by this mod to cut a full doorway."),
            WallEditorMode.Window => Get("insidewalleditor_hint_window", "Click a mod wall or a rectangular native wall. Click the glass with Demolish to restore a native wall."),
            WallEditorMode.Demolish => Get("insidewalleditor_hint_demolish", "Click a wall, door or window created by this mod."),
            _ => Get("insidewalleditor_hint_opening", "Click a wall created by this mod to cut a full doorway.")
        };
    }

    internal sealed class WallEditorUi
    {
        private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        internal const float PanelWidth = 520f;
        internal const float PanelHeight = 550f;
        internal const int ToolbarFontSize = 18;
        internal const int ModeFontSize = 23;
        private readonly WallEditorRuntime _runtime;
        private readonly InteriorDesignerUI _designer;
        private readonly Dictionary<WallEditorMode, Button> _buttons = new Dictionary<WallEditorMode, Button>();
        private readonly Dictionary<WallEditorMode, GameObject> _selectedModeBackgrounds = new Dictionary<WallEditorMode, GameObject>();
        private ToolButton _toolbarTool;
        private Button _toolbarButton;
        private Image _vanillaPanelStyle;
        private Image _vanillaButtonStyle;
        private Button _vanillaButtonControl;
        private GameObject _vanillaSelectedBackground;
        private GameObject _panel;
        private Text _title;
        private Text _status;
        private Text _hint;
        private Text _toolbarLabel;
        private Button _done;
        private Font _font;

        private WallEditorUi(WallEditorRuntime runtime, InteriorDesignerUI designer)
        {
            _runtime = runtime;
            _designer = designer;
        }

        internal static WallEditorUi Create(WallEditorRuntime runtime, InteriorDesignerUI designer)
        {
            var result = new WallEditorUi(runtime, designer);
            result.Build();
            return result;
        }

        private void Build()
        {
            _font = _designer.GetComponentInChildren<Text>(true)?.font;
            if (_font == null) _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            var toolbar = typeof(InteriorDesignerUI).GetField("toolbar", Hidden)?.GetValue(_designer) as GameObject;
            if (toolbar == null) throw new InvalidOperationException("Native interior-designer toolbar was not found.");
            ToolButton source = null;
            foreach (var candidate in toolbar.GetComponentsInChildren<ToolButton>(true))
                if (candidate.toolName == ToolName.Wall) { source = candidate; break; }
            if (source == null) throw new InvalidOperationException("Native wall tool button was not found.");

            _vanillaPanelStyle = FindToolbarBackground(toolbar);
            _vanillaButtonControl = typeof(ToolButton).GetField("button", Hidden)?.GetValue(source) as Button;
            _vanillaButtonStyle = _vanillaButtonControl?.targetGraphic as Image
                ?? _vanillaButtonControl?.GetComponent<Image>();
            _vanillaSelectedBackground = typeof(ToolButton).GetField("selectedBackground", Hidden)?.GetValue(source) as GameObject;

            var clone = UnityEngine.Object.Instantiate(source.gameObject, source.transform.parent);
            clone.name = "InsideWallEditor Construction Tool";
            clone.transform.SetAsLastSibling();
            _toolbarTool = clone.GetComponent<ToolButton>();
            _toolbarTool.toolName = ToolName.None;
            _toolbarButton = typeof(ToolButton).GetField("button", Hidden)?.GetValue(_toolbarTool) as Button;
            if (_toolbarButton == null) throw new InvalidOperationException("Native tool button control was not found.");
            _toolbarButton.onClick.RemoveAllListeners();
            _toolbarButton.onClick.AddListener((UnityAction)(() => _runtime.Activate(WallEditorMode.Wall)));
            _toolbarLabel = Label(clone.transform, WallEditorText.Toolbar, ToolbarFontSize, TextAnchor.LowerCenter);
            _toolbarLabel.fontStyle = FontStyle.Bold;
            _toolbarLabel.resizeTextForBestFit = true;
            _toolbarLabel.resizeTextMinSize = 12;
            _toolbarLabel.resizeTextMaxSize = ToolbarFontSize;
            Stretch(_toolbarLabel.rectTransform, 1, 1, new Vector2(2, 4), new Vector2(-4, -4));
            LayoutRebuilder.ForceRebuildLayoutImmediate(toolbar.GetComponent<RectTransform>());

            _panel = new GameObject("InsideWallEditor Construction Panel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            _panel.transform.SetParent(_designer.transform, false);
            var panelRect = (RectTransform)_panel.transform;
            panelRect.anchorMin = panelRect.anchorMax = panelRect.pivot = new Vector2(1, 1);
            panelRect.anchoredPosition = new Vector2(-28, -118);
            panelRect.sizeDelta = new Vector2(PanelWidth, PanelHeight);
            if (!CopyImageStyle(_vanillaPanelStyle, _panel.GetComponent<Image>()))
                _panel.GetComponent<Image>().color = new Color(.035f, .075f, .12f, .97f);
            _panel.SetActive(false);

            _title = Label(_panel.transform, WallEditorText.Title, 28, TextAnchor.MiddleCenter);
            _title.fontStyle = FontStyle.Bold;
            Place(_title.rectTransform, 24, -8, 472, 50);
            _buttons[WallEditorMode.Wall] = ModeButton(WallEditorMode.Wall, WallEditorText.Wall, 22, -78);
            _buttons[WallEditorMode.Door] = ModeButton(WallEditorMode.Door, WallEditorText.Door, 267, -78);
            _buttons[WallEditorMode.Window] = ModeButton(WallEditorMode.Window, WallEditorText.Window, 22, -158);
            _buttons[WallEditorMode.Demolish] = ModeButton(WallEditorMode.Demolish, WallEditorText.Demolish, 267, -158);
            _hint = Label(_panel.transform, "", 20, TextAnchor.UpperLeft);
            _hint.horizontalOverflow = HorizontalWrapMode.Wrap;
            _hint.verticalOverflow = VerticalWrapMode.Truncate;
            Place(_hint.rectTransform, 24, -246, 472, 86);
            _status = Label(_panel.transform, WallEditorText.Ready, 18, TextAnchor.UpperLeft);
            _status.horizontalOverflow = HorizontalWrapMode.Wrap;
            _status.verticalOverflow = VerticalWrapMode.Truncate;
            _status.color = new Color(.55f, .9f, 1f, 1f);
            Place(_status.rectTransform, 24, -350, 472, 78);
            _done = Button(_panel.transform, WallEditorText.Done, 24, -472, 472, 58, () => _runtime.DeactivateToHand(), 21);
        }

        private Button ModeButton(WallEditorMode mode, string text, float x, float y)
        {
            var button = Button(_panel.transform, text, x, y, 231, 64, () => _runtime.Activate(mode), ModeFontSize);
            if (_vanillaSelectedBackground != null)
            {
                var selected = UnityEngine.Object.Instantiate(_vanillaSelectedBackground, button.transform);
                selected.name = "Vanilla Selected Background";
                var rect = selected.GetComponent<RectTransform>();
                if (rect != null) Stretch(rect, 0, 0, Vector2.zero, Vector2.zero);
                foreach (var graphic in selected.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
                selected.transform.SetAsFirstSibling();
                selected.SetActive(false);
                _selectedModeBackgrounds[mode] = selected;
            }
            return button;
        }

        private Button Button(Transform parent, string text, float x, float y, float width, float height,
            UnityAction click, int fontSize = 17)
        {
            var obj = new GameObject(text, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
            obj.transform.SetParent(parent, false);
            var image = obj.GetComponent<Image>();
            if (!CopyImageStyle(_vanillaButtonStyle, image)) image.color = new Color(.12f, .24f, .34f, 1f);
            var button = obj.GetComponent<Button>();
            button.targetGraphic = image;
            if (_vanillaButtonControl != null)
            {
                button.transition = _vanillaButtonControl.transition;
                button.colors = _vanillaButtonControl.colors;
                button.spriteState = _vanillaButtonControl.spriteState;
                button.animationTriggers = _vanillaButtonControl.animationTriggers;
            }
            else
            {
                var colors = button.colors;
                colors.normalColor = Color.white;
                colors.highlightedColor = new Color(.75f, .92f, 1f, 1f);
                colors.pressedColor = new Color(.55f, .82f, 1f, 1f);
                button.colors = colors;
            }
            button.onClick.AddListener(click);
            Place((RectTransform)obj.transform, x, y, width, height);
            var label = Label(obj.transform, text, fontSize, TextAnchor.MiddleCenter);
            label.fontStyle = FontStyle.Bold;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 13;
            label.resizeTextMaxSize = fontSize;
            Stretch(label.rectTransform, 0, 0, Vector2.zero, Vector2.zero);
            return button;
        }

        private static Image FindToolbarBackground(GameObject toolbar)
        {
            if (toolbar == null) return null;
            var direct = toolbar.GetComponent<Image>();
            if (direct != null) return direct;
            foreach (var image in toolbar.GetComponentsInChildren<Image>(true))
                if (image.GetComponentInParent<ToolButton>() == null) return image;
            return toolbar.transform.parent?.GetComponent<Image>();
        }

        internal static bool CopyImageStyle(Image source, Image destination)
        {
            if (source == null || destination == null) return false;
            destination.sprite = source.sprite;
            destination.overrideSprite = source.overrideSprite;
            destination.material = source.material;
            destination.color = source.color;
            destination.type = source.type;
            destination.preserveAspect = source.preserveAspect;
            destination.fillCenter = source.fillCenter;
            destination.fillMethod = source.fillMethod;
            destination.fillOrigin = source.fillOrigin;
            destination.fillAmount = source.fillAmount;
            destination.fillClockwise = source.fillClockwise;
            destination.pixelsPerUnitMultiplier = source.pixelsPerUnitMultiplier;
            destination.raycastTarget = true;
            return true;
        }

        private Text Label(Transform parent, string text, int size, TextAnchor alignment)
        {
            var obj = new GameObject("Label", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            obj.transform.SetParent(parent, false);
            var label = obj.GetComponent<Text>();
            label.font = _font;
            label.fontSize = size;
            label.alignment = alignment;
            label.color = Color.white;
            label.text = text;
            label.raycastTarget = false;
            return label;
        }

        private static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
        }

        private static void Stretch(RectTransform rect, int unusedX, int unusedY, Vector2 min, Vector2 max)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = min;
            rect.offsetMax = max;
        }

        internal void Show(WallEditorMode mode)
        {
            RefreshTexts();
            _panel.SetActive(true);
            _toolbarTool?.SetSelected(true);
            SetMode(mode);
        }

        internal void Hide()
        {
            if (_panel != null) _panel.SetActive(false);
            _toolbarTool?.SetSelected(false);
        }

        internal void SetMode(WallEditorMode mode)
        {
            foreach (var pair in _buttons)
            {
                if (_selectedModeBackgrounds.TryGetValue(pair.Key, out var selected))
                    selected.SetActive(pair.Key == mode);
                else
                    pair.Value.GetComponent<Image>().color = pair.Key == mode
                        ? new Color(.05f, .58f, .78f, 1f)
                        : new Color(.12f, .24f, .34f, 1f);
            }
            if (_hint != null) _hint.text = WallEditorText.Hint(mode);
        }

        internal void SetStatus(string text, bool error = false)
        {
            if (_status == null) return;
            _status.text = text;
            _status.color = error ? new Color(1f, .48f, .42f, 1f) : new Color(.55f, .9f, 1f, 1f);
        }

        private void RefreshTexts()
        {
            if (_title != null) _title.text = WallEditorText.Title;
            if (_toolbarLabel != null) _toolbarLabel.text = WallEditorText.Toolbar;
            SetButtonText(_buttons[WallEditorMode.Wall], WallEditorText.Wall);
            SetButtonText(_buttons[WallEditorMode.Door], WallEditorText.Door);
            SetButtonText(_buttons[WallEditorMode.Window], WallEditorText.Window);
            SetButtonText(_buttons[WallEditorMode.Demolish], WallEditorText.Demolish);
            SetButtonText(_done, WallEditorText.Done);
        }

        private static void SetButtonText(Button button, string text)
        {
            if (button != null)
            {
                var label = button.GetComponentInChildren<Text>(true);
                if (label != null) label.text = text;
            }
        }

        internal void Destroy()
        {
            if (_toolbarTool != null) UnityEngine.Object.Destroy(_toolbarTool.gameObject);
            if (_panel != null) UnityEngine.Object.Destroy(_panel);
            _toolbarTool = null;
            _panel = null;
            _selectedModeBackgrounds.Clear();
            _vanillaPanelStyle = null;
            _vanillaButtonStyle = null;
            _vanillaButtonControl = null;
            _vanillaSelectedBackground = null;
        }
    }
}
