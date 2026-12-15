namespace Switchboard.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// OpenAPI descriptions of the per-name certificate routes (7.4.0, <c>Certificates</c>).
    /// </summary>
    public partial class SwitchboardOpenApiDocumentGenerator
    {
        #region Private-Methods-Certificates

        private void AddCertificateSchemas(Dictionary<string, object> schemas)
        {
            Dictionary<string, object> enumProp(string description, bool nullable, params string[] values)
            {
                Dictionary<string, object> p = Prop("string", description, nullable: nullable);
                p["enum"] = new List<string>(values);
                return p;
            }

            Dictionary<string, object> stringArray(string description) => new Dictionary<string, object>
            {
                ["type"] = "array",
                ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                ["description"] = description
            };

            schemas["TlsCertificateRecord"] = Obj(new Dictionary<string, object>
            {
                ["Name"] = Prop("string", "The name the certificate is stored and selected under: a host name, a wildcard (*.example.com), or an IP address, normalized (lowercase, no trailing dot)."),
                ["HostNames"] = stringArray("Names on the certificate (subject alternative names)."),
                ["Issuer"] = enumProp("Who issued it: Acme (the ACME service in Acme) or Internal (the internal CA).", false, "Acme", "Internal"),
                ["Source"] = enumProp("Configured (Certificates.HostNames) or OnDemand (issued during a handshake).", false, "Configured", "OnDemand"),
                ["Thumbprint"] = Prop("string", "SHA-1 thumbprint (hex)."),
                ["SerialNumber"] = Prop("string", "Serial number (hex)."),
                ["NotBeforeUtc"] = Prop("string", "Start of validity (UTC).", format: "date-time"),
                ["NotAfterUtc"] = Prop("string", "End of validity (UTC).", format: "date-time"),
                ["CreatedUtc"] = Prop("string", "When the name was first stored (UTC).", format: "date-time"),
                ["UpdatedUtc"] = Prop("string", "When the certificate was last replaced (UTC).", format: "date-time"),
                ["LastUsedUtc"] = Prop("string", "Last handshake that selected it, to the hour (UTC); used to evict on-demand certificates past Certificates.MaxCertificates.", nullable: true, format: "date-time"),
                ["RenewAtUtc"] = Prop("string", "The renewal time chosen in the ACME renewal information window (UTC, with Acme.UseRenewalInfo); null when renewal follows the certificate's lifetime.", nullable: true, format: "date-time"),
                ["RenewalDueUtc"] = Prop("string", "When this instance will renew it (UTC): RenewAtUtc when it applies, else a third of its lifetime before expiry (internal CA) or Acme.RenewBeforeDays before expiry (ACME). Null when per-name certificates are not active.", nullable: true, format: "date-time"),
                ["RenewalInfoCheckUtc"] = Prop("string", "When the ACME renewal window will next be fetched (UTC).", nullable: true, format: "date-time"),
                ["LastAttemptUtc"] = Prop("string", "Last failed renewal attempt (UTC); cleared on success.", nullable: true, format: "date-time"),
                ["LastError"] = Prop("string", "Why the last renewal failed; the stored certificate is still served until it expires.", nullable: true)
            });

            schemas["TlsOnDemandStatus"] = Obj(new Dictionary<string, object>
            {
                ["Enabled"] = Prop("boolean", "Certificates.OnDemand.Enable."),
                ["HasGate"] = Prop("boolean", "True when AllowedNames, AskUrl, or a host hook decides which names are issued; without one only names an issuer rule sends to the internal CA are."),
                ["Issued"] = Prop("integer", "Certificates issued during handshakes by this instance since startup.", format: "int64"),
                ["Refused"] = Prop("integer", "Names the gate refused.", format: "int64"),
                ["NegativeCacheHits"] = Prop("integer", "Handshakes answered from the cache of refused and failed names.", format: "int64"),
                ["RateLimited"] = Prop("integer", "Issuances deferred by MaxIssuancesPerMinute.", format: "int64"),
                ["Failed"] = Prop("integer", "Issuances that failed.", format: "int64"),
                ["TimedOut"] = Prop("integer", "Handshakes that stopped waiting after HandshakeTimeoutMs (issuance went on in the background).", format: "int64"),
                ["LimitReached"] = Prop("integer", "Names refused because Certificates.MaxCertificates is reached and only configured certificates are stored.", format: "int64"),
                ["NegativeCacheEntries"] = Prop("integer", "Names in the cache of refused and failed names.", format: "int32"),
                ["InFlight"] = Prop("integer", "Issuances in progress.", format: "int32")
            });

            schemas["TlsInternalCaStatus"] = Obj(new Dictionary<string, object>
            {
                ["Enabled"] = Prop("boolean", "Certificates.InternalCa.Enable."),
                ["RootSubject"] = Prop("string", "Root certificate subject.", nullable: true),
                ["RootSha256"] = Prop("string", "SHA-256 fingerprint of the root (hex), to compare with what clients trust.", nullable: true),
                ["RootNotAfterUtc"] = Prop("string", "Root expiry (UTC).", nullable: true, format: "date-time"),
                ["IntermediateSubject"] = Prop("string", "Current intermediate subject.", nullable: true),
                ["IntermediateNotBeforeUtc"] = Prop("string", "Intermediate start of validity (UTC).", nullable: true, format: "date-time"),
                ["IntermediateNotAfterUtc"] = Prop("string", "Intermediate expiry (UTC); it is replaced when a third of its lifetime is left.", nullable: true, format: "date-time"),
                ["PermittedNames"] = stringArray("Name constraints on the intermediate (Certificates.InternalCa.PermittedNames); empty for none.")
            });

            schemas["TlsStatus"] = Obj(new Dictionary<string, object>
            {
                ["Active"] = Prop("boolean", "True when per-name certificates are in use (Certificates has host names, on-demand TLS, or the internal CA)."),
                ["Listeners"] = Prop("integer", "TLS listeners (and the management listener) whose certificate is chosen per name.", format: "int32"),
                ["Certificates"] = Prop("integer", "Certificates this instance has loaded.", format: "int32"),
                ["ConfiguredHostNames"] = Prop("integer", "Names in Certificates.HostNames.", format: "int32"),
                ["PendingHostNames"] = stringArray("Configured names without a usable certificate yet."),
                ["ExactSelections"] = Prop("integer", "Handshakes served a certificate for the exact name.", format: "int64"),
                ["WildcardSelections"] = Prop("integer", "Handshakes served a wildcard certificate.", format: "int64"),
                ["OnDemandSelections"] = Prop("integer", "Handshakes that waited for an on-demand issuance.", format: "int64"),
                ["DefaultSelections"] = Prop("integer", "Handshakes served the listener's own certificate (no match, refused, or not ready).", format: "int64"),
                ["OnDemand"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/TlsOnDemandStatus" },
                ["InternalCa"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/TlsInternalCaStatus" },
                ["LastCheckUtc"] = Prop("string", "Last renewal check (UTC).", nullable: true, format: "date-time"),
                ["LastError"] = Prop("string", "Why the last check failed.", nullable: true)
            });
        }

        private void AddCertificatePaths(Dictionary<string, object> paths, string basePath)
        {
            const string tag = "TLS";

            paths[basePath + "/tls"] = new Dictionary<string, object>
            {
                ["get"] = Operation(
                    tag,
                    "Per-name certificate status",
                    "Whether per-name certificates are active, selection counters, on-demand TLS counters, and the internal CA.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "Status",
                    successSchema: "TlsStatus",
                    errors: new Dictionary<string, string> { ["401"] = "Unauthorized" })
            };

            Dictionary<string, object> rootCa = Operation(
                tag,
                "Download the internal root CA",
                "The internal CA's root certificate (PEM, no key) to add to clients' trust stores, as the attachment switchboard-root-ca.pem.",
                secured: true,
                requestSchema: null,
                successCode: "200",
                successDescription: "The root certificate",
                successSchema: null,
                errors: new Dictionary<string, string>
                {
                    ["401"] = "Unauthorized",
                    ["409"] = "The internal CA is not enabled"
                });
            rootCa["responses"] = WithPemSuccess((Dictionary<string, object>)rootCa["responses"]);
            paths[basePath + "/tls/root-ca"] = new Dictionary<string, object> { ["get"] = rootCa };

            paths[basePath + "/tls/certificates"] = new Dictionary<string, object>
            {
                ["get"] = BuildListOperation(tag, "TlsCertificateRecord", "List stored certificates", "TlsCertificateEnumerationQuery",
                    "Enumerate one page of stored per-name certificates (no key material). Search matches the name and the names on the certificate. "
                        + "The response is an EnumerationResult envelope; the same query can be sent as a JSON body to POST .../enumerate.")
            };
            paths[basePath + "/tls/certificates/enumerate"] = new Dictionary<string, object>
            {
                ["post"] = BuildEnumerateOperation(tag, "TlsCertificateRecord", "Enumerate stored certificates", "TlsCertificateEnumerationQuery")
            };

            paths[basePath + "/tls/certificates/{name}"] = new Dictionary<string, object>
            {
                ["get"] = WithNameParameter(Operation(
                    tag,
                    "Get a stored certificate",
                    "One stored certificate by name (URL-encode a wildcard: %2A.example.com). The name is matched case-insensitively.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "The certificate",
                    successSchema: "TlsCertificateRecord",
                    errors: new Dictionary<string, string> { ["401"] = "Unauthorized", ["404"] = "No certificate is stored under the name" })),
                ["delete"] = WithNameParameter(Operation(
                    tag,
                    "Delete a stored certificate",
                    "Delete the certificate from the database and stop serving it. A configured name is issued again at the next check; "
                        + "an on-demand name is issued again at its next handshake if the gate allows it. Needs write access.",
                    secured: true,
                    requestSchema: null,
                    successCode: "204",
                    successDescription: "Deleted",
                    successSchema: null,
                    errors: new Dictionary<string, string> { ["401"] = "Unauthorized", ["403"] = "Read-only credential", ["404"] = "No certificate is stored under the name" }))
            };

            paths[basePath + "/tls/certificates/{name}/renew"] = new Dictionary<string, object>
            {
                ["post"] = WithNameParameter(Operation(
                    tag,
                    "Renew a stored certificate now",
                    "Issue a new certificate for the name from its issuer, whether or not one is due, store it, and serve it to new connections. "
                        + "Waits for the result, which for ACME can take up to Acme.OrderTimeoutSeconds. Needs write access.",
                    secured: true,
                    requestSchema: null,
                    successCode: "200",
                    successDescription: "Renewed; the body is the new record",
                    successSchema: "TlsCertificateRecord",
                    errors: new Dictionary<string, string>
                    {
                        ["401"] = "Unauthorized",
                        ["403"] = "Read-only credential",
                        ["404"] = "No certificate is stored under the name",
                        ["409"] = "Per-name certificates are not active",
                        ["502"] = "The issuer did not issue a certificate; the description says why, and the previous certificate is still served"
                    }))
            };
        }

        private static Dictionary<string, object> WithNameParameter(Dictionary<string, object> operation)
        {
            operation["parameters"] = new List<object>
            {
                new Dictionary<string, object>
                {
                    ["name"] = "name",
                    ["in"] = "path",
                    ["required"] = true,
                    ["description"] = "Certificate name: a host name, a wildcard (URL-encoded, %2A.example.com), or an IP address.",
                    ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
                }
            };
            return operation;
        }

        private static Dictionary<string, object> WithPemSuccess(Dictionary<string, object> responses)
        {
            responses["200"] = new Dictionary<string, object>
            {
                ["description"] = "The root certificate (PEM)",
                ["content"] = new Dictionary<string, object>
                {
                    ["application/x-pem-file"] = new Dictionary<string, object>
                    {
                        ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
                    }
                }
            };
            return responses;
        }

        #endregion
    }
}
