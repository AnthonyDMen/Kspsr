using System;
using System.IO;

namespace Kspsr.KspMod
{
    [Serializable] internal sealed class PendingDiscard
    {
        public string attemptId;
        public string runId;
        public string credential;
        public string apiUrl;
    }

    // Private, per-attempt outbox survives a game restart while the server is
    // offline. It contains a run capability, never the account token.
    internal static class DiscardOutbox
    {
        internal static void Save(string directory, PendingDiscard value)
        {
            Validate(value);
            OnlineSettings.SavePrivateText(Path.Combine(directory, value.attemptId + ".json"), WireJson.ToJson(value));
        }
        internal static PendingDiscard Load(string directory, string path)
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Discard directory must not be a symbolic link.");
            var value = WireJson.FromJson<PendingDiscard>(OnlineSettings.LoadPrivateText(path));
            Validate(value);
            if (Path.GetFileName(path) != value.attemptId + ".json") throw new IOException("Discard file does not match the attempt.");
            return value;
        }
        private static void Validate(PendingDiscard value)
        {
            Guid attempt, run; string normalized;
            if (value == null || !Guid.TryParseExact(value.attemptId, "D", out attempt) || attempt == Guid.Empty ||
                !Guid.TryParseExact(value.runId, "D", out run) || run == Guid.Empty ||
                value.credential == null || value.credential.Length != 64 ||
                OnlineSettings.ValidateUrl(value.apiUrl, out normalized) != null || normalized != value.apiUrl)
                throw new FormatException("Invalid pending discard.");
            foreach (var c in value.credential) if ((c < '0' || c > '9') && (c < 'a' || c > 'f')) throw new FormatException("Invalid pending discard.");
        }
    }
}
