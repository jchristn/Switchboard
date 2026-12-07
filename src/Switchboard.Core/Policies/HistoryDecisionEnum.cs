#nullable enable

namespace Switchboard.Core.Policies
{
    using System.Runtime.Serialization;

    /// <summary>
    /// What the <see cref="HistoryPolicy"/> decides for one request.
    /// </summary>
    public enum HistoryDecisionEnum
    {
        /// <summary>
        /// Record the request.
        /// </summary>
        [EnumMember(Value = "Record")]
        Record,

        /// <summary>
        /// Not recorded: the request fell outside the sample.
        /// </summary>
        [EnumMember(Value = "SampledOut")]
        SampledOut,

        /// <summary>
        /// Not recorded: history is disabled for the endpoint.
        /// </summary>
        [EnumMember(Value = "Disabled")]
        Disabled
    }
}
