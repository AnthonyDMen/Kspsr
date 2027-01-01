using System;
using System.Collections.Generic;
using System.Globalization;

namespace Kspsr.KspMod
{
    internal sealed class RunHistory
    {
        internal PersonalResult Result;
        internal string Source;

        internal static string DateLabel(string timestamp)
        {
            DateTimeOffset parsed;
            return DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed)
                ? parsed.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " local time"
                : "Date unavailable";
        }

        internal static List<RunHistory> Select(List<PersonalResult> saved, string challenge, string localPilot,
            string account, bool mine, RunRecord[] online)
        {
            var rows = new List<RunHistory>();
            var localIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var run in saved)
            {
                if (run.challengeId != challenge) continue;
                // Practice saves carry the configured local label, even when signed in.
                var owner = run.mode == "Practice" ? localPilot.Trim() : account;
                if (mine && (string.IsNullOrEmpty(owner) || run.pilot != owner)) continue;
                localIds.Add(run.runId);
                rows.Add(new RunHistory { Result = run, Source = "Local" });
            }
            if (mine && online != null && !string.IsNullOrEmpty(account))
            {
                foreach (var run in online)
                {
                    if (run?.metrics == null || run.challengeId != challenge || run.participantLabel != account) continue;
                    bool both = localIds.Contains(run.runId);
                    if (both) rows.RemoveAll(row => string.Equals(row.Result.runId, run.runId, StringComparison.OrdinalIgnoreCase));
                    rows.Add(new RunHistory {
                        Source = both ? "Local + Online" : "Online",
                        Result = new PersonalResult {
                            runId = run.runId, challengeId = challenge, pilot = account, mode = run.status,
                            finishedAt = run.submittedAt, official = run.official, seed = run.metrics.seed,
                            realSeconds = run.rankedRealElapsedSeconds ?? run.metrics.realElapsedSeconds,
                            gameSeconds = run.metrics.inGameElapsedSeconds
                        }
                    });
                }
            }
            rows.Sort((a, b) => {
                int real = a.Result.realSeconds.CompareTo(b.Result.realSeconds);
                return real != 0 ? real : a.Result.gameSeconds.CompareTo(b.Result.gameSeconds);
            });
            return rows;
        }
    }
}
