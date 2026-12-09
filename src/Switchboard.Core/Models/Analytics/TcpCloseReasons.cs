#nullable enable

namespace Switchboard.Core.Models.Analytics
{
    using System;

    /// <summary>
    /// The F11.2 mapping of TCP close reasons: the outcome group of each reason, the metric label values, and which
    /// reasons count as errors for history sampling (<c>AlwaysRecordErrors</c>). Thread-safe (stateless).
    /// </summary>
    public static class TcpCloseReasons
    {
        #region Public-Methods

        /// <summary>
        /// The outcome group of a close reason.
        /// </summary>
        /// <param name="reason">Close reason.</param>
        /// <returns>Outcome group.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown for an undefined value.</exception>
        public static TcpOutcomeEnum ToOutcome(TcpCloseReasonEnum reason)
        {
            switch (reason)
            {
                case TcpCloseReasonEnum.ClientFin:
                case TcpCloseReasonEnum.OriginFin:
                case TcpCloseReasonEnum.HandlerClosed:
                    return TcpOutcomeEnum.Clean;
                case TcpCloseReasonEnum.ConnectRefused:
                case TcpCloseReasonEnum.ConnectTimeout:
                case TcpCloseReasonEnum.DnsError:
                case TcpCloseReasonEnum.NoHealthyOrigin:
                    return TcpOutcomeEnum.DialFailure;
                case TcpCloseReasonEnum.ClientRst:
                case TcpCloseReasonEnum.OriginRst:
                case TcpCloseReasonEnum.IdleTimeout:
                case TcpCloseReasonEnum.LifetimeExceeded:
                case TcpCloseReasonEnum.HandlerError:
                    return TcpOutcomeEnum.ResetOrTimeout;
                case TcpCloseReasonEnum.RejectedLimit:
                case TcpCloseReasonEnum.RejectedFilter:
                case TcpCloseReasonEnum.NoEndpoint:
                case TcpCloseReasonEnum.ProxyProtocolRejected:
                    return TcpOutcomeEnum.Rejected;
                case TcpCloseReasonEnum.Drained:
                case TcpCloseReasonEnum.ShutDown:
                    return TcpOutcomeEnum.Drained;
                default:
                    throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown TCP close reason.");
            }
        }

        /// <summary>
        /// True for a reason whose outcome is not <see cref="TcpOutcomeEnum.Clean"/>: the connection is kept by
        /// <c>AlwaysRecordErrors</c>.
        /// </summary>
        /// <param name="reason">Close reason.</param>
        /// <returns>True when the connection did not close cleanly.</returns>
        public static bool IsError(TcpCloseReasonEnum reason)
        {
            return ToOutcome(reason) != TcpOutcomeEnum.Clean;
        }

        /// <summary>
        /// The analytics status class of a close reason (ANALYTICS.md, TCP close reasons and outcomes): clean closes,
        /// drains, shutdowns, and sessions a handler ended are <see cref="StatusClassEnum.Success"/>; a client reset, an
        /// idle or lifetime limit, and rejections at accept are <see cref="StatusClassEnum.ClientError"/>; an origin
        /// reset, dial failures, and handler errors are <see cref="StatusClassEnum.ServerError"/>.
        /// </summary>
        /// <param name="reason">Close reason.</param>
        /// <returns>Status class.</returns>
        public static StatusClassEnum ToStatusClass(TcpCloseReasonEnum reason)
        {
            switch (reason)
            {
                case TcpCloseReasonEnum.ClientFin:
                case TcpCloseReasonEnum.OriginFin:
                case TcpCloseReasonEnum.HandlerClosed:
                case TcpCloseReasonEnum.Drained:
                case TcpCloseReasonEnum.ShutDown:
                    return StatusClassEnum.Success;
                case TcpCloseReasonEnum.ClientRst:
                case TcpCloseReasonEnum.IdleTimeout:
                case TcpCloseReasonEnum.LifetimeExceeded:
                case TcpCloseReasonEnum.RejectedLimit:
                case TcpCloseReasonEnum.RejectedFilter:
                case TcpCloseReasonEnum.NoEndpoint:
                case TcpCloseReasonEnum.ProxyProtocolRejected:
                    return StatusClassEnum.ClientError;
                default:
                    return StatusClassEnum.ServerError;
            }
        }

