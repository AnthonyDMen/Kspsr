using System;
using System.IO;
using System.Net;
using System.Text;

namespace Kspsr.KspMod
{
    // Instance-scoped TLS validation for players whose Unity transport cannot
    // reach the pinned LAN origin. No ambient proxy, redirects or global trust changes.
    internal sealed class PinnedLanRequest
    {
        private readonly HttpWebRequest request;
        private readonly byte[] payload;
        private volatile bool certificateRejected;
        internal long StatusCode { get; private set; }
        internal string ContentType { get; private set; }
        internal string RetryAfter { get; private set; }
        internal string Body { get; private set; }
        internal string Error { get; private set; }

        internal PinnedLanRequest(string url, string method, string json, string token, string pin)
        {
            request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.KeepAlive = false;
            request.ConnectionGroupName = "KSPSR-pinned-" + pin;
            request.Timeout = 10000;
            request.ReadWriteTimeout = 10000;
            request.Accept = "application/json";
            request.ServerCertificateValidationCallback = (sender, certificate, chain, errors) =>
            {
                var valid = certificate != null && LanCertificatePinPolicy.Matches(certificate.GetRawCertData(), pin);
                certificateRejected = !valid;
                return valid;
            };
            if (!string.IsNullOrEmpty(token)) request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            if (json != null)
            {
                payload = Encoding.UTF8.GetBytes(json);
                request.ContentType = "application/json";
                request.ContentLength = payload.Length;
            }
        }

        internal void Run()
        {
            try
            {
                try
                {
                    if (payload != null)
                        using (var output = request.GetRequestStream()) output.Write(payload, 0, payload.Length);
                    using (var response = (HttpWebResponse)request.GetResponse()) Read(response);
                }
                catch (WebException error) when (error.Response is HttpWebResponse)
                {
                    using (var response = (HttpWebResponse)error.Response) Read(response);
                }
            }
            catch (WebException error)
            {
                Error = certificateRejected ? "The LAN certificate did not match the installed pin or its validity dates. Check the clock and install the current server LAN ZIP."
                    : "Managed LAN HTTPS failed (" + error.Status + "). Check access to the server HTTPS port from this computer.";
            }
            catch (IOException) { Error = "Could not read the LAN response."; }
        }

        private void Read(HttpWebResponse response)
        {
            StatusCode = (int)response.StatusCode;
            ContentType = response.ContentType;
            RetryAfter = response.Headers[HttpResponseHeader.RetryAfter];
            using (var stream = response.GetResponseStream())
            using (var bytes = new MemoryStream())
            {
                var buffer = new byte[8192];
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (bytes.Length + count > 1024 * 1024) throw new IOException("Response exceeds 1 MiB.");
                    bytes.Write(buffer, 0, count);
                }
                Body = Encoding.UTF8.GetString(bytes.ToArray());
            }
        }

        internal void Abort() { request.Abort(); }
    }
}
