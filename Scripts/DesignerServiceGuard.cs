using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Dialogs;
using Entities;
using HarmonyLib;
using UI.Dialog;
using UI.Notification;

namespace InsideWallEditor
{
    internal sealed class DesignerServiceGuard : IDisposable
    {
        internal const string PatchId = "capisoft.insidewalleditor.designer-service";
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo ContractSettings = typeof(InteriorInstallationFirmAgentDialog)
            .GetField("_interiorInstallationFirmDesignSettings", Hidden);
        private readonly Dictionary<Assembly, object> _patchers = new Dictionary<Assembly, object>();
        private static InteriorInstallationFirmDesignSettings _notifiedSettings;
        private static readonly HashSet<InteriorInstallationFirmContract> WarnedContracts = new HashSet<InteriorInstallationFirmContract>();

        internal void Install()
        {
            if (ContractSettings == null)
                throw new MissingFieldException(typeof(InteriorInstallationFirmAgentDialog).FullName, "_interiorInstallationFirmDesignSettings");
            Patch(typeof(InteriorInstallationFirmDesignSettings), "PlayerBuildingFilter", nameof(FilterBuilding), true);
            Patch(typeof(InteriorInstallationFirmAgentDialog), "OnDesignSettingsSet", nameof(BeforeConfirmSettings));
            Patch(typeof(InteriorInstallationFirmAgentDialog), "SetDesignContract", nameof(BeforeSetContract));
            Patch(typeof(InteriorInstallationFirmContract), "DoInstallation", nameof(BeforeInstallation));
        }

        private void Patch(Type targetType, string targetName, string hookName, bool postfix = false)
        {
            var target = targetType.GetMethod(targetName, Hidden | BindingFlags.Public)
                ?? throw new MissingMethodException(targetType.FullName, targetName);
            var hook = typeof(DesignerServiceGuard).GetMethod(hookName, BindingFlags.Static | BindingFlags.NonPublic);
            // Renamed Harmony assemblies have separate detours. Reuse the provider already
            // patching this method so its existing patches are preserved.
            var provider = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly => HasPatches(assembly, target))
                ?? typeof(Harmony).Assembly;
            var harmonyType = provider.GetType("HarmonyLib.Harmony", true);
            var methodType = provider.GetType("HarmonyLib.HarmonyMethod", true);
            if (!_patchers.TryGetValue(provider, out var patcher))
            {
                patcher = Activator.CreateInstance(harmonyType, new object[] { PatchId });
                _patchers.Add(provider, patcher);
            }
            var patch = harmonyType.GetMethods().Single(method => method.Name == "Patch" && method.GetParameters().Length == 5);
            var harmonyMethod = Activator.CreateInstance(methodType, new object[] { hook });
            patch.Invoke(patcher, new[] { target, postfix ? null : harmonyMethod, postfix ? harmonyMethod : null, null, null });
        }

        private static bool HasPatches(Assembly assembly, MethodBase target)
        {
            var type = assembly.GetType("HarmonyLib.Harmony");
            var info = type?.GetMethod("GetPatchInfo", new[] { typeof(MethodBase) })?.Invoke(null, new object[] { target });
            return info?.GetType().GetProperty("Owners")?.GetValue(info) is IEnumerable owners && owners.Cast<object>().Any();
        }

        private static bool IsBlocked(Address address) => WallEditorRuntime.Current?.HasPlanChanges(address) == true;

        private static void FilterBuilding(InteriorInstallationFirmDesignSettings __instance,
            BuildingRegistration buildingRegistration, ref bool __result)
        {
            if (!__result || buildingRegistration == null
                || !IsBlocked(new Address(buildingRegistration.StreetName, buildingRegistration.StreetNumber))) return;
            __result = false;
            if (_notifiedSettings == __instance) return;
            _notifiedSettings = __instance;
            NotifyBlocked();
        }

        private static bool BeforeConfirmSettings(ref DialogEntry __result)
        {
            var settings = DialogController.current?.GetInputTransform<InteriorInstallationFirmDesignSettings>(null);
            return AllowOrder(settings, ref __result);
        }

        private static bool BeforeSetContract(InteriorInstallationFirmAgentDialog __instance, ref DialogEntry __result)
        {
            return AllowOrder((InteriorInstallationFirmDesignSettings)ContractSettings.GetValue(__instance), ref __result);
        }

        private static bool AllowOrder(InteriorInstallationFirmDesignSettings settings, ref DialogEntry result)
        {
            if (!IsBlocked(settings?.selectedAddress)) return true;
            result = null;
            NotifyBlocked();
            return false;
        }

        private static bool BeforeInstallation(InteriorInstallationFirmContract __instance)
        {
            if (!IsBlocked(__instance.addressToDoTheInstallation))
            {
                WarnedContracts.Remove(__instance);
                return true;
            }
            // Preserve the native cancellation menu. Skip the whole operation before any
            // payment or furniture replacement, including orders made before a plan edit.
            if (WarnedContracts.Add(__instance))
                Notifications.ShowError("insidewalleditor_designer_pending", "insidewalleditor_designer_pending", trackOnSaveGame: false);
            return false;
        }

        private static void NotifyBlocked() => Notifications.ShowError("insidewalleditor_designer_blocked",
            "insidewalleditor_designer_blocked", trackOnSaveGame: false);

        public void Dispose()
        {
            foreach (var patcher in _patchers.Values)
                patcher.GetType().GetMethod("UnpatchAll", new[] { typeof(string) }).Invoke(patcher, new object[] { PatchId });
            _patchers.Clear();
            _notifiedSettings = null;
            WarnedContracts.Clear();
        }
    }
}
