#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// A response body produced by Switchboard itself.
    /// </summary>
    public class RenderedResponse
    {
        #region Public-Members

        /// <summary>
        /// Status code.
        /// </summary>
        public int StatusCode { get; set; } = 500;

        /// <summary>
        /// Content type.
        /// </summary>
        public string ContentType { get; set; } = "application/json";

        /// <summary>
        /// Body text.
        /// </summary>
        public string Body { get; set; } = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RenderedResponse()
        {
        }

        #endregion
    }
}
