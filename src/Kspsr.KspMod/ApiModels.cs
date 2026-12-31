using System;

namespace Kspsr.KspMod
{
    // Public-field wire DTOs are shared with the .NET Framework-compatible JSON client.
    [Serializable] public sealed class Health { public string status; public string apiVersion; }
    [Serializable] public sealed class ApiProblem { public string title; public string detail; public string checkId; public bool retryable; public ServerRunDecision serverDecision; }
    [Serializable] public sealed class AttemptRequest
    {
        public string challengeId;
        public int challengeVersion;
        public string participantLabel;
        public string clientVersion;
        public string platform;
        public bool checkpointed;
    }
    [Serializable] public sealed class AttemptIssued
    {
        public string attemptId;
        public string runId;
        public string credential;
        public string issuedAtUtc;
        public string expiresAtUtc;
        public string rulesSha256;
        public string policyVersion;
        public ChallengeParameters parameters;
        public CheckpointOptions checkpointing;
        public string mode;
        public AccountIdentity account;
        public string matchId;
        public string startAtUtc;
        public int attemptGeneration;
        public IntegrityInstructions integrity;
    }
    [Serializable] public sealed class IntegrityInstructions { public string policyVersion; public string mode; public string manifestId; public string manifestSha256; public int pollAfterSeconds; public int maxChallenges; public int responseDeadlineSeconds; public IntegrityChallenge challenge; }
    [Serializable] public sealed class IntegrityChallenge { public string challengeId; public string attemptId; public string nonce; public string policyVersion; public string manifestId; public string manifestSha256; public string issuedAtUtc; public string expiresAtUtc; public IntegrityFileSpec[] files; }
    [Serializable] public sealed class IntegrityFileSpec { public string label; public string relativePath; public int maxBytes; }
    [Serializable] public sealed class IntegrityChallengeReply { public string policyVersion; public string mode; public string serverNowUtc; public int pollAfterSeconds; public IntegrityChallenge challenge; }
    [Serializable] public sealed class IntegrityChallengeRequest { public string credential; }
    [Serializable] public sealed class IntegrityFileResult { public string label; public string status; public string sha256; }
    [Serializable] public sealed class IntegrityAssembly { public string name; public string version; }
    [Serializable] public sealed class IntegrityResponseRequest { public string credential; public string nonce; public string policyVersion; public string manifestId; public string manifestSha256; public string gameVersion; public string platform; public string storefront; public string kspsrVersion; public IntegrityFileResult[] files; public IntegrityAssembly[] assemblies; }
    [Serializable] public sealed class IntegrityReceipt { public string challengeId; public string attemptId; public string receivedAtUtc; public string outcome; public string scope; }
    [Serializable] public sealed class AccountIdentity { public string userId; public string username; }
    [Serializable] public sealed class DiscardAttemptRequest { public string credential; }
    [Serializable] public sealed class DiscardAttemptReply { public string attemptId; public string runId; public string status; public string discardedAtUtc; public string acceptedRunId; public string matchId; }
    [Serializable] public sealed class DiscardActiveSoloReply { public bool discarded; }
    [Serializable] public sealed class ServerRunDecision { public string policyVersion; public string status; public string scope; public string reason; }
    [Serializable] public sealed class RunAssessment { public ServerRunDecision serverDecision; }
    [Serializable] public sealed class RunValidation { public string runId; public RunAssessment attemptAssessment; }
    [Serializable] public sealed class MatchCreateRequest { public string challengeId; public int challengeVersion; }
    [Serializable] public sealed class MatchAttemptRequest { public string platform; public string clientVersion; }
    [Serializable] public sealed class MatchEmptyRequest { }
    [Serializable] public sealed class MatchJoinCodeRequest { public string code; }
    [Serializable] public sealed class MatchResetRequest { public string platform; public string expectedAttemptId; public string clientVersion; }
    [Serializable] public sealed class MatchPlayer
    {
        public AccountIdentity account;
        public bool ready;
        public string attemptId;
        public string runId;
        public string resultStatus;
        public double? inGameElapsedSeconds;
        public double? launchDeltaVMps;
        public double? craftCostFunds;
        public string eligibleAtUtc;
    }
    [Serializable] public sealed class MatchResultPolicy
    {
        public string version;
        public int tieWindowMilliseconds;
        public string timeBasis;
        public string[] tieBreakers;
    }
    [Serializable] public sealed class HeadToHeadMatch
    {
        public string matchId;
        public string joinCode;
        public string status;
        public string challengeId;
        public int challengeVersion;
        public int seed;
        public ChallengeParameters parameters;
        public string createdAtUtc;
        public string startAtUtc;
        public string expiresAtUtc;
        public string winClock;
        public MatchResultPolicy resultPolicy;
        public string firstEligibleAtUtc;
        public string decisionAtUtc;
        public MatchPlayer[] players;
        public string winnerUserId;
        public string outcome;
        public string serverNowUtc;
    }
    [Serializable] public sealed class CheckpointOptions
    {
        public bool enabled;
        public int maxCheckpoints;
        public int minIntervalSeconds;
        public string verificationPolicyVersion;
    }
    [Serializable] public sealed class CheckpointRecord
    {
        public int sequence;
        public string previousHash;
        public string phase;
        public double realElapsedSeconds;
        public double universalTime;
        public string vesselId;
        public string body;
        public double altitudeM;
        public double surfaceSpeedMps;
        public double latitudeDeg;
        public double longitudeDeg;
    }
    [Serializable] public sealed class CheckpointRequest
    {
        public string credential;
        public CheckpointRecord checkpoint;
    }
    [Serializable] public sealed class CheckpointAck
    {
        public int sequence;
        public string hash;
        public string receivedAtUtc;
        public LiveCheckpointVerification verification;
    }
    [Serializable] public sealed class LiveCheckpointVerification
    {
        public string policyVersion;
        public string scope;
        public int sequence;
        public string receiptHash;
        public string outcome;
    }
    [Serializable] public sealed class EvidenceEvent
    {
        public int sequence;
        public string type;
        public double realElapsedSeconds;
        public double universalTime;
        public string vesselId;
        public string body;
        public double altitudeM;
        public double surfaceSpeedMps;
        public double latitudeDeg;
        public double longitudeDeg;
    }
    [Serializable] public sealed class RunEvidence
    {
        public int schemaVersion = 1;
        public EvidenceEvent[] events;
    }
    [Serializable] public sealed class ChallengeList { public Challenge[] items; }
    [Serializable] public sealed class Challenge
    {
        public string id;
        public int version;
        public string displayName;
        public string description;
        public ChallengeRules rules;
    }
    [Serializable] public sealed class ChallengeRules
    {
        public ChallengePresentation presentation;
    }
    [Serializable] public sealed class ChallengePresentation
    {
        public string objective;
        public string[] steps;
        public string limits;
        public string timing;
    }
    [Serializable] public sealed class RunRecord
    {
        public string runId;
        public string challengeId;
        public int challengeVersion;
        public string participantLabel;
        public string status;
        public bool official;
        public bool localOnly;
        public string submittedAt;
        public ServerRunDecision serverDecision;
        public LeaderboardMetrics metrics;
        public double? rankedRealElapsedSeconds;
    }
    [Serializable] public sealed class MatchLeaderboard
    {
        public string ordering;
        public MatchStanding[] items;
    }

