using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Kspsr.KspMod
{
    internal static class LanCertificatePinPolicy
    {
        internal static bool Matches(byte[] certificateData, string expected)
        {
            if (certificateData == null || certificateData.Length == 0 || certificateData.Length > 65536) return false;
            try
            {
                // Unity may deliver PEM or DER. Compare the leaf's DER bytes so
                // transport encoding and additional PEM certificates do not affect the pin.
                if (certificateData[0] != 0x30)
                {
                    const string begin = "-----BEGIN CERTIFICATE-----";
                    const string end = "-----END CERTIFICATE-----";
                    var pem = Encoding.ASCII.GetString(certificateData).TrimStart();
                    if (!pem.StartsWith(begin, StringComparison.Ordinal)) return false;
                    var last = pem.IndexOf(end, begin.Length, StringComparison.Ordinal);
                    if (last < 0) return false;
                    certificateData = Convert.FromBase64String(pem.Substring(begin.Length, last - begin.Length));
                }
                using (var certificate = new X509Certificate2(certificateData))
                {
                    var now = DateTime.UtcNow;
                    return DigestMatches(certificate.RawData, expected)
                        && now >= certificate.NotBefore.ToUniversalTime() && now <= certificate.NotAfter.ToUniversalTime();
                }
            }
            catch (CryptographicException) { return false; }
            catch (FormatException) { return false; }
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
            string origin, digest;
            return TryRead(root, out origin, out digest) && string.Equals(baseUrl, origin, StringComparison.OrdinalIgnoreCase)
                ? digest : null;
        }

        internal static string PackagedOrigin(string root)
        {
            string origin, digest;
            return TryRead(root, out origin, out digest) ? origin : null;
        }

        private static bool TryRead(string root, out string origin, out string digest)
        {
            origin = digest = null;
            var path = Path.Combine(root, "GameData/KSPSR/PluginData/lan-certificate-pin.txt");
            try
            {
                if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length > 512) return false;
                var lines = File.ReadAllLines(path);
                if (lines.Length != 3 || lines[0] != "KSPSR-LAN-PIN-v1") return false;
                string normalized;
                if (OnlineSettings.ValidateUrl(lines[1], out normalized) != null || !normalized.StartsWith("https://", StringComparison.Ordinal)
                    || !string.Equals(normalized, lines[1], StringComparison.OrdinalIgnoreCase)) return false;
                var pin = lines[2];
                if (pin.Length != 64) return false;
                foreach (var c in pin) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
                origin = normalized;
                digest = pin;
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
