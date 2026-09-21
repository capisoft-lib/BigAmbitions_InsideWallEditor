using System;
using System.Threading.Tasks;
using BAModAPI;
using UnityEngine;

[assembly: RegisterModClass(typeof(InsideWallEditor.InsideWallEditorMod))]
[assembly: System.Reflection.AssemblyVersion("0.2.2.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("0.2.2-preview")]

namespace InsideWallEditor
{
    [ModEntryOnCityLoad]
    public sealed class InsideWallEditorMod : IModBigAmbitions
    {
        private WallEditorRuntime _runtime;
        public string[] RelativeAssetBundlePaths => Array.Empty<string>();

        public Task OnLoadAsync(ModContext context)
        {
            var host = new GameObject("InsideWallEditor runtime");
            _runtime = host.AddComponent<WallEditorRuntime>();
            try { _runtime.Initialize(context.Logger); }
            catch { UnityEngine.Object.Destroy(host); _runtime = null; throw; }
            return Task.CompletedTask;
        }

        public Task OnUnloadAsync()
        {
            if (_runtime != null)
            {
                _runtime.Dispose();
                UnityEngine.Object.Destroy(_runtime.gameObject);
                _runtime = null;
            }
            return Task.CompletedTask;
        }
    }
}
