namespace Switchboard.Core
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Result ordering for an enumeration. Every ordering breaks ties on the record's primary key, so paging
    /// never skips or repeats a record. Serialized as a string; parsing is case-insensitive.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum EnumerationOrderEnum
    {
        /// <summary>
        /// Oldest first, by creation timestamp (request timestamp for history; primary key for tables without a
        /// creation timestamp).
        /// </summary>
        [EnumMember(Value = "CreatedAscending")]
        CreatedAscending,
        /// <summary>
        /// Newest first, by creation timestamp (request timestamp for history; primary key for tables without a
        /// creation timestamp). This is the default.
        /// </summary>
        [EnumMember(Value = "CreatedDescending")]
        CreatedDescending,
        /// <summary>
        /// By the resource's name field, ascending.
        /// </summary>
        [EnumMember(Value = "NameAscending")]
        NameAscending,
        /// <summary>
        /// By the resource's name field, descending.
        /// </summary>
        [EnumMember(Value = "NameDescending")]
        NameDescending
    }
}
