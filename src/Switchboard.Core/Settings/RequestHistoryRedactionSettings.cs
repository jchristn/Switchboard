#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Policies;

    /// <summary>
    /// Global request history redaction (v7.4.0): rules applied to every request history record before it is stored,
    /// and to the slow request list, gateway log lines, and spans that carry the same values (see
    /// <see cref="HistoryRedactor"/>). An endpoint's or listener's <c>History.Redaction</c> adds rules after these, or
    /// replaces them. Applies immediately (runtime-editable through <c>PUT /settings</c>). Not thread-safe for writes.
    /// </summary>
    public class RequestHistoryRedactionSettings
    {
        #region Public-Members

        /// <summary>
        /// Rules applied in list order to every record. At most <see cref="HistoryRedactor.MaxRules"/>. Empty by
        /// default, so nothing beyond the built-in credential redaction changes. Null sets an empty list. Never null.
        /// </summary>
        public List<RedactionRule> Rules
        {
            get => _Rules;
            set => _Rules = value ?? new List<RedactionRule>();
        }

        /// <summary>
        /// Secret key for <see cref="RedactionActionEnum.Hash"/> rules (HMAC-SHA256); at least 16 characters. Masked as
        /// <c>********</c> in <c>GET /settings</c>, and a masked value in <c>PUT /settings</c> keeps the stored key. When
        /// null, the key is derived from <c>Management.SecretEncryptionKey</c> (generated and saved on first start), so
        /// every instance sharing a settings file hashes a value the same way; without either, a per-process random key
        /// is used and a warning is logged. Changing the key changes every hash from then on. Default is null.
        /// </summary>
        public string? HashKey
        {
            get => _HashKey;
            set => _HashKey = String.IsNullOrEmpty(value) ? null : value;
        }

        #endregion

        #region Private-Members

        private List<RedactionRule> _Rules = new List<RedactionRule>();
        private string? _HashKey = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with no rules and no hash key.
        /// </summary>
        public RequestHistoryRedactionSettings()
        {
        }

        #endregion
    }
}
