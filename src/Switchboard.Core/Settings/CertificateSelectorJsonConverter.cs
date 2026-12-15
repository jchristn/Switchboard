#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Net.Security;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core.Settings;

    /// <summary>
    /// Writes the per-handshake certificate selector (<c>Ssl.CertificateSelector</c>, which Switchboard installs on TLS
    /// listeners for per-name certificates, 7.4.0) as null and ignores one when reading. Like
    /// <see cref="CertificateJsonConverter"/>: a delegate is runtime state, never settings, and serializing it fails.
    /// </summary>
    public sealed class CertificateSelectorJsonConverter : JsonConverter<Func<SslCertificateSelectionContext, CancellationToken, ValueTask<SslStreamCertificateContext>>>
    {
        /// <inheritdoc />
        public override Func<SslCertificateSelectionContext, CancellationToken, ValueTask<SslStreamCertificateContext>>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            reader.Skip();
            return null;
        }

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, Func<SslCertificateSelectionContext, CancellationToken, ValueTask<SslStreamCertificateContext>> value, JsonSerializerOptions options)
        {
            writer.WriteNullValue();
        }
    }
}
