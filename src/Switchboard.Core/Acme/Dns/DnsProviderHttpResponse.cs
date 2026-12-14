#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    /// <summary>
    /// A DNS provider API's answer.
    /// </summary>
    internal sealed class DnsProviderHttpResponse
    {
        /// <summary>
        /// HTTP status.
        /// </summary>
        public int StatusCode { get; }

        /// <summary>
        /// Body.
        /// </summary>
        public string Body { get; }

        /// <summary>
        /// True for 2xx.
        /// </summary>
        public bool IsSuccess
        {
            get => StatusCode >= 200 && StatusCode <= 299;
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="statusCode">Status.</param>
        /// <param name="body">Body.</param>
        public DnsProviderHttpResponse(int statusCode, string body)
        {
            StatusCode = statusCode;
            Body = body ?? "";
        }
    }
}
