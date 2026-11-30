using System.Collections;
using System;
using KSP.UI.Screens;
using UnityEngine;

namespace Kspsr.KspMod
{
    // Mirrors the stock EditorPartListFilter pattern used by KSP editor mods.
    // This hides expansion and non-Squad parts from the selectable VAB list;
    // launch-side validation remains as a fallback for injected craft.
    [KSPAddon(KSPAddon.Startup.EditorVAB, false)]
    public sealed class ChallengePartFilter : MonoBehaviour
    {
        private const string FilterId = "KSPSR_Base_Game_Only";
        private EditorPartListFilter<AvailablePart> filter;

        public IEnumerator Start()
        {
            while (EditorPartList.Instance == null) yield return null;
            var controller = ChallengeRunController.Instance;
            if (controller == null || !controller.IsChallengeSaveActive) yield break;

            filter = new EditorPartListFilter<AvailablePart>(FilterId, IsBaseGamePart,
                "Only base-game parts are available in this timed challenge.");
            EditorPartList.Instance.ExcludeFilters.AddFilter(filter);
            EditorPartList.Instance.Refresh();
            Debug.Log("[KSPSR] Applied base-game-only VAB parts filter.");
        }

        private static bool IsBaseGamePart(AvailablePart part)
        {
            return part != null && part.partUrl != null &&
                part.partUrl.Replace('\\', '/').StartsWith("Squad/", StringComparison.Ordinal);
        }

        public void OnDestroy()
        {
            if (filter == null || EditorPartList.Instance == null) return;
            EditorPartList.Instance.ExcludeFilters.RemoveFilter(FilterId);
            EditorPartList.Instance.Refresh();
            filter = null;
        }
    }
}
