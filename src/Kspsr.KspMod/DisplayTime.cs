using System;
using System.Globalization;

namespace Kspsr.KspMod
{
    internal static class DisplayTime
    {
        // Elapsed time is shown as M:SS or H:MM:SS, with total hours rather
        // than KSP calendar days so both clocks have the same readable format.
        internal static string Format(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "—";
            var whole = (long)Math.Floor(Math.Min(seconds, 315537897599d));
            var hours = whole / 3600; var minutes = whole / 60 % 60; var remainder = whole % 60;
            return hours > 0 ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, minutes, remainder)
                : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", minutes, remainder);
        }
    }
}
