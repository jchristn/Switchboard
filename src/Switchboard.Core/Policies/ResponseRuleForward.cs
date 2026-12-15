#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// The <see cref="ResponseRuleActionEnum.Forward"/> action of a response rule (7.4.0): the request is sent once more,
    /// to <see cref="Origin"/>, and that origin's response is relayed instead (with the endpoint's response decorations,
    /// compression, and response transform, as any proxied response). A forward is a single re-dispatch: no origin
    /// selection, no retry, no failover, and no response rule is applied to the forwarded response, so it cannot loop.
    /// A request whose body was streamed to the first origin cannot be sent again, so the rule does not apply to it.
    /// </summary>
    public class ResponseRuleForward
    {
        #region Public-Members

        /// <summary>
        /// Identifier of the HTTP origin to send the request to. It need not be bound to the endpoint, which lets a
        /// fallback origin stay out of normal load balancing. An origin that is unavailable (unhealthy, ejected, or
        /// draining) answers 502. Required.
        /// </summary>
        public string Origin
        {
            get => _Origin;
            set => _Origin = value?.Trim() ?? "";
        }

        /// <summary>
        /// Path template sent to <see cref="Origin"/>, starting with <c>/</c> (for example <c>/fallback/{rest}</c>); each
        /// variable value is percent-encoded for a path. The request's query string is appended unless the path has its
        /// own <c>?</c>. Null (the default) sends the path and query the first origin was sent.
        /// </summary>
        public string? Path
        {
            get => _Path;
            set => _Path = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        #endregion

        #region Private-Members

        private string _Origin = "";
        private string? _Path = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ResponseRuleForward()
        {
        }

        #endregion
    }
}
