using System;
using System.Collections.Generic;
using System.IO;

namespace Kspsr.KspMod
{
    [Serializable] internal sealed class PersonalResult
    {
        public string runId, challengeId, pilot, mode, finishedAt;
        public bool official;
        public int seed;
        public double realSeconds, gameSeconds;
    }

    internal static class PersonalRuns
    {
        private static string DirectoryPath => Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KSPSR/PluginData/PersonalRuns");

        internal static void Save(PersonalResult result)
        {
            var id = Guid.ParseExact(result.runId, "D");
            OnlineSettings.SavePrivateText(Path.Combine(DirectoryPath, id.ToString("D") + ".json"), WireJson.ToJson(result));
        }

        internal static List<PersonalResult> Read()
        {
            var results = new List<PersonalResult>();
            if (!Directory.Exists(DirectoryPath) || (File.GetAttributes(DirectoryPath) & FileAttributes.ReparsePoint) != 0) return results;
            foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.json"))
            {
                try
                {
                    var result = WireJson.FromJson<PersonalResult>(OnlineSettings.LoadPrivateText(path));
                    if (result != null && Path.GetFileNameWithoutExtension(path) == result.runId &&
                        result.realSeconds >= 0 && result.gameSeconds >= 0) results.Add(result);
                }
                catch (Exception error) when (error is IOException || error is FormatException || error is UnauthorizedAccessException)
                { UnityEngine.Debug.LogWarning("[KSPSR] Could not read a personal run: " + error.GetType().Name); }
            }
            results.Sort((left, right) =>
            {
                int real = left.realSeconds.CompareTo(right.realSeconds);
                return real != 0 ? real : left.gameSeconds.CompareTo(right.gameSeconds);
            });
            return results;
        }
    }
}
