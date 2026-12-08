#nullable enable

namespace Test.Shared.Harness
{
    /// <summary>
    /// One HTTP/1.1 response read by <see cref="KeepAliveConnection"/>.
    /// </summary>
    public sealed class KeepAliveResponse
    {
        #region Public-Members

        /// <summary>
        /// Status code. Default is 0.
        /// </summary>
        public int Status { get; set; } = 0;

        /// <summary>
        /// The <c>Connection</c> header in lower case, or null when the response had none.
        /// </summary>
        public string? Connection { get; set; } = null;

        /// <summary>
        /// Body as UTF-8 text. Never null.
        /// </summary>
        public string Body { get; set; } = "";

        #endregion
    }
}
