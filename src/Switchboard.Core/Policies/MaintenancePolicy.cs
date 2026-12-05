#nullable enable

namespace Switchboard.Core.Policies
{
    using System;

    /// <summary>
    /// Maintenance mode for an endpoint. While enabled, every request that matches the endpoint is answered
    /// immediately with <see cref="StatusCode"/> and <see cref="Body"/>, without contacting any origin.
    /// CORS preflight requests are still answered so browsers can read the maintenance response.
    /// </summary>
    public class MaintenancePolicy
    {
        #region Public-Members

        /// <summary>
        /// True to place the endpoint in maintenance. Default is false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Status code returned. Default is 503. Minimum is 200. Maximum is 599. Values are clamped.
        /// </summary>
        public int StatusCode
        {
            get => _StatusCode;
            set => _StatusCode = Math.Clamp(value, 200, 599);
        }

        /// <summary>
        /// Response content type. Default is <c>application/json</c>.
        /// </summary>
        public string ContentType
        {
            get => _ContentType;
            set => _ContentType = String.IsNullOrWhiteSpace(value) ? "application/json" : value.Trim();
        }

        /// <summary>
        /// Response body. Null (the default) sends a standard JSON error body describing the maintenance.
        /// Template variables such as <c>{request_id}</c> are expanded.
        /// </summary>
        public string? Body { get; set; } = null;

        /// <summary>
        /// Value of the <c>Retry-After</c> header in seconds. Zero (the default) omits the header.
        /// Minimum is 0. Maximum is 86,400. Values are clamped.
        /// </summary>
        public int RetryAfterSeconds
        {
            get => _RetryAfterSeconds;
            set => _RetryAfterSeconds = Math.Clamp(value, 0, 86400);
        }

        #endregion

        #region Private-Members

        private int _StatusCode = 503;
        private string _ContentType = "application/json";
        private int _RetryAfterSeconds = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public MaintenancePolicy()
        {
        }

        #endregion
    }
}
