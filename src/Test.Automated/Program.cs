namespace Test.Automated
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;

    using Test.Shared;
    using Touchstone.Cli;
    using Touchstone.Core;

    /// <summary>
    /// Console entry point that executes all shared Switchboard test suites through the
    /// Touchstone console runner. Accepts every Touchstone console option (for example
    /// <c>--results &lt;path&gt;</c>, <c>--html &lt;path&gt;</c>, <c>--suite &lt;id&gt;</c>), plus
    /// <c>--unit</c> to run only the network-free suites.
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// Program entry point.
        /// </summary>
        /// <param name="args">Command line arguments. Use <c>--unit</c> for network-free suites only;
        /// all other arguments are passed to the Touchstone console runner.</param>
        /// <returns>Exit code: 0 success, 1 failures, 2 canceled, 3 invalid arguments.</returns>
        public static async Task<int> Main(string[] args)
        {
            bool unitOnly = args.Contains("--unit");
            string[] runnerArgs = args.Where(a => a != "--unit").ToArray();

            IReadOnlyList<TestSuiteDescriptor> suites = unitOnly ? SwitchboardSuites.UnitOnly : SwitchboardSuites.All;
            return await ConsoleRunner.RunMainAsync(suites, runnerArgs).ConfigureAwait(false);
        }
    }
}
