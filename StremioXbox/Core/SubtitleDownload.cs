using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Web.Http;

namespace StremioXbox.Core
{
    internal static class SubtitleDownload
    {
        internal const int MaxBytes = 2 * 1024 * 1024;
        private static readonly HttpClient Client = new HttpClient();

        public static async Task<byte[]> FetchAsync(Uri uri, CancellationToken stopped, Action<string> warn)
        {
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                var delay = TimeSpan.FromSeconds(attempt);
                try
                {
                    stopped.ThrowIfCancellationRequested();
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopped))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(15));
                        using (var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).AsTask(timeout.Token))
                        {
                            var status = (int)response.StatusCode;
                            if (response.IsSuccessStatusCode)
                            {
                                var data = await ReadAsync(response.Content, timeout.Token);
                                if (data == null) warn("Subtitle exceeds 2 MiB: " + uri.Host);
                                return data;
                            }

                            if (status != 429 && status < 500 || attempt == 4)
                            {
                                warn("Subtitle download " + status + ": " + uri.Host);
                                return null;
                            }

                            delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(attempt * 1.5);
                        }
                    }
                }
                catch (Exception ex)
                {
                    stopped.ThrowIfCancellationRequested();
                    if (attempt == 4)
                    {
                        warn("Subtitle download failed: " + uri.Host + " " + ex.GetType().Name);
                        return null;
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, Math.Min(10, delay.TotalSeconds))), stopped);
            }

            return null;
        }

        private static async Task<byte[]> ReadAsync(IHttpContent content, CancellationToken token)
        {
            if (content.Headers.ContentLength > MaxBytes) return null;

            // A chunked or compressed response may have no usable length. Bound decoded data too.
            using (var input = (await content.ReadAsInputStreamAsync().AsTask(token)).AsStreamForRead())
            using (var result = new MemoryStream())
            {
                var buffer = new byte[16384];
                while (true)
                {
                    var count = await input.ReadAsync(buffer, 0, buffer.Length, token);
                    if (count == 0) return result.ToArray();
                    if (result.Length + count > MaxBytes) return null;
                    result.Write(buffer, 0, count);
                }
            }
        }
    }
}
