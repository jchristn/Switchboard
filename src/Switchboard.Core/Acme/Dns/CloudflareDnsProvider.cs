#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Publishes DNS-01 challenge records through Cloudflare's API (v4) with an API token. Each value is its own TXT
    /// record, so several can sit at one name; the zone is <see cref="AcmeCloudflareSettings.ZoneId"/> or found by
    /// name. Thread safe.
    /// </summary>
    internal sealed class CloudflareDnsProvider : IDnsProvider, IDisposable
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => "Cloudflare";

        #endregion

        #region Private-Members

        private const string _Header = "[AcmeDns] ";
        private readonly AcmeCloudflareSettings _Settings;
        private readonly int _Ttl;
        private readonly LoggingModule? _Logging;
        private readonly DnsProviderHttp _Http;
        private readonly ConcurrentDictionary<string, string> _ZoneByName = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _RecordIds = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Cloudflare settings.</param>
        /// <param name="ttlSeconds">Record TTL.</param>
        /// <param name="timeoutMs">Request timeout.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="handler">HTTP handler, for tests; null builds one.</param>
        public CloudflareDnsProvider(AcmeCloudflareSettings settings, int ttlSeconds, int timeoutMs, LoggingModule? logging, HttpMessageHandler? handler = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (String.IsNullOrWhiteSpace(settings.ApiToken)) throw new DnsProviderException("Acme.Dns.Cloudflare.ApiToken is required.");
            // Cloudflare's lowest TTL is 60 seconds (1 means automatic).
            _Ttl = ttlSeconds < 60 ? 60 : ttlSeconds;
            _Logging = logging;
            _Http = new DnsProviderHttp(Name, timeoutMs, handler);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task CreateTxtRecordAsync(string recordName, string value, CancellationToken token = default)
        {
            string zone = await ZoneIdAsync(recordName, token).ConfigureAwait(false);
            JsonObject body = new JsonObject
            {
                ["type"] = "TXT",
                ["name"] = recordName,
                ["content"] = value,
                ["ttl"] = _Ttl,
                ["comment"] = "ACME challenge (Switchboard)"
            };
            JsonObject result = await CallAsync(HttpMethod.Post, "/zones/" + Uri.EscapeDataString(zone) + "/dns_records", body, token, "creating the TXT record " + recordName).ConfigureAwait(false);
            string? id = result["result"]?["id"]?.GetValue<string>();
            if (!String.IsNullOrEmpty(id)) _RecordIds[Key(recordName, value)] = id;
            _Logging?.Debug(_Header + "Cloudflare: created TXT " + recordName);
        }

        /// <inheritdoc />
        public async Task DeleteTxtRecordAsync(string recordName, string value, CancellationToken token = default)
        {
            string zone = await ZoneIdAsync(recordName, token).ConfigureAwait(false);
            List<string> ids = new List<string>();
            if (_RecordIds.TryRemove(Key(recordName, value), out string? known))
            {
                ids.Add(known);
            }
            else
            {
                JsonObject list = await CallAsync(HttpMethod.Get, "/zones/" + Uri.EscapeDataString(zone) + "/dns_records?type=TXT&per_page=100&name=" + Uri.EscapeDataString(recordName), null, token, "listing the TXT records at " + recordName).ConfigureAwait(false);
                foreach (JsonNode? record in list["result"] as JsonArray ?? new JsonArray())
                {
                    string content = (record?["content"]?.GetValue<string>() ?? "").Trim().Trim('"');
                    string? id = record?["id"]?.GetValue<string>();
                    if (id != null && String.Equals(content, value, StringComparison.Ordinal)) ids.Add(id);
                }
            }
            foreach (string id in ids)
            {
                await CallAsync(HttpMethod.Delete, "/zones/" + Uri.EscapeDataString(zone) + "/dns_records/" + Uri.EscapeDataString(id), null, token, "deleting the TXT record " + recordName, allowNotFound: true).ConfigureAwait(false);
            }
            _Logging?.Debug(_Header + "Cloudflare: deleted TXT " + recordName);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Http.Dispose();
        }

        #endregion

        #region Private-Methods

        private static string Key(string recordName, string value)
        {
            return recordName.ToLowerInvariant() + "|" + value;
        }

        private async Task<string> ZoneIdAsync(string recordName, CancellationToken token)
        {
            if (_Settings.ZoneId != null) return _Settings.ZoneId;
            string[] labels = recordName.TrimEnd('.').Split('.');
            // Longest candidate first, never the whole record name's first label, and at least two labels.
            for (int i = 1; i <= labels.Length - 2; i++)
            {
                string candidate = String.Join(".", labels, i, labels.Length - i);
                if (_ZoneByName.TryGetValue(candidate, out string? cached)) return cached;
                JsonObject found = await CallAsync(HttpMethod.Get, "/zones?name=" + Uri.EscapeDataString(candidate), null, token, "finding the zone of " + recordName).ConfigureAwait(false);
                if (found["result"] is JsonArray zones && zones.Count > 0)
                {
                    string? id = zones[0]?["id"]?.GetValue<string>();
                    if (!String.IsNullOrEmpty(id))
                    {
                        _ZoneByName[candidate] = id;
                        return id;
                    }
                }
            }
            throw new DnsProviderException("No Cloudflare zone the API token can see contains " + recordName + ". Set Acme.Dns.Cloudflare.ZoneId, or give the token Zone:Zone:Read.");
        }

        private async Task<JsonObject> CallAsync(HttpMethod method, string path, JsonObject? body, CancellationToken token, string what, bool allowNotFound = false)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, _Settings.ApiUrl + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _Settings.ApiToken);
            if (body != null)
            {
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }
            DnsProviderHttpResponse response = await _Http.SendAsync(request, token).ConfigureAwait(false);
            if (allowNotFound && response.StatusCode == 404) return new JsonObject();
            JsonObject? json = null;
            try
            {
                json = JsonNode.Parse(response.Body) as JsonObject;
            }
            catch (JsonException)
            {
            }
            bool success = response.IsSuccess && (json?["success"]?.GetValue<bool>() ?? false);
            if (success) return json!;

            List<string> errors = new List<string>();
            foreach (JsonNode? e in json?["errors"] as JsonArray ?? new JsonArray())
            {
                string? message = e?["message"]?.GetValue<string>();
                if (message != null) errors.Add((e?["code"] != null ? e["code"]!.ToJsonString() + " " : "") + message);
            }
            string detail = errors.Count > 0 ? String.Join("; ", errors) : DnsProviderHttp.Excerpt(response.Body);
            throw new DnsProviderException("Cloudflare failed " + what + " (HTTP " + response.StatusCode + "): " + detail, response.StatusCode);
        }

        #endregion
    }
}
