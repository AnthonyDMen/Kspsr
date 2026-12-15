using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace Kspsr.KspMod
{
    internal sealed class DockTargetTemplate
    {
        internal readonly string Id, Name, SourcePath, SourceSha256, ApprovedSnapshotSha256;
        internal readonly string[] DockingPartNames;
        internal readonly int CompatiblePortCount;
        internal string SnapshotPath { get { return "GameData/KSPSR/PluginData/FirstDockTargets/" + Id + ".vessel.cfg"; } }
        internal DockTargetTemplate(string id, string name, string source, string sourceSha, string[] ports, int count, string snapshotSha)
        { Id = id; Name = name; SourcePath = source; SourceSha256 = sourceSha; DockingPartNames = ports; CompatiblePortCount = count; ApprovedSnapshotSha256 = snapshotSha; }
    }
    // Compiled allowlist mirrors config/first-dock-targets.json. API paths never
    // become filesystem paths until all fields match one of these exact entries.
    // Every final constructor argument is an independent reviewed snapshot pin.
    internal static class DockTargetRegistry
    {
        internal const string SetupRevision = "first-dock-setup-v4";
        internal static readonly DockTargetTemplate[] Items =
        {
            new DockTargetTemplate("squad-aeris-4a-v1", "Aeris 4A", "Ships/SPH/Aeris 4A.craft", "98545d3aa4ce7e547ea78e31a6d1c1fe4eb8e17793d8f0a20b4ea577477fb9db", new[] { "dockingPortLateral" }, 1, ""),
            new DockTargetTemplate("squad-crater-crawler-v1", "Crater Crawler", "Ships/SPH/Crater Crawler.craft", "816f711a670138ef816faced16c44f0fce6c74e90d21b0ca489bb5360699f723", new[] { "dockingPort2" }, 2, ""),
            new DockTargetTemplate("squad-dynawing-v1", "Dynawing", "Ships/VAB/Dynawing.craft", "6c00be7a8392a265e2fa12914b8936bda672ff924d9fae420a97bcafed775a3e", new[] { "dockingPort1" }, 1, ""),
            new DockTargetTemplate("squad-learstar-a1-v1", "Learstar A1", "Ships/VAB/Learstar A1.craft", "a99bc42560ff010f69fa74a54997773d7b1d0823d0ed470ad39752220360c97e", new[] { "dockingPort2", "mk2DockingPort" }, 3, ""),
            new DockTargetTemplate("squad-slim-shuttle-v1", "Slim Shuttle", "Ships/VAB/Slim Shuttle.craft", "30ab2d7d125858ba491a83a3207f12cf198e4504511a3c78e34df36b39ca7390", new[] { "dockingPortLateral" }, 1, ""),
            new DockTargetTemplate("squad-space-station-core-v1", "Space Station Core", "Ships/VAB/Space Station Core.craft", "d80309774e8dd51655cdaeafc2f4a70bebfd86b766cc288be9a768ae6e761f48", new[] { "dockingPort2" }, 6, ""),
            new DockTargetTemplate("squad-super-heavy-lander-v1", "Super-Heavy Lander", "Ships/VAB/Super-Heavy Lander.craft", "4e7998c1ce69fe8f3aadbc9396c6827b339f1ffd9d1682e869ce4fa693201d44", new[] { "dockingPort2" }, 1, ""),
            new DockTargetTemplate("squad-two-stage-lander-v1", "Two-Stage Lander", "Ships/VAB/Two-Stage Lander.craft", "d341835944b95aa54ee43fa7463152f3f284d7225edbaaab89c3093bbfe2fc09", new[] { "dockingPort2" }, 1, ""),
        };
        internal static DockTargetTemplate Find(string id)
        { foreach (var entry in Items) if (entry.Id == id) return entry; return null; }
        internal static DockTargetTemplate Match(ChallengeParameters setup)
        {
            var item = setup == null ? null : Find(setup.targetTemplateId);
            if (item == null || setup.setupRevision != SetupRevision || setup.targetTemplateName != item.Name ||
                setup.targetTemplatePath != item.SourcePath || setup.targetTemplateSha256 != item.SourceSha256 ||
                setup.targetCompatiblePortCount != item.CompatiblePortCount || !Same(setup.targetDockingPartNames, item.DockingPartNames)) return null;
            return item;
        }
        internal static bool Same(string[] left, string[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int index = 0; index < left.Length; index++) if (left[index] != right[index]) return false;
            return true;
        }
        internal static string SourceFile(DockTargetTemplate item)
        {
            var path = Path.Combine(KSPUtil.ApplicationRootPath, item.SourcePath);
            // Both pilots use the same logical template. The Win64 depot ships
            // the original Crater Crawler, with its own exact source hash.
            var expected = UnityEngine.Application.platform == UnityEngine.RuntimePlatform.WindowsPlayer &&
                item.Id == "squad-crater-crawler-v1"
                ? "7485bb3c0b84d2d886479754d2ac187ec06ce8e6c426e4f7c71e43173c6da19d"
                : item.SourceSha256;
            if (!File.Exists(path) || HashFile(path) != expected)
                throw new IOException("Registered stock source is missing or has a different SHA-256: " + item.SourcePath);
            return path;
        }
        internal static Dictionary<string, int> SourceInventory(DockTargetTemplate item)
        {
            var source = ConfigNode.Load(SourceFile(item));
            if (source == null) throw new IOException("Registered stock source could not be read.");
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var part in source.GetNodes("PART"))
            {
                var key = part.GetValue("part");
                int separator = key == null ? -1 : key.LastIndexOf('_');
                if (separator <= 0) throw new IOException("Registered stock source has an invalid construction part key.");
                var name = key.Substring(0, separator);
                // Stock 1.12 upgrades these two legacy IDs when loading the
                // pinned Windows Crater Crawler. Compare their part counts as one.
                name = InventoryName(item, name);
                var available = PartLoader.getPartInfoByName(name) ?? PartLoader.getPartInfoByName(name.Replace('_', '.'));
                if (available == null || available.partUrl == null || !available.partUrl.StartsWith("Squad/", StringComparison.Ordinal))
                    throw new IOException("Registered source requires an unresolved/non-base-game part: " + name);
                name = available.name;
                result[name] = result.ContainsKey(name) ? result[name] + 1 : 1;
            }
            if (result.Count == 0) throw new IOException("Registered source contains no parts.");
            return result;
        }
        private static string InventoryName(DockTargetTemplate item, string name)
        {
            if (item.Id != "squad-crater-crawler-v1" || UnityEngine.Application.platform != UnityEngine.RuntimePlatform.WindowsPlayer) return name;
            if (name == "RCSBlock") return "RCSBlock.v2";
            if (name == "probeCoreOcto") return "probeCoreOcto.v2";
            return name;
        }
        internal static void ConsumePart(DockTargetTemplate item, Dictionary<string, int> expected, string name)
        {
            name = InventoryName(item, name);
            int count;
            if (name == null || !expected.TryGetValue(name, out count) || count == 0)
                throw new IOException("Flight part inventory does not match the selected registered stock source.");
            expected[name] = count - 1;
        }
        internal static void RequireComplete(Dictionary<string, int> expected)
        {
            var missing = new List<string>();
            foreach (var entry in expected) if (entry.Value != 0) missing.Add(entry.Key + " x" + entry.Value);
            if (missing.Count > 0) throw new IOException("Flight snapshot is missing selected stock source parts: " + string.Join(", ", missing) + ".");
        }
        internal static bool TargetPart(DockTargetTemplate item, string name)
        { return item != null && Array.IndexOf(item.DockingPartNames, name) >= 0; }
        internal static string HashFile(string path)
        {
            using (var input = File.OpenRead(path)) using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
    }
}
