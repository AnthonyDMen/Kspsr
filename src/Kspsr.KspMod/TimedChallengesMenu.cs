using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Kspsr.KspMod
{
    // The title scene is recreated on every return from a save. The session
    // (ChallengePanel) persists, but the menu objects belong to this scene.
    [KSPAddon(KSPAddon.Startup.MainMenu, false)]
    public sealed class TimedChallengesMenu : MonoBehaviour
    {
        private MainMenu menu;
        private TextProButton3D entry;
        private readonly List<GameObject> hidden = new List<GameObject>();
        internal static bool Installed { get; private set; }

        private IEnumerator Start()
        {
            yield return null; // Let stock Start wire its buttons first.
            menu = FindObjectOfType<MainMenu>();
            if (menu == null || menu.startBtn == null || menu.settingBtn == null) yield break;

            var start = menu.startBtn.transform;
            var settings = menu.settingBtn.transform;
            var stage = start.parent;
            if (stage == null || stage != settings.parent || settings.localPosition.y >= start.localPosition.y)
                yield break;

            var rows = stage.GetComponentsInChildren<TextProButton3D>(true);
            entry = Instantiate(menu.startBtn, stage, false);
            entry.name = "Timed Challenges";
            entry.Text.text = entry.name;
            entry.Text.enableWordWrapping = false;
            entry.onTap = Open;
            // Reserve a row using the stock spacing, including the two-line merch link.
            var spacing = start.localPosition.y - settings.localPosition.y;
            entry.transform.localPosition = settings.localPosition;
            foreach (var row in rows)
                if (row.transform.parent == stage && row != menu.startBtn)
                    row.transform.localPosition += Vector3.down * spacing;
            Installed = true;
        }

        private void Open()
        {
            if (menu != null && !menu.startBtn.IsButtonLocked() && ChallengePanel.Instance != null)
                ChallengePanel.Instance.Open();
        }

        private void LateUpdate()
        {
            if (menu == null || menu.startBtn == null) return;
            bool open = ChallengePanel.Instance != null && ChallengePanel.Instance.IsOpen;
            if (open && hidden.Count == 0)
            {
                // Leave the environment and its camera running. Disable both sets
                // of controls so a click cannot reach a stock button underneath.
                if (entry != null) entry.UnHighlight();
                Hide(menu.startBtn.transform.parent);
                if (menu.backBtn != null) Hide(menu.backBtn.transform.parent);
            }
            if (!open && hidden.Count > 0) Restore();
            if (!open && entry != null)
            {
                bool firstStage = menu.envLogic.currentStage == 0;
                if (entry.gameObject.activeSelf != firstStage) entry.gameObject.SetActive(firstStage);
                // Stock dialogs and run cleanup lock the built-in buttons.
                if (entry.IsButtonLocked() != menu.startBtn.IsButtonLocked())
                {
                    if (menu.startBtn.IsButtonLocked()) entry.Lock();
                    else entry.Unlock();
                }
            }
        }

        private void Hide(Transform stage)
        {
            if (stage == null || !stage.gameObject.activeSelf) return;
            hidden.Add(stage.gameObject);
            stage.gameObject.SetActive(false);
        }

        private void Restore()
        {
            foreach (var stage in hidden)
                if (stage != null) stage.SetActive(true);
            hidden.Clear();
        }

        private void OnDestroy()
        {
            Installed = false;
            Restore();
        }
    }
}
