#nullable enable

namespace Switchboard.Core.Models
{
    using System;

    /// <summary>
    /// A piece of ACME state kept in the database so every instance sharing it, and a replaced container, sees the
    /// same account, certificate, and pending challenges. <see cref="Id"/> names the piece (for example
    /// <c>certificate</c>); <see cref="Value"/> is its JSON, with secrets inside encrypted.
    /// </summary>
    public class AcmeRecord
    {
        #region Public-Members

        /// <summary>
        /// Identifier: <c>account:{hash of the directory URL}</c>, <c>certificate</c>, or <c>challenge:{token}</c>.
        /// </summary>
        public string Id
        {
            get => _Id;
            set
            {
                if (String.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(Id));
                _Id = value;
            }
        }

        /// <summary>
        /// JSON value.
        /// </summary>
        public string Value
        {
            get => _Value;
            set => _Value = value ?? "";
        }

        /// <summary>
        /// When the record was last written (UTC).
        /// </summary>
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Private-Members

        private string _Id = "unnamed";
        private string _Value = "";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AcmeRecord()
        {
        }

        /// <summary>
        /// Instantiate with an identifier and value.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="value">JSON value.</param>
        public AcmeRecord(string id, string value)
        {
            Id = id;
            Value = value;
        }

        #endregion
    }
}
