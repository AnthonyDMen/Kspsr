using System;

namespace Kspsr.KspMod
{
    internal sealed class CrewAvatarFacts
    {
        internal bool inFlight, exactStockModule, registeredPrefab, nativePrebuiltAsset, oneRosterCrew, standaloneEva, stockSeatParent, seatOccupant;
        internal string name, url, canonicalUrl, crewPartName;
    }
    internal static class CrewAvatarPolicy
    {
        internal static bool SameRosterIdentity(string name, int type, int gender, string expectedAvatar,
            string rosterName, int rosterType, int rosterGender, string rosterAvatar)
        {
            return !string.IsNullOrEmpty(name) && name == rosterName && type == rosterType && gender == rosterGender &&
                KnownName(expectedAvatar) && expectedAvatar == rosterAvatar;
        }
        internal static bool KnownName(string name)
        {
            return name == "kerbalEVA" || name == "kerbalEVAfemale" || name == "kerbalEVASlimSuit" || name == "kerbalEVASlimSuitFemale" ||
                name == "kerbalEVAVintage" || name == "kerbalEVAfemaleVintage" || name == "kerbalEVAFuture" || name == "kerbalEVAfemaleFuture";
        }
        internal static int NativeSlot(string name)
        {
            // PartLoader.CompileParts' native-prebuilt switch in stock 1.12.5.
            // Slot2 is the flag and deliberately never an avatar exception.
            switch (name)
            {
                case "kerbalEVA": return 0;
                case "kerbalEVAfemale": return 1;
                case "kerbalEVAVintage": return 3;
                case "kerbalEVAfemaleVintage": return 4;
                case "kerbalEVAFuture": return 5;
                case "kerbalEVAfemaleFuture": return 6;
                case "kerbalEVASlimSuit": return 7;
                case "kerbalEVASlimSuitFemale": return 8;
                default: return -1;
            }
        }
        internal static bool Allowed(CrewAvatarFacts value)
        {
            if (value == null || !value.inFlight || !value.exactStockModule || !value.registeredPrefab || !value.oneRosterCrew ||
                !KnownName(value.name) || value.name != value.crewPartName) return false;
            // Exact stock avatar assets only. Expansion suit/Serenity replacements
            // represent crew, never an exception for expansion construction parts.
            string suffix = "/" + value.name + "/" + value.name;
            // Native avatar entries bypass normal ParsePart's URL assignment.
            // A missing clone URL uses canonical metadata, never a made-up path.
            string source = string.IsNullOrEmpty(value.url) ? value.canonicalUrl : value.url;
            if (string.IsNullOrEmpty(source))
                return value.nativePrebuiltAsset && (value.standaloneEva || (value.stockSeatParent && value.seatOccupant));
            string path = source.Replace('\\', '/');
            bool baseSuit = value.name == "kerbalEVA" || value.name == "kerbalEVAfemale" || value.name == "kerbalEVASlimSuit" || value.name == "kerbalEVASlimSuitFemale";
            bool vintage = value.name == "kerbalEVAVintage" || value.name == "kerbalEVAfemaleVintage";
            if (!(baseSuit && path == "Squad/Parts/Prebuilt" + suffix) && path != "SquadExpansion/Serenity/Parts/Prebuilt" + suffix &&
                !(vintage && path == "SquadExpansion/MakingHistory/Parts/Prebuilt" + suffix)) return false;
            return value.standaloneEva || (value.stockSeatParent && value.seatOccupant);
        }
    }
}
