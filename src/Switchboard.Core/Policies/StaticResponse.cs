#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A response Switchboard answers with itself (7.4.0): the <c>Respond</c> settings of an endpoint whose <c>Action</c> is
    /// <see cref="EndpointActionEnum.Respond"/>, or of a response rule (<see cref="ResponseRule"/>) whose action is
    /// <see cref="ResponseRuleActionEnum.Respond"/>. <see cref="Body"/> and the <see cref="Headers"/> values are templates
    /// (<see cref="HeaderTemplate"/> variables, route parameters such as <c>{rest}</c> of <c>/docs/{*rest}</c>, and
    /// <c>{status}</c>); values inserted into the body are escaped for its content type (JSON strings for a JSON type,
    /// HTML or XML entities for an HTML or XML type) and line breaks are removed from header values.
    /// </summary>
    public class StaticResponse
    {
        #region Public-Members

        /// <summary>
        /// Status code. Default is 200. Minimum is 200. Maximum is 599. Values are clamped.
        /// </summary>
        public int StatusCode
        {
            get => _StatusCode;
            set => _StatusCode = Math.Clamp(value, 200, 599);
        }

        /// <summary>
        /// Content type of the body. Default is <c>text/plain; charset=utf-8</c>. Null or blank sets the default.
        /// </summary>
        public string ContentType
        {
            get => _ContentType;
            set => _ContentType = String.IsNullOrWhiteSpace(value) ? DefaultContentType : value.Trim();
        }

        /// <summary>
        /// Body template. Null (the default) sends an empty body. At most
        /// <see cref="PolicyValidator.MaxStaticBodyLength"/> characters; the management API rejects more with 400.
        /// </summary>
        public string? Body { get; set; } = null;

        /// <summary>
        /// Response headers by name; each value is a template. Hop-by-hop and framing headers (for example
        /// <c>Connection</c>, <c>Content-Length</c>, <c>Transfer-Encoding</c>) and <c>Content-Type</c> (use
        /// <see cref="ContentType"/>) are rejected by validation. The endpoint's response <c>HeaderRules</c> run after these.
        /// At most <see cref="PolicyValidator.MaxStaticHeaders"/> entries. Default is empty. Null sets an empty dictionary.
        /// Never null.
        /// </summary>
        public Dictionary<string, string> Headers
        {
            get => _Headers;
            set => _Headers = value ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The default content type, <c>text/plain; charset=utf-8</c>.
        /// </summary>
        public const string DefaultContentType = "text/plain; charset=utf-8";

        #endregion

        #region Private-Members

        private int _StatusCode = 200;
        private string _ContentType = DefaultContentType;
        private Dictionary<string, string> _Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StaticResponse()
        {
        }

        #endregion
    }
}
