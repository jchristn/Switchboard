#nullable enable

namespace Switchboard.Core.Acme
{
    using System;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;

    /// <summary>
    /// ACME Renewal Information (ARI, RFC 9773) for one certificate (7.4.0): the window the ACME service suggests
    /// renewing in, and when to ask again.
    /// </summary>
    public sealed class AcmeRenewalInfo
    {
        #region Public-Members

        /// <summary>
        /// The certificate's ARI identifier (<see cref="CertificateIdentifier"/>).
        /// </summary>
        public string CertificateId { get; }

        /// <summary>
        /// Start of the suggested renewal window (UTC).
        /// </summary>
        public DateTime WindowStartUtc { get; }

        /// <summary>
        /// End of the suggested renewal window (UTC). A window that ends in the past means renew now (for example because
        /// the certificate is, or is about to be, revoked).
        /// </summary>
        public DateTime WindowEndUtc { get; }

        /// <summary>
        /// A page the service links to explain the window (for example an incident report), or null.
        /// </summary>
        public string? ExplanationUrl { get; }

        /// <summary>
        /// How long the service asked clients to wait before asking again (its <c>Retry-After</c>), or null when it did
        /// not say.
        /// </summary>
        public TimeSpan? RetryAfter { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="certificateId">ARI identifier.</param>
        /// <param name="windowStartUtc">Window start (UTC).</param>
        /// <param name="windowEndUtc">Window end (UTC).</param>
        /// <param name="explanationUrl">Explanation URL, or null.</param>
        /// <param name="retryAfter">Retry-After, or null.</param>
        public AcmeRenewalInfo(string certificateId, DateTime windowStartUtc, DateTime windowEndUtc, string? explanationUrl, TimeSpan? retryAfter)
        {
            CertificateId = certificateId ?? "";
            WindowStartUtc = DateTime.SpecifyKind(windowStartUtc, DateTimeKind.Utc);
            WindowEndUtc = DateTime.SpecifyKind(windowEndUtc, DateTimeKind.Utc);
            ExplanationUrl = explanationUrl;
            RetryAfter = retryAfter;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The ARI certificate identifier (RFC 9773 section 4.1): base64url of the authority key identifier's
        /// <c>keyIdentifier</c>, a dot, and base64url of the serial number's DER value bytes.
        /// </summary>
        /// <param name="certificate">Certificate.</param>
        /// <returns>Identifier.</returns>
        /// <exception cref="ArgumentException">Thrown when the certificate has no authority key identifier.</exception>
        public static string CertificateIdentifier(X509Certificate2 certificate)
        {
            ArgumentNullException.ThrowIfNull(certificate);
            byte[]? keyId = null;
            foreach (X509Extension ext in certificate.Extensions)
            {
                if (ext is X509AuthorityKeyIdentifierExtension aki && aki.KeyIdentifier.HasValue)
                {
                    keyId = aki.KeyIdentifier.Value.ToArray();
                    break;
                }
            }
            if (keyId == null || keyId.Length == 0)
                throw new ArgumentException("The certificate has no authority key identifier, so it has no ARI identifier.", nameof(certificate));
            byte[] serial = certificate.SerialNumberBytes.ToArray();
            return AcmeJws.Encode(keyId) + "." + AcmeJws.Encode(serial);
        }

        /// <summary>
        /// A uniformly random time in the window (RFC 9773 section 4.2), or now when the window has ended.
        /// </summary>
        /// <param name="nowUtc">Now (UTC).</param>
        /// <returns>Time (UTC).</returns>
        public DateTime SelectRenewalTime(DateTime nowUtc)
        {
            if (WindowEndUtc <= nowUtc) return nowUtc;
            DateTime start = WindowStartUtc > nowUtc ? WindowStartUtc : nowUtc;
            long span = (WindowEndUtc - start).Ticks;
            if (span <= 0) return start;
            long offset = (long)(RandomNumberGenerator.GetInt32(0, Int32.MaxValue) / (double)Int32.MaxValue * span);
            return start.AddTicks(offset);
        }

        #endregion
    }
}
