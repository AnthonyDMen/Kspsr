using System;

namespace Kspsr.KspMod
{
    internal static class StockCrewAvatar
    {
        internal static bool Recognized(Part part) { string ignored; return Recognized(part, out ignored); }
        internal static bool Recognized(Part part, out string diagnostic)
        {
            diagnostic = "initialized: part=" + (part != null) + ", partInfo=" + (part != null && part.partInfo != null) +
                ", vessel=" + (part != null && part.vessel != null) + ", roster=" + (HighLogic.CurrentGame != null && HighLogic.CurrentGame.CrewRoster != null) +
                ", crewCount=" + (part == null || part.protoModuleCrew == null ? -1 : part.protoModuleCrew.Count);
            if (part == null || part.partInfo == null || part.vessel == null || HighLogic.CurrentGame == null ||
                HighLogic.CurrentGame.CrewRoster == null || part.protoModuleCrew == null || part.protoModuleCrew.Count != 1) return false;
            var crew = part.protoModuleCrew[0];
            var eva = part.FindModuleImplementing<KerbalEVA>();
            var registered = PartLoader.getPartInfoByName(part.partInfo.name);
            var seat = part.parent == null ? null : part.parent.FindModuleImplementing<KerbalSeat>();
            var registeredSeat = PartLoader.getPartInfoByName("seatExternalCmd");
            bool stockSeat = seat != null && seat.GetType() == typeof(KerbalSeat) && part.parent.partInfo != null &&
                part.parent.partInfo.name == "seatExternalCmd" && registeredSeat != null &&
                part.parent.partInfo.partUrl == registeredSeat.partUrl && part.parent.partInfo.partUrl != null &&
                part.parent.partInfo.partUrl.Replace('\\', '/').StartsWith("Squad/", StringComparison.Ordinal) && part.parent.vessel == part.vessel;
            // Stock clones AvailablePart and reloads roster objects. Compare
            // canonical asset provenance and stable crew identity, not managed
            // object-reference identity across those stock copies.
            var rosterCrew = crew == null || string.IsNullOrEmpty(crew.name) ? null : HighLogic.CurrentGame.CrewRoster[crew.name];
            var canonicalModule = registered == null || registered.partPrefab == null ? null : registered.partPrefab.FindModuleImplementing<KerbalEVA>();
            int nativeSlot = CrewAvatarPolicy.NativeSlot(part.partInfo.name);
            var loadedParts = PartLoader.LoadedPartsList;
            bool native = nativeSlot >= 0 && loadedParts != null && loadedParts.Count > nativeSlot &&
                ReferenceEquals(loadedParts[nativeSlot], registered) && registered != null && loadedParts[nativeSlot].name == part.partInfo.name;
            var facts = new CrewAvatarFacts {
                inFlight = HighLogic.LoadedSceneIsFlight, exactStockModule = eva != null && eva.GetType() == typeof(KerbalEVA),
                registeredPrefab = registered != null && registered.name == part.partInfo.name &&
                    (string.IsNullOrEmpty(part.partInfo.partUrl) || registered.partUrl == part.partInfo.partUrl) &&
                    canonicalModule != null && canonicalModule.GetType() == typeof(KerbalEVA),
                nativePrebuiltAsset = native,
                oneRosterCrew = rosterCrew != null && CrewAvatarPolicy.SameRosterIdentity(crew.name, (int)crew.type, (int)crew.gender, crew.GetKerbalEVAPartName(),
                    rosterCrew.name, (int)rosterCrew.type, (int)rosterCrew.gender, rosterCrew.GetKerbalEVAPartName()),
                name = part.partInfo.name, url = part.partInfo.partUrl, canonicalUrl = registered == null ? null : registered.partUrl,
                crewPartName = crew == null ? null : crew.GetKerbalEVAPartName(),
                standaloneEva = part.vessel.isEVA && part.vessel.rootPart == part && part.parent == null,
                stockSeatParent = stockSeat, seatOccupant = stockSeat && seat.Occupant != null &&
                    seat.Occupant.flightID == part.flightID && part.flightID != 0 && seat.Occupant.vessel == part.vessel };
            bool allowed = CrewAvatarPolicy.Allowed(facts);
            diagnostic = "name=" + facts.name + ", url=" + facts.url + ", expected=" + facts.crewPartName +
                ", canonicalUrl=" + facts.canonicalUrl + ", nativePrebuilt=" + facts.nativePrebuiltAsset + ", nativeSlot=" + nativeSlot +
                ", exactModule=" + facts.exactStockModule + ", canonicalAsset=" + facts.registeredPrefab + ", rosterCrew=" + facts.oneRosterCrew +
                ", standalone=" + facts.standaloneEva + ", stockSeat=" + facts.stockSeatParent + ", occupant=" + facts.seatOccupant +
                ", avatarFlightId=" + part.flightID + ", partStarted=" + part.started + ", evaReady=" + (eva != null && eva.Ready) +
                ", packed=" + part.vessel.packed + ", parent=" + (part.parent == null || part.parent.partInfo == null ? "<none>" : part.parent.partInfo.name);
            return allowed;
        }
    }
}
