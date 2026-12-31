using System;
using System.Collections.Generic;

namespace Kspsr.KspMod
{
    internal static class PlaneRaceRules
    {
        internal const string Id = "kerbin-plane-race";
        internal const string Name = "Kerbin Flag Plane Race";
        internal const string Profile = "stock-air-breathing-only";

        private static readonly HashSet<string> JetParts = new HashSet<string>(StringComparer.Ordinal)
        {
            "miniJetEngine", "JetEngine", "turboFanEngine", "turboJet", "turboFanSize2", "RAPIER"
        };

        internal static bool Allows(AvailablePart available)
        {
            if (available == null || available.partUrl == null ||
                !available.partUrl.Replace('\\', '/').StartsWith("Squad/", StringComparison.Ordinal)) return false;
            var part = available.partPrefab;
            if (part == null || part.FindModuleImplementing<KerbalEVA>() != null) return false;
            if (part.FindModuleImplementing<ModuleRCS>() != null ||
                part.FindModuleImplementing<LaunchClamp>() != null ||
                part.FindModuleImplementing<ModuleResourceConverter>() != null) return false;
            // KSP classifies ordinary fuel tanks and plane fuselages as
            // Propulsion too, so category alone does not identify an engine.
            if (part.FindModuleImplementing<ModuleEngines>() != null && !JetParts.Contains(available.name)) return false;
            if (available.category == PartCategories.Propulsion && !JetParts.Contains(available.name) &&
                !part.Resources.Contains("LiquidFuel")) return false;
            foreach (var resource in part.Resources)
                if (resource.resourceName == "SolidFuel") return false;
            return available.category != PartCategories.FuelTank || !part.Resources.Contains("MonoPropellant") ||
                part.Resources.Contains("LiquidFuel");
        }

        internal static bool HasJet(IList<Part> parts)
        {
            foreach (var part in parts)
                if (part.partInfo != null && JetParts.Contains(part.partInfo.name)) return true;
            return false;
        }

        internal static bool ParametersValid(ChallengeParameters parameters)
        {
            var target = parameters.finishTarget;
            return parameters.partLimit > 0 && target != null && !string.IsNullOrWhiteSpace(target.id) &&
                !string.IsNullOrWhiteSpace(target.name) && target.radiusM == 1000 &&
                target.latitudeDeg >= -90 && target.latitudeDeg <= 90 &&
                target.longitudeDeg >= -180 && target.longitudeDeg <= 180;
        }

        internal static bool EmptyForbiddenResources(Part part)
        {
            bool changed = false;
            foreach (var resource in part.Resources)
            {
                if (!Forbidden(resource.resourceName) || resource.amount == 0) continue;
                resource.amount = 0;
                changed = true;
            }
            return changed;
        }

        internal static string CheckHardware(Part part, bool flight)
        {
            if (!Allows(part.partInfo)) return "Part is unavailable in the plane race: " + part.name;
            foreach (var resource in part.Resources)
                if (Forbidden(resource.resourceName) && resource.amount != 0)
                    return "Empty all oxidizer and monopropellant before launch.";
            foreach (var engine in part.FindModulesImplementing<ModuleEngines>())
            {
                if (AirBreathing(engine)) continue;
                if (part.partInfo.name != "RAPIER" || engine.engineID != "ClosedCycle")
                    return "Only stock liquid-fuel air-breathing propulsion is allowed.";
                if (flight && (engine.isEnabled || engine.EngineIgnited))
                    return "The R.A.P.I.E.R. must stay in air-breathing mode.";
            }
            return null;
        }

        private static bool Forbidden(string name) { return name == "Oxidizer" || name == "MonoPropellant"; }

        private static bool AirBreathing(ModuleEngines engine)
        {
            bool air = false, fuel = false;
            foreach (var propellant in engine.propellants)
            {
                if (propellant.name == "IntakeAir") air = true;
                else if (propellant.name == "LiquidFuel") fuel = true;
                else return false;
            }
            return air && fuel;
        }

        internal static void LockRapier(Part part, bool flight)
        {
            if (part.partInfo == null || part.partInfo.name != "RAPIER") return;
            var mode = part.FindModuleImplementing<MultiModeEngine>();
            if (mode == null) return;
            if (!mode.runningPrimary) mode.SetPrimary(false);
            mode.autoSwitch = false;
            foreach (BaseEvent modeEvent in mode.Events)
            {
                modeEvent.active = false;
                modeEvent.guiActive = false;
                modeEvent.guiActiveEditor = false;
            }
            foreach (BaseAction action in mode.Actions) action.active = false;
            if (flight)
                foreach (var engine in part.FindModulesImplementing<ModuleEngines>())
                    if (engine.engineID == "ClosedCycle")
                    {
                        if (engine.EngineIgnited) engine.Shutdown();
                        engine.isEnabled = false;
                        engine.enabled = false;
                    }
        }

        internal static double DistanceM(PlaneRaceTarget target, double latitude, double longitude)
        {
            const double radians = Math.PI / 180;
            double deltaLat = Math.Sin((latitude - target.latitudeDeg) * radians / 2);
            double deltaLon = Math.Sin((longitude - target.longitudeDeg) * radians / 2);
            double haversine = deltaLat * deltaLat + deltaLon * deltaLon * Math.Cos(latitude * radians) * Math.Cos(target.latitudeDeg * radians);
            return 1200000 * Math.Asin(Math.Sqrt(Math.Max(0, Math.Min(haversine, 1))));
        }

        internal static double Bearing(PlaneRaceTarget target, double latitude, double longitude)
        {
            const double radians = Math.PI / 180;
            double fromLat = latitude * radians;
            double toLat = target.latitudeDeg * radians;
            double deltaLon = (target.longitudeDeg - longitude) * radians;
            double y = Math.Sin(deltaLon) * Math.Cos(toLat);
            double x = Math.Cos(fromLat) * Math.Sin(toLat) - Math.Sin(fromLat) * Math.Cos(toLat) * Math.Cos(deltaLon);
            return (Math.Atan2(y, x) / radians + 360) % 360;
        }
    }
}
