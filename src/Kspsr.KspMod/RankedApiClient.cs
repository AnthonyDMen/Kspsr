using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace Kspsr.KspMod
{
    public sealed class ApiReply<T> where T : class
    {
        public T Value;
        public string Error;
        public long StatusCode;
        public bool TransientFailure;
        public double RetryAfterSeconds;
        public bool OfficialRetryable;
        internal string CheckId;
        internal bool PinRejected;
        public bool Success { get { return Error == null && Value != null; } }
    }

    // Coroutine-based asynchronous I/O runs on Unity's player loop and never blocks it.
    public sealed class RankedApiClient : IDisposable
    {
        // Session-only grant. Old settings and pending discards cannot opt a pilot in.
        private static string allowedOrigin;
        private static readonly HashSet<RankedApiClient> active = new HashSet<RankedApiClient>();
        private static bool connected;
        internal static bool Allowed(string origin) => connected && allowedOrigin != null && allowedOrigin == origin;
        private bool Permitted(string path) => Allowed(baseUrl) ||
            (allowedOrigin == baseUrl && (path == "/api/v1/health/ready" || path == "/api/v1/account/me"));
        internal static void Confirm(string origin)
        {
            if (origin == allowedOrigin) connected = true;
        }
        internal static void Allow(string origin)
        {
            if (!Allowed(origin)) StopSharing();
            allowedOrigin = origin;
        }
        internal static void StopSharing()
        {
            connected = false;
            allowedOrigin = null;
            foreach (var sender in new List<RankedApiClient>(active)) sender.Dispose();
        }

        private readonly string baseUrl;
        private readonly string accountToken;
        private readonly HashSet<UnityWebRequest> pending = new HashSet<UnityWebRequest>();
        private readonly HashSet<PinnedLanRequest> pendingLan = new HashSet<PinnedLanRequest>();
        private static readonly Dictionary<string, string> managedLanOrigins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool disposed;

        public RankedApiClient(string url, string token = null)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https") || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo))
                throw new ArgumentException("API URL must be an absolute http(s) base URL without credentials, query or fragment.");
            string normalized;
            if (!string.IsNullOrEmpty(token) && (!OnlineSettings.ValidToken(token) || OnlineSettings.ValidateUrl(url, out normalized) != null))
                throw new ArgumentException("An account token requires a valid server URL using HTTPS except on loopback.");
            baseUrl = url.TrimEnd('/');
            accountToken = token;
        }

        public IEnumerator Ready(Action<ApiReply<Health>> done)
        {
            const string path = "/api/v1/health/ready";
            var pin = LocalLanPin();
            bool alreadyManaged = UseManagedLan(pin);
            ApiReply<Health> reply = null;
            yield return Send("GET", path, null, (ApiReply<Health> result) => reply = result);
            if (!disposed && !alreadyManaged && pin != null && reply != null &&
                reply.StatusCode == 0 && reply.TransientFailure && !reply.PinRejected)
            {
                Debug.Log("[KSPSR] Unity HTTPS could not connect to " + baseUrl + ". Trying managed HTTPS with the installed certificate pin.");
                yield return SendManaged("GET", path, null, false, pin, (ApiReply<Health> result) => reply = result);
                if (!disposed && reply != null && reply.Success && reply.Value.status == "ready" && reply.Value.apiVersion == "1")
                {
                    managedLanOrigins[baseUrl] = pin;
                    Debug.Log("[KSPSR] Connected to the pinned LAN server using the managed HTTPS transport.");
                }
                else if (!disposed) Debug.LogWarning("[KSPSR] Managed HTTPS did not confirm LAN server readiness.");
            }
            done(reply);
        }

        private string LocalLanPin() => LanCertificatePinPolicy.Read(KSPUtil.ApplicationRootPath, baseUrl);

        private string LanSetupHint()
        {
            var origin = LanCertificatePinPolicy.PackagedOrigin(KSPUtil.ApplicationRootPath);
            if (origin != null) return " The installed LAN ZIP is for " + origin + ". Check the Server URL or install the LAN ZIP for this server.";
            var uri = new Uri(baseUrl);
            IPAddress address;
            if (uri.Scheme != "https" || !IPAddress.TryParse(uri.Host.Trim('[', ']'), out address) || IPAddress.IsLoopback(address))
                return "";
            var octets = address.GetAddressBytes();
            bool local = address.AddressFamily == AddressFamily.InterNetwork
                ? octets[0] == 10 || octets[0] == 172 && octets[1] >= 16 && octets[1] <= 31 || octets[0] == 192 && octets[1] == 168
                : address.IsIPv6LinkLocal || (octets[0] & 254) == 252;
            return local ? " No LAN certificate pin is installed for this URL. Open the server’s Get the mod page and install its LAN ZIP into this KSP copy." : "";
        }

        private bool UseManagedLan(string pin)
        {
            string approved;
            return pin != null && managedLanOrigins.TryGetValue(baseUrl, out approved) && approved == pin;
        }
        public IEnumerator Challenges(Action<ApiReply<ChallengeList>> done) { return Send("GET", "/api/v1/challenges", null, done); }
        public IEnumerator Challenge(string id, int version, Action<ApiReply<Challenge>> done) { return Send("GET", ChallengePath(id, version), null, done); }
        public IEnumerator Standings(Action<ApiReply<MatchLeaderboard>> done)
        { return Send("GET", "/api/v1/matches/leaderboard?limit=100", null, done); }

        public IEnumerator Leaderboard(string id, int version, Action<ApiReply<Leaderboard>> done) { return Send("GET", ChallengePath(id, version) + "/leaderboard?limit=100", null, done); }
        public IEnumerator Run(string id, Action<ApiReply<RunRecord>> done) { return Send("GET", "/api/v1/runs/" + Uri.EscapeDataString(id), null, done); }
        public IEnumerator RunValidation(string id, Action<ApiReply<RunValidation>> done) { return Send("GET", "/api/v1/runs/" + Uri.EscapeDataString(id) + "/validation", null, done); }
        public IEnumerator AccountMe(Action<ApiReply<AccountIdentity>> done) { return Send("GET", "/api/v1/account/me", null, done, true); }
        internal static string GamePlatform => Application.platform == RuntimePlatform.WindowsPlayer ? "windows" :
            Application.platform == RuntimePlatform.LinuxPlayer ? "linux" : "unknown";

        public IEnumerator CreateMatch(Challenge challenge, Action<ApiReply<HeadToHeadMatch>> done)
        { return Send("POST", "/api/v1/matches", WireJson.ToJson(new MatchCreateRequest { challengeId = challenge.id, challengeVersion = challenge.version }), done, true); }
        public IEnumerator Match(string id, Action<ApiReply<HeadToHeadMatch>> done)
        { return Send("GET", "/api/v1/matches/" + Uri.EscapeDataString(id), null, done, true); }
        public IEnumerator JoinMatch(string id, Action<ApiReply<HeadToHeadMatch>> done)
        { return Send("POST", "/api/v1/matches/" + Uri.EscapeDataString(id) + "/join", "{}", done, true); }
        public IEnumerator JoinMatchCode(string code, Action<ApiReply<HeadToHeadMatch>> done)
        { return Send("POST", "/api/v1/matches/join", WireJson.ToJson(new MatchJoinCodeRequest { code = code }), done, true); }
        public IEnumerator Rematch(string id, Action<ApiReply<HeadToHeadMatch>> done)
        { return Send("POST", "/api/v1/matches/" + Uri.EscapeDataString(id) + "/rematch", "{}", done, true); }
        public IEnumerator MatchPresence(string id, Action<ApiReply<HeadToHeadMatch>> done)
        { return Send("POST", "/api/v1/matches/" + Uri.EscapeDataString(id) + "/presence", "{}", done, true); }
        public IEnumerator ForfeitMatch(string id, Action<ApiReply<HeadToHeadMatch>> done)
        { return Send("POST", "/api/v1/matches/" + Uri.EscapeDataString(id) + "/forfeit", "{}", done, true); }
        public IEnumerator CancelMatchLobby(string id, Action<ApiReply<HeadToHeadMatch>> done)
        { return Send("POST", "/api/v1/matches/" + Uri.EscapeDataString(id) + "/cancel", "{}", done, true); }
        public IEnumerator ResetSoloAttempt(string attemptId, string version, Action<ApiReply<AttemptIssued>> done)
        {
            var request = new MatchAttemptRequest { clientVersion = version, platform = GamePlatform };
            return Send("POST", "/api/v1/attempts/" + Uri.EscapeDataString(attemptId) + "/reset", WireJson.ToJson(request), done, true);
        }
        public IEnumerator ResetMatchAttempt(string id, string expectedAttemptId, string version, Action<ApiReply<AttemptIssued>> done)
        { return Send("POST", "/api/v1/matches/" + Uri.EscapeDataString(id) + "/reset", WireJson.ToJson(new MatchResetRequest { expectedAttemptId = expectedAttemptId, clientVersion = version, platform = GamePlatform }), done, true); }
        public IEnumerator ReadyMatch(string id, Action<ApiReply<HeadToHeadMatch>> done)
        { return Send("POST", "/api/v1/matches/" + Uri.EscapeDataString(id) + "/ready", "{}", done, true); }
        public IEnumerator MatchAttempt(string id, string version, Action<ApiReply<AttemptIssued>> done)
        { return Send("POST", "/api/v1/matches/" + Uri.EscapeDataString(id) + "/attempt", WireJson.ToJson(new MatchAttemptRequest { clientVersion = version, platform = GamePlatform }), done, true); }

        public IEnumerator CreateAttempt(string challengeId, int challengeVersion, string participantLabel, string clientVersion, Action<ApiReply<AttemptIssued>> done)
        {
            var request = new AttemptRequest { challengeId = challengeId, challengeVersion = challengeVersion,
                participantLabel = participantLabel, clientVersion = clientVersion, platform = GamePlatform, checkpointed = true };
            return Send("POST", "/api/v1/attempts", WireJson.ToJson(request), done, true);
        }

        internal IEnumerator SubmitPrepared(SubmissionPayload payload, Action<ApiReply<RunRecord>> done)
        { return Send("POST", payload.Path, payload.Json, done); }

        internal IEnumerator SendCheckpoint(string attemptId, string frozenJson, Action<ApiReply<CheckpointAck>> done)
        { return Send("POST", "/api/v1/attempts/" + Uri.EscapeDataString(attemptId) + "/checkpoints", frozenJson, done); }
        internal IEnumerator DiscardAttempt(string attemptId, string credential, Action<ApiReply<DiscardAttemptReply>> done)
        { return Send("POST", "/api/v1/attempts/" + Uri.EscapeDataString(attemptId) + "/discard", WireJson.ToJson(new DiscardAttemptRequest { credential = credential }), done); }
        internal IEnumerator DiscardActiveSolo(Action<ApiReply<DiscardActiveSoloReply>> done)
        { return Send("POST", "/api/v1/attempts/active/discard", "{}", done, true); }
        internal IEnumerator IntegrityChallenge(string attemptId, string credential, Action<ApiReply<IntegrityChallengeReply>> done)
        { return Send("POST", "/api/v1/attempts/" + Uri.EscapeDataString(attemptId) + "/integrity/challenge", WireJson.ToJson(new IntegrityChallengeRequest { credential = credential }), done); }
        internal IEnumerator IntegrityRespond(string attemptId, string challengeId, string frozenJson, Action<ApiReply<IntegrityReceipt>> done)
        { return Send("POST", "/api/v1/attempts/" + Uri.EscapeDataString(attemptId) + "/integrity/challenges/" + Uri.EscapeDataString(challengeId) + "/response", frozenJson, done); }

        public static string MetricsJson(object metrics)
        {
            return WireJson.ToJson(metrics);
        }

        private static string ChallengePath(string id, int version) { return "/api/v1/challenges/" + Uri.EscapeDataString(id) + "/versions/" + version; }

        private IEnumerator Send<T>(string method, string path, string json, Action<ApiReply<T>> done, bool accountAuth = false) where T : class
        {
            if (!Permitted(path)) { done(new ApiReply<T> { Error = "Online sharing is off." }); yield break; }
            if (disposed) { done(new ApiReply<T> { Error = "API client was closed." }); yield break; }
            var pin = LocalLanPin();
            if (UseManagedLan(pin))
            {
                yield return SendManaged(method, path, json, accountAuth, pin, done);
                yield break;
            }
            UnityWebRequest request = null;
            LanCertificatePin lanPin = null;
            AsyncOperation operation = null;
            string setupError = null;
            try
            {
                request = new UnityWebRequest(baseUrl + path, method);
                lanPin = LanCertificatePin.For(KSPUtil.ApplicationRootPath, baseUrl);
                request.redirectLimit = 0;
                if (lanPin != null) request.certificateHandler = lanPin;
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = 10;
                request.SetRequestHeader("Accept", "application/json");
                if (accountAuth && !string.IsNullOrEmpty(accountToken)) request.SetRequestHeader("Authorization", "Bearer " + accountToken);
                if (json != null)
                {
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
                    request.SetRequestHeader("Content-Type", "application/json");
                }
                active.Add(this);
                pending.Add(request);
                operation = request.SendWebRequest();
            }
            catch (Exception exception) { setupError = AttemptClientPolicy.SafeError("API request could not start: " + exception.Message); }
            if (setupError != null)
            {
                if (request != null) { pending.Remove(request); ReleaseIfIdle(); request.Dispose(); }
                done(new ApiReply<T> { Error = setupError });
                yield break;
            }
            try
            {
                yield return operation;
                if (!Permitted(path)) { done(new ApiReply<T> { Error = "Online sharing is off." }); yield break; }
                if (disposed) { done(new ApiReply<T> { Error = "API request was interrupted." }); yield break; }
                var rejected = lanPin != null && lanPin.Rejected;
                var connectionError = rejected ? "The LAN server certificate did not match the installed pin or its validity dates. Check the clock and install the current server LAN ZIP."
                    : "Connection failed: " + request.error;
                if (request.responseCode == 0 && lanPin == null)
                    connectionError += LanSetupHint();
                var reply = Parse<T>(request.responseCode, request.GetResponseHeader("Retry-After"),
                    request.downloadHandler.text, request.isNetworkError ? connectionError : null);
                reply.PinRejected = rejected;
                var context = AttemptClientPolicy.SafeError(method + " " + baseUrl + path + " | HTTP " + request.responseCode +
                    " | " + request.downloadedBytes + " bytes | " + (request.GetResponseHeader("Content-Type") ?? "no Content-Type"));
                if (reply.Error != null)
                {
                    reply.Error = AttemptClientPolicy.SafeError(reply.Error) + " (" + context + ")";
                    Debug.LogWarning("[KSPSR] " + reply.Error);
                }
                else
                {
                    var catalog = reply.Value as ChallengeList;
                    Debug.Log("[KSPSR] " + context + (catalog == null ? " | parsed " + typeof(T).Name : " | parsed " + catalog.items.Length + " challenge(s)"));
                }
                done(reply);
            }
            finally { pending.Remove(request); ReleaseIfIdle(); request.Dispose(); }
        }

        private IEnumerator SendManaged<T>(string method, string path, string json, bool accountAuth, string pin, Action<ApiReply<T>> done) where T : class
        {
            if (disposed || !Permitted(path)) { done(new ApiReply<T> { Error = "Online sharing is off." }); yield break; }
            PinnedLanRequest request = null;
            string setupError = null;
            try { request = new PinnedLanRequest(baseUrl + path, method, json, accountAuth ? accountToken : null, pin); }
            catch (Exception error) { setupError = "Managed LAN HTTPS could not start (" + error.GetType().Name + ")."; }
            if (request == null)
            {
                done(new ApiReply<T> { Error = setupError, TransientFailure = true });
                yield break;
            }
            active.Add(this);
            pendingLan.Add(request);
            var work = Task.Run(request.Run);
            try
            {
                while (!work.IsCompleted && !disposed) yield return null;
                if (!Permitted(path)) { done(new ApiReply<T> { Error = "Online sharing is off." }); yield break; }
                if (disposed) { done(new ApiReply<T> { Error = "API request was interrupted." }); yield break; }
                if (work.IsFaulted)
                {
                    var failure = work.Exception.GetBaseException().GetType().Name;
                    done(new ApiReply<T> { Error = "LAN request failed (" + failure + ").", TransientFailure = true });
                    yield break;
                }
                var reply = Parse<T>(request.StatusCode, request.RetryAfter, request.Body, request.Error);
                if (reply.Error != null)
                {
                    reply.Error += " (" + method + " " + baseUrl + path + " | HTTP " + request.StatusCode + ")";
                    Debug.LogWarning("[KSPSR] " + reply.Error);
                }
                done(reply);
            }
            finally
            {
                pendingLan.Remove(request); ReleaseIfIdle();
                if (!work.IsCompleted) request.Abort();
            }
        }

        private static ApiReply<T> Parse<T>(long status, string retryAfter, string body, string networkError) where T : class
        {
            var reply = new ApiReply<T> { StatusCode = status };
            if (networkError != null || status < 200 || status >= 300)
            {
                reply.TransientFailure = SubmissionRetryPolicy.Transient(status, networkError != null);
                reply.RetryAfterSeconds = SubmissionRetryPolicy.RetryAfter(retryAfter, DateTimeOffset.UtcNow);
                reply.Error = networkError ?? "API returned HTTP " + status + ".";
                if (status >= 400 && !string.IsNullOrEmpty(body))
                {
                    try
                    {
                        var problem = WireJson.FromJson<ApiProblem>(body);
                        reply.CheckId = problem.checkId;
                        if (status == 422) reply.OfficialRetryable = problem.retryable;
                        if (!string.IsNullOrWhiteSpace(problem.detail)) reply.Error += " " + problem.detail;
                        else if (!string.IsNullOrWhiteSpace(problem.title)) reply.Error += " " + problem.title;
                    }
                    catch (Exception) { /* Keep the HTTP status for non-JSON failures. */ }
                }
            }
            else
            {
                try
                {
                    reply.Value = WireJson.FromJson<T>(body);
                    if (reply.Value == null) reply.Error = "API returned an empty response.";
                }
                catch (Exception exception) { reply.Error = "Invalid API response: " + exception.Message; }
            }
            if (reply.Error != null) reply.Error = AttemptClientPolicy.SafeError(reply.Error);
            return reply;
        }

        private void ReleaseIfIdle()
        {
            if (pending.Count == 0 && pendingLan.Count == 0) active.Remove(this);
        }

        public void Dispose()
        {
            active.Remove(this);
            disposed = true;
            foreach (var request in new List<UnityWebRequest>(pending)) request.Abort();
            pending.Clear();
            foreach (var request in new List<PinnedLanRequest>(pendingLan)) request.Abort();
            pendingLan.Clear();
        }
    }
}
