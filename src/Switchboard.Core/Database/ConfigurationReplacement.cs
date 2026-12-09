#nullable enable

namespace Switchboard.Core.Database
{
    using System.Collections.Generic;
    using Switchboard.Core.Models;

    /// <summary>
    /// The stored form of a whole configuration, written by <see cref="IDatabaseDriver.ReplaceConfigurationAsync"/>
    /// (7.1.0): after the call the configuration tables hold exactly these rows. Not thread safe.
    /// </summary>
    public class ConfigurationReplacement
    {
        #region Public-Members

        /// <summary>
        /// Origins. Never null; assigning null stores an empty list.
        /// </summary>
        public List<OriginServerConfig> Origins
        {
            get => _Origins;
            set => _Origins = value ?? new List<OriginServerConfig>();
        }

        /// <summary>
        /// HTTP endpoints, in configuration order. Never null; assigning null stores an empty list.
        /// </summary>
        public List<ApiEndpointConfig> Endpoints
        {
            get => _Endpoints;
            set => _Endpoints = value ?? new List<ApiEndpointConfig>();
        }

        /// <summary>
        /// Routes of the endpoints. Never null; assigning null stores an empty list.
        /// </summary>
        public List<EndpointRoute> Routes
        {
            get => _Routes;
            set => _Routes = value ?? new List<EndpointRoute>();
        }

        /// <summary>
        /// Endpoint-origin mappings. Never null; assigning null stores an empty list.
        /// </summary>
        public List<EndpointOriginMapping> Mappings
        {
            get => _Mappings;
            set => _Mappings = value ?? new List<EndpointOriginMapping>();
        }

        /// <summary>
        /// URL rewrites. Never null; assigning null stores an empty list.
        /// </summary>
        public List<UrlRewrite> Rewrites
        {
            get => _Rewrites;
            set => _Rewrites = value ?? new List<UrlRewrite>();
        }

        /// <summary>
        /// TCP endpoints with their origin lists and IP filter entries. Never null; assigning null stores an empty list.
        /// </summary>
        public List<TcpEndpointConfig> TcpEndpoints
        {
            get => _TcpEndpoints;
            set => _TcpEndpoints = value ?? new List<TcpEndpointConfig>();
        }

        /// <summary>
        /// Blocked header names, without repeats (compared without regard to case). Never null; assigning null stores an
        /// empty list.
        /// </summary>
        public List<string> BlockedHeaders
        {
            get => _BlockedHeaders;
            set => _BlockedHeaders = value ?? new List<string>();
        }

        #endregion

        #region Private-Members

        private List<OriginServerConfig> _Origins = new List<OriginServerConfig>();
        private List<ApiEndpointConfig> _Endpoints = new List<ApiEndpointConfig>();
        private List<EndpointRoute> _Routes = new List<EndpointRoute>();
        private List<EndpointOriginMapping> _Mappings = new List<EndpointOriginMapping>();
        private List<UrlRewrite> _Rewrites = new List<UrlRewrite>();
        private List<TcpEndpointConfig> _TcpEndpoints = new List<TcpEndpointConfig>();
        private List<string> _BlockedHeaders = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty replacement.
        /// </summary>
        public ConfigurationReplacement()
        {
        }

        #endregion
    }
}
