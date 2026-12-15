#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// A redirect Switchboard answers with itself (7.4.0): the <c>Redirect</c> settings of an endpoint whose <c>Action</c>
    /// is <see cref="EndpointActionEnum.Redirect"/>, or of a response rule (<see cref="ResponseRule"/>) whose action is
    /// <see cref="ResponseRuleActionEnum.Redirect"/>. The response has no body. See
    /// <see cref="StaticResponseRenderer.TryBuildLocation"/> for how <see cref="Location"/> is built and escaped.
    /// </summary>
    public class RedirectResponse
    {
        #region Public-Members

        /// <summary>
        /// Status code: 301, 302, 303, 307, or 308 (validation rejects any other). Default is 302. Use 307 or 308 to keep
        /// the request method and body, 301 or 308 for a permanent move.
        /// </summary>
        public int StatusCode { get; set; } = 302;

        /// <summary>
        /// Location template: an absolute <c>http://</c> or <c>https://</c> URL (the scheme may also be <c>{scheme}</c>),
        /// or a path that starts with a single <c>/</c>. Variables are <see cref="HeaderTemplate"/> variables and route
        /// parameters (<c>{rest}</c> of <c>/docs/{*rest}</c>, also <c>{route:rest}</c>); each value is percent-encoded for
        /// the part of the URL it lands in, so a value can neither change the host of an absolute URL nor turn a path into
        /// a protocol-relative URL. Required (validation rejects an empty one). Default is <c>/</c>.
        /// </summary>
        public string Location
        {
            get => _Location;
            set => _Location = value ?? "";
        }

        /// <summary>
        /// True to append the request's query string to the location (after a <c>&amp;</c> when the location already has
        /// a query). Default is false.
        /// </summary>
        public bool PreserveQuery { get; set; } = false;

        #endregion

        #region Private-Members

        private string _Location = "/";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RedirectResponse()
        {
        }

        #endregion
    }
}
