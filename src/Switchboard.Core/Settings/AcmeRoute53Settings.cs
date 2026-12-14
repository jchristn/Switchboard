#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Amazon Route 53 for ACME DNS-01 challenges (<c>Acme.Dns.Provider</c> <see cref="AcmeDnsProviderEnum.Route53"/>).
    /// Requests are signed with AWS Signature Version 4.
    /// </summary>
    public class AcmeRoute53Settings
    {
        #region Public-Members

        /// <summary>
        /// Route 53's API endpoint.
        /// </summary>
        public const string DefaultEndpoint = "https://route53.amazonaws.com";

        /// <summary>
        /// Access key ID. When null, the <c>AWS_ACCESS_KEY_ID</c> environment variable is used.
        /// </summary>
        public string? AccessKeyId
        {
            get => _AccessKeyId;
            set => _AccessKeyId = String.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Secret access key. Secret: masked by the management API. When null, the <c>AWS_SECRET_ACCESS_KEY</c>
        /// environment variable is used. The key needs <c>route53:ChangeResourceRecordSets</c>,
        /// <c>route53:ListResourceRecordSets</c>, and <c>route53:GetChange</c> (plus <c>route53:ListHostedZones</c>
        /// when <see cref="HostedZoneId"/> is not set).
        /// </summary>
        public string? SecretAccessKey { get; set; } = null;

        /// <summary>
        /// Session token for temporary credentials. Secret: masked by the management API. When null and the access
        /// key came from the environment, the <c>AWS_SESSION_TOKEN</c> environment variable is used.
        /// </summary>
        public string? SessionToken { get; set; } = null;

        /// <summary>
        /// Hosted zone ID (for example <c>Z0123456789ABCDEFGHIJ</c>). Optional: when null, the public hosted zone with
        /// the longest name that contains the record name is used.
        /// </summary>
        public string? HostedZoneId
        {
            get => _HostedZoneId;
            set => _HostedZoneId = String.IsNullOrWhiteSpace(value) ? null : value.Trim().Replace("/hostedzone/", "", StringComparison.Ordinal);
        }

        /// <summary>
        /// Signing region. Route 53 is a global service signed in <c>us-east-1</c> (the default); use
        /// <c>cn-northwest-1</c> or a GovCloud region with the matching <see cref="Endpoint"/>.
        /// </summary>
        public string Region
        {
            get => _Region;
            set => _Region = String.IsNullOrWhiteSpace(value) ? "us-east-1" : value.Trim();
        }

        /// <summary>
        /// API endpoint. Default is <see cref="DefaultEndpoint"/>; change it for another partition or for tests.
        /// </summary>
        public string Endpoint
        {
            get => _Endpoint;
            set => _Endpoint = String.IsNullOrWhiteSpace(value) ? DefaultEndpoint : value.Trim().TrimEnd('/');
        }

        #endregion

        #region Private-Members

        private string? _AccessKeyId = null;
        private string? _HostedZoneId = null;
        private string _Region = "us-east-1";
        private string _Endpoint = DefaultEndpoint;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AcmeRoute53Settings()
        {
        }

        #endregion
    }
}
