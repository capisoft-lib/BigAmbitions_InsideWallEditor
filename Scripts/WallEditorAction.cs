using System.Collections.Generic;
using System.Linq;
using BigAmbitions.InteriorDesigner;

namespace InsideWallEditor
{
    internal sealed class WallEditorAction : IRevertibleAction
    {
        private readonly WallEditorRuntime _runtime;
        private readonly int _attachmentId;
        private readonly string _address;
        private readonly List<WallCell> _before;
        private readonly List<WallCell> _after;
        private readonly List<string> _removedBefore, _removedAfter;
        private readonly List<NativeWallWindow> _windowsBefore,_windowsAfter;
        private readonly List<BuildingPart> _partsBefore, _partsAfter;
        private readonly List<int> _clearedBefore,_clearedAfter;
        private readonly Dictionary<string,int[]> _floorBefore;
        private Dictionary<string,int[]> _floorAfter;

        internal WallEditorAction(WallEditorRuntime runtime, string address, IEnumerable<WallCell> before, IEnumerable<WallCell> after,
            IEnumerable<string> removedBefore = null, IEnumerable<string> removedAfter = null,
            IEnumerable<NativeWallWindow> windowsBefore=null,IEnumerable<NativeWallWindow> windowsAfter=null,
            IEnumerable<BuildingPart> partsBefore=null,IEnumerable<BuildingPart> partsAfter=null,
            IEnumerable<int> clearedBefore=null,IEnumerable<int> clearedAfter=null)
        {
            _runtime = runtime;
            _attachmentId = runtime.AttachmentId;
            _address = address;
            _before = before.Select(cell => cell.Clone()).ToList();
            _after = after.Select(cell => cell.Clone()).ToList();
            _removedBefore = removedBefore?.ToList(); _removedAfter = removedAfter?.ToList();
            _windowsBefore=windowsBefore?.Select(w=>w.Clone()).ToList();_windowsAfter=windowsAfter?.Select(w=>w.Clone()).ToList();
            _partsBefore=partsBefore?.Select(p=>p.Clone()).ToList();_partsAfter=partsAfter?.Select(p=>p.Clone()).ToList();
            _clearedBefore=clearedBefore?.ToList();_clearedAfter=clearedAfter?.ToList();
            _floorBefore=runtime?.CaptureFloorTopology();
        }

        public bool Do() {
            if (!_runtime.IsCurrentAttachment(_attachmentId)) return false;

            _runtime.SetFloorTopology(_floorAfter);
            try {bool result=_runtime.ApplyState(_address,_after,_removedAfter,_windowsAfter,_partsAfter,_clearedAfter);if(result&&_floorAfter==null)_floorAfter=_runtime.CaptureFloorTopology();return result;}
            finally {_runtime.SetFloorTopology(null);}
        }
        public bool Undo() {
            if (!_runtime.IsCurrentAttachment(_attachmentId)) return false;
            _runtime.SetFloorTopology(_floorBefore);try{return _runtime.ApplyState(_address,_before,_removedBefore,_windowsBefore,_partsBefore,_clearedBefore);}finally{_runtime.SetFloorTopology(null);}}
    }

    internal sealed class NativeWindowAction : IRevertibleAction
    {
        private readonly WallEditorRuntime _runtime;
        private readonly int _attachmentId;
        private readonly string _address;
        private readonly List<NativeWallWindow> _before;
        private readonly List<NativeWallWindow> _after;
        private readonly Dictionary<string,int[]> _floorBefore;
        private Dictionary<string,int[]> _floorAfter;

        internal NativeWindowAction(WallEditorRuntime runtime, string address,
            IEnumerable<NativeWallWindow> before, IEnumerable<NativeWallWindow> after)
        {
            _runtime = runtime;
            _attachmentId = runtime.AttachmentId;
            _address = address;
            _before = before.Select(window => window.Clone()).ToList();
            _after = after.Select(window => window.Clone()).ToList();
            _floorBefore=runtime?.CaptureFloorTopology();
        }

        public bool Do() {
            if (!_runtime.IsCurrentAttachment(_attachmentId)) return false;
            _runtime.SetFloorTopology(_floorAfter);try{bool result=_runtime.ApplyNativeWindows(_address,_after);if(result&&_floorAfter==null)_floorAfter=_runtime.CaptureFloorTopology();return result;}finally{_runtime.SetFloorTopology(null);}}
        public bool Undo() {
            if (!_runtime.IsCurrentAttachment(_attachmentId)) return false;
            _runtime.SetFloorTopology(_floorBefore);try{return _runtime.ApplyNativeWindows(_address,_before);}finally{_runtime.SetFloorTopology(null);}}
    }
}
