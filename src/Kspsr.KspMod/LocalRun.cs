using System;

namespace Kspsr.KspMod
{
    [Serializable] internal sealed class LocalRun
    {
        public string runId;
        public string attemptId;
        public string saveFolder;
        public string apiUrl;
        public string participantLabel;
        public string state;
        public string invalidReason;
        public string submission;
        public bool retained;
        public bool offline;
        public bool accountLinked;
        public bool serverAccepted;
        public bool serverOfficial;
        public bool launchRecorded;
        public bool gameClockStarted;
        public ChallengeParameters parameters;
        public MunFlagMetrics metrics;
        public string frozenMetricsJson;
        public FirstDockMetrics firstDockMetrics;
        public DockTargetManifest target;
        public string[] playerPartFlightIds;
    }

}
