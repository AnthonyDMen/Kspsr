using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Kspsr.KspMod
{
    // Only fixed KSP-relative paths can be read; the server cannot request an
    // arbitrary local file. Findings are observational and not trusted proof.
    internal static class IntegritySampler
    {
        internal static bool IsAllowed(string label)
        {
            return label == "ksp-managed-assembly" || label == "ksp-build-id" || label == "ksp-assets" || label == "ksp-firstpass" || label == "unity-core" || label == "unity-physics" || label == "unity-engine" || label == "unity-ui";
        }
        internal static Task<string> HashAsync(string root, string fileId)
        {
            return Task.Run(() => Hash(root, fileId));
        }
        internal static string Hash(string root, string fileId)
        {
            // Windows KSP uses KSP_x64_Data; Linux uses KSP_Data. Never accept
            // a server-supplied path: the file IDs below remain fixed.
            var dataFolder = Directory.Exists(Path.Combine(root, "KSP_x64_Data")) ? "KSP_x64_Data" : "KSP_Data";
            string[] parts;
            if (fileId == "ksp-managed-assembly") parts = new[] { dataFolder, "Managed", "Assembly-CSharp.dll" };
            else if (fileId == "ksp-build-id") parts = new[] { BuildIdFile(root) };
            else if (fileId == "ksp-assets") parts = new[] { dataFolder, "Managed", "KSPAssets.dll" };
            else if (fileId == "ksp-firstpass") parts = new[] { dataFolder, "Managed", "Assembly-CSharp-firstpass.dll" };
            else if (fileId == "unity-core") parts = new[] { dataFolder, "Managed", "UnityEngine.CoreModule.dll" };
            else if (fileId == "unity-physics") parts = new[] { dataFolder, "Managed", "UnityEngine.PhysicsModule.dll" };
            else if (fileId == "unity-engine") parts = new[] { dataFolder, "Managed", "UnityEngine.dll" };
            else if (fileId == "unity-ui") parts = new[] { dataFolder, "Managed", "UnityEngine.UI.dll" };
            else throw new ArgumentException("Unsupported integrity sample.");
            var path = Path.GetFullPath(root);
            foreach (var part in parts)
            {
                path = Path.Combine(path, part);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Integrity sample contains a symbolic link.");
            }
            var before = new FileInfo(path);
            var maxBytes = fileId == "ksp-build-id" ? 4096L : 16L * 1024 * 1024;
            if (!before.Exists || before.Length > maxBytes) throw new IOException("Integrity sample is unavailable or too large.");
            var length = before.Length; var write = before.LastWriteTimeUtc;
            byte[] digest;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create()) digest = sha.ComputeHash(stream);
            var after = new FileInfo(path);
            if (!after.Exists || after.Length != length || after.LastWriteTimeUtc != write) throw new IOException("Integrity sample changed during hashing.");
            return BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
        }

        private static string BuildIdFile(string root)
        {
            return Directory.Exists(Path.Combine(root, "KSP_x64_Data")) &&
                File.Exists(Path.Combine(root, "buildID64.txt")) ? "buildID64.txt" : "buildID.txt";
        }

        internal static string Storefront(string root)
        {
            try
            {
                var path = Path.Combine(Path.GetFullPath(root), BuildIdFile(root));
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length > 4096) return "unknown";
                foreach (var line in File.ReadAllLines(path))
                    if (line.Trim().StartsWith("distribution name", StringComparison.OrdinalIgnoreCase))
                    {
                        var separator = line.IndexOf('=');
                        if (separator >= 0 && string.Equals(line.Substring(separator + 1).Trim(), "steam", StringComparison.OrdinalIgnoreCase)) return "steam";
                    }
            }
            catch (Exception) { }
            return "unknown";
        }
    }
}
