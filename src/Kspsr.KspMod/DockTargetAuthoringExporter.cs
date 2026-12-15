using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace Kspsr.KspMod
{
    // Explicit one-time authoring tool, separate from challenge setup. It writes
    // candidates only; review/pinning in DockingTargetSetup remains mandatory.
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class DockTargetAuthoringExporter : MonoBehaviour
    {
        private const string AuthoringSave = "KSPSR-Target-Authoring";
        private const string HoverLock = "KSPSR-Target-Export";
        private const double SpinLimit = 0.00001; // rad/s; recorded for review, never changed by this tool.
        private bool visible;
        private int templateIndex;
        private string message = "Select and export the uncrewed registered stock craft after stock Launch and Set Orbit. This creates a candidate for review; it does not enable First to Dock.";
        private Vector2 scroll;
        private Rect window = new Rect(10, 248, 540, 370);

        private static bool AuthoringContext()
        {
            return HighLogic.LoadedSceneIsFlight && HighLogic.CurrentGame != null &&
                HighLogic.CurrentGame.Mode == Game.Modes.SANDBOX && HighLogic.SaveFolder == AuthoringSave &&
                new DirectoryInfo(KSPUtil.ApplicationRootPath).Name == "KSP Ranked Mod Dev" &&
                (ChallengeRunController.Instance == null || !ChallengeRunController.Instance.IsChallengeSaveActive);
        }
        public void OnGUI()
        {
            if (!AuthoringContext()) { InputLockManager.RemoveControlLock(HoverLock); return; }
            var previousSkin = GUI.skin;
            try
            {
                GUI.skin = HighLogic.Skin;
                if (GUI.Button(new Rect(10, 210, 195, 30), "Dock target authoring")) visible = !visible;
                if (visible)
                {
                    window.width = Mathf.Min(540, Screen.width - 20);
                    window.height = Mathf.Min(370, Screen.height - 20);
                    window.x = Mathf.Clamp(window.x, 10, Mathf.Max(10, Screen.width - window.width - 10));
                    window.y = Mathf.Clamp(window.y, 10, Mathf.Max(10, Screen.height - window.height - 10));
                    window = GUILayout.Window(19327363, window, Draw, "Dock Target Candidate Export",
                        GUILayout.Width(window.width), GUILayout.Height(window.height));
                }
                if (visible && window.Contains(Event.current.mousePosition)) InputLockManager.SetControlLock(ControlTypes.ALL_SHIP_CONTROLS, HoverLock);
                else InputLockManager.RemoveControlLock(HoverLock);
            }
            finally { GUI.skin = previousSkin; }
        }
        private void Draw(int id)
        {
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(Mathf.Max(100, window.height - 100)));
            Text("Authoring save: " + AuthoringSave);
            Text("Select the exact registered stock source currently in Flight:");
            var names = new string[DockTargetRegistry.Items.Length];
            for (int index = 0; index < names.Length; index++) names[index] = DockTargetRegistry.Items[index].Name;
            templateIndex = GUILayout.SelectionGrid(templateIndex, names, 2);
            var selected = DockTargetRegistry.Items[templateIndex];
            Text(selected.Name + " | " + selected.SourcePath + " | original size1 ports: " + selected.CompatiblePortCount);
            Text("Use the unchanged registered craft, zero crew, inactive engines, deployed/open docking ports and needed bays, circular equatorial Kerbin orbit at 80–140 km, normal time rate and settled motion. Do not stage or detach source parts. Export never moves the vessel or writes a game save.");
            Text(message);
            GUILayout.EndScrollView();
            if (GUILayout.Button("Export active vessel candidate + review notes")) Export();
            if (GUILayout.Button("Close")) visible = false;
            GUI.DragWindow(new Rect(0, 0, window.width, 25));
        }
        private static void Text(string value) { GUILayout.Label(value ?? "", new GUIStyle(GUI.skin.label) { wordWrap = true, richText = false }); }

        private void Export()
        {
            try
            {
                if (!AuthoringContext()) throw new InvalidOperationException("Export is allowed only in Flight in the dedicated ordinary authoring Sandbox.");
                var pathError = GamePathSafety.ValidateDataDirectory(Application.dataPath);
                if (pathError != null) throw new InvalidOperationException(pathError);
                var vessel = FlightGlobals.ActiveVessel;
                if (vessel == null || !vessel.loaded || vessel.packed || vessel.mainBody == null || vessel.mainBody.bodyName != "Kerbin" ||
                    vessel.situation != Vessel.Situations.ORBITING || vessel.GetCrewCount() != 0)
                    throw new InvalidOperationException("The active vessel must be a loaded, unpacked, uncrewed target orbiting Kerbin.");
                if (TimeWarp.CurrentRateIndex != 0) throw new InvalidOperationException("Return to normal time rate before exporting.");
                var orbit = vessel.orbit;
                if (orbit == null || !Finite(orbit.eccentricity) || orbit.eccentricity > 0.00001 ||
                    !Finite(orbit.inclination) || Math.Abs(orbit.inclination) > 0.001 ||
                    orbit.semiMajorAxis - vessel.mainBody.Radius < 79999 || orbit.semiMajorAxis - vessel.mainBody.Radius > 140001)
                    throw new InvalidOperationException("Use stock Set Orbit for a circular equatorial Kerbin orbit at 80–140 km.");
                double spin = vessel.angularVelocity.magnitude;
                if (!Finite(spin)) throw new InvalidOperationException("Angular velocity is unavailable.");
                foreach (var part in vessel.parts)
                    if (part.rb != null) spin = Math.Max(spin, part.rb.angularVelocity.magnitude);
                if (!Finite(spin) || spin > SpinLimit)
                    throw new InvalidOperationException("Target angular motion must settle below " + SpinLimit.ToString("G", CultureInfo.InvariantCulture) + " rad/s; measured " + spin.ToString("G9", CultureInfo.InvariantCulture) + ". No motion was changed.");
                var template = DockTargetRegistry.Items[templateIndex];
                CheckTemplateParts(vessel, template);

                // The stock Flight path assembles all actual part/module state.
                // No Game.AddVessel, fake VESSEL fields, orbit edits or save writes.
                var node = new ConfigNode("VESSEL");
                vessel.BackupVessel().Save(node);
                if (node.GetNodes("PART").Length != vessel.parts.Count || node.GetNode("ORBIT") == null || node.GetValue("sit") != "ORBITING")
                    throw new IOException("Stock backup did not provide a complete orbiting vessel snapshot.");
                foreach (var part in node.GetNodes("PART"))
                    if (part.GetValues("crew").Length != 0) throw new IOException("Stock snapshot unexpectedly contains crew.");
                DockingTargetSetup.DisableSnapshotStaging(node);
                var text = node.ToString(); // One named top-level VESSEL, no empty wrapper.
                var bytes = new UTF8Encoding(false).GetBytes(text);
                var digest = Hash(bytes);
                var directory = CandidateDirectory(template);
                var stem = template.Id + "-" + DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
                var candidate = Path.Combine(directory, stem + ".candidate.cfg");
                var notes = Path.Combine(directory, stem + ".review.txt");
                var review = "UNAPPROVED First to Dock target candidate\n" +
                    "Candidate: " + candidate + "\nCandidate SHA-256: " + digest + "\n" +
                    "Template ID: " + template.Id + "\nTemplate name: " + template.Name + "\nSource path: " + template.SourcePath + "\nTemplate SHA-256: " + template.SourceSha256 + "\n" +
                    "Registered original size1 ports: " + template.CompatiblePortCount + " (" + string.Join(", ", template.DockingPartNames) + ")\nApproved destination after review: " + template.SnapshotPath + "\n" +
                    "Source Sandbox: " + AuthoringSave + "\nSource vessel UUID: " + vessel.id + "\n" +
                    "Export UTC: " + DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) + "\n" +
                    "UT: " + Planetarium.GetUniversalTime().ToString("R", CultureInfo.InvariantCulture) + "\n" +
                    "Part count: " + vessel.parts.Count + "\nCrew: 0\n" +
                    "SMA: " + orbit.semiMajorAxis.ToString("R", CultureInfo.InvariantCulture) + "\nEccentricity: " + orbit.eccentricity.ToString("R", CultureInfo.InvariantCulture) +
                    "\nInclination degrees: " + orbit.inclination.ToString("R", CultureInfo.InvariantCulture) + "\nMaximum measured angular speed rad/s: " + spin.ToString("R", CultureInfo.InvariantCulture) +
                    "\n\nStock template part-name counts matched. Geometry, attachments, resources/module state, template attitude, zero-spin startup and stock save/reload still require human review. " +
                    "The candidate has scenario-only staging indices disabled; the live vessel was not modified. This file does not approve the snapshot. After review, copy the exact candidate bytes to " + template.SnapshotPath + ", pin their SHA-256 only in this template's DockTargetRegistry entry, rebuild and fully restart KSP.\n";
                WriteNew(candidate, bytes);
                try { WriteNew(notes, new UTF8Encoding(false).GetBytes(review)); }
                catch (Exception exception)
                {
                    message = "Candidate exported; review notes failed: " + exception.Message + "\n" + candidate + "\nSHA-256: " + digest;
                    UnityEngine.Debug.LogWarning("[KSPSR] " + message);
                    return;
                }
                message = "UNAPPROVED candidate exported:\n" + candidate + "\nSHA-256: " + digest + "\nReview notes:\n" + notes + "\nFirst to Dock remains blocked for this target until review and code hash pinning.";
                UnityEngine.Debug.Log("[KSPSR] " + message);
            }
            catch (Exception exception) { message = "Export blocked: " + exception.Message; UnityEngine.Debug.LogWarning("[KSPSR] " + message); }
        }
        private static void CheckTemplateParts(Vessel vessel, DockTargetTemplate template)
        {
            var expected = DockTargetRegistry.SourceInventory(template);
            int compatible = 0, available = 0;
            foreach (var part in vessel.parts)
            {
                var info = part.partInfo;
                if (info == null || info.partUrl == null || !info.partUrl.StartsWith("Squad/", StringComparison.Ordinal))
                    throw new IOException("Authoring target includes an unresolved/non-base-game part.");
                DockTargetRegistry.ConsumePart(template, expected, info.name);
                foreach (var engine in part.FindModulesImplementing<ModuleEngines>())
                    if (engine.EngineIgnited || engine.currentThrottle > 0 || engine.finalThrust > 0)
                        throw new IOException("Shut down all target engines; do not stage the registered source craft.");
                if (!DockTargetRegistry.TargetPart(template, info.name)) continue;
                var docking = part.FindModuleImplementing<ModuleDockingNode>();
                if (docking == null || docking.nodeType != "size1") throw new IOException("Registered original port is not size1: " + info.name);
                if (docking.deployAnimationController >= 0 && (docking.deployAnimator == null || docking.deployAnimator.IsMoving() || docking.deployAnimator.Progress < 0.999f))
                    throw new IOException("Fully open/deploy the original docking port and its needed bay/shield: " + info.name);
                compatible++;
                if (docking.otherNode == null && docking.dockedPartUId == 0) available++;
                else if (docking.otherNode == null || docking.otherNode.vessel != vessel)
                    throw new IOException("The target must not be docked to any external craft during authoring.");
            }
            DockTargetRegistry.RequireComplete(expected);
            if (compatible != template.CompatiblePortCount || available == 0)
                throw new IOException("Selected target's original compatible port count differs, or no original port is available. Do not detach source parts.");
        }
        private static string CandidateDirectory(DockTargetTemplate template)
        {
            var path = Path.GetFullPath(KSPUtil.ApplicationRootPath);
            foreach (var segment in new[] { "GameData", "KSPSR", "PluginData", "AuthoringCandidates", template.Id })
            {
                path = Path.Combine(path, segment);
                if (!Directory.Exists(path)) Directory.CreateDirectory(path);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Candidate output directories must not be links: " + path);
            }
            return path;
        }
        private static void WriteNew(string path, byte[] bytes)
        {
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) output.Write(bytes, 0, bytes.Length);
        }
        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
        public void OnDestroy() { InputLockManager.RemoveControlLock(HoverLock); }
    }
}
