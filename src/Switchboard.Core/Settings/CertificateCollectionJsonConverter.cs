#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Security.Cryptography.X509Certificates;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Writes a certificate collection (such as <c>Webserver.Ssl.SslCertificateChain</c>, which holds the intermediates
    /// sent after the leaf) as null and ignores one when reading. Like <see cref="CertificateJsonConverter"/>: the chain
    /// comes from the PFX file or from ACME, never from settings JSON, and serializing the collection itself fails.
    /// </summary>
    public sealed class CertificateCollectionJsonConverter : JsonConverter<X509Certificate2Collection>
    {
        /// <inheritdoc />
        public override X509Certificate2Collection? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            reader.Skip();
            return null;
        }

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, X509Certificate2Collection value, JsonSerializerOptions options)
        {
            writer.WriteNullValue();
        }
    }
}
