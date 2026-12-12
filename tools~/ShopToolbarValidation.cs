using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Rendering;

public static class ShopToolbarValidation
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static string Arg(string key) { var a = Environment.GetCommandLineArgs(); return a[Array.IndexOf(a, key) + 1]; }
    private static object Get(object obj, string key) => obj.GetType().GetField(key, All).GetValue(obj);
    private static void Set(object obj, string key, object value) => obj.GetType().GetField(key, All).SetValue(obj, value);
    private static object Call(object obj, string name, params object[] args) => obj.GetType().GetMethod(name, All).Invoke(obj, args);
    private static int Passed;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); Passed++; }
    public static void Run()
    {
        string error = null; var prior = GraphicsSettings.renderPipelineAsset; var priorQuality = QualitySettings.renderPipeline;
        try
        {
            GraphicsSettings.renderPipelineAsset = null; QualitySettings.renderPipeline = null;
            var mod = Assembly.LoadFrom(Arg("-modDll")); var fixture = typeof(InsideWallNativeValidation);
            string folder = Arg("-nativeUiStyle"); var style = JsonUtility.FromJson(File.ReadAllText(Path.Combine(folder, "toolbar-style.json")), fixture.GetNestedType("ToolbarStyle", All));
            foreach (int width in new[] { 1280, 1920 })
            {
                int height = width * 9 / 16;
                var cameraHost = new GameObject("UI review camera"); var camera = cameraHost.AddComponent<Camera>(); camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.17f, .18f, .2f); camera.orthographic = true;
                var rt = new RenderTexture(width, height, 24); camera.targetTexture = rt;
                var canvasHost = new GameObject("UI review canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
                var canvas = canvasHost.GetComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceCamera; canvas.worldCamera = camera; canvas.planeDistance = 1;
                var scaler = canvasHost.GetComponent<CanvasScaler>(); scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; scaler.referenceResolution = (Vector2)Get(style, "referenceResolution");
                canvasHost.layer = (int)Get(style, "layer");
                var templates = new GameObject("Native style references", typeof(RectTransform)); templates.transform.SetParent(canvasHost.transform, false); templates.layer = canvasHost.layer;
                Image NativeImage(string field) => (Image)fixture.GetMethod("NativeImage", All).Invoke(null, new[] { (object)templates.transform, field, Get(style, field), folder });
                var background = NativeImage("background"); var selected = NativeImage("selected"); var image = NativeImage("button"); var divider = NativeImage("divider");
                var button = image.gameObject.AddComponent<Button>(); templates.SetActive(false);
                var row = new GameObject("Native row", typeof(RectTransform)); row.transform.SetParent(canvasHost.transform, false); row.layer = canvasHost.layer;
                var rr = (RectTransform)row.transform; rr.anchorMin = rr.anchorMax = new Vector2(.5f, 1); rr.pivot = new Vector2(.5f, 1); rr.sizeDelta = new Vector2((float)Get(style, "cellWidth"), (float)Get(style, "cellHeight")); rr.anchoredPosition = new Vector2(0, -125);
                var host = new GameObject("UI review runtime"); var runtime = host.AddComponent(mod.GetType("InsideWallEditor.WallEditorRuntime", true)); ((Behaviour)runtime).enabled = false;
                runtime.GetType().GetProperty("IsHouse", All).SetValue(runtime, false);
                var ui = Activator.CreateInstance(mod.GetType("InsideWallEditor.WallEditorUi", true), All, null, new object[] { runtime, null }, null);
                Set(ui, "_vanillaPanelStyle", background); Set(ui, "_vanillaSelectedBackground", selected.gameObject); Set(ui, "_vanillaButtonStyle", image); Set(ui, "_vanillaButtonControl", button); Set(ui, "_vanillaDivider", divider);
                Set(ui, "_dividerWidth", divider.rectTransform.sizeDelta.x); Set(ui, "_cellSize", new Vector2((float)Get(style, "cellWidth"), (float)Get(style, "cellHeight"))); Set(ui, "_font", Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")); Set(ui, "_barGap", Mathf.Max(2, (float)Get(style, "cellHeight") * .06f)); Set(runtime, "_ui", ui);
                Call(ui, "BuildEntryButton", row.transform); var mode = Enum.ToObject(mod.GetType("InsideWallEditor.WallEditorMode", true), 2); Set(runtime, "_mode", mode); Call(ui, "Show", mode);
                var picker = (GameObject)Get(ui, "_doorPicker"); var choices = picker.GetComponentsInChildren<Button>(true);
                Check(choices.Length == 6, "Door commands at " + width);
                var move = choices.Single(b => b.name == "InsideWallEditor Move door");
                Check(move.interactable && move.gameObject.activeInHierarchy, "Enabled door move");
                Check(!choices.Single(b => b.name == "InsideWallEditor Garage").interactable, "Garage remains unavailable in a shop");
                move.onClick.Invoke();
                Check(((GameObject)Get(ui, "_moveDoorSelected")).activeSelf, "Move mode selected");
                choices.Single(b => b.name == "InsideWallEditor Hinged").onClick.Invoke();
                Check(!((GameObject)Get(ui, "_moveDoorSelected")).activeSelf, "Model cancels move");
                move.onClick.Invoke();
                Canvas.ForceUpdateCanvases(); typeof(CanvasScaler).GetMethod("Handle", All).Invoke(scaler, null); Canvas.ForceUpdateCanvases(); camera.Render();
                float left = width, right = 0, bottom = height, top = 0;
                foreach (var rect in new[] { (RectTransform)((GameObject)Get(ui, "_toolbarRoot")).transform, (RectTransform)((GameObject)Get(ui, "_panel")).transform, (RectTransform)picker.transform })
                {
                    var corners = new Vector3[4]; rect.GetWorldCorners(corners); foreach (var corner in corners) { var p = RectTransformUtility.WorldToScreenPoint(camera, corner); left = Mathf.Min(left, p.x); right = Mathf.Max(right, p.x); bottom = Mathf.Min(bottom, p.y); top = Mathf.Max(top, p.y); }
                }
                Check(left >= 0 && right <= width && bottom >= 0 && top <= height, "All native bar cells fit at " + width);
                int x = Mathf.Max(0, Mathf.FloorToInt(left) - 8), y = Mathf.Max(0, Mathf.FloorToInt(bottom) - 8), w = Mathf.Min(width - x, Mathf.CeilToInt(right - left) + 16), h = Mathf.Min(height - y, Mathf.CeilToInt(top - bottom) + 16);
                var texture = new Texture2D(w, h, TextureFormat.RGB24, false); var active = RenderTexture.active; RenderTexture.active = rt; texture.ReadPixels(new Rect(x, y, w, h), 0, 0); texture.Apply(); RenderTexture.active = active;
                File.WriteAllBytes(Path.Combine(Arg("-uiEvidence"), "door-toolbar-" + width + ".png"), texture.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(texture); UnityEngine.Object.DestroyImmediate(host); UnityEngine.Object.DestroyImmediate(canvasHost); UnityEngine.Object.DestroyImmediate(cameraHost); UnityEngine.Object.DestroyImmediate(rt);
            }
        }
        catch (Exception e) { error = e.ToString(); Debug.LogError(error); }
        finally
        {
            GraphicsSettings.renderPipelineAsset = prior; QualitySettings.renderPipeline = priorQuality;
            File.WriteAllText(Path.Combine(Arg("-uiEvidence"), "shop-ui.json"), JsonConvert.SerializeObject(new { passed = Passed, failed = error == null ? 0 : 1, error, scope = "Actual mod UI rendered with extracted native style at 1280 and 1920; isolated canvas, not in-game input" }, Formatting.Indented));
            EditorApplication.Exit(error == null ? 0 : 1);
        }
    }
}
