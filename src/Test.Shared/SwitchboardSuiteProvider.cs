namespace Test.Shared
{
    using System.Collections.Generic;

    using Touchstone.Core;

    /// <summary>
    /// Suite provider for framework adapters (xUnit) that rebuild test rows in the process that
    /// runs them and therefore need a type with a parameterless constructor.
    /// </summary>
    public sealed class SwitchboardSuiteProvider : ITestSuiteProvider
    {
        /// <summary>
        /// All Switchboard suites.
        /// </summary>
        public IReadOnlyList<TestSuiteDescriptor> Suites
        {
            get { return SwitchboardSuites.All; }
        }
    }
}
