#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Switchboard.Core.Certificates;

    /// <summary>
    /// Rules for <see cref="CertificatesSettings"/> (7.4.0), one code per rule. Checked at startup (every issue is logged;
    /// startup continues and names that cannot be issued are skipped), by <c>PUT /settings</c> (an error refuses the update
    /// with 400), and by <c>POST /config/validate</c> and <c>validate</c>. Stateless and thread-safe.
    /// </summary>
    public static class CertificatesSettingsValidator
    {
        #region Public-Members

        /// <summary>
        /// Error: a name, pattern, URL, or limit in <c>Certificates</c> is not valid.
        /// </summary>
        public const string CodeInvalid = "InvalidCertificateSettings";

        /// <summary>
        /// Error: a name in <c>Certificates.HostNames</c> goes to the internal CA (by <c>Issuer</c> or a rule), but
        /// <c>Certificates.InternalCa.Enable</c> is false.
        /// </summary>
        public const string CodeInternalCaDisabled = "CertificateInternalCaDisabled";

        /// <summary>
        /// Warning: names go to ACME (by <c>Issuer</c> or a rule), but <c>Acme.Enable</c> is false, so they are not issued.
        /// </summary>
        public const string CodeAcmeDisabled = "CertificateAcmeDisabled";

        /// <summary>
        /// Warning: a name ACME cannot issue with the configured challenge (an IP address, a single label, or a wildcard
        /// with HTTP-01).
        /// </summary>
        public const string CodeNameNotCertifiable = "CertificateNameNotCertifiable";

        /// <summary>
        /// Warning: on-demand TLS is enabled without a gate (AllowedNames, AskUrl, or the host hook), so only names an
        /// issuer rule sends to the internal CA are issued on demand.
        /// </summary>
        public const string CodeOnDemandUngated = "OnDemandTlsWithoutGate";

        /// <summary>
        /// Most entries in <see cref="CertificatesSettings.IssuerRules"/>, <see cref="OnDemandTlsSettings.AllowedNames"/>,
        /// and <see cref="InternalCaSettings.PermittedNames"/>.
        /// </summary>
        public const int MaxPatterns = 1000;

        /// <summary>
        /// Longest <see cref="InternalCaSettings.Name"/>.
        /// </summary>
        public const int MaxCaNameLength = 60;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Validate the certificate settings.
        /// </summary>
        /// <param name="certificates">Certificate settings; null is the defaults (nothing reported).</param>
        /// <param name="acme">ACME settings; null is the defaults (disabled).</param>
        /// <param name="hostGate">True when the host supplies <c>SwitchboardHostOptions.OnDemandTlsAllowed</c>.</param>
        /// <returns>Errors and warnings with the settings path in <see cref="ListenerValidationIssue.Field"/>. Never null.</returns>
        public static List<ListenerValidationIssue> Validate(CertificatesSettings? certificates, AcmeSettings? acme, bool hostGate = false)
        {
            List<ListenerValidationIssue> issues = new List<ListenerValidationIssue>();
            if (certificates == null) return issues;
            acme ??= new AcmeSettings();

            if (certificates.HostNames.Count > CertificatesSettings.MaxConfiguredHostNames)
                Error(issues, "Certificates.HostNames", "Certificates.HostNames has " + certificates.HostNames.Count + " entries; at most " + CertificatesSettings.MaxConfiguredHostNames + " are allowed.");
            List<string> names = new List<string>();
            foreach (string raw in certificates.HostNames)
            {
                string name = CertificateNames.Normalize(raw);
                if (!CertificateNames.IsValidCertificateName(name))
                    Error(issues, "Certificates.HostNames", "Certificates.HostNames: '" + raw + "' is not a host name, a wildcard name (*.example.com), or an IP address.");
                else if (!names.Contains(name))
                    names.Add(name);
            }

            if (certificates.IssuerRules.Count > MaxPatterns)
                Error(issues, "Certificates.IssuerRules", "Certificates.IssuerRules has " + certificates.IssuerRules.Count + " entries; at most " + MaxPatterns + " are allowed.");
            for (int i = 0; i < certificates.IssuerRules.Count; i++)
            {
                CertificateIssuerRule? rule = certificates.IssuerRules[i];
                if (rule == null)
                {
                    Error(issues, "Certificates.IssuerRules", "Certificates.IssuerRules[" + i + "] is null.");
                    continue;
                }
                if (!CertificateNames.TryValidatePattern(rule.Pattern, out string? error))
                    Error(issues, "Certificates.IssuerRules", "Certificates.IssuerRules[" + i + "].Pattern: " + error + ".");
                if (!Enum.IsDefined(typeof(CertificateIssuerEnum), rule.Issuer))
                    Error(issues, "Certificates.IssuerRules", "Certificates.IssuerRules[" + i + "].Issuer must be Acme or Internal.");
            }
            if (!Enum.IsDefined(typeof(CertificateIssuerEnum), certificates.Issuer))
                Error(issues, "Certificates.Issuer", "Certificates.Issuer must be Acme or Internal.");

            OnDemandTlsSettings onDemand = certificates.OnDemand;
            if (onDemand.AllowedNames.Count > MaxPatterns)
                Error(issues, "Certificates.OnDemand.AllowedNames", "Certificates.OnDemand.AllowedNames has " + onDemand.AllowedNames.Count + " entries; at most " + MaxPatterns + " are allowed.");
            foreach (string pattern in onDemand.AllowedNames)
            {
                if (!CertificateNames.TryValidatePattern(pattern, out string? error))
                    Error(issues, "Certificates.OnDemand.AllowedNames", "Certificates.OnDemand.AllowedNames: " + error + ".");
            }
            if (onDemand.AskUrl != null
                && (!Uri.TryCreate(onDemand.AskUrl, UriKind.Absolute, out Uri? ask) || (ask.Scheme != Uri.UriSchemeHttp && ask.Scheme != Uri.UriSchemeHttps) || !String.IsNullOrEmpty(ask.Fragment)))
                Error(issues, "Certificates.OnDemand.AskUrl", "Certificates.OnDemand.AskUrl must be an absolute http or https URL without a fragment.");

            InternalCaSettings ca = certificates.InternalCa;
            if (ca.Name.Length > MaxCaNameLength)
                Error(issues, "Certificates.InternalCa.Name", "Certificates.InternalCa.Name is longer than " + MaxCaNameLength + " characters.");
            if (ca.PermittedNames.Count > MaxPatterns)
                Error(issues, "Certificates.InternalCa.PermittedNames", "Certificates.InternalCa.PermittedNames has " + ca.PermittedNames.Count + " entries; at most " + MaxPatterns + " are allowed.");
            foreach (string permitted in ca.PermittedNames)
            {
                if (!InternalCertificateAuthority.TryNormalizePermittedName(permitted, out _))
                    Error(issues, "Certificates.InternalCa.PermittedNames", "Certificates.InternalCa.PermittedNames: '" + permitted + "' is not a DNS suffix or a CIDR block.");
            }

            List<string> acmeNames = new List<string>();
            foreach (string name in names)
            {
                CertificateIssuerEnum issuer = CertificateNames.IssuerFor(name, certificates);
                if (issuer == CertificateIssuerEnum.Internal)
                {
                    if (!ca.Enable)
                        issues.Add(new ListenerValidationIssue(CodeInternalCaDisabled, "Certificates.HostNames: '" + name + "' is issued by the internal CA, but Certificates.InternalCa.Enable is false.", null, "Certificates.HostNames"));
                    else if (!InternalCertificateAuthority.Permits(new[] { name }, ca.PermittedNames, out _))
                        Error(issues, "Certificates.HostNames", "Certificates.HostNames: '" + name + "' is outside Certificates.InternalCa.PermittedNames.");
                    continue;
                }
                acmeNames.Add(name);
                bool wildcard = CertificateNames.IsWildcard(name);
                if (CertificateNames.IsIpAddress(name) || (!wildcard && !name.Contains('.')))
                    issues.Add(new ListenerValidationIssue(CodeNameNotCertifiable, "Certificates.HostNames: ACME services do not issue for '" + name + "'; add an issuer rule that sends it to the internal CA.", null, "Certificates.HostNames", null, true));
                else if (wildcard && acme.ChallengeType != AcmeChallengeTypeEnum.Dns01)
                    issues.Add(new ListenerValidationIssue(CodeNameNotCertifiable, "Certificates.HostNames: the wildcard '" + name + "' needs Acme.ChallengeType Dns01 (or an issuer rule that sends it to the internal CA).", null, "Certificates.HostNames", null, true));
            }
            if (!acme.Enable && acmeNames.Count > 0)
                issues.Add(new ListenerValidationIssue(CodeAcmeDisabled, "Certificates.HostNames: " + acmeNames.Count + " name(s) go to ACME (" + String.Join(", ", acmeNames.Take(5)) + (acmeNames.Count > 5 ? ", ..." : "") + "), but Acme.Enable is false; they are not issued.", null, "Certificates.HostNames", null, true));

            if (onDemand.Enable)
            {
                bool gate = onDemand.AllowedNames.Count > 0 || onDemand.AskUrl != null || hostGate;
                bool internalRule = certificates.IssuerRules.Any(r => r != null && r.Issuer == CertificateIssuerEnum.Internal);
                if (!gate)
                {
                    issues.Add(new ListenerValidationIssue(CodeOnDemandUngated, internalRule
                        ? "Certificates.OnDemand has no gate (AllowedNames, AskUrl, or the host hook): only names an issuer rule sends to the internal CA are issued on demand."
                        : "Certificates.OnDemand has no gate (AllowedNames, AskUrl, or the host hook) and no issuer rule sends names to the internal CA: nothing is issued on demand.",
                        null, "Certificates.OnDemand", null, true));
                }
                if (!acme.Enable && gate && (certificates.Issuer == CertificateIssuerEnum.Acme || certificates.IssuerRules.Any(r => r != null && r.Issuer == CertificateIssuerEnum.Acme)))
                    issues.Add(new ListenerValidationIssue(CodeAcmeDisabled, "Certificates.OnDemand: names that go to ACME are not issued on demand while Acme.Enable is false.", null, "Certificates.OnDemand", null, true));
                if (!ca.Enable && (certificates.Issuer == CertificateIssuerEnum.Internal || internalRule))
                    issues.Add(new ListenerValidationIssue(CodeInternalCaDisabled, "Certificates.OnDemand: names that go to the internal CA are not issued on demand while Certificates.InternalCa.Enable is false.", null, "Certificates.OnDemand", null, true));
            }

            return issues;
        }

        #endregion

        #region Private-Methods

        private static void Error(List<ListenerValidationIssue> issues, string field, string message)
        {
            issues.Add(new ListenerValidationIssue(CodeInvalid, message, null, field));
        }

        #endregion
    }
}
