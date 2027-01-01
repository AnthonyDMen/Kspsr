using KSP.UI.Screens;
using UnityEngine;

namespace Kspsr.KspMod
{
    public sealed partial class ChallengePanel
    {
        private bool consent;
        private ApplicationLauncherButton privacyButton;
        private Texture2D privacyIcon;

        private void DrawConsent()
        {
            GUILayout.BeginVertical(GUI.skin.box);
            Text("Optional online play • " + draftUrl);
            Text("Testing latency asks for server readiness. Connecting sends your token and reports presence every 30 seconds. The server returns your pilot identity, rules, seeds and standings.");
            Text("For scoring and verification, official play sends run and match IDs, credentials, lobby actions, game and mod versions, platform, file fingerprints, craft measurements, clocks, checkpoints and finish evidence. The server returns match state, acknowledgments and decisions. Reconnecting may retry unfinished run cancellations.");
            Text("Your pilot name, results and match details may be public. Saved tokens stay on this computer until forgotten. Stop sharing in Account or via the Space Center shield.");
            if (onlineMode) Text("Sharing is on for this session. Use Stop sharing above to disconnect.");
            else
            {
                GUI.enabled = CanChangeSettings;
                consent = GUILayout.Toggle(consent, "I agree to share this data with this server for this KSP session.");
                GUI.enabled = true;
            }
            GUILayout.EndVertical();
        }

        private void DrawPrivacy()
        {
            if (onlineMode || testingLatency || (busy && consent))
            {
                if (GUILayout.Button("Stop sharing and switch offline"))
                    StopOnline();
            }
            Text("Review or remove server data: sign in at your server’s Pilot account page and use Send report to request a copy or removal. Never include your token. Forgetting an account only removes the saved token here.");
        }

        private void RevokeConsent()
        {
            consent = false;
            RankedApiClient.StopSharing();
        }

        private void StopOnline()
        {
            RevokeConsent();
            StopAllCoroutines();
            scroll = Vector2.zero;
            onlineMode = draftOnline = testingLatency = fetchingStandings = false;
            matchStarting = matchWatching = matchPresenceRunning = matchForfeiting = false;
            match = null;
            matchCode = matchNotice = latencyResult = "";
            LoadOfflineCatalog();
            message = "Online sharing stopped. Already submitted data remains on the server.";
            StartCoroutine(ReportPresence());
        }

        private void OpenPrivacy()
        {
            tab = 3;
            scroll = Vector2.zero;
            Open();
            privacyButton?.SetFalse(false);
        }

        private void UpdatePrivacyButton()
        {
            if (HighLogic.LoadedScene != GameScenes.SPACECENTER || !ApplicationLauncher.Ready)
            {
                RemovePrivacyButton();
                return;
            }
            if (privacyButton != null) return;
            if (privacyIcon == null)
            {
                privacyIcon = new Texture2D(38, 38, TextureFormat.RGBA32, false);
                for (int y = 0; y < 38; y++)
                for (int x = 0; x < 38; x++)
                {
                    float dx = Mathf.Abs(x - 18.5f);
                    bool shield = dx < 14 && y < 35 - dx * .32f && y > 2 + dx * dx / 15;
                    bool lockBody = dx < 7 && y >= 12 && y <= 20;
                    float arc = dx * dx + (y - 21) * (y - 21);
                    bool shackle = y >= 21 && arc >= 8 && arc <= 30;
                    privacyIcon.SetPixel(x,y,!shield ? Color.clear : lockBody || shackle ? Color.black : Color.white);
                }
                privacyIcon.Apply();
            }
            privacyButton = ApplicationLauncher.Instance.AddModApplication(OpenPrivacy, OpenPrivacy,
                null, null, null, null, ApplicationLauncher.AppScenes.SPACECENTER, privacyIcon);
        }

        private void RemovePrivacyButton()
        {
            if (privacyButton != null && ApplicationLauncher.Instance != null)
                ApplicationLauncher.Instance.RemoveModApplication(privacyButton);
            privacyButton = null;
            if (privacyIcon != null) Destroy(privacyIcon);
            privacyIcon = null;
        }
    }
}
