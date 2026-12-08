namespace Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;

    using Test.Shared;
    using Test.Shared.Harness;
    using Touchstone.Cli;
    using Touchstone.Core;

    /// <summary>
    /// Console entry point that executes all shared Switchboard test suites through the
    /// Touchstone console runner. Accepts every Touchstone console option (for example
    /// <c>--results &lt;path&gt;</c>, <c>--html &lt;path&gt;</c>, <c>--suite &lt;id&gt;</c>), plus
    /// <c>--unit</c> to run only the network-free suites and <c>--provider sqlite|postgresql</c> to
    /// choose the database the suites run against.
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// Program entry point.
        /// </summary>
        /// <param name="args">Command line arguments. Use <c>--unit</c> for network-free suites only and
        /// <c>--provider sqlite|postgresql</c> for the database provider (default sqlite; postgresql needs the
        /// <c>SWITCHBOARD_TEST_POSTGRES</c> environment variable). All other arguments are passed to the
        /// Touchstone console runner.</param>
        /// <returns>Exit code: 0 success, 1 failures, 2 canceled, 3 invalid arguments.</returns>
        public static async Task<int> Main(string[] args)
        {
            bool unitOnly = false;
            string? providerName = null;
            List<string> runnerArgs = new List<string>();

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--unit")
                {
                    unitOnly = true;
                }
                else if (args[i] == "--provider")
                {
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("--provider needs a value: sqlite or postgresql.");
                        return ConsoleRunner.ExitInvalidArguments;
                    }
                    providerName = args[++i];
                }
                else
                {
                    runnerArgs.Add(args[i]);
                }
            }

            if (providerName != null)
            {
                if (!TestDatabaseProvider.TryParse(providerName, out TestDatabaseProviderEnum provider))
                {
                    Console.Error.WriteLine("Unknown --provider '" + providerName + "'; use sqlite or postgresql.");
                    return ConsoleRunner.ExitInvalidArguments;
                }
                TestDatabaseProvider.Configure(provider);
            }

            try
            {
                string? problem = await TestDatabaseProvider.CheckAsync().ConfigureAwait(false);
                if (problem != null)
                {
                    Console.Error.WriteLine(problem);
                    return ConsoleRunner.ExitInvalidArguments;
                }
            }
            catch (InvalidOperationException e)
            {
                Console.Error.WriteLine(e.Message);
                return ConsoleRunner.ExitInvalidArguments;
            }

            Console.WriteLine("Database provider: " + TestDatabaseProvider.Name);

            IReadOnlyList<TestSuiteDescriptor> suites = unitOnly ? SwitchboardSuites.UnitOnly : SwitchboardSuites.All;
            return await ConsoleRunner.RunMainAsync(suites, runnerArgs.ToArray()).ConfigureAwait(false);
        }
    }
}
