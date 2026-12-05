#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Replacement body for a response Switchboard generates itself (for example 401, 403, 404, 429, 502,
    /// 503, or 504), configured globally in <c>SwitchboardSettings.ErrorResponses</c>. Responses relayed from
    /// origins are never altered. Template variables (<c>{status}</c>, <c>{request_id}</c>, <c>{message}</c>,
    /// <c>{error}</c>, <c>{method}</c>, <c>{path}</c>, <c>{endpoint}</c>, and the header variables listed on
    /// <see cref="HeaderTemplate"/>) are expanded in the body.
    /// </summary>
    public class ErrorResponseTemplate
    {
        #region Public-Members

        /// <summary>
        /// Status code this template applies to. Minimum is 400. Maximum is 599. Values are clamped.
        /// Default is 500.
        /// </summary>
        public int StatusCode
        {
            get => _StatusCode;
            set => _StatusCode = Math.Clamp(value, 400, 599);
        }

        /// <summary>
        /// Content type of the body. Default is <c>application/json</c>.
        /// </summary>
        public string ContentType
        {
            get => _ContentType;
            set => _ContentType = String.IsNullOrWhiteSpace(value) ? "application/json" : value.Trim();
        }

        /// <summary>
        /// Body template. Default is empty.
        /// </summary>
        public string Body
        {
            get => _Body;
            set => _Body = value ?? "";
        }

        #endregion

        #region Private-Members

        private int _StatusCode = 500;
        private string _ContentType = "application/json";
        private string _Body = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ErrorResponseTemplate()
        {
        }

        /// <summary>
        /// Instantiate with values.
        /// </summary>
        /// <param name="statusCode">Status code.</param>
        /// <param name="contentType">Content type.</param>
        /// <param name="body">Body template.</param>
        public ErrorResponseTemplate(int statusCode, string contentType, string body)
        {
            StatusCode = statusCode;
            ContentType = contentType;
            Body = body;
        }

        #endregion
    }
}
