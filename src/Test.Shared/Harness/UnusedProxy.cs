#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Reflection;

    /// <summary>
    /// A stand-in for any interface, for tests that only check which instance is kept. Every call on it throws.
    /// </summary>
    public class UnusedProxy : DispatchProxy
    {
        /// <summary>
        /// Create a stand-in.
        /// </summary>
        /// <param name="type">Interface type. Cannot be null.</param>
        /// <returns>An object that implements the interface.</returns>
        public static object Create(Type type)
        {
            ArgumentNullException.ThrowIfNull(type);
            return DispatchProxy.Create(type, typeof(UnusedProxy));
        }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            throw new NotSupportedException("A stand-in was called: " + targetMethod?.Name);
        }
    }
}
