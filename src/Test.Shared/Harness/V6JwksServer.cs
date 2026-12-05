namespace Test.Shared.Harness
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// A tiny local JWKS (JSON Web Key Set) server for JWT integration tests. It owns one or more RSA
    /// key pairs, publishes their public halves at <c>/jwks.json</c>, and signs tokens with them.
    /// Binds the IPv4 loopback on a port from <see cref="TestPorts"/>.
    /// </summary>
    public sealed class V6JwksServer : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The bound port.
        /// </summary>
        public int Port
        {
            get { return _Port; }
        }

        /// <summary>
        /// Absolute URL of the key set document.
        /// </summary>
        public string JwksUrl
        {
            get { return "http://127.0.0.1:" + _Port + "/jwks.json"; }
        }

        /// <summary>
        /// Number of key set requests served.
        /// </summary>
        public int RequestCount
        {
            get { return Volatile.Read(ref _RequestCount); }
        }

        /// <summary>
        /// HTTP status code returned for key set requests. Default 200.
        /// </summary>
        public int StatusCode
        {
            get { return _StatusCode; }
            set { _StatusCode = value; }
        }

        #endregion

        #region Private-Members

        private readonly int _Port;
        private readonly Dictionary<string, RSA> _Keys = new Dictionary<string, RSA>(StringComparer.Ordinal);
        private readonly HashSet<string> _Published = new HashSet<string>(StringComparer.Ordinal);
        private readonly object _Lock = new object();
        private Webserver? _Server;
        private int _RequestCount;
        private volatile int _StatusCode = 200;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a JWKS server with the given published key identifiers. Each identifier gets a fresh
        /// 2048-bit RSA key pair.
        /// </summary>
        /// <param name="keyIds">Key identifiers to create and publish.</param>
        public V6JwksServer(params string[] keyIds)
        {
            _Port = TestPorts.Next();
            foreach (string kid in keyIds ?? Array.Empty<string>())
                AddKey(kid, true);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create a key pair, optionally publishing it in the key set.
        /// </summary>
        /// <param name="kid">Key identifier.</param>
        /// <param name="publish">True to include the public key in the key set.</param>
        public void AddKey(string kid, bool publish)
        {
            ArgumentNullException.ThrowIfNull(kid);
            lock (_Lock)
            {
                _Keys[kid] = RSA.Create(2048);
                if (publish) _Published.Add(kid);
                else _Published.Remove(kid);
            }
        }

        /// <summary>
        /// Get the RSA key pair for a key identifier.
        /// </summary>
        /// <param name="kid">Key identifier.</param>
        /// <returns>The key pair.</returns>
        public RSA GetKey(string kid)
        {
            lock (_Lock) return _Keys[kid];
        }

        /// <summary>
        /// Start listening.
        /// </summary>
        public void Start()
        {
            WebserverSettings settings = new WebserverSettings();
            settings.Hostname = "127.0.0.1";
            settings.Port = _Port;
            _Server = new Webserver(settings, Route);
            _Server.Start();
        }

        /// <summary>
        /// Build the JSON key set document for the published keys.
        /// </summary>
        /// <returns>JSON text.</returns>
        public string BuildDocument()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"keys\":[");
            bool first = true;
            lock (_Lock)
            {
                foreach (string kid in _Published)
                {
                    RSAParameters p = _Keys[kid].ExportParameters(false);
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"kty\":\"RSA\",\"use\":\"sig\",\"alg\":\"RS256\",\"kid\":\"").Append(kid)
                        .Append("\",\"n\":\"").Append(Base64Url(p.Modulus!))
                        .Append("\",\"e\":\"").Append(Base64Url(p.Exponent!)).Append("\"}");
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            try
            {
                _Server?.Stop();
            }
            catch (Exception)
            {
                // ignore shutdown races
            }
            _Server?.Dispose();
            _Server = null;
            lock (_Lock)
            {
                foreach (RSA rsa in _Keys.Values) rsa.Dispose();
                _Keys.Clear();
            }
        }

        #endregion

        #region Private-Methods

        private async Task Route(HttpContextBase ctx)
        {
            Interlocked.Increment(ref _RequestCount);
            if (ctx.Request.Url.RawWithoutQuery != "/jwks.json")
            {
                ctx.Response.StatusCode = 404;
                await ctx.Response.Send().ConfigureAwait(false);
                return;
            }

            ctx.Response.StatusCode = _StatusCode;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.Send(BuildDocument()).ConfigureAwait(false);
        }

        private static string Base64Url(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        #endregion
    }
}
