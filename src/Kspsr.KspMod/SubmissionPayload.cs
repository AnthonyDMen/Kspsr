using System;
using System.Text;

namespace Kspsr.KspMod
{
    // Frozen once for both automatic and manual retries. Never serialize/log this
    // private transport object: the attempt JSON contains its bearer credential.
    internal sealed class SubmissionPayload
    {
        internal readonly string Path, Json;
        private SubmissionPayload(string path, string json) { Path = path; Json = json; }
        internal static SubmissionPayload Create(string attemptId, string credential, RunMetadata metadata, string metricsJson, string evidenceJson)
        {
            if (string.IsNullOrWhiteSpace(metricsJson) || !metricsJson.TrimStart().StartsWith("{", StringComparison.Ordinal))
                throw new ArgumentException("metricsJson must be a JSON object.");
            var json = WireJson.ToJson(metadata);
            json = json.Substring(0, json.Length - 1) + ",\"metrics\":" + metricsJson + "}";
            if (string.IsNullOrEmpty(attemptId)) return new SubmissionPayload("/api/v1/runs", json);
            if (string.IsNullOrWhiteSpace(evidenceJson) || !evidenceJson.TrimStart().StartsWith("{", StringComparison.Ordinal) ||
                Encoding.UTF8.GetByteCount(evidenceJson) > AttemptEvidenceBuffer.MaxBytes)
                throw new ArgumentException("A bounded frozen evidence object is required.");
            return new SubmissionPayload("/api/v1/attempts/" + Uri.EscapeDataString(attemptId) + "/submit",
                "{\"credential\":" + EdyCommonTools.MiniJSON.jsonEncode(credential) + ",\"run\":" + json + ",\"evidence\":" + evidenceJson + "}");
        }
    }
}
