using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Kspsr.KspMod
{
    // A .craft is not a flight snapshot. Targets come from reviewed assets or
    // the pinned stock FlightDriver/ProtoVessel path in an owned setup scene.
    // Neither route calls Game.AddVessel in Main Menu.
    internal static class DockingTargetSetup
    {
        internal const string GeneratorRevision = "stock-flight-bootstrap-v2-passive-clamps";
        internal static string StockAssemblySha256 =>
            UnityEngine.Application.platform == UnityEngine.RuntimePlatform.WindowsPlayer
                ? "d9e42483f25ee80a9c11d6c1c0a0d29b4ec78c1e08d76c971b71580c9cce51e4"
                : "aa081a35615a3b05de653fba7c29945336ad6c037f6b451665a07a4e60585ad1";
        internal const string RunSnapshotFile = "kspsr-target.vessel.cfg";
        internal static string OrbitSummary(ChallengeParameters setup)
        {
            double sma = 600000d + setup.targetAltitudeM;
            return "Kerbin Pe " + ((sma * (1d - setup.targetEccentricity) - 600000d) / 1000d).ToString("F1", CultureInfo.InvariantCulture) +
                " / Ap " + ((sma * (1d + setup.targetEccentricity) - 600000d) / 1000d).ToString("F1", CultureInfo.InvariantCulture) +
                " km | i " + setup.targetInclinationDeg.ToString("F0", CultureInfo.InvariantCulture) +
                "° | e " + setup.targetEccentricity.ToString("F3", CultureInfo.InvariantCulture) +
                " | LAN " + setup.targetLanDeg.ToString("F0", CultureInfo.InvariantCulture) +
                "° | argPe " + setup.targetArgumentOfPeriapsisDeg.ToString("F0", CultureInfo.InvariantCulture) +
                "° | phase " + setup.targetMeanAnomalyAtEpochRad.ToString("F6", CultureInfo.InvariantCulture) + " rad";
        }
        internal static bool NeedsBootstrap(ChallengeParameters setup)
        { var item = DockTargetRegistry.Match(setup); return item != null && string.IsNullOrEmpty(item.ApprovedSnapshotSha256); }
        internal static string CheckAvailability(ChallengeParameters setup)
        {
            var template = DockTargetRegistry.Match(setup);
            if (template == null || setup.targetBody != "Kerbin" || setup.dockingPartName != "dockingPort2" || setup.dockingNodeType != "size1" ||
                !DockOrbitPolicy.Valid(setup) ||
                setup.targetEpochUniversalTime != setup.initialUniversalTime)
                return "First to Dock setup does not match the registered stock target/orbit/ports. Refresh current parameters.";
            // The same DockOrbitPolicy physical bounds govern parameter
            // acceptance and the actual protected stock-placement checks.
            DockTargetRegistry.SourceFile(template);
            KspsrPassiveGroundClamp.EnsureRegistered();
            var assembly = Path.Combine(UnityEngine.Application.dataPath, "Managed/Assembly-CSharp.dll");
            if (!File.Exists(assembly) || DockTargetRegistry.HashFile(assembly) != StockAssemblySha256)
                return "First to Dock requires the pinned stock KSP 1.12.5 assembly for target initialization. No save was created.";
            if (NeedsBootstrap(setup)) return null; // Stock derives the snapshot in the isolated setup Flight scene.
            var snapshot = Path.Combine(KSPUtil.ApplicationRootPath, template.SnapshotPath);
            if (!File.Exists(snapshot)) return "First to Dock setup blocked: missing reviewed " + template.SnapshotPath + ". No save was created.";
            if (DockTargetRegistry.HashFile(snapshot) != template.ApprovedSnapshotSha256) return "First to Dock setup blocked: selected target snapshot SHA-256 differs from its approved pin. No save was created.";
            return null;
        }

        internal static ConfigNode Prepare(ChallengeParameters setup, out DockTargetManifest manifest)
        {
            manifest = null;
            var error = CheckAvailability(setup);
            if (error != null) throw new InvalidOperationException(error);
            var template = DockTargetRegistry.Match(setup);
            var root = ConfigNode.Load(Path.Combine(KSPUtil.ApplicationRootPath, template.SnapshotPath));
            if (root == null || root.GetNodes("VESSEL").Length != 1) throw new IOException("Reviewed snapshot must contain exactly one flight-ready VESSEL node.");
            var vessel = root.GetNode("VESSEL");
            return PrepareSnapshot(setup, vessel, false, out manifest);
        }
        internal static ConfigNode PrepareSnapshot(ChallengeParameters setup, ConfigNode vessel, bool stockGenerated, out DockTargetManifest manifest)
        {
            var template = DockTargetRegistry.Match(setup);
            if (template == null) throw new IOException("Target setup does not match the source registry.");
            if (vessel.GetValue("sit") != "ORBITING" || vessel.GetNode("ORBIT") == null || vessel.GetNodes("PART").Length == 0 ||
                !vessel.HasValue("rot") || !vessel.HasValue("root")) throw new IOException("Reviewed target snapshot is not a complete orbiting flight vessel.");
            var inventory = DockTargetRegistry.SourceInventory(template);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var ports = new List<string>();
            foreach (var part in vessel.GetNodes("PART"))
            {
                var name = part.GetValue("name");
                DockTargetRegistry.ConsumePart(template, inventory, name);
                var available = PartLoader.getPartInfoByName(name);
                if (available == null || available.partUrl == null || !available.partUrl.StartsWith("Squad/", StringComparison.Ordinal))
                    throw new IOException("Reviewed target includes a non-stock or unresolved part: " + name);
                uint uid;
                var text = part.GetValue("uid");
                if (!uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uid) || uid == 0 ||
                    uid.ToString(CultureInfo.InvariantCulture) != text || !ids.Add(text) || part.GetValues("crew").Length != 0)
                    throw new IOException("Target snapshot must have unique nonzero flight IDs and no crew.");
                if (DockTargetRegistry.TargetPart(template, name))
                {
                    var docking = available.partPrefab.FindModuleImplementing<ModuleDockingNode>();
                    if (docking == null || docking.nodeType != "size1") throw new IOException("Registered target port prefab is not size1: " + name);
                    ports.Add(text);
                }
                ValidateInactiveModules(part, available);
            }
            DockTargetRegistry.RequireComplete(inventory);
            if (ports.Count != template.CompatiblePortCount) throw new IOException("Target snapshot original size1 port count differs from the selected registry entry.");
            var topology = ReadTopology(vessel);
            var targetId = DeterministicId(setup.seed);
            vessel.SetValue("pid", targetId.ToString("N"), true);
            vessel.SetValue("name", "KSPSR Target — " + template.Name, true);
            DisableSnapshotStaging(vessel);
            var kerbin = FlightGlobals.GetBodyByName("Kerbin");
            if (kerbin == null) throw new IOException("Stock Kerbin body is unavailable for target orbit setup.");
            var orbit = vessel.GetNode("ORBIT");
            Set(orbit, "SMA", kerbin.Radius + setup.targetAltitudeM);
            Set(orbit, "ECC", setup.targetEccentricity);
            Set(orbit, "INC", setup.targetInclinationDeg);
            Set(orbit, "LPE", setup.targetArgumentOfPeriapsisDeg);
            Set(orbit, "LAN", setup.targetLanDeg);
            Set(orbit, "MNA", setup.targetMeanAnomalyAtEpochRad);
            Set(orbit, "EPH", setup.targetEpochUniversalTime);
            orbit.SetValue("REF", kerbin.flightGlobalsIndex.ToString(CultureInfo.InvariantCulture), true);
            manifest = new DockTargetManifest { templateId = template.Id, templateSha256 = template.SourceSha256,
                snapshotSha256 = template.ApprovedSnapshotSha256, templatePath = template.SourcePath, templateName = template.Name,
                dockingPartNames = template.DockingPartNames, compatiblePortCount = template.CompatiblePortCount, vesselId = targetId.ToString(),
                originalPartFlightIds = new List<string>(ids).ToArray(), originalPortFlightIds = ports.ToArray(), topology = topology };
            if (stockGenerated)
            {
                manifest.generatorRevision = GeneratorRevision;
                manifest.stockAssemblySha256 = StockAssemblySha256;
                manifest.snapshotSha256 = HashSnapshot(vessel);
            }
            return vessel;
        }
        internal static string HashSnapshot(ConfigNode snapshot)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(snapshot.ToString()))).Replace("-", "").ToLowerInvariant();
        }
        internal static bool ManifestMatches(ChallengeParameters setup, DockTargetManifest manifest, string runFolder)
        {
            var template = DockTargetRegistry.Match(setup);
            if (template == null || manifest == null || manifest.templateId != template.Id || manifest.templateSha256 != template.SourceSha256 ||
                string.IsNullOrEmpty(manifest.snapshotSha256)) return false;
            if (string.IsNullOrEmpty(manifest.generatorRevision)) return manifest.snapshotSha256 == template.ApprovedSnapshotSha256;
            if (manifest.generatorRevision != GeneratorRevision || manifest.stockAssemblySha256 != StockAssemblySha256) return false;
            var file = Path.Combine(KSPUtil.ApplicationRootPath, "saves", runFolder, RunSnapshotFile);
            try { return File.Exists(file) && DockTargetRegistry.HashFile(file) == manifest.snapshotSha256; }
            catch (Exception) { return false; }
        }
        internal static void DisableSnapshotStaging(ConfigNode vessel)
        {
            // Scenario-only staging metadata on the stock flight snapshot; no
            // parts, resources, connections or live authoring craft are changed.
            vessel.SetValue("stg", "-1", true);
            foreach (var part in vessel.GetNodes("PART"))
            {
                part.SetValue("istg", "-1", true);
                part.SetValue("dstg", "-1", true);
                part.SetValue("sqor", "-1", true);
                part.SetValue("sidx", "-1", true);
            }
        }
        private static void ValidateInactiveModules(ConfigNode part, AvailablePart available)
        {
            bool hasClamp = available.partPrefab.FindModuleImplementing<LaunchClamp>() != null;
            int adapters = 0, clamps = 0;
            foreach (var module in part.GetNodes("MODULE"))
            {
                var name = module.GetValue("name");
                if (name == nameof(KspsrPassiveGroundClamp))
                {
                    adapters++;
                    if (!bool.TryParse(module.GetValue("targetGroundAnchorDisabled"), out var passive) || !passive)
                        throw new IOException("Target launch-clamp adapter is not active: " + available.name);
                }
                if (name == "LaunchClamp")
                {
                    clamps++;
                    if (!bool.TryParse(module.GetValue("isEnabled"), out var enabled) || enabled)
                        throw new IOException("Target launch clamp remains active: " + available.name);
                }
                if ((name == "ModuleEngines" || name == "ModuleEnginesFX") &&
                    (!bool.TryParse(module.GetValue("EngineIgnited"), out var ignited) || ignited))
                    throw new IOException("Target engine state is missing or active: " + available.name);
            }
            if ((hasClamp && (adapters != 1 || clamps != 1)) || (!hasClamp && adapters != 0))
                throw new IOException("Target launch-clamp adapter does not match the original stock part: " + available.name);
            var docking = available.partPrefab.FindModuleImplementing<ModuleDockingNode>();
            if (docking == null || docking.deployAnimationController < 0) return;
            var modules = part.GetNodes("MODULE");
            // Saved MODULE order is stock part module order. Require the original
            // deploying port's saved animation fully open before blank VAB setup.
            int index = docking.deployAnimationController;
            if (index >= modules.Length || modules[index].GetValue("name") != "ModuleAnimateGeneric" ||
                !double.TryParse(modules[index].GetValue("animTime"), NumberStyles.Float, CultureInfo.InvariantCulture, out var progress) ||
                !Finite(progress) || progress < 0.999)
                throw new IOException("Target docking port must be authored fully deployed/open: " + available.name);
        }

        private static DockTargetPartTopology[] ReadTopology(ConfigNode vessel)
        {
            var parts = vessel.GetNodes("PART");
            int rootIndex;
            if (!int.TryParse(vessel.GetValue("root"), NumberStyles.None, CultureInfo.InvariantCulture, out rootIndex) || rootIndex >= parts.Length)
                throw new IOException("Target snapshot has an invalid root index.");
            var result = new DockTargetPartTopology[parts.Length];
            var parents = new int[parts.Length];
            var flightIds = new string[parts.Length];
            for (int index = 0; index < parts.Length; index++) flightIds[index] = parts[index].GetValue("uid");
            for (int index = 0; index < parts.Length; index++)
            {
                var part = parts[index];
                int parentIndex, attachMode;
                if (!int.TryParse(part.GetValue("parent"), NumberStyles.Integer, CultureInfo.InvariantCulture, out parentIndex) ||
                    (index != rootIndex && (parentIndex < 0 || parentIndex >= parts.Length || parentIndex == index)) ||
                    !int.TryParse(part.GetValue("attm"), NumberStyles.Integer, CultureInfo.InvariantCulture, out attachMode) ||
                    !part.HasValue("position") || !part.HasValue("rotation"))
                    throw new IOException("Target snapshot lacks valid parent/attachment/transform data.");
                parents[index] = parentIndex;
                var position = KSPUtil.ParseVector3d(part.GetValue("position"));
                var rotation = KSPUtil.ParseQuaternion(part.GetValue("rotation"));
                if (!Finite(position.x) || !Finite(position.y) || !Finite(position.z) || !Finite(rotation.x) ||
                    !Finite(rotation.y) || !Finite(rotation.z) || !Finite(rotation.w) ||
                    Math.Abs(rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w - 1) > 0.001)
                    throw new IOException("Target snapshot has an invalid pristine part transform.");
                var stack = new List<DockTargetAttachment>();
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var text in part.GetValues("attN"))
                {
                    var attachment = DockTargetAttachmentCodec.Read(text, flightIds, index, false);
                    if (!names.Add(attachment.nodeId)) throw new IOException("Target snapshot has duplicate attachment node identifiers.");
                    stack.Add(attachment);
                }
                var surface = DockTargetAttachmentCodec.Read(part.GetValue("srfN"), flightIds, index, true);
                // Preserve this endpoint independently of the parent graph:
                // Slim Shuttle has stock stack-attached tanks whose saved srfN
                // still references a radial decoupler rather than their parent.
                result[index] = new DockTargetPartTopology { flightId = part.GetValue("uid"), partName = part.GetValue("name"),
                    parentFlightId = index == rootIndex ? "" : parts[parentIndex].GetValue("uid"), attachMode = attachMode,
                    position = part.GetValue("position"), rotation = part.GetValue("rotation"),
                    surfaceAttachment = surface, attachments = stack.ToArray() };
            }
            // Every part must reach the approved root, with no parent cycle.
            for (int index = 0; index < parts.Length; index++)
            {
                var visited = new HashSet<int>();
                var cursor = index;
                while (cursor != rootIndex)
                {
                    if (!visited.Add(cursor)) throw new IOException("Target snapshot parent topology is cyclic.");
                    cursor = parents[cursor];
                }
            }
            return result;
        }
        internal static void PopulateFlightState(Game game, ConfigNode target, double initialUt)
        {
            var state = new ConfigNode("FLIGHTSTATE");
            state.AddValue("version", "1.12.5");
            state.AddValue("UT", initialUt.ToString("R", CultureInfo.InvariantCulture));
            state.AddValue("activeVessel", "0");
            if (target != null) state.AddNode(target);
            // Constructor parses ProtoVessels; Load() is reserved for the stock
            // later editor/flight scene. No live vessel or flight UI is spawned here.
            game.flightState = new FlightState(state, game);
        }
        private static Guid DeterministicId(int seed)
        {
            using (var sha = SHA256.Create())
            {
                var digest = sha.ComputeHash(Encoding.UTF8.GetBytes("kspsr:first-dock:v1:" + seed.ToString(CultureInfo.InvariantCulture) + ":target-vessel"));
                var bytes = new byte[16]; Array.Copy(digest, bytes, bytes.Length); return new Guid(bytes);
            }
        }
        private static void Set(ConfigNode node, string name, double value) { node.SetValue(name, value.ToString("R", CultureInfo.InvariantCulture), true); }
        private static bool Finite(double number) { return !double.IsNaN(number) && !double.IsInfinity(number); }
    }
}
