using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Kspsr.KspMod
{
    // Local practice uses the same versioned seed draws as the server, but
    // produces no server attempt and never submits to an online leaderboard.
    internal static class OfflineCatalog
    {
        private static readonly string[] Tiers = { "tight", "standard", "open" };
        private static readonly int[] Budgets = { 25000, 40000, 60000 };
        internal static Challenge[] Challenges()
        {
            return new[] {
                Brief("mun-flag", "Mun Flag", "Build a fresh stock craft, launch from Kerbin, and plant a flag on the Mun.",
                    new[] { "Build a new craft in the run VAB using base-game parts.", "Launch from Kerbin and plant a Mun flag." }),
                Brief("first-dock", "First to Dock", "Build a fresh chaser and dock to the seed-selected stock target in Kerbin orbit.",
                    new[] { "Build a new chaser using base-game parts.", "Attach a standard or shielded Clamp-O-Tron (size1).", "Dock to an original compatible port on the target." })
            };
        }
        private static Challenge Brief(string id, string name, string objective, string[] steps)
        {
            return new Challenge { id = id, version = 1, displayName = name, description = objective,
                rules = new ChallengeRules { presentation = new ChallengePresentation { objective = objective, steps = steps,
                    limits = "Stay within the seeded Funds budget and Kerbin sea-level delta-v cap. No DLC parts, prebuilt craft, quicksave, quickload, reload, or revert.",
                    timing = "Real time starts at Start Run. Game time starts on VAB entry and includes building, flight, and timewarp." } } };
        }
        internal static int RandomSeed()
        {
            using (var random = RandomNumberGenerator.Create())
            {
                var bytes = new byte[4]; uint value;
                do { random.GetBytes(bytes); value = BitConverter.ToUInt32(bytes, 0); } while (value >= 4294967294u);
                return (int)(value % 2147483647u);
            }
        }
        private static int Draw(string id, int seed, string label, int count)
        {
            var limit = (1UL << 32) / (uint)count * (uint)count;
            using (var sha = SHA256.Create())
            for (var attempt = 0; ; attempt++)
            {
                var input = string.Format(CultureInfo.InvariantCulture, "kspsr:{0}:v1:{1}:{2}:{3}", id, seed, label, attempt);
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
                var value = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
                if (value < limit) return (int)(value % count);
            }
        }
        internal static ChallengeParameters Parameters(string id, int seed)
        {
            if (seed < 0 || (id != "mun-flag" && id != "first-dock")) throw new ArgumentException("Unsupported challenge or seed.");
            var dock = id == "first-dock";
            var budget = Draw(id, seed, "budget", 3);
            var initial = 300d * Draw(id, seed, "initial-ut", 30672);
            var result = new ChallengeParameters { challengeId = id, challengeVersion = 1, seed = seed,
                deltaVLimitMps = dock ? 4500 + 100 * Draw(id, seed, "delta-v", 31) : 5200 + 100 * Draw(id, seed, "delta-v", 53),
                budgetTier = Tiers[budget], budgetLimitFunds = Budgets[budget], initialUniversalTime = initial };
            if (!dock) return result;
            var template = DockTargetRegistry.Items[Draw(id, seed, "target-template", DockTargetRegistry.Items.Length)];
            result.setupRevision = DockTargetRegistry.SetupRevision;
            result.targetTemplateId = template.Id; result.targetTemplateSha256 = template.SourceSha256;
            result.targetTemplatePath = template.SourcePath; result.targetTemplateName = template.Name;
            result.targetDockingPartNames = (string[])template.DockingPartNames.Clone(); result.targetCompatiblePortCount = template.CompatiblePortCount;
            result.targetBody = "Kerbin"; result.targetAltitudeM = 200000 + 10000 * Draw(id, seed, "target-altitude", 15);
            result.targetInclinationDeg = Draw(id, seed, "target-inclination", 21);
            result.targetEccentricity = Draw(id, seed, "target-eccentricity", 16) / 100d;
            result.targetLanDeg = Draw(id, seed, "target-lan", 360); result.targetArgumentOfPeriapsisDeg = Draw(id, seed, "target-periapsis", 360);
            result.targetMeanAnomalyAtEpochRad = Draw(id, seed, "target-phase", 360) * Math.PI / 180d;
            result.targetEpochUniversalTime = initial; result.dockingPartName = "dockingPort2"; result.dockingNodeType = "size1";
            return result;
        }
    }
}
