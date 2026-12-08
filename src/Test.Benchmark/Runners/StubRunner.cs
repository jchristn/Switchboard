namespace Test.Benchmark.Runners
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Benchmark.Stub;
    using Test.Benchmark.Sut;

    /// <summary>
    /// <c>stub</c>: run the stub origins alone until Ctrl+C, for manual testing against a Switchboard started by hand.
    /// </summary>
    public class StubRunner : ICommandRunner
    {
        #region Public-Members

        /// <inheritdoc />
        public string Name
        {
            get { return "stub"; }
        }

        /// <inheritdoc />
        public string Description
        {
            get { return "Run the stub origins on their own until Ctrl+C."; }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<int> RunAsync(BenchmarkContext context)
        {
            StackOptions options = StackOptions.FromArguments(context);
            if (!RunnerSupport.UsageOk(context)) return ExitCodes.Usage;

            BenchStack stack = new BenchStack(options);
            await using (stack.ConfigureAwait(false))
            {
                await stack.Stubs.StartAsync(context.Token).ConfigureAwait(false);
                foreach (IStubOrigin stub in stack.Stubs.Stubs)
                    Console.WriteLine(stub.Id.PadRight(12) + " group " + stub.GroupId.PadRight(8) + (stub is TcpStubOrigin ? " tcp://127.0.0.1:" : " http://127.0.0.1:") + stub.Port);
                Console.WriteLine("Stubs running. Ctrl+C to stop.");
                try
                {
                    await Task.Delay(Timeout.Infinite, context.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
            return ExitCodes.Success;
        }

        #endregion
    }
}
