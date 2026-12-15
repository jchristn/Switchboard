#nullable enable

namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;

    /// <summary>
    /// Parses enumeration query-string parameters into an <see cref="EnumerationQuery"/> (or a typed subclass). Every
    /// list route uses this one parser, so every route accepts the same names and clamps them the same way. A
    /// malformed value (a non-number, an unknown ordering or origin type, a bad date, GUID, or boolean, or an invalid status filter)
    /// fails with a message naming the parameter. Thread-safe (stateless).
    /// </summary>
    public static class EnumerationQueryParser
    {
        #region Public-Members

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse query-string parameters.
        /// </summary>
        /// <typeparam name="TQuery">Query type: <see cref="EnumerationQuery"/> or a typed subclass.</typeparam>
        /// <param name="elements">Query-string parameters. Null is treated as empty.</param>
        /// <param name="query">Parsed query; the defaults for anything not supplied.</param>
        /// <param name="error">Message naming the malformed parameter, or null on success.</param>
        /// <returns>True when every supplied parameter is valid.</returns>
        public static bool TryParse<TQuery>(NameValueCollection? elements, out TQuery query, out string? error) where TQuery : EnumerationQuery, new()
        {
            return TryParse(name => elements?[name], out query, out error);
        }

        /// <summary>
        /// Parse query-string parameters through a lookup function.
        /// </summary>
        /// <typeparam name="TQuery">Query type: <see cref="EnumerationQuery"/> or a typed subclass.</typeparam>
        /// <param name="get">Returns a parameter's raw value, or null when absent.</param>
        /// <param name="query">Parsed query; the defaults for anything not supplied.</param>
        /// <param name="error">Message naming the malformed parameter, or null on success.</param>
        /// <returns>True when every supplied parameter is valid.</returns>
        /// <exception cref="ArgumentNullException">Thrown when get is null.</exception>
        public static bool TryParse<TQuery>(Func<string, string?> get, out TQuery query, out string? error) where TQuery : EnumerationQuery, new()
        {
            ArgumentNullException.ThrowIfNull(get);
            query = new TQuery();
            error = null;

            string? value;

            if ((value = Value(get, "maxResults")) != null)
            {
                if (!Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxResults))
                    return Fail(out error, "maxResults", value, "an integer between 1 and 1000");
                query.MaxResults = maxResults;
            }

            if ((value = Value(get, "skip")) != null)
            {
                if (!Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int skip))
                    return Fail(out error, "skip", value, "a non-negative integer");
                query.Skip = skip;
            }

            if ((value = Value(get, "continuationToken")) != null) query.ContinuationToken = value;

            if ((value = Value(get, "ordering")) != null)
            {
                if (!TryParseOrdering(value, out EnumerationOrderEnum ordering))
                    return Fail(out error, "ordering", value, "one of CreatedAscending, CreatedDescending, NameAscending, NameDescending");
                query.Ordering = ordering;
            }

            if ((value = Value(get, "createdAfterUtc")) != null)
            {
                if (!TryParseUtc(value, out DateTime after)) return Fail(out error, "createdAfterUtc", value, "an ISO 8601 timestamp");
                query.CreatedAfterUtc = after;
            }

            if ((value = Value(get, "createdBeforeUtc")) != null)
            {
                if (!TryParseUtc(value, out DateTime before)) return Fail(out error, "createdBeforeUtc", value, "an ISO 8601 timestamp");
                query.CreatedBeforeUtc = before;
            }

            if ((value = Value(get, "search")) != null) query.Search = value;

            switch (query)
            {
                case OriginEnumerationQuery origin:
                    string? originType = Value(get, "type");
                    if (originType != null)
                    {
                        if (!TryParseOriginType(originType, out OriginTypeEnum parsedType))
                            return Fail(out error, "type", originType, "one of Http, Tcp");
                        origin.Type = parsedType;
                    }
                    break;

                case RouteEnumerationQuery route:
                    route.EndpointIdentifier = Value(get, "endpoint");
                    route.HttpMethod = Value(get, "method");
                    break;

                case MappingEnumerationQuery mapping:
                    mapping.EndpointIdentifier = Value(get, "endpoint");
                    mapping.OriginIdentifier = Value(get, "origin");
                    break;

                case RewriteEnumerationQuery rewrite:
                    rewrite.EndpointIdentifier = Value(get, "endpoint");
                    rewrite.HttpMethod = Value(get, "method");
                    break;

                case UserEnumerationQuery user:
                    if (!TryBool(get, "active", out bool? userActive, out error)) return false;
                    user.Active = userActive;
                    break;

                case CredentialEnumerationQuery credential:
                    if (!TryGuid(get, "user", out Guid? userGuid, out error)) return false;
                    if (!TryBool(get, "active", out bool? credentialActive, out error)) return false;
                    credential.UserGUID = userGuid;
                    credential.Active = credentialActive;
                    break;

                case RequestHistoryEnumerationQuery history:
                    history.EndpointIdentifier = Value(get, "endpoint");
                    history.OriginIdentifier = Value(get, "origin");
                    history.ListenerId = Value(get, "listener");
                    history.HttpMethod = Value(get, "method");
                    if (!TryGuid(get, "endpointGuid", out Guid? endpointGuid, out error)) return false;
                    if (!TryGuid(get, "originGuid", out Guid? originGuid, out error)) return false;
                    if (!TryBool(get, "success", out bool? success, out error)) return false;
                    history.EndpointGUID = endpointGuid;
                    history.OriginGUID = originGuid;
                    history.Success = success;
                    string? status = Value(get, "status");
                    if (status != null)
                    {
                        if (!StatusCodeFilter.TryParse(status, out _, out string? invalidTerm))
                        {
                            error = "Invalid 'status' filter: '" + invalidTerm + "' is not an exact code (200), range (403-429), class (4xx), comparison (>=200), or exclusion (!2xx).";
                            return false;
                        }
                        history.StatusFilter = status;
                    }
                    if (!RequestHistoryEnumerationQuery.TryParseTags(Value(get, "tags"), out Dictionary<string, string?>? tags, out error)) return false;
                    history.Tags = tags;
                    break;

                case ManagementHistoryEnumerationQuery management:
                    management.Principal = Value(get, "user");
                    management.RouteTemplate = Value(get, "route");
                    management.HttpMethod = Value(get, "method");
                    if (!TryBool(get, "success", out bool? managementSuccess, out error)) return false;
                    management.Success = managementSuccess;
                    string? managementStatus = Value(get, "status");
                    if (managementStatus != null)
                    {
                        if (!StatusCodeFilter.TryParse(managementStatus, out _, out string? managementInvalid))
                        {
                            error = "Invalid 'status' filter: '" + managementInvalid + "' is not an exact code (200), range (403-429), class (4xx), comparison (>=200), or exclusion (!2xx).";
                            return false;
                        }
                        management.StatusFilter = managementStatus;
                    }
                    break;

                case SlowRequestEnumerationQuery slow:
                    slow.InstanceId = Value(get, "instance");
                    slow.ListenerId = Value(get, "listener");
                    slow.Protocol = Value(get, "protocol");
                    slow.EndpointIdentifier = Value(get, "endpoint");
                    slow.TcpEndpointIdentifier = Value(get, "tcpEndpoint");
                    slow.OriginIdentifier = Value(get, "origin");
                    slow.StatusClass = Value(get, "statusClass");
                    slow.Source = Value(get, "source");
                    slow.ExcludeStatus = Value(get, "excludeStatus");
                    break;

                case TlsCertificateEnumerationQuery certificate:
                    string? certificateIssuer = Value(get, "issuer");
                    if (certificateIssuer != null)
                    {
                        if (!Enum.TryParse(certificateIssuer.Trim(), true, out Switchboard.Core.Settings.CertificateIssuerEnum parsedIssuer)
                            || !Enum.IsDefined(typeof(Switchboard.Core.Settings.CertificateIssuerEnum), parsedIssuer)
                            || Int32.TryParse(certificateIssuer.Trim(), out _))
                            return Fail(out error, "issuer", certificateIssuer, "one of Acme, Internal");
                        certificate.Issuer = parsedIssuer;
                    }
                    string? certificateSource = Value(get, "source");
                    if (certificateSource != null)
                    {
                        if (!Enum.TryParse(certificateSource.Trim(), true, out CertificateSourceEnum parsedSource)
                            || !Enum.IsDefined(typeof(CertificateSourceEnum), parsedSource)
                            || Int32.TryParse(certificateSource.Trim(), out _))
                            return Fail(out error, "source", certificateSource, "one of Configured, OnDemand");
                        certificate.Source = parsedSource;
                    }
                    break;

                case TcpSessionEnumerationQuery session:
                    session.ListenerId = Value(get, "listener");
                    session.TcpEndpointIdentifier = Value(get, "tcpEndpoint");
                    session.OriginIdentifier = Value(get, "origin");
                    session.ClientIp = Value(get, "clientIp");
                    session.CloseReason = Value(get, "closeReason");
                    if (session.CloseReason != null)
                    {
                        foreach (string part in session.CloseReason.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (!TcpCloseReasons.TryParse(part, out _))
                                return Fail(out error, "closeReason", part, "one of " + String.Join(", ", Enum.GetNames<TcpCloseReasonEnum>()));
                        }
                    }
                    session.Outcome = Value(get, "outcome");
                    if (session.Outcome != null)
                    {
                        foreach (string part in session.Outcome.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (!TcpCloseReasons.TryParseOutcome(part, out _))
                                return Fail(out error, "outcome", part, "one of " + String.Join(", ", Enum.GetNames<TcpOutcomeEnum>()));
                        }
                    }
                    string? minDuration = Value(get, "minDurationMs");
                    if (minDuration != null)
                    {
                        if (!Double.TryParse(minDuration, NumberStyles.Float, CultureInfo.InvariantCulture, out double minDurationMs)
                            || Double.IsNaN(minDurationMs) || Double.IsInfinity(minDurationMs) || minDurationMs < 0)
                            return Fail(out error, "minDurationMs", minDuration, "a number of 0 or more");
                        session.MinDurationMs = minDurationMs;
                    }
                    string? minBytesValue = Value(get, "minBytes");
                    if (minBytesValue != null)
                    {
                        if (!Int64.TryParse(minBytesValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long minBytes) || minBytes < 0)
                            return Fail(out error, "minBytes", minBytesValue, "a non-negative integer");
                        session.MinBytes = minBytes;
                    }
                    break;

                case TcpActiveSessionEnumerationQuery active:
                    active.ListenerId = Value(get, "listener");
                    active.TcpEndpointIdentifier = Value(get, "tcpEndpoint");
                    active.OriginIdentifier = Value(get, "origin");
                    active.ClientIp = Value(get, "clientIp");
                    break;
            }

            return true;
        }

        /// <summary>
        /// Parse an ordering name, case-insensitively. Numeric values are rejected.
        /// </summary>
        /// <param name="value">Ordering name.</param>
        /// <param name="ordering">Parsed ordering.</param>
        /// <returns>True when the name is a defined ordering.</returns>
        public static bool TryParseOrdering(string? value, out EnumerationOrderEnum ordering)
        {
            ordering = EnumerationOrderEnum.CreatedDescending;
            if (String.IsNullOrWhiteSpace(value)) return false;
            string trimmed = value.Trim();
            if (Char.IsDigit(trimmed[0]) || trimmed[0] == '-' || trimmed[0] == '+') return false;
            return Enum.TryParse(trimmed, true, out ordering) && Enum.IsDefined(typeof(EnumerationOrderEnum), ordering);
        }

        /// <summary>
        /// Parse an ISO 8601 timestamp as UTC. A value without an offset is taken as UTC. Percent-encoded values are
        /// decoded first.
        /// </summary>
        /// <param name="value">Timestamp text.</param>
        /// <param name="result">Parsed UTC timestamp.</param>
        /// <returns>True on success.</returns>
        public static bool TryParseUtc(string? value, out DateTime result)
        {
            result = DateTime.MinValue;
            if (String.IsNullOrWhiteSpace(value)) return false;
            string decoded = value.IndexOf('%') >= 0 ? Uri.UnescapeDataString(value) : value;
            return DateTime.TryParse(
                decoded.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out result);
        }

        /// <summary>
        /// Parse an origin type name (<c>Http</c> or <c>Tcp</c>), case-insensitively. Numeric values are rejected.
        /// </summary>
        /// <param name="value">Origin type name.</param>
        /// <param name="type">Parsed origin type.</param>
        /// <returns>True when the name is a defined origin type.</returns>
        public static bool TryParseOriginType(string? value, out OriginTypeEnum type)
        {
            type = OriginTypeEnum.Http;
            if (String.IsNullOrWhiteSpace(value)) return false;
            string trimmed = value.Trim();
            if (Char.IsDigit(trimmed[0]) || trimmed[0] == '-' || trimmed[0] == '+') return false;
            return Enum.TryParse(trimmed, true, out type) && Enum.IsDefined(typeof(OriginTypeEnum), type);
        }

        #endregion

        #region Private-Methods

        // Returns the decoded value, or null when the parameter is absent or empty.
        private static string? Value(Func<string, string?> get, string name)
        {
            string? raw = get(name);
            if (raw == null) return null;
            string decoded = raw.IndexOf('%') >= 0 ? SafeUnescape(raw) : raw;
            return decoded.Length == 0 ? null : decoded;
        }

        private static string SafeUnescape(string raw)
        {
            try
            {
                return Uri.UnescapeDataString(raw);
            }
            catch (UriFormatException)
            {
                return raw;
            }
        }

        private static bool Fail(out string? error, string name, string value, string expected)
        {
            error = "Invalid '" + name + "': '" + value + "' is not " + expected + ".";
            return false;
        }

        private static bool TryBool(Func<string, string?> get, string name, out bool? result, out string? error)
        {
            result = null;
            error = null;
            string? value = Value(get, name);
            if (value == null) return true;
            if (Boolean.TryParse(value.Trim(), out bool parsed))
            {
                result = parsed;
                return true;
            }
            return Fail(out error, name, value, "true or false");
        }

        private static bool TryGuid(Func<string, string?> get, string name, out Guid? result, out string? error)
        {
            result = null;
            error = null;
            string? value = Value(get, name);
            if (value == null) return true;
            if (Guid.TryParse(value.Trim(), out Guid parsed))
            {
                result = parsed;
                return true;
            }
            return Fail(out error, name, value, "a GUID");
        }

        #endregion
    }
}
