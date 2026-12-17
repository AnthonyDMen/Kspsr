using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace Kspsr.KspMod
{
    // Created before any save is loaded; the same panel also serves Space Center.
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed class ChallengePanel : MonoBehaviour
    {
        private static ChallengePanel instance;
        public static ChallengePanel Instance { get { return instance; } }
        private RankedApiClient client;
        private string apiUrl = "http://127.0.0.1:5080";
        private string preferredChallengeId = "";
        private int preferredVersion;
        private Challenge[] challenges = new Challenge[0];
        private Challenge selected;
        private Leaderboard board;
        private string connection = "Not connected";
        private string message = "";
        private string leaderboardError = "";
        private string setupError = "";
        private string seedText = "";
        private string participant = "Local pilot";
        private string settingsPath;
        private string tokenPath;
        private string packagedServerUrl;
        private string token = "";
        private string draftToken = "";
        private string draftUrl = "http://127.0.0.1:5080";
        private bool onlineMode;
        private bool draftOnline;
        private AccountIdentity connectedAccount;
        private ChallengeParameters parameters;
        private bool visible;
        private bool busy;
        private bool catalogLoaded;
        private Rect window = new Rect(130, 40, 720, 640);
        private Vector2 scroll;
        private int tab;
        private HeadToHeadMatch match;
        private string matchChallengeId;
        private string matchCode = "";
        private string matchNotice = "";
        private bool matchWatching;
        private bool matchStarting;
        private bool matchPresenceRunning;
        private bool matchForfeiting;
        private bool showChallengeDetails;
        private bool testingLatency;
        private string latencyResult = "";

        public void Awake()
        {
            if (instance != null) { Destroy(this); return; }
            instance = this;
            DontDestroyOnLoad(gameObject);
        }

        public void Start()
        {
            try
            {
                var path = Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KSPSR/PluginData/settings.cfg");
                settingsPath = path;
                packagedServerUrl = LanCertificatePinPolicy.PackagedOrigin(KSPUtil.ApplicationRootPath);
                if (packagedServerUrl != null) apiUrl = packagedServerUrl;
                tokenPath = Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KSPSR/PluginData/online-token.txt");
                if (File.Exists(path))
                {
                    var config = ConfigNode.Load(path);
                    if (config == null) throw new InvalidOperationException("Settings file could not be read.");
                    // ConfigNode treats `//` in http:// as a comment and truncates
                    // the value to "http:". Store URL components separately.
                    var scheme = config.GetValue("apiScheme") ?? "http";
                    var host = config.GetValue("apiHost") ?? "127.0.0.1";
                    var portText = config.GetValue("apiPort") ?? "5080";
                    int port;
                    if ((scheme != "http" && scheme != "https") || string.IsNullOrWhiteSpace(host) ||
                        host.Contains("/") || host.Contains("\\") || !int.TryParse(portText, out port) || port < 1 || port > 65535)
                        throw new InvalidOperationException("API settings must provide http/https scheme, a host, and a port from 1 to 65535.");
                    apiUrl = new UriBuilder(scheme, host, port).Uri.GetLeftPart(UriPartial.Authority);
                    onlineMode = string.Equals(config.GetValue("mode"), "online", StringComparison.Ordinal);
                    participant = config.GetValue("participantLabel") ?? participant;
                    preferredChallengeId = config.GetValue("challengeId") ?? "";
                    var versionText = config.GetValue("challengeVersion");
                    if (versionText != null && (!int.TryParse(versionText, out preferredVersion) || preferredVersion < 0)) throw new InvalidOperationException("challengeVersion must be 0 (latest) or a positive version.");
                }
                draftUrl = apiUrl;
                draftOnline = onlineMode;
                if (File.Exists(tokenPath)) { token = OnlineSettings.LoadToken(tokenPath); draftToken = token; }
                if (onlineMode)
                {
                    string normalized;
                    if (OnlineSettings.ValidateUrl(apiUrl, out normalized) != null) throw new InvalidOperationException("Stored server URL is not permitted. Open Settings to update it.");
                    client = new RankedApiClient(normalized, token);
                }
                StartCoroutine(Refresh());
            }
            catch (Exception exception)
            {
                onlineMode = false; draftOnline = false; connectedAccount = null;
                connection = "Offline practice"; message = "Online settings could not be loaded. " + AttemptClientPolicy.SafeError(exception.Message);
                LoadOfflineCatalog();
            }
            StartCoroutine(ReportPresence());
        }

        private IEnumerator ReportPresence()
        {
            while (true)
            {
                yield return new WaitForSecondsRealtime(30f);
                var current = client;
                if (onlineMode && !busy && current != null && connectedAccount != null)
                    yield return current.AccountMe(_ => { });
            }
        }

        private IEnumerator Refresh()
        {
            if (!onlineMode) { LoadOfflineCatalog(); yield break; }
            busy = true;
            connection = "Connecting…";
            message = "";
            leaderboardError = "";
            board = null;
            parameters = null;
            setupError = "";
            selected = null;
            challenges = new Challenge[0];
            catalogLoaded = false;
            connectedAccount = null;
            if (client == null || !OnlineSettings.ValidToken(token))
            { connection = "Account required"; message = "Enter a server URL and account token in Settings."; busy = false; yield break; }
            ApiReply<Health> health = null;
            yield return client.Ready(reply => health = reply);
            if (health == null || !health.Success || health.Value.apiVersion != "1" || health.Value.status != "ready")
            {
                connection = "Unavailable";
                message = health == null ? "Server connection was interrupted." : (health.Error ?? "API is not ready or uses an unsupported contract.");
                busy = false;
                yield break;
            }
            ApiReply<AccountIdentity> identity = null;
            yield return client.AccountMe(reply => identity = reply);
            Guid accountId;
            if (identity == null || !identity.Success || !Guid.TryParse(identity.Value.userId, out accountId) || accountId == Guid.Empty || string.IsNullOrWhiteSpace(identity.Value.username))
            { connection = "Account unavailable"; message = identity == null ? "Account connection was interrupted." : (identity.Error ?? "Server returned an invalid account identity."); busy = false; yield break; }
            connectedAccount = identity.Value;
            connection = "Connected";
            ApiReply<ChallengeList> list = null;
            yield return client.Challenges(reply => list = reply);
            if (!list.Success) { connection = "API ready — challenge list failed"; message = list.Error; busy = false; yield break; }
            challenges = list.Value.items;
            catalogLoaded = true;
            foreach (var challenge in challenges)
            {
                if (challenge.id == preferredChallengeId)
                {
                    if (selected == null || challenge.version > selected.version) selected = challenge;
                }
            }
            if (selected == null && string.IsNullOrEmpty(preferredChallengeId) && challenges.Length > 0)
            {
                selected = challenges[0];
                preferredChallengeId = selected.id;
                preferredVersion = selected.version;
            }
            if (selected != null) yield return LoadSelected();
            else if (preferredChallengeId.Length > 0) message = "The configured challenge is not available.";
            busy = false;
        }

        private void LoadOfflineCatalog()
        {
            if (client != null) { client.Dispose(); client = null; }
            connectedAccount = null; connection = "Offline practice"; leaderboardError = ""; board = null;
            parameters = null; setupError = ""; catalogLoaded = true;
            challenges = OfflineCatalog.Challenges(); selected = null;
            foreach (var challenge in challenges) if (challenge.id == preferredChallengeId) selected = challenge;
            if (selected == null && challenges.Length > 0) selected = challenges[0];
            if (selected != null) { preferredChallengeId = selected.id; preferredVersion = selected.version; }
            busy = false;
        }

        private IEnumerator Select(Challenge challenge)
        {
            busy = true;
            if (selected == null || selected.id != challenge.id || selected.version != challenge.version) seedText = "";
            selected = challenge;
            preferredChallengeId = challenge.id;
            preferredVersion = challenge.version;
            scroll = Vector2.zero;
            yield return LoadSelected();
            busy = false;
        }

        private IEnumerator LoadSelected()
        {
            message = "";
            leaderboardError = "";
            board = null;
            parameters = null;
            setupError = "";
            if (!onlineMode) yield break;
            ApiReply<Challenge> detail = null;
            yield return client.Challenge(selected.id, selected.version, reply => detail = reply);
            if (!detail.Success) { message = detail.Error; yield break; }
            selected = detail.Value;
            ApiReply<Leaderboard> result = null;
            yield return client.Leaderboard(selected.id, selected.version, reply => result = reply);
            if (!result.Success) { leaderboardError = result.Error; yield break; }
            board = result.Value;
        }

        private void LoadPracticeParameters()
        {
            parameters = null;
            setupError = "";
            int seed;
            if (string.IsNullOrWhiteSpace(seedText)) seed = OfflineCatalog.RandomSeed();
            else if (!int.TryParse(seedText, out seed) || seed < 0)
            {
                message = "Seed must be a non-negative int32 or blank.";
                return;
            }
            try
            {
                parameters = OfflineCatalog.Parameters(selected.id, seed);
                message = "Offline practice limits ready.";
                if (selected.id == "first-dock") setupError = DockingTargetSetup.CheckAvailability(parameters) ?? "";
            }
            catch (Exception exception)
            {
                parameters = null;
                message = "Could not prepare offline challenge: " + AttemptClientPolicy.SafeError(exception.Message);
            }
        }

        public void ShowMessage(string value) { message = value ?? ""; visible = true; }

        public void OnGUI()
        {
            if (HighLogic.LoadedScene != GameScenes.MAINMENU && HighLogic.LoadedScene != GameScenes.SPACECENTER) return;
            if (ChallengeRunController.Instance != null && ChallengeRunController.Instance.IsPreparingTarget) return;
            var previousSkin = GUI.skin;
            var previousEnabled = GUI.enabled;
            try
            {
                GUI.skin = HighLogic.Skin;
                if (GUI.Button(new Rect(10, 80, 110, 32), "KSPSR")) visible = !visible;
                if (!visible) return;
                window.width = Mathf.Min(720, Screen.width - 20);
                window.height = Mathf.Min(640, Screen.height - 20);
                window.x = Mathf.Clamp(window.x, 10, Mathf.Max(10, Screen.width - window.width - 10));
                window.y = Mathf.Clamp(window.y, 10, Mathf.Max(10, Screen.height - window.height - 10));
                window = GUILayout.Window(19327361, window, Draw, "KSPSR Challenges · v" + typeof(ChallengePanel).Assembly.GetName().Version.ToString(3),
                    GUILayout.Width(window.width), GUILayout.Height(window.height));
            }
            finally { GUI.skin = previousSkin; GUI.enabled = previousEnabled; }
        }

        private static void Text(string value) { GUILayout.Label(value ?? "", new GUIStyle(GUI.skin.label) { richText = false, wordWrap = true }); }

        private void Draw(int id)
        {
            GUILayout.BeginHorizontal();
            Text(connection + (busy ? " — loading…" : ""));
            GUI.enabled = !busy && (!onlineMode || client != null);
            if (GUILayout.Button("Refresh", GUILayout.Width(100))) StartCoroutine(Refresh());
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (onlineMode) Text(apiUrl);
            if (challenges.Length == 0) Text(catalogLoaded ? "The API returned an empty challenge catalog." : busy ? "Loading challenges…" : "Challenge list unavailable. See the error below and use Refresh to retry.");
            else if (tab != 2 && challenges.Length == 1) Text("Challenge: " + challenges[0].displayName);
            else if (tab != 2)
            {
                GUI.enabled = !busy;
                GUILayout.BeginHorizontal();
                foreach (var challenge in challenges)
                {
                    var chosen = selected != null && challenge.id == selected.id && challenge.version == selected.version;
                    if (GUILayout.Button((chosen ? "> " : "") + challenge.displayName,
                        new GUIStyle(GUI.skin.button) { richText = false }, GUILayout.Height(28))) StartCoroutine(Select(challenge));
                }
                GUILayout.EndHorizontal();
                GUI.enabled = true;
            }
            GUILayout.BeginHorizontal();
            GUI.enabled = !busy;
            GUILayout.Label(onlineMode ? "Connected pilot" : "Practice pilot", GUILayout.Width(175));
            var editedParticipant = onlineMode ? (connectedAccount == null ? "Not connected" : connectedAccount.username) : GUILayout.TextField(participant, 48);
            if (!onlineMode && editedParticipant != participant)
            {
                participant = editedParticipant;
                SaveParticipant();
            }
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            var nextTab = GUILayout.Toolbar(tab, new[] { "Challenge", "Leaderboard", "Head to Head", "Settings" }, GUILayout.Height(32));
            if (nextTab != tab) { tab = nextTab; scroll = Vector2.zero; }
            scroll = GUILayout.BeginScrollView(scroll, false, true, GUI.skin.horizontalScrollbar, GUI.skin.verticalScrollbar,
                GUILayout.Height(Mathf.Max(80, window.height - 245)));
            if (message.Length > 0) Text(message);
            if (tab == 3) DrawSettings();
            else if (tab == 2) DrawHeadToHead();
            else if (selected != null)
            {
                Text(selected.displayName);
                if (tab == 0) DrawChallenge();
                else DrawLeaderboard();
            }
            else if (challenges.Length > 0) Text("Choose a challenge to view its details and submissions.");
            GUILayout.EndScrollView();
            if (GUILayout.Button("Close")) visible = false;
            GUI.DragWindow(new Rect(0, 0, window.width, 25));
        }

        private void DrawChallenge()
        {
            var modeController = ChallengeRunController.Instance;
            Text("Run type");
            GUI.enabled = !busy && (modeController == null || !modeController.HasRun);
            var runType = GUILayout.Toolbar(onlineMode ? 1 : 0, new[] { "Practice (offline)", "Live (account)" });
            GUI.enabled = true;
            if ((runType == 1) != onlineMode && !busy && (modeController == null || !modeController.HasRun))
            {
                draftOnline = runType == 1;
                if (draftOnline && !OnlineSettings.ValidToken(draftToken))
                {
                    tab = 3;
                    scroll = Vector2.zero;
                    message = "To play a live run, create/sign in to a pilot account on the website, then paste its token in Settings.";
                }
                else StartCoroutine(ApplySettings());
            }
            if (onlineMode) Text(connectedAccount == null ? "Live run: connect your account in Settings." : "Live run: " + connectedAccount.username + " · server checkpoints enabled");
            else Text("Practice: plays locally without a server submission.");
            var presentation = selected.rules == null ? null : selected.rules.presentation;
            if (presentation == null || presentation.steps == null)
            {
                Text("The shared challenge brief is unavailable. Refresh the catalog before starting.");
                return;
            }
            Text(presentation.objective);
            Text(presentation.limits);
            if (GUILayout.Toggle(showChallengeDetails, "Show challenge details") != showChallengeDetails) showChallengeDetails = !showChallengeDetails;
            if (showChallengeDetails)
            {
                foreach (var step in presentation.steps) Text("• " + step);
                Text(presentation.timing);
            }
            bool docking = selected.id == "first-dock";
            if (selected.id != "mun-flag" && !docking) { Text("Starting this challenge is not supported by this development build."); return; }
            if (onlineMode) Text("The server draws a random seed when you start. Your seed and limits appear in the VAB.");
            else DrawPracticeSeed(docking);
            Text("Fresh VAB · base-game parts · no prebuilt craft or reverts.");
            if (showChallengeDetails) Text("Launch requires a valid craft within budget and delta-v limits. Live runs require a server connection.");
            var controller = ChallengeRunController.Instance;
            GUI.enabled = !busy && controller != null && !controller.HasRun &&
                (onlineMode ? connectedAccount != null : parameters != null && setupError.Length == 0);
            if (GUILayout.Button(onlineMode ? "Start official run" : "Start practice run"))
            {
                if (onlineMode) StartCoroutine(StartAuthorized(controller));
                else
                {
                    SaveParticipant();
                    var error = controller.StartOffline(parameters, participant);
                    message = error ?? "Starting offline practice…";
                    if (error == null) visible = false;
                }
            }
            GUI.enabled = true;
            if (controller == null) Text("Challenge controller is not ready.");
            else if (controller.HasRun) Text("Finish or abandon the current run before starting another.");
        }

        private void DrawPracticeSeed(bool docking)
        {
            GUI.enabled = !busy;
            Text("Seed (blank draws a new seed)");
            var editedSeed = GUILayout.TextField(seedText, 10);
            if (editedSeed != seedText)
            {
                seedText = editedSeed;
                parameters = null;
                setupError = "";
                message = "Preview the limits for this seed before starting.";
            }
            if (GUILayout.Button("Preview practice limits")) LoadPracticeParameters();
            GUI.enabled = true;
            if (parameters != null)
            {
                Text("Seed " + parameters.seed + " | Maximum Kerbin sea-level total delta-v " + parameters.deltaVLimitMps + " m/s");
                Text("Budget " + parameters.budgetTier + ": " + parameters.budgetLimitFunds + " Funds");
                if (docking)
                {
                    Text("Target: " + parameters.targetTemplateName + " | " + DockingTargetSetup.OrbitSummary(parameters));
                    if (showChallengeDetails) Text("Target phase " + (parameters.targetMeanAnomalyAtEpochRad * 180 / Math.PI).ToString("F0") + "° | Compatible ports: " + parameters.targetCompatiblePortCount + ". Target cost is excluded from your budget.");
                }
            }
            else Text("Preview the limits before starting practice.");
            if (setupError.Length > 0) Text(setupError);
        }

        private IEnumerator StartAuthorized(ChallengeRunController controller)
        {
            busy = true;
            message = "Requesting an official attempt…";
            try
            {
                yield return controller.StartAuthorized(selected.id, selected.version, apiUrl, token, connectedAccount, error =>
                {
                    message = error ?? "Starting isolated challenge save…";
                    if (error == null) visible = false;
                });
            }
            finally { busy = false; }
        }

        private void SaveParticipant()
        {
            if (string.IsNullOrEmpty(settingsPath)) return;
            try
            {
                var directory = Path.GetDirectoryName(settingsPath);
                if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
                var config = File.Exists(settingsPath) ? ConfigNode.Load(settingsPath) : new ConfigNode("KSPSR");
                if (config == null) config = new ConfigNode("KSPSR");
                config.SetValue("participantLabel", (participant ?? "").Trim(), true);
                config.Save(settingsPath);
            }
            catch (Exception exception) { message = "Pilot label could not be saved locally: " + exception.Message; }
        }

        private void DrawLeaderboard()
        {
            if (!onlineMode) { Text("Offline practice has no server leaderboard. Connect an account in Settings to view online runs."); return; }
            Text("Completed " + selected.displayName + " runs (newest first; server-check status shown)");
            if (leaderboardError.Length > 0) Text(leaderboardError + " Use Refresh to retry.");
            else if (board == null) Text(busy ? "Loading submissions…" : "Submissions are unavailable. Use Refresh to retry.");
            else
            {
                if (board.ordering != "submittedAtDescending") Text("Unsupported submission ordering.");
                else if (board.items == null || board.items.Length == 0) Text("No completed runs submitted yet. A run appears after completing this challenge and submitting its report.");
                else foreach (var run in board.items)
                {
                    GUILayout.BeginVertical(GUI.skin.box);
                    Text(run.participantLabel + " — " + (run.official && run.serverDecision != null && run.serverDecision.status == "checked" ? "Official · server-checked" : run.serverDecision != null ? "Checks: " + run.serverDecision.status : run.status));
                    if (run.metrics != null)
                    {
                        var metrics = run.metrics;
                        Text("Real " + DisplayTime.Format(run.rankedRealElapsedSeconds ?? metrics.realElapsedSeconds) + " | Game " + DisplayTime.Format(metrics.inGameElapsedSeconds) + " | Seed " + metrics.seed);
                        if (metrics.setup != null) Text("Target: " + metrics.setup.targetTemplateName);
                        var cap = metrics.setup == null ? metrics.deltaVLimitMps : metrics.setup.deltaVLimitMps;
                        var budget = metrics.setup == null ? metrics.budgetLimitFunds : metrics.setup.budgetLimitFunds;
                        var tier = metrics.setup == null ? metrics.budgetTier : metrics.setup.budgetTier;
                        Text("Sea-level Δv " + metrics.craftDeltaVMps.ToString("F0") + " / " + cap.ToString("F0") + " m/s | Cost " + metrics.craftCostFunds.ToString("F0") + " / " + budget.ToString("F0") + " Funds (" + tier + ")");
                        if (metrics.completion != null)
                            Text(metrics.completion.@event == "docked"
                                ? "Docked at Kerbin | Player port " + metrics.completion.playerPortFlightId + " | Target port " + metrics.completion.targetPortFlightId
                                : "Flag " + metrics.completion.flagName + " | Kerbal " + metrics.completion.kerbalName);
                    }
                    else Text("Run measurements were not reported.");
                    Text("Submitted " + run.submittedAt);
                    GUILayout.EndVertical();
                }
            }
        }

        private void DrawHeadToHead()
        {
            Text("Head to Head");
            if (!onlineMode || connectedAccount == null || client == null)
            { Text("Connect your account in Settings to create or join a match."); return; }
            Text("Both pilots race the same seed. First server-checked finish wins.");
            if (matchNotice.Length > 0) Text(matchNotice);
            var controller = ChallengeRunController.Instance;
            if (match == null)
            {
                GUI.enabled = !busy && !matchStarting && controller != null && !controller.HasRun;
                Text("Choose a challenge to host");
                Challenge hostChallenge = Array.Find(challenges, item => item.id == matchChallengeId) ?? selected;
                foreach (var challenge in challenges)
                {
                    bool chosen = hostChallenge != null && hostChallenge.id == challenge.id && hostChallenge.version == challenge.version;
                    if (GUILayout.Button((chosen ? "> " : "") + challenge.displayName))
                    {
                        hostChallenge = challenge;
                        matchChallengeId = challenge.id;
                    }
                }
                Text("The server draws one random seed for both pilots.");
                GUI.enabled = GUI.enabled && hostChallenge != null;
                if (GUILayout.Button("Create match")) StartCoroutine(CreateMatch(hostChallenge));
                GUI.enabled = !busy && !matchStarting && controller != null && !controller.HasRun;
                Text("Match code");
                matchCode = GUILayout.TextField(matchCode, 64);
                if (GUILayout.Button("Paste match code")) matchCode = (GUIUtility.systemCopyBuffer ?? "").Trim();
                if (GUILayout.Button("Join match")) StartCoroutine(JoinMatch());
                GUI.enabled = true;
                return;
            }
            GUILayout.BeginVertical(GUI.skin.box);
            Text("Match code: " + (string.IsNullOrEmpty(match.joinCode) ? match.matchId : match.joinCode));
            if (GUILayout.Button("Copy match code")) GUIUtility.systemCopyBuffer = string.IsNullOrEmpty(match.joinCode) ? match.matchId : match.joinCode;
            var matchChallenge = Array.Find(challenges, item => item.id == match.challengeId && item.version == match.challengeVersion);
            Text("Challenge: " + (matchChallenge?.displayName ?? match.challengeId) + " | Seed " + match.seed);
            Text("Ties: game time, Δv, then cost.");
            if (match.parameters != null)
                Text("Budget " + match.parameters.budgetLimitFunds.ToString("N0") + " Funds | Sea-level Δv cap " + match.parameters.deltaVLimitMps.ToString("N0") + " m/s");
            Text("Match status: " + match.status);
            if (match.status == "countdown" && !string.IsNullOrEmpty(match.startAtUtc)) Text("Start scheduled: " + match.startAtUtc + " (server UTC)");
            if (match.players != null) foreach (var player in match.players)
                if (player != null && player.account != null)
                {
                    Text(player.account.username + " — " + (player.ready ? "ready" : "not ready") + " | " + (player.resultStatus ?? "pending"));
                    if (player.inGameElapsedSeconds.HasValue && player.launchDeltaVMps.HasValue && player.craftCostFunds.HasValue)
                        Text("Game " + DisplayTime.Format(player.inGameElapsedSeconds.Value) + " | Δv " + player.launchDeltaVMps.Value.ToString("F1") + " m/s | " + player.craftCostFunds.Value.ToString("F1") + " Funds");
                }
            if (!string.IsNullOrEmpty(match.outcome)) Text("Result: " + match.outcome);
            GUI.enabled = !busy && !matchStarting && (match.status == "ready" || match.status == "waiting");
            if (GUILayout.Button("Ready")) StartCoroutine(ReadyMatch());
            GUI.enabled = !busy && !matchStarting;
            if (GUILayout.Button("Refresh match")) StartCoroutine(RefreshMatch());
            var ended = match.status == "completed" || match.status == "incomplete" || match.status == "unverified";
            if (ended && controller != null && !controller.HasRun && GUILayout.Button("Back to matches")) ClearMatch("Choose a challenge to start or join a match.");
            else if (!ended && (match.status == "waiting" || match.status == "ready" || match.status == "countdown") &&
                GUILayout.Button("Cancel lobby")) StartCoroutine(CancelMatchLobby());
            if (match != null && ended &&
                controller != null && !controller.HasRun && GUILayout.Button("Create or join rematch")) StartCoroutine(Rematch());
            GUI.enabled = true;
            Text("When both pilots are ready, the server starts a short countdown and the challenge opens automatically.");
            GUILayout.EndVertical();
        }

        private void ClearMatch(string notice)
        {
            match = null;
            matchCode = "";
            matchNotice = notice;
            scroll = Vector2.zero;
        }

        private IEnumerator CancelMatchLobby()
        {
            if (busy || matchStarting || client == null || match == null) yield break;
            var id = match.matchId;
            busy = true;
            ApiReply<HeadToHeadMatch> reply = null;
            try { yield return client.CancelMatchLobby(id, value => reply = value); }
            finally { busy = false; }
            if (match == null || match.matchId != id) yield break;
            if (reply == null || !reply.Success)
            { matchNotice = reply == null ? "Could not close the lobby. Retry while connected." : reply.Error; yield break; }
            if (reply.Value.status != "completed" && reply.Value.status != "incomplete" && reply.Value.status != "unverified")
            { matchNotice = "The server did not close this lobby. Refresh and try again."; yield break; }
            ClearMatch("Lobby closed. Choose a challenge to start or join a match.");
        }

        private IEnumerator CreateMatch(Challenge challenge)
        {
            if (busy || client == null || challenge == null) yield break;
            busy = true; ApiReply<HeadToHeadMatch> reply = null;
            yield return client.CreateMatch(challenge, value => reply = value);
            busy = false;
            if (reply == null || !reply.Success) { matchNotice = reply == null ? "Match request interrupted." : reply.Error; yield break; }
            match = reply.Value; matchCode = match.joinCode ?? match.matchId; matchNotice = "Share the match code with the other pilot.";
            WatchMatch();
        }

        private IEnumerator JoinMatch()
        {
            if (busy || client == null) yield break;
            var code = (matchCode ?? "").Trim();
            if (code.Length == 0) { matchNotice = "Enter a match code."; yield break; }
            busy = true; ApiReply<HeadToHeadMatch> reply = null;
            Guid id;
            if (Guid.TryParse(code, out id) && id != Guid.Empty) yield return client.JoinMatch(id.ToString(), value => reply = value);
            else yield return client.JoinMatchCode(code, value => reply = value);
            busy = false;
            if (reply == null || !reply.Success) { matchNotice = reply == null ? "Join request interrupted." : reply.Error; yield break; }
            match = reply.Value; matchCode = match.joinCode ?? match.matchId; matchNotice = "Joined match. Select Ready when you are prepared.";
            WatchMatch();
        }

        private IEnumerator Rematch()
        {
            if (busy || client == null || match == null) yield break;
            busy = true; ApiReply<HeadToHeadMatch> reply = null;
            yield return client.Rematch(match.matchId, value => reply = value);
            busy = false;
            if (reply == null || !reply.Success) { matchNotice = reply == null ? "Rematch request interrupted." : reply.Error; yield break; }
            match = reply.Value; matchCode = match.joinCode ?? match.matchId;
            matchNotice = "Fresh seed. Share the code and ready up.";
            WatchMatch();
        }

        private IEnumerator ReadyMatch()
        {
            if (busy || client == null || match == null) yield break;
            var installError = ChallengeRunController.OfficialInstallError();
            if (installError != null) { matchNotice = installError; yield break; }
            busy = true; ApiReply<HeadToHeadMatch> reply = null;
            yield return client.ReadyMatch(match.matchId, value => reply = value);
            busy = false;
            if (reply == null || !reply.Success) { matchNotice = reply == null ? "Ready request interrupted." : reply.Error; yield break; }
            match = reply.Value; matchNotice = "Ready. Waiting for the server start."; WatchMatch();
        }

        private IEnumerator RefreshMatch()
        {
            if (busy || client == null || match == null) yield break;
            var id = match.matchId; busy = true; ApiReply<HeadToHeadMatch> reply = null;
            yield return client.Match(id, value => reply = value);
            busy = false;
            if (reply == null || !reply.Success) { matchNotice = reply == null ? "Match refresh interrupted." : reply.Error; yield break; }
            if (match != null && match.matchId == id) match = reply.Value;
        }

        private void WatchMatch()
        {
            if (!matchWatching) StartCoroutine(WatchMatchLoop());
            if (!matchPresenceRunning) StartCoroutine(MatchPresenceLoop());
        }

        private IEnumerator MatchPresenceLoop()
        {
            matchPresenceRunning = true;
            try
            {
                while (onlineMode && match != null && client != null)
                {
                    if (match.status == "completed" || match.status == "unverified" || match.status == "incomplete") yield break;
                    if (match.status == "running" || match.status == "finishing")
                    {
                        var id = match.matchId;
                        ApiReply<HeadToHeadMatch> reply = null;
                        yield return client.MatchPresence(id, value => reply = value);
                        if (reply != null && !reply.Success && match != null && match.matchId == id)
                            matchNotice = "Connection interrupted. Waiting for the server…";
                    }
                    yield return new WaitForSecondsRealtime(5f);
                }
            }
            finally { matchPresenceRunning = false; }
        }

        public void RequestMatchForfeit(Action onSuccess = null)
        {
            if (!matchForfeiting && match != null && client != null) StartCoroutine(ForfeitMatch(onSuccess));
        }

        private IEnumerator ForfeitMatch(Action onSuccess)
        {
            matchForfeiting = true;
            try
            {
                var id = match.matchId;
                ApiReply<HeadToHeadMatch> reply = null;
                yield return client.ForfeitMatch(id, value => reply = value);
                if (reply == null || !reply.Success)
                {
                    matchNotice = reply == null ? "Forfeit request interrupted; retry while connected." : reply.Error;
                    var controller = ChallengeRunController.Instance;
                    if (controller != null) controller.SetMatchLiveStatus(matchNotice);
                    yield break;
                }
                if (match != null && match.matchId == id)
                {
                    match = reply.Value;
                    onSuccess?.Invoke();
                }
            }
            finally { matchForfeiting = false; }
        }

        private string MatchResultText()
        {
            if (match.status == "completed")
            {
                if (string.IsNullOrEmpty(match.winnerUserId)) return "Undefined tie. No win or loss.";
                if (connectedAccount != null && match.winnerUserId == connectedAccount.userId) return "You won. Match result saved.";
                if (match.players != null) foreach (var player in match.players)
                    if (player != null && player.account != null && player.account.userId == match.winnerUserId)
                        return player.account.username + " won. Your round has ended.";
                return "Your opponent won. Your round has ended.";
            }
            if (match.status == "unverified") return "Checks incomplete. No win or loss.";
            if (match.outcome == "server-error") return "Server error. The round was cancelled with no win or loss.";
            if (match.status == "incomplete") return match.outcome == "missed-start"
                ? "A pilot missed the start. No win or loss." : "Round ended without a winner.";
            return match.status == "finishing" ? "Server finalizing the result…" : "Waiting for a verified finish.";
        }

        private IEnumerator WatchMatchLoop()
        {
            matchWatching = true;
            var startedHere = false;
            try
            {
                while (onlineMode && match != null && client != null)
                {
                    var controller = ChallengeRunController.Instance;
                    if (controller != null && controller.HasRun && startedHere)
                    {
                        var result = MatchResultText();
                        controller.SetMatchLiveStatus(result);
                        if (match.status == "completed" || match.status == "unverified" || match.status == "incomplete")
                        {
                            MatchPlayer localPlayer = null;
                            if (connectedAccount != null && match.players != null) foreach (var player in match.players)
                                if (player != null && player.account != null && player.account.userId == connectedAccount.userId)
                                    localPlayer = player;
                            matchNotice = result;
                            controller.FinishMatchRound(result, localPlayer);
                            yield break;
                        }
                        yield return new WaitForSecondsRealtime(2f);
                        if (!busy && match != null && client != null) yield return RefreshMatch();
                        continue;
                    }
                    // Continue watching after this player leaves a completed local
                    // run so the result can still appear in the menu.
                    if (startedHere)
                    {
                        if (match.status == "completed" || match.status == "unverified" || match.status == "incomplete")
                        {
                            matchNotice = MatchResultText();
                            yield break;
                        }
                        yield return new WaitForSecondsRealtime(2f);
                        if (!busy && match != null && client != null) yield return RefreshMatch();
                        continue;
                    }
                    if (controller != null && controller.HasRun) yield break;
                    var state = match.status;
                    if (state == "completed" || state == "unverified" || state == "incomplete")
                    {
                        matchNotice = MatchResultText();
                        yield break;
                    }
                    if (state == "running" && !busy && !matchStarting)
                    {
                        if (controller == null) { matchNotice = "Challenge controller is unavailable; create a new match."; yield break; }
                        var installError = ChallengeRunController.OfficialInstallError();
                        if (installError != null) { matchNotice = installError; yield break; }
                        matchStarting = true;
                        var id = match.matchId;
                        var issuingTimer = System.Diagnostics.Stopwatch.StartNew();
                        ApiReply<AttemptIssued> reply = null;
                        yield return client.MatchAttempt(id, ChallengeRunController.ClientVersion, value => reply = value);
                        if (reply == null || !reply.Success) matchNotice = reply == null ? "Match start interrupted." : reply.Error;
                        else if (match == null || match.matchId != id || reply.Value.matchId != id || !AttemptClientPolicy.SameParameters(match.parameters, reply.Value.parameters))
                        { controller.DiscardIssuedAttempt(reply.Value, apiUrl); matchNotice = "Match setup differs from the server-issued run. Create a new match."; yield break; }
                        else
                        {
                            DateTimeOffset serverNow, serverStart;
                            var raceElapsed = DateTimeOffset.TryParse(match.serverNowUtc, out serverNow) && DateTimeOffset.TryParse(match.startAtUtc, out serverStart)
                                ? Math.Max(0, (serverNow - serverStart).TotalSeconds) + issuingTimer.Elapsed.TotalSeconds : 0;
                            var error = controller.StartMatchAttempt(reply.Value, apiUrl, token, connectedAccount,
                                match.resultPolicy != null && match.resultPolicy.version == "match-first-eligible-v1" ? "verified" : match.winClock, raceElapsed);
                            matchNotice = error ?? "Starting head-to-head run…";
                            if (error == null) { visible = false; matchStarting = false; startedHere = true; continue; }
                            yield break;
                        }
                        matchStarting = false;
                    }
                    yield return new WaitForSecondsRealtime(2f);
                    if (!busy && match != null && client != null) yield return RefreshMatch();
                }
            }
            finally { matchStarting = false; matchWatching = false; }
        }

        private void DrawSettings()
        {
            var controller = ChallengeRunController.Instance;
            var canChange = !busy && !testingLatency && (controller == null || !controller.HasRun);
            Text("Mode");
            var selectedMode = GUILayout.Toolbar(draftOnline ? 1 : 0, new[] { "Offline practice", "Online account" });
            draftOnline = selectedMode == 1;
            if (draftOnline)
            {
                Text("Server URL");
                draftUrl = GUILayout.TextField(draftUrl, 256);
                if (packagedServerUrl != null && !string.Equals(draftUrl, packagedServerUrl, StringComparison.OrdinalIgnoreCase)
                    && GUILayout.Button("Use LAN ZIP server address")) draftUrl = packagedServerUrl;
                GUI.enabled = canChange;
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Paste server URL"))
                {
                    var copiedUrl = (GUIUtility.systemCopyBuffer ?? "").Trim();
                    if (copiedUrl.Length > 0) draftUrl = copiedUrl;
                    latencyResult = "";
                }
                if (GUILayout.Button("Test server latency")) StartCoroutine(TestServerLatency(draftUrl));
                GUILayout.EndHorizontal();
                GUI.enabled = true;
                if (!string.IsNullOrEmpty(latencyResult)) Text(latencyResult);
                Text("Account token from the server website");
                draftToken = GUILayout.PasswordField(draftToken, '*', 128);
                if (GUILayout.Button("Paste token from clipboard")) draftToken = (GUIUtility.systemCopyBuffer ?? "").Trim();
                Text("Get the server URL and client token from your Pilot account page.");
                Text("One account is connected at a time. Connecting a different account replaces this installation's saved token.");
                GUI.enabled = canChange && !string.IsNullOrEmpty(token);
                if (GUILayout.Button("Disconnect and forget this account")) ForgetAccount();
                GUI.enabled = true;
            }
            else Text("Play both challenges without connecting. Offline runs cannot be authenticated or submitted to an online leaderboard.");
            GUI.enabled = canChange;
            if (GUILayout.Button(draftOnline ? "Save and connect" : "Use offline practice")) StartCoroutine(ApplySettings());
            GUI.enabled = true;
            if (controller != null && controller.HasRun) Text("Finish the current run before changing connection settings.");
        }

        private IEnumerator TestServerLatency(string url)
        {
            string origin;
            var error = OnlineSettings.ValidateUrl(url, out origin);
            if (error != null) { latencyResult = error; yield break; }

            testingLatency = true;
            var samples = new double[5];
            try
            {
                using (var probe = new RankedApiClient(origin))
                {
                    for (var i = 0; i < samples.Length; i++)
                    {
                        latencyResult = $"Testing {origin} ({i + 1}/{samples.Length})…";
                        ApiReply<Health> health = null;
                        var timer = System.Diagnostics.Stopwatch.StartNew();
                        yield return probe.Ready(reply =>
                        {
                            timer.Stop();
                            health = reply;
                        });
                        if (health == null || !health.Success || health.Value.apiVersion != "1" || health.Value.status != "ready")
                        {
                            latencyResult = $"Test stopped after {i}/{samples.Length} replies from {origin}. " +
                                (health?.Error ?? "Server readiness could not be confirmed.");
                            yield break;
                        }
                        samples[i] = timer.Elapsed.TotalMilliseconds;
                        if (i + 1 < samples.Length) yield return new WaitForSecondsRealtime(0.25f);
                    }
                }
                Array.Sort(samples);
                latencyResult = $"API response from {origin}: {samples[2]:0} ms median ({samples[0]:0}–{samples[4]:0} ms, 5/5 replies).";
            }
            finally { testingLatency = false; }
        }

        private void ForgetAccount()
        {
            try
            {
                if (!string.IsNullOrEmpty(tokenPath) && File.Exists(tokenPath)) File.Delete(tokenPath);
            }
            catch (Exception) { message = "Could not remove the saved account token."; return; }
            token = draftToken = "";
            onlineMode = draftOnline = false;
            LoadOfflineCatalog();
            try { SaveConnectionSettings(false, apiUrl); message = "Account disconnected on this installation. Revoke its token on the website if it should no longer work."; }
            catch (Exception) { message = "Account disconnected, but the offline preference could not be saved."; }
        }

        private void SaveConnectionSettings(bool online, string url)
        {
            var directory = Path.GetDirectoryName(settingsPath);
            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
            var config = File.Exists(settingsPath) ? ConfigNode.Load(settingsPath) : new ConfigNode("KSPSR");
            if (config == null) throw new IOException("Settings file could not be read.");
            var uri = new Uri(url);
            config.SetValue("mode", online ? "online" : "offline", true);
            config.SetValue("apiScheme", uri.Scheme, true);
            config.SetValue("apiHost", uri.Host, true);
            config.SetValue("apiPort", uri.Port.ToString(), true);
            config.Save(settingsPath);
        }

        private IEnumerator ApplySettings()
        {
            busy = true;
            if (!draftOnline)
            {
                string failure = null;
                try { SaveConnectionSettings(false, apiUrl); }
                catch (Exception) { failure = "Could not save offline settings."; }
                if (failure != null) { message = failure; busy = false; yield break; }
                onlineMode = false; message = "Offline practice selected.";
                LoadOfflineCatalog();
                yield break;
            }
            string normalized;
            var error = OnlineSettings.ValidateUrl(draftUrl, out normalized);
            if (error != null || !OnlineSettings.ValidToken(draftToken))
            { message = error ?? "Enter a valid account token from the server website."; busy = false; yield break; }
            RankedApiClient candidate = null;
            try
            {
                candidate = new RankedApiClient(normalized, draftToken);
                ApiReply<Health> health = null;
                yield return candidate.Ready(reply => health = reply);
                if (health == null || !health.Success || health.Value.status != "ready" || health.Value.apiVersion != "1")
                { message = health == null ? "Server connection was interrupted." : (health.Error ?? "Server is not ready."); yield break; }
                ApiReply<AccountIdentity> identity = null;
                yield return candidate.AccountMe(reply => identity = reply);
                Guid id;
                if (identity == null || !identity.Success || !Guid.TryParse(identity.Value.userId, out id) || id == Guid.Empty || string.IsNullOrWhiteSpace(identity.Value.username))
                { message = identity == null ? "Account connection was interrupted." : (identity.Error ?? "The server returned an invalid account."); yield break; }
                string failure = null;
                try { OnlineSettings.SaveToken(tokenPath, draftToken); SaveConnectionSettings(true, normalized); }
                catch (Exception) { failure = "Could not save the account token and settings securely on this computer."; }
                if (failure != null) { message = failure; yield break; }
                if (client != null) client.Dispose();
                client = candidate; candidate = null;
                apiUrl = normalized; draftUrl = normalized; token = draftToken; onlineMode = true; connectedAccount = identity.Value;
                yield return Refresh();
                if (connectedAccount != null) message = "Connected to pilot " + connectedAccount.username + ".";
            }
            finally { if (candidate != null) candidate.Dispose(); busy = false; }
        }

        public void OnDestroy()
        {
            if (instance != this) return;
            if (client != null) client.Dispose();
            StopAllCoroutines();
            instance = null;
        }
    }
}
