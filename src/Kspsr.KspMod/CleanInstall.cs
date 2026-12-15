using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Kspsr.KspMod
{
    internal static class CleanInstall
    {
        // Sorted relative path + NUL + SHA-256 + LF records for stock .cfg/.dll files
        // from Steam KSP 1.12.5.3190. Windows depot 220204, manifest
        // 895421221909357680, ships configs with different line endings.
        // Steam uses the same expansion depots on both platforms.
        private const string LinuxStock = "da6152c992c45ad1bcacae914f6f4eab082ad11395a2baab19ee8a585dc72585";
        private const string WindowsStock = "bc0eac2801b279a352e9dde33ad459a6f78643b0eb7bccb956863c9ac441e389";
        private const string MakingHistory = "9e4b6c0ff6fa91f35e64ac432bb162e1ca196996460bcdcd40312ff6c916afde";
        private const string BreakingGround = "e1e08babb23e86aa45b0ae4d39c29f6af8bdd726d565abcfd8a4990cb4d04565";
        private const string CleanCopy = "Use a clean KSP copy with KSPSR only, then restart KSP. Offline practice is available.";

        internal static string CheckGameData(string root, bool windows)
        {
            try
            {
                var gameData = Path.Combine(root, "GameData");
                RequireDirectory(gameData);
                foreach (var entry in Directory.EnumerateFileSystemEntries(gameData))
                {
                    var name = Path.GetFileName(entry);
                    if (name != "Squad" && name != "SquadExpansion" && name != "KSPSR")
                        return "Official runs blocked by extra GameData entry: " + name + ". " + CleanCopy;
                    RequireDirectory(entry);
                }

                using (var sha = SHA256.Create())
                {
                    var expectedStock = windows ? WindowsStock : LinuxStock;
                    if (Fingerprint(Path.Combine(gameData, "Squad"), sha) != expectedStock)
                        return "Official runs blocked: stock Squad configs or plugins differ from the supported " +
                            (windows ? "Windows" : "Linux") + " Steam install. " + CleanCopy;

                    var expansions = Path.Combine(gameData, "SquadExpansion");
                    if (Directory.Exists(expansions))
                    {
                        foreach (var entry in Directory.EnumerateFileSystemEntries(expansions))
                        {
                            var name = Path.GetFileName(entry);
                            var expected = name == "MakingHistory" ? MakingHistory : name == "Serenity" ? BreakingGround : null;
                            if (expected == null || Fingerprint(entry, sha) != expected)
                                return "Official runs blocked: stock expansion configs or plugins differ in " + name + ". " + CleanCopy;
                        }
                    }
                }

                var kspsr = Path.Combine(gameData, "KSPSR");
                bool pluginFound = false;
                foreach (var path in ConfigsAndPlugins(kspsr))
                {
                    if (path == "Plugins/KSPSR.dll") { pluginFound = true; continue; }
                    if (path != "PluginData/settings.cfg")
                        return "Official runs blocked by extra KSPSR config or plugin: " + path + ". " + CleanCopy;
                }
                return pluginFound ? null : "Official runs require GameData/KSPSR/Plugins/KSPSR.dll. " + CleanCopy;
            }
            catch (IOException) { return "Official runs blocked: could not verify the GameData layout. " + CleanCopy; }
            catch (UnauthorizedAccessException) { return "Official runs blocked: GameData is not readable. " + CleanCopy; }
        }

        internal static bool IsAllowedGameDataAssembly(string gameData, string location)
        {
            if (string.IsNullOrEmpty(location)) return true;
            var prefix = Path.GetFullPath(gameData).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(location);
            if (!full.StartsWith(prefix, StringComparison.Ordinal)) return true;
            var relative = full.Substring(prefix.Length).Replace(Path.DirectorySeparatorChar, '/');
            return relative == "Squad/Plugins/KSPSteamCtrlr.dll" || relative == "KSPSR/Plugins/KSPSR.dll";
        }

        private static string Fingerprint(string directory, SHA256 sha)
        {
            var inputs = new List<string>(ConfigsAndPlugins(directory));
            inputs.Sort(StringComparer.Ordinal);
            var manifest = new StringBuilder();
            foreach (var relative in inputs)
            {
                var path = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
                using (var stream = File.OpenRead(path))
                {
                    if (stream.Length > 2 * 1024 * 1024) throw new IOException("Oversized stock config or plugin.");
                    manifest.Append(relative).Append('\0').Append(Hex(sha.ComputeHash(stream))).Append('\n');
                }
            }
            return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(manifest.ToString())));
        }

        private static IEnumerable<string> ConfigsAndPlugins(string directory)
        {
            RequireDirectory(directory);
            var stack = new Stack<string>();
            stack.Push(directory);
            while (stack.Count > 0)
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(stack.Pop()))
                {
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked GameData entry.");
                    if ((attributes & FileAttributes.Directory) != 0) stack.Push(path);
                    else
                    {
                        var extension = Path.GetExtension(path);
                        if (string.Equals(extension, ".cfg", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase))
                            yield return path.Substring(directory.Length + 1).Replace(Path.DirectorySeparatorChar, '/');
                    }
                }
            }
        }

        private static void RequireDirectory(string path)
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Expected a real GameData directory.");
        }

        private static string Hex(byte[] digest) => BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
    }
}
