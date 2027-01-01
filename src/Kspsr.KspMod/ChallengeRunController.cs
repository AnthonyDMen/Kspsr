using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Kspsr.KspMod
{
    // One owner survives editor/flight/Space Center transitions. A process restart
    // never resumes an eligible run because its monotonic clock cannot be recovered.
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class ChallengeRunController : MonoBehaviour
    {
        public static ChallengeRunController Instance { get; private set; }
        private const string Prefix = "KSPSR-Mun-";
        private const string DockPrefix = "KSPSR-Dock-";
        private const string Marker = "kspsr-run.json";
        public const string ClientVersion = "kspsr-dev-vanilla-only-v1";
        private LocalRun run;
        private DockCandidate dockCandidate;
        private sealed class DockCandidate
        {
            public Part playerPort;
            public Part targetPort;
            public string playerVesselId;
            public string targetVesselId;
        }
        private bool DockRun { get { return run != null && run.parameters != null && run.parameters.challengeId == "first-dock"; } }
        internal bool PlaneRun { get { return run != null && run.parameters != null && run.parameters.challengeId == PlaneRaceRules.Id; } }
        private EditorFacility RunEditor { get { return PlaneRun ? EditorFacility.SPH : EditorFacility.VAB; } }
        private string RunEditorName { get { return PlaneRun ? "SPH" : "VAB"; } }
        private string FlagBody { get { return PlaneRun ? "Kerbin" : "Mun"; } }
        private bool HasCompletion { get { return run != null && (run.metrics.completion != null || run.firstDockMetrics != null); } }
        private string ChallengeName { get { return DockRun ? "First to Dock" : PlaneRun ? PlaneRaceRules.Name : "Mun Flag"; } }
        private Stopwatch timer = new Stopwatch();
        // Match race time spans all local attempts; attempt telemetry has its own clock.
        private readonly Stopwatch matchRaceTimer = new Stopwatch();
        private double matchRaceOffsetSeconds;
        private AttemptIssued pendingMatchRestart;
        private AttemptIssued pendingSoloReset;
        private Stopwatch soloResetTimer;
        private double soloElapsedOffset;
        private bool soloResetPending;
        private string soloStateBeforeReset;
        private bool matchResetPending;
        private RankedApiClient client;
        private SubmissionRetrySession submissionSession;
        private SubmissionPayload frozenSubmission;
        private string frozenSubmissionRunId;
        // The bearer is deliberately kept in memory, never in save markers or logs.
        private AttemptIssued currentAttempt;
        // Account capability stays in memory; never write it into run markers.
        private string currentAccountToken;
        private AccountIdentity currentAccount;
        private readonly AttemptEvidenceBuffer evidence = new AttemptEvidenceBuffer();
        private CheckpointSession checkpoints;
        private RankedApiClient checkpointClient;
        private bool authorizingAttempt;
        private double lastEvidenceSample;
        private EvidenceEvent flagEvidence;
        private bool settingUp;
        private bool preparingTarget;
        private bool targetSetupFlightReady;
        private bool ownedSpaceCenterReady;
        private bool awaitingPlayerEditor;
        private enum TargetSetupPhase { None, SpaceCenter, Flight, PlayerEditor }
        private ConfigNode pendingEditorTargetSnapshot;
        private TargetSetupPhase targetSetupPhase;
        private string unexpectedSetupScene;
        private readonly Stopwatch targetSetupTimer = new Stopwatch();
        private const string TargetSetupLock = "KSPSR-TargetSetup";
        private const string MatchResetLock = "KSPSR-MatchReset";
        private const string DockSwitchLock = "KSPSR-DockTargetSwitch";
        private const string DockTargetControlLock = "KSPSR-DockTargetControls";
        private Vessel lastPlayerVessel;
        private bool targetControlNoticeShown;
        private bool dockProtectionActive;
        private sealed class CrewAccessState { public int capacity; public bool transfer; }
        private readonly System.Collections.Generic.Dictionary<Part, CrewAccessState> targetCrewAccess = new System.Collections.Generic.Dictionary<Part, CrewAccessState>();
        private bool busy;
        private bool visible;
        private bool showRunDetails;
        private bool confirmForfeit;
        private bool launchRecorded;
        private bool measured;
        private bool launchGatePassed;
        private bool staged;
        private bool launchEventObserved;
        private bool expectedInitialFlightLoad;
        private bool expectedInitialEditorLoad;
        private bool expectedPrelaunchSpaceCenterLoad, expectedPrelaunchEditorLoad, prelaunchReturnAvailable;
        private ConfigNode ownBuildCache;
        private string ownBuildCacheHash;
        private static readonly System.Collections.Generic.HashSet<uint> loggedCrewAvatars = new System.Collections.Generic.HashSet<uint>();
        private bool discardAfterScene;
        private bool discardCleanupScheduled;
        private bool restartAfterDiscard;
        private ChallengeParameters restartParameters;
        private string restartApiUrl;
        private string restartParticipant;
        private bool restartOffline;
        private bool launchGateDirty = true;
        private string launchGateMessage = "Waiting for a build.";
        private Guid launchVessel;
        private Vessel pendingFlagVessel;
        private bool planeLiftedOff;
        private string flagPlanterName;
        private string flagSpawnerName;
        private double flagUt;
        private double flagReal;
        private string flagUtc;
        private string diskError = "";
        private string ignoredFolder;
        private Rect window = new Rect(690, 80, 450, 540);
        private Vector2 scroll;
        private readonly Vector3[] buttonCorners = new Vector3[4];
        private const string EditorLock = "KSPSR-RunInfo";
        private const string MissingPlayerDockingPort = "BLOCKED — First to Dock requires a standard or shielded Clamp-O-Tron (dockingPort2 or dockingPort1, size1) attached to the player craft.";
        private bool editorLocked;
        // A terminal run's stale SaveFolder at Main Menu must not block a retry.
        // A newly started run still blocks while its editor scene is loading.
        private bool HasActiveRun { get { return busy || settingUp || preparingTarget || (run != null && !run.retained && InRunSave && (HighLogic.LoadedSceneIsGame || Running)); } }
        public bool HasRun { get { return authorizingAttempt || HasActiveRun; } }
        public bool IsPreparingTarget { get { return preparingTarget; } }
        public bool IsChallengeSaveActive { get { return run != null && !run.retained && InRunSave; } }
        private bool Running { get { return run != null && run.state == "running"; } }
        private bool InRunSave { get { return run != null && HighLogic.SaveFolder == run.saveFolder; } }

        public void Awake()
        {
            if (Instance != null) { Destroy(this); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);
            GameEvents.onLaunch.Add(OnLaunch);
            GameEvents.onFlightReady.Add(OnSetupFlightReady);
            GameEvents.onLevelWasLoadedGUIReady.Add(OnSetupSceneReady);
            GameEvents.onPartCouple.Add(OnBeforeCouple);
            GameEvents.onDockingComplete.Add(OnDockingComplete);
            GameEvents.onStageActivate.Add(OnStage);
            GameEvents.onFlagPlant.Add(OnFlagCreated);
            GameEvents.afterFlagPlanted.Add(OnFlagNamed);
            GameEvents.onGameStateLoad.Add(OnLoaded);
            GameEvents.OnRevertToLaunchFlightState.Add(OnRevert);
            GameEvents.OnRevertToPrelaunchFlightState.Add(OnRevert);
            GameEvents.onEditorLoad.Add(OnCraftLoaded);
            GameEvents.onEditorShipModified.Add(OnEditorShipModified);
            GameEvents.onEditorShipCrewModified.Add(OnEditorCrewModified);
            GameEvents.onDeltaVAppAtmosphereChanged.Add(OnDeltaVAtmosphereChanged);
            GameEvents.onGameSceneLoadRequested.Add(OnSceneRequested);
        }

        public void Start()
        {
            if (HighLogic.LoadedScene == GameScenes.MAINMENU)
            {
                try { DiscardOutbox.Recover(ActiveAttemptDirectory, DiscardDirectory); }
                catch (Exception error) { UnityEngine.Debug.LogWarning("[KSPSR] Could not recover a pending solo attempt: " + error.GetType().Name); }
                CleanupAbandonedChallengeSaves();
            }
            StartCoroutine(RetryPendingDiscards());
        }

        private string DiscardDirectory { get { return Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KSPSR/PluginData/PendingDiscards"); } }
        private string ActiveAttemptDirectory { get { return Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KSPSR/PluginData/ActiveSoloAttempts"); } }

        private void RememberSoloAttempt(AttemptIssued attempt, string url)
        {
            DiscardOutbox.Save(ActiveAttemptDirectory, new PendingDiscard { attemptId = attempt.attemptId, runId = attempt.runId, credential = attempt.credential, apiUrl = url });
        }

        private void ForgetSoloAttempt(string attemptId)
        {
            try { DiscardOutbox.Forget(ActiveAttemptDirectory, attemptId); }
            catch (Exception error) { UnityEngine.Debug.LogWarning("[KSPSR] Could not remove a solo recovery record: " + error.GetType().Name); }
        }

        private void QueueDiscard(AttemptIssued attempt, string url)
        {
            if (attempt == null || string.IsNullOrEmpty(attempt.attemptId) || string.IsNullOrEmpty(attempt.credential)) return;
            try
            {
                DiscardOutbox.Save(DiscardDirectory, new PendingDiscard { attemptId = attempt.attemptId, runId = attempt.runId, credential = attempt.credential, apiUrl = url });
                ForgetSoloAttempt(attempt.attemptId);
                StartCoroutine(FlushPendingDiscards());
            }
            catch (Exception exception)
            {
                var warning = "Could not queue the server discard; the attempt may remain open until it expires.";
                UnityEngine.Debug.LogWarning("[KSPSR] " + warning + " " + exception.GetType().Name);
                if (ChallengePanel.Instance != null) ChallengePanel.Instance.ShowMessage(warning);
            }
        }

        private bool flushingDiscards;
        private bool discardRetryNoticeShown;
        private IEnumerator RetryPendingDiscards()
        {
            while (true)
            {
                yield return FlushPendingDiscards();
                yield return new WaitForSecondsRealtime(30f);
            }
        }
        private IEnumerator FlushPendingDiscards()
        {
            if (flushingDiscards) yield break;
            flushingDiscards = true;
            try
            {
                string[] files = new string[0];
                try
                {
                    if (Directory.Exists(DiscardDirectory) && (File.GetAttributes(DiscardDirectory) & FileAttributes.ReparsePoint) == 0)
                        files = Directory.GetFiles(DiscardDirectory, "*.json");
                }
                catch (Exception exception) { UnityEngine.Debug.LogWarning("[KSPSR] Could not read pending discards: " + exception.GetType().Name); }
                foreach (var path in files)
                {
                    PendingDiscard pending = null;
                    try { pending = DiscardOutbox.Load(DiscardDirectory, path); }
                    catch (Exception exception) { UnityEngine.Debug.LogWarning("[KSPSR] Preserved an invalid pending discard: " + exception.GetType().Name); }
                    if (pending == null || !RankedApiClient.Allowed(pending.apiUrl)) continue;
                    RankedApiClient sender = null;
                    try
                    {
                        sender = new RankedApiClient(pending.apiUrl);
                        ApiReply<DiscardAttemptReply> reply = null;
                        yield return sender.DiscardAttempt(pending.attemptId, pending.credential, result => reply = result);
                        if (reply != null && (reply.StatusCode == 404 ||
                            reply.Success && reply.Value.attemptId == pending.attemptId && reply.Value.runId == pending.runId &&
                            (reply.Value.status == "discarded" || reply.Value.status == "accepted" || reply.Value.status == "superseded" || reply.Value.status == "server-error")))
                        {
                            try
                            {
                                File.Delete(path);
                                if (discardRetryNoticeShown && ChallengePanel.Instance != null)
                                    ChallengePanel.Instance.ShowMessage(reply.Value?.status == "accepted" ? "The server had already accepted that run; its result remains saved." : "The pending run discard is closed.");
                            }
                            catch (Exception exception) { UnityEngine.Debug.LogWarning("[KSPSR] Could not remove an acknowledged pending discard: " + exception.GetType().Name); }
                        }
                        else if (!discardRetryNoticeShown)
                        {
                            discardRetryNoticeShown = true;
                            if (ChallengePanel.Instance != null) ChallengePanel.Instance.ShowMessage("Server discard is pending. KSPSR will retry while the game is open and after it restarts.");
                        }
                    }
                    finally { if (sender != null) sender.Dispose(); }
                }
            }
            finally { flushingDiscards = false; }
        }

        private void CleanupAbandonedChallengeSaves()
        {
            try
            {
                var savesRoot = Path.Combine(KSPUtil.ApplicationRootPath, "saves");
                if (!Directory.Exists(savesRoot)) return;
                foreach (var path in Directory.GetDirectories(savesRoot, "KSPSR-*"))
                {
                    var folder = Path.GetFileName(path);
                    if (!OwnFolder(folder)) continue;
                    var marker = Path.Combine(path, Marker);
                    if (!File.Exists(marker)) continue;
                    LocalRun saved;
                    try { saved = WireJson.FromJson<LocalRun>(File.ReadAllText(marker)); }
                    catch (Exception exception)
                    {
                        UnityEngine.Debug.LogWarning("[KSPSR] Preserved challenge folder with unreadable ownership marker " + folder + ": " + exception.Message);
                        continue;
                    }
                    if (saved == null || saved.retained || saved.saveFolder != folder || !Guid.TryParse(folder.Substring(FolderPrefix(folder).Length), out var folderId) || saved.runId != folderId.ToString()) continue;
                    Directory.Delete(path, true);
                    UnityEngine.Debug.Log("[KSPSR] Removed abandoned one-off challenge save " + folder + ".");
                }
            }
            catch (Exception exception) { UnityEngine.Debug.LogError("[KSPSR] Could not clean abandoned challenge saves: " + exception.Message); }
        }

        private static void SetBooleanOption(object target, string name, bool value)
        {
            if (target == null) return;
            var property = target.GetType().GetProperty(name);
            if (property != null && property.CanWrite && property.PropertyType == typeof(bool)) { property.SetValue(target, value, null); return; }
            var field = target.GetType().GetField(name);
            if (field != null && field.FieldType == typeof(bool)) field.SetValue(target, value);
        }
        private static bool BooleanOption(object target, string name)
        {
            if (target == null) return false;
            var property = target.GetType().GetProperty(name);
            if (property != null && property.PropertyType == typeof(bool)) return (bool)property.GetValue(target, null);
            var field = target.GetType().GetField(name);
            return field != null && field.FieldType == typeof(bool) && (bool)field.GetValue(target);
        }

        internal static string OfficialInstallError()
        {
            var root = KSPUtil.ApplicationRootPath;
            var platform = Application.platform;
            if (platform != RuntimePlatform.LinuxPlayer && platform != RuntimePlatform.WindowsPlayer ||
                ObservedGameVersion() != "1.12.5.3190" || IntegritySampler.Storefront(root) != "steam")
                return "Official runs require KSP 1.12.5.3190 from Steam on Windows or Linux.";

            var error = CleanInstall.CheckGameData(root, platform == RuntimePlatform.WindowsPlayer);
            if (error != null) return error;
            foreach (var loaded in AssemblyLoader.loadedAssemblies)
            {
                if (loaded.assembly != null && !CleanInstall.IsAllowedGameDataAssembly(Path.Combine(root, "GameData"), loaded.assembly.Location))
                    return "Official runs blocked: another game mod is still loaded. Use a clean KSP copy with KSPSR only, then restart KSP.";
            }
            return null;
        }

        public IEnumerator StartAuthorized(string challengeId, int challengeVersion, string apiUrl, string accountToken, AccountIdentity account, Action<string> done)
        {
            if (HasRun) { done("Finish or abandon the current run first."); yield break; }
            matchRun = false;
            soloElapsedOffset = 0;
            matchRoundEndPending = false;
            if (!OnlineSettings.ValidToken(accountToken) || account == null || string.IsNullOrEmpty(account.userId) || string.IsNullOrEmpty(account.username))
            { done("Connect a pilot account in Account before starting an online run."); yield break; }
            if (!ValidName(account.username.Trim(), 48)) { done("Connect a valid pilot account before starting an online run."); yield break; }
            var installError = OfficialInstallError();
            if (installError != null) { done(installError); yield break; }
            var clickedAtUtc = UtcNow();
            var attemptTimer = Stopwatch.StartNew();
            authorizingAttempt = true;
            RankedApiClient issuer = null;
            try
            {
                string preflightError = null;
                try
                {
                    issuer = new RankedApiClient(apiUrl, accountToken);
                }
                catch (Exception exception) { preflightError = AttemptClientPolicy.SafeError(exception.Message); }
                if (preflightError != null) { done(preflightError); yield break; }
                ApiReply<AttemptIssued> response = null;
                yield return issuer.CreateAttempt(challengeId, challengeVersion, account.username, ClientVersion, result => response = result);
                if (response == null || !response.Success) { done(response == null ? "Attempt authorization was interrupted." : response.Error); yield break; }
                var issued = response.Value;
                try { RememberSoloAttempt(issued, apiUrl); }
                catch (Exception error)
                {
                    QueueDiscard(issued, apiUrl);
                    done("Could not save the recovery record for this official attempt: " + error.GetType().Name);
                    yield break;
                }
                if (!AttemptClientPolicy.SameOnlineAccount(issued, account))
                { QueueDiscard(issued, apiUrl); done("Server did not authorize this attempt for the connected pilot account."); yield break; }
                if (issued.parameters == null || issued.parameters.challengeId != challengeId || issued.parameters.challengeVersion != challengeVersion)
                { QueueDiscard(issued, apiUrl); done("The server's attempt setup differs from the selected challenge."); yield break; }
                currentAccountToken = accountToken;
                currentAccount = account;
                done(StartRun(issued, apiUrl, issued.account.username, clickedAtUtc, attemptTimer, false));
            }
            finally
            {
                if (issuer != null) issuer.Dispose();
                authorizingAttempt = false;
                if (!ReferenceEquals(timer, attemptTimer) || run == null || run.state == "invalid" || discardAfterScene) attemptTimer.Reset();
            }
        }

        public string StartOffline(ChallengeParameters parameters, string participant)
        {
            if (HasRun) return "Finish or abandon the current run first.";
            matchRun = false;
            soloElapsedOffset = 0;
            matchRoundEndPending = false;
            currentAccountToken = null; currentAccount = null;
            var attempt = new AttemptIssued { runId = Guid.NewGuid().ToString(), parameters = parameters };
            return StartRun(attempt, "", participant, UtcNow(), Stopwatch.StartNew(), true);
        }

        // Match authorization uses the same run implementation and checkpoint
        // chain as solo play, but the server issues the attempt for the match.
        public string StartMatchAttempt(AttemptIssued attempt, string apiUrl, string accountToken, AccountIdentity account, string winningClock, double raceElapsedSeconds)
        {
            if (HasRun) { QueueDiscard(attempt, apiUrl); return "Finish or abandon the current run first."; }
            Guid expected, actual;
            if (!OnlineSettings.ValidToken(accountToken) || account == null || attempt == null || attempt.mode != "match" || attempt.account == null ||
                !Guid.TryParse(account.userId, out expected) || expected == Guid.Empty ||
                !Guid.TryParse(attempt.account.userId, out actual) || expected != actual || attempt.account.username != account.username)
            { QueueDiscard(attempt, apiUrl); return "The server did not authorize this match for the connected pilot."; }
            currentAccountToken = accountToken;
            currentAccount = account;
            matchRoundEndPending = false;
            var error = StartRun(attempt, apiUrl, account.username, UtcNow(), Stopwatch.StartNew(), false);
            matchRun = error == null;
            if (matchRun)
            {
                matchRaceOffsetSeconds = Math.Max(0, raceElapsedSeconds);
                matchRaceTimer.Restart();
                matchResetPending = false;
                pendingMatchRestart = null;
            }
            matchWinningClock = matchRun ? winningClock : null;
            matchLiveStatus = null;
            return error;
        }
        public void DiscardIssuedAttempt(AttemptIssued attempt, string apiUrl) { QueueDiscard(attempt, apiUrl); }

        private bool matchRun;
        private string matchWinningClock;
        private bool matchRoundEndPending;
        private string matchLiveStatus;
        public void SetMatchLiveStatus(string status) { if (matchRun) matchLiveStatus = status; }
        public void FinishMatchRound(string status, MatchPlayer localPlayer = null)
        {
            if (!matchRun || run == null) return;
            matchLiveStatus = status;
            if (run.state == "preparing") { matchRoundEndPending = true; return; }
            matchRaceTimer.Stop();
            if (matchResetPending)
            {
                matchResetPending = false;
                pendingMatchRestart = null;
                InputLockManager.RemoveControlLock(MatchResetLock);
                run.state = "match-ended";
                visible = true;
                if (discardAfterScene && ChallengePanel.Instance != null) ChallengePanel.Instance.ShowMessage(status);
                SaveLocal();
                return;
            }
            if (run.state == "invalid")
            {
                run.state = "match-ended";
                visible = true;
                SaveLocal();
                return;
            }
            if (run.state == "completed")
            {
                // The match response can arrive before the local submit callback.
                // Preserve frozen metrics, but never offer another finish after settlement.
                CancelSubmission("Round ended.");
                if (localPlayer != null && !string.IsNullOrEmpty(localPlayer.runId) && localPlayer.runId == run.runId)
                {
                    run.serverAccepted = true;
                    run.serverOfficial = localPlayer.resultStatus == "eligible";
                }
                run.submission = run.serverAccepted ? "Match report saved." : "Round closed before the server accepted this finish.";
                run.state = "match-ended";
                visible = true;
                SaveLocal();
                return;
            }
            if (!Running) return;
            matchRoundEndPending = false;
            run.metrics.realElapsedSeconds = timer.Elapsed.TotalSeconds;
            run.metrics.inGameElapsedSeconds = run.metrics.editorElapsedSeconds;
            var ut = Planetarium.GetUniversalTime();
            if (run.gameClockStarted && launchRecorded && Finite(ut) && ut >= run.metrics.launchUniversalTime)
                run.metrics.inGameElapsedSeconds += ut - run.metrics.launchUniversalTime;
            run.state = "match-ended";
            timer.Stop();
            matchRaceTimer.Stop();
            ReleaseDockTargetProtection();
            visible = true;
            SaveLocal();
        }

        private string StartRun(AttemptIssued attempt, string apiUrl, string participant, string clickedAtUtc, Stopwatch attemptTimer, bool offline)
        {
            if (HasActiveRun) return "Finish or abandon the current run first.";
            if (!offline)
            {
                var installError = OfficialInstallError();
                if (installError != null) { QueueDiscard(attempt, apiUrl); return installError; }
                try { AttemptClientPolicy.ValidateIssued(attempt); }
                catch (FormatException) { QueueDiscard(attempt, apiUrl); return "The server could not authorize this attempt. Refresh the API and try again."; }
            }
            currentAttempt = attempt;
            if (checkpointClient != null) { checkpointClient.Dispose(); checkpointClient = null; }
            checkpoints = offline ? null : new CheckpointSession(attempt);
            frozenSubmission = null;
            frozenSubmissionRunId = null;
            evidence.Clear();
            flagEvidence = null;
            lastEvidenceSample = 0;
            bool accepted = false;
            try
            {
                var error = StartRunCore(attempt.parameters, apiUrl, participant, clickedAtUtc, attemptTimer, offline);
                accepted = error == null;
                if (accepted && !offline && attempt.integrity != null && attempt.integrity.mode == "observational")
                    StartCoroutine(ObserveIntegrity(attempt, apiUrl));
                return error;
            }
            catch (Exception exception)
            {
                UnityEngine.Debug.LogError("[KSPSR] Start preflight failed: " + exception.Message);
                return "Challenge start failed before setup completed: " + exception.Message;
            }
            finally
            {
                settingUp = false;
                if (!accepted)
                {
                    if (!offline) QueueDiscard(attempt, apiUrl);
                    currentAttempt = null;
                    attemptTimer.Reset();
                    targetSetupTimer.Reset();
                    preparingTarget = false;
                    awaitingPlayerEditor = false;
                    if (!discardAfterScene) InputLockManager.RemoveControlLock(TargetSetupLock);
                }
            }
        }

        private static string ObservedGameVersion()
        {
            try
            {
                var type = typeof(HighLogic).Assembly.GetType("Versioning");
                if (type == null) return "unknown";
                var names = new[] { "version_major", "version_minor", "Revision", "BuildID" };
                var values = new string[4];
                for (var index = 0; index < names.Length; index++)
                {
                    var field = type.GetField(names[index]);
                    var property = field == null ? type.GetProperty(names[index]) : null;
                    if (field == null && property == null) return "unknown";
                    var raw = Convert.ToString(field != null ? field.GetValue(null) : property.GetValue(null, null), CultureInfo.InvariantCulture);
                    int part;
                    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out part) || part < 0) return "unknown";
                    values[index] = part.ToString(CultureInfo.InvariantCulture);
                }
                return string.Join(".", values);
            }
            catch (Exception) { return "unknown"; }
        }

        private IEnumerator ObserveIntegrity(AttemptIssued attempt, string apiUrl)
        {
            var root = KSPUtil.ApplicationRootPath;
            var instructions = attempt.integrity;
            var challenge = instructions.challenge;
            var poll = Math.Max(15, Math.Min(300, instructions.pollAfterSeconds));
            var checks = 0;
            var limit = Math.Max(0, Math.Min(32, instructions.maxChallenges));
            using (var sender = new RankedApiClient(apiUrl))
            {
                while (ReferenceEquals(currentAttempt, attempt) && run != null && !run.offline && (run.state == "running" || run.state == "preparing") && checks < limit)
                {
                    if (challenge == null)
                    {
                        ApiReply<IntegrityChallengeReply> next = null;
                        yield return sender.IntegrityChallenge(attempt.attemptId, attempt.credential, value => next = value);
                        if (next == null || !next.Success) { yield return new WaitForSecondsRealtime(poll); continue; }
                        challenge = next.Value.challenge;
                        if (next.Value.pollAfterSeconds > 0) poll = Math.Max(15, Math.Min(300, next.Value.pollAfterSeconds));
                        if (challenge == null) { yield return new WaitForSecondsRealtime(poll); continue; }
                    }
                    if (challenge.attemptId != attempt.attemptId || challenge.policyVersion != instructions.policyVersion ||
                        challenge.manifestId != instructions.manifestId || challenge.manifestSha256 != instructions.manifestSha256 ||
                        challenge.files == null || challenge.files.Length == 0 || challenge.files.Length > 8)
                    { UnityEngine.Debug.LogWarning("[KSPSR] Integrity challenge binding is invalid; observational check skipped."); yield break; }
                    var results = new IntegrityFileResult[challenge.files.Length];
                    for (var index = 0; index < challenge.files.Length; index++)
                    {
                        var spec = challenge.files[index];
                        var item = new IntegrityFileResult { label = spec == null ? "" : spec.label, status = "unreadable", sha256 = null };
                        results[index] = item;
                        if (spec == null || !IntegritySampler.IsAllowed(spec.label)) continue;
                        var work = IntegritySampler.HashAsync(root, spec.label);
                        while (!work.IsCompleted && ReferenceEquals(currentAttempt, attempt)) yield return null;
                        if (!ReferenceEquals(currentAttempt, attempt)) yield break;
                        if (!work.IsFaulted && !work.IsCanceled) { item.status = "ok"; item.sha256 = work.Result; }
                        else if (work.IsFaulted && work.Exception != null && work.Exception.GetBaseException() is FileNotFoundException) item.status = "missing";
                    }
                    var platform = RankedApiClient.GamePlatform;
                    var payload = new IntegrityResponseRequest { credential = attempt.credential, nonce = challenge.nonce, policyVersion = challenge.policyVersion,
                        manifestId = challenge.manifestId, manifestSha256 = challenge.manifestSha256, gameVersion = ObservedGameVersion(), platform = platform,
                        storefront = IntegritySampler.Storefront(root), kspsrVersion = ClientVersion, files = results, assemblies = new IntegrityAssembly[0] };
                    var frozen = WireJson.ToJson(payload);
                    ApiReply<IntegrityReceipt> receipt = null;
                    for (var retry = 0; retry < 3 && ReferenceEquals(currentAttempt, attempt); retry++)
                    {
                        yield return sender.IntegrityRespond(attempt.attemptId, challenge.challengeId, frozen, value => receipt = value);
                        if (receipt != null && receipt.Success) break;
                        if (receipt != null && !receipt.TransientFailure) break;
                        yield return new WaitForSecondsRealtime(2f * (retry + 1));
                    }
                    if (receipt != null && receipt.Success && receipt.Value.attemptId == attempt.attemptId && receipt.Value.challengeId == challenge.challengeId)
                        UnityEngine.Debug.Log("[KSPSR] Observational integrity check: " + receipt.Value.outcome);
                    checks++;
                    challenge = null;
                    yield return new WaitForSecondsRealtime(poll);
                }
            }
        }
        private string StartRunCore(ChallengeParameters parameters, string apiUrl, string participant, string clickedAtUtc, Stopwatch attemptTimer, bool offline)
        {
            if (parameters == null || (parameters.challengeId != "mun-flag" && parameters.challengeId != "first-dock" && parameters.challengeId != PlaneRaceRules.Id) || parameters.challengeVersion != 1 ||
                parameters.seed < 0 || (parameters.challengeId == PlaneRaceRules.Id ? !PlaneRaceRules.ParametersValid(parameters) : !Finite(parameters.deltaVLimitMps) || parameters.deltaVLimitMps <= 0) ||
                !Finite(parameters.budgetLimitFunds) || parameters.budgetLimitFunds <= 0 || string.IsNullOrEmpty(parameters.budgetTier) || !Finite(parameters.initialUniversalTime) || parameters.initialUniversalTime < 0)
                return "Fetch the current challenge limits before starting.";
            if (HighLogic.LoadedScene != GameScenes.MAINMENU && HighLogic.LoadedScene != GameScenes.SPACECENTER)
                return "Start from the main menu or Space Center.";
            var pathError = GamePathSafety.ValidateDataDirectory(Application.dataPath);
            if (pathError != null)
            {
                UnityEngine.Debug.LogError("[KSPSR] Start blocked: " + pathError + " Data path: " + Application.dataPath);
                return pathError;
            }
            participant = (participant ?? "").Trim();
            if (!ValidName(participant, 48)) return "Pilot label must be 1–48 characters without control characters.";
            ConfigNode targetSnapshot = null;
            DockTargetManifest targetManifest = null;
            bool needsBootstrap = false;
            if (parameters.challengeId == "first-dock")
            {
                try
                {
                    var setupError = DockingTargetSetup.CheckAvailability(parameters);
                    if (setupError != null) return setupError;
                    needsBootstrap = DockingTargetSetup.NeedsBootstrap(parameters);
                    if (!needsBootstrap) targetSnapshot = DockingTargetSetup.Prepare(parameters, out targetManifest);
                }
                catch (Exception exception) { return exception.Message; }
            }
            var id = currentAttempt.runId;
            var folder = (parameters.challengeId == "first-dock" ? DockPrefix : Prefix) + id;
            if (Directory.Exists(SavePath(folder))) return "Save folder already exists. Nothing was changed.";
            // Main Menu may have no CurrentGame. CreateNewGame supplies the entire
            // isolated state; a previously loaded save is never required or saved.
            var originalGame = HighLogic.CurrentGame;
            var originalFolder = HighLogic.SaveFolder;
            bool sceneHandoffRequested = false;
            timer = attemptTimer; // Retain the click/preflight interval only for this accepted setup.
            settingUp = true;
            if (client != null) { client.Dispose(); client = null; }
            try
            {
                var metrics = parameters.challengeId == PlaneRaceRules.Id
                    ? new PlaneRaceMetrics { partLimit = parameters.partLimit, finishTarget = parameters.finishTarget, partsProfile = PlaneRaceRules.Profile }
                    : new MunFlagMetrics();
                metrics.seed = parameters.seed;
                metrics.deltaVLimitMps = parameters.deltaVLimitMps;
                metrics.budgetTier = parameters.budgetTier;
                metrics.budgetLimitFunds = parameters.budgetLimitFunds;
                metrics.startedAtUtc = clickedAtUtc;
                metrics.initialUniversalTime = metrics.gameStartUniversalTime = parameters.initialUniversalTime;
                run = new LocalRun
                {
                    runId = id, attemptId = offline ? null : currentAttempt.attemptId, saveFolder = folder, apiUrl = apiUrl, participantLabel = participant, offline = offline, accountLinked = !offline,
                    state = parameters.challengeId == "first-dock" ? "preparing" : "running", parameters = parameters, target = targetManifest, submission = offline ? "Offline practice — no server submission or authentication." : "Not yet submitted for final server checks.",
                    metrics = metrics
                };
                if (!AddEvidence("run-start", null, 0, parameters.initialUniversalTime)) throw new InvalidOperationException("Could not capture attempt run-start evidence.");
                if (DockRun)
                {
                    preparingTarget = true;
                    awaitingPlayerEditor = !needsBootstrap;
                    targetSetupFlightReady = false;
                    pendingEditorTargetSnapshot = null;
                    ownedSpaceCenterReady = false;
                    targetSetupPhase = needsBootstrap ? TargetSetupPhase.SpaceCenter : TargetSetupPhase.PlayerEditor;
                    unexpectedSetupScene = null;
                    targetSetupTimer.Restart();
                    InputLockManager.SetControlLock(ControlTypes.All, TargetSetupLock);
                }
                launchRecorded = measured = launchGatePassed = staged = launchEventObserved = expectedInitialFlightLoad = false;
                expectedPrelaunchSpaceCenterLoad = expectedPrelaunchEditorLoad = prelaunchReturnAvailable = false;
                ownBuildCache = null;
                ownBuildCacheHash = null;
                loggedCrewAvatars.Clear();
                expectedInitialEditorLoad = true;
                launchGateDirty = true;
                launchGateMessage = "Waiting for a build.";
                pendingFlagVessel = null;
                planeLiftedOff = false;
                flagPlanterName = null;
                flagSpawnerName = null;
                dockCandidate = null;
                diskError = "";
                var rules = GameParameters.GetDefaultParameters(Game.Modes.SANDBOX, PlaneRun ? GameParameters.Preset.Hard : GameParameters.Preset.Normal);
                rules.Difficulty.AllowStockVessels = false;
                rules.Difficulty.AllowOtherLaunchSites = false;
                rules.Editor.CanLoad = false;
                rules.Editor.startUpMode = (int)EditorDriver.StartupBehaviours.START_CLEAN;
                rules.Editor.craftFileToLoad = "";
                rules.Flight.CanQuickLoad = false;
                SetBooleanOption(rules.Flight, "CanQuickSave", false);
                rules.Flight.CanRestart = false;
                rules.Flight.CanLeaveToEditor = false;
                var game = GamePersistence.CreateNewGame(folder, Game.Modes.SANDBOX, rules,
                    "Squad/Flags/default", GameScenes.EDITOR, RunEditor);
                game.Title = "KSPSR " + ChallengeName + " — seed " + parameters.seed;
                game.Description = "Isolated unverified " + ChallengeName + " run. Existing saves are not modified.";
                // CreateNewGame resets UT to zero. Set and persist the API's seeded
                // epoch for both challenges before the first blank VAB is requested.
                DockingTargetSetup.PopulateFlightState(game, targetSnapshot, parameters.initialUniversalTime);
                HighLogic.CurrentGame = game;
                Planetarium.SetUniversalTime(parameters.initialUniversalTime);
                var savedGame = GamePersistence.SaveGame(game, "persistent", folder, SaveMode.OVERWRITE);
                if (string.IsNullOrEmpty(savedGame)) throw new IOException("KSP did not persist the seeded challenge setup.");
                // Verify the exact unnormalized path stock EditorDriver/FlightDriver
                // reads, before requesting a scene that depends on the saved game.
                var stockSavePath = KSPUtil.ApplicationRootPath + "saves/" + folder + "/persistent.sfs";
                if (!File.Exists(stockSavePath)) throw new IOException("Stock KSP cannot read the newly created persistent.sfs at " + stockSavePath);
                UnityEngine.Debug.Log("[KSPSR] New run " + id + ": stock save readable at " + stockSavePath);
                SaveLocal();
                if (diskError.Length > 0) throw new IOException(diskError);
                if (needsBootstrap)
                {
                    // Activate the fresh owned game through the normal KSC scene
                    // before stock launch: spawn facilities are not initialized
                    // by a direct Main Menu -> Flight field handoff.
                    game.startScene = GameScenes.SPACECENTER;
                    HighLogic.SaveFolder = folder;
                    HighLogic.CurrentGame = game;
                    if (string.IsNullOrEmpty(GamePersistence.SaveGame(game, "persistent", folder, SaveMode.OVERWRITE)))
                        throw new IOException("Could not persist the owned Space Center activation.");
                    sceneHandoffRequested = true;
                    game.Start();
                    StartCoroutine(LaunchTargetFromOwnedSpaceCenter());
                }
                else
                {
                    sceneHandoffRequested = true;
                    game.Start(); // Stock START_CLEAN clears cached player craft.
                }
                visible = false;
                return null;
            }
            catch (Exception exception)
            {
                if (sceneHandoffRequested && run != null)
                {
                    // A queued stock scene must never load against a restored
                    // personal SaveFolder/CurrentGame. Keep the owned attempt
                    // until the failed handoff returns safely to Main Menu.
                    preparingTarget = true;
                    AbortTargetSetup(exception.Message);
                    return "Challenge setup failed; the owned attempt is being discarded: " + exception.Message;
                }
                if (run != null && run.runId == id) { run.state = "invalid"; run.invalidReason = "Save setup failed: " + exception.Message; SaveLocal(); }
                preparingTarget = false;
                timer.Stop();
                InputLockManager.RemoveControlLock(TargetSetupLock);
                HighLogic.CurrentGame = originalGame;
                HighLogic.SaveFolder = originalFolder;
                // No scene handoff occurred, so only this never-active owned
                // attempt may be removed immediately. Marker mismatches preserve it.
                if (run != null && run.runId == id) DeleteOwnedRunSave();
                return "Challenge setup failed: " + exception.Message +
                    (run != null && run.runId == id ? " The owned partial save was preserved because cleanup could not verify/remove it; see KSP.log." : " The failed owned attempt was discarded; the previous game was restored.");
            }
            finally { settingUp = false; }
        }

        private IEnumerator LaunchTargetFromOwnedSpaceCenter()
        {
            var wait = Stopwatch.StartNew();
            var template = DockTargetRegistry.Match(run.parameters);
            var site = template.SourcePath.StartsWith("Ships/SPH/", StringComparison.Ordinal) ? "Runway" : "LaunchPad";
            PSystemSetup.SpaceCenterFacility.SpawnPoint spawn = null;
            while (spawn == null)
            {
                if (!preparingTarget || !InRunSave || wait.Elapsed.TotalSeconds > 45)
                { AbortTargetSetup("Owned stock Space Center/" + site + " spawn did not become ready within 45 seconds."); yield break; }
                try
                {
                    if (ownedSpaceCenterReady && HighLogic.LoadedScene == GameScenes.SPACECENTER && SpaceCenter.Instance != null && PSystemSetup.Instance != null)
                    {
                        var facility = PSystemSetup.Instance.GetSpaceCenterFacility(site);
                        var candidate = facility == null ? null : facility.GetSpawnPoint(site);
                        // Same transform lookup as stock GetSpawnPointTransform,
                        // checked without repeatedly emitting missing-path logs.
                        if (facility != null && facility.facilityTransform != null && candidate != null &&
                            facility.facilityTransform.Find(candidate.spawnTransformURL) != null) spawn = candidate;
                    }
                }
                catch (Exception exception) { AbortTargetSetup("Stock launch-site initialization failed: " + exception.Message); yield break; }
                if (spawn == null) yield return null;
            }
            try
            {
                if (!preparingTarget || !InRunSave || HighLogic.CurrentGame == null || HighLogic.CurrentGame.Mode != Game.Modes.SANDBOX)
                    throw new InvalidOperationException("Stock launch no longer owns the fresh Sandbox.");
                // Both globals are explicitly bound to this new owned save before
                // StartWithNewLaunch performs its stock Updated()/persistent save.
                var ownedGame = HighLogic.CurrentGame;
                HighLogic.SaveFolder = run.saveFolder;
                HighLogic.CurrentGame = ownedGame;
                var source = DockTargetRegistry.SourceFile(template);
                if (spawn.GetSpawnPointTransform() == null) throw new InvalidOperationException("Stock launch spawn transform is unavailable.");
                targetSetupPhase = TargetSetupPhase.Flight;
                UnityEngine.Debug.Log("[KSPSR] Official stock target launch: save=" + run.saveFolder + ", site=" + site + ", source=" + template.SourcePath);
                FlightDriver.StartWithNewLaunch(source, ownedGame.flagURL, site, new VesselCrewManifest());
                StartCoroutine(DockTargetBootstrap.Generate(run.parameters,
                    () => preparingTarget && InRunSave && run.state == "preparing" && targetSetupPhase == TargetSetupPhase.Flight,
                    () => targetSetupFlightReady,
                    OnTargetGenerated, AbortTargetSetup));
            }
            catch (Exception exception) { AbortTargetSetup("Official stock target launch failed: " + exception.Message); }
        }

        private void OnSetupSceneReady(GameScenes scene)
        {
            // Starting from an existing Space Center must await the *new* owned
            // scene's readiness event, never reuse the prior scene's live facilities.
            if (preparingTarget && InRunSave && targetSetupPhase == TargetSetupPhase.SpaceCenter && scene == GameScenes.SPACECENTER)
                ownedSpaceCenterReady = true;
        }
        private void OnSetupFlightReady() { if (preparingTarget && targetSetupPhase == TargetSetupPhase.Flight) targetSetupFlightReady = true; }
        private void OnTargetGenerated(ConfigNode snapshot, DockTargetManifest manifest)
        {
            if (!preparingTarget || !InRunSave || run.state != "preparing") throw new InvalidOperationException("Target setup no longer owns its save.");
            var path = Path.Combine(SavePath(run.saveFolder), DockingTargetSetup.RunSnapshotFile);
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(snapshot.ToString());
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(bytes, 0, bytes.Length);
            if (DockTargetRegistry.HashFile(path) != manifest.snapshotSha256) throw new IOException("Generated stock target snapshot did not persist with its captured SHA-256.");
            run.target = manifest;
            SaveLocal();
            if (diskError.Length > 0) throw new IOException(diskError);
            // Stock ReturnToEditor captures the owned live Flight and requests
            // Editor directly. Only after Editor has unloaded Flight do we replace
            // its flight state with the verified seeded snapshot, avoiding an exit
            // autosave race without visiting Main Menu or adding a fixed delay.
            pendingEditorTargetSnapshot = snapshot;
            expectedInitialEditorLoad = true;
            awaitingPlayerEditor = true;
            targetSetupPhase = TargetSetupPhase.PlayerEditor;
            HighLogic.CurrentGame.Parameters.Editor.startUpMode = (int)EditorDriver.StartupBehaviours.START_CLEAN;
            HighLogic.CurrentGame.Parameters.Editor.craftFileToLoad = "";
            UnityEngine.Debug.Log("[KSPSR] Returning owned stock target Flight directly to blank VAB; seeded flight state will commit after Editor readiness.");
            FlightDriver.ReturnToEditor(EditorFacility.VAB);
            // ReturnToEditor sets LOAD_FROM_CACHE; the player must instead start
            // a fresh blank craft. StartEditor requests an asynchronous scene.
            EditorDriver.StartupBehaviour = EditorDriver.StartupBehaviours.START_CLEAN;
        }
        private void CommitTargetInReadyEditor()
        {
            if (pendingEditorTargetSnapshot == null) return; // Reviewed direct snapshot already seeded before game.Start.
            if (!preparingTarget || !InRunSave || !HighLogic.LoadedSceneIsEditor || FlightDriver.fetch != null ||
                EditorLogic.fetch == null || !EditorLogic.fetch.FSMStarted || HighLogic.CurrentGame == null ||
                EditorLogic.fetch.ship == null || EditorLogic.fetch.ship.parts == null || EditorLogic.fetch.ship.parts.Count != 0)
                throw new InvalidOperationException("Owned blank editor is not ready to finalize its target.");
            var game = HighLogic.CurrentGame;
            DockingTargetSetup.PopulateFlightState(game, pendingEditorTargetSnapshot, run.parameters.initialUniversalTime);
            if (game.flightState.protoVessels.Count != 1) throw new IOException("Final challenge setup must contain exactly one target.");
            game.startScene = GameScenes.EDITOR;
            game.editorFacility = EditorFacility.VAB;
            game.Parameters.Editor.startUpMode = (int)EditorDriver.StartupBehaviours.START_CLEAN;
            game.Parameters.Editor.craftFileToLoad = "";
            Planetarium.SetUniversalTime(run.parameters.initialUniversalTime);
            if (string.IsNullOrEmpty(GamePersistence.SaveGame(game, "persistent", run.saveFolder, SaveMode.OVERWRITE)))
                throw new IOException("Final seeded target setup could not be saved in the ready blank editor.");
            if (!DockingTargetSetup.ManifestMatches(run.parameters, run.target, run.saveFolder))
                throw new IOException("Generated target provenance changed before player control.");
            pendingEditorTargetSnapshot = null;
        }
        private void AbortTargetSetup(string reason)
        {
            if (!preparingTarget) return;
            if (run != null && !run.offline) QueueDiscard(currentAttempt, run.apiUrl);
            preparingTarget = false;
            awaitingPlayerEditor = false;
            pendingEditorTargetSnapshot = null;
            targetSetupPhase = TargetSetupPhase.None;
            unexpectedSetupScene = null;
            timer.Reset();
            targetSetupTimer.Reset();
            InputLockManager.SetControlLock(ControlTypes.All, TargetSetupLock);
            if (run != null)
            {
                run.state = "discarding";
                run.invalidReason = "Stock target setup failed: " + reason;
                SaveLocal();
                discardAfterScene = true;
                discardCleanupScheduled = false;
            }
            diskError = "First to Dock setup failed safely: " + reason + " The owned temporary attempt is being discarded; existing saves were not changed.";
            UnityEngine.Debug.LogError("[KSPSR] " + diskError);
            if (ChallengePanel.Instance != null) ChallengePanel.Instance.ShowMessage(diskError);
            HighLogic.LoadScene(GameScenes.MAINMENU);
        }

        private FinePrint.Waypoint planeFinishWaypoint;

        private void UpdatePlaneFinishWaypoint()
        {
            bool show = PlaneRun && Running && InRunSave && HighLogic.LoadedSceneIsFlight;
            if (!show)
            {
                if (planeFinishWaypoint != null)
                {
                    ScenarioCustomWaypoints.RemoveWaypoint(planeFinishWaypoint);
                    planeFinishWaypoint = null;
                }
                return;
            }
            if (planeFinishWaypoint != null || ScenarioCustomWaypoints.Instance == null || MapView.MapCamera == null) return;
            var target = run.parameters.finishTarget;
            if (target == null) return;
            planeFinishWaypoint = new FinePrint.Waypoint
            {
                celestialName = "Kerbin", name = target.name + " — finish",
                latitude = target.latitudeDeg, longitude = target.longitudeDeg,
                nodeCaption1 = "Plant a flag within " + target.radiusM + " m",
                navigationId = Guid.NewGuid(), radius = target.radiusM
            };
            // Stock mission waypoints go through this scenario, which configures
            // the icon, navigation, fade range and mission lifetime.
            ScenarioCustomWaypoints.AddWaypoint(planeFinishWaypoint, true);
        }

        public void Update()
        {
            UpdatePlaneFinishWaypoint();
            if (matchRoundEndPending && Running) FinishMatchRound(matchLiveStatus);
            UpdateDockTargetProtection();
            if (submissionSession != null && !submissionSession.Active(run,
                run != null && run.state == "completed" && !run.retained && InRunSave && !discardAfterScene &&
                HighLogic.CurrentGame != null && HighLogic.LoadedScene != GameScenes.MAINMENU))
                CancelSubmission("Submission stopped because the active run changed. Manual retry is available in this session.");
            if (discardAfterScene)
            {
                InputLockManager.SetControlLock(ControlTypes.All, TargetSetupLock);
                if (HighLogic.LoadedScene == GameScenes.MAINMENU && !discardCleanupScheduled)
                {
                    // Wait for the destination scene's final stock save before
                    // deleting the marker-owned attempt.
                    discardCleanupScheduled = true;
                    StartCoroutine(DeleteOwnedRunSaveAfterMenuSettles());
                }
                return;
            }
            if (preparingTarget)
            {
                // Stock scene initialization may clear locks; reassert setup's
                // all-input lock until the player-ready VAB owns control.
                InputLockManager.SetControlLock(ControlTypes.All, TargetSetupLock);
                if (!string.IsNullOrEmpty(unexpectedSetupScene)) { AbortTargetSetup(unexpectedSetupScene); return; }
                if (targetSetupTimer.Elapsed.TotalSeconds > 120) { AbortTargetSetup("Protected setup timed out before blank VAB readiness."); return; }
                if (awaitingPlayerEditor && HighLogic.LoadedSceneIsEditor && EditorLogic.fetch != null && EditorLogic.fetch.FSMStarted)
                {
                    try { CommitTargetInReadyEditor(); }
                    catch (Exception exception) { AbortTargetSetup("Target finalization failed: " + exception.Message); return; }
                    if (!InRunSave || Math.Abs(Planetarium.GetUniversalTime() - run.parameters.initialUniversalTime) > 0.001)
                    { AbortTargetSetup("Blank VAB did not preserve the selected seed's initial world epoch."); return; }
                    preparingTarget = false;
                    awaitingPlayerEditor = false;
                    targetSetupPhase = TargetSetupPhase.None;
                    targetSetupTimer.Stop();
                    InputLockManager.RemoveControlLock(TargetSetupLock);
                    run.state = "running";
                    UnityEngine.Debug.Log("[KSPSR] First to Dock setup complete: " + run.parameters.targetTemplateName + "; player blank VAB ready, game clock started; real clock includes setup.");
                    run.metrics.gameStartUniversalTime = run.parameters.initialUniversalTime;
                    run.gameClockStarted = true;
                    if (!AddEvidence("vab-ready", null, timer.Elapsed.TotalSeconds, run.parameters.initialUniversalTime)) return;
                    expectedInitialEditorLoad = false; // Consumed during protected setup.
                    SaveLocal();
                }
                return;
            }
            if (settingUp || !HighLogic.LoadedSceneIsGame || HighLogic.CurrentGame == null) return;
            if (Running && !InRunSave) Invalidate("The active save changed. Start a new run.");
            if (run == null || !InRunSave) DetectSavedRun();
            if (!Running || !InRunSave) return;
            TickCheckpoints(false);
            if (timer.Elapsed.TotalSeconds > 86400d) { Invalidate("The attempt exceeded its 24-hour evidence lifetime. Start a new attempt."); return; }
            var ut = Planetarium.GetUniversalTime();
            if (!Finite(ut) || ut < 0) { Invalidate("KSP universal time is unavailable."); return; }
            // KSP can briefly correct UT backwards while dropping timewarp to a
            // target; stock reload and revert events handle those actions.
            var rules = HighLogic.CurrentGame.Parameters;
            if (rules.Difficulty.AllowStockVessels || rules.Editor.CanLoad || rules.Flight.CanQuickLoad || rules.Flight.CanRestart || BooleanOption(rules.Flight, "CanQuickSave"))
                Invalidate("Challenge difficulty restrictions changed.");
            if (HighLogic.LoadedSceneIsEditor)
            {
                if (EditorLogic.fetch == null || !EditorLogic.fetch.FSMStarted) return;
                if (EditorDriver.editorFacility != RunEditor) { Invalidate("Build in the run’s " + RunEditorName + "."); return; }
                if (!run.gameClockStarted)
                {
                    if (Math.Abs(ut - run.parameters.initialUniversalTime) > 0.001)
                    { Invalidate("Blank " + RunEditorName + " did not load the API’s seeded initial universal time."); return; }
                    run.metrics.gameStartUniversalTime = run.parameters.initialUniversalTime;
                    run.gameClockStarted = true;
                    if (!AddEvidence("vab-ready", null, timer.Elapsed.TotalSeconds, run.parameters.initialUniversalTime)) return;
                    SaveLocal();
                }
                else run.metrics.editorElapsedSeconds += Math.Max(0, Time.deltaTime);
                UpdateLaunchGate();
            }
            if (HighLogic.LoadedSceneIsFlight)
            {
                var vessel = FlightGlobals.ActiveVessel;
                if (vessel == null) return;
                if (PlaneRun && vessel.loaded && !vessel.packed && !vessel.isEVA)
                {
                    if (!planeLiftedOff)
                        foreach (var part in vessel.parts) if (part.started) PlaneRaceRules.LockRapier(part, true);
                    if (launchRecorded && IsKerbinVessel(vessel) &&
                        (vessel.situation == Vessel.Situations.FLYING || vessel.situation == Vessel.Situations.SUB_ORBITAL ||
                         vessel.situation == Vessel.Situations.ORBITING))
                        planeLiftedOff = true;
                }
                // If stock or another path briefly selects the protected target,
                // never record it as player evidence or fail the attempt.
                if (DockRun && run.target != null && vessel.id.ToString() == run.target.vesselId) return;
                if (launchRecorded && currentAttempt != null && pendingFlagVessel == null && timer.Elapsed.TotalSeconds - lastEvidenceSample >= 30)
                {
                    AddEvidence("telemetry", vessel, timer.Elapsed.TotalSeconds, ut);
                    lastEvidenceSample = timer.Elapsed.TotalSeconds;
                }
                if (!launchRecorded && !vessel.isEVA && IsKerbinVessel(vessel) && vessel.situation == Vessel.Situations.PRELAUNCH)
                {
                    if (!staged && !measured) SampleLaunchCraft(vessel);
                }
                else if (!launchRecorded && launchGatePassed && !vessel.isEVA && IsKerbinVessel(vessel) &&
                    vessel.situation != Vessel.Situations.PRELAUNCH && vessel.situation != Vessel.Situations.LANDED)
                {
                    if (!measured)
                    {
                        var partProblem = CheckParts(vessel);
                        if (partProblem != null) { Invalidate(partProblem); return; }
                        measured = true;
                        launchVessel = vessel.id;
                    }
                    RecordLaunch(vessel, RunEditorName + "-approved Kerbin craft entered flight");
                }
                else if (!launchRecorded && IsMeasuredKerbinVessel(vessel) &&
                    vessel.situation != Vessel.Situations.PRELAUNCH && vessel.situation != Vessel.Situations.LANDED)
                    RecordLaunch(vessel, "measured Kerbin vessel left prelaunch");
                else if (!launchRecorded && vessel.situation != Vessel.Situations.PRELAUNCH && vessel.situation != Vessel.Situations.LANDED)
                    Invalidate("Flight began with a different or unmeasured vessel/body than the Kerbin launch craft.");
            }
        }

        private void UpdateDockTargetProtection()
        {
            if (!Running || !DockRun || !InRunSave || preparingTarget || !HighLogic.LoadedSceneIsFlight || run.target == null)
            {
                ReleaseDockTargetProtection();
                return;
            }
            // Stock switching controls are disabled during First to Dock. This
            // also avoids changing to unrelated debris by accident. Programmatic
            // EVA/boarding and docking transitions are not blocked by this mask.
            InputLockManager.SetControlLock(ControlTypes.VESSEL_SWITCHING, DockSwitchLock);
            dockProtectionActive = true;
            var active = FlightGlobals.ActiveVessel;
            if (active != null && active.id.ToString() != run.target.vesselId)
            {
                lastPlayerVessel = active;
                targetControlNoticeShown = false;
                InputLockManager.RemoveControlLock(DockTargetControlLock);
            }
            else if (active != null)
            {
                // A stock UI or external path may bypass the switching mask.
                // Lock target flight/action controls before returning to the
                // last player vessel. Do not invalidate an accidental selection.
                InputLockManager.SetControlLock(ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.ACTIONS_ALL | ControlTypes.TWEAKABLES | ControlTypes.STAGING, DockTargetControlLock);
                if (!targetControlNoticeShown)
                {
                    ScreenMessages.PostScreenMessage("KSPSR: the docking target is protected; returning to your craft.", 4f, ScreenMessageStyle.UPPER_CENTER);
                    targetControlNoticeShown = true;
                }
                if (lastPlayerVessel != null && lastPlayerVessel != active)
                    FlightGlobals.ForceSetActiveVessel(lastPlayerVessel);
            }
            // Only original, loaded target parts are affected. Hatches cannot
            // accept EVA crew and stock crew transfer is unavailable; the
            // original values are restored when the run or docking completes.
            var vessels = FlightGlobals.Vessels;
            if (vessels == null) return;
            foreach (var target in vessels)
            {
                if (target == null || !target.loaded || target.id.ToString() != run.target.vesselId || target.parts == null) continue;
                foreach (var part in target.parts)
                {
                    if (part == null || !Contains(run.target.originalPartFlightIds, part.flightID.ToString(CultureInfo.InvariantCulture))) continue;
                    if (!targetCrewAccess.ContainsKey(part)) targetCrewAccess.Add(part, new CrewAccessState { capacity = part.CrewCapacity, transfer = part.crewTransferAvailable });
                    part.CrewCapacity = 0;
                    part.crewTransferAvailable = false;
                }
                break;
            }
        }

        private void ReleaseDockTargetProtection()
        {
            if (!dockProtectionActive) return;
            InputLockManager.RemoveControlLock(DockSwitchLock);
            InputLockManager.RemoveControlLock(DockTargetControlLock);
            foreach (var pair in targetCrewAccess)
            {
                if (pair.Key == null) continue;
                pair.Key.CrewCapacity = pair.Value.capacity;
                pair.Key.crewTransferAvailable = pair.Value.transfer;
            }
            targetCrewAccess.Clear();
            lastPlayerVessel = null;
            targetControlNoticeShown = false;
            dockProtectionActive = false;
        }

        public void LateUpdate()
        {
            if (!Running || !InRunSave || !HighLogic.LoadedSceneIsEditor) return;
            var editor = EditorLogic.fetch;
            if (editor == null || editor.launchBtn == null) return;
            var ship = editor.ship;
            bool stockCraftValid = ship != null && ship.parts != null && ship.parts.Count > 0 &&
                HasEditorControlSource(ship) && ship.AreAllPartsConnected();
            editor.launchBtn.interactable = launchGatePassed && !launchGateDirty && stockCraftValid &&
                (!DockRun || HasRequiredPlayerDockingPort(ship));
        }

        private void SampleLaunchCraft(Vessel vessel)
        {
            // Seat spawning/boarding completes while the initial craft is still
            // packed. Do not classify a transient avatar or measure stale mass.
            if (vessel == null || vessel.isEVA || vessel.packed || !vessel.loaded) return;
            foreach (var part in vessel.parts)
            {
                var eva = part.FindModuleImplementing<KerbalEVA>();
                if (!part.started || (eva != null && !eva.Ready)) return;
            }
            try
            {
                var dv = vessel.VesselDeltaV;
                if (!PlaneRun && (dv == null || !dv.IsReady || dv.SimulationRunning)) return;
                string partProblem = CheckParts(vessel);
                if (partProblem != null) { Invalidate(partProblem); return; }
                float dry, fuel;
                // Avoid the list-taking constructor: it rewrites each live Part.ship.
                // Runtime seat occupants are crew, not purchased build parts.
                // Keep their real mass in stock delta-v; count crew inventory once.
                var hardware = new System.Collections.Generic.List<Part>();
                foreach (var part in vessel.parts) if (!StockCrewAvatar.Recognized(part)) hardware.Add(part);
                var craft = new ShipConstruct { parts = hardware };
                double cost = craft.GetShipCosts(out dry, out fuel);
                foreach (var crew in vessel.GetVesselCrew())
                {
                    var inventory = crew.KerbalInventoryModule;
                    var problem = CheckInventory(inventory);
                    if (problem != null) { Invalidate(problem); return; }
                    cost += crew.InventoryCosts();
                }
                double seaLevel = PlaneRun ? 0 : dv.TotalDeltaVASL;
                if (!Finite(cost) || cost < 0 || (!PlaneRun && (!Finite(seaLevel) || seaLevel <= 0))) return;
                if (PlaneRun)
                {
                    ((PlaneRaceMetrics)run.metrics).craftPartCount = hardware.Count;
                    if (hardware.Count > run.parameters.partLimit) { Invalidate("Launch craft exceeds the part cap."); return; }
                }
                measured = true;
                launchVessel = vessel.id;
                run.metrics.craftCostFunds = cost;
                run.metrics.craftDeltaVMps = seaLevel;
                if (cost > run.parameters.budgetLimitFunds) Invalidate("Launch craft exceeds budget: " + cost.ToString("F1") + " Funds.");
                else if (seaLevel > run.parameters.deltaVLimitMps) Invalidate("Launch craft exceeds Kerbin sea-level delta-v cap: " + seaLevel.ToString("F1") + " / " + run.parameters.deltaVLimitMps.ToString("F0") + " m/s.");
            }
            catch (Exception exception) { Invalidate("Launch measurement unavailable: " + exception.Message); }
        }

        private void OnEditorShipModified(ShipConstruct ship) { MarkLaunchGateDirty(); }
        private void OnEditorCrewModified(VesselCrewManifest manifest) { MarkLaunchGateDirty(); }
        private void OnDeltaVAtmosphereChanged(DeltaVSituationOptions situation) { MarkLaunchGateDirty(); }
        private void MarkLaunchGateDirty()
        {
            if (!Running || !InRunSave || !HighLogic.LoadedSceneIsEditor) return;
            launchGateDirty = true;
            measured = false;
            launchGatePassed = false;
            run.metrics.craftCostFunds = 0;
            run.metrics.craftDeltaVMps = 0;
            launchGateMessage = "Rechecking limits after build change…";
            var editor = EditorLogic.fetch;
            if (editor != null && editor.launchBtn != null) editor.launchBtn.interactable = false;
        }
        private void UpdateLaunchGate()
        {
            var editor = EditorLogic.fetch;
            if (editor == null || editor.launchBtn == null) return;
            var deltaVOptions = DeltaVGlobals.DeltaVAppValues;
            if (!PlaneRun && (deltaVOptions == null || deltaVOptions.body == null || deltaVOptions.body.bodyName != "Kerbin"))
            {
                measured = false;
                launchGatePassed = false;
                launchGateDirty = false;
                launchGateMessage = "BLOCKED — set the editor delta-v body to Kerbin for the sea-level cap.";
                editor.launchBtn.interactable = false;
                return;
            }
            var ship = editor.ship;
            bool stockCraftValid = ship != null && ship.parts != null && ship.parts.Count > 0 &&
                HasEditorControlSource(ship) && ship.AreAllPartsConnected();
            if (!stockCraftValid)
            {
                measured = false;
                launchGatePassed = false;
                launchGateDirty = false;
                launchGateMessage = "BLOCKED — add a connected, controllable craft.";
                editor.launchBtn.interactable = false;
                return;
            }
            if (DockRun && !HasRequiredPlayerDockingPort(ship))
            {
                measured = false;
                launchGatePassed = false;
                launchGateDirty = false;
                launchGateMessage = MissingPlayerDockingPort;
                editor.launchBtn.interactable = false;
                return;
            }
            if (PlaneRun)
                foreach (var part in ship.parts)
                {
                    // The stock PAW can refill a mixed tank after the editor ship-modified event.
                    if (PlaneRaceRules.EmptyForbiddenResources(part)) launchGateDirty = true;
                    if (launchGateDirty) PlaneRaceRules.LockRapier(part, false);
                }
            if (!launchGateDirty)
            {
                editor.launchBtn.interactable = launchGatePassed && stockCraftValid;
                return;
            }

            var partProblem = CheckParts(ship.parts) ?? (PlaneRun && !PlaneRaceRules.HasJet(ship.parts) ? "Add a stock jet engine." : null);
            if (partProblem != null)
            {
                measured = false;
                launchGatePassed = false;
                launchGateDirty = false;
                launchGateMessage = "BLOCKED — " + partProblem;
                editor.launchBtn.interactable = false;
                return;
            }

            var dv = ship.vesselDeltaV;
            if (!PlaneRun && (dv == null || !dv.IsReady || dv.SimulationRunning))
            {
                measured = false;
                launchGatePassed = false;
                launchGateMessage = "BLOCKED — waiting for KSP's Kerbin sea-level Δv calculation.";
                editor.launchBtn.interactable = false;
                return;
            }

            try
            {
                float dry, fuel;
                double cost = ship.GetShipCosts(out dry, out fuel);
                if (ShipConstruction.ShipManifest != null)
                    cost += ShipConstruction.ShipManifest.GetCrewInventoryCosts();
                double seaLevel = PlaneRun ? 0 : dv.TotalDeltaVASL;
                if (!Finite(cost) || cost < 0 || (!PlaneRun && (!Finite(seaLevel) || seaLevel <= 0)))
                {
                    measured = false;
                    launchGatePassed = false;
                    launchGateMessage = "BLOCKED — waiting for valid craft cost and Kerbin sea-level Δv.";
                    editor.launchBtn.interactable = false;
                    return;
                }

                run.metrics.craftCostFunds = cost;
                run.metrics.craftDeltaVMps = seaLevel;
                bool overBudget = cost > run.parameters.budgetLimitFunds;
                bool overDeltaV = seaLevel > run.parameters.deltaVLimitMps;
                bool overPartCap = PlaneRun && ship.parts.Count > run.parameters.partLimit;
                if (PlaneRun) ((PlaneRaceMetrics)run.metrics).craftPartCount = ship.parts.Count;
                if (overBudget || overDeltaV || overPartCap)
                {
                    measured = false;
                    launchGatePassed = false;
                    editor.launchBtn.interactable = false;
                    launchGateMessage = overBudget
                        ? "BLOCKED — " + cost.ToString("N0", CultureInfo.InvariantCulture) + " / " + run.parameters.budgetLimitFunds.ToString("N0", CultureInfo.InvariantCulture) + " Funds"
                        : overPartCap ? "BLOCKED — " + ship.parts.Count + " / " + run.parameters.partLimit + " parts"
                        : "BLOCKED — " + seaLevel.ToString("N0", CultureInfo.InvariantCulture) + " / " + run.parameters.deltaVLimitMps.ToString("N0", CultureInfo.InvariantCulture) + " m/s Kerbin sea-level Δv";
                }
                else
                {
                    launchGatePassed = true;
                    editor.launchBtn.interactable = true;
                    launchGateMessage = PlaneRun ? "READY — within the Funds and part caps." : "READY — within budget and Kerbin sea-level Δv caps.";
                }
                launchGateDirty = false;
            }
            catch (Exception exception)
            {
                measured = false;
                launchGatePassed = false;
                launchGateMessage = "BLOCKED — build limit check failed: " + exception.Message;
                editor.launchBtn.interactable = false;
            }
        }
        private static bool HasRequiredPlayerDockingPort(ShipConstruct ship)
        {
            if (ship == null || ship.parts == null) return false;
            // Editor parts do not need flight IDs yet. Inspect only attached
            // construction parts, never cargo inventory or the scenario target.
            foreach (var part in ship.parts)
            {
                if (part == null || part.partInfo == null || !PlayerPortName(part.partInfo.name)) continue;
                foreach (var docking in part.FindModulesImplementing<ModuleDockingNode>())
                    if (docking.nodeType == "size1") return true;
            }
            return false;
        }
        private static bool HasEditorControlSource(ShipConstruct ship)
        {
            if (ship == null || ship.parts == null) return false;
            foreach (var part in ship.parts)
                if (part != null && part.isControlSource != Vessel.ControlLevel.NONE) return true;
            return false;
        }
        private void OnStage(int stage)
        {
            if (!Running || !InRunSave || !HighLogic.LoadedSceneIsFlight) return;
            if (launchRecorded)
            {
                var vessel = FlightGlobals.ActiveVessel;
                if (vessel != null && pendingFlagVessel == null) AddEvidence("stage", vessel, timer.Elapsed.TotalSeconds, Planetarium.GetUniversalTime());
                return;
            }
            staged = true;
            if (!measured && !launchGatePassed) Invalidate("Staging is blocked until the " + RunEditorName + " craft checks pass.");
        }
        private void OnLaunch(EventReport report)
        {
            if (!Running || !InRunSave) return;
            if (launchRecorded) { Invalidate("A second launch is not allowed."); return; }
            launchEventObserved = true;
            // EventReport.origin is a Part (often a launch clamp/stage part), not
            // the authoritative active vessel. Resolve against the craft measured
            // at the Kerbin pad; Update records liftoff when its situation changes.
            var originVessel = report == null || report.origin == null ? null : report.origin.vessel;
            var activeVessel = FlightGlobals.ActiveVessel;
            UnityEngine.Debug.Log("[KSPSR] onLaunch observed: originPart=" + (report == null || report.origin == null ? "<null>" : report.origin.name) +
                ", originVessel=" + (originVessel == null ? "<null>" : originVessel.id.ToString()) +
                ", activeVessel=" + (activeVessel == null ? "<null>" : activeVessel.id.ToString()) +
                ", measuredVessel=" + launchVessel + ", UT=" + Planetarium.GetUniversalTime().ToString("F3", CultureInfo.InvariantCulture));
            // KSP's onLaunch is the authoritative first-stage launch event. The
            // active vessel GUID can be replaced during rollout, so the prior
            // pad measurement is checked against the actual launched craft here.
            if (measured && IsKerbinVessel(activeVessel))
                RecordLaunch(activeVessel, "onLaunch active Kerbin vessel");
        }
        private bool IsKerbinVessel(Vessel vessel)
        {
            return vessel != null && vessel.mainBody != null && vessel.mainBody.bodyName == "Kerbin";
        }
        private bool IsMeasuredKerbinVessel(Vessel vessel)
        {
            return measured && vessel != null && vessel.id == launchVessel && IsKerbinVessel(vessel);
        }
        private EvidenceEvent CaptureEvidence(string type, Vessel vessel, double real, double ut)
        {
            return new EvidenceEvent { sequence = evidence.Count, type = type, realElapsedSeconds = real, universalTime = ut,
                vesselId = vessel == null ? "" : vessel.id.ToString(), body = vessel == null || vessel.mainBody == null ? "Kerbin" : vessel.mainBody.bodyName,
                altitudeM = vessel == null ? 0 : vessel.altitude, surfaceSpeedMps = vessel == null ? 0 : vessel.srfSpeed,
                latitudeDeg = vessel == null ? 0 : vessel.latitude,
                longitudeDeg = vessel == null ? 0 : ((vessel.longitude + 180d) % 360d + 360d) % 360d - 180d };
        }
        private bool AddEvidence(string type, Vessel vessel, double real, double ut)
        { return AddEvidence(CaptureEvidence(type, vessel, real, ut)); }
        private bool AddEvidence(EvidenceEvent sample)
        {
            if (currentAttempt == null) return false;
            string error;
            if (evidence.TryAdd(sample, out error)) return true;
            // Optional transient/stage samples may be unavailable while stock
            // switches vessels/warp. Never fabricate them or lose completion room.
            if (sample.type == "telemetry" || sample.type == "stage") return false;
            Invalidate("Cannot record required attempt evidence: " + error);
            return false;
        }

        private static double CheckpointNow()
        { return (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency; }

        private void TickCheckpoints(bool finishing)
        {
            var session = checkpoints;
            var attempt = currentAttempt;
            if (session == null || !session.Enabled || attempt == null || run == null || run.runId != attempt.runId || session.InFlight) return;
            var now = CheckpointNow();
            if (now < session.NextTry) return;
            if (session.PendingJson == null)
            {
                var sample = evidence.Latest;
                if (sample == null || sample.type == "run-start") return;
                var phase = CheckpointSession.NextPhase(finishing, session.LastPhase, sample.type, now - session.LastSuccess);
                if (phase == null) return;
                if (phase == session.LastPhase && phase != "flying")
                {
                    if (phase != "prepared" || now - session.LastSuccess < 90) return;
                    // Periodic VAB receipts distinguish a builder still playing
                    // from an old open attempt after an interrupted session.
                    sample = CaptureEvidence("vab-ready", null, timer.Elapsed.TotalSeconds, run.parameters.initialUniversalTime);
                }
                else if (phase == "prepared") sample = evidence.First("vab-ready");
                // A delayed acknowledgement can arrive well after launch; use
                // the original launch observation, not a later flight sample.
                if (phase == "launched") sample = evidence.First("launch");
                // Checkpoints have their own capped stream. Sample the current
                // vessel even if the final evidence buffer is already full.
                // A pending flag freezes completion time, so do not sample past it.
                if (phase == "flying" && !finishing && HighLogic.LoadedSceneIsFlight && pendingFlagVessel == null && FlightGlobals.ActiveVessel != null)
                    sample = CaptureEvidence("telemetry", FlightGlobals.ActiveVessel, timer.Elapsed.TotalSeconds, Planetarium.GetUniversalTime());
                if (!session.Prepare(phase, sample)) return;
            }
            session.InFlight = true;
            session.NextTry = now + 30;
            StartCoroutine(SendCheckpoint(session, attempt, run.apiUrl));
        }

        private IEnumerator SendCheckpoint(CheckpointSession session, AttemptIssued attempt, string apiUrl)
        {
            RankedApiClient sender = null;
            try
            {
                bool setupFailed = false;
                try { sender = checkpointClient = new RankedApiClient(apiUrl); }
                catch (Exception) { setupFailed = true; }
                if (setupFailed) yield break;
                ApiReply<CheckpointAck> reply = null;
                yield return sender.SendCheckpoint(attempt.attemptId, session.PendingJson, value => reply = value);
                if (!ReferenceEquals(checkpoints, session) || !ReferenceEquals(currentAttempt, attempt)) yield break;
                if (reply != null && reply.Success && session.Acknowledge(reply.Value, CheckpointNow())) yield break;
                if (reply?.CheckId == "server-error")
                {
                    session.Disable();
                    EndRunForServerError();
                    yield break;
                }
                if (reply != null && reply.StatusCode >= 400 && reply.StatusCode < 500 &&
                    reply.StatusCode != 408 && reply.StatusCode != 429)
                { session.Disable(); yield break; }
                if (reply != null && reply.StatusCode == 429 && reply.RetryAfterSeconds > 30)
                    session.NextTry = CheckpointNow() + Math.Min(reply.RetryAfterSeconds, 300);
                else if (reply != null && reply.TransientFailure && reply.StatusCode != 429)
                    session.NextTry = CheckpointNow() + 5;
            }
            finally
            {
                session.InFlight = false;
                if (sender != null) sender.Dispose();
                if (ReferenceEquals(checkpointClient, sender)) checkpointClient = null;
            }
        }
        private void RecordLaunch(Vessel vessel, string source)
        {
            if (launchRecorded || !measured || !IsKerbinVessel(vessel) || vessel.isEVA) return;
            var partProblem = CheckParts(vessel);
            if (partProblem != null) { Invalidate(partProblem); return; }
            if (vessel.id != launchVessel)
            {
                UnityEngine.Debug.LogWarning("[KSPSR] Vessel GUID changed during KSP rollout; using the measured Kerbin craft and the stock launch event. Previous=" + launchVessel + ", active=" + vessel.id + ".");
                launchVessel = vessel.id;
            }
            if (DockRun)
            {
                if (run.target == null || vessel.id.ToString() == run.target.vesselId) { Invalidate("Player launch origin is not distinct from the approved target."); return; }
                var partIds = new System.Collections.Generic.List<string>();
                foreach (var part in vessel.parts)
                {
                    var id = part.flightID.ToString(CultureInfo.InvariantCulture);
                    if (Contains(run.target.originalPartFlightIds, id)) { Invalidate("Player and target flight IDs overlap."); return; }
                    partIds.Add(id);
                }
                run.playerPartFlightIds = partIds.ToArray();
            }
            launchRecorded = true;
            run.launchRecorded = true;
            run.metrics.launchUniversalTime = Planetarium.GetUniversalTime();
            if (!run.gameClockStarted || run.metrics.launchUniversalTime < run.metrics.gameStartUniversalTime) { Invalidate("In-game clock did not start before launch."); return; }
            if (!AddEvidence("launch", vessel, timer.Elapsed.TotalSeconds, run.metrics.launchUniversalTime)) return;
            AddEvidence("telemetry", vessel, timer.Elapsed.TotalSeconds, run.metrics.launchUniversalTime);
            lastEvidenceSample = timer.Elapsed.TotalSeconds;
            SaveLocal();
            UnityEngine.Debug.Log("[KSPSR] Recorded Kerbin launch from " + source + ": vessel=" + vessel.id + ", UT=" + run.metrics.launchUniversalTime.ToString("F3", CultureInfo.InvariantCulture) + ", onLaunchEvent=" + launchEventObserved + ".");
        }
        private void OnFlagCreated(Vessel flag)
        {
            if (DockRun || !Running || !InRunSave || !launchRecorded || flag == null || pendingFlagVessel != null) return;
            var planter = FlightGlobals.ActiveVessel;
            // CreateFlag fires before the newborn flag's normal physics update.
            // Observe the already initialized planting EVA at this exact event;
            // its initialized UUID serves as the completion vessel identity.
            var site = flag.rootPart == null ? flag.GetComponent<FlagSite>() : flag.rootPart.GetComponent<FlagSite>();
            if (planter == null || planter.mainBody == null || planter.mainBody.bodyName != FlagBody) return;
            if (PlaneRun && (!planeLiftedOff || !planter.Landed || planter.Splashed ||
                PlaneRaceRules.DistanceM(run.parameters.finishTarget, planter.latitude, planter.longitude) > run.parameters.finishTarget.radiusM + 10)) return;
            try
            {
                bool origin = planter.isEVA && planter.rootPart != null && StockCrewAvatar.Recognized(planter.rootPart) &&
                    site != null && flag.orbit != null && flag.orbit.referenceBody == planter.mainBody &&
                    site.placedBy == planter.vesselName &&
                    site.part.missionID == planter.rootPart.missionID && site.part.launchID == planter.rootPart.launchID;
                flagUt = Planetarium.GetUniversalTime();
                flagReal = timer.Elapsed.TotalSeconds;
                flagUtc = UtcNow();
                flagEvidence = FlagPlantEvidence.FromObservedPlanter(CaptureEvidence("completion", planter, flagReal, flagUt), origin, FlagBody);
                pendingFlagVessel = flag; // Stable object identity; newborn UUID may not yet be ready.
                flagPlanterName = planter.rootPart.protoModuleCrew[0].name;
                flagSpawnerName = site.placedBy;
                UnityEngine.Debug.Log("[KSPSR] Captured " + FlagBody + " flag plant from initialized planting EVA at UT=" + flagUt.ToString("R", CultureInfo.InvariantCulture) +
                    "; awaiting the matching stock placement/name callback.");
            }
            catch (Exception exception) { Invalidate("Cannot observe " + FlagBody + " flag plant: " + AttemptClientPolicy.SafeError(exception.Message)); }
        }
        private void OnFlagNamed(FlagSite site)
        {
            if (DockRun || !Running || !InRunSave || site == null || site.vessel == null || site.vessel.mainBody == null || site.vessel.mainBody.bodyName != FlagBody) return;
            if (PlaneRun)
            {
                if (pendingFlagVessel != site.vessel) return;
                if (site.part == null || flagEvidence == null)
                { Invalidate("The Kerbin flag position could not be measured."); return; }
                var body = site.vessel.mainBody;
                var flagPosition = site.part.transform.position;
                double latitude = body.GetLatitude(flagPosition);
                double longitude = NormalizeLongitude(body.GetLongitude(flagPosition));
                if (!Finite(latitude) || !Finite(longitude) ||
                    PlaneRaceRules.DistanceM(run.parameters.finishTarget, latitude, longitude) > run.parameters.finishTarget.radiusM)
                {
                    pendingFlagVessel = null;
                    flagEvidence = null;
                    return;
                }
                var metrics = (PlaneRaceMetrics)run.metrics;
                metrics.flagLatitudeDeg = flagEvidence.latitudeDeg = latitude;
                metrics.flagLongitudeDeg = flagEvidence.longitudeDeg = longitude;
            }
            if (!launchRecorded || !measured || pendingFlagVessel != site.vessel || flagSpawnerName != site.placedBy) { Invalidate(FlagBody + " flag completion has no matching launch/plant measurements."); return; }
            if (!ValidName(flagPlanterName, 64) || !ValidName(site.vessel.vesselName, 128)) { Invalidate("Flag or Kerbal name is empty, too long, or contains control characters."); return; }
            if (!run.gameClockStarted || flagUt < run.metrics.gameStartUniversalTime || flagUt < run.metrics.launchUniversalTime || DateTimeOffset.Parse(flagUtc, CultureInfo.InvariantCulture) < DateTimeOffset.Parse(run.metrics.startedAtUtc, CultureInfo.InvariantCulture))
            { Invalidate("Completion clocks precede the run start."); return; }
            run.metrics.realElapsedSeconds = flagReal;
            run.metrics.inGameElapsedSeconds = run.metrics.editorElapsedSeconds + flagUt - run.metrics.launchUniversalTime;
            run.metrics.completion = new FlagCompletion { body = FlagBody, universalTime = flagUt, recordedAtUtc = flagUtc,
                kerbalName = flagPlanterName, flagName = site.vessel.vesselName };
            if (flagEvidence == null || !AddEvidence(flagEvidence)) return;
            run.frozenMetricsJson = RankedApiClient.MetricsJson(run.metrics);
            run.state = "completed";
            timer.Stop();
            SaveLocal();
            visible = true;
            SavePersonalIfEnabled();
            if (!run.offline) StartCoroutine(Submit());
        }

        private void OnBeforeCouple(GameEvents.FromToAction<Part, Part> action)
        {
            if (!DockRun || !Running || !InRunSave || !launchRecorded) return;
            dockCandidate = null;
            if (action.from == null || action.to == null || action.from.vessel == null || action.to.vessel == null ||
                action.from.vessel == action.to.vessel) return;
            var fromId = action.from.flightID.ToString(CultureInfo.InvariantCulture);
            var toId = action.to.flightID.ToString(CultureInfo.InvariantCulture);
            Part player;
            Part target;
            if (run.target != null && Contains(run.target.originalPortFlightIds, fromId) && Contains(run.playerPartFlightIds, toId))
            { target = action.from; player = action.to; }
            else if (run.target != null && Contains(run.target.originalPortFlightIds, toId) && Contains(run.playerPartFlightIds, fromId))
            { target = action.to; player = action.from; }
            else return;
            if (!PlayerPort(player) || !TargetPort(target)) return;
            if (!IsKerbinVessel(player.vessel) || !IsKerbinVessel(target.vessel) || target.vessel.id.ToString() != run.target.vesselId ||
                player.vessel.id == target.vessel.id || !TargetIntact(target.vessel))
            { Invalidate("Docking target identity/topology no longer matches the approved original snapshot."); return; }
            // onPartCouple runs before Part.Couple changes either live vessel.
            // Only the later stock onDockingComplete can finish this candidate.
            // It must not rerun TargetIntact: legitimate stock coupling reroots
            // and merges this already validated topology before that event.
            dockCandidate = new DockCandidate { playerPort = player, targetPort = target,
                playerVesselId = player.vessel.id.ToString(), targetVesselId = target.vessel.id.ToString() };
        }
        private bool TargetIntact(Vessel vessel)
        {
            var template = DockTargetRegistry.Match(run.parameters);
            if (run.target == null || template == null || run.target.templateId != template.Id ||
                run.target.templateSha256 != template.SourceSha256 || !DockingTargetSetup.ManifestMatches(run.parameters, run.target, run.saveFolder) ||
                string.IsNullOrEmpty(run.target.snapshotSha256) || run.target.templatePath != template.SourcePath || run.target.templateName != template.Name ||
                run.target.compatiblePortCount != template.CompatiblePortCount || !DockTargetRegistry.Same(run.target.dockingPartNames, template.DockingPartNames) ||
                run.target.originalPortFlightIds == null || run.target.originalPortFlightIds.Length != template.CompatiblePortCount ||
                run.target.originalPartFlightIds == null || run.target.topology == null ||
                run.target.topology.Length != run.target.originalPartFlightIds.Length ||
                vessel.parts.Count != run.target.originalPartFlightIds.Length || vessel.GetCrewCount() != 0) return false;
            foreach (var part in vessel.parts)
            {
                var id = part.flightID.ToString(CultureInfo.InvariantCulture);
                if (!Contains(run.target.originalPartFlightIds, id)) return false;
                DockTargetPartTopology expected = null;
                foreach (var record in run.target.topology)
                    if (record != null && record.flightId == id) { expected = record; break; }
                if (expected == null || part.partInfo == null || part.partInfo.name != expected.partName ||
                    (part.parent == null ? "" : part.parent.flightID.ToString(CultureInfo.InvariantCulture)) != expected.parentFlightId ||
                    (int)part.attachMode != expected.attachMode || expected.attachments == null || part.attachNodes == null ||
                    part.attachNodes.Count != expected.attachments.Length) return false;
                var position = KSPUtil.ParseVector3d(expected.position);
                var rotation = KSPUtil.ParseQuaternion(expected.rotation);
                // orgPos/orgRot are the saved pristine root-relative transforms,
                // not physics-flexed world transforms or the vessel's orbit pose.
                if (!Finite(part.orgPos.x) || !Finite(part.orgPos.y) || !Finite(part.orgPos.z) ||
                    !Finite(part.orgRot.x) || !Finite(part.orgRot.y) || !Finite(part.orgRot.z) || !Finite(part.orgRot.w) ||
                    Math.Abs(part.orgPos.x - position.x) > 0.001 || Math.Abs(part.orgPos.y - position.y) > 0.001 ||
                    Math.Abs(part.orgPos.z - position.z) > 0.001 || Quaternion.Angle(part.orgRot, rotation) > 0.01f) return false;
                if (expected.surfaceAttachment == null)
                { if (part.srfAttachNode != null && part.srfAttachNode.attachedPart != null) return false; }
                else if (!AttachmentMatches(part.srfAttachNode, expected.surfaceAttachment)) return false;
                foreach (var attachment in expected.attachments)
                {
                    int matches = 0;
                    foreach (var node in part.attachNodes)
                        if (AttachmentMatches(node, attachment)) matches++;
                    if (matches != 1) return false;
                }
            }
            return true;
        }
        private static bool AttachmentMatches(AttachNode node, DockTargetAttachment expected)
        {
            return node != null && DockTargetAttachmentCodec.Matches(node.id,
                node.attachedPart == null ? "" : node.attachedPart.flightID.ToString(CultureInfo.InvariantCulture), node.srfAttachMeshName, expected);
        }
        private void OnDockingComplete(GameEvents.FromToAction<Part, Part> action)
        {
            if (!DockRun || !Running || !InRunSave || !launchRecorded || !measured || dockCandidate == null) return;
            var candidate = dockCandidate;
            dockCandidate = null;
            if (!((action.from == candidate.playerPort && action.to == candidate.targetPort) ||
                (action.to == candidate.playerPort && action.from == candidate.targetPort))) return;
            var player = candidate.playerPort;
            var target = candidate.targetPort;
            if (player == null || target == null || player.vessel == null || player.vessel != target.vessel || !IsKerbinVessel(player.vessel) ||
                !PlayerPort(player) || !TargetPort(target) || candidate.playerVesselId == candidate.targetVesselId)
            { Invalidate("Stock docking event did not confirm a merged Kerbin vessel from distinct approved origins."); return; }
            var playerNode = player.FindModuleImplementing<ModuleDockingNode>();
            var targetNode = target.FindModuleImplementing<ModuleDockingNode>();
            if (playerNode.otherNode != targetNode || targetNode.otherNode != playerNode ||
                playerNode.dockedPartUId != target.flightID || targetNode.dockedPartUId != player.flightID)
            { Invalidate("Docking completion did not confirm the reciprocal standard port connection."); return; }
            var ut = Planetarium.GetUniversalTime();
            var utc = UtcNow();
            if (!run.gameClockStarted || !Finite(ut) || ut < run.metrics.launchUniversalTime ||
                DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture) < DateTimeOffset.Parse(run.metrics.startedAtUtc, CultureInfo.InvariantCulture))
            { Invalidate("Docking completion clocks precede launch/run start."); return; }
            run.metrics.realElapsedSeconds = timer.Elapsed.TotalSeconds;
            run.metrics.inGameElapsedSeconds = run.metrics.editorElapsedSeconds + ut - run.metrics.launchUniversalTime;
            run.firstDockMetrics = new FirstDockMetrics
            {
                seed = run.parameters.seed, setup = run.parameters, craftCostFunds = run.metrics.craftCostFunds,
                craftDeltaVMps = run.metrics.craftDeltaVMps, inGameElapsedSeconds = run.metrics.inGameElapsedSeconds,
                realElapsedSeconds = run.metrics.realElapsedSeconds, startedAtUtc = run.metrics.startedAtUtc,
                gameStartUniversalTime = run.metrics.gameStartUniversalTime, editorElapsedSeconds = run.metrics.editorElapsedSeconds,
                launchUniversalTime = run.metrics.launchUniversalTime,
                completion = new DockCompletion { universalTime = ut, recordedAtUtc = utc,
                    playerVesselIdBeforeDock = candidate.playerVesselId, targetVesselIdBeforeDock = candidate.targetVesselId,
                    dockedVesselId = player.vessel.id.ToString(), playerPortFlightId = player.flightID.ToString(CultureInfo.InvariantCulture),
                    targetPortFlightId = target.flightID.ToString(CultureInfo.InvariantCulture), playerDockingPartName = player.partInfo.name,
                    targetDockingPartName = target.partInfo.name, dockingNodeType = "size1" }
            };
            if (!AddEvidence("completion", player.vessel, run.metrics.realElapsedSeconds, ut)) return;
            run.frozenMetricsJson = RankedApiClient.MetricsJson(run.firstDockMetrics);
            run.state = "completed";
            ReleaseDockTargetProtection();
            timer.Stop();
            SaveLocal();
            visible = true;
            SavePersonalIfEnabled();
            if (!run.offline) StartCoroutine(Submit());
        }
        private static bool Contains(string[] ids, string id) { return ids != null && Array.IndexOf(ids, id) >= 0; }
        private static bool PlayerPortName(string name) { return name == "dockingPort2" || name == "dockingPort1"; }
        private static bool PlayerPort(Part part)
        {
            if (part == null || part.partInfo == null || !PlayerPortName(part.partInfo.name) || part.flightID == 0) return false;
            var node = part.FindModuleImplementing<ModuleDockingNode>();
            return node != null && node.nodeType == "size1";
        }

        private bool TargetPort(Part part)
        {
            var template = DockTargetRegistry.Match(run.parameters);
            if (part == null || part.partInfo == null || part.flightID == 0 || run.target == null ||
                !Contains(run.target.originalPortFlightIds, part.flightID.ToString(CultureInfo.InvariantCulture)) ||
                !DockTargetRegistry.TargetPart(template, part.partInfo.name)) return false;
            var docking = part.FindModuleImplementing<ModuleDockingNode>();
            return docking != null && docking.nodeType == "size1";
        }

        private string CheckParts(Vessel vessel)
        {
            return vessel == null ? null : CheckParts(vessel.parts, true);
        }
        private string CheckParts(System.Collections.Generic.IList<Part> parts, bool runtime = false)
        {
            foreach (var part in parts)
            {
                if (part == null) return "Unknown null craft part.";
                bool avatar = runtime && StockCrewAvatar.Recognized(part);
                if (avatar && loggedCrewAvatars.Add(part.flightID))
                {
                    string diagnostic;
                    StockCrewAvatar.Recognized(part, out diagnostic);
                    UnityEngine.Debug.Log("[KSPSR] Crew avatar accepted: " + diagnostic);
                }
                if (!avatar && (part.FindModuleImplementing<KerbalEVA>() != null || (part.partInfo != null && CrewAvatarPolicy.KnownName(part.partInfo.name))))
                {
                    string diagnostic;
                    StockCrewAvatar.Recognized(part, out diagnostic);
                    UnityEngine.Debug.LogWarning("[KSPSR] Crew avatar rejected: " + diagnostic);
                    return "Unrecognized crew avatar or EVA part in a construction craft: " + (part.partInfo == null ? part.name : part.partInfo.name);
                }
                if (!avatar && !BasePart(part.partInfo)) return "DLC/non-base-game or unknown part: " + (part.partInfo == null ? part.name : part.partInfo.name);
                if (!avatar && PlaneRun)
                {
                    if (runtime) PlaneRaceRules.LockRapier(part, true);
                    var hardwareProblem = PlaneRaceRules.CheckHardware(part, runtime);
                    if (hardwareProblem != null) return hardwareProblem;
                }
                foreach (var inventory in part.FindModulesImplementing<ModuleInventoryPart>())
                { var problem = CheckInventory(inventory); if (problem != null) return problem; }
            }
            return null;
        }
        private string CheckInventory(ModuleInventoryPart inventory)
        {
            if (inventory == null) return null;
            foreach (var stored in inventory.storedParts.Values)
            {
                if (stored == null || stored.quantity <= 0) continue;
                var available = PartLoader.getPartInfoByName(stored.partName);
                if (CrewAvatarPolicy.KnownName(stored.partName) || !BasePart(available))
                    return "DLC/non-base-game or unknown inventory part: " + stored.partName;
                if (PlaneRun && !PlaneRaceRules.Allows(available))
                    return "Inventory part is unavailable in the plane race: " + stored.partName;
                if (PlaneRun && (available.partPrefab.Resources.Contains("MonoPropellant") || available.partPrefab.Resources.Contains("Oxidizer")))
                    return "Parts designed to hold oxidizer or monopropellant cannot be carried as cargo.";
            }
            return null;
        }
        private static bool BasePart(AvailablePart part)
        {
            return part != null && part.partUrl != null && part.partUrl.Replace('\\', '/').StartsWith("Squad/", StringComparison.Ordinal);
        }
        private void OnLoaded(ConfigNode node)
        {
            if (settingUp || !Running || !InRunSave) return;
            if (!launchRecorded && expectedPrelaunchSpaceCenterLoad && HighLogic.LoadedScene == GameScenes.SPACECENTER)
            {
                expectedPrelaunchSpaceCenterLoad = false;
                UnityEngine.Debug.Log("[KSPSR] Allowed owned grounded prelaunch return/recovery Space Center load; clocks and attempt retained.");
                return;
            }
            if (!launchRecorded && expectedPrelaunchEditorLoad && HighLogic.LoadedSceneIsEditor &&
                EditorDriver.StartupBehaviour == EditorDriver.StartupBehaviours.LOAD_FROM_CACHE && OwnBuildCacheValid())
            {
                expectedPrelaunchEditorLoad = false;
                prelaunchReturnAvailable = false;
                UnityEngine.Debug.Log("[KSPSR] Allowed original player-build cache return to VAB; no new lifecycle evidence or seeded-time reset.");
                return;
            }
            // EditorDriver also loads persistent.sfs once on initial entry. This
            // was masked by the linked-data-directory failure in the crash log.
            if (expectedInitialEditorLoad && !launchRecorded && HighLogic.LoadedSceneIsEditor &&
                EditorDriver.StartupBehaviour == EditorDriver.StartupBehaviours.START_CLEAN)
            {
                expectedInitialEditorLoad = false;
                UnityEngine.Debug.Log("[KSPSR] Allowed initial blank-editor persistent load.");
                return;
            }
            // Stock rollout loads persistent.sfs once inside FlightDriver. It is
            // the expected fresh editor-to-pad transition, not a pilot reload.
            if (expectedInitialFlightLoad && !launchRecorded && HighLogic.LoadedSceneIsFlight &&
                FlightDriver.StartupBehaviour == FlightDriver.StartupBehaviours.NEW_FROM_FILE && FlightDriver.StateFileToLoad == "persistent")
            {
                expectedInitialFlightLoad = false;
                UnityEngine.Debug.Log("[KSPSR] Allowed initial editor-to-pad persistent load.");
                return;
            }
            Invalidate("Save reload detected. Start a new run.");
        }
        private void OnRevert(FlightState state) { if (Running && InRunSave) Invalidate("Revert detected. Start a new run."); }
        private void OnCraftLoaded(ShipConstruct ship, KSP.UI.Screens.CraftBrowserDialog.LoadType type)
        {
            if (!Running || !InRunSave) return;
            UnityEngine.Debug.LogWarning("[KSPSR] Craft load: type=" + type + ", craft=" + (ship == null ? "<null>" : ship.shipName) + ", scene=" + HighLogic.LoadedScene + ", startup=" + EditorDriver.StartupBehaviour);
            Invalidate("Loading or merging a prebuilt craft is not allowed.");
        }
        private void OnSceneRequested(GameScenes scene)
        {
            if (scene == GameScenes.MAINMENU) CancelSubmission("Submission stopped after leaving the run. Manual retry is available in this session.");
            SetEditorLock(false);
            if (preparingTarget && InRunSave)
            {
                var expected = targetSetupPhase == TargetSetupPhase.SpaceCenter ? GameScenes.SPACECENTER :
                    targetSetupPhase == TargetSetupPhase.Flight ? GameScenes.FLIGHT :
                    GameScenes.EDITOR;
                if (scene != expected)
                {
                    unexpectedSetupScene = "Stock target setup unexpectedly requested " + HighLogic.LoadedScene + " → " + scene +
                        " during " + targetSetupPhase + ". See KSP.log for the stock launch error.";
                    UnityEngine.Debug.LogError("[KSPSR] " + unexpectedSetupScene);
                }
                return; // Update performs cleanup after stock's scene event returns.
            }
            if (!Running || !InRunSave || settingUp) return;
            UnityEngine.Debug.Log("[KSPSR] Run scene request: " + HighLogic.LoadedScene + " -> " + scene + ", launched=" + launchRecorded);
            if (!launchRecorded && scene == GameScenes.FLIGHT && HighLogic.LoadedSceneIsEditor)
            {
                var editor = EditorLogic.fetch;
                if (editor == null || editor.ship == null || editor.ship.parts.Count == 0)
                { Invalidate("Player build is unavailable at rollout."); return; }
                if (PlaneRun)
                {
                    launchGateDirty = true;
                    UpdateLaunchGate();
                    var partProblem = CheckParts(editor.ship.parts);
                    if (!launchGatePassed || partProblem != null)
                    { Invalidate(partProblem ?? "The SPH build did not pass runway launch checks."); return; }
                }
                ownBuildCache = editor.ship.SaveShip().CreateCopy();
                ownBuildCacheHash = DockingTargetSetup.HashSnapshot(ownBuildCache);
                prelaunchReturnAvailable = expectedPrelaunchSpaceCenterLoad = expectedPrelaunchEditorLoad = false;
                expectedInitialFlightLoad = true;
            }
            else if (!launchRecorded && HighLogic.LoadedSceneIsFlight && scene == GameScenes.SPACECENTER && CanReturnPrelaunch())
            {
                expectedPrelaunchSpaceCenterLoad = true;
                prelaunchReturnAvailable = true;
                expectedInitialFlightLoad = false;
                measured = launchGatePassed = staged = false;
                launchGateDirty = true;
                launchVessel = Guid.Empty;
                run.metrics.craftCostFunds = run.metrics.craftDeltaVMps = 0;
                UnityEngine.Debug.Log("[KSPSR] Armed one grounded prelaunch Space Center return; original player build retained in memory.");
            }
            else if (!launchRecorded && prelaunchReturnAvailable && HighLogic.LoadedScene == GameScenes.SPACECENTER && scene == GameScenes.EDITOR && EditorDriver.editorFacility == RunEditor)
            {
                if (!OwnBuildCacheValid()) { Invalidate("Original player-build cache is unavailable or changed."); return; }
                ShipConstruction.ShipConfig = ownBuildCache.CreateCopy();
                EditorDriver.StartupBehaviour = EditorDriver.StartupBehaviours.LOAD_FROM_CACHE;
                expectedPrelaunchEditorLoad = true;
                measured = launchGatePassed = staged = false;
                launchGateDirty = true;
            }
            if (scene == GameScenes.MAINMENU || (launchRecorded && scene != GameScenes.FLIGHT))
                Invalidate("Run left flight after launch or left active play. Returning via another scene reloads the mission.");
        }
        private bool OwnBuildCacheValid()
        {
            return ownBuildCache != null && !string.IsNullOrEmpty(ownBuildCacheHash) && DockingTargetSetup.HashSnapshot(ownBuildCache) == ownBuildCacheHash;
        }
        private bool CanReturnPrelaunch()
        {
            var vessel = FlightGlobals.ActiveVessel;
            return vessel != null && PrelaunchReturnPolicy.Allowed(launchRecorded, launchEventObserved, OwnBuildCacheValid(),
                IsKerbinVessel(vessel), vessel.isEVA,
                vessel.situation == Vessel.Situations.PRELAUNCH || vessel.situation == Vessel.Situations.LANDED, vessel.srfSpeed);
        }
        private void Invalidate(string reason)
        {
            if (!Running) return;
            ReleaseDockTargetProtection();
            run.state = "invalid";
            run.invalidReason = reason;
            run.metrics.realElapsedSeconds = timer.Elapsed.TotalSeconds;
            if (run.gameClockStarted)
            {
                var ut = Planetarium.GetUniversalTime();
                run.metrics.inGameElapsedSeconds = run.metrics.editorElapsedSeconds;
                if (launchRecorded && Finite(ut) && ut >= run.metrics.launchUniversalTime)
                    run.metrics.inGameElapsedSeconds += ut - run.metrics.launchUniversalTime;
            }
            timer.Stop();
            visible = true;
            SaveLocal();
            // A solo attempt cannot be finished after invalidation. Release its
            // server slot now, even if the player later closes KSP from the editor.
            if (!run.offline && !matchRun && !run.serverAccepted)
                QueueDiscard(currentAttempt, run.apiUrl);
            UnityEngine.Debug.LogWarning("[KSPSR] Invalid run: " + reason);
        }

        private bool SubmissionActive(SubmissionRetrySession session, LocalRun submitted)
        {
            return session.Active(run, ReferenceEquals(run, submitted) && submitted.state == "completed" && !submitted.retained &&
                InRunSave && !discardAfterScene && HighLogic.CurrentGame != null && HighLogic.LoadedScene != GameScenes.MAINMENU);
        }
        private void EndRunForServerError()
        {
            if (run == null || run.serverAccepted) return;
            const string reason = "Server error. The server was unavailable for more than 60 seconds.";
            if (matchRun)
            {
                FinishMatchRound(reason + " No win or loss.");
                return;
            }
            CancelSubmission(reason);
            if (Running) Invalidate(reason);
            run.invalidReason = reason;
            run.submission = "The server discarded this attempt.";
            run.state = "server-error";
            timer.Stop();
            visible = true;
            SaveLocal();
        }
        private void CancelSubmission(string reason)
        {
            if (submissionSession == null) return;
            submissionSession.Cancel();
            submissionSession = null;
            if (client != null) { client.Dispose(); client = null; }
            busy = false;
            if (run != null && run.state == "completed")
            {
                run.submission = reason;
                SaveLocal();
            }
        }
        private IEnumerator Submit()
        {
            if (run == null || run.offline || run.state != "completed" || run.retained || !InRunSave || string.IsNullOrEmpty(run.frozenMetricsJson) || busy) yield break;
            if (!string.IsNullOrEmpty(run.attemptId) && (currentAttempt == null || currentAttempt.runId != run.runId || string.IsNullOrEmpty(evidence.FrozenJson)))
            {
                run.submission = "Attempt evidence is unavailable after restarting KSP; this run cannot be submitted as an evidence-backed attempt.";
                SaveLocal();
                yield break;
            }
            var submitted = run;
            var session = new SubmissionRetrySession(submitted);
            submissionSession = session;
            busy = true; // Own the whole request/backoff cycle; manual retry cannot overlap.
            RankedApiClient submissionClient = null;
            try
            {
                // Do not close the server attempt while its checkpoint prefix is
                // still pending. A later identical retry can then repair an outage.
                var checkpointWait = Stopwatch.StartNew();
                var checkpointsRequired = currentAttempt != null && currentAttempt.checkpointing != null && currentAttempt.checkpointing.enabled;
                if (checkpointsRequired) submitted.submission = "Sending final checkpoints before the run report…";
                while (checkpointsRequired && SubmissionActive(session, submitted) && checkpointWait.Elapsed.TotalSeconds < 90)
                {
                    TickCheckpoints(true);
                    if (checkpoints == null || !checkpoints.Enabled || checkpoints.LastPhase == "completed") break;
                    yield return null;
                }
                if (!SubmissionActive(session, submitted)) yield break;
                if (checkpointClient != null) { checkpointClient.Dispose(); checkpointClient = null; }
                if (checkpointsRequired && (checkpoints == null || !checkpoints.Enabled || checkpoints.LastPhase != "completed"))
                {
                    submitted.submission = checkpoints == null || !checkpoints.Enabled
                        ? "The checkpoint session was rejected or is unavailable. The run report was not submitted; see the KSP log for the server response."
                        : "Final checkpoints were not acknowledged. Run report has not been submitted; reconnect and use Submit / retry.";
                    yield break;
                }
                string setupError = null;
                try
                {
                    if (frozenSubmission == null || frozenSubmissionRunId != submitted.runId)
                    {
                        var metadata = new RunMetadata { runId = submitted.runId, challengeId = submitted.parameters.challengeId,
                            challengeVersion = submitted.parameters.challengeVersion, participantLabel = submitted.participantLabel, clientVersion = ClientVersion };
                        bool authorized = currentAttempt != null && currentAttempt.runId == submitted.runId;
                        frozenSubmission = SubmissionPayload.Create(authorized ? currentAttempt.attemptId : null, authorized ? currentAttempt.credential : null,
                            metadata, submitted.frozenMetricsJson, authorized ? evidence.FrozenJson : null);
                        frozenSubmissionRunId = submitted.runId;
                    }
                    if (client != null) client.Dispose();
                    submissionClient = client = new RankedApiClient(submitted.apiUrl);
                }
                catch (Exception exception) { setupError = AttemptClientPolicy.SafeError("Submission could not start: " + exception.Message); }
                if (setupError != null) { submitted.submission = setupError + " Manual retry is available."; yield break; }
                var payload = frozenSubmission;
                int retries = 0;
                while (SubmissionActive(session, submitted))
                {
                    submitted.submission = "Submitting run for server checks (request " + (retries + 1) + "/4)…";
                    SaveLocal();
                    ApiReply<RunRecord> response = null;
                    yield return submissionClient.SubmitPrepared(payload, reply => response = reply);
                    if (!SubmissionActive(session, submitted)) yield break;
                    if (response != null && response.Success)
                    {
                        if (response.Value.runId != submitted.runId)
                        { submitted.submission = "API returned a different run identity. Automatic retry stopped; manual retry is available."; yield break; }
                        RecordAcceptedFinish(response.Value);
                        var decision = response.Value.serverDecision;
                        if (decision == null)
                        {
                            submitted.submission = "Submitted. Loading the server's final checks…";
                            ApiReply<RunValidation> validation = null;
                            yield return submissionClient.RunValidation(submitted.runId, value => validation = value);
                            if (!SubmissionActive(session, submitted)) yield break;
                            decision = validation != null && validation.Success && validation.Value.runId == submitted.runId && validation.Value.attemptAssessment != null
                                ? validation.Value.attemptAssessment.serverDecision : null;
                        }
                        submitted.submission = response.Value.localOnly ? "OFFICIAL — server checked. This finish was outside your top three."
                            : decision == null ? "Submitted; final server checks are unavailable. Check the website for details."
                            : decision.status == "checked" && response.Value.official ? "OFFICIAL — account, rules and live checkpoints passed server checks. Client physics remain unverified."
                            : decision.status == "checked" ? "Server checks passed, but this response is not designated official."
                            : decision.status == "review" ? "SERVER CHECKS NEED REVIEW — " + decision.reason
                            : decision.status == "incomplete" ? "SERVER CHECKS INCOMPLETE — " + decision.reason
                            : "Submitted — " + decision.status + ": " + decision.reason;
                        yield break;
                    }
                    var error = response == null ? "Submission interrupted." : response.Error;
                    if (response?.CheckId == "server-error") { EndRunForServerError(); yield break; }
                    if (response != null && response.StatusCode == 422 && !response.OfficialRetryable)
                    {
                        submitted.submission = error + " This result is not official and cannot be retried; start a new attempt.";
                        yield break;
                    }
                    double delay = SubmissionRetryPolicy.Delay(retries, response != null && response.TransientFailure,
                        response == null ? 0 : response.RetryAfterSeconds);
                    if (delay < 0)
                    {
                        submitted.submission = error + " Automatic retry stopped. Manual retry keeps the same authorization and frozen report/evidence.";
                        yield break;
                    }
                    submitted.submission = error + " Automatic retry " + (retries + 1) + "/3 in " + delay.ToString("F0", CultureInfo.InvariantCulture) +
                        " seconds using the same authorization. You may retain/discard or restart to cancel.";
                    SaveLocal();
                    var wait = Stopwatch.StartNew();
                    while (wait.Elapsed.TotalSeconds < delay)
                    {
                        if (!SubmissionActive(session, submitted)) yield break;
                        yield return null;
                    }
                    retries++;
                }
            }
            finally
            {
                if (submissionClient != null) submissionClient.Dispose();
                if (ReferenceEquals(client, submissionClient)) client = null;
                if (ReferenceEquals(submissionSession, session))
                {
                    submissionSession = null;
                    busy = false;
                    if (ReferenceEquals(run, submitted)) SaveLocal();
                }
            }
        }
        private static string SavePath(string folder) { return Path.Combine(KSPUtil.ApplicationRootPath, "saves", folder); }
        private static bool OwnFolder(string folder)
        {
            Guid id;
            var prefix = FolderPrefix(folder);
            return prefix != null && Guid.TryParseExact(folder.Substring(prefix.Length), "D", out id);
        }
        private static string FolderPrefix(string folder)
        {
            if (folder != null && folder.StartsWith(Prefix, StringComparison.Ordinal)) return Prefix;
            if (folder != null && folder.StartsWith(DockPrefix, StringComparison.Ordinal)) return DockPrefix;
            return null;
        }
        private void SaveLocal()
        {
            if (run == null || !OwnFolder(run.saveFolder) || !Directory.Exists(SavePath(run.saveFolder))) return;
            try
            {
                // Only our freshly allocated GUID folder; never delete any save or craft.
                File.WriteAllText(Path.Combine(SavePath(run.saveFolder), Marker), WireJson.ToJson(run, true));
                diskError = "";
            }
            catch (Exception exception)
            {
                diskError = "Local run report could not be saved: " + exception.Message;
                if (Running) { run.state = "invalid"; run.invalidReason = diskError; timer.Stop(); }
                UnityEngine.Debug.LogError("[KSPSR] " + diskError);
            }
        }
        private void DetectSavedRun()
        {
            var folder = HighLogic.SaveFolder;
            if (folder == ignoredFolder || !OwnFolder(folder)) return;
            var path = Path.Combine(SavePath(folder), Marker);
            if (!File.Exists(path)) return;
            try
            {
                var saved = WireJson.FromJson<LocalRun>(File.ReadAllText(path));
                if (saved == null || saved.saveFolder != folder || saved.parameters == null || saved.metrics == null) throw new IOException("Invalid run marker.");
                if (saved.retained) { ignoredFolder = folder; return; }
                run = saved;
                launchRecorded = saved.launchRecorded;
                if (Running)
                {
                    run.state = "invalid";
                    run.invalidReason = "Run reopened/reloaded or game restarted; monotonic timing cannot resume. Start a new run.";
                    SaveLocal();
                }
                visible = true;
            }
            catch (Exception exception) { diskError = "Cannot read challenge marker: " + exception.Message; ignoredFolder = folder; }
        }
        private string RestartSoloRun()
        {
            if (run == null || run.retained || !InRunSave) return "No active challenge attempt can be restarted right now.";
            if (!run.offline && !run.serverAccepted && run.state != "match-ended") QueueDiscard(currentAttempt, run.apiUrl);
            CancelSubmission("Submission stopped for a fresh attempt.");
            restartParameters = run.parameters;
            restartApiUrl = run.apiUrl;
            restartParticipant = run.participantLabel;
            restartOffline = run.offline;
            restartAfterDiscard = true;
            run.state = "discarding";
            run.invalidReason = run.offline ? "Pilot requested a practice restart on the same seed." : "Pilot requested a new official attempt.";
            timer.Stop();
            SaveLocal();
            discardAfterScene = true;
            discardCleanupScheduled = false;
            HighLogic.LoadScene(GameScenes.MAINMENU);
            return null;
        }

        private IEnumerator ResetSoloAttempt()
        {
            if (busy || matchRun || run == null || !InRunSave || HasCompletion) yield break;
            if (!run.offline)
            {
                if (currentAttempt == null || currentAccount == null) yield break;
                var installError = OfficialInstallError();
                if (installError != null) { diskError = installError; yield break; }
            }
            if (!soloResetPending) soloStateBeforeReset = run.state;
            soloResetPending = true;
            busy = true;
            InputLockManager.SetControlLock(ControlTypes.All, MatchResetLock);
            run.state = "resetting";
            SaveLocal();
            try
            {
                AttemptIssued next;
                if (run.offline)
                {
                    soloElapsedOffset += timer.Elapsed.TotalSeconds;
                    next = new AttemptIssued { runId = Guid.NewGuid().ToString(), parameters = run.parameters };
                }
                else
                {
                    ApiReply<AttemptIssued> reply = null;
                    using (var issuer = new RankedApiClient(run.apiUrl, currentAccountToken))
                        yield return issuer.ResetSoloAttempt(currentAttempt.attemptId, ClientVersion, value => reply = value);
                    if (reply == null || !reply.Success)
                    {
                        if (reply != null && reply.StatusCode >= 400 && reply.StatusCode < 500 && !reply.TransientFailure)
                        {
                            run.state = soloStateBeforeReset;
                            soloResetPending = false;
                            InputLockManager.RemoveControlLock(MatchResetLock);
                            SaveLocal();
                        }
                        diskError = reply?.Error ?? "Reset not confirmed. Retry while connected.";
                        yield break;
                    }
                    next = reply.Value;
                    try { RememberSoloAttempt(next, run.apiUrl); }
                    catch (Exception error)
                    {
                        QueueDiscard(next, run.apiUrl);
                        diskError = "Could not save the reset attempt recovery record: " + error.GetType().Name;
                        yield break;
                    }
                    DateTimeOffset root, issued;
                    if (!AttemptClientPolicy.SameOnlineAccount(next, currentAccount) || !string.IsNullOrEmpty(next.matchId) ||
                        !AttemptClientPolicy.SameParameters(run.parameters, next.parameters) || currentAttempt.rulesSha256 != next.rulesSha256 ||
                        next.attemptId == currentAttempt.attemptId || next.attemptGeneration != currentAttempt.attemptGeneration + 1 ||
                        !DateTimeOffset.TryParse(next.startAtUtc, out root) || !DateTimeOffset.TryParse(next.issuedAtUtc, out issued) || issued < root)
                    {
                        diskError = "Reset response did not match this Solo run. Retry the reset.";
                        yield break;
                    }
                    ForgetSoloAttempt(currentAttempt.attemptId);
                    soloElapsedOffset = Math.Max(RealElapsed(), (issued - root).TotalSeconds);
                }
                soloResetTimer = Stopwatch.StartNew();
                pendingSoloReset = next;
                run.state = "discarding";
                SaveLocal();
                discardAfterScene = true;
                discardCleanupScheduled = false;
                HighLogic.LoadScene(GameScenes.MAINMENU);
            }
            finally { busy = false; }
        }

        private IEnumerator ResetMatchAttempt()
        {
            if (busy || !matchRun || run == null || currentAttempt == null || currentAccount == null) yield break;
            var installError = OfficialInstallError();
            if (installError != null) { diskError = installError; yield break; }
            busy = true;
            matchResetPending = true;
            confirmForfeit = false;
            InputLockManager.SetControlLock(ControlTypes.All, MatchResetLock);
            run.state = "resetting";
            timer.Stop();
            SaveLocal();
            RankedApiClient issuer = null;
            try
            {
                issuer = new RankedApiClient(run.apiUrl, currentAccountToken);
                ApiReply<AttemptIssued> reply = null;
                yield return issuer.ResetMatchAttempt(currentAttempt.matchId, currentAttempt.attemptId, ClientVersion, value => reply = value);
                if (!matchResetPending || run == null || run.state == "match-ended") yield break;
                if (reply == null || !reply.Success)
                {
                    diskError = reply == null ? "Reset not confirmed. Retry while connected." : "Reset not confirmed: " + reply.Error;
                    yield break;
                }
                var next = reply.Value;
                if (next == null || next.mode != "match" || next.matchId != currentAttempt.matchId || next.account == null ||
                    next.account.userId != currentAccount.userId || next.account.username != currentAccount.username ||
                    !AttemptClientPolicy.SameParameters(run.parameters, next.parameters) || next.attemptId == currentAttempt.attemptId ||
                    next.attemptGeneration != currentAttempt.attemptGeneration + 1)
                { diskError = "Reset response did not match this race. Retry or forfeit."; yield break; }
                pendingMatchRestart = next;
                diskError = "";
                CancelSubmission("Match attempt reset.");
                run.state = "discarding";
                SaveLocal();
                discardAfterScene = true;
                discardCleanupScheduled = false;
                HighLogic.LoadScene(GameScenes.MAINMENU);
            }
            finally { if (issuer != null) issuer.Dispose(); busy = false; }
        }

        private void RecordAcceptedFinish(RunRecord result)
        {
            run.serverAccepted = true;
            if (!matchRun && !string.IsNullOrEmpty(run.attemptId)) ForgetSoloAttempt(run.attemptId);
            if (!matchRun && result.rankedRealElapsedSeconds.HasValue)
                soloElapsedOffset = Math.Max(0, result.rankedRealElapsedSeconds.Value - run.metrics.realElapsedSeconds);
            run.serverOfficial = result.official;
            run.serverLocalOnly = result.localOnly;
            if (run.personalSaved) SavePersonalFinish();
        }

        private void SavePersonalIfEnabled()
        {
            if (!matchRun && ChallengePanel.Instance?.KeepPersonalResults == true) SavePersonalFinish();
        }

        private void SavePersonalFinish()
        {
            try
            {
                PersonalRuns.Save(new PersonalResult
                {
                    runId = run.runId, challengeId = run.parameters.challengeId, pilot = run.participantLabel,
                    mode = run.offline ? "Practice" : matchRun ? "Head to Head" : "Solo",
                    official = run.serverOfficial, seed = run.parameters.seed,
                    realSeconds = RealElapsed(), gameSeconds = run.metrics.inGameElapsedSeconds,
                    finishedAt = run.metrics.completion?.recordedAtUtc ?? run.firstDockMetrics?.completion?.recordedAtUtc
                });
                run.personalSaved = true;
                ChallengePanel.Instance?.RefreshPersonalResults();
            }
            catch (Exception error) { diskError = "Could not save the personal finish: " + error.Message; }
        }

        private bool ExportRunData(bool stop)
        {
            if (run == null || run.metrics == null || run.parameters == null || !InRunSave) return false;
            try
            {
                Guid id;
                if (!Guid.TryParseExact(run.runId, "D", out id)) throw new IOException("Run ID is invalid.");
                var directory = Path.Combine(KSPUtil.ApplicationRootPath, "KSPSR Run Exports");
                Directory.CreateDirectory(directory);
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Export folder is a directory link.");
                var exportedAt = DateTimeOffset.UtcNow;
                var name = id.ToString("D") + "-" + exportedAt.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture) + ".json";
                var path = Path.Combine(directory, name);
                var gameSeconds = run.metrics.inGameElapsedSeconds;
                if (Running && run.gameClockStarted)
                {
                    gameSeconds = run.metrics.editorElapsedSeconds;
                    var ut = Planetarium.GetUniversalTime();
                    if (launchRecorded && Finite(ut) && ut >= run.metrics.launchUniversalTime)
                        gameSeconds += ut - run.metrics.launchUniversalTime;
                }
                var data = new RunDataExport
                {
                    schemaVersion = 1, exportedAtUtc = exportedAt.ToString("O", CultureInfo.InvariantCulture),
                    runId = run.runId, attemptId = run.attemptId, matchId = currentAttempt?.matchId,
                    pilot = run.participantLabel, mode = run.offline ? "practice" : matchRun ? "head-to-head" : "official",
                    state = run.state, stopRequested = stop, reason = run.invalidReason,
                    serverAccepted = run.serverAccepted, serverOfficial = run.serverOfficial,
                    soloLeaderboardEligible = run.serverOfficial && !matchRun && !run.serverLocalOnly,
                    realElapsedSeconds = RealElapsed(), inGameElapsedSeconds = gameSeconds,
                    parameters = run.parameters, buildAndClockMetrics = run.metrics, docking = run.firstDockMetrics,
                    checkpointCount = checkpoints?.Sequence ?? 0, runEvidence = evidence.Snapshot()
                };
                var json = WireJson.ToJson(data);
                using (var output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
                    output.WriteLine(json);
                diskError = "Run data saved to " + path;
                if (ChallengePanel.Instance != null) ChallengePanel.Instance.ShowMessage(diskError);
                UnityEngine.Debug.Log("[KSPSR] " + diskError);
                return true;
            }
            catch (Exception exception)
            {
                diskError = "Could not download run data: " + exception.Message;
                return false;
            }
        }

        private void EndChallenge(bool retain)
        {
            if (run == null || !InRunSave || soloResetPending) return;
            CancelSubmission("Submission stopped by pilot; result is retained locally.");
            if (Running) Invalidate(retain ? "Run ended and retained as a local Sandbox." : "Run ended by pilot.");
            try
            {
                if (retain)
                {
                    // Convert this owned challenge save to normal local Sandbox play.
                    HighLogic.CurrentGame.Parameters = GameParameters.GetDefaultParameters(Game.Modes.SANDBOX, GameParameters.Preset.Normal);
                    HighLogic.CurrentGame.Title = ChallengeName + " Sandbox — seed " + run.parameters.seed;
                    HighLogic.CurrentGame.startScene = GameScenes.SPACECENTER;
                    var result = GamePersistence.SaveGame("persistent", run.saveFolder, SaveMode.OVERWRITE);
                    if (string.IsNullOrEmpty(result)) throw new IOException("KSP did not save persistent.sfs.");
                    run.retained = true;
                    run.submission += " | Retained as local Sandbox.";
                    SaveLocal();
                    if (!run.offline && !run.serverAccepted && run.state != "match-ended") QueueDiscard(currentAttempt, run.apiUrl);
                    currentAttempt = null;
                    currentAccountToken = null;
                    currentAccount = null;
                    frozenSubmission = null;
                    frozenSubmissionRunId = null;
                    evidence.Clear();
                    flagEvidence = null;
                    HighLogic.LoadScene(GameScenes.MAINMENU);
                    return;
                }
                // This save was created only for the challenge. Remove it after
                // KSP has left the scene so it never remains in Continue Games.
                if (!run.offline && !run.serverAccepted && run.state != "match-ended") QueueDiscard(currentAttempt, run.apiUrl);
                run.state = "discarding";
                timer.Stop();
                discardAfterScene = true;
                discardCleanupScheduled = false;
                HighLogic.LoadScene(GameScenes.MAINMENU);
            }
            catch (Exception exception) { diskError = "Could not finish saving: " + exception.Message; }
        }
        private IEnumerator DeleteOwnedRunSaveAfterMenuSettles()
        {
            yield return new WaitForSeconds(2f);
            discardCleanupScheduled = false;
            if (discardAfterScene && HighLogic.LoadedScene == GameScenes.MAINMENU)
                DeleteOwnedRunSave();
        }
        private void DeleteOwnedRunSave()
        {
            discardAfterScene = false;
            discardCleanupScheduled = false;
            try
            {
                if (run == null || !OwnFolder(run.saveFolder)) throw new IOException("Refusing to discard a save not owned by KSPSR.");
                var path = SavePath(run.saveFolder);
                var marker = Path.Combine(path, Marker);
                if (Directory.Exists(path))
                {
                    if (!File.Exists(marker)) throw new IOException("KSPSR ownership marker is missing; challenge save was preserved.");
                    var saved = WireJson.FromJson<LocalRun>(File.ReadAllText(marker));
                    if (saved == null || saved.runId != run.runId || saved.saveFolder != run.saveFolder)
                        throw new IOException("KSPSR ownership marker does not match this run; challenge save was preserved.");
                    Directory.Delete(path, true);
                }
                UnityEngine.Debug.Log("[KSPSR] Discarded one-off challenge save " + run.saveFolder + ".");
                var savedMatchApiUrl = run.apiUrl;
                var wasOffline = run.offline;
                var savedPilot = run.participantLabel;
                timer.Reset();
                targetSetupTimer.Reset();
                InputLockManager.RemoveControlLock(TargetSetupLock);
                run = null;
                currentAttempt = null;
                frozenSubmission = null;
                frozenSubmissionRunId = null;
                evidence.Clear();
                flagEvidence = null;
                visible = false;
                ignoredFolder = null;
                if (pendingMatchRestart != null)
                {
                    InputLockManager.RemoveControlLock(MatchResetLock);
                    var next = pendingMatchRestart;
                    pendingMatchRestart = null;
                    matchResetPending = false;
                    var error = StartRun(next, savedMatchApiUrl, currentAccount.username, UtcNow(), Stopwatch.StartNew(), false);
                    if (error != null)
                    {
                        diskError = "Match reset could not start: " + error;
                        if (ChallengePanel.Instance != null) ChallengePanel.Instance.ShowMessage(diskError);
                    }
                }
                else if (pendingSoloReset != null)
                {
                    InputLockManager.RemoveControlLock(MatchResetLock);
                    var next = pendingSoloReset;
                    pendingSoloReset = null;
                    soloResetPending = false;
                    var resetTimer = soloResetTimer;
                    soloResetTimer = null;
                    var error = StartRun(next, savedMatchApiUrl, savedPilot, UtcNow(), resetTimer, wasOffline);
                    if (error != null)
                    {
                        if (!wasOffline) QueueDiscard(next, savedMatchApiUrl);
                        if (ChallengePanel.Instance != null)
                            ChallengePanel.Instance.ShowMessage("Solo reset could not start: " + error);
                    }
                }
                else if (restartAfterDiscard)
                {
                    restartAfterDiscard = false;
                    var savedParameters = restartParameters;
                    var savedApiUrl = restartApiUrl;
                    var savedParticipant = restartParticipant;
                    var savedOffline = restartOffline;
                    var savedAccountToken = currentAccountToken;
                    var savedAccount = currentAccount;
                    restartParameters = null;
                    restartApiUrl = null;
                    restartParticipant = null;
                    restartOffline = false;
                    if (savedOffline)
                    {
                        var error = StartOffline(savedParameters, savedParticipant);
                        if (error != null) { diskError = "Same-seed restart could not start: " + error; if (ChallengePanel.Instance != null) ChallengePanel.Instance.ShowMessage(diskError); }
                    }
                    else StartCoroutine(StartAuthorized(savedParameters.challengeId, savedParameters.challengeVersion, savedApiUrl, savedAccountToken, savedAccount, error =>
                    {
                        if (error == null) return;
                        diskError = "New official run could not start: " + error;
                        UnityEngine.Debug.LogError("[KSPSR] " + diskError);
                        if (ChallengePanel.Instance != null) ChallengePanel.Instance.ShowMessage(diskError);
                    }));
                }
                else { currentAccountToken = null; currentAccount = null; }
            }
            catch (Exception exception)
            {
                InputLockManager.RemoveControlLock(MatchResetLock);
                InputLockManager.RemoveControlLock(TargetSetupLock);
                timer.Reset();
                targetSetupTimer.Reset();
                if (pendingSoloReset != null)
                {
                    if (run != null && !run.offline) QueueDiscard(pendingSoloReset, run.apiUrl);
                    pendingSoloReset = null;
                    soloResetTimer = null;
                    soloResetPending = false;
                    if (run != null) run.state = "invalid";
                }
                diskError = "Could not discard the one-off challenge save: " + exception.Message;
                UnityEngine.Debug.LogError("[KSPSR] " + diskError);
            }
        }
        public void OnGUI()
        {
            if (preparingTarget)
            {
                // Leave stock scene/loading presentation visible. The former
                // full-screen blank box and technical preparation text obscured it.
                return;
            }
            if (run == null || !InRunSave || !HighLogic.LoadedSceneIsGame) { SetEditorLock(false); return; }
            var skin = GUI.skin;
            var enabled = GUI.enabled;
            try
            {
                GUI.skin = HighLogic.Skin;
                var hudLabel = new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false, clipping = TextClipping.Clip };
                bool vab = HighLogic.LoadedSceneIsEditor && EditorDriver.editorFacility == RunEditor;
                var dock = vab ? VabDock() : new Rect(10, 118, 440, PlaneRun ? 160 : DockRun ? 98 : 72);
                GUI.Box(dock, "");
                GUILayout.BeginArea(new Rect(dock.x + 6, dock.y + 4, dock.width - 12, dock.height - 8));
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(visible ? "KSPSR / Hide" : "KSPSR / Info", GUILayout.Width(104), GUILayout.Height(26))) visible = !visible;
                GUILayout.Label("REAL " + Clock(RealElapsed()), new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false }, GUILayout.Height(26));
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label(GameClockLabel(), new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false }, GUILayout.Height(22));
                GUILayout.Label(run.offline ? "OFFLINE PRACTICE" : "ONLINE RUN", new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false }, GUILayout.Width(145), GUILayout.Height(22));
                GUILayout.EndHorizontal();
                if (DockRun) GUILayout.Label("First to Dock · " + run.parameters.targetTemplateName, new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false }, GUILayout.Height(22));
                if (PlaneRun)
                {
                    GUILayout.Label(run.parameters.finishTarget.name, hudLabel, GUILayout.Height(26));
                    if (!vab)
                    {
                        GUILayout.Label(PlanePositionLabel(), hudLabel, GUILayout.Height(26));
                        GUILayout.Label(PlaneBiomeLabel(), hudLabel, GUILayout.Height(26));
                    }
                }
                if (vab)
                {
                    GUILayout.Label("BUDGET  " + run.parameters.budgetLimitFunds.ToString("N0", CultureInfo.InvariantCulture) + " FUNDS", new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false }, GUILayout.Height(22));
                    GUILayout.Label((PlaneRun ? "PART CAP  " + run.parameters.partLimit : "SEA-LEVEL Δv CAP  " + run.parameters.deltaVLimitMps.ToString("N0", CultureInfo.InvariantCulture) + " m/s") + "   ·   SEED " + run.parameters.seed, new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false }, GUILayout.Height(22));
                    GUILayout.Label(LaunchGateShortLabel(), new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false }, GUILayout.Height(22));
                }
                GUILayout.EndArea();
                if (visible)
                {
                    window.width = Mathf.Min(450, Screen.width - 20);
                    window.height = Mathf.Min(540, Mathf.Max(140, Screen.height - (vab ? dock.yMax + 14 : 20)));
                    window.x = vab ? Screen.width - window.width - 8 : Mathf.Clamp(window.x, 10, Mathf.Max(10, Screen.width - window.width - 10));
                    window.y = vab ? dock.yMax + 4 : Mathf.Clamp(window.y, 10, Mathf.Max(10, Screen.height - window.height - 10));
                    window = GUILayout.Window(19327362, window, Draw, "KSPSR " + ChallengeName, GUILayout.Width(window.width), GUILayout.Height(window.height));
                }
                // As in KER's editor panel, block editor click-through only while
                // hovering this UI; stock Exit/Launch remain outside the dock.
                SetEditorLock(HighLogic.LoadedSceneIsEditor && (dock.Contains(Event.current.mousePosition) || (visible && window.Contains(Event.current.mousePosition))));
            }
            finally { GUI.skin = skin; GUI.enabled = enabled; }
        }
        private static double NormalizeLongitude(double longitude)
        {
            return ((longitude + 180) % 360 + 360) % 360 - 180;
        }
        private string PlanePositionLabel()
        {
            var vessel = FlightGlobals.ActiveVessel;
            if (!IsKerbinVessel(vessel)) return "Return to Kerbin";
            var target = run.parameters.finishTarget;
            double distance = PlaneRaceRules.DistanceM(target, vessel.latitude, vessel.longitude);
            if (distance <= target.radiusM) return distance.ToString("F0") + " m · inside finish area";
            double bearing = PlaneRaceRules.Bearing(target, vessel.latitude, vessel.longitude);
            return (distance / 1000).ToString("F1") + " km · bearing " + (Math.Round(bearing) % 360).ToString("000") + "°";
        }
        private string PlaneBiomeLabel()
        {
            var vessel = FlightGlobals.ActiveVessel;
            var target = run.parameters.finishTarget;
            return IsKerbinVessel(vessel) && target != null ? "Target biome: " + ScienceUtil.GetExperimentBiome(vessel.mainBody, target.latitudeDeg, target.longitudeDeg) : "Target biome: —";
        }
        private Rect VabDock()
        {
                const float width = 390;
            float top = 0;
            var editor = EditorLogic.fetch;
            if (editor != null)
            {
                if (editor.exitBtn != null) top = Mathf.Max(top, ButtonBottom(editor.exitBtn.transform));
                if (editor.launchBtn != null) top = Mathf.Max(top, ButtonBottom(editor.launchBtn.transform));
            }
            if (top <= 0) top = 80; // Only while stock controls are not yet available.
                return new Rect(Mathf.Max(8, Screen.width - width - 8), top + 6, width, DockRun || PlaneRun ? 204 : 178);
        }
        private float ButtonBottom(Transform transform)
        {
            var rect = transform as RectTransform;
            if (rect == null) return 0;
            var canvas = rect.GetComponentInParent<Canvas>();
            var camera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            rect.GetWorldCorners(buttonCorners);
            float bottom = 0;
            foreach (var corner in buttonCorners)
                bottom = Mathf.Max(bottom, Screen.height - RectTransformUtility.WorldToScreenPoint(camera, corner).y);
            return bottom;
        }
        private double RealElapsed()
        {
            if (matchRun) return matchRaceOffsetSeconds + matchRaceTimer.Elapsed.TotalSeconds;
            if (pendingSoloReset != null && soloResetTimer != null) return soloElapsedOffset + soloResetTimer.Elapsed.TotalSeconds;
            return soloElapsedOffset + (Running || preparingTarget || soloResetPending ? timer.Elapsed.TotalSeconds : run.metrics.realElapsedSeconds);
        }
        private string GameClockLabel()
        {
            if (run == null) return "GAME  —";
            if (Running && run.gameClockStarted)
            {
                var elapsed = run.metrics.editorElapsedSeconds;
                if (launchRecorded) elapsed += Math.Max(0, Planetarium.GetUniversalTime() - run.metrics.launchUniversalTime);
                return "GAME  " + Clock(elapsed);
            }
            if (run.gameClockStarted || HasCompletion) return "GAME  " + Clock(run.metrics.inGameElapsedSeconds);
            return "GAME  starting in " + RunEditorName;
        }
        private string LaunchGateShortLabel()
        {
            if (launchGatePassed) return "LAUNCH READY";
            if (launchGateMessage == MissingPlayerDockingPort) return "LAUNCH BLOCKED — ADD STANDARD OR SHIELDED CLAMP-O-TRON";
            if (launchGateMessage.IndexOf("budget", StringComparison.OrdinalIgnoreCase) >= 0 || launchGateMessage.IndexOf("Funds", StringComparison.OrdinalIgnoreCase) >= 0)
                return "LAUNCH BLOCKED — OVER BUDGET";
            if (launchGateMessage.IndexOf("DLC", StringComparison.OrdinalIgnoreCase) >= 0 || launchGateMessage.IndexOf("non-base-game", StringComparison.OrdinalIgnoreCase) >= 0)
                return "LAUNCH BLOCKED — BASE-GAME PARTS ONLY";
            if (launchGateMessage.IndexOf("waiting", StringComparison.OrdinalIgnoreCase) >= 0)
                return "LAUNCH BLOCKED — CALCULATING";
            if (launchGateMessage.IndexOf("sea-level delta-v", StringComparison.OrdinalIgnoreCase) >= 0 || launchGateMessage.IndexOf("sea-level Δv", StringComparison.OrdinalIgnoreCase) >= 0 || launchGateMessage.IndexOf("m/s", StringComparison.OrdinalIgnoreCase) >= 0)
                return "LAUNCH BLOCKED — SEA-LEVEL Δv CAP";
            if (launchGateMessage.IndexOf("delta-v body", StringComparison.OrdinalIgnoreCase) >= 0)
                return "LAUNCH BLOCKED — SELECT KERBIN Δv BODY";
            return "LAUNCH BLOCKED — CHECK BUILD";
        }
        private void SetEditorLock(bool locked)
        {
            if (locked == editorLocked) return;
            if (locked) InputLockManager.SetControlLock(ControlTypes.EDITOR_LOCK, EditorLock);
            else InputLockManager.RemoveControlLock(EditorLock);
            editorLocked = locked;
        }
        private static void Text(string value) { GUILayout.Label(value ?? "", new GUIStyle(GUI.skin.label) { richText = false, wordWrap = true }); }
        private void Draw(int id)
        {
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(Mathf.Max(70, window.height - 70)));
            var oldColor = GUI.color;
            GUI.color = run.state == "invalid" ? Color.red : run.state == "completed" ? Color.green : Color.white;
            Text(run.state == "server-error" ? "SERVER ERROR — ATTEMPT CLOSED" : run.state == "invalid" ? "INVALID RUN — submission disabled" : run.state == "resetting" ? "RESETTING ATTEMPT" : run.state == "match-ended" ? "HEAD TO HEAD — ROUND ENDED" : run.state == "completed" ? ChallengeName.ToUpperInvariant() + (run.offline ? " COMPLETE — OFFLINE PRACTICE" : " COMPLETE — ONLINE") : (run.offline ? "OFFLINE PRACTICE" : "ONLINE RUN — LIVE CHECKS"));
            GUI.color = oldColor;
            if (run.accountLinked) Text("Pilot: " + run.participantLabel);
            if (matchRun) Text(matchWinningClock == "verified" ? "Race: first verified finish" : "Race: " + (matchWinningClock == "game" ? "game time" : "real time"));
            if (matchRun && !string.IsNullOrEmpty(matchLiveStatus)) Text(matchLiveStatus);
            Text("Seed " + run.parameters.seed + " | Budget " + run.parameters.budgetLimitFunds.ToString("N0") + (PlaneRun ? " | Part cap " + run.parameters.partLimit : " | Δv cap " + run.parameters.deltaVLimitMps.ToString("N0") + " m/s"));
            if (DockRun) Text("Target: " + run.parameters.targetTemplateName);
            if (PlaneRun)
            {
                var target = run.parameters.finishTarget;
                Text(target.name + " (" + target.latitudeDeg.ToString("F3") + "°, " + target.longitudeDeg.ToString("F3") +
                    "°), " + target.radiusM + " m finish radius. Target terrain and build limits are provisional.");
            }
            Text("REAL  " + Clock(RealElapsed()));
            Text(GameClockLabel());
            var finished = HasCompletion || run.state == "match-ended" || run.state == "server-error";
            var pendingReport = HasCompletion && !run.offline && !run.serverAccepted && run.state == "completed";
            if (!finished && checkpoints != null) Text("Checks: " + (checkpoints.LiveOutcome == "pass" ? "passing" : checkpoints.LiveOutcome == "review" ? "review" : checkpoints.LiveOutcome == "missing" ? "missing data" : "pending") +
                (checkpoints.Enabled && checkpoints.PendingJson != null ? " · retrying" : !checkpoints.Enabled ? " · offline" : ""));
            if (HighLogic.LoadedSceneIsEditor && run.metrics.craftCostFunds > 0)
                Text("Current build: " + run.metrics.craftCostFunds.ToString("F1") + " Funds | " + (PlaneRun ? ((PlaneRaceMetrics)run.metrics).craftPartCount + " parts" : run.metrics.craftDeltaVMps.ToString("F1") + " m/s Kerbin sea-level total"));
            else if (measured || HasCompletion)
                Text("Launch craft: " + run.metrics.craftCostFunds.ToString("F1") + " Funds | " + (PlaneRun ? ((PlaneRaceMetrics)run.metrics).craftPartCount + " parts" : run.metrics.craftDeltaVMps.ToString("F1") + " m/s Kerbin sea-level total"));
            if (!finished && HighLogic.LoadedSceneIsEditor) Text("Launch control: " + launchGateMessage);
            else if (!finished && !measured && !launchRecorded) Text("Waiting for stock full-craft delta-v at the launch pad.");
            if (!string.IsNullOrEmpty(run.invalidReason)) Text(run.invalidReason);
            if (diskError.Length > 0) Text(diskError);
            if (HasCompletion)
            {
                if (run.firstDockMetrics != null)
                    Text("Confirmed size1 target docking at Kerbin: player port " + run.firstDockMetrics.completion.playerPortFlightId + " → target port " + run.firstDockMetrics.completion.targetPortFlightId);
                else Text(run.metrics.completion.kerbalName + " planted " + run.metrics.completion.flagName + " on " + FlagBody);
                Text(run.submission);
                if (run.serverOfficial && !matchRun && !run.serverLocalOnly) Text("Official result recorded. The online board shows your three fastest finishes.");
                if (run.personalSaved) Text("Finish saved to Local Archive on this computer.");
                else if (GUILayout.Button("Save finish to Local Archive")) SavePersonalFinish();
                if (GUILayout.Button("Download completed run data")) ExportRunData(false);
                GUI.enabled = !busy;
                if (pendingReport && GUILayout.Button("Submit / retry run report")) StartCoroutine(Submit());
                GUI.enabled = true;
            }
            if (!HasCompletion && GUILayout.Button("Download run data")) ExportRunData(false);
            if (!finished) Text("Base-game parts only · No saved craft, quicksaves or reverts.");
            showRunDetails = GUILayout.Toggle(showRunDetails, "More run details");
            if (showRunDetails)
            {
                if (DockRun) Text("Target orbit: " + DockingTargetSetup.OrbitSummary(run.parameters));
                if (DockRun && Running) Text("Vessel switching and boarding the target are disabled until docking.");
                Text("Starting world time: " + run.parameters.initialUniversalTime.ToString("F0", CultureInfo.InvariantCulture));
                if (checkpoints != null) Text("Checkpoints received: " + checkpoints.Sequence);
                if (matchRun && matchWinningClock == "verified") Text("Equal verification times use game time, Δv, then cost.");
            }
            if (pendingReport) Text("Server confirmation pending. Leaving or restarting stops retries. An in-flight report may still arrive.");
            else if (finished) Text("Return to close the temporary save, or keep it as a Sandbox.");
            else if (matchRun) Text("A forfeit gives your opponent the win.");
            else Text(run.offline ? "Restart this seed for a fresh blank " + RunEditorName + "."
                : "A new official attempt ends this attempt and draws a random seed.");
            if (!run.retained)
            {
                GUI.enabled = true; // End/restart cancels request or backoff; retry itself stays serialized above.
                if (!matchRun && !finished && (Running || soloResetPending || run.state == "invalid"))
                {
                    Text("Reset keeps the seed and real-time clock. A fresh save resets game time.");
                    GUI.enabled = !busy && !discardAfterScene;
                    if (GUILayout.Button(soloResetPending ? "Retry Solo reset" : "Reset current attempt")) StartCoroutine(ResetSoloAttempt());
                }
                GUI.enabled = !soloResetPending;
                if (!matchRun && (!run.offline || finished) &&
                    GUILayout.Button(run.offline ? "Practice same seed again" : "New official attempt (random seed)"))
                { var restartError = RestartSoloRun(); if (restartError != null) diskError = restartError; }
                if (matchRun && (Running || matchResetPending || run.state == "invalid"))
                {
                    GUI.enabled = !busy;
                    if (GUILayout.Button(matchResetPending ? "Retry reset" : "Reset my attempt")) StartCoroutine(ResetMatchAttempt());
                    if (GUILayout.Button("Forfeit match")) confirmForfeit = true;
                    if (confirmForfeit)
                    {
                        Text("Forfeit this match? Your opponent wins.");
                        if (GUILayout.Button("Confirm forfeit"))
                        {
                            if (ChallengePanel.Instance != null) ChallengePanel.Instance.RequestMatchForfeit();
                            confirmForfeit = false;
                        }
                        if (GUILayout.Button("Confirm forfeit and download run data") && ChallengePanel.Instance != null && ExportRunData(true))
                        {
                            var endingRun = run;
                            ChallengePanel.Instance.RequestMatchForfeit(() =>
                            {
                                if (ReferenceEquals(run, endingRun)) EndChallenge(false);
                            });
                            confirmForfeit = false;
                        }
                        if (GUILayout.Button("Keep racing")) confirmForfeit = false;
                    }
                }
                else
                {
                    if (GUILayout.Button("Save as local Sandbox and return to Main Menu")) EndChallenge(true);
                    if (GUILayout.Button(finished ? "Return to Main Menu" : "Stop and discard run")) EndChallenge(false);
                    if (!finished && GUILayout.Button("Stop and download run data") && ExportRunData(true)) EndChallenge(false);
                }
                GUI.enabled = true;
            }
            GUILayout.EndScrollView();
            if (GUILayout.Button("Hide panel")) visible = false;
            if (!HighLogic.LoadedSceneIsEditor || EditorDriver.editorFacility != RunEditor)
                GUI.DragWindow(new Rect(0, 0, window.width, 25));
        }
        private static string Clock(double seconds) { return DisplayTime.Format(seconds); }
        private static bool Finite(double number) { return !double.IsNaN(number) && !double.IsInfinity(number); }
        private static string UtcNow() { return DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture); }
        private static bool ValidName(string name, int max)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > max) return false;
            foreach (char character in name) if (char.IsControl(character)) return false;
            return true;
        }
        public void OnDestroy()
        {
            if (planeFinishWaypoint != null)
            {
                ScenarioCustomWaypoints.RemoveWaypoint(planeFinishWaypoint);
                planeFinishWaypoint = null;
            }
            CancelSubmission("Submission stopped because KSP/controller closed.");
            frozenSubmission = null;
            if (Instance != this) return;
            SetEditorLock(false);
            ReleaseDockTargetProtection();
            InputLockManager.RemoveControlLock(TargetSetupLock);
            InputLockManager.RemoveControlLock(MatchResetLock);
            if (preparingTarget) { timer.Reset(); targetSetupTimer.Reset(); }
            GameEvents.onFlightReady.Remove(OnSetupFlightReady);
            GameEvents.onLevelWasLoadedGUIReady.Remove(OnSetupSceneReady);
            GameEvents.onLaunch.Remove(OnLaunch);
            GameEvents.onPartCouple.Remove(OnBeforeCouple);
            GameEvents.onDockingComplete.Remove(OnDockingComplete);
            GameEvents.onStageActivate.Remove(OnStage);
            GameEvents.onFlagPlant.Remove(OnFlagCreated);
            GameEvents.afterFlagPlanted.Remove(OnFlagNamed);
            GameEvents.onGameStateLoad.Remove(OnLoaded);
            GameEvents.OnRevertToLaunchFlightState.Remove(OnRevert);
            GameEvents.onEditorLoad.Remove(OnCraftLoaded);
            GameEvents.onEditorShipModified.Remove(OnEditorShipModified);
            GameEvents.onEditorShipCrewModified.Remove(OnEditorCrewModified);
            GameEvents.onDeltaVAppAtmosphereChanged.Remove(OnDeltaVAtmosphereChanged);
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneRequested);
            if (Running) Invalidate("Game session ended; start a new run.");
            currentAttempt = null;
            if (client != null) client.Dispose();
            Instance = null;
        }
    }
}
