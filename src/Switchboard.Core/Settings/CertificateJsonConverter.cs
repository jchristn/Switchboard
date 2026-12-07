#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Security.Cryptography.X509Certificates;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Writes a certificate object (such as <c>Webserver.Ssl.SslCertificate</c>, which holds the loaded or ACME-issued
    /// certificate) as null and ignores one when reading. Certificates are configured by file
    /// (<c>PfxCertificateFile</c>) or issued with ACME, never carried in settings JSON, and serializing the object
    /// itself fails.
    /// </summary>
    public sealed class CertificateJsonConverter : JsonConverter<X509Certificate2>
    {
        /// <inheritdoc />
        public override X509Certificate2? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            reader.Skip();
            return null;
        }

        /// <inheritdoc />
        public override void Write(Utf8JsonWriter writer, X509Certificate2 value, JsonSerializerOptions options)
        {
            writer.WriteNullValue();
        }
    }
}
