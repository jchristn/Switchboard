#nullable enable

namespace Switchboard.Core.Certificates
{
    using System;

    /// <summary>
    /// A per-name certificate could not be obtained (7.4.0). The certificate served before, if any, stays.
    /// </summary>
    public class CertificateIssuanceException : Exception
    {
        /// <summary>
        /// The name the certificate was for.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="message">Why issuance failed.</param>
        public CertificateIssuanceException(string name, string message)
            : base("Could not obtain a certificate for " + name + ": " + message)
        {
            Name = name ?? "";
        }
    }
}
