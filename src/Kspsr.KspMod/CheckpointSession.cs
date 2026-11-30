using System;

namespace Kspsr.KspMod
{
    // Memory-only outbox. Once sent, a checkpoint is immutable until its ACK
    // arrives, so a lost response can be retried without forking the chain.
    internal sealed class CheckpointSession
    {
        private readonly string credential;
        private readonly int maximum;
        private readonly bool expectLiveFindings;
        internal int Sequence { get; private set; }
        internal string PreviousHash { get; private set; }
        internal string PendingJson { get; private set; }
        internal string PendingPhase { get; private set; }
        internal string LastPhase { get; private set; }
        internal string LiveOutcome { get; private set; }
        internal bool Enabled { get; private set; }
        internal bool InFlight;
        internal double NextTry;
        internal double LastSuccess;
        internal void Disable() { Enabled = false; }

        // At finish, flush each missing milestone in order before completing the
        // stream. A short flight may have no periodic sample yet.
        internal static string NextPhase(bool finishing, string lastPhase, string latestType, double secondsSinceSuccess)
        {
            if (finishing && latestType == "completion")
            {
                if (lastPhase == null) return "prepared";
                if (lastPhase == "prepared") return "launched";
                if (lastPhase == "launched") return "flying";
                return lastPhase == "completed" ? null : "completed";
            }
            if (latestType == "vab-ready") return "prepared";
            if (lastPhase != "launched" && lastPhase != "flying") return "launched";
            return secondsSinceSuccess >= 60 ? "flying" : null;
        }

        internal CheckpointSession(AttemptIssued attempt)
        {
            credential = attempt == null ? null : attempt.credential;
            var options = attempt == null ? null : attempt.checkpointing;
            Enabled = options != null && options.enabled && options.maxCheckpoints > 0 && options.maxCheckpoints <= 256 &&
                options.minIntervalSeconds >= 0 && options.minIntervalSeconds <= 300 && !string.IsNullOrEmpty(credential);
            maximum = Enabled ? options.maxCheckpoints : 0;
            expectLiveFindings = options != null && options.verificationPolicyVersion == "live-checkpoint-v1";
            PreviousHash = "";
            LiveOutcome = "not-assessed";
        }

        internal bool Prepare(string phase, EvidenceEvent sample)
        {
            // Keep one slot for the final milestone even on unusually long runs.
            if (!Enabled || PendingJson != null || Sequence >= maximum || (Sequence == maximum - 1 && phase != "completed") ||
                AttemptEvidenceBuffer.SampleError(sample) != null) return false;
            var checkpoint = new CheckpointRecord { sequence = Sequence, previousHash = PreviousHash, phase = phase,
                realElapsedSeconds = sample.realElapsedSeconds, universalTime = sample.universalTime, vesselId = sample.vesselId,
                body = sample.body, altitudeM = sample.altitudeM, surfaceSpeedMps = sample.surfaceSpeedMps,
                latitudeDeg = sample.latitudeDeg, longitudeDeg = sample.longitudeDeg };
            PendingJson = WireJson.ToJson(new CheckpointRequest { credential = credential, checkpoint = checkpoint });
            PendingPhase = phase;
            return true;
        }

        internal bool Acknowledge(CheckpointAck ack, double now)
        {
            DateTimeOffset received;
            if (PendingJson == null || ack == null || ack.sequence != Sequence || !HexHash(ack.hash) ||
                !DateTimeOffset.TryParse(ack.receivedAtUtc, out received)) return false;
            var finding = ack.verification;
            if (finding != null && finding.policyVersion == "live-checkpoint-v1" && finding.scope == "server-consistency-not-physics" &&
                finding.sequence == Sequence && finding.receiptHash == ack.hash &&
                (finding.outcome == "pass" || finding.outcome == "review" || finding.outcome == "missing"))
            {
                if (finding.outcome == "review" || LiveOutcome == "review") LiveOutcome = "review";
                else if (finding.outcome == "missing" || LiveOutcome == "missing" || (Sequence > 0 && LiveOutcome == "not-assessed")) LiveOutcome = "missing";
                else LiveOutcome = "pass";
            }
            else if (LiveOutcome != "review" && (expectLiveFindings || LiveOutcome != "not-assessed")) LiveOutcome = "missing";
            PreviousHash = ack.hash;
            LastPhase = PendingPhase;
            PendingJson = PendingPhase = null;
            Sequence++;
            LastSuccess = now;
            NextTry = now;
            return true;
        }

        private static bool HexHash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (var c in value) if ((c < '0' || c > '9') && (c < 'a' || c > 'f')) return false;
            return true;
        }
    }
}
