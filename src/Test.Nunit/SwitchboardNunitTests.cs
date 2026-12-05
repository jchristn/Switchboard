namespace Test.Nunit
{
    using System.Collections.Generic;
    using System.Threading.Tasks;

    using NUnit.Framework;
    using Test.Shared;
    using Touchstone.Core;
    using Touchstone.NunitAdapter;

    /// <summary>
    /// Data-driven NUnit host: each descriptor becomes a separate test case via TestCaseSource.
    /// </summary>
    [TestFixture]
    public sealed class SwitchboardNunitTests
    {
        private static IEnumerable<TestCaseData> TestCases()
        {
            return TouchstoneNunitCases.From(SwitchboardSuites.All);
        }

        /// <summary>
        /// Execute a single descriptor.
        /// </summary>
        /// <param name="testCase">Test case to run.</param>
        /// <returns>Task.</returns>
        [Test]
        [TestCaseSource(nameof(TestCases))]
        public Task RunTest(TestCaseDescriptor testCase)
        {
            return TouchstoneNunit.ExecuteAsync(testCase, null, null, TestContext.CurrentContext.CancellationToken);
        }
    }
}
