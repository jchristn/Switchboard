#nullable enable

namespace Switchboard.Core.SharedState
{
    using System;

    /// <summary>
    /// A shared state store could not complete an operation: the server could not be reached, the command timed out,
    /// or the server refused it. The message names the store and the operation, never the key or the value.
    /// </summary>
    public sealed class SharedStateStoreException : Exception
    {
        #region Public-Members

        /// <summary>
        /// Name of the store that failed (<c>memory</c>, <c>redis</c>, <c>pepperx</c>). Never null.
        /// </summary>
        public string Store { get; }

        /// <summary>
        /// The operation that failed (<c>get</c>, <c>set</c>, <c>setnx</c>, <c>incr</c>, <c>del</c>, <c>ping</c>). Never null.
        /// </summary>
        public string Operation { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store name. Null is treated as empty.</param>
        /// <param name="operation">Operation name. Null is treated as empty.</param>
        /// <param name="message">What failed.</param>
        /// <param name="inner">Underlying exception; may be null.</param>
        public SharedStateStoreException(string store, string operation, string message, Exception? inner = null)
            : base(message, inner)
        {
            Store = store ?? "";
            Operation = operation ?? "";
        }

        #endregion
    }
}
