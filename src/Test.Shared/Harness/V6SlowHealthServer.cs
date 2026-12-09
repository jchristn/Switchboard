namespace Test.Shared.Harness
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// A minimal, fully controllable health-check target for health-probe integration tests: every
    /// request gets the configured status code, optional body, optional Location header, after an
    /// optional delay. Used as a <c>HealthCheckRules.Port</c> override target so tests can control
    /// probe outcomes (slow responses, redirects) independently of the proxied origin.
    /// </summary>
    public sealed class V6SlowHealthServer : IDisposable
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
        /// Delay before responding, in milliseconds. Default 0.
        /// </summary>
        public int DelayMs
        {
            get { return _DelayMs; }
            set { _DelayMs = value; }
        }

        /// <summary>
        /// Status code returned. Default 200.
        /// </summary>
        public int StatusCode
        {
            get { return _StatusCode; }
            set { _StatusCode = value; }
        }

        /// <summary>
        /// Body returned; null sends no body.
        /// </summary>
        public string? Body
        {
            get { return _Body; }
            set { _Body = value; }
        }

        /// <summary>
        /// Location header value; null sends none.
        /// </summary>
        public string? Location
        {
            get { return _Location; }
            set { _Location = value; }
        }

        /// <summary>
        /// Number of requests received.
        /// </summary>
        public int RequestCount
        {
            get { return Volatile.Read(ref _RequestCount); }
        }

        /// <summary>
        /// Most requests that were being answered at the same time (counted from arrival until the response is
        /// sent). 7.2.0, for the no-overlap check of <c>V72Int_HealthInterval</c>.
        /// </summary>
        public int MaxInFlight
        {
            get { return Volatile.Read(ref _MaxInFlight); }
        }

        #endregion

        #region Private-Members

        private readonly int _Port;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private Webserver? _Server;
        private volatile int _DelayMs;
        private volatile int _StatusCode = 200;
        private volatile string? _Body;
        private volatile string? _Location;
        private int _RequestCount;
        private int _InFlight;
        private int _MaxInFlight;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create the server on a free port from <see cref="TestPorts"/>.
        /// </summary>
        public V6SlowHealthServer()
        {
            _Port = TestPorts.Next();
        }

        #endregion

        #region Public-Methods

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

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            try
            {
                _Stop.Cancel();
            }
            catch (Exception)
            {
                // ignore
            }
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
            _Stop.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task Route(HttpContextBase ctx)
        {
            Interlocked.Increment(ref _RequestCount);
            int inFlight = Interlocked.Increment(ref _InFlight);
            int seen = Volatile.Read(ref _MaxInFlight);
            while (inFlight > seen)
            {
                int was = Interlocked.CompareExchange(ref _MaxInFlight, inFlight, seen);
                if (was == seen) break;
                seen = was;
            }
            try
            {
                await RespondAsync(ctx).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _InFlight);
            }
        }

        private async Task RespondAsync(HttpContextBase ctx)
        {
            int delay = _DelayMs;
            if (delay > 0)
            {
                try
                {
                    await Task.Delay(delay, _Stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }

            try
            {
                ctx.Response.StatusCode = _StatusCode;
                string? location = _Location;
                if (location != null) ctx.Response.Headers.Add("Location", location);
                string? body = _Body;
                if (body != null) await ctx.Response.Send(body).ConfigureAwait(false);
                else await ctx.Response.Send().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // the prober may have timed out and closed the connection
            }
        }

        #endregion
    }
}
