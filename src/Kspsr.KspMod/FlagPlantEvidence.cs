using System;

namespace Kspsr.KspMod
{
    internal static class FlagPlantEvidence
    {
        internal static EvidenceEvent FromObservedPlanter(EvidenceEvent observation, bool stockOriginMatches)
        {
            if (!stockOriginMatches) throw new InvalidOperationException("Flag plant does not match the active stock EVA's crew/mission origin.");
            string error = AttemptEvidenceBuffer.SampleError(observation);
            if (error != null) throw new InvalidOperationException("Planting EVA evidence unavailable: " + error);
            Guid vessel;
            if (observation.body != "Mun" || !Guid.TryParse(observation.vesselId, out vessel) || vessel == Guid.Empty)
                throw new InvalidOperationException("Planting EVA evidence requires an initialized Mun vessel UUID.");
            var result = WireJson.FromJson<EvidenceEvent>(WireJson.ToJson(observation));
            result.type = "completion";
            return result;
        }
    }
}
