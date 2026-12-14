#nullable enable

namespace Switchboard.Core.Telemetry
{
    using System;
    using System.Diagnostics;
    using OpenTelemetry;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Applies the global request history redaction rules (<c>RequestHistory.Redaction.Rules</c>, v7.4.0) to the
    /// request attributes of the web server's spans before they are exported: <c>client.address</c> and
    /// <c>network.peer.address</c> (ClientIp rules), <c>url.path</c> (Path rules), and <c>url.query</c> (QueryParameter
    /// rules). Endpoint and listener <c>History.Redaction</c> rules are not applied here, because the web server's span
    /// does not know the endpoint; Switchboard's own spans carry no client address or query, and their path is redacted
    /// with the request's effective rules where it is set. Thread-safe.
    /// </summary>
    public sealed class RedactingActivityProcessor : BaseProcessor<Activity>
    {
        #region Private-Members

        private readonly SwitchboardSettings _Settings;
        private readonly string _SourceName;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Root settings; the redaction settings are read at the end of each span, so changes apply
        /// at once.</param>
        /// <param name="sourceName">Name of the activity source whose spans are redacted (the web server's).</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public RedactingActivityProcessor(SwitchboardSettings settings, string sourceName)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _SourceName = sourceName ?? throw new ArgumentNullException(nameof(sourceName));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Redact the span's request attributes when it ends.
        /// </summary>
        /// <param name="data">The span.</param>
        public override void OnEnd(Activity data)
        {
            if (data == null || !String.Equals(data.Source.Name, _SourceName, StringComparison.Ordinal)) return;
            RequestHistoryRedactionSettings? redaction = _Settings.RequestHistory?.Redaction;
            if (redaction == null || redaction.Rules.Count == 0) return;

            HistoryRedactor redactor = HistoryRedactor.Create(redaction, null, _Settings.Management?.SecretEncryptionKey);
            Redact(data, "client.address", value => redactor.RedactClientIp(value));
            Redact(data, "network.peer.address", value => redactor.RedactClientIp(value));
            Redact(data, "url.path", value => redactor.RedactPath(value));
            Redact(data, "url.query", value => redactor.RedactQuery(value, null));
        }

        #endregion

        #region Private-Methods

        private static void Redact(Activity activity, string name, Func<string, string?> redact)
        {
            if (activity.GetTagItem(name) is not string value) return;
            string? updated = redact(value);
            if (!String.Equals(updated, value, StringComparison.Ordinal)) activity.SetTag(name, updated);
        }

        #endregion
    }
}
