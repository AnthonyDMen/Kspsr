using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Kspsr.KspMod
{
    internal static class LanCertificatePinPolicy
    {
        internal static bool Matches(byte[] certificateData, string expected)
        {
            if (!DigestMatches(certificateData, expected)) return false;
            try
            {
                using (var certificate = new X509Certificate2(certificateData))
                {
                    var now = DateTime.UtcNow;
                    return now >= certificate.NotBefore.ToUniversalTime() && now <= certificate.NotAfter.ToUniversalTime();
                }
            }
            catch (CryptographicException) { return false; }
        }
        internal static bool DigestMatches(byte[] certificateData, string expected)
        {
            if (certificateData == null || string.IsNullOrEmpty(expected) || expected.Length != 64) return false;
            using (var sha = SHA256.Create())
            {
                var actual = BitConverter.ToString(sha.ComputeHash(certificateData)).Replace("-", "").ToLowerInvariant();
                var diff = 0;
                for (var i = 0; i < actual.Length; i++) diff |= actual[i] ^ expected[i];
                return diff == 0;
            }
        }
        internal static string Read(string root, string baseUrl)
        {
            Uri uri;
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out uri) || uri.Scheme != "https") return null;
            var path = Path.Combine(root, "GameData/KSPSR/PluginData/lan-certificate-pin.txt");
            if (!File.Exists(path)) return null;
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length > 512) return null;
                var lines = File.ReadAllLines(path);
                if (lines.Length != 3 || lines[0] != "KSPSR-LAN-PIN-v1" || !string.Equals(lines[1], uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)) return null;
                var pin = lines[2];
                if (pin.Length != 64) return null;
                foreach (var c in pin) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return null;
                return pin;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }
}