        /// <summary>
        /// True for the outcome groups that count as failed sessions (<see cref="TcpOutcomeEnum.DialFailure"/>,
        /// <see cref="TcpOutcomeEnum.ResetOrTimeout"/>, <see cref="TcpOutcomeEnum.Rejected"/>) in the session statistics
        /// and time series. <see cref="TcpOutcomeEnum.Clean"/> and <see cref="TcpOutcomeEnum.Drained"/> are not.
        /// </summary>
        /// <param name="outcome">Outcome group.</param>
        /// <returns>True for a failed session.</returns>
        public static bool IsFailure(TcpOutcomeEnum outcome)
        {
            return outcome == TcpOutcomeEnum.DialFailure || outcome == TcpOutcomeEnum.ResetOrTimeout || outcome == TcpOutcomeEnum.Rejected;
        }

        /// <summary>
        /// The metric label value of a close reason: lower case with underscores (<c>client_fin</c>, <c>origin_fin</c>,
        /// <c>client_rst</c>, <c>origin_rst</c>, <c>idle_timeout</c>, <c>lifetime</c>, <c>connect_refused</c>,
        /// <c>connect_timeout</c>, <c>dns_error</c>, <c>no_healthy_origin</c>, <c>rejected_limit</c>,
        /// <c>rejected_filter</c>, <c>no_endpoint</c>, <c>drained</c>, <c>shut_down</c>, <c>proxy_protocol_rejected</c>,
        /// <c>handler_closed</c>, <c>handler_error</c>).
        /// </summary>
        /// <param name="reason">Close reason.</param>
        /// <returns>Label value.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown for an undefined value.</exception>
        public static string LabelOf(TcpCloseReasonEnum reason)
        {
            switch (reason)
            {
                case TcpCloseReasonEnum.ClientFin: return "client_fin";
                case TcpCloseReasonEnum.OriginFin: return "origin_fin";
                case TcpCloseReasonEnum.ClientRst: return "client_rst";
                case TcpCloseReasonEnum.OriginRst: return "origin_rst";
                case TcpCloseReasonEnum.IdleTimeout: return "idle_timeout";
                case TcpCloseReasonEnum.LifetimeExceeded: return "lifetime";
                case TcpCloseReasonEnum.ConnectRefused: return "connect_refused";
                case TcpCloseReasonEnum.ConnectTimeout: return "connect_timeout";
                case TcpCloseReasonEnum.DnsError: return "dns_error";
                case TcpCloseReasonEnum.NoHealthyOrigin: return "no_healthy_origin";
                case TcpCloseReasonEnum.RejectedLimit: return "rejected_limit";
                case TcpCloseReasonEnum.RejectedFilter: return "rejected_filter";
                case TcpCloseReasonEnum.NoEndpoint: return "no_endpoint";
                case TcpCloseReasonEnum.Drained: return "drained";
                case TcpCloseReasonEnum.ShutDown: return "shut_down";
                case TcpCloseReasonEnum.ProxyProtocolRejected: return "proxy_protocol_rejected";
                case TcpCloseReasonEnum.HandlerClosed: return "handler_closed";
                case TcpCloseReasonEnum.HandlerError: return "handler_error";
                default:
                    throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown TCP close reason.");
            }
        }

        /// <summary>
        /// Parse a close reason name (<c>ClientFin</c>) or label value (<c>client_fin</c>), case-insensitively. Numeric
        /// values are rejected.
        /// </summary>
        /// <param name="value">Name or label.</param>
        /// <param name="reason">Parsed reason.</param>
        /// <returns>True when the value names a defined reason.</returns>
        public static bool TryParse(string? value, out TcpCloseReasonEnum reason)
        {
            reason = TcpCloseReasonEnum.ClientFin;
            if (String.IsNullOrWhiteSpace(value)) return false;
            string trimmed = value.Trim();
            if (Char.IsDigit(trimmed[0]) || trimmed[0] == '-' || trimmed[0] == '+') return false;
            foreach (TcpCloseReasonEnum candidate in Enum.GetValues<TcpCloseReasonEnum>())
            {
                if (String.Equals(candidate.ToString(), trimmed, StringComparison.OrdinalIgnoreCase)
                    || String.Equals(LabelOf(candidate), trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    reason = candidate;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Parse an outcome group name (<c>DialFailure</c>), case-insensitively. Numeric values are rejected.
        /// </summary>
        /// <param name="value">Name.</param>
        /// <param name="outcome">Parsed outcome.</param>
        /// <returns>True when the value names a defined outcome.</returns>
        public static bool TryParseOutcome(string? value, out TcpOutcomeEnum outcome)
        {
            outcome = TcpOutcomeEnum.Clean;
            if (String.IsNullOrWhiteSpace(value)) return false;
            string trimmed = value.Trim();
            if (Char.IsDigit(trimmed[0]) || trimmed[0] == '-' || trimmed[0] == '+') return false;
            return Enum.TryParse(trimmed, true, out outcome) && Enum.IsDefined(outcome);
        }

        #endregion
    }
}
