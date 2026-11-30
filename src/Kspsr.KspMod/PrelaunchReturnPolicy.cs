namespace Kspsr.KspMod
{
    internal static class PrelaunchReturnPolicy
    {
        internal static bool Allowed(bool launched, bool launchEvent, bool ownBuildCache, bool kerbin, bool eva, bool onGround, double speed)
        {
            return !launched && !launchEvent && ownBuildCache && kerbin && !eva && onGround &&
                !double.IsNaN(speed) && !double.IsInfinity(speed) && speed >= 0 && speed <= 1d;
        }
    }
}
