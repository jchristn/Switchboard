#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using Switchboard.Core.Tcp;

    /// <summary>
    /// A TCP session handler factory that fails: it throws, or returns null. For fail-closed tests (D4). Thread safe.
    /// </summary>
    public sealed class FailingTcpSessionHandlerFactory : ITcpSessionHandlerFactory
    {
        private readonly bool _Throw;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="throwException">True to throw from <see cref="Create"/>, false to return null.</param>
        public FailingTcpSessionHandlerFactory(bool throwException)
        {
            _Throw = throwException;
        }

        /// <summary>
        /// Fail.
        /// </summary>
        /// <param name="context">Connection.</param>
        /// <returns>Null when not throwing.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the factory was made to throw.</exception>
        public ITcpSessionHandler Create(TcpSessionContext context)
        {
            if (_Throw) throw new InvalidOperationException("factory failed on purpose");
            return null!;
        }
    }
}
