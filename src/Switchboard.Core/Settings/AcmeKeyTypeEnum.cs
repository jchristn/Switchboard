namespace Switchboard.Core.Settings
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Key type for certificates obtained with ACME.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AcmeKeyTypeEnum
    {
        /// <summary>
        /// ECDSA on the P-256 curve: small and fast, supported by every current client.
        /// </summary>
        [EnumMember(Value = "EcdsaP256")]
        EcdsaP256,
        /// <summary>
        /// RSA 2048-bit, for very old clients.
        /// </summary>
        [EnumMember(Value = "Rsa2048")]
        Rsa2048
    }
}
