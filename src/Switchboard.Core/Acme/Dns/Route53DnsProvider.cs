#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Xml;
    using System.Xml.Linq;
    using SyslogLogging;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Publishes DNS-01 challenge records in Amazon Route 53 through its REST API, signed with AWS Signature Version 4.
    /// Route 53 keeps one record set per name and type, so a value is added to (and removed from) the set that is
    /// there: the set is read, changed, and written back with <c>UPSERT</c> (or <c>DELETE</c> for the last value), then
    /// the change is awaited until <c>INSYNC</c>. Thread safe: changes are serialized.
    /// </summary>
    internal sealed class Route53DnsProvider : IDnsProvider, IDisposable
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name => "Route53";

        /// <summary>
        /// The clock used for signing; tests replace it.
        /// </summary>
        public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

        /// <summary>
        /// How long to wait for a change to be <c>INSYNC</c>. Default is the propagation timeout given at construction.
        /// </summary>
        public TimeSpan ChangeTimeout { get; set; }

        /// <summary>
        /// The pause between change status checks. Default is 2 seconds.
        /// </summary>
        public TimeSpan ChangePollInterval { get; set; } = TimeSpan.FromSeconds(2);

        #endregion

        #region Private-Members

        private const string _Header = "[AcmeDns] ";
        private static readonly XNamespace _Ns = "https://route53.amazonaws.com/doc/2013-04-01/";
        private readonly AcmeRoute53Settings _Settings;
        private readonly int _Ttl;
        private readonly LoggingModule? _Logging;
        private readonly DnsProviderHttp _Http;
        private readonly string _AccessKeyId;
        private readonly string _SecretAccessKey;
        private readonly string? _SessionToken;
        private readonly SemaphoreSlim _Changes = new SemaphoreSlim(1, 1);
        private List<KeyValuePair<string, string>>? _Zones;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Route 53 settings.</param>
        /// <param name="ttlSeconds">Record TTL.</param>
        /// <param name="timeoutMs">Request timeout.</param>
        /// <param name="changeTimeoutSeconds">How long to wait for a change to be in sync.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="handler">HTTP handler, for tests; null builds one.</param>
        /// <exception cref="DnsProviderException">Thrown when no credentials are configured or in the environment.</exception>
        public Route53DnsProvider(AcmeRoute53Settings settings, int ttlSeconds, int timeoutMs, int changeTimeoutSeconds, LoggingModule? logging, HttpMessageHandler? handler = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Ttl = ttlSeconds;
            _Logging = logging;
            if (!String.IsNullOrEmpty(settings.AccessKeyId))
            {
                _AccessKeyId = settings.AccessKeyId;
                _SecretAccessKey = settings.SecretAccessKey ?? "";
                _SessionToken = String.IsNullOrEmpty(settings.SessionToken) ? null : settings.SessionToken;
            }
            else
            {
                _AccessKeyId = Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID") ?? "";
                _SecretAccessKey = Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY") ?? "";
                string? env = Environment.GetEnvironmentVariable("AWS_SESSION_TOKEN");
                _SessionToken = !String.IsNullOrEmpty(settings.SessionToken) ? settings.SessionToken : (String.IsNullOrEmpty(env) ? null : env);
            }
            if (String.IsNullOrEmpty(_AccessKeyId) || String.IsNullOrEmpty(_SecretAccessKey))
                throw new DnsProviderException("Route 53 needs credentials: set Acme.Dns.Route53.AccessKeyId and SecretAccessKey, or the AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY environment variables.");
            ChangeTimeout = TimeSpan.FromSeconds(Math.Max(10, changeTimeoutSeconds));
            _Http = new DnsProviderHttp("Route 53", timeoutMs, handler);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task CreateTxtRecordAsync(string recordName, string value, CancellationToken token = default)
        {
            await ChangeAsync(recordName, value, true, token).ConfigureAwait(false);
            _Logging?.Debug(_Header + "Route 53: added a TXT value at " + recordName);
        }

        /// <inheritdoc />
        public async Task DeleteTxtRecordAsync(string recordName, string value, CancellationToken token = default)
        {
            await ChangeAsync(recordName, value, false, token).ConfigureAwait(false);
            _Logging?.Debug(_Header + "Route 53: removed a TXT value at " + recordName);
        }

        /// <summary>
        /// The <c>ChangeResourceRecordSets</c> request body for one change.
        /// </summary>
        /// <param name="action"><c>UPSERT</c> or <c>DELETE</c>.</param>
        /// <param name="recordName">Record name.</param>
        /// <param name="ttl">TTL.</param>
        /// <param name="values">TXT values (unquoted).</param>
        /// <returns>XML.</returns>
        public static string ChangeBatchXml(string action, string recordName, long ttl, IEnumerable<string> values)
        {
            XElement records = new XElement(_Ns + "ResourceRecords",
                values.Select(v => new XElement(_Ns + "ResourceRecord", new XElement(_Ns + "Value", Quote(v)))));
            XDocument doc = new XDocument(
                new XDeclaration("1.0", "UTF-8", null),
                new XElement(_Ns + "ChangeResourceRecordSetsRequest",
                    new XElement(_Ns + "ChangeBatch",
                        new XElement(_Ns + "Comment", "ACME challenge (Switchboard)"),
                        new XElement(_Ns + "Changes",
                            new XElement(_Ns + "Change",
                                new XElement(_Ns + "Action", action),
                                new XElement(_Ns + "ResourceRecordSet",
                                    new XElement(_Ns + "Name", recordName.TrimEnd('.') + "."),
                                    new XElement(_Ns + "Type", "TXT"),
                                    new XElement(_Ns + "TTL", ttl),
                                    records))))));
            return doc.Declaration + doc.ToString(SaveOptions.DisableFormatting);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Http.Dispose();
            _Changes.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task ChangeAsync(string recordName, string value, bool add, CancellationToken token)
        {
            string zone = await HostedZoneIdAsync(recordName, token).ConfigureAwait(false);
            await _Changes.WaitAsync(token).ConfigureAwait(false);
            try
            {
                RecordSet current = await ReadRecordSetAsync(zone, recordName, token).ConfigureAwait(false);
                List<string> values = current.Values.ToList();
                string action;
                long ttl;
                List<string> write;
                if (add)
                {
                    if (values.Contains(value, StringComparer.Ordinal)) return;
                    write = values.Concat(new[] { value }).ToList();
                    action = "UPSERT";
                    ttl = _Ttl;
                }
                else
                {
                    if (!values.Contains(value, StringComparer.Ordinal)) return;
                    List<string> rest = values.Where(v => !String.Equals(v, value, StringComparison.Ordinal)).ToList();
                    // DELETE must name the record set exactly as it is; UPSERT writes the values that stay.
                    action = rest.Count == 0 ? "DELETE" : "UPSERT";
                    write = rest.Count == 0 ? values : rest;
                    ttl = current.Ttl ?? _Ttl;
                }

                string xml = ChangeBatchXml(action, recordName, ttl, write);
                XDocument answer = await CallAsync(HttpMethod.Post, "/2013-04-01/hostedzone/" + zone + "/rrset/", null, xml, token, "changing the TXT record " + recordName).ConfigureAwait(false);
                string? changeId = answer.Descendants(_Ns + "ChangeInfo").Elements(_Ns + "Id").FirstOrDefault()?.Value;
                string? status = answer.Descendants(_Ns + "ChangeInfo").Elements(_Ns + "Status").FirstOrDefault()?.Value;
                if (add && changeId != null && status != "INSYNC") await WaitInSyncAsync(changeId, token).ConfigureAwait(false);
            }
            finally
            {
                _Changes.Release();
            }
        }

        private async Task WaitInSyncAsync(string changeId, CancellationToken token)
        {
            string id = changeId.Replace("/change/", "", StringComparison.Ordinal);
            DateTime deadline = DateTime.UtcNow + ChangeTimeout;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(ChangePollInterval, token).ConfigureAwait(false);
                XDocument answer = await CallAsync(HttpMethod.Get, "/2013-04-01/change/" + id, null, null, token, "reading change " + id).ConfigureAwait(false);
                if (answer.Descendants(_Ns + "Status").FirstOrDefault()?.Value == "INSYNC") return;
            }
            _Logging?.Warn(_Header + "Route 53 change " + id + " was not INSYNC within " + (int)ChangeTimeout.TotalSeconds + " seconds; continuing");
        }

        private async Task<RecordSet> ReadRecordSetAsync(string zone, string recordName, CancellationToken token)
        {
            string fqdn = recordName.TrimEnd('.') + ".";
            List<KeyValuePair<string, string>> query = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("name", fqdn),
                new KeyValuePair<string, string>("type", "TXT"),
                new KeyValuePair<string, string>("maxitems", "1")
            };
            XDocument answer = await CallAsync(HttpMethod.Get, "/2013-04-01/hostedzone/" + zone + "/rrset", query, null, token, "reading the TXT record " + recordName).ConfigureAwait(false);
            RecordSet result = new RecordSet();
            XElement? set = answer.Descendants(_Ns + "ResourceRecordSet").FirstOrDefault();
            if (set == null) return result;
            string name = (set.Element(_Ns + "Name")?.Value ?? "").Replace("\\052", "*", StringComparison.Ordinal);
            if (!String.Equals(name.TrimEnd('.'), fqdn.TrimEnd('.'), StringComparison.OrdinalIgnoreCase) || set.Element(_Ns + "Type")?.Value != "TXT") return result;
            if (Int64.TryParse(set.Element(_Ns + "TTL")?.Value, out long ttl)) result.Ttl = ttl;
            foreach (XElement v in set.Descendants(_Ns + "Value")) result.Values.Add(Unquote(v.Value));
            return result;
        }

        private async Task<string> HostedZoneIdAsync(string recordName, CancellationToken token)
        {
            if (_Settings.HostedZoneId != null) return _Settings.HostedZoneId;
            if (_Zones == null)
            {
                List<KeyValuePair<string, string>> zones = new List<KeyValuePair<string, string>>();
                string? marker = null;
                for (int page = 0; page < 50; page++)
                {
                    List<KeyValuePair<string, string>> query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("maxitems", "100") };
                    if (marker != null) query.Add(new KeyValuePair<string, string>("marker", marker));
                    XDocument answer = await CallAsync(HttpMethod.Get, "/2013-04-01/hostedzone", query, null, token, "listing hosted zones").ConfigureAwait(false);
                    foreach (XElement zone in answer.Descendants(_Ns + "HostedZone"))
                    {
                        bool privateZone = String.Equals(zone.Element(_Ns + "Config")?.Element(_Ns + "PrivateZone")?.Value, "true", StringComparison.OrdinalIgnoreCase);
                        string id = (zone.Element(_Ns + "Id")?.Value ?? "").Replace("/hostedzone/", "", StringComparison.Ordinal);
                        string name = (zone.Element(_Ns + "Name")?.Value ?? "").TrimEnd('.').ToLowerInvariant();
                        if (!privateZone && id.Length > 0 && name.Length > 0) zones.Add(new KeyValuePair<string, string>(name, id));
                    }
                    bool truncated = String.Equals(answer.Descendants(_Ns + "IsTruncated").FirstOrDefault()?.Value, "true", StringComparison.OrdinalIgnoreCase);
                    marker = answer.Descendants(_Ns + "NextMarker").FirstOrDefault()?.Value;
                    if (!truncated || String.IsNullOrEmpty(marker)) break;
                }
                _Zones = zones;
            }
            string target = recordName.TrimEnd('.').ToLowerInvariant();
            KeyValuePair<string, string> best = _Zones
                .Where(z => target == z.Key || target.EndsWith("." + z.Key, StringComparison.Ordinal))
                .OrderByDescending(z => z.Key.Length)
                .FirstOrDefault();
            if (best.Value == null)
                throw new DnsProviderException("No public Route 53 hosted zone the credentials can see contains " + recordName + ". Set Acme.Dns.Route53.HostedZoneId.");
            return best.Value;
        }

        private async Task<XDocument> CallAsync(HttpMethod method, string path, List<KeyValuePair<string, string>>? query, string? body, CancellationToken token, string what)
        {
            StringBuilder url = new StringBuilder(_Settings.Endpoint).Append(path);
            if (query != null && query.Count > 0)
                url.Append('?').Append(String.Join("&", query.Select(q => AwsSigV4Signer.Encode(q.Key) + "=" + AwsSigV4Signer.Encode(q.Value))));
            HttpRequestMessage request = new HttpRequestMessage(method, url.ToString());
            byte[] bytes = body == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(body);
            if (body != null)
            {
                request.Content = new ByteArrayContent(bytes);
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/xml");
            }
            AwsSigV4Signer.Sign(request, bytes, _AccessKeyId, _SecretAccessKey, _SessionToken, _Settings.Region, "route53", UtcNow());
            DnsProviderHttpResponse response = await _Http.SendAsync(request, token).ConfigureAwait(false);
            XDocument? doc = null;
            try
            {
                if (!String.IsNullOrWhiteSpace(response.Body)) doc = XDocument.Parse(response.Body);
            }
            catch (XmlException)
            {
            }
            if (response.IsSuccess) return doc ?? new XDocument();
            string? code = doc?.Descendants().FirstOrDefault(e => e.Name.LocalName == "Code")?.Value;
            string? message = doc?.Descendants().FirstOrDefault(e => e.Name.LocalName == "Message")?.Value;
            string detail = code != null || message != null ? (code + ": " + message).Trim(' ', ':') : DnsProviderHttp.Excerpt(response.Body);
            throw new DnsProviderException("Route 53 failed " + what + " (HTTP " + response.StatusCode + "): " + detail, response.StatusCode);
        }

        private static string Quote(string value)
        {
            return "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        }

        private static string Unquote(string value)
        {
            string v = value.Trim();
            if (v.Length >= 2 && v.StartsWith('"') && v.EndsWith('"')) v = v.Substring(1, v.Length - 2);
            return v.Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
        }

        #endregion

        #region Private-Classes

        private sealed class RecordSet
        {
            public List<string> Values { get; } = new List<string>();
            public long? Ttl { get; set; }
        }

        #endregion
    }
}
