using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace InsideWallEditor
{
    public sealed partial class WallEditorRuntime
    {
        private int _shadowRefreshFrames;
        private void QueueShadowRefresh()=>_shadowRefreshFrames=2;
        private void LateUpdate()
        {
            if(_disposed||_shadowRefreshFrames<=0)return;
            _shadowRefreshFrames--;
            int count=0;
            foreach(var light in Object.FindObjectsOfType<HDAdditionalLightData>()) {
                if(light==null||!light.isActiveAndEnabled)continue;
                light.RequestShadowMapRendering();count++;
            }
            if(_shadowRefreshFrames==0)_logger?.Info("[InsideWallEditor] requested shadow map refresh: lights="+count);
        }
    }
}
