#nullable enable

namespace Switchboard.Core.Caching
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Stores cached responses as objects in a PepperX container over its REST API. PepperX enforces each object's
    /// expiry itself (written with <c>x-pepperx-ttl-seconds</c>), and an expired object is invisible to reads
    /// immediately. Failures are logged at most once a minute and reported as misses or skipped writes.
    /// </summary>
    public sealed class PepperXResponseCacheStore : IResponseCacheStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => "pepperx";

        /// <summary>
        /// PepperX reports container sizes that include expired objects until its sweeper runs, so the store does
        /// not report a count.
        /// </summary>
        public long? EntryCount => null;

        /// <inheritdoc />
        public long? ByteCount => null;

        #endregion

        #region Private-Members

        private readonly string _Header = "[PepperXResponseCacheStore] ";
        private readonly PepperXCacheSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly HttpClient _Http;
        private readonly SemaphoreSlim _ContainerLock = new SemaphoreSlim(1, 1);
        private volatile bool _ContainerReady;
        private long _LastFailureLogTicks;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Node settings.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="handler">HTTP handler, for tests; null uses a default handler.</param>
        /// <exception cref="ArgumentNullException">Thrown when settings is null.</exception>
        public PepperXResponseCacheStore(PepperXCacheSettings settings, LoggingModule? logging = null, HttpMessageHandler? handler = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            _Http = handler != null ? new HttpClient(handler, false) : new HttpClient();
            _Http.BaseAddress = new Uri(_Settings.Url + "/");
            _Http.Timeout = TimeSpan.FromMilliseconds(_Settings.TimeoutMs);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            try
            {
                using HttpResponseMessage resp = await _Http.GetAsync(ObjectPath(key), token).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotFound || resp.StatusCode == HttpStatusCode.Gone) return null;
                if (!resp.IsSuccessStatusCode)
                {
                    LogFailure("read returned " + (int)resp.StatusCode);
                    return null;
                }

                return await resp.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is OperationCanceledException)
            {
                LogFailure("read failed: " + e.Message);
                return null;
            }
        }

        /// <inheritdoc />
        public async Task<bool> SetAsync(string key, byte[] value, TimeSpan timeToLive, CancellationToken token = default)
        {
            if (value == null || timeToLive <= TimeSpan.Zero) return false;
            try
            {
                if (!await EnsureContainerAsync(token).ConfigureAwait(false)) return false;

                using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, ObjectPath(key));
                req.Content = new ByteArrayContent(value);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                long seconds = Math.Max(1, (long)Math.Ceiling(timeToLive.TotalSeconds));
                req.Headers.TryAddWithoutValidation("x-pepperx-ttl-seconds", seconds.ToString());

                using HttpResponseMessage resp = await _Http.SendAsync(req, token).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotFound)
                {
                    // The container was deleted behind our back; recreate it on the next write.
                    _ContainerReady = false;
                    return false;
                }
                if (!resp.IsSuccessStatusCode)
                {
                    LogFailure("write returned " + (int)resp.StatusCode);
                    return false;
                }

                return true;
            }
            catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is OperationCanceledException)
            {
                LogFailure("write failed: " + e.Message);
                return false;
            }
        }

        /// <inheritdoc />
        public async Task<int> DeleteByPrefixAsync(string prefix, CancellationToken token = default)
        {
            int deleted = 0;
            string? continuation = null;
            try
            {
                while (true)
                {
                    Dictionary<string, object?> query = new Dictionary<string, object?>
                    {
                        { "MaxResults", 1000 },
                        { "Ordering", "KeyAscending" },
                        { "Prefix", String.IsNullOrEmpty(prefix) ? null : prefix },
                        { "ContinuationToken", continuation }
                    };

                    using StringContent body = new StringContent(JsonSerializer.Serialize(query), Encoding.UTF8, "application/json");
                    using HttpResponseMessage resp = await _Http.PostAsync("v1.0/containers/" + Uri.EscapeDataString(_Settings.Container) + "/objects/enumerate", body, token).ConfigureAwait(false);
                    if (resp.StatusCode == HttpStatusCode.NotFound) return deleted;
                    if (!resp.IsSuccessStatusCode)
                    {
                        LogFailure("enumerate returned " + (int)resp.StatusCode);
                        throw new ResponseCacheStoreException("PepperX enumerate returned " + (int)resp.StatusCode, deleted);
                    }

                    using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false));
                    List<string> keys = new List<string>();
                    if (doc.RootElement.TryGetProperty("Objects", out JsonElement objects) && objects.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement obj in objects.EnumerateArray())
                        {
                            if (obj.TryGetProperty("Key", out JsonElement k) && k.ValueKind == JsonValueKind.String) keys.Add(k.GetString()!);
                        }
                    }

                    foreach (string key in keys)
                    {
                        using HttpResponseMessage del = await _Http.DeleteAsync(ObjectPath(key), token).ConfigureAwait(false);
                        if (del.IsSuccessStatusCode) deleted++;
                        else if (del.StatusCode != HttpStatusCode.NotFound)
                        {
                            LogFailure("delete returned " + (int)del.StatusCode);
                            throw new ResponseCacheStoreException("PepperX delete returned " + (int)del.StatusCode, deleted);
                        }
                    }

                    bool end = !doc.RootElement.TryGetProperty("EndOfResults", out JsonElement eor) || eor.ValueKind != JsonValueKind.False;
                    continuation = doc.RootElement.TryGetProperty("ContinuationToken", out JsonElement ct) && ct.ValueKind == JsonValueKind.String ? ct.GetString() : null;
                    if (end || continuation == null || keys.Count == 0) return deleted;
                }
            }
            catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is OperationCanceledException || e is JsonException)
            {
                LogFailure("purge failed: " + e.Message);
                throw new ResponseCacheStoreException("PepperX could not be reached: " + e.Message, deleted, e);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Http.Dispose();
            _ContainerLock.Dispose();
        }

        #endregion

        #region Private-Methods

        private string ObjectPath(string key)
        {
            return "v1.0/containers/" + Uri.EscapeDataString(_Settings.Container) + "/object?key=" + Uri.EscapeDataString(key);
        }

        private async Task<bool> EnsureContainerAsync(CancellationToken token)
        {
            if (_ContainerReady) return true;
            await _ContainerLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_ContainerReady) return true;
                string json = JsonSerializer.Serialize(new Dictionary<string, object> { { "Name", _Settings.Container } });
                using StringContent body = new StringContent(json, Encoding.UTF8, "application/json");
                using HttpResponseMessage resp = await _Http.PutAsync("v1.0/containers", body, token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.Conflict)
                {
                    _ContainerReady = true;
                    return true;
                }

                LogFailure("creating container " + _Settings.Container + " returned " + (int)resp.StatusCode);
                return false;
            }
            finally
            {
                _ContainerLock.Release();
            }
        }

        private void LogFailure(string message)
        {
            long now = DateTime.UtcNow.Ticks;
            long last = Interlocked.Read(ref _LastFailureLogTicks);
            if (now - last < TimeSpan.TicksPerMinute) return;
            if (Interlocked.CompareExchange(ref _LastFailureLogTicks, now, last) != last) return;
            _Logging?.Warn(_Header + "PepperX at " + _Settings.Url + ": " + message + " (cache requests are served from the origin meanwhile)");
        }

        #endregion
    }
}
