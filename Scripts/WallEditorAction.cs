using System.Collections.Generic;
using System.Linq;
using BigAmbitions.InteriorDesigner;

namespace InsideWallEditor
{
    internal sealed class WallEditorAction : IRevertibleAction
    {
        private readonly WallEditorRuntime _runtime;
        private readonly string _address;
        private readonly List<WallCell> _before;
        private readonly List<WallCell> _after;

        internal WallEditorAction(WallEditorRuntime runtime, string address, IEnumerable<WallCell> before, IEnumerable<WallCell> after)
        {
            _runtime = runtime;
            _address = address;
            _before = before.Select(cell => cell.Clone()).ToList();
            _after = after.Select(cell => cell.Clone()).ToList();
        }

        public bool Do() => _runtime.ApplyState(_address, _after);
        public bool Undo() => _runtime.ApplyState(_address, _before);
    }

    internal sealed class NativeWindowAction : IRevertibleAction
    {
        private readonly WallEditorRuntime _runtime;
        private readonly string _address;
        private readonly List<NativeWallWindow> _before;
        private readonly List<NativeWallWindow> _after;

        internal NativeWindowAction(WallEditorRuntime runtime, string address,
            IEnumerable<NativeWallWindow> before, IEnumerable<NativeWallWindow> after)
        {
            _runtime = runtime;
            _address = address;
            _before = before.Select(window => window.Clone()).ToList();
            _after = after.Select(window => window.Clone()).ToList();
        }

        public bool Do() => _runtime.ApplyNativeWindows(_address, _after);
        public bool Undo() => _runtime.ApplyNativeWindows(_address, _before);
    }
}
