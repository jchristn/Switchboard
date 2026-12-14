#nullable enable

namespace Switchboard.Core.Acme.Dns
{
    /// <summary>
    /// The pieces of an AWS Signature Version 4 signature, kept for tests and diagnostics.
    /// </summary>
    internal sealed class AwsSigV4Signature
    {
        /// <summary>
        /// The canonical request.
        /// </summary>
        public string CanonicalRequest { get; }

        /// <summary>
        /// The string to sign.
        /// </summary>
        public string StringToSign { get; }

        /// <summary>
        /// The signed header names, semicolon separated.
        /// </summary>
        public string SignedHeaders { get; }

        /// <summary>
        /// The signature (lowercase hex).
        /// </summary>
        public string Signature { get; }

        /// <summary>
        /// The <c>Authorization</c> header value.
        /// </summary>
        public string Authorization { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="canonicalRequest">Canonical request.</param>
        /// <param name="stringToSign">String to sign.</param>
        /// <param name="signedHeaders">Signed headers.</param>
        /// <param name="signature">Signature.</param>
        /// <param name="authorization">Authorization header value.</param>
        public AwsSigV4Signature(string canonicalRequest, string stringToSign, string signedHeaders, string signature, string authorization)
        {
            CanonicalRequest = canonicalRequest;
            StringToSign = stringToSign;
            SignedHeaders = signedHeaders;
            Signature = signature;
            Authorization = authorization;
        }
    }
}
