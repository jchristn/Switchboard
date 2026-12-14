#nullable enable

namespace Switchboard.Core.Dns
{
    using System.Collections.Generic;

    /// <summary>
    /// A parsed DNS response (RFC 1035 section 4).
    /// </summary>
    public class DnsResponse
    {
        #region Public-Members

        /// <summary>
        /// Message ID, matching the query's.
        /// </summary>
        public ushort Id { get; set; } = 0;

        /// <summary>
        /// True when the QR bit marks the message as a response.
        /// </summary>
        public bool IsResponse { get; set; } = false;

        /// <summary>
        /// True when the TC bit is set: the answer did not fit the UDP datagram and must be asked again over TCP.
        /// </summary>
        public bool Truncated { get; set; } = false;

        /// <summary>
        /// Response code: 0 no error, 2 server failure, 3 no such name (NXDOMAIN), 5 refused, and so on.
        /// </summary>
        public int ResponseCode { get; set; } = 0;

        /// <summary>
        /// The question's name, without the trailing dot; null when the message has no question.
        /// </summary>
        public string? QuestionName { get; set; } = null;

        /// <summary>
        /// The question's type; 0 when the message has no question.
        /// </summary>
        public ushort QuestionType { get; set; } = 0;

        /// <summary>
        /// Answer section. Never null.
        /// </summary>
        public List<DnsResourceRecord> Answers { get; set; } = new List<DnsResourceRecord>();

        /// <summary>
        /// Authority section. Never null.
        /// </summary>
        public List<DnsResourceRecord> Authorities { get; set; } = new List<DnsResourceRecord>();

        /// <summary>
        /// Additional section (for SRV answers, often the targets' A and AAAA records). Never null.
        /// </summary>
        public List<DnsResourceRecord> Additionals { get; set; } = new List<DnsResourceRecord>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public DnsResponse()
        {
        }

        #endregion
    }
}
