#nullable enable

namespace Switchboard.Core
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI metadata for an API endpoint.
    /// Contains route documentation organized by HTTP method and URL pattern.
    /// </summary>
    public class OpenApiEndpointMetadata
    {
        #region Public-Members

        /// <summary>
        /// Route documentation by HTTP method and URL pattern.
        /// Key: HTTP method (GET, POST, etc.), compared without regard to case (7.4.1).
        /// Value: Dictionary of URL pattern to route documentation. The pattern must equal the route's pattern exactly.
        /// An entry that matches no route of the endpoint is not in the OpenAPI document; validation reports it with the
        /// warning <c>OpenApiRouteNotFound</c> (7.4.1).
        /// </summary>
        public Dictionary<string, Dictionary<string, OpenApiRouteDocumentation>> Routes
        {
            get
            {
                return _Routes;
            }
            set
            {
                if (value == null) value = new Dictionary<string, Dictionary<string, OpenApiRouteDocumentation>>();
                _Routes = value;
            }
        }

        #endregion

        #region Private-Members

        private Dictionary<string, Dictionary<string, OpenApiRouteDocumentation>> _Routes =
            new Dictionary<string, Dictionary<string, OpenApiRouteDocumentation>>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OpenApiEndpointMetadata()
        {

        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Get documentation for a specific route.
        /// </summary>
        /// <param name="method">HTTP method, compared without regard to case.</param>
        /// <param name="urlPattern">URL pattern.</param>
        /// <returns>Route documentation or null if not found.</returns>
        public OpenApiRouteDocumentation? GetDocumentation(string method, string urlPattern)
        {
            if (String.IsNullOrEmpty(method) || String.IsNullOrEmpty(urlPattern))
                return null;

            foreach (KeyValuePair<string, Dictionary<string, OpenApiRouteDocumentation>> documented in _Routes)
            {
                if (documented.Value == null || !String.Equals(documented.Key, method, StringComparison.OrdinalIgnoreCase)) continue;
                if (documented.Value.TryGetValue(urlPattern, out OpenApiRouteDocumentation? doc) && doc != null) return doc;
            }

            return null;
        }

        #endregion

        #region Private-Methods

        #endregion
    }
}
