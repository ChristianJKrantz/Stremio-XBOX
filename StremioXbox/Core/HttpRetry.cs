using System;
using Windows.Web.Http;

namespace StremioXbox.Core
{
    internal static class HttpRetry
    {
        public static TimeSpan? Delay(HttpResponseMessage response)
        {
            var retry = response.Headers.RetryAfter;
            if (retry == null || retry.Delta.HasValue) return retry?.Delta;
            if (!retry.Date.HasValue) return null;

            // Use the server's clock when available so clock skew cannot erase the wait.
            var remaining = retry.Date.Value - (response.Headers.Date ?? DateTimeOffset.UtcNow);
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }
}
