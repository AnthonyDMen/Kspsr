using System;

namespace Kspsr.KspMod
{
    // Part.LoadModule skips saved modules absent from the prefab. Register an
    // inert adapter in memory so target-only state survives stock save/reload.
    // No source cfg/craft or ordinary craft behavior is changed.
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class DockTargetClampRegistration : UnityEngine.MonoBehaviour
    {
        public void Awake() { KspsrPassiveGroundClamp.EnsureRegistered(); }
    }

    // Activated only on original clamps of a source-validated target.
    // Keep their models, resources, IDs and attachments; never Release/decouple.
    // Persist the adapter because stock LaunchClamp reasserts ground contact on
    // initialization, every Update, and unpack even for an orbiting saved craft.
    public sealed class KspsrPassiveGroundClamp : PartModule
    {
        [KSPField(isPersistant = true)] public bool targetGroundAnchorDisabled;

        internal static void EnsureRegistered()
        {
            var available = PartLoader.getPartInfoByName("launchClamp1");
            if (available == null || available.partPrefab == null || available.partUrl == null ||
                !available.partUrl.StartsWith("Squad/", StringComparison.Ordinal)) return;
            var prefab = available.partPrefab;
            if (prefab.FindModuleImplementing<KspsrPassiveGroundClamp>() == null &&
                prefab.AddModule(nameof(KspsrPassiveGroundClamp)) == null)
                throw new InvalidOperationException("Could not register the persistent target-clamp adapter.");
        }

        internal static void MakePassive(Part targetPart)
        {
            if (targetPart.FindModulesImplementing<LaunchClamp>().Count == 0) return;
            var adapter = targetPart.FindModuleImplementing<KspsrPassiveGroundClamp>();
            if (adapter == null) adapter = targetPart.AddModule(nameof(KspsrPassiveGroundClamp)) as KspsrPassiveGroundClamp;
            if (adapter == null) throw new InvalidOperationException("Could not preserve the original target launch clamp as a passive orbital part.");
            adapter.targetGroundAnchorDisabled = true;
            adapter.DisableGroundAnchor();
        }

        public override void OnInitialize() { DisableGroundAnchor(); }
        public override void OnStart(StartState state) { DisableGroundAnchor(); }
        public override void OnLoad(ConfigNode node) { DisableGroundAnchor(); }
        public void OnVesselUnpack() { DisableGroundAnchor(); }
        public void LateUpdate() { DisableGroundAnchor(); }

        private void DisableGroundAnchor()
        {
            if (!targetGroundAnchorDisabled || part == null) return;
            foreach (var clamp in part.FindModulesImplementing<LaunchClamp>())
            {
                clamp.StopAllCoroutines();
                clamp.OnVesselPack(); // Stock removes its world joint; no part detachment.
                clamp.enabled = false;
                clamp.isEnabled = false;
                foreach (BaseEvent item in clamp.Events) item.active = false;
                foreach (BaseAction item in clamp.Actions) item.active = false;
            }
            part.PermanentGroundContact = false;
            part.GroundContact = false;
            if (part.vessel == null) return;
            if (part.vessel.GroundContacts != null) part.vessel.GroundContacts.Remove(part);
            part.vessel.permanentGroundContact = false;
        }
    }
}
