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
    // Render the actual route triangles over a controlled floor, including a
    // closed room, a walkable gap and a piece of furniture. No player camera.
    private static void RenderRoutes(Assembly mod)
    {
        const int width=20, depth=14;
        object New(string type,params object[] args) => Activator.CreateInstance(mod.GetType("InsideWallEditor."+type,true),All,null,args,null);
        var map=New("InteriorAccessMap",width,depth,new Vector3(.25f,0,.25f),0);
        var tiles=(byte[])Get(map,"Tiles");
        for (int i=0;i<tiles.Length;i++)
        {
            int x=i%width,z=i/width;
            tiles[i]=(byte)(x>=3 && x<=5 && z>=6 && z<=8 ? 2 : 1);
            if(x!=0)Call(map,"Connect",i-1,i);
            if(z!=0)Call(map,"Connect",i-width,i);
        }
        Call(map,"AddExit",new Vector3(.25f,0,3.25f),.5f);
        Call(map,"Seal");
        var walls=(IList)Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(mod.GetType("InsideWallEditor.WallCell",true)));
        var root=new GameObject("Access overlay fixture");
        var rt=new RenderTexture(900,650,24);
        var shader=Shader.Find("Unlit/Color");
        var good=new Material(shader){color=new Color(.03f,1f,.32f)};
        var warning=new Material(shader){color=new Color(1f,.19f,.15f)};
        var paint=new Material(shader){color=new Color(.51f,.54f,.56f)};
        var active=RenderTexture.active;
        var drawing=New("AccessDrawing",root.transform,good,warning);
        try
        {
            void Wall(float x,float z,int length)
            {
                var cell=New("WallCell");
                Set(cell,"axis",1);Set(cell,"height",3.5f);Set(cell,"x",x);Set(cell,"z",z);Set(cell,"span",length);
                walls.Add(cell);
                var strip=GameObject.CreatePrimitive(PrimitiveType.Cube);
                strip.transform.SetParent(root.transform,false);
                strip.transform.localPosition=new Vector3(x,0,z+length*.5f);
                strip.transform.localScale=new Vector3(.17f,.08f,length);
                strip.GetComponent<Renderer>().sharedMaterial=paint;
            }
            Wall(4,0,4);Wall(4,5,2);Wall(7,0,7);
            Call(map,"Evaluate",walls,null,null);
            Call(drawing,"Draw",map,12+width*2,true);
            var cameraHost=new GameObject("Top view",typeof(Camera));
            var camera=cameraHost.GetComponent<Camera>();
            cameraHost.transform.SetParent(root.transform,false);
            camera.clearFlags=CameraClearFlags.SolidColor;
            camera.backgroundColor=new Color(.13f,.15f,.17f);
            camera.orthographic=true;camera.orthographicSize=3.9f;
            camera.transform.position=new Vector3(5,10,3.5f);
            camera.transform.rotation=Quaternion.Euler(90,0,0);
            camera.targetTexture=rt;camera.Render();
            RenderTexture.active=rt;
            var image=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
            image.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0);image.Apply();
            var pixels=image.GetPixels32();
            File.WriteAllBytes(Path.Combine(Arg("-uiEvidence"),"routes.png"),image.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(image);
            Check(pixels.Count(p=>p.g>180&&p.g>2*p.r)>500,"Route arrows visible from above");
            Check(pixels.Count(p=>p.r>180&&p.r>2*p.g)>500,"Obstructions and hatching visible from above");
        }
        finally
        {
            RenderTexture.active=active;
            Call(drawing,"Dispose");
            foreach(var item in new UnityEngine.Object[]{root,rt,good,warning,paint}) UnityEngine.Object.DestroyImmediate(item);
        }
    }
    public static void Run()
    {
        string error = null; var prior = GraphicsSettings.renderPipelineAsset; var priorQuality = QualitySettings.renderPipeline;
        try
        {
            GraphicsSettings.renderPipelineAsset = null; QualitySettings.renderPipeline = null;
            var mod = Assembly.LoadFrom(Arg("-modDll")); var fixture = typeof(InsideWallNativeValidation);
            RenderRoutes(mod);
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
                var routes = ((GameObject)Get(ui, "_panel")).GetComponentsInChildren<Button>(true).Single(b => b.name == "InsideWallEditor Routes");
                routes.onClick.Invoke();
                Check(((GameObject)Get(ui,"_routesSelected")).activeSelf && ((GameObject)Get(ui,"_moveDoorSelected")).activeSelf,"Route overlay preserves move mode");
                routes.onClick.Invoke();
                Check(!((GameObject)Get(ui,"_routesSelected")).activeSelf,"Routes can be hidden");
                Call(ui,"ShowMeasure",Vector3.zero,new Vector3(2,0,3),true,10f);
                var status=(Text)Get(ui,"_status");
                Check(status.text=="2 × 3 m" && !status.raycastTarget,"Non-interactive room dimensions");
                Call(ui,"SetStatus","Gardez un passage vers une sortie ou un escalier.",true);
                Check(status.gameObject.activeInHierarchy && status.text.Contains("escalier"),"French access message");
                Canvas.ForceUpdateCanvases(); typeof(CanvasScaler).GetMethod("Handle", All).Invoke(scaler, null); Canvas.ForceUpdateCanvases(); camera.Render();
                float left = width, right = 0, bottom = height, top = 0;
                foreach (var rect in new[] { (RectTransform)((GameObject)Get(ui, "_toolbarRoot")).transform, (RectTransform)((GameObject)Get(ui, "_panel")).transform, (RectTransform)picker.transform, (RectTransform)((GameObject)Get(ui, "_notice")).transform })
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
            File.WriteAllText(Path.Combine(Arg("-uiEvidence"), "shop-ui.json"), JsonConvert.SerializeObject(new { dllSha256=BitConverter.ToString(System.Security.Cryptography.SHA256.Create().ComputeHash(File.ReadAllBytes(Arg("-modDll")))).Replace("-",""), passed = Passed, failed = error == null ? 0 : 1, error, scope = "Mod toolbar with native style at 1280 and 1920, plus an offscreen route mesh on a controlled floor" }, Formatting.Indented));
            EditorApplication.Exit(error == null ? 0 : 1);
        }
    }
}
