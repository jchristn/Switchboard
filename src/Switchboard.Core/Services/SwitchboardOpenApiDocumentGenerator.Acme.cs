namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI descriptions of the automatic TLS (ACME) routes.
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-Acme

        private void AddAcmeSchemas(Dictionary<string, object> schemas)
        {
            Dictionary<string, object> stringArray(string description) => new Dictionary<string, object>
            {
                ["type"] = "array",
                ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                ["maxItems"] = Switchboard.Core.Acme.AcmeStatus.MaxListedNames,
                ["description"] = description
            };

            schemas["AcmeCertificateInfo"] = Obj(new Dictionary<string, object>
            {
                ["Subject"] = Prop("string", "Subject distinguished name."),
                ["Issuer"] = Prop("string", "Issuer distinguished name."),
                ["DnsNames"] = stringArray("DNS names (subject alternative names), at most 100; DnsNameCount is the full count."),
                ["DnsNameCount"] = Prop("integer", "Number of DNS names on the certificate."),
                ["NotBeforeUtc"] = Prop("string", "Start of validity (UTC).", format: "date-time"),
                ["NotAfterUtc"] = Prop("string", "End of validity (UTC).", format: "date-time"),
                ["Thumbprint"] = Prop("string", "SHA-1 thumbprint (hex)."),
                ["SerialNumber"] = Prop("string", "Serial number (hex)."),
                ["Placeholder"] = Prop("boolean", "True for the temporary self-signed certificate served until one is issued.")
            });

            Dictionary<string, object> enumProp(string description, bool nullable, params string[] values)
            {
                Dictionary<string, object> p = Prop("string", description, nullable: nullable);
                p["enum"] = new List<string>(values);
                return p;
            }

            schemas["AcmeRenewalInfoStatus"] = Obj(new Dictionary<string, object>
            {
                ["Supported"] = Prop("boolean", "True when the ACME service offers renewal information (ARI); absent before the first check.", nullable: true),
                ["WindowStartUtc"] = Prop("string", "Start of the suggested renewal window (UTC).", nullable: true, format: "date-time"),
                ["WindowEndUtc"] = Prop("string", "End of the suggested renewal window (UTC). A window in the past means renew now (for example a revoked certificate).", nullable: true, format: "date-time"),
                ["SelectedUtc"] = Prop("string", "The renewal time chosen at random inside the window (UTC), shared by every instance on the database.", nullable: true, format: "date-time"),
                ["ExplanationUrl"] = Prop("string", "The ACME service's explanation URL for the window.", nullable: true),
                ["LastCheckUtc"] = Prop("string", "When the window was last fetched (UTC).", nullable: true, format: "date-time"),
                ["NextCheckUtc"] = Prop("string", "When the service will be asked again (UTC), from its Retry-After.", nullable: true, format: "date-time"),
                ["LastError"] = Prop("string", "Why the last fetch failed; renewal then falls back to Acme.RenewBeforeDays. Never affects the served certificate.", nullable: true)
            });

            schemas["AcmeStatus"] = Obj(new Dictionary<string, object>
            {
                ["Enabled"] = Prop("boolean", "True when Acme.Enable is set."),
                ["DirectoryUrl"] = Prop("string", "ACME directory URL.", nullable: true),
                ["HostNames"] = stringArray("Host names being certified (Acme.HostNames plus endpoints' Hosts; wildcards only with DNS-01), sorted, at most 100; HostNameCount is the full count."),
                ["HostNameCount"] = Prop("integer", "Number of host names being certified."),
                ["SkippedHostNames"] = stringArray("Configured names that cannot be certified (IP addresses, single labels, malformed names, and with HTTP-01 wildcards), sorted, at most 100; SkippedHostNameCount is the full count."),
                ["SkippedHostNameCount"] = Prop("integer", "Number of configured names that cannot be certified."),
                ["ExcludedHostNames"] = stringArray("Certifiable names left out of the certificate because one order takes at most 100 names (Acme.HostNames first, then endpoint host names, each in name order), sorted, at most 100; ExcludedHostNameCount is the full count."),
                ["ExcludedHostNameCount"] = Prop("integer", "Number of certifiable names left out of the certificate."),
                ["RenewBeforeDays"] = Prop("integer", "Days before expiry that renewal starts."),
                ["Certificate"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/AcmeCertificateInfo" },
                ["RenewalDueUtc"] = Prop("string", "When the served certificate is due for renewal (UTC): the time chosen in the ARI window when renewal information is in use, else RenewBeforeDays before expiry; absent for a placeholder.", nullable: true, format: "date-time"),
                ["LastAttemptUtc"] = Prop("string", "Last attempt to obtain a certificate (UTC).", nullable: true, format: "date-time"),
                ["LastSuccessUtc"] = Prop("string", "Last successful attempt (UTC).", nullable: true, format: "date-time"),
                ["LastCheckUtc"] = Prop("string", "Last check of the stored certificate (UTC).", nullable: true, format: "date-time"),
                ["NextCheckUtc"] = Prop("string", "Next scheduled check (UTC).", nullable: true, format: "date-time"),
                ["LastError"] = Prop("string", "Why the last check or attempt failed; absent when it succeeded.", nullable: true),
                ["Renewing"] = Prop("boolean", "True while a certificate is being obtained."),
                ["Renewals"] = Prop("integer", "Certificates obtained by this instance since startup."),
                ["Failures"] = Prop("integer", "Failed attempts by this instance since startup."),
                ["ChallengeType"] = enumProp("How control of the names is proven (Acme.ChallengeType, 7.4.0).", false, "Http01", "Dns01"),
                ["DnsProvider"] = Prop("string", "The DNS-01 provider (Cloudflare, Route53, Rfc2136, Webhook, or host:{Name} for one supplied in code); absent with HTTP-01 or when none is configured (7.4.0).", nullable: true),
                ["UseRenewalInfo"] = Prop("boolean", "True when Acme.UseRenewalInfo is set (7.4.0)."),
                ["RenewalInfo"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/AcmeRenewalInfoStatus" },
                ["NextRenewalReason"] = enumProp("Why the certificate will next be obtained (7.4.0): NoCertificate, RenewBeforeDays, RenewalInfo (the ARI window), RenewalInfoImmediate (the ARI window is in the past, for example after a revocation), or HostNamesChanged; RenewalDueUtc says when.", true,
                    "NoCertificate", "RenewBeforeDays", "RenewalInfo", "RenewalInfoImmediate", "HostNamesChanged")
            });
        }

        private void AddAcmePaths(Dictionary<string, object> paths, string basePath)
        {
            paths[basePath + "/acme"] = new Dictionary<string, object>
            {
                ["get"] = Operation(
                    "TLS",
                    "Automatic TLS status",
                    "Whether ACME is enabled, the host names being certified, the certificate being served, when it is due for renewal, and the last attempt's result.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "Status",
                    successSchema: "AcmeStatus",
                    errors: new Dictionary<string, string>
                    {
                        ["401"] = "Unauthorized"
                    })
            };

            paths[basePath + "/acme/renew"] = new Dictionary<string, object>
            {
                ["post"] = Operation(
                    "TLS",
                    "Renew the certificate now",
                    "Obtains a new certificate from the ACME service, whether or not one is due, and serves it to new connections. "
                        + "Waits for the result, which can take up to Acme.OrderTimeoutSeconds.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "Renewed; the body is the new status",
                    successSchema: "AcmeStatus",
                    errors: new Dictionary<string, string>
                    {
                        ["401"] = "Unauthorized",
                        ["403"] = "Read-only credential",
                        ["409"] = "Automatic TLS is not enabled",
                        ["502"] = "The ACME service did not issue a certificate; the description says why, and the previous certificate is still served"
                    })
            };
        }

        #endregion
    }
}
