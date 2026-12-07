#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Threading.Tasks;
    using Switchboard.Core.Models;
    using WatsonWebserver.Core;

    /// <summary>
    /// The readiness of one Switchboard instance: starting, ready, drained through the management API, or shutting
    /// down. Answers the readiness path (<see cref="Constants.ReadinessPath"/>) on every listener: 200 when
    /// <see cref="IsReady"/>, else 503. Shutting down wins over every other state and cannot be undone; a drain set
    /// while starting takes effect once startup ends.
    /// </summary>
    /// <remarks>Thread safe.</remarks>
    public sealed class InstanceReadiness
    {
        #region Public-Members

        /// <summary>
        /// The current state.
        /// </summary>
        public InstanceStateEnum State
        {
            get
            {
                lock (_Lock)
                {
                    if (_ShuttingDown) return InstanceStateEnum.ShuttingDown;
                    if (!_Started) return InstanceStateEnum.Starting;
                    if (_Drained) return InstanceStateEnum.Drained;
                    return InstanceStateEnum.Ready;
                }
            }
        }

        /// <summary>
        /// True when the readiness path answers 200 (<see cref="State"/> is <see cref="InstanceStateEnum.Ready"/>).
        /// </summary>
        public bool IsReady
        {
            get => State == InstanceStateEnum.Ready;
        }

        /// <summary>
        /// True when the instance was drained through <see cref="Drain"/> and not undrained since.
        /// </summary>
        public bool IsDrained
        {
            get
            {
                lock (_Lock) return _Drained;
            }
        }

        /// <summary>
        /// When <see cref="State"/> last changed, UTC.
        /// </summary>
        public DateTime ChangedUtc
        {
            get
            {
                lock (_Lock) return _ChangedUtc;
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private bool _Started = false;
        private bool _Drained = false;
        private bool _ShuttingDown = false;
        private DateTime _ChangedUtc = DateTime.UtcNow;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate in the <see cref="InstanceStateEnum.Starting"/> state.
        /// </summary>
        public InstanceReadiness()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Startup has finished: the instance is ready unless it was drained or is shutting down.
        /// </summary>
        public void MarkStarted()
        {
            lock (_Lock)
            {
                if (_Started) return;
                _Started = true;
                _ChangedUtc = DateTime.UtcNow;
            }
        }

        /// <summary>
        /// Report not ready while every listener keeps serving, for an active and standby switchover or before
        /// maintenance.
        /// </summary>
        /// <returns>False when the instance is shutting down (nothing changes); true otherwise.</returns>
        public bool Drain()
        {
            lock (_Lock)
            {
                if (_ShuttingDown) return false;
                if (!_Drained)
                {
                    _Drained = true;
                    _ChangedUtc = DateTime.UtcNow;
                }
                return true;
            }
        }

        /// <summary>
        /// Undo <see cref="Drain"/>.
        /// </summary>
        /// <returns>False when the instance is shutting down (nothing changes); true otherwise.</returns>
        public bool Undrain()
        {
            lock (_Lock)
            {
                if (_ShuttingDown) return false;
                if (_Drained)
                {
                    _Drained = false;
                    _ChangedUtc = DateTime.UtcNow;
                }
                return true;
            }
        }

        /// <summary>
        /// Shutdown has started: readiness answers 503 from now on. Cannot be undone.
        /// </summary>
        public void BeginShutdown()
        {
            lock (_Lock)
            {
                if (_ShuttingDown) return;
                _ShuttingDown = true;
                _ChangedUtc = DateTime.UtcNow;
            }
        }

        /// <summary>
        /// A snapshot of the state for the management API.
        /// </summary>
        /// <returns>Status. Never null.</returns>
        public InstanceStatus ToStatus()
        {
            lock (_Lock)
            {
                InstanceStateEnum state = _ShuttingDown
                    ? InstanceStateEnum.ShuttingDown
                    : (!_Started ? InstanceStateEnum.Starting : (_Drained ? InstanceStateEnum.Drained : InstanceStateEnum.Ready));
                return new InstanceStatus
                {
                    State = state,
                    Ready = state == InstanceStateEnum.Ready,
                    Drained = _Drained,
                    ChangedUtc = _ChangedUtc
                };
            }
        }

        /// <summary>
        /// Readiness handler (<c>GET</c> and <c>HEAD</c> on <see cref="Constants.ReadinessPath"/>): 200 with body
        /// <c>Ready</c>, or 503 with the state name (<c>Starting</c>, <c>Drained</c>, <c>ShuttingDown</c>); never cached,
        /// never authenticated.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="ctx"/> is null.</exception>
        public async Task RouteAsync(HttpContextBase ctx)
        {
            ArgumentNullException.ThrowIfNull(ctx);
            InstanceStateEnum state = State;
            ctx.Response.StatusCode = state == InstanceStateEnum.Ready ? 200 : 503;
            ctx.Response.ContentType = Constants.TextContentType;
            ctx.Response.Headers.Set("Cache-Control", "no-store");
            if (ctx.Request.Method == HttpMethod.HEAD) await ctx.Response.Send().ConfigureAwait(false);
            else await ctx.Response.Send(state.ToString()).ConfigureAwait(false);
        }

        #endregion
    }
}
