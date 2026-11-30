using System;

namespace Kspsr.KspMod
{
    internal sealed class DockOrbitObservation
    {
        internal double eccentricity, inclinationDeg, smaM, periapsisAltitudeM, apoapsisAltitudeM, lanDeg, argumentOfPeriapsisDeg;
        internal double seededPositionErrorM, seededVelocityErrorMps;
    }
    // Orbit limits match the server's current seeded First to Dock setup.
    internal static class DockOrbitPolicy
    {
        internal const double KerbinRadiusM = 600000d;
        internal const double MinimumPeriapsisAltitudeM = 80000d;
        internal const double MaximumApoapsisAltitudeM = 481000d;
        internal static bool Valid(ChallengeParameters value)
        {
            if (value == null || !Stepped(value.targetAltitudeM, 200000, 340000, 10000) ||
                !Stepped(value.targetEccentricity, 0, 0.15, 0.01) || !Stepped(value.targetInclinationDeg, 0, 20, 1) ||
                !Stepped(value.targetLanDeg, 0, 359, 1) || !Stepped(value.targetArgumentOfPeriapsisDeg, 0, 359, 1) ||
                !Finite(value.targetMeanAnomalyAtEpochRad) || value.targetMeanAnomalyAtEpochRad < 0 || value.targetMeanAnomalyAtEpochRad >= Math.PI * 2)
                return false;
            var sma = KerbinRadiusM + value.targetAltitudeM;
            return PhysicalBounds(sma * (1d - value.targetEccentricity) - KerbinRadiusM,
                sma * (1d + value.targetEccentricity) - KerbinRadiusM);
        }
        internal static bool PhysicalBounds(double periapsisAltitudeM, double apoapsisAltitudeM)
        {
            return Finite(periapsisAltitudeM) && Finite(apoapsisAltitudeM) &&
                periapsisAltitudeM >= MinimumPeriapsisAltitudeM - 0.01d &&
                apoapsisAltitudeM <= MaximumApoapsisAltitudeM + 0.01d && periapsisAltitudeM <= apoapsisAltitudeM + 0.01d;
        }
        internal static bool Matches(ChallengeParameters setup, DockOrbitObservation actual)
        {
            return Valid(setup) && actual != null && Finite(actual.eccentricity) && Finite(actual.inclinationDeg) && Finite(actual.smaM) &&
                Math.Abs(actual.eccentricity - setup.targetEccentricity) <= 1e-8 && Math.Abs(actual.inclinationDeg - setup.targetInclinationDeg) <= 1e-8 &&
                Math.Abs(actual.smaM - (KerbinRadiusM + setup.targetAltitudeM)) <= 0.01d &&
                PhysicalBounds(actual.periapsisAltitudeM, actual.apoapsisAltitudeM) &&
                Finite(actual.lanDeg) && Finite(actual.argumentOfPeriapsisDeg) &&
                Finite(actual.seededPositionErrorM) && actual.seededPositionErrorM >= 0 && actual.seededPositionErrorM <= 0.1d &&
                Finite(actual.seededVelocityErrorMps) && actual.seededVelocityErrorMps >= 0 && actual.seededVelocityErrorMps <= 0.001d;
        }
        private static bool Finite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
        private static bool Stepped(double value, double minimum, double maximum, double step)
        {
            if (!Finite(value) || value < minimum - 1e-9 || value > maximum + 1e-9) return false;
            var count = (value - minimum) / step;
            return Math.Abs(count - Math.Round(count)) < 1e-9;
        }
    }
}
