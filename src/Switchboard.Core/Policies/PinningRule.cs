#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An explicit assignment of request key values (users, tenants, devices) to an origin for one endpoint,
    /// for example "tenant acme always goes to origin eu-1". Pinning rules are evaluated before every other
    /// selection step, in list order; the first rule whose key value is listed decides. If the target origin
    /// is unavailable (unhealthy, ejected, drained, not bound to the endpoint, or already tried during a
    /// retry), <see cref="Fallback"/> decides what happens.
    /// </summary>
    public class PinningRule
    {
        #region Public-Members

        /// <summary>
        /// True if the rule is evaluated. Default is true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Optional display name. Default is null.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Where the key value is read from. Default is <see cref="RequestKeySourceEnum.Header"/>.
        /// </summary>
        public RequestKeySourceEnum KeySource { get; set; } = RequestKeySourceEnum.Header;

        /// <summary>
        /// Name of the header, cookie, query parameter, or route parameter. Ignored for ClientIp and
        /// AuthIdentity. Default is null.
        /// </summary>
        public string? KeyName { get; set; } = null;

        /// <summary>
        /// Key values pinned by this rule. Comparison is ordinal (case-sensitive). Default is empty.
        /// At most 256 entries (<see cref="Switchboard.Core.Policies.PolicyValidator.MaxPinningValues"/>); the management API rejects more with 400.
        /// </summary>
        public List<string> Values
        {
            get => _Values;
            set => _Values = value ?? new List<string>();
        }

        /// <summary>
        /// Identifier of the origin the values are pinned to. Must be bound to the endpoint.
        /// </summary>
        /// <exception cref="ArgumentNullException">Thrown when set to null or whitespace.</exception>
        public string Origin
        {
            get => _Origin;
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Origin));
                _Origin = value.Trim();
            }
        }

        /// <summary>
        /// Behavior when the target origin cannot serve the request. Default is <see cref="PinningFallbackEnum.Pool"/>.
        /// </summary>
        public PinningFallbackEnum Fallback { get; set; } = PinningFallbackEnum.Pool;

        #endregion

        #region Private-Members

        private List<string> _Values = new List<string>();
        private string _Origin = "origin";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public PinningRule()
        {
        }

        #endregion
    }
}
