#nullable enable

namespace Switchboard.Core.Acme
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core.Client.Interfaces;
    using Switchboard.Core.Models;
    using Switchboard.Core.Security;

    /// <summary>
    /// Keeps the ACME account, the certificate, its renewal information, and pending HTTP-01 challenges in the database
    /// (<see cref="AcmeRecord"/>), so every instance sharing it, and a replacement container, uses the same ones. The
    /// account key and the certificate's PKCS#12 (with its private key) are encrypted with the secret encryption key.
    /// </summary>
    public sealed class AcmeStore
    {
        #region Public-Members

        /// <summary>
        /// Identifier of the certificate record.
        /// </summary>
        public const string CertificateId = "certificate";

        /// <summary>
        /// Identifier of the renewal information record (7.4.0): the ARI window of the stored certificate and the renewal
        /// time chosen in it, shared by every instance.
        /// </summary>
        public const string RenewalInfoId = "renewal-info";

        #endregion

        #region Private-Members

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private readonly IAcmeRecordMethods _Records;
        private readonly TokenCipher? _Cipher;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="records">Record methods.</param>
        /// <param name="cipher">Cipher for the secrets; null means secrets cannot be stored or read.</param>
        public AcmeStore(IAcmeRecordMethods records, TokenCipher? cipher)
        {
            _Records = records ?? throw new ArgumentNullException(nameof(records));
            _Cipher = cipher;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The identifier of the account record for a directory URL.
        /// </summary>
        /// <param name="directoryUrl">Directory URL.</param>
        /// <returns>Identifier.</returns>
        public static string AccountId(string directoryUrl)
        {
            return "account:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directoryUrl ?? ""))).Substring(0, 32).ToLowerInvariant();
        }

        /// <summary>
        /// Read the account for a directory.
        /// </summary>
        /// <param name="directoryUrl">Directory URL.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The account (with its key), or null when there is none or it cannot be decrypted.</returns>
        public async Task<AcmeAccount?> ReadAccountAsync(string directoryUrl, CancellationToken token = default)
        {
            string id = AccountId(directoryUrl);
            AcmeRecord? record = await _Records.GetAsync(id, token).ConfigureAwait(false);
            if (record == null) return null;
            AccountJson? json = JsonSerializer.Deserialize<AccountJson>(record.Value, _Json);
            if (json == null || String.IsNullOrEmpty(json.Key) || String.IsNullOrEmpty(json.AccountUrl)) return null;
            byte[] pkcs8 = Convert.FromBase64String(Decrypt(json.Key, id));
            ECDsa key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(pkcs8, out _);
            return new AcmeAccount(json.AccountUrl, key);
        }

        /// <summary>
        /// Write the account for a directory.
        /// </summary>
        /// <param name="directoryUrl">Directory URL.</param>
        /// <param name="account">Account.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WriteAccountAsync(string directoryUrl, AcmeAccount account, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            string id = AccountId(directoryUrl);
            AccountJson json = new AccountJson
            {
                DirectoryUrl = directoryUrl,
                AccountUrl = account.Url,
                Key = Encrypt(Convert.ToBase64String(account.Key.ExportPkcs8PrivateKey()), id)
            };
            await _Records.WriteAsync(new AcmeRecord(id, JsonSerializer.Serialize(json, _Json)), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read the stored certificate.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The certificate, or null when there is none.</returns>
        /// <exception cref="CryptographicException">Thrown when it cannot be decrypted (the secret encryption key changed).</exception>
        public async Task<AcmeStoredCertificate?> ReadCertificateAsync(CancellationToken token = default)
        {
            AcmeRecord? record = await _Records.GetAsync(CertificateId, token).ConfigureAwait(false);
            if (record == null) return null;
            CertificateJson? json = JsonSerializer.Deserialize<CertificateJson>(record.Value, _Json);
            if (json == null || String.IsNullOrEmpty(json.Pfx)) return null;
            byte[] pfx = Convert.FromBase64String(Decrypt(json.Pfx, CertificateId));
            return new AcmeStoredCertificate(json.DirectoryUrl ?? "", json.HostNames ?? new List<string>(), pfx, json.IssuedUtc);
        }

        /// <summary>
        /// Write the certificate.
        /// </summary>
        /// <param name="certificate">Certificate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WriteCertificateAsync(AcmeStoredCertificate certificate, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(certificate);
            CertificateJson json = new CertificateJson
            {
                DirectoryUrl = certificate.DirectoryUrl,
                HostNames = certificate.HostNames,
                IssuedUtc = certificate.IssuedUtc,
                Pfx = Encrypt(Convert.ToBase64String(certificate.Pfx), CertificateId)
            };
            await _Records.WriteAsync(new AcmeRecord(CertificateId, JsonSerializer.Serialize(json, _Json)), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read the stored renewal information (7.4.0).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when there is none or it cannot be read.</returns>
        public async Task<AcmeStoredRenewalInfo?> ReadRenewalInfoAsync(CancellationToken token = default)
        {
            AcmeRecord? record = await _Records.GetAsync(RenewalInfoId, token).ConfigureAwait(false);
            if (record == null) return null;
            try
            {
                return JsonSerializer.Deserialize<AcmeStoredRenewalInfo>(record.Value, _Json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Write the renewal information (7.4.0). It holds no secrets and is stored as is.
        /// </summary>
        /// <param name="info">Renewal information.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WriteRenewalInfoAsync(AcmeStoredRenewalInfo info, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(info);
            await _Records.WriteAsync(new AcmeRecord(RenewalInfoId, JsonSerializer.Serialize(info, _Json)), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Record a pending HTTP-01 challenge so any instance can answer it.
        /// </summary>
        /// <param name="challengeToken">Challenge token.</param>
        /// <param name="keyAuthorization">Key authorization.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WriteChallengeAsync(string challengeToken, string keyAuthorization, CancellationToken token = default)
        {
            await _Records.WriteAsync(new AcmeRecord(ChallengeId(challengeToken), JsonSerializer.Serialize(new ChallengeJson { KeyAuthorization = keyAuthorization }, _Json)), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a pending HTTP-01 challenge's key authorization.
        /// </summary>
        /// <param name="challengeToken">Challenge token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Key authorization, or null.</returns>
        public async Task<string?> ReadChallengeAsync(string challengeToken, CancellationToken token = default)
        {
            AcmeRecord? record = await _Records.GetAsync(ChallengeId(challengeToken), token).ConfigureAwait(false);
            if (record == null) return null;
            return JsonSerializer.Deserialize<ChallengeJson>(record.Value, _Json)?.KeyAuthorization;
        }

        /// <summary>
        /// Delete a pending HTTP-01 challenge.
        /// </summary>
        /// <param name="challengeToken">Challenge token.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DeleteChallengeAsync(string challengeToken, CancellationToken token = default)
        {
            await _Records.DeleteAsync(ChallengeId(challengeToken), token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static string ChallengeId(string challengeToken)
        {
            if (String.IsNullOrEmpty(challengeToken)) throw new ArgumentNullException(nameof(challengeToken));
            return "challenge:" + challengeToken;
        }

        private string Encrypt(string plaintext, string id)
        {
            if (_Cipher == null) throw new AcmeException("No valid Management.SecretEncryptionKey is configured, so the ACME account key and certificate cannot be stored.");
            return _Cipher.Encrypt(plaintext, DeterministicGuid.FromString(id));
        }

        private string Decrypt(string encoded, string id)
        {
            if (_Cipher == null) throw new AcmeException("No valid Management.SecretEncryptionKey is configured, so the stored ACME account key and certificate cannot be read.");
            return _Cipher.Decrypt(encoded, DeterministicGuid.FromString(id));
        }

        #endregion

        #region Private-Classes

        private sealed class AccountJson
        {
            public string? DirectoryUrl { get; set; }
            public string? AccountUrl { get; set; }
            public string? Key { get; set; }
        }

        private sealed class CertificateJson
        {
            public string? DirectoryUrl { get; set; }
            public List<string>? HostNames { get; set; }
            public DateTime IssuedUtc { get; set; }
            public string? Pfx { get; set; }
        }

        private sealed class ChallengeJson
        {
            public string? KeyAuthorization { get; set; }
        }

        #endregion
    }

    /// <summary>
    /// An ACME account: its URL at the service and its key.
    /// </summary>
    public sealed class AcmeAccount : IDisposable
    {
        /// <summary>
        /// Account URL (the <c>kid</c> in signed requests).
        /// </summary>
        public string Url { get; }

        /// <summary>
        /// Account key (P-256).
        /// </summary>
        public ECDsa Key { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="url">Account URL.</param>
        /// <param name="key">Account key; the account owns it.</param>
        public AcmeAccount(string url, ECDsa key)
        {
            if (String.IsNullOrEmpty(url)) throw new ArgumentNullException(nameof(url));
            Url = url;
            Key = key ?? throw new ArgumentNullException(nameof(key));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Key.Dispose();
        }
    }

    /// <summary>
    /// A certificate as stored: the PKCS#12 (leaf, key, intermediates) and what it was issued for.
    /// </summary>
    public sealed class AcmeStoredCertificate
    {
        /// <summary>
        /// Directory URL of the service that issued it.
        /// </summary>
        public string DirectoryUrl { get; }

        /// <summary>
        /// Host names it was requested for.
        /// </summary>
        public List<string> HostNames { get; }

        /// <summary>
        /// PKCS#12 bytes (no password).
        /// </summary>
        public byte[] Pfx { get; }

        /// <summary>
        /// When it was issued (UTC).
        /// </summary>
        public DateTime IssuedUtc { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="directoryUrl">Directory URL.</param>
        /// <param name="hostNames">Host names.</param>
        /// <param name="pfx">PKCS#12 bytes.</param>
        /// <param name="issuedUtc">Issued (UTC).</param>
        public AcmeStoredCertificate(string directoryUrl, List<string> hostNames, byte[] pfx, DateTime issuedUtc)
        {
            DirectoryUrl = directoryUrl ?? "";
            HostNames = hostNames ?? new List<string>();
            Pfx = pfx ?? throw new ArgumentNullException(nameof(pfx));
            IssuedUtc = issuedUtc;
        }
    }
}
