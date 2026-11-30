using System;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace Kspsr.KspMod
{
    internal static class OnlineSettings
    {
        [DllImport("libc", SetLastError = true, EntryPoint = "chmod")]
        private static extern int Chmod(string path, uint mode);

        internal static string ValidateUrl(string input, out string normalized)
        {
            normalized = null;
            Uri uri;
            if (!Uri.TryCreate((input ?? "").Trim(), UriKind.Absolute, out uri) ||
                (uri.Scheme != "https" && uri.Scheme != "http") || string.IsNullOrWhiteSpace(uri.Host) ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || uri.AbsolutePath != "/")
                return "Enter a server base URL without a path, credentials, query or fragment.";
            IPAddress address;
            bool loopback = string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                (IPAddress.TryParse(uri.Host.Trim('[', ']'), out address) && IPAddress.IsLoopback(address));
            if (uri.Scheme != "https" && !loopback) return "Online servers require HTTPS; plain HTTP is allowed only on this computer.";
            normalized = uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
            return null;
        }
        internal static bool ValidToken(string token)
        {
            const string prefix = "kspsr_client_";
            if (token == null || token.Length != prefix.Length + 64 || !token.StartsWith(prefix, StringComparison.Ordinal)) return false;
            for (int i = prefix.Length; i < token.Length; i++) if ((token[i] < '0' || token[i] > '9') && (token[i] < 'a' || token[i] > 'f')) return false;
            return true;
        }
        internal static string LoadToken(string path)
        {
            if (!File.Exists(path)) return "";
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Token file must not be a symbolic link.");
            if ((Environment.OSVersion.Platform == PlatformID.Unix || Environment.OSVersion.Platform == PlatformID.MacOSX) && Chmod(path, 384) != 0)
                throw new IOException("Could not restrict token-file permissions.");
            var info = new FileInfo(path);
            if (info.Length > 256) throw new IOException("Token file has an invalid length.");
            var token = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (!ValidToken(token)) throw new IOException("Stored account token is invalid. Enter a new token in Settings.");
            return token;
        }
        internal static void SaveToken(string path, string token)
        {
            if (!ValidToken(token)) throw new ArgumentException("Enter a valid account token from your server.");
            SavePrivateText(path, token);
        }
        internal static string LoadPrivateText(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Private file must not be a symbolic link.");
            if ((Environment.OSVersion.Platform == PlatformID.Unix || Environment.OSVersion.Platform == PlatformID.MacOSX) && Chmod(path, 384) != 0)
                throw new IOException("Could not restrict private-file permissions.");
            if (new FileInfo(path).Length > 4096) throw new IOException("Private file is too large.");
            return File.ReadAllText(path, Encoding.UTF8);
        }
        internal static void SavePrivateText(string path, string text)
        {
            if (text == null || Encoding.UTF8.GetByteCount(text) > 4096) throw new ArgumentException("Private data is invalid or too large.");
            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory)) throw new IOException("Token directory is unavailable.");
            Directory.CreateDirectory(directory);
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0 ||
                (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                throw new IOException("Token location must not be a symbolic link.");
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // Create an empty file first, then set owner-only permissions
                // before writing any token bytes on Unix.
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if ((Environment.OSVersion.Platform == PlatformID.Unix || Environment.OSVersion.Platform == PlatformID.MacOSX) && Chmod(temp, 384) != 0)
                        throw new IOException("Could not restrict token-file permissions.");
                    var bytes = new UTF8Encoding(false).GetBytes(text);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
