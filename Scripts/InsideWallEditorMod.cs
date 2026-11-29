using System;
using System.Threading.Tasks;
using BAModAPI;
using UnityEngine;

[assembly: RegisterModClass(typeof(InsideWallEditor.InsideWallEditorMod))]
[assembly: RegisterModClass(typeof(InsideWallEditor.InsideWallEditorBlueprintMod))]
[assembly: RegisterModClass(typeof(InsideWallEditor.InsideWallEditorMenuMod))]
[assembly: System.Reflection.AssemblyVersion("1.0.1.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.0.1")]

namespace InsideWallEditor
{
    public abstract class WallEditorModBase : IModBigAmbitions
    {
        protected virtual bool BlueprintCreator => false;
        private WallEditorRuntime _runtime;
        public string[] RelativeAssetBundlePaths => Array.Empty<string>();

        public Task OnLoadAsync(ModContext context)
        {
            // Native creator initialization can precede activation of this scope.
            // Adopt the runtime already started at that callback instead of
            // creating a second one or requiring the callback to wait for us.
            if (BlueprintCreator && WallEditorRuntime.Current?.IsBlueprintCreatorRuntime == true)
                _runtime = WallEditorRuntime.Current;
            else _runtime = CreateRuntime(context.Logger, BlueprintCreator, context.ModId);
            return Task.CompletedTask;
        }

        internal static WallEditorRuntime CreateRuntime(IModLogger logger, bool creator, string modId)
        {
            var host = CreateRuntimeHost();
            var runtime = host.AddComponent<WallEditorRuntime>();
            try { runtime.Initialize(logger, creator, modId); return runtime; }
            catch { NativeArchitecture.Destroy(host); throw; }
        }

        internal static GameObject CreateRuntimeHost()
        {
            // Mod scopes outlive individual scenes. In particular the blueprint
            // library can replace its preview scene without unloading the scope.
            var host = new GameObject("InsideWallEditor runtime");
            if (Application.isPlaying) UnityEngine.Object.DontDestroyOnLoad(host);
            return host;
        }

        public Task OnUnloadAsync()
        {
            if (_runtime != null)
            {
                _runtime.Dispose();
                NativeArchitecture.Destroy(_runtime.gameObject);
                _runtime = null;
            }
            return Task.CompletedTask;
        }
    }

    [ModEntryOnCityLoad]
    public sealed class InsideWallEditorMod : WallEditorModBase { }

    [ModEntryOnBlueprintCreatorLoad]
    public sealed class InsideWallEditorBlueprintMod : WallEditorModBase
    {
        protected override bool BlueprintCreator => true;
    }

    // Scene startup precedes activation of its scoped mods. Keep one bridge alive
    // across menu/creator/city transitions so early blueprint opens can wait safely.
    [ModEntryOnInitializationLoad]
    public sealed class InsideWallEditorMenuMod : IModBigAmbitions
    {
        private BlueprintStructureBridge _bridge;
        public string[] RelativeAssetBundlePaths => Array.Empty<string>();
        public Task OnLoadAsync(ModContext context)
        {
            _bridge = new BlueprintStructureBridge(context.ModId, context.Logger);
            try { _bridge.Install(); }
            catch { _bridge.Dispose(); _bridge = null; throw; }
            return Task.CompletedTask;
        }
        public Task OnUnloadAsync()
        {
            _bridge?.Dispose(); _bridge = null;
            return Task.CompletedTask;
        }
    }

    // The early runtime also needs an owner when the native scoped activation
    // has not happened. Leaving the creator must release it in either order.
    internal sealed class BlueprintRuntimeLifetime : MonoBehaviour
    {
        internal WallEditorRuntime Runtime;
        private void OnDestroy()
        {
            if (Runtime == null || !ReferenceEquals(Runtime.BlueprintLifetimeOwner, this)) return;
            Runtime.Dispose();
            NativeArchitecture.Destroy(Runtime.gameObject);
        }
    }
}
