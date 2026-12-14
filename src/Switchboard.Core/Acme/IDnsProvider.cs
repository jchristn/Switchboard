#nullable enable

namespace Switchboard.Core.Acme
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Publishes and removes the TXT records that answer ACME DNS-01 challenges (7.4.0). Switchboard ships Cloudflare,
    /// Route 53, RFC 2136, and webhook providers (<c>Acme.Dns.Provider</c>); an application that embeds Switchboard can
    /// supply its own through <c>SwitchboardHostOptions.DnsProvider</c>, which is then used instead of the setting.
    /// </summary>
    /// <remarks>
    /// One name can hold several challenge values at once (a certificate for <c>example.com</c> and <c>*.example.com</c>
    /// validates both through <c>_acme-challenge.example.com</c>, and two instances sharing a database may renew at the
    /// same time), so <see cref="CreateTxtRecordAsync"/> must add the value beside any others at the name, and
    /// <see cref="DeleteTxtRecordAsync"/> must remove only the value given. Implementations must be thread safe. Throw
    /// <see cref="DnsProviderException"/> (or any exception) when a change fails; the message is logged and reported in
    /// <c>GET /acme</c> as the last error, so it must not contain credentials.
    /// </remarks>
    public interface IDnsProvider
    {
        /// <summary>
        /// A short name for logs and the management API (for example <c>Cloudflare</c>).
        /// </summary>
        string Name { get; }

        /// <summary>
        /// Add a TXT record with the value at the name. Return once the provider accepted the change; Switchboard then
        /// waits for it to be visible in DNS before asking the ACME service to validate.
        /// </summary>
        /// <param name="recordName">Fully qualified record name without the trailing dot, lowercase (for example
        /// <c>_acme-challenge.example.com</c>, or the target of a CNAME at that name).</param>
        /// <param name="value">The TXT value (43 base64url characters).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task CreateTxtRecordAsync(string recordName, string value, CancellationToken token = default);

        /// <summary>
        /// Remove the TXT value at the name, leaving other values there. Called once the challenge is finished, whether
        /// it was validated or not; removing a value that is not there must succeed.
        /// </summary>
        /// <param name="recordName">Record name, as given to <see cref="CreateTxtRecordAsync"/>.</param>
        /// <param name="value">The TXT value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteTxtRecordAsync(string recordName, string value, CancellationToken token = default);
    }
}
