namespace Test.Shared.Harness
{
    using WatsonWebserver.Core;

    /// <summary>
    /// The context of a request that has ended: the web server has cleared its request and response.
    /// </summary>
    public sealed class EndedHttpContext : HttpContextBase
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public EndedHttpContext()
        {
            Request = null;
            Response = null;
        }

        #endregion
    }
}
