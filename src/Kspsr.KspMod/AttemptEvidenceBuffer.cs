using System;
using System.Collections.Generic;
using System.Text;

namespace Kspsr.KspMod
{
    internal sealed class AttemptEvidenceBuffer
    {
        internal const int MaxBytes = 32768;
        private const int CompletionReserve = 1024;
        private readonly List<EvidenceEvent> events = new List<EvidenceEvent>();
        private static readonly HashSet<string> Bodies = new HashSet<string>(new[] { "Sun", "Moho", "Eve", "Gilly", "Kerbin", "Mun", "Minmus", "Duna", "Ike", "Dres", "Jool", "Laythe", "Vall", "Tylo", "Bop", "Pol", "Eeloo" });
        internal int Count { get { return events.Count; } }
        internal RunEvidence Snapshot() { return new RunEvidence { events = events.ToArray() }; }
        internal EvidenceEvent Latest { get { return events.Count == 0 ? null : events[events.Count - 1]; } }
        internal EvidenceEvent First(string type) { return events.Find(value => value.type == type); }
        internal string FrozenJson { get; private set; }
        internal void Clear() { events.Clear(); FrozenJson = null; }
        internal static string SampleError(EvidenceEvent item)
        {
            if (item == null) return "Evidence observation is missing.";
            if (!Finite(item.realElapsedSeconds, 0, 86400)) return "realElapsedSeconds is not finite/in the 0–86400 range.";
            if (!Finite(item.universalTime, 0, 1e15)) return "universalTime is not finite/in the supported range.";
            if (!Bodies.Contains(item.body ?? "")) return "body is missing or is not a stock body.";
            if (!Finite(item.altitudeM, -10000, 1e12)) return "altitudeM is not finite/in the supported range.";
            if (!Finite(item.surfaceSpeedMps, 0, 1e9)) return "surfaceSpeedMps is not finite/in the supported range.";
            if (!Finite(item.latitudeDeg, -90, 90)) return "latitudeDeg is not finite/in the -90–90 range.";
            if (!Finite(item.longitudeDeg, -180, 180)) return "longitudeDeg is not finite/in the -180–180 range.";
            return null;
        }

        internal bool TryAdd(EvidenceEvent item, out string error)
        {
            error = SampleError(item);
            if (error != null) return false;
            if (FrozenJson != null) { error = "Completion evidence is already frozen."; return false; }
            if (events.Count > 0 && item.realElapsedSeconds < events[events.Count - 1].realElapsedSeconds)
            { error = "realElapsedSeconds precedes the previous " + events[events.Count - 1].type + " observation."; return false; }
            if (events.Count < 3)
            {
                var expected = new[] { "run-start", "vab-ready", "launch" }[events.Count];
                if (item.type != expected) { error = "Expected lifecycle event " + expected + "."; return false; }
                if ((events.Count == 0 && Math.Abs(item.realElapsedSeconds) > 0.01) || item.body != "Kerbin")
                { error = "Prelaunch/launch clock or Kerbin body does not match the lifecycle."; return false; }
                if (events.Count == 1 && Math.Abs(item.universalTime - events[0].universalTime) > 0.01)
                { error = "vab-ready universalTime differs from run-start."; return false; }
                if (events.Count == 2 && item.universalTime < events[0].universalTime)
                { error = "launch universalTime precedes run-start."; return false; }
            }
            else if (item.type != "telemetry" && item.type != "stage" && item.type != "completion")
            { error = "Expected post-launch telemetry, stage or completion."; return false; }
            Guid vessel;
            if (events.Count < 2 ? item.vesselId != "" : (!Guid.TryParse(item.vesselId, out vessel) || vessel == Guid.Empty))
            { error = "vesselId must be empty before launch or a non-empty flight UUID afterward."; return false; }
            bool complete = item.type == "completion";
            if (events.Count == 3 && item.type == "stage") { error = "First post-launch telemetry is still required."; return false; }
            if (complete && (events.Count < 4 || !events.Exists(value => value.type == "telemetry")))
            { error = "Completion has no preceding post-launch telemetry."; return false; }
            if (events.Count >= (complete ? 128 : 127)) { error = "Attempt evidence event limit reached."; return false; }

            // Clone samples; a later flag callback cannot alter a recorded event.
            var sample = WireJson.FromJson<EvidenceEvent>(WireJson.ToJson(item));
            sample.sequence = events.Count;
            events.Add(sample);
            string json = WireJson.ToJson(new RunEvidence { events = events.ToArray() });
            if (Encoding.UTF8.GetByteCount(json) > MaxBytes - (complete ? 0 : CompletionReserve))
            {
                events.RemoveAt(events.Count - 1);
                error = "Attempt evidence byte limit reached; completion space remains reserved.";
                return false;
            }
            if (complete) FrozenJson = json;
            error = null;
            return true;
        }
        private static bool Finite(double value, double minimum, double maximum)
        { return !double.IsNaN(value) && !double.IsInfinity(value) && value >= minimum && value <= maximum; }
    }
}
