#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Validates the origin fields that relate an origin to other objects: its <c>Type</c> against the
    /// endpoints that reference it, its <c>HealthFrom</c> source, and its telemetry <c>Labels</c>. Used by the
    /// management API (400 with the error code at the start of the message), by <c>/config/validate</c> (the
    /// error code is the entry's <c>code</c>), and at startup and reload (problems are logged). TCP endpoints
    /// call <see cref="CheckEndpointOrigin"/> with <see cref="OriginTypeEnum.Tcp"/> for the reverse rule.
    /// Stateless and thread-safe.
    /// </summary>
    public static class OriginValidator
    {
        #region Public-Members

        /// <summary>
        /// Error code for an HTTP endpoint that references an origin whose <c>Type</c> is not <c>Http</c>.
        /// </summary>
        public const string HttpEndpointRequiresHttpOriginCode = "HttpEndpointRequiresHttpOrigin";

        /// <summary>
        /// Error code for a TCP endpoint that references an origin whose <c>Type</c> is not <c>Tcp</c>.
        /// </summary>
        public const string TcpEndpointRequiresTcpOriginCode = "TcpEndpointRequiresTcpOrigin";

        /// <summary>
        /// Error code for an origin whose <c>HealthFrom</c> is not valid (missing source, itself, or more than
        /// one level).
        /// </summary>
        public const string InvalidHealthFromCode = "InvalidHealthFrom";

        /// <summary>
        /// Error code for an origin whose <c>Labels</c> break the limits (count, key format, reserved key,
        /// value length).
        /// </summary>
        public const string InvalidOriginLabelsCode = "InvalidOriginLabels";

        /// <summary>
        /// Error code for deleting an origin that other origins name in <c>HealthFrom</c>.
        /// </summary>
        public const string OriginHasHealthFollowersCode = "OriginHasHealthFollowers";

        /// <summary>
        /// Maximum number of labels on one origin. 4.
        /// </summary>
        public const int MaxLabels = 4;

        /// <summary>
        /// Maximum length of a label key in characters. 32.
        /// </summary>
        public const int MaxLabelKeyLength = 32;

        /// <summary>
        /// Maximum length of a label value in characters. 64.
        /// </summary>
        public const int MaxLabelValueLength = 64;

        /// <summary>
        /// Pattern every label key must match: a lowercase letter, then up to 31 lowercase letters, digits, or
        /// underscores.
        /// </summary>
        public const string LabelKeyPattern = "^[a-z][a-z0-9_]{0,31}$";

        /// <summary>
        /// The most identifiers an error message names (HealthFrom followers, TCP endpoints using an origin); the rest
        /// are counted ("and N more"). 10.
        /// </summary>
        public const int MaxNamedInMessage = 10;

        /// <summary>
        /// Label keys that may not be used because they would shadow an attribute Switchboard already puts on
        /// its metrics, or a label Prometheus reserves. Never null.
        /// </summary>
        public static IReadOnlyCollection<string> ReservedLabelKeys => _ReservedLabelKeys;

        #endregion

        #region Private-Members

        private static readonly Regex _LabelKeyRegex = new Regex(LabelKeyPattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly HashSet<string> _ReservedLabelKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "code",
            "direction",
            "encoding",
            "endpoint",
            "instance",
            "job",
            "key_source",
            "le",
            "listener",
            "method",
            "origin",
            "phase",
            "policy",
            "protocol",
            "quantile",
            "reason",
            "result",
            "scheme",
            "service_name",
            "stage",
            "status",
            "tcp_endpoint",
            "version"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check that an endpoint of the given kind may reference an origin of the given type. An HTTP endpoint
        /// takes only <c>Http</c> origins, and a TCP endpoint only <c>Tcp</c> origins.
        /// </summary>
        /// <param name="endpointType">Kind of the endpoint: <c>Http</c> for an HTTP endpoint, <c>Tcp</c> for a TCP endpoint.</param>
        /// <param name="endpointIdentifier">Endpoint identifier, used in the message. May be null.</param>
        /// <param name="originIdentifier">Origin identifier, used in the message. May be null.</param>
        /// <param name="originType">The origin's type.</param>
        /// <param name="code">Set to the error code when incompatible, otherwise null.</param>
        /// <param name="message">Set to the error message when incompatible, otherwise null.</param>
        /// <returns>True when compatible.</returns>
        public static bool CheckEndpointOrigin(
            OriginTypeEnum endpointType,
            string? endpointIdentifier,
            string? originIdentifier,
            OriginTypeEnum originType,
            out string? code,
            out string? message)
        {
            code = null;
            message = null;
            if (endpointType == originType) return true;

            if (endpointType == OriginTypeEnum.Tcp)
            {
                code = TcpEndpointRequiresTcpOriginCode;
                message = "TCP endpoint '" + endpointIdentifier + "' references origin '" + originIdentifier
                    + "' of type " + originType + "; TCP endpoints take only Tcp origins.";
            }
            else
            {
                code = HttpEndpointRequiresHttpOriginCode;
                message = "Endpoint '" + endpointIdentifier + "' references origin '" + originIdentifier
                    + "' of type " + originType + "; HTTP endpoints take only Http origins.";
            }

            return false;
        }

        /// <summary>
        /// Validate an origin's <c>HealthFrom</c>. The source must exist, must not be the origin itself, and
        /// must not take its own health from another origin. An origin that other origins follow may not
        /// follow one itself. Together these keep sharing to one level, so there are no chains or cycles.
        /// </summary>
        /// <param name="identifier">Identifier of the origin being validated. Cannot be null.</param>
        /// <param name="healthFrom">The origin's <c>HealthFrom</c>; null or empty is always valid.</param>
        /// <param name="healthFromByIdentifier">Every known origin's identifier (ordinal) mapped to its own
        /// <c>HealthFrom</c> (null when it has none). Should include the origin being validated. Cannot be null.</param>
        /// <returns>Error messages; empty when valid.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="identifier"/> or <paramref name="healthFromByIdentifier"/> is null.</exception>
        public static List<string> ValidateHealthFrom(string identifier, string? healthFrom, IReadOnlyDictionary<string, string?> healthFromByIdentifier)
        {
            ArgumentNullException.ThrowIfNull(identifier);
            ArgumentNullException.ThrowIfNull(healthFromByIdentifier);
            List<string> errors = new List<string>();
            if (String.IsNullOrEmpty(healthFrom)) return errors;

            if (String.Equals(healthFrom, identifier, StringComparison.Ordinal))
            {
                errors.Add("HealthFrom cannot name the origin itself.");
                return errors;
            }

            if (!healthFromByIdentifier.TryGetValue(healthFrom, out string? sourceHealthFrom))
            {
                errors.Add("HealthFrom names origin '" + healthFrom + "', which does not exist.");
                return errors;
            }

            if (!String.IsNullOrEmpty(sourceHealthFrom))
                errors.Add("HealthFrom names origin '" + healthFrom + "', which takes its health from '" + sourceHealthFrom + "'; only one level is allowed.");

            List<string> followers = healthFromByIdentifier
                .Where(kvp => !String.Equals(kvp.Key, identifier, StringComparison.Ordinal)
                    && String.Equals(kvp.Value, identifier, StringComparison.Ordinal))
                .Select(kvp => kvp.Key)
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();
            if (followers.Count > 0)
                errors.Add("Origin '" + identifier + "' is the HealthFrom source of " + NameSome(followers) + ", so it cannot take its health from another origin; only one level is allowed.");

            return errors;
        }

        /// <summary>
        /// True when <paramref name="key"/> may be used as a label key: it matches <see cref="LabelKeyPattern"/> and
        /// is not in <see cref="ReservedLabelKeys"/>.
        /// </summary>
        /// <param name="key">Candidate key; null is not valid.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidLabelKey(string? key)
        {
            return key != null && _LabelKeyRegex.IsMatch(key) && !_ReservedLabelKeys.Contains(key);
        }

        /// <summary>
        /// Validate an origin's telemetry labels: at most <see cref="MaxLabels"/> entries, keys matching
        /// <see cref="LabelKeyPattern"/> and not in <see cref="ReservedLabelKeys"/>, and values that are not
        /// null and at most <see cref="MaxLabelValueLength"/> characters.
        /// </summary>
        /// <param name="labels">Labels; null is valid (no labels).</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> ValidateLabels(IReadOnlyDictionary<string, string>? labels)
        {
            List<string> errors = new List<string>();
            if (labels == null || labels.Count == 0) return errors;

            if (labels.Count > MaxLabels)
                errors.Add("Labels has " + labels.Count + " entries; the maximum is " + MaxLabels + ".");

            foreach (KeyValuePair<string, string> kvp in labels.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (kvp.Key == null || !_LabelKeyRegex.IsMatch(kvp.Key))
                {
                    errors.Add("Label key '" + kvp.Key + "' is not valid; keys match " + LabelKeyPattern + ".");
                    continue;
                }

                if (_ReservedLabelKeys.Contains(kvp.Key))
                    errors.Add("Label key '" + kvp.Key + "' is reserved because it is already a metric attribute.");

                if (kvp.Value == null)
                    errors.Add("Label '" + kvp.Key + "' has no value.");
                else if (kvp.Value.Length > MaxLabelValueLength)
                    errors.Add("Label '" + kvp.Key + "' value is " + kvp.Value.Length + " characters; the maximum is " + MaxLabelValueLength + ".");
            }

            return errors;
        }

        /// <summary>
        /// Validate the <c>Type</c>, <c>HealthFrom</c>, and <c>Labels</c> of a set of origins against each other
        /// and against the HTTP endpoints that reference them. Used for settings-file origins at startup and for
        /// the projected configuration at reload.
        /// </summary>
        /// <param name="origins">Origins; null entries are skipped. May be null.</param>
        /// <param name="httpEndpointOrigins">HTTP endpoint identifiers mapped to the origin identifiers they
        /// reference. May be null.</param>
        /// <returns>Problems, each starting with the error code and a colon. Empty when valid.</returns>
        public static List<string> FindProblems(IEnumerable<OriginServer>? origins, IReadOnlyDictionary<string, List<string>>? httpEndpointOrigins)
        {
            List<string> problems = new List<string>();
            List<OriginServer> list = origins?.Where(o => o != null && !String.IsNullOrEmpty(o.Identifier)).ToList() ?? new List<OriginServer>();

            Dictionary<string, string?> healthFromById = new Dictionary<string, string?>(StringComparer.Ordinal);
            Dictionary<string, OriginTypeEnum> typeById = new Dictionary<string, OriginTypeEnum>(StringComparer.Ordinal);
            foreach (OriginServer origin in list)
            {
                healthFromById[origin.Identifier] = origin.HealthFrom;
                typeById[origin.Identifier] = origin.Type;
            }

            foreach (OriginServer origin in list)
            {
                foreach (string error in ValidateHealthFrom(origin.Identifier, origin.HealthFrom, healthFromById))
                    problems.Add(InvalidHealthFromCode + ": origin '" + origin.Identifier + "': " + error);
                foreach (string error in ValidateLabels(origin.Labels))
                    problems.Add(InvalidOriginLabelsCode + ": origin '" + origin.Identifier + "': " + error);
            }

            if (httpEndpointOrigins != null)
            {
                foreach (KeyValuePair<string, List<string>> kvp in httpEndpointOrigins)
                {
                    if (kvp.Value == null) continue;
                    foreach (string originId in kvp.Value.Distinct(StringComparer.Ordinal))
                    {
                        if (originId == null || !typeById.TryGetValue(originId, out OriginTypeEnum type)) continue;
                        if (!CheckEndpointOrigin(OriginTypeEnum.Http, kvp.Key, originId, type, out string? code, out string? message))
                            problems.Add(code + ": " + message);
                    }
                }
            }

            return problems;
        }

        /// <summary>
        /// Join identifiers for an error message: at most <see cref="MaxNamedInMessage"/> (10), in the order given, then
        /// "and N more" for the rest.
        /// </summary>
        /// <param name="names">Identifiers. Cannot be null.</param>
        /// <returns>For example <c>a, b, c</c>, or <c>a, b, ..., j and 5 more</c>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="names"/> is null.</exception>
        public static string NameSome(IReadOnlyList<string> names)
        {
            ArgumentNullException.ThrowIfNull(names);
            string named = String.Join(", ", names.Take(MaxNamedInMessage));
            return names.Count > MaxNamedInMessage ? named + " and " + (names.Count - MaxNamedInMessage) + " more" : named;
        }

        #endregion
    }
}
