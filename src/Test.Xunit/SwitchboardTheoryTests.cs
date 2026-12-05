namespace Test.Xunit
{
    using System.Threading.Tasks;

    using Test.Shared;
    using Touchstone.Xunit2Adapter;
    using global::Xunit;
    using global::Xunit.Abstractions;

    /// <summary>
    /// Theory-style host: each descriptor becomes a separate theory row for per-test visibility
    /// in the IDE Test Explorer.
    /// </summary>
    public sealed class SwitchboardTheoryTests
    {
        private readonly ITestOutputHelper _Output;

        /// <summary>
        /// Initialize with the xUnit output helper.
        /// </summary>
        /// <param name="output">Test output helper.</param>
        public SwitchboardTheoryTests(ITestOutputHelper output)
        {
            _Output = output;
        }

        /// <summary>
        /// Provides every descriptor as theory data.
        /// </summary>
        /// <returns>Theory data rows.</returns>
        public static TheoryData<TouchstoneXunit2Case> TestCases()
        {
            return TouchstoneXunit2Cases.From<SwitchboardSuiteProvider>();
        }

        /// <summary>
        /// Execute a single descriptor.
        /// </summary>
        /// <param name="testCase">Test case to run.</param>
        /// <returns>Task.</returns>
        [Theory]
        [MemberData(nameof(TestCases))]
        public Task RunTest(TouchstoneXunit2Case testCase)
        {
            return TouchstoneXunit2.ExecuteAsync(testCase, _Output);
        }
    }
}
