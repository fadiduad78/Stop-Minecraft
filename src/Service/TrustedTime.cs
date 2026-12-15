using System;
using System.Globalization;
using System.Net;

namespace MinecraftGuardian
{
    internal static class TrustedTime
    {
        public static DateTimeOffset Read(string endpoint)
        {
            var uri = new UriBuilder(endpoint);
            string query = uri.Query.TrimStart('?');
            uri.Query = (query.Length == 0 ? "" : query + "&") + "guardian_nonce=" + Guid.NewGuid().ToString("N");
            var request = (HttpWebRequest)WebRequest.Create(uri.Uri);
            request.Method = "HEAD";
            request.Timeout = 8000;
            request.ReadWriteTimeout = 8000;
            request.AllowAutoRedirect = false;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.BypassCache);
            request.Headers[HttpRequestHeader.CacheControl] = "no-cache, no-store, max-age=0";

            using (var response = (HttpWebResponse)request.GetResponse())
            {
                var age = response.Headers["Age"];
                if ((int)response.StatusCode < 200 || (int)response.StatusCode >= 300 ||
                    (!string.IsNullOrEmpty(age) && age != "0") ||
                    !DateTimeOffset.TryParseExact(response.Headers["Date"], "r", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
                    throw new InvalidOperationException("The time endpoint did not return a fresh HTTPS Date header.");
                return utc;
            }
        }
    }
}