    [Serializable] public sealed class MatchStanding
    {
        public AccountIdentity account;
        public int wins, losses, totalMatches;
    }

    [Serializable] public sealed class Leaderboard
    {
        public string challengeId;
        public int challengeVersion;
        public string ordering;
        public RunRecord[] items;
    }
    [Serializable] internal sealed class RunMetadata
    {
        public string runId;
        public string challengeId;
        public int challengeVersion;
        public string participantLabel;
        public string clientVersion;
    }
}

namespace Kspsr.KspMod
{
    [Serializable] public sealed class ChallengeParameters
    {
        public string challengeId;
        public int challengeVersion;
        public int seed;
        public double deltaVLimitMps;
        public string budgetTier;
        public double budgetLimitFunds;
        public double initialUniversalTime;
        public string setupRevision;
        public string targetTemplateId;
        public string targetTemplateSha256;
        public string targetTemplatePath;
        public string targetTemplateName;
        public string[] targetDockingPartNames;
        public int targetCompatiblePortCount;
        public string targetBody;
        public double targetAltitudeM;
        public double targetInclinationDeg;
        public double targetEccentricity;
        public double targetLanDeg;
        public double targetArgumentOfPeriapsisDeg;
        public double targetMeanAnomalyAtEpochRad;
        public double targetEpochUniversalTime;
        public string dockingPartName;
        public string dockingNodeType;
        public int partLimit;
        public PlaneRaceTarget finishTarget;
    }
    [Serializable] public sealed class PlaneRaceTarget
    {
        public string id;
        public string name;
        public double latitudeDeg;
        public double longitudeDeg;
        public int radiusM;
    }
    [Serializable] public class MunFlagMetrics
    {
        public int schemaVersion = 1;
        public int seed;
        public double deltaVLimitMps;
        public string budgetTier;
        public double budgetLimitFunds;
        public double craftCostFunds;
        public double craftDeltaVMps;
        public double inGameElapsedSeconds;
        public double realElapsedSeconds;
        public string startedAtUtc;
        public double initialUniversalTime;
        public double gameStartUniversalTime;
        public double editorElapsedSeconds;
        public double launchUniversalTime;
        public FlagCompletion completion;
        public string partsProfile = "base-game-only";
        public bool prebuiltCraftUsed;
    }
    [Serializable] public sealed class PlaneRaceMetrics : MunFlagMetrics
    {
        public int partLimit;
        public PlaneRaceTarget finishTarget;
        public int craftPartCount;
        public double flagLatitudeDeg;
        public double flagLongitudeDeg;
    }
    [Serializable] public sealed class FlagCompletion
    {
        public string @event = "flag-planted";
        public string body = "Mun";
        public double universalTime;
        public string recordedAtUtc;
        public string kerbalName;
        public string flagName;
    }
}

