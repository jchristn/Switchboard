namespace Test.Benchmark
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Runners;
    using Test.Benchmark.Sut;

    /// <summary>
    /// Entry point: command dispatch and exit codes.
    /// </summary>
    public static class Program
    {
        #region Private-Members

        private static readonly List<ICommandRunner> _Runners = new List<ICommandRunner>
        {
            new RoutingRunner(),
            new LoadRunner(),
            new ConnectRunner(),
            new FailoverRunner(),
            new DrainRunner(),
            new CompareRunner(),
            new GateRunner(),
            new StubRunner()
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run a command.
        /// </summary>
        /// <param name="args">Command word, then <c>--name value</c> options.</param>
        /// <returns>Exit code (<see cref="ExitCodes"/>).</returns>
        public static async Task<int> Main(string[] args)
        {
            BenchmarkArguments arguments = new BenchmarkArguments(args);
            ICommandRunner? runner = _Runners.FirstOrDefault(r => r.Name == arguments.Command);
            if (runner == null)
            {
                if (arguments.Command.Length > 0 && arguments.Command != "help") Console.Error.WriteLine("Unknown command '" + arguments.Command + "'.");
                PrintUsage();
                return arguments.Command == "help" ? ExitCodes.Success : ExitCodes.Usage;
            }

            using (HostSuspendMonitor host = new HostSuspendMonitor())
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                host.Start();
                ConsoleCancelEventHandler onCancel = (object? sender, ConsoleCancelEventArgs e) =>
                {
                    e.Cancel = true;
                    cts.Cancel();
                };
                Console.CancelKeyPress += onCancel;
                try
                {
                    BenchmarkContext context = new BenchmarkContext(arguments, cts.Token, host);
                    return await runner.RunAsync(context).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    Console.Error.WriteLine("Cancelled.");
                    return ExitCodes.Cancelled;
                }
                catch (DirectoryNotFoundException e)
                {
                    Console.Error.WriteLine(e.Message);
                    return ExitCodes.Usage;
                }
                catch (FileNotFoundException e)
                {
                    Console.Error.WriteLine(e.Message);
                    return ExitCodes.Failure;
                }
                finally
                {
                    Console.CancelKeyPress -= onCancel;
                }
            }
        }

        #endregion

        #region Private-Methods

        private static void PrintUsage()
        {
            Console.WriteLine("Switchboard.Benchmark <command> [--option value] [--flag]");
            Console.WriteLine();
            Console.WriteLine("Commands:");
            foreach (ICommandRunner r in _Runners) Console.WriteLine("  " + r.Name.PadRight(10) + r.Description);
            Console.WriteLine();
            Console.WriteLine("See benchmarks/README.md for every option. Exit codes: 0 success, 1 failure or regression, 2 usage, 3 incomplete run, 130 cancelled.");
        }

        #endregion
    }
}
