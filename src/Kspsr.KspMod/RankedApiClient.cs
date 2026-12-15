using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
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
        public bool Success { get { return Error == null && Value != null; } }
    }

    // Coroutine-based asynchronous I/O runs on Unity's player loop and never blocks it.
    public sealed class RankedApiClient : IDisposable
    {
        private readonly string baseUrl;
        private readonly string accountToken;
        private readonly HashSet<UnityWebRequest> pending = new HashSet<UnityWebRequest>();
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

        public IEnumerator Ready(Action<ApiReply<Health>> done) { return Send("GET", "/api/v1/health/ready", null, done); }
        public IEnumerator Challenges(Action<ApiReply<ChallengeList>> done) { return Send("GET", "/api/v1/challenges", null, done); }
        public IEnumerator Challenge(string id, int version, Action<ApiReply<Challenge>> done) { return Send("GET", ChallengePath(id, version), null, done); }
        public IEnumerator Leaderboard(string id, int version, Action<ApiReply<Leaderboard>> done) { return Send("GET", ChallengePath(id, version) + "/leaderboard?limit=20", null, done); }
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
            if (disposed) { done(new ApiReply<T> { Error = "API client was closed." }); yield break; }
            UnityWebRequest request = null;
            LanCertificatePin lanPin = null;
            AsyncOperation operation = null;
            string setupError = null;
            try
            {
                request = new UnityWebRequest(baseUrl + path, method);
                lanPin = LanCertificatePin.For(KSPUtil.ApplicationRootPath, baseUrl);
                if (lanPin != null) { request.certificateHandler = lanPin; request.redirectLimit = 0; }
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = 10;
                request.SetRequestHeader("Accept", "application/json");
                if (accountAuth && !string.IsNullOrEmpty(accountToken)) request.SetRequestHeader("Authorization", "Bearer " + accountToken);
                if (json != null)
                {
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
                    request.SetRequestHeader("Content-Type", "application/json");
                }
                pending.Add(request);
                operation = request.SendWebRequest();
            }
            catch (Exception exception) { setupError = AttemptClientPolicy.SafeError("API request could not start: " + exception.Message); }
            if (setupError != null)
            {
                if (request != null) { pending.Remove(request); request.Dispose(); }
                done(new ApiReply<T> { Error = setupError });
                yield break;
            }
            try
            {
                yield return operation;
                if (disposed) { done(new ApiReply<T> { Error = "API request was interrupted." }); yield break; }
                var reply = new ApiReply<T> { StatusCode = request.responseCode };
                if (request.isNetworkError || request.isHttpError)
                {
                    reply.TransientFailure = SubmissionRetryPolicy.Transient(request.responseCode, request.isNetworkError);
                    reply.RetryAfterSeconds = SubmissionRetryPolicy.RetryAfter(request.GetResponseHeader("Retry-After"), DateTimeOffset.UtcNow);
                    reply.Error = request.responseCode == 0 ? "Connection failed: " + request.error : "API returned HTTP " + request.responseCode + ".";
                    if (request.responseCode == 0 && lanPin != null && lanPin.Rejected)
                        reply.Error = "The LAN server certificate does not match this install. Download the current LAN mod ZIP from your server and restart KSP.";
                    if (request.responseCode != 0)
                    {
                        try
                        {
                            var problem = WireJson.FromJson<ApiProblem>(request.downloadHandler.text);
                            if (request.responseCode == 422) reply.OfficialRetryable = problem.retryable;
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
                        reply.Value = WireJson.FromJson<T>(request.downloadHandler.text);
                        if (reply.Value == null) reply.Error = "API returned an empty response.";
                    }
                    catch (Exception exception) { reply.Error = "Invalid API response: " + exception.Message; }
                }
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
            finally { pending.Remove(request); request.Dispose(); }
        }

        public void Dispose()
        {
            disposed = true;
            foreach (var request in new List<UnityWebRequest>(pending)) request.Abort();
            pending.Clear();
        }
    }
}