namespace Kspsr.KspMod
{
    [Serializable] public sealed class FirstDockMetrics
    {
        public int schemaVersion = 1;
        public int seed;
        public ChallengeParameters setup;
        public double craftCostFunds;
        public double craftDeltaVMps;
        public double inGameElapsedSeconds;
        public double realElapsedSeconds;
        public string startedAtUtc;
        public double gameStartUniversalTime;
        public double editorElapsedSeconds;
        public double launchUniversalTime;
        public DockCompletion completion;
        public string partsProfile = "base-game-only";
        public bool prebuiltCraftUsed;
    }
    [Serializable] public sealed class DockCompletion
    {
        public string @event = "docked";
        public string body = "Kerbin";
        public double universalTime;
        public string recordedAtUtc;
        public string playerVesselIdBeforeDock;
        public string targetVesselIdBeforeDock;
        public string dockedVesselId;
        public string playerPortFlightId;
        public string targetPortFlightId;
        public string playerDockingPartName;
        public string targetDockingPartName;
        public string dockingNodeType;
    }
    // Read-only leaderboard projection; each challenge keeps its own exact report DTO.
    [Serializable] public sealed class LeaderboardMetrics
    {
        public int seed;
        public double realElapsedSeconds;
        public double inGameElapsedSeconds;
        public double craftCostFunds;
        public double craftDeltaVMps;
        public double deltaVLimitMps;
        public double budgetLimitFunds;
        public string budgetTier;
        public ChallengeParameters setup;
        public int partLimit;
        public int craftPartCount;
        public PlaneRaceTarget finishTarget;
        public CompletionDetails completion;
    }
    [Serializable] public sealed class CompletionDetails
    {
        public string @event;
        public string body;
        public string flagName;
        public string kerbalName;
        public string playerPortFlightId;
        public string targetPortFlightId;
        public string dockingNodeType;
    }
    [Serializable] internal sealed class DockTargetManifest
    {
        public string templateId;
        public string templateSha256;
        public string snapshotSha256;
        public string generatorRevision;
        public string stockAssemblySha256;
        public string templatePath;
        public string templateName;
        public string[] dockingPartNames;
        public int compatiblePortCount;
        public string vesselId;
        public string[] originalPartFlightIds;
        public string[] originalPortFlightIds;
        public DockTargetPartTopology[] topology;
    }
    [Serializable] internal sealed class DockTargetPartTopology
    {
        public string flightId;
        public string partName;
        public string parentFlightId;
        public int attachMode;
        public string position;
        public string rotation;
        public DockTargetAttachment surfaceAttachment;
        public DockTargetAttachment[] attachments;
    }
    [Serializable] internal sealed class DockTargetAttachment
    {
        public string nodeId;
        public string attachedPartFlightId;
        public string meshName;
    }
}
