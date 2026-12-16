using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Kspsr.KspMod
{
    internal static class AttemptClientPolicy
    {
        internal const string Version = "solo-attempt-v2";
        internal static void ValidateIssued(AttemptIssued value)
        {
            Guid attempt, run;
            DateTimeOffset issued, expires;
            if (value == null || value.parameters == null || !Guid.TryParse(value.attemptId, out attempt) || attempt == Guid.Empty ||
                !Guid.TryParse(value.runId, out run) || run == Guid.Empty || !Hex64(value.credential) || !Hex64(value.rulesSha256) ||
                (value.policyVersion != Version && value.policyVersion != "solo-attempt-v1") ||
                !DateTimeOffset.TryParse(value.issuedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out issued) ||
                !DateTimeOffset.TryParse(value.expiresAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out expires) ||
                ((value.mode == "match" || value.mode == "online") && value.attemptGeneration > 0
                    ? (expires <= issued || (expires - issued).TotalHours > 24.000001)
                    : Math.Abs((expires - issued).TotalHours - 24d) > 0.000001))
                throw new FormatException("Attempt authorization has invalid identity, policy, credential or lifetime fields.");
        }
        private static bool Hex64(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char character in value) if ((character < '0' || character > '9') && (character < 'a' || character > 'f')) return false;
            return true;
        }
        internal static bool SameParameters(ChallengeParameters displayed, ChallengeParameters issued)
        {
            return displayed != null && issued != null && WireJson.ToJson(displayed) == WireJson.ToJson(issued);
        }
        internal static bool SameOnlineAccount(AttemptIssued issued, AccountIdentity connected)
        {
            Guid expected, actual;
            return issued != null && issued.mode == "online" && issued.account != null && connected != null &&
                Guid.TryParse(connected.userId, out expected) && expected != Guid.Empty &&
                Guid.TryParse(issued.account.userId, out actual) && actual == expected &&
                !string.IsNullOrWhiteSpace(connected.username) && issued.account.username == connected.username;
        }
        internal static string SafeError(string message)
        {
            // API problems can echo request data. Never put a bearer into the
            // log, UI or the marker's submission/error text, including on 400s.
            return Regex.Replace(message ?? "API request failed.", "[0-9a-fA-F]{64}", "[redacted]");
        }
    }
}
