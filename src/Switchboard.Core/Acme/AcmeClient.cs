#nullable enable

namespace Switchboard.Core.Acme
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Net.Security;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Settings;

    /// <summary>
    /// A minimal ACME (RFC 8555) client: directory, nonces, accounts (with external account binding), ordering a
    /// certificate through challenges, finalization, and download, and renewal information (ARI, RFC 9773). Signed requests that the service rejects with
    /// <c>badNonce</c> are retried with a fresh nonce.
    /// </summary>
    public sealed class AcmeClient : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The directory URL.
        /// </summary>
        public string DirectoryUrl { get; }

        #endregion

        #region Private-Members

        private const string _Header = "[AcmeClient] ";
        private const int _MaxNonceRetries = 5;
        private readonly AcmeSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly HttpClient _Http;
        private JsonObject? _Directory;
        private string? _Nonce;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">ACME settings.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <param name="handler">HTTP handler, for tests; null builds one that honors <see cref="AcmeSettings.TrustedCaCertificateFile"/>.</param>
        public AcmeClient(AcmeSettings settings, LoggingModule? logging = null, HttpMessageHandler? handler = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            DirectoryUrl = settings.DirectoryUrl;
            _Http = new HttpClient(handler ?? CreateHandler(settings), true)
            {
                Timeout = TimeSpan.FromMilliseconds(settings.RequestTimeoutMs)
            };
            _Http.DefaultRequestHeaders.UserAgent.ParseAdd("Switchboard-ACME/" + Constants.SoftwareVersion);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Fetch (once) and return the directory.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Directory JSON.</returns>
        public async Task<JsonObject> GetDirectoryAsync(CancellationToken token = default)
        {
            if (_Directory != null) return _Directory;
            using (HttpResponseMessage response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, DirectoryUrl), token).ConfigureAwait(false))
            {
                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw Problem(response, body, "Fetching the ACME directory");
                _Directory = ParseObject(body, "the ACME directory");
                foreach (string required in new[] { "newNonce", "newAccount", "newOrder" })
                {
                    if (String.IsNullOrEmpty(_Directory[required]?.GetValue<string>()))
                        throw new AcmeException("The ACME directory at " + DirectoryUrl + " has no " + required + " URL.");
                }
                return _Directory;
            }
        }

        /// <summary>
        /// Create an account with a new P-256 key, agreeing to the terms of service (which <see cref="AcmeSettings.AcceptTermsOfService"/>
        /// must allow) and binding the external account when one is configured.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account; the caller disposes it.</returns>
        public async Task<AcmeAccount> CreateAccountAsync(CancellationToken token = default)
        {
            JsonObject directory = await GetDirectoryAsync(token).ConfigureAwait(false);
            if (!_Settings.AcceptTermsOfService)
            {
                string tos = directory["meta"]?["termsOfService"]?.GetValue<string>() ?? "(not published)";
                throw new AcmeException("Acme.AcceptTermsOfService must be true to create an account. Read the ACME service's terms first: " + tos);
            }

            bool eabRequired = directory["meta"]?["externalAccountRequired"]?.GetValue<bool>() ?? false;
            bool haveEab = !String.IsNullOrEmpty(_Settings.ExternalAccountKeyId) && !String.IsNullOrEmpty(_Settings.ExternalAccountHmacKey);
            if (eabRequired && !haveEab)
                throw new AcmeException("The ACME service requires external account binding: set Acme.ExternalAccountKeyId and Acme.ExternalAccountHmacKey from your account with the service.");

            string newAccountUrl = directory["newAccount"]!.GetValue<string>();
            ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            try
            {
                JsonObject payload = new JsonObject { ["termsOfServiceAgreed"] = true };
                if (!String.IsNullOrWhiteSpace(_Settings.Email))
                    payload["contact"] = new JsonArray("mailto:" + _Settings.Email.Trim());
                if (haveEab)
                    payload["externalAccountBinding"] = AcmeJws.ExternalAccountBinding(key, _Settings.ExternalAccountKeyId!, _Settings.ExternalAccountHmacKey!, newAccountUrl);

                AcmeResponse response = await PostAsync(newAccountUrl, payload, key, null, token).ConfigureAwait(false);
                if (String.IsNullOrEmpty(response.Location)) throw new AcmeException("The ACME service created an account but did not return its URL.");
                _Logging?.Info(_Header + "created an ACME account at " + DirectoryUrl);
                return new AcmeAccount(response.Location, key);
            }
            catch
            {
                key.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Order a certificate: create the order, satisfy each pending authorization with the challenge provider,
        /// finalize with a signing request for the key, and download the chain.
        /// </summary>
        /// <param name="account">Account.</param>
        /// <param name="hostNames">Host names; at least one.</param>
        /// <param name="certificateKey">Key for the certificate.</param>
        /// <param name="provider">Challenge provider.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The PEM certificate chain, leaf first.</returns>
        public Task<string> OrderCertificateAsync(AcmeAccount account, IReadOnlyList<string> hostNames, AsymmetricAlgorithm certificateKey, IAcmeChallengeProvider provider, CancellationToken token = default)
        {
            return OrderCertificateAsync(account, hostNames, certificateKey, provider, null, token);
        }

        /// <summary>
        /// Order a certificate that replaces an earlier one (7.4.0): as the other overload, with the earlier
        /// certificate's ARI identifier sent as the order's <c>replaces</c> (RFC 9773 section 5) when the service offers
        /// renewal information. When the service refuses the order because of it (for example the certificate was already
        /// replaced), the order is placed again without it.
        /// </summary>
        /// <param name="account">Account.</param>
        /// <param name="hostNames">Host names; at least one.</param>
        /// <param name="certificateKey">Key for the certificate.</param>
        /// <param name="provider">Challenge provider.</param>
        /// <param name="replaces">ARI identifier of the certificate being replaced (<see cref="AcmeRenewalInfo.CertificateIdentifier"/>),
        /// or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The PEM certificate chain, leaf first.</returns>
        public async Task<string> OrderCertificateAsync(AcmeAccount account, IReadOnlyList<string> hostNames, AsymmetricAlgorithm certificateKey, IAcmeChallengeProvider provider, string? replaces, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            ArgumentNullException.ThrowIfNull(certificateKey);
            ArgumentNullException.ThrowIfNull(provider);
            if (hostNames == null || hostNames.Count < 1) throw new ArgumentException("At least one host name is required.", nameof(hostNames));

            // DNS-01 waits for the records to propagate before validation; that wait comes on top of the order timeout.
            int seconds = _Settings.OrderTimeoutSeconds;
            if (String.Equals(provider.ChallengeType, "dns-01", StringComparison.Ordinal) && !_Settings.Dns.SkipPropagationCheck)
                seconds += _Settings.Dns.PropagationTimeoutSeconds;
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
            CancellationToken ct = deadline.Token;

            try
            {
                JsonObject directory = await GetDirectoryAsync(ct).ConfigureAwait(false);
                JsonArray identifiers = new JsonArray();
                foreach (string host in hostNames) identifiers.Add(new JsonObject { ["type"] = "dns", ["value"] = host });
                string newOrderUrl = directory["newOrder"]!.GetValue<string>();
                bool sendReplaces = !String.IsNullOrEmpty(replaces) && !String.IsNullOrEmpty(directory["renewalInfo"]?.GetValue<string>());

                AcmeResponse created;
                if (sendReplaces)
                {
                    try
                    {
                        created = await PostAsync(newOrderUrl, new JsonObject { ["identifiers"] = identifiers.DeepClone(), ["replaces"] = replaces }, account.Key, account.Url, ct).ConfigureAwait(false);
                    }
                    catch (AcmeException e) when (e.StatusCode >= 400 && e.StatusCode != 429 && e.ProblemType != "urn:ietf:params:acme:error:rejectedIdentifier")
                    {
                        _Logging?.Info(_Header + "the ACME service refused the order as a replacement (" + e.Message + "); ordering without replaces");
                        created = await PostAsync(newOrderUrl, new JsonObject { ["identifiers"] = identifiers }, account.Key, account.Url, ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    created = await PostAsync(newOrderUrl, new JsonObject { ["identifiers"] = identifiers }, account.Key, account.Url, ct).ConfigureAwait(false);
                }
                if (String.IsNullOrEmpty(created.Location)) throw new AcmeException("The ACME service created an order but did not return its URL.");
                string orderUrl = created.Location;
                JsonObject order = created.Json();
                _Logging?.Info(_Header + "order created for " + String.Join(", ", hostNames) + (sendReplaces ? " (replacing " + replaces + ")" : ""));

                await AuthorizeAllAsync(account, order["authorizations"] as JsonArray ?? new JsonArray(), provider, ct).ConfigureAwait(false);

                order = await PollOrderAsync(account, orderUrl, new[] { "ready", "valid" }, ct).ConfigureAwait(false);
                if (Status(order) == "ready")
                {
                    string finalizeUrl = order["finalize"]?.GetValue<string>() ?? throw new AcmeException("The order has no finalize URL.");
                    byte[] csr = AcmeCertificates.CreateSigningRequest(certificateKey, hostNames);
                    await PostAsync(finalizeUrl, new JsonObject { ["csr"] = AcmeJws.Encode(csr) }, account.Key, account.Url, ct).ConfigureAwait(false);
                    order = await PollOrderAsync(account, orderUrl, new[] { "valid" }, ct).ConfigureAwait(false);
                }

                string certificateUrl = order["certificate"]?.GetValue<string>() ?? throw new AcmeException("The order is valid but has no certificate URL.");
                AcmeResponse download = await PostAsync(certificateUrl, null, account.Key, account.Url, ct, "application/pem-certificate-chain").ConfigureAwait(false);
                _Logging?.Info(_Header + "certificate issued for " + String.Join(", ", hostNames));
                return download.Body;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new AcmeException("The ACME order did not finish within " + seconds + " seconds (Acme.OrderTimeoutSeconds"
                    + (seconds != _Settings.OrderTimeoutSeconds ? " plus Acme.Dns.PropagationTimeoutSeconds" : "") + ").");
            }
        }

        /// <summary>
        /// Ask the service when to renew a certificate (ACME Renewal Information, RFC 9773). Unauthenticated.
        /// </summary>
        /// <param name="certificate">Certificate the service issued.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The suggested window, or null when the service does not offer renewal information.</returns>
        /// <exception cref="AcmeException">Thrown when the service answers with an error or something other than a
        /// renewal window.</exception>
        /// <exception cref="ArgumentException">Thrown when the certificate has no authority key identifier.</exception>
        public async Task<AcmeRenewalInfo?> GetRenewalInfoAsync(X509Certificate2 certificate, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(certificate);
            JsonObject directory = await GetDirectoryAsync(token).ConfigureAwait(false);
            string? baseUrl = directory["renewalInfo"]?.GetValue<string>();
            if (String.IsNullOrEmpty(baseUrl)) return null;
            string id = AcmeRenewalInfo.CertificateIdentifier(certificate);
            using (HttpResponseMessage response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, baseUrl.TrimEnd('/') + "/" + id), token).ConfigureAwait(false))
            {
                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw Problem(response, body, "Fetching renewal information");
                JsonObject info = ParseObject(body, "renewal information");
                DateTime start = ParseTime(info["suggestedWindow"]?["start"], "suggestedWindow.start");
                DateTime end = ParseTime(info["suggestedWindow"]?["end"], "suggestedWindow.end");
                if (end <= start) throw new AcmeException("The ACME service's renewal window ends before it starts.");
                string? explanation = null;
                try
                {
                    explanation = info["explanationURL"]?.GetValue<string>();
                }
                catch (InvalidOperationException)
                {
                }
                TimeSpan? retryAfter = null;
                RetryConditionHeaderValue? header = response.Headers.RetryAfter;
                if (header?.Delta != null) retryAfter = header.Delta.Value;
                else if (header?.Date != null) retryAfter = header.Date.Value - DateTimeOffset.UtcNow;
                return new AcmeRenewalInfo(id, start, end, explanation, retryAfter);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Http.Dispose();
        }

        #endregion

        #region Private-Methods

        // Present every pending challenge first, let the provider wait until all can be seen (DNS-01 propagation), then
        // ask the service to validate each and wait for the results; every presented response is cleaned up at the end.
        private async Task AuthorizeAllAsync(AcmeAccount account, JsonArray authorizations, IAcmeChallengeProvider provider, CancellationToken ct)
        {
            List<PresentedChallenge> presented = new List<PresentedChallenge>();
            try
            {
                foreach (JsonNode? node in authorizations)
                {
                    string? authzUrl = node?.GetValue<string>();
                    if (String.IsNullOrEmpty(authzUrl)) continue;
                    JsonObject authz = (await PostAsync(authzUrl, null, account.Key, account.Url, ct).ConfigureAwait(false)).Json();
                    string host = authz["identifier"]?["value"]?.GetValue<string>() ?? "(unknown)";
                    bool wildcard = authz["wildcard"]?.GetValue<bool>() ?? false;
                    string label = wildcard ? "*." + host : host;
                    string status = Status(authz);
                    if (status == "valid") continue;
                    if (status != "pending") throw new AcmeException("The authorization for " + label + " is " + status + ".");

                    JsonObject? challenge = null;
                    foreach (JsonNode? c in authz["challenges"] as JsonArray ?? new JsonArray())
                    {
                        if (c is JsonObject o && o["type"]?.GetValue<string>() == provider.ChallengeType) { challenge = o; break; }
                    }
                    if (challenge == null)
                    {
                        string hint = wildcard ? " (wildcard names need the dns-01 challenge: set Acme.ChallengeType to Dns01)" : "";
                        throw new AcmeException("The ACME service offered no " + provider.ChallengeType + " challenge for " + label + hint + ".");
                    }

                    string challengeToken = challenge["token"]?.GetValue<string>() ?? throw new AcmeException("The " + provider.ChallengeType + " challenge for " + label + " has no token.");
                    string challengeUrl = challenge["url"]?.GetValue<string>() ?? throw new AcmeException("The " + provider.ChallengeType + " challenge for " + label + " has no URL.");
                    string keyAuthorization = AcmeJws.KeyAuthorization(challengeToken, account.Key);

                    PresentedChallenge p = new PresentedChallenge(host, label, challengeToken, challengeUrl, authzUrl);
                    presented.Add(p);
                    await provider.PresentAsync(host, challengeToken, keyAuthorization, ct).ConfigureAwait(false);
                }
                if (presented.Count == 0) return;

                await provider.WaitUntilReadyAsync(ct).ConfigureAwait(false);
                foreach (PresentedChallenge p in presented)
                    await PostAsync(p.ChallengeUrl, new JsonObject(), account.Key, account.Url, ct).ConfigureAwait(false);

                foreach (PresentedChallenge p in presented)
                {
                    while (true)
                    {
                        AcmeResponse polled = await PostAsync(p.AuthorizationUrl, null, account.Key, account.Url, ct).ConfigureAwait(false);
                        JsonObject authz = polled.Json();
                        string status = Status(authz);
                        if (status == "valid")
                        {
                            _Logging?.Debug(_Header + p.Label + " validated with " + provider.ChallengeType);
                            break;
                        }
                        if (status != "pending" && status != "processing")
                            throw new AcmeException("Validation of " + p.Label + " failed: " + ChallengeError(authz, provider.ChallengeType), ChallengeErrorType(authz, provider.ChallengeType));
                        await Task.Delay(polled.RetryAfter, ct).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                foreach (PresentedChallenge p in presented)
                {
                    try
                    {
                        await provider.CleanupAsync(p.Host, p.Token, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        _Logging?.Warn(_Header + "challenge cleanup for " + p.Label + " failed: " + e.Message);
                    }
                }
            }
        }

        private async Task<JsonObject> PollOrderAsync(AcmeAccount account, string orderUrl, string[] until, CancellationToken ct)
        {
            while (true)
            {
                AcmeResponse polled = await PostAsync(orderUrl, null, account.Key, account.Url, ct).ConfigureAwait(false);
                JsonObject order = polled.Json();
                string status = Status(order);
                if (until.Contains(status)) return order;
                if (status == "invalid")
                {
                    string detail = order["error"]?["detail"]?.GetValue<string>() ?? "no detail given";
                    throw new AcmeException("The ACME order is invalid: " + detail, order["error"]?["type"]?.GetValue<string>());
                }
                await Task.Delay(polled.RetryAfter, ct).ConfigureAwait(false);
            }
        }

        private async Task<AcmeResponse> PostAsync(string url, JsonNode? payload, ECDsa key, string? accountUrl, CancellationToken ct, string? accept = null)
        {
            for (int attempt = 0; ; attempt++)
            {
                string nonce = await TakeNonceAsync(ct).ConfigureAwait(false);
                JsonObject jws = AcmeJws.Sign(key, url, nonce, accountUrl, payload?.DeepClone());
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes(jws.ToJsonString()))
                };
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/jose+json");
                if (accept != null) request.Headers.Accept.ParseAdd(accept);

                using (HttpResponseMessage response = await SendAsync(request, ct).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        return new AcmeResponse((int)response.StatusCode, body, response.Headers.Location?.ToString(), RetryAfter(response));
                    }

                    AcmeException problem = Problem(response, body, "ACME request to " + url);
                    if (problem.ProblemType == "urn:ietf:params:acme:error:badNonce" && attempt < _MaxNonceRetries)
                    {
                        _Logging?.Debug(_Header + "the ACME service rejected a nonce; retrying");
                        continue;
                    }
                    throw problem;
                }
            }
        }

        private async Task<string> TakeNonceAsync(CancellationToken ct)
        {
            // Every response's Replay-Nonce is kept for the next request (SendAsync); fetch one only when there is none.
            string? nonce = Interlocked.Exchange(ref _Nonce, null);
            if (nonce != null) return nonce;

            JsonObject directory = await GetDirectoryAsync(ct).ConfigureAwait(false);
            using (HttpResponseMessage response = await SendAsync(new HttpRequestMessage(HttpMethod.Head, directory["newNonce"]!.GetValue<string>()), ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode) throw Problem(response, "", "Fetching an ACME nonce");
            }
            nonce = Interlocked.Exchange(ref _Nonce, null);
            return nonce ?? throw new AcmeException("The ACME service returned no Replay-Nonce.");
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            HttpResponseMessage response;
            try
            {
                response = await _Http.SendAsync(request, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException e)
            {
                throw new AcmeException("Could not reach the ACME service at " + request.RequestUri + ": " + e.Message, inner: e);
            }
            catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
            {
                throw new AcmeException("The ACME service at " + request.RequestUri + " did not answer within " + _Settings.RequestTimeoutMs + " ms.", inner: e);
            }
            finally
            {
                request.Dispose();
            }

            if (response.Headers.TryGetValues("Replay-Nonce", out IEnumerable<string>? values))
            {
                string? nonce = values.FirstOrDefault();
                if (!String.IsNullOrEmpty(nonce)) Interlocked.Exchange(ref _Nonce, nonce);
            }
            return response;
        }

        private static AcmeException Problem(HttpResponseMessage response, string body, string what)
        {
            string? type = null;
            string? detail = null;
            try
            {
                if (!String.IsNullOrWhiteSpace(body) && JsonNode.Parse(body) is JsonObject problem)
                {
                    type = problem["type"]?.GetValue<string>();
                    detail = problem["detail"]?.GetValue<string>();
                    if (problem["subproblems"] is JsonArray subs && subs.Count > 0)
                    {
                        List<string> parts = new List<string>();
                        foreach (JsonNode? sub in subs)
                        {
                            string? subDetail = sub?["detail"]?.GetValue<string>();
                            string? subId = sub?["identifier"]?["value"]?.GetValue<string>();
                            if (subDetail != null) parts.Add((subId != null ? subId + ": " : "") + subDetail);
                        }
                        if (parts.Count > 0) detail = (detail ?? "") + " (" + String.Join("; ", parts) + ")";
                    }
                }
            }
            catch (JsonException)
            {
            }

            string message = what + " failed with HTTP " + (int)response.StatusCode;
            if (type != null) message += " " + type.Replace("urn:ietf:params:acme:error:", "", StringComparison.Ordinal);
            if (!String.IsNullOrEmpty(detail)) message += ": " + detail;
            return new AcmeException(message, type, (int)response.StatusCode);
        }

        private static TimeSpan RetryAfter(HttpResponseMessage response)
        {
            TimeSpan wait = TimeSpan.FromSeconds(1);
            RetryConditionHeaderValue? header = response.Headers.RetryAfter;
            if (header?.Delta != null) wait = header.Delta.Value;
            else if (header?.Date != null) wait = header.Date.Value - DateTimeOffset.UtcNow;
            if (wait < TimeSpan.FromMilliseconds(250)) wait = TimeSpan.FromMilliseconds(250);
            if (wait > TimeSpan.FromSeconds(10)) wait = TimeSpan.FromSeconds(10);
            return wait;
        }

        private static string Status(JsonObject o)
        {
            return o["status"]?.GetValue<string>() ?? "(none)";
        }

        private static string ChallengeError(JsonObject authz, string type)
        {
            foreach (JsonNode? c in authz["challenges"] as JsonArray ?? new JsonArray())
            {
                if (c?["type"]?.GetValue<string>() == type && c["error"] is JsonObject error)
                    return error["detail"]?.GetValue<string>() ?? error["type"]?.GetValue<string>() ?? "no detail given";
            }
            return "the authorization is " + Status(authz);
        }

        private static string? ChallengeErrorType(JsonObject authz, string type)
        {
            foreach (JsonNode? c in authz["challenges"] as JsonArray ?? new JsonArray())
            {
                if (c?["type"]?.GetValue<string>() == type && c["error"] is JsonObject error)
                    return error["type"]?.GetValue<string>();
            }
            return null;
        }

        private static DateTime ParseTime(JsonNode? node, string what)
        {
            string? text = null;
            try
            {
                text = node?.GetValue<string>();
            }
            catch (InvalidOperationException)
            {
            }
            if (text == null || !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime value))
                throw new AcmeException("The ACME service's renewal information has no valid " + what + ".");
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        private static JsonObject ParseObject(string body, string what)
        {
            try
            {
                if (JsonNode.Parse(body) is JsonObject o) return o;
            }
            catch (JsonException)
            {
            }
            throw new AcmeException("The ACME service returned something other than a JSON object for " + what + ".");
        }

        private static HttpMessageHandler CreateHandler(AcmeSettings settings)
        {
            SocketsHttpHandler handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
            if (!String.IsNullOrWhiteSpace(settings.TrustedCaCertificateFile))
            {
                X509Certificate2Collection roots = new X509Certificate2Collection();
                try
                {
                    roots.ImportFromPemFile(settings.TrustedCaCertificateFile);
                }
                catch (Exception e) when (e is IOException || e is CryptographicException || e is UnauthorizedAccessException)
                {
                    throw new AcmeException("Acme.TrustedCaCertificateFile could not be read: " + e.Message, inner: e);
                }
                handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
                {
                    if (errors == SslPolicyErrors.None) return true;
                    if ((errors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) != 0) return false;
                    if (certificate == null) return false;
                    using X509Chain custom = new X509Chain();
                    custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    custom.ChainPolicy.CustomTrustStore.AddRange(roots);
                    if (chain != null)
                    {
                        foreach (X509ChainElement element in chain.ChainElements) custom.ChainPolicy.ExtraStore.Add(element.Certificate);
                    }
                    return custom.Build(certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()));
                };
            }
            return handler;
        }

        #endregion

        #region Private-Classes

        private sealed class PresentedChallenge
        {
            public string Host { get; }
            public string Label { get; }
            public string Token { get; }
            public string ChallengeUrl { get; }
            public string AuthorizationUrl { get; }

            public PresentedChallenge(string host, string label, string token, string challengeUrl, string authorizationUrl)
            {
                Host = host;
                Label = label;
                Token = token;
                ChallengeUrl = challengeUrl;
                AuthorizationUrl = authorizationUrl;
            }
        }

        private sealed class AcmeResponse
        {
            public int StatusCode { get; }
            public string Body { get; }
            public string? Location { get; }
            public TimeSpan RetryAfter { get; }

            public AcmeResponse(int statusCode, string body, string? location, TimeSpan retryAfter)
            {
                StatusCode = statusCode;
                Body = body ?? "";
                Location = location;
                RetryAfter = retryAfter;
            }

            public JsonObject Json()
            {
                return ParseObject(Body, "a response");
            }
        }

        #endregion
    }
}
