using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace Kspsr.KspMod
{
    // Created before any save is loaded; the same panel also serves Space Center.
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed partial class ChallengePanel : MonoBehaviour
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
        private bool multiplayer, fetchingStandings;
        private int resultsView;
        private static readonly string[] ResultViews = { "All Pilots", "My Runs", "Local Archive" };
        private string standingsUpdated;
        private bool keepPersonalResults = true;
        private System.Collections.Generic.List<PersonalResult> personalResults;
        private int personalPage;
        internal bool KeepPersonalResults => keepPersonalResults;
        internal void RefreshPersonalResults() { personalResults = null; }
        private float nextStandings;
        private MatchStanding[] standings;
        private string standingsError;
        private RankedApiClient standingsClient;
        private bool ShowingStandings => tab == 1 && multiplayer;
        private RunRecord expandedRun;
        private string connection = "Not connected";
        private string message = "";
        private bool confirmActiveSoloDiscard;
        private string leaderboardError = "";
        private string setupError = "";
        private string seedText = "";
        private string participant = "Local pilot";
        // Display only. Offline practice still uses the editable local label for exports.
        private string savedPilot = "";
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
        private const string SpaceCenterLock = "KSPSR.TimedChallenges";
        private bool spaceCenterLocked;
        private bool visible;
        private bool busy;
        private bool catalogLoaded;
        private ChallengeSkin theme;
        private static readonly string[] Tabs = { "Challenges", "Leaderboard", "Head to Head", "Account" };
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
                    onlineMode = false; // Consent expires when KSP closes.
                    participant = config.GetValue("participantLabel") ?? participant;
                    keepPersonalResults = !string.Equals(config.GetValue("keepPersonalResults"), "false", StringComparison.OrdinalIgnoreCase);
                    if (File.Exists(tokenPath)) savedPilot = config.GetValue("savedPilot") ?? "";
                    preferredChallengeId = config.GetValue("challengeId") ?? "";
                    var versionText = config.GetValue("challengeVersion");
                    if (versionText != null && (!int.TryParse(versionText, out preferredVersion) || preferredVersion < 0)) throw new InvalidOperationException("challengeVersion must be 0 (latest) or a positive version.");
                }
                draftUrl = apiUrl;
                draftOnline = onlineMode;
                if (File.Exists(tokenPath)) { token = OnlineSettings.LoadToken(tokenPath); draftToken = token; }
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
            RefreshPersonalResults();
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
            { connection = "Account required"; message = "Enter a server URL and account token in Account."; busy = false; yield break; }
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
            if (savedPilot != connectedAccount.username)
            {
                savedPilot = connectedAccount.username;
                try { SaveConnectionSettings(true, apiUrl); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                { message = "Could not remember the pilot for offline practice."; }
            }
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
                message = "";
                if (selected.id == "first-dock") setupError = DockingTargetSetup.CheckAvailability(parameters) ?? "";
            }
            catch (Exception exception)
            {
                parameters = null;
                message = "Could not prepare offline challenge: " + AttemptClientPolicy.SafeError(exception.Message);
            }
        }

        internal bool IsOpen { get { return visible && (ChallengeRunController.Instance == null || !ChallengeRunController.Instance.IsPreparingTarget); } }
        internal void Open() { visible = true; }
        public void ShowMessage(string value) { message = value ?? ""; Open(); }

        private void LateUpdate()
        {
            UpdatePrivacyButton();
            if (standingsClient != client || !onlineMode)
            {
                standingsClient = client;
                standings = null;
                standingsError = null;
                nextStandings = 0;
            }
            if (!IsOpen || !ShowingStandings) nextStandings = 0;
            else if (onlineMode && client != null && !fetchingStandings && Time.realtimeSinceStartup >= nextStandings)
                StartCoroutine(LoadStandings(client));

            bool lockCenter = HighLogic.LoadedScene == GameScenes.SPACECENTER && IsOpen;
            if (spaceCenterLocked == lockCenter) return;
            if (lockCenter) InputLockManager.SetControlLock(ControlTypes.KSC_ALL, SpaceCenterLock);
            else InputLockManager.RemoveControlLock(SpaceCenterLock);
            spaceCenterLocked = lockCenter;
        }

        public void OnGUI()
        {
            bool title = HighLogic.LoadedScene == GameScenes.MAINMENU;
            if (!title && HighLogic.LoadedScene != GameScenes.SPACECENTER) return;
            if (ChallengeRunController.Instance != null && ChallengeRunController.Instance.IsPreparingTarget) return;
            var previousSkin = GUI.skin;
            var previousEnabled = GUI.enabled;
            var previousMatrix = GUI.matrix;
            try
            {
                GUI.skin = HighLogic.Skin;
                if (!visible && (!title || !TimedChallengesMenu.Installed) &&
                    GUI.Button(new Rect(10, 80, 165, 32), "Timed Challenges")) Open();
                if (!visible) return;
                if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
                {
                    visible = false;
                    Event.current.Use();
                    return;
                }

                if (theme == null) theme = new ChallengeSkin(HighLogic.Skin);
                GUI.skin = theme.Skin;
                const float width = 1020, height = 630;
                float scale = Mathf.Min(Screen.width / 1080f, Screen.height / 680f,
                    Mathf.Max(GameSettings.UI_SCALE, Screen.height / 1000f));
                GUI.matrix = Matrix4x4.TRS(new Vector3((Screen.width - width * scale) / 2,
                    (Screen.height - height * scale) / 2, 0), Quaternion.identity, new Vector3(scale, scale, 1));
                GUILayout.BeginArea(new Rect(0, 0, width, height), theme.Frame);
                Draw(title);
                GUILayout.EndArea();
            }
            finally { GUI.matrix = previousMatrix; GUI.skin = previousSkin; GUI.enabled = previousEnabled; }
        }

        private static void Text(string value) { GUILayout.Label(value ?? ""); }

        private void Draw(bool title)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Timed Challenges", theme.Title, GUILayout.Height(52));
            GUILayout.FlexibleSpace();
            GUILayout.BeginVertical(GUILayout.Width(470));
            string pilot = connectedAccount?.username ?? (savedPilot.Length > 0 ? savedPilot : participant);
            GUILayout.Label("Pilot: " + (string.IsNullOrWhiteSpace(pilot) ? "Local pilot" : pilot), theme.Pilot, GUILayout.ExpandWidth(true));
            GUILayout.Label(busy ? "Loading…" : connection, theme.Status, GUILayout.ExpandWidth(true));
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
            var nextTab = GUILayout.Toolbar(tab, Tabs, theme.Tab);
            if (nextTab != tab)
            {
                GUI.FocusControl(null);
                tab = nextTab;
                scroll = Vector2.zero;
            }
            GUILayout.Space(12);
            GUILayout.BeginHorizontal(GUILayout.Height(398));
            if (tab < 2)
            {
                GUILayout.BeginVertical(theme.Sidebar, GUILayout.Width(242), GUILayout.Height(398));
                GUI.enabled = !busy;
                if (tab == 1)
                {
                    if (GUILayout.Toggle(multiplayer, "Multiplayer", theme.Choice, GUILayout.Height(46)) && !multiplayer)
                    {
                        multiplayer = true;
                        scroll = Vector2.zero;
                    }
                    GUILayout.Space(10);
                    Text("Solo challenges");
                }
                foreach (var challenge in challenges)
                {
                    bool chosen = !ShowingStandings && selected != null && challenge.id == selected.id && challenge.version == selected.version;
                    if (GUILayout.Toggle(chosen, challenge.displayName, theme.Choice, GUILayout.Height(46)) && !chosen)
                    {
                        multiplayer = false;
                        personalPage = 0;
                        StartCoroutine(Select(challenge));
                    }
                }
                GUI.enabled = true;
                if (challenges.Length == 0)
                    Text(busy ? "Loading challenges…" : catalogLoaded ? "No challenges available." : "Challenge list unavailable.");
                GUILayout.EndVertical();
                GUILayout.Space(18);
            }
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(398));
            if (message.Length > 0) Text(message);
            if (tab == 0) DrawActiveSoloRecovery();
            if (tab == 3) DrawSettings();
            else if (ShowingStandings) DrawStandings();
            else if (tab == 2) DrawHeadToHead();
            else
            {
                if (tab == 0) DrawMode();
                if (selected != null)
                {
                    GUILayout.Space(6);
                    GUILayout.Label(selected.displayName, theme.Heading);
                    if (tab == 0) DrawChallenge();
                    else DrawLeaderboard();
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndHorizontal();
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(title ? "Back to Main Menu" : "Close", GUILayout.Width(200), GUILayout.Height(44)))
                visible = false;
            GUI.enabled = !busy && (!onlineMode || client != null);
            if (ShowingStandings) GUI.enabled = onlineMode && client != null && !fetchingStandings;
            if (GUILayout.Button("Refresh", GUILayout.Width(115), GUILayout.Height(44)))
            {
                if (ShowingStandings) nextStandings = 0;
                else StartCoroutine(Refresh());
            }
            GUI.enabled = true;
            GUILayout.Space(12);
            GUILayout.Label("KSPSR v" + typeof(ChallengePanel).Assembly.GetName().Version.ToString(3), GUILayout.Height(44));
            GUILayout.FlexibleSpace();
            if (tab == 0 && selected != null) DrawStart();
            if (tab == 3)
            {
                GUI.enabled = CanChangeSettings && (!draftOnline || (consent && !onlineMode));
                if (GUILayout.Button(draftOnline ? "Save and Connect" : "Use Offline Practice", theme.Primary,
                    GUILayout.Width(305), GUILayout.Height(44))) StartCoroutine(ApplySettings());
                GUI.enabled = true;
            }
            GUILayout.EndHorizontal();
        }

        private void DrawMode()
        {
            GUI.enabled = CanChangeSettings;
            var runType = GUILayout.Toolbar(onlineMode ? 1 : 0, new[] { "Offline Practice", "Official Run" });
            GUI.enabled = true;
            if ((runType == 1) == onlineMode) return;
            draftOnline = runType == 1;
            if (draftOnline && (!consent || !OnlineSettings.ValidToken(draftToken)))
            {
                tab = 3;
                scroll = Vector2.zero;
                message = "Connect your pilot account to start an official run.";
            }
            else StartCoroutine(ApplySettings());
        }

        private void DrawChallenge()
        {
            var presentation = selected.rules?.presentation;
            if (presentation?.steps == null)
            {
                Text("The challenge brief is unavailable. Refresh the catalog before starting.");
                return;
            }
            Text(presentation.objective);
            Text(presentation.limits);
            GUILayout.Space(5);
            showChallengeDetails = GUILayout.Toggle(showChallengeDetails, "Challenge Details", GUILayout.Width(220));
            if (showChallengeDetails)
            {
                foreach (var step in presentation.steps) Text("• " + step);
                Text(presentation.timing);
            }
            if (!SupportedChallenge) { Text("This build cannot start this challenge."); return; }
            if (onlineMode) Text(selected.id == PlaneRaceRules.Id
                ? "The server draws a seed when you start. Your budget and part limit appear in the SPH."
                : "The server draws a seed when you start. Your budget and delta-v limits appear in the VAB.");
            else DrawPracticeSeed(selected.id == "first-dock");
            var keep = GUILayout.Toggle(keepPersonalResults, "Save my finishes to Local Archive on this computer");
            if (keep != keepPersonalResults)
            {
                keepPersonalResults = keep;
                SaveParticipant();
            }
            var controller = ChallengeRunController.Instance;
            if (controller == null) Text("Challenge controller is not ready.");
            else if (controller.HasRun) Text("Finish or abandon the current run before starting another.");
        }

        private bool SupportedChallenge { get { return selected.id == "mun-flag" || selected.id == "first-dock" || selected.id == PlaneRaceRules.Id; } }

        private void DrawStart()
        {
            var controller = ChallengeRunController.Instance;
            GUI.enabled = !busy && controller != null && !controller.HasRun && SupportedChallenge &&
                selected.rules?.presentation?.steps != null &&
                (onlineMode ? connectedAccount != null : parameters != null && setupError.Length == 0);
            if (GUILayout.Button(onlineMode ? "Start Official Run" : "Start Practice Run", theme.Primary,
                GUILayout.Width(305), GUILayout.Height(44)))
            {
                if (onlineMode) StartCoroutine(StartAuthorized(controller));
                else
                {
                    SaveParticipant();
                    var error = controller.StartOffline(parameters, participant);
                    message = error ?? "";
                    if (error == null) visible = false;
                }
            }
            GUI.enabled = true;
        }

        private void DrawActiveSoloRecovery()
        {
            var controller = ChallengeRunController.Instance;
            if (onlineMode && connectedAccount != null && controller != null && !controller.HasRun &&
                message.IndexOf("This pilot already has an active run", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (!confirmActiveSoloDiscard && GUILayout.Button("Discard previous active solo attempt")) confirmActiveSoloDiscard = true;
                if (confirmActiveSoloDiscard)
                {
                    Text("Discard your active solo attempt, including one running on another device?");
                    if (GUILayout.Button("Confirm discard active solo attempt")) StartCoroutine(DiscardActiveSolo());
                    if (GUILayout.Button("Keep active attempt")) confirmActiveSoloDiscard = false;
                }
            }
        }

        private IEnumerator DiscardActiveSolo()
        {
            if (busy || client == null || ChallengeRunController.Instance == null || ChallengeRunController.Instance.HasRun) yield break;
            busy = true;
            ApiReply<DiscardActiveSoloReply> reply = null;
            try
            {
                yield return client.DiscardActiveSolo(value => reply = value);
                confirmActiveSoloDiscard = false;
                message = reply != null && reply.Success
                    ? (reply.Value.discarded ? "Previous solo attempt discarded. You can start a new run." : "No active solo attempt found. An active match may still need to be finished or forfeited.")
                    : (reply == null ? "Discard request interrupted; try again." : reply.Error);
            }
            finally { busy = false; }
        }

        private void DrawPracticeSeed(bool docking)
        {
            GUI.enabled = !busy;
            GUILayout.Space(8);
            Text("Practice Seed  ·  Leave blank for a random seed");
            GUILayout.BeginHorizontal();
            var editedSeed = GUILayout.TextField(seedText, 10);
            if (editedSeed != seedText)
            {
                seedText = editedSeed;
                parameters = null;
                setupError = "";
                message = "";
            }
            if (GUILayout.Button("Preview Practice Limits", GUILayout.Width(255))) LoadPracticeParameters();
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            if (parameters != null)
            {
                GUILayout.Space(8);
                GUILayout.BeginHorizontal(GUI.skin.box);
                Text("Seed  " + parameters.seed);
                GUILayout.FlexibleSpace();
                Text("Budget  " + parameters.budgetLimitFunds.ToString("N0") + " Funds (" + parameters.budgetTier + ")");
                GUILayout.FlexibleSpace();
                if (parameters.challengeId == PlaneRaceRules.Id)
                {
                    Text("Part cap  " + parameters.partLimit);
                    Text(parameters.finishTarget.name + " · " + parameters.finishTarget.radiusM + " m finish radius · provisional terrain");
                }
                else Text("Sea-level Δv  " + parameters.deltaVLimitMps.ToString("N0") + " m/s");
                GUILayout.EndHorizontal();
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
                    message = error ?? "";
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
                config.SetValue("keepPersonalResults", keepPersonalResults ? "true" : "false", true);
                config.Save(settingsPath);
            }
            catch (Exception exception) { message = "Pilot label could not be saved locally: " + exception.Message; }
        }

        private void DrawConnect(string prompt)
        {
            Text(prompt);
            if (GUILayout.Button("Account", GUILayout.Width(210)))
            {
                draftOnline = true;
                tab = 3;
                scroll = Vector2.zero;
            }
        }

        private IEnumerator LoadStandings(RankedApiClient source)
        {
            fetchingStandings = true;
            try
            {
                ApiReply<MatchLeaderboard> reply = null;
                yield return source.Standings(value => reply = value);
                if (source != client || !onlineMode) yield break;
                nextStandings = Time.realtimeSinceStartup + 30;
                var data = reply?.Value;
                if (reply == null || !reply.Success || data?.items == null ||
                    data.ordering != "winsDescendingLossesAscending" ||
                    Array.Exists(data.items, row => string.IsNullOrWhiteSpace(row?.account?.username)))
                {
                    standingsError = reply?.Error ?? "Could not read multiplayer standings.";
                    yield break;
                }
                standings = data.items;
                standingsUpdated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                standingsError = null;
            }
            finally { fetchingStandings = false; }
        }

        private void DrawStandings()
        {
            GUILayout.Label("Multiplayer Leaderboard", theme.Heading);
            if (!onlineMode) { DrawConnect("Connect to view head-to-head standings."); return; }
            Text("Most wins, then fewest losses  ·  Updates every 30s");
            if (standings != null) Text("Last updated " + standingsUpdated + " local time");
            if (standingsError != null)
                Text(standingsError + (standings != null ? " Showing the last update." : " Use Refresh to retry."));
            else if (fetchingStandings || standings == null) Text("Updating standings…");
            if (standings == null) return;
            if (standings.Length == 0) { Text("No ranked matches recorded yet."); return; }
            StandingRow("#", "Pilot", "Wins", "Losses", "W/L", "Matches");
            int position = 0;
            foreach (var row in standings)
                StandingRow((++position).ToString(), row.account.username, row.wins.ToString(),
                    row.losses.ToString(), row.wins + ":" + row.losses, row.totalMatches.ToString());
        }

        private static void StandingRow(string rank, string pilot, string wins, string losses, string ratio, string total)
        {
            GUILayout.BeginHorizontal(GUI.skin.box);
            GUILayout.Label(rank, GUILayout.Width(40));
            GUILayout.Label(pilot, GUILayout.ExpandWidth(true));
            GUILayout.Label(wins, GUILayout.Width(65));
            GUILayout.Label(losses, GUILayout.Width(70));
            GUILayout.Label(ratio, GUILayout.Width(85));
            GUILayout.Label(total, GUILayout.Width(86));
            GUILayout.EndHorizontal();
        }

        private void DrawLeaderboard()
        {
            var view = GUILayout.Toolbar(resultsView, ResultViews);
            if (view != resultsView)
            {
                resultsView = view;
                personalPage = 0;
                scroll = Vector2.zero;
                RefreshPersonalResults();
            }
            if (resultsView != 0) { DrawPersonalResults(); return; }
            if (!onlineMode) { DrawConnect("Connect your pilot account to view online runs."); return; }
            Text(board?.ordering == "submittedAtDescending" ? "Completed runs · Newest first" : "Three fastest official finishes per pilot");
            if (leaderboardError.Length > 0) Text(leaderboardError + " Use Refresh to retry.");
            else if (board == null) Text(busy ? "Loading submissions…" : "Submissions are unavailable. Use Refresh to retry.");
            else
            {
                if (board.ordering != "submittedAtDescending" && board.ordering != "realElapsedAscending") Text("Unsupported submission ordering.");
                else if (board.items == null || board.items.Length == 0) Text("No completed runs submitted yet. A run appears after completing this challenge and submitting its report.");
                else foreach (var run in board.items)
                {
                    GUILayout.Space(5);
                    GUILayout.BeginVertical(GUI.skin.box);
                    GUILayout.BeginHorizontal();
                    Text(run.participantLabel + " — " + (run.official && run.serverDecision != null && run.serverDecision.status == "checked" ? "Official · server-checked" : run.serverDecision != null ? "Checks: " + run.serverDecision.status : run.status));
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button(expandedRun == run ? "Hide" : "Details", GUILayout.Width(96)))
                        expandedRun = expandedRun == run ? null : run;
                    GUILayout.EndHorizontal();
                    Text("Submitted " + RunHistory.DateLabel(run.submittedAt));
                    if (run.metrics != null)
                    {
                        var metrics = run.metrics;
                        Text("Real " + DisplayTime.Format(run.rankedRealElapsedSeconds ?? metrics.realElapsedSeconds) + " | Game " + DisplayTime.Format(metrics.inGameElapsedSeconds) + " | Seed " + metrics.seed);
                    }
                    else Text("Run measurements were not reported.");
                    if (expandedRun == run && run.metrics != null)
                    {
                        var metrics = run.metrics;
                        if (metrics.setup != null) Text("Target: " + metrics.setup.targetTemplateName);
                        var cap = metrics.setup == null ? metrics.deltaVLimitMps : metrics.setup.deltaVLimitMps;
                        var budget = metrics.setup == null ? metrics.budgetLimitFunds : metrics.setup.budgetLimitFunds;
                        var tier = metrics.setup == null ? metrics.budgetTier : metrics.setup.budgetTier;
                        if (selected.id == PlaneRaceRules.Id)
                            Text(metrics.craftPartCount + " / " + metrics.partLimit + " parts | Cost " + metrics.craftCostFunds.ToString("F0") + " / " + budget.ToString("F0") + " Funds");
                        else Text("Sea-level Δv " + metrics.craftDeltaVMps.ToString("F0") + " / " + cap.ToString("F0") + " m/s | Cost " + metrics.craftCostFunds.ToString("F0") + " / " + budget.ToString("F0") + " Funds (" + tier + ")");
                        if (metrics.completion != null)
                            Text(metrics.completion.@event == "docked"
                                ? "Docked at Kerbin | Player port " + metrics.completion.playerPortFlightId + " | Target port " + metrics.completion.targetPortFlightId
                                : "Flag " + metrics.completion.flagName + " | Kerbal " + metrics.completion.kerbalName);
                    }
                    GUILayout.EndVertical();
                }
            }
        }

        private void DrawPersonalResults()
        {
            if (personalResults == null) personalResults = PersonalRuns.Read();
            bool mine = resultsView == 1;
            var pilot = connectedAccount?.username ?? savedPilot;
            var results = RunHistory.Select(personalResults, selected.id, participant, pilot,
                mine, connectedAccount == null ? null : board?.items);
            if (mine)
            {
                Text("My finishes  ·  Fastest first  ·  " + (string.IsNullOrEmpty(pilot) ? participant : pilot));
                if (connectedAccount == null) Text("Local results only. Connect in Account to include ranked finishes.");
                else if (leaderboardError.Length > 0) Text(leaderboardError + " Showing local results only.");
                else if (board == null) Text(busy ? "Loading online results…" : "Online results unavailable.");
                else Text("Local saves and up to three ranked finishes from the top 100.");
            }
            else Text("All pilots saved on this computer  ·  Fastest first");
            if (results.Count == 0) { Text("No matching finishes for this challenge."); return; }
            const int pageSize = 15;
            personalPage = Math.Min(personalPage, (results.Count - 1) / pageSize);
            for (int i = personalPage * pageSize; i < Math.Min(results.Count, (personalPage + 1) * pageSize); i++)
            {
                var row = results[i];
                var item = row.Result;
                GUILayout.BeginVertical(GUI.skin.box);
                Text(row.Source + "  ·  " + RunHistory.DateLabel(item.finishedAt));
                Text(item.pilot + " · " + (item.official ? "Official · server-checked" : item.mode) + " · Seed " + item.seed);
                Text("Real " + DisplayTime.Format(item.realSeconds) + " | Game " + DisplayTime.Format(item.gameSeconds));
                GUILayout.EndVertical();
            }
            GUILayout.BeginHorizontal();
            GUI.enabled = personalPage > 0;
            if (GUILayout.Button("Previous")) personalPage--;
            GUI.enabled = (personalPage + 1) * pageSize < results.Count;
            if (GUILayout.Button("Next")) personalPage++;
            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }

        private void DrawHeadToHead()
        {
            GUILayout.Label("Head to Head", theme.Heading);
            if (!onlineMode || connectedAccount == null || client == null)
            { DrawConnect("Connect your pilot account to create or join a match."); return; }
            Text("Both pilots race the same seed. First server-checked finish wins.");
            if (matchNotice.Length > 0) Text(matchNotice);
            var controller = ChallengeRunController.Instance;
            if (match == null)
            {
                GUI.enabled = !busy && !matchStarting && controller != null && !controller.HasRun;
                GUILayout.Space(12);
                GUILayout.BeginHorizontal();
                GUILayout.BeginVertical(theme.Sidebar, GUILayout.Width(460));
                Text("Choose a challenge to host");
                Challenge hostChallenge = Array.Find(challenges, item => item.id == matchChallengeId) ?? selected;
                foreach (var challenge in challenges)
                {
                    bool chosen = hostChallenge != null && hostChallenge.id == challenge.id && hostChallenge.version == challenge.version;
                    if (GUILayout.Toggle(chosen, challenge.displayName, theme.Choice) && !chosen)
                    {
                        hostChallenge = challenge;
                        matchChallengeId = challenge.id;
                    }
                }
                GUILayout.FlexibleSpace();
                GUI.enabled = GUI.enabled && hostChallenge != null;
                if (GUILayout.Button("Create match", theme.Primary)) StartCoroutine(CreateMatch(hostChallenge));
                GUILayout.EndVertical();
                GUILayout.Space(14);
                GUILayout.BeginVertical(theme.Sidebar, GUILayout.Width(460));
                GUI.enabled = !busy && !matchStarting && controller != null && !controller.HasRun;
                Text("Match code");
                matchCode = GUILayout.TextField(matchCode, 64);
                if (GUILayout.Button("Paste match code")) matchCode = (GUIUtility.systemCopyBuffer ?? "").Trim();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Join match", theme.Primary)) StartCoroutine(JoinMatch());
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();
                GUI.enabled = true;
                return;
            }
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.BeginHorizontal();
            Text("Match code: " + (string.IsNullOrEmpty(match.joinCode) ? match.matchId : match.joinCode));
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Copy match code", GUILayout.Width(200))) GUIUtility.systemCopyBuffer = string.IsNullOrEmpty(match.joinCode) ? match.matchId : match.joinCode;
            GUILayout.EndHorizontal();
            var matchChallenge = Array.Find(challenges, item => item.id == match.challengeId && item.version == match.challengeVersion);
            Text("Challenge: " + (matchChallenge?.displayName ?? match.challengeId) + " | Seed " + match.seed);
            Text("Ties: game time, Δv, then cost.");
            if (match.parameters != null)
                Text("Budget " + match.parameters.budgetLimitFunds.ToString("N0") + " Funds" +
                    (match.challengeId == PlaneRaceRules.Id ? " | Part cap " + match.parameters.partLimit + " | " + match.parameters.finishTarget.name :
                    " | Sea-level Δv cap " + match.parameters.deltaVLimitMps.ToString("N0") + " m/s"));
            Text("Match status: " + match.status);
            if (match.status == "countdown" && !string.IsNullOrEmpty(match.startAtUtc)) Text("Start scheduled: " + match.startAtUtc + " (server UTC)");
            if (match.players != null) foreach (var player in match.players)
                if (player != null && player.account != null)
                {
                    Text(player.account.username + " — " + (player.ready ? "ready" : "not ready") + " | " + (player.resultStatus ?? "pending"));
                    if (player.inGameElapsedSeconds.HasValue && player.craftCostFunds.HasValue)
                        Text("Game " + DisplayTime.Format(player.inGameElapsedSeconds.Value) +
                            (player.launchDeltaVMps.HasValue ? " | Δv " + player.launchDeltaVMps.Value.ToString("F1") + " m/s" : "") +
                            " | " + player.craftCostFunds.Value.ToString("F1") + " Funds");
                }
            if (!string.IsNullOrEmpty(match.outcome)) Text("Result: " + match.outcome);
            GUILayout.BeginHorizontal();
            GUI.enabled = !busy && !matchStarting && (match.status == "ready" || match.status == "waiting");
            if (GUILayout.Button("Ready", theme.Primary)) StartCoroutine(ReadyMatch());
            GUI.enabled = !busy && !matchStarting;
            if (GUILayout.Button("Refresh match")) StartCoroutine(RefreshMatch());
            var ended = match.status == "completed" || match.status == "incomplete" || match.status == "unverified";
            if (ended && controller != null && !controller.HasRun && GUILayout.Button("Back to matches")) ClearMatch("Choose a challenge to start or join a match.");
            else if (!ended && (match.status == "waiting" || match.status == "ready" || match.status == "countdown") &&
                GUILayout.Button("Cancel lobby")) StartCoroutine(CancelMatchLobby());
            if (match != null && ended &&
                controller != null && !controller.HasRun && GUILayout.Button("Create or join rematch")) StartCoroutine(Rematch());
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            if (!ended) Text("When both pilots are ready, the server starts a short countdown and the challenge opens automatically.");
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

        private bool CanChangeSettings => !busy && !testingLatency &&
            (ChallengeRunController.Instance == null || !ChallengeRunController.Instance.HasRun);

        private void DrawSettings()
        {
            var controller = ChallengeRunController.Instance;
            DrawPrivacy();
            var canChange = CanChangeSettings;
            GUI.enabled = canChange;
            GUILayout.Label("Connection", theme.Heading);
            var selectedMode = GUILayout.Toolbar(draftOnline ? 1 : 0, new[] { "Offline practice", "Online account" });
            draftOnline = selectedMode == 1;
            if (draftOnline)
            {
                GUI.enabled = canChange && !onlineMode;
                var previousUrl = draftUrl;
                Text("Server URL");
                draftUrl = GUILayout.TextField(draftUrl, 256);
                if (packagedServerUrl != null && !string.Equals(draftUrl, packagedServerUrl, StringComparison.OrdinalIgnoreCase)
                    && GUILayout.Button("Use LAN ZIP server address")) draftUrl = packagedServerUrl;
                GUI.enabled = canChange && !onlineMode;
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Paste server URL"))
                {
                    var copiedUrl = (GUIUtility.systemCopyBuffer ?? "").Trim();
                    if (copiedUrl.Length > 0) draftUrl = copiedUrl;
                    latencyResult = "";
                }
                if (draftUrl != previousUrl) { consent = false; draftToken = ""; latencyResult = ""; }
                GUI.enabled = canChange && consent;
                if (GUILayout.Button("Test server latency")) StartCoroutine(TestServerLatency(draftUrl));
                GUILayout.EndHorizontal();
                GUI.enabled = canChange && !onlineMode;
                if (!string.IsNullOrEmpty(latencyResult)) Text(latencyResult);
                Text("Account token from the server website");
                var previousToken = draftToken;
                draftToken = GUILayout.PasswordField(draftToken, '*', 128);
                if (GUILayout.Button("Paste token from clipboard")) draftToken = (GUIUtility.systemCopyBuffer ?? "").Trim();
                if (previousToken != draftToken) consent = false;
                GUI.enabled = true;
                DrawConsent();
                Text(onlineMode ? "Stop sharing before changing pilot or server." : "Connecting another pilot replaces this installation's saved token.");
                GUI.enabled = canChange && !string.IsNullOrEmpty(token);
                if (GUILayout.Button("Disconnect and forget this account")) ForgetAccount();
                GUI.enabled = true;
            }
            else
            {
                Text("Practice locally without submitting runs to the leaderboard.");
                Text("Local pilot name");
                var edited = GUILayout.TextField(participant, 48);
                if (edited != participant)
                {
                    participant = edited;
                    SaveParticipant();
                }
            }
            GUI.enabled = true;
            if (controller != null && controller.HasRun) Text("Finish the current run before changing connection settings.");
        }

        private IEnumerator TestServerLatency(string url)
        {
            string origin;
            var error = OnlineSettings.ValidateUrl(url, out origin);
            if (error != null) { latencyResult = error; yield break; }

            if (!consent || (onlineMode && !RankedApiClient.Allowed(origin))) { latencyResult = "Switch offline before testing another server."; yield break; }
            RankedApiClient.Allow(origin);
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
            finally { testingLatency = false; if (!onlineMode) RankedApiClient.StopSharing(); }
        }

        private void ForgetAccount()
        {
            try
            {
                if (!string.IsNullOrEmpty(tokenPath) && File.Exists(tokenPath)) File.Delete(tokenPath);
            }
            catch (Exception) { message = "Could not remove the saved account token."; return; }
            RevokeConsent();
            token = draftToken = "";
            savedPilot = "";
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
            if (savedPilot.Length == 0) config.RemoveValue("savedPilot");
            else config.SetValue("savedPilot", savedPilot, true);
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
                RevokeConsent();
                onlineMode = false; message = "";
                LoadOfflineCatalog();
                yield break;
            }
            string normalized;
            var error = OnlineSettings.ValidateUrl(draftUrl, out normalized);
            if (error != null || !OnlineSettings.ValidToken(draftToken))
            { message = error ?? "Enter a valid account token from the server website."; busy = false; yield break; }
            if (!consent || (onlineMode && !RankedApiClient.Allowed(normalized)))
            { message = "Switch offline before changing servers, then review sharing in Account."; busy = false; yield break; }
            RankedApiClient.Allow(normalized);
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
                try
                {
                    OnlineSettings.SaveToken(tokenPath, draftToken);
                    savedPilot = identity.Value.username;
                    SaveConnectionSettings(true, normalized);
                }
                catch (Exception) { failure = "Could not save the account token and settings securely on this computer."; }
                if (failure != null) { message = failure; yield break; }
                if (client != null) client.Dispose();
                RankedApiClient.Confirm(normalized);
                client = candidate; candidate = null;
                apiUrl = normalized; draftUrl = normalized; token = draftToken; onlineMode = true; connectedAccount = identity.Value;
                yield return Refresh();
            }
            finally { if (candidate != null) candidate.Dispose(); if (!onlineMode) RankedApiClient.StopSharing(); busy = false; }
        }

        public void OnDestroy()
        {
            if (instance != this) return;
            RemovePrivacyButton();
            RevokeConsent();
            if (client != null) client.Dispose();
            StopAllCoroutines();
            if (spaceCenterLocked) InputLockManager.RemoveControlLock(SpaceCenterLock);
            theme?.Dispose();
            instance = null;
        }
    }
}
