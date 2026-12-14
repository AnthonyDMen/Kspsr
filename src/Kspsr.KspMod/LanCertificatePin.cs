using UnityEngine.Networking;

namespace Kspsr.KspMod
{
    // A LAN test may pin exactly one HTTPS certificate and authority. All
    // other requests retain Unity's default TLS certificate verification.
    internal sealed class LanCertificatePin : CertificateHandler
    {
        private readonly string expected;
        private LanCertificatePin(string value) { expected = value; }
        internal volatile bool Rejected;
        protected override bool ValidateCertificate(byte[] certificateData)
        {
            if (LanCertificatePinPolicy.Matches(certificateData, expected)) return true;
            Rejected = true;
            return false;
        }
        internal static LanCertificatePin For(string root, string baseUrl)
        {
            var pin = LanCertificatePinPolicy.Read(root, baseUrl);
            return pin == null ? null : new LanCertificatePin(pin);
        }
    }
}
