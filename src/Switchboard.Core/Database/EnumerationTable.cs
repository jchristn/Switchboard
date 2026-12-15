#nullable enable

namespace Switchboard.Core.Database
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Describes how a persisted record type is enumerated in SQL: its table, primary key, creation and name sort
    /// columns, search columns, and the typed query it accepts. Column names are fixed identifiers, never user
    /// input. Immutable and thread-safe.
    /// </summary>
    internal class EnumerationTable
    {
        #region Internal-Members

        /// <summary>
        /// Table name.
        /// </summary>
        internal string TableName { get; }

        /// <summary>
        /// Primary key column.
        /// </summary>
        internal string PrimaryKey { get; }

        /// <summary>
        /// Whether the primary key is an integer (otherwise a string). TCP session history keys are 64-bit.
        /// </summary>
        internal bool IntegerKey { get; }

        /// <summary>
        /// Creation timestamp column, or null when the table has none (created orderings then sort by the primary
        /// key and the created filters are ignored).
        /// </summary>
        internal string? CreatedColumn { get; }

        /// <summary>
        /// SQL expression sorted by the name orderings. Nullable columns are wrapped in COALESCE so NULLs sort the
        /// same way in every dialect and keyset comparisons stay exact.
        /// </summary>
        internal string NameExpression { get; }

        /// <summary>
        /// Columns matched by <see cref="EnumerationQuery.Search"/>.
        /// </summary>
        internal IReadOnlyList<string> SearchColumns { get; }

        /// <summary>
        /// The typed query class this table accepts in addition to the base <see cref="EnumerationQuery"/>.
        /// </summary>
        internal Type QueryType { get; }

        /// <summary>
        /// Returns a record's primary key as a string.
        /// </summary>
        internal Func<object, string> KeyOf { get; }

        #endregion

        #region Private-Members

        private static readonly EnumerationTable _Users = new EnumerationTable("user_master", "guid", false, "created_utc", "username",
            new[] { "username", "email", "first_name", "last_name" }, typeof(UserEnumerationQuery), r => ((UserMaster)r).GUID.ToString());

        private static readonly EnumerationTable _Credentials = new EnumerationTable("credentials", "guid", false, "created_utc", "COALESCE(name, '')",
            new[] { "name", "description" }, typeof(CredentialEnumerationQuery), r => ((Credential)r).GUID.ToString());

        private static readonly EnumerationTable _Origins = new EnumerationTable("origin_servers", "identifier", false, "created_utc", "COALESCE(name, '')",
            new[] { "identifier", "name", "hostname" }, typeof(OriginEnumerationQuery), r => ((OriginServerConfig)r).Identifier);

        private static readonly EnumerationTable _Endpoints = new EnumerationTable("api_endpoints", "identifier", false, "created_utc", "COALESCE(name, '')",
            new[] { "identifier", "name" }, typeof(EnumerationQuery), r => ((ApiEndpointConfig)r).Identifier);

        private static readonly EnumerationTable _Mappings = new EnumerationTable("endpoint_origin_mappings", "id", true, null, "endpoint_identifier",
            new[] { "endpoint_identifier", "origin_identifier" }, typeof(MappingEnumerationQuery), r => ((EndpointOriginMapping)r).Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        private static readonly EnumerationTable _Routes = new EnumerationTable("endpoint_routes", "id", true, null, "url_pattern",
            new[] { "url_pattern" }, typeof(RouteEnumerationQuery), r => ((EndpointRoute)r).Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        private static readonly EnumerationTable _Rewrites = new EnumerationTable("url_rewrites", "id", true, null, "source_pattern",
            new[] { "source_pattern", "target_pattern" }, typeof(RewriteEnumerationQuery), r => ((UrlRewrite)r).Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        private static readonly EnumerationTable _Headers = new EnumerationTable("blocked_headers", "id", true, null, "header_name",
            new[] { "header_name" }, typeof(EnumerationQuery), r => ((BlockedHeader)r).Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        private static readonly EnumerationTable _History = new EnumerationTable("request_history", "request_id", false, "timestamp_utc", "request_path",
            new[] { "request_path" }, typeof(RequestHistoryEnumerationQuery), r => ((RequestHistory)r).RequestId.ToString());

        private static readonly EnumerationTable _ManagementHistory = new EnumerationTable("management_history", "id", true, "timestamp_utc", "request_path",
            new[] { "request_path" }, typeof(ManagementHistoryEnumerationQuery), r => ((ManagementHistoryRecord)r).Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        private static readonly EnumerationTable _TcpEndpoints = new EnumerationTable("tcp_endpoints", "identifier", false, "created_utc", "COALESCE(name, '')",
            new[] { "identifier", "name", "listener_id" }, typeof(EnumerationQuery), r => ((TcpEndpointConfig)r).Identifier);

        private static readonly EnumerationTable _TcpSessions = new EnumerationTable("tcp_session_history", "id", true, "closed_utc", "COALESCE(client_address, '')",
            new[] { "client_address", "sni_hostname" }, typeof(TcpSessionEnumerationQuery),
            r => ((TcpSessionRecord)r).Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        private static readonly EnumerationTable _TlsCertificates = new EnumerationTable("tls_certificates", "name", false, "created_utc", "name",
            new[] { "name", "host_names" }, typeof(TlsCertificateEnumerationQuery), r => ((TlsCertificateRecord)r).Name);

        private static readonly EnumerationTable _SlowRequests = new EnumerationTable("analytics_slow_requests", "id", false, "created_utc", "COALESCE(total_ms, 0)",
            new[] { "path", "endpoint_identifier" }, typeof(SlowRequestEnumerationQuery), r => ((SlowRequest)r).Id.ToString("D"));

        #endregion

        #region Constructors-and-Factories

        private EnumerationTable(
            string tableName,
            string primaryKey,
            bool integerKey,
            string? createdColumn,
            string nameExpression,
            string[] searchColumns,
            Type queryType,
            Func<object, string> keyOf)
        {
            TableName = tableName;
            PrimaryKey = primaryKey;
            IntegerKey = integerKey;
            CreatedColumn = createdColumn;
            NameExpression = nameExpression;
            SearchColumns = searchColumns;
            QueryType = queryType;
            KeyOf = keyOf;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Descriptor for a record type.
        /// </summary>
        /// <typeparam name="T">Record type.</typeparam>
        /// <returns>Descriptor.</returns>
        /// <exception cref="NotSupportedException">Thrown when the type cannot be enumerated.</exception>
        internal static EnumerationTable For<T>()
        {
            Type type = typeof(T);
            if (type == typeof(UserMaster)) return _Users;
            if (type == typeof(Credential)) return _Credentials;
            if (type == typeof(OriginServerConfig)) return _Origins;
            if (type == typeof(ApiEndpointConfig)) return _Endpoints;
            if (type == typeof(EndpointOriginMapping)) return _Mappings;
            if (type == typeof(EndpointRoute)) return _Routes;
            if (type == typeof(UrlRewrite)) return _Rewrites;
            if (type == typeof(BlockedHeader)) return _Headers;
            if (type == typeof(RequestHistory)) return _History;
            if (type == typeof(TcpEndpointConfig)) return _TcpEndpoints;
            if (type == typeof(ManagementHistoryRecord)) return _ManagementHistory;
            if (type == typeof(TcpSessionRecord)) return _TcpSessions;
            if (type == typeof(SlowRequest)) return _SlowRequests;
            if (type == typeof(TlsCertificateRecord)) return _TlsCertificates;
            throw new NotSupportedException("Type " + type.Name + " cannot be enumerated.");
        }

        /// <summary>
        /// Convert a decoded continuation token key to the primary key's parameter value.
        /// </summary>
        /// <param name="key">Decoded key.</param>
        /// <returns>Parameter value (an Int32, or an Int64 beyond its range), or null when the key is not valid for this table.</returns>
        internal object? ParseKey(string key)
        {
            if (!IntegerKey) return key;
            if (Int32.TryParse(key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int id)) return id;
            if (Int64.TryParse(key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long longId)) return longId;
            return null;
        }

        #endregion
    }
}
