namespace SampleGateway
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// One tenant of the sample gateway: its identifier, the bearer token it calls with, whether it is suspended, and
    /// the names of its projects. Clients use a project's public name (<c>images</c>); the origin knows it only by its
    /// internal name (<c>p-7f3a91</c>). Immutable and thread safe.
    /// </summary>
    public sealed class Tenant
    {
        #region Public-Members

        /// <summary>
        /// Tenant identifier, for example <c>acme</c>. Never null or empty.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// Bearer token the tenant sends in the <c>Authorization</c> header. Never null or empty.
        /// </summary>
        public string Token { get; }

        /// <summary>
        /// True when the tenant is suspended. Its requests are answered 403.
        /// </summary>
        public bool Suspended { get; }

        /// <summary>
        /// Project names, public name to internal name. Never null; may be empty.
        /// </summary>
        public IReadOnlyDictionary<string, string> Projects { get; }

        #endregion

        #region Private-Members

        private readonly Dictionary<string, string> _InternalToPublic;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="id">Tenant identifier.</param>
        /// <param name="token">Bearer token.</param>
        /// <param name="suspended">True when the tenant is suspended.</param>
        /// <param name="projects">Project names, public to internal; null for none.</param>
        /// <exception cref="ArgumentException">Thrown when <paramref name="id"/> or <paramref name="token"/> is null or empty.</exception>
        public Tenant(string id, string token, bool suspended, Dictionary<string, string>? projects)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentException("A tenant needs an identifier.", nameof(id));
            if (String.IsNullOrEmpty(token)) throw new ArgumentException("A tenant needs a token.", nameof(token));

            Id = id;
            Token = token;
            Suspended = suspended;

            Dictionary<string, string> map = new Dictionary<string, string>(projects ?? new Dictionary<string, string>(), StringComparer.Ordinal);
            Projects = map;
            _InternalToPublic = map.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The internal name of one of this tenant's projects.
        /// </summary>
        /// <param name="publicName">Public project name.</param>
        /// <returns>The internal name, or null when the tenant has no such project.</returns>
        public string? ToInternal(string? publicName)
        {
            if (publicName == null) return null;
            return Projects.TryGetValue(publicName, out string? internalName) ? internalName : null;
        }

        /// <summary>
        /// The public name of one of this tenant's projects.
        /// </summary>
        /// <param name="internalName">Internal project name.</param>
        /// <returns>The public name, or null when the value is not one of this tenant's internal names.</returns>
        public string? ToPublic(string? internalName)
        {
            if (internalName == null) return null;
            return _InternalToPublic.TryGetValue(internalName, out string? publicName) ? publicName : null;
        }

        #endregion
    }
}
