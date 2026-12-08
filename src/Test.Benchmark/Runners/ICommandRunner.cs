namespace Test.Benchmark.Runners
{
    using System.Threading.Tasks;

    /// <summary>
    /// One harness command.
    /// </summary>
    public interface ICommandRunner
    {
        /// <summary>
        /// Command word. Never null.
        /// </summary>
        string Name { get; }

        /// <summary>
        /// One-line description for usage output. Never null.
        /// </summary>
        string Description { get; }

        /// <summary>
        /// Run the command.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <returns>Exit code (<see cref="ExitCodes"/>).</returns>
        Task<int> RunAsync(BenchmarkContext context);
    }
}
