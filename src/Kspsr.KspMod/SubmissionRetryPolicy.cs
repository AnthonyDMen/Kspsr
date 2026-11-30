using System;
using System.Globalization;

namespace Kspsr.KspMod
{
    internal static class SubmissionRetryPolicy
    {
        internal const int MaxAutomaticRetries = 3;
        internal static bool Transient(long status, bool networkError)
        { return status == 408 || status == 429 || (status >= 500 && status <= 599) || (status == 0 && networkError); }
        internal static double RetryAfter(string header, DateTimeOffset now)
        {
            double seconds;
            if (double.TryParse(header, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
                !double.IsNaN(seconds) && !double.IsInfinity(seconds) && seconds >= 0) return seconds;
            DateTimeOffset date;
            return DateTimeOffset.TryParse(header, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date)
                ? Math.Max(0, (date - now).TotalSeconds) : 0;
        }
        internal static double Delay(int retriesSoFar, bool transient, double retryAfterSeconds)
        {
            // Do not retry earlier than a long server Retry-After. Leave manual
            // retry available rather than keeping an unbounded background job.
            if (!transient || retriesSoFar < 0 || retriesSoFar >= MaxAutomaticRetries || retryAfterSeconds > 60 ||
                double.IsNaN(retryAfterSeconds) || double.IsInfinity(retryAfterSeconds)) return -1;
            return Math.Max(new[] { 2d, 5d, 10d }[retriesSoFar], Math.Max(0, retryAfterSeconds));
        }
    }
    internal sealed class SubmissionRetrySession
    {
        private readonly object owner;
        private bool cancelled;
        internal SubmissionRetrySession(object owner) { this.owner = owner; }
        internal void Cancel() { cancelled = true; }
        internal bool Active(object currentOwner, bool eligible)
        { return !cancelled && eligible && ReferenceEquals(owner, currentOwner); }
    }
}
