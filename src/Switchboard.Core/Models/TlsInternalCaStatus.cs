#nullable enable

namespace Switchboard.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The internal CA as this instance holds it (7.4.0, part of <c>GET /tls</c>). Never carries key material.
    /// </summary>
    public class TlsInternalCaStatus
    {
        /// <summary>
        /// True when <c>Certificates.InternalCa.Enable</c> is set.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Subject of the root CA. Null until it is loaded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? RootSubject { get; set; } = null;

        /// <summary>
        /// SHA-256 fingerprint of the root CA (uppercase hex), to compare with the downloaded file. Null until loaded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? RootSha256 { get; set; } = null;

        /// <summary>
        /// End of the root's validity (UTC). Null until loaded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? RootNotAfterUtc { get; set; } = null;

        /// <summary>
        /// Subject of the current intermediate CA. Null until loaded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? IntermediateSubject { get; set; } = null;

        /// <summary>
        /// Start of the current intermediate's validity (UTC). Null until loaded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? IntermediateNotBeforeUtc { get; set; } = null;

        /// <summary>
        /// End of the current intermediate's validity (UTC); a new one is made when a third of its lifetime is left.
        /// Null until loaded.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? IntermediateNotAfterUtc { get; set; } = null;

        /// <summary>
        /// Name constraints of the current intermediate (DNS suffixes and CIDR blocks); empty when it has none. Never null.
        /// </summary>
        public List<string> PermittedNames { get; set; } = new List<string>();

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TlsInternalCaStatus()
        {
        }
    }
}
