#nullable enable

namespace Switchboard.Core.Acme
{
    using System;
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;
    using SyslogLogging;
    using Switchboard.Core.Settings;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// The plain HTTP listener next to the TLS one. It answers HTTP-01 challenges at
    /// <c>/.well-known/acme-challenge/{token}</c> and redirects every other request to HTTPS (or answers 404 when
    /// <see cref="AcmeSettings.RedirectHttpToHttps"/> is off).
    /// </summary>
    public sealed class AcmeChallengeListener : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Port the listener is bound to.
        /// </summary>
        public int Port { get; }

        #endregion

        #region Private-Members

        private const string _Header = "[AcmeChallengeListener] ";
        private static readonly Regex _TokenPattern = new Regex("^[A-Za-z0-9_-]{1,256}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex _HostPattern = new Regex("^[A-Za-z0-9.-]{1,253}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private readonly HttpChallengeProvider _Provider;
        private readonly bool _Redirect;
        private readonly int _HttpsPort;
        private readonly LoggingModule? _Logging;
        private readonly Webserver _Server;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate and start listening.
        /// </summary>
        /// <param name="settings">ACME settings (address, port, redirect).</param>
        /// <param name="provider">Challenge provider holding the pending challenges.</param>
        /// <param name="httpsPort">Port of the TLS listener, for redirects unless <see cref="AcmeSettings.HttpsRedirectPort"/> is set.</param>
        /// <param name="logging">Logging module; may be null.</param>
        public AcmeChallengeListener(AcmeSettings settings, HttpChallengeProvider provider, int httpsPort, LoggingModule? logging)
        {
            ArgumentNullException.ThrowIfNull(settings);
            _Provider = provider ?? throw new ArgumentNullException(nameof(provider));
            _Redirect = settings.RedirectHttpToHttps;
            _HttpsPort = settings.HttpsRedirectPort > 0 ? settings.HttpsRedirectPort : httpsPort;
            _Logging = logging;
            Port = settings.HttpChallengePort;

            WebserverSettings web = new WebserverSettings { Hostname = settings.HttpChallengeHostname, Port = settings.HttpChallengePort };
            SwitchboardDaemon.RemoveDefaultCorsHeaders(web);
            _Server = new Webserver(web, HandleAsync);
            _Server.Start();
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            try
            {
                _Server.Stop();
            }
            catch (InvalidOperationException)
            {
            }
            _Server.Dispose();
        }

        /// <summary>
        /// Answer an HTTP-01 challenge request (<c>GET</c> or <c>HEAD</c> on <c>/.well-known/acme-challenge/{token}</c>)
        /// with the key authorization for the token, or 404 when the token is unknown. Used by this listener and, when
        /// ACME is enabled, by every gateway listener without TLS before routing.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <param name="provider">Challenge provider holding the pending challenges.</param>
        /// <param name="logging">Logging module; may be null.</param>
        /// <returns>True when the request was a challenge request and a response was sent; false when the path is not a
        /// challenge path (nothing is sent).</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="ctx"/> or <paramref name="provider"/> is null.</exception>
        public static async Task<bool> TryAnswerChallengeAsync(HttpContextBase ctx, HttpChallengeProvider provider, LoggingModule? logging)
        {
            ArgumentNullException.ThrowIfNull(ctx);
            ArgumentNullException.ThrowIfNull(provider);
            string path = ctx.Request.Url.RawWithoutQuery ?? "/";
            if (!path.StartsWith(HttpChallengeProvider.PathPrefix, StringComparison.Ordinal)) return false;

            bool readMethod = ctx.Request.Method == HttpMethod.GET || ctx.Request.Method == HttpMethod.HEAD;
            string challengeToken = path.Substring(HttpChallengeProvider.PathPrefix.Length);
            string? keyAuthorization = readMethod && _TokenPattern.IsMatch(challengeToken)
                ? await provider.FindAsync(challengeToken, ctx.Token).ConfigureAwait(false)
                : null;
            if (keyAuthorization == null)
            {
                logging?.Debug(_Header + "challenge request for an unknown token from " + ctx.Request.Source.IpAddress);
                await Send(ctx, 404, "Not found").ConfigureAwait(false);
                return true;
            }
            logging?.Debug(_Header + "answered a challenge request from " + ctx.Request.Source.IpAddress);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/octet-stream";
            await ctx.Response.Send(keyAuthorization).ConfigureAwait(false);
            return true;
        }

        #endregion

        #region Private-Methods

        private async Task HandleAsync(HttpContextBase ctx)
        {
            try
            {
                if (await TryAnswerChallengeAsync(ctx, _Provider, _Logging).ConfigureAwait(false)) return;

                string? host = HostWithoutPort(ctx.Request.Headers.Get("Host"));
                if (_Redirect && host != null)
                {
                    string target = "https://" + host + (_HttpsPort == 443 ? "" : ":" + _HttpsPort) + (ctx.Request.Url.RawWithQuery ?? "/");
                    ctx.Response.StatusCode = 301;
                    ctx.Response.Headers.Set("Location", target);
                    await ctx.Response.Send().ConfigureAwait(false);
                    return;
                }

                await Send(ctx, 404, "Not found").ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _Logging?.Warn(_Header + "request failed: " + e.Message);
                try
                {
                    await Send(ctx, 500, "Internal error").ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }
        }

        private static async Task Send(HttpContextBase ctx, int status, string body)
        {
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "text/plain";
            await ctx.Response.Send(body).ConfigureAwait(false);
        }

        private static string? HostWithoutPort(string? host)
        {
            if (String.IsNullOrWhiteSpace(host)) return null;
            host = host.Trim();
            if (host.StartsWith("[", StringComparison.Ordinal)) return null;
            int colon = host.IndexOf(':');
            if (colon >= 0) host = host.Substring(0, colon);
            return _HostPattern.IsMatch(host) ? host.ToLowerInvariant() : null;
        }

        #endregion
    }
}
