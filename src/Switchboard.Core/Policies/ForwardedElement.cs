#nullable enable

namespace Switchboard.Core.Policies
{
    /// <summary>
    /// One element of an RFC 7239 <c>Forwarded</c> header.
    /// </summary>
    public class ForwardedElement
    {
        #region Public-Members

        /// <summary>
        /// The <c>for</c> parameter (client or previous hop). Null when absent.
        /// </summary>
        public string? For { get; set; } = null;

        /// <summary>
        /// The <c>proto</c> parameter. Null when absent.
        /// </summary>
        public string? Proto { get; set; } = null;

        /// <summary>
        /// The <c>host</c> parameter. Null when absent.
        /// </summary>
        public string? Host { get; set; } = null;

        /// <summary>
        /// The <c>by</c> parameter. Null when absent.
        /// </summary>
        public string? By { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ForwardedElement()
        {
        }

        #endregion
    }
}
