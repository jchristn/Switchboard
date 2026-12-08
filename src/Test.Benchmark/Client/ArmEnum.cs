namespace Test.Benchmark.Client
{
    /// <summary>
    /// The configuration a measurement runs in.
    /// </summary>
    public enum ArmEnum
    {
        /// <summary>
        /// Through Switchboard: client to listener to stub origin.
        /// </summary>
        Switchboard,

        /// <summary>
        /// Reference arm: client straight to the stub origin the route would reach, with no proxy. The difference
        /// between the arms is Switchboard's own cost.
        /// </summary>
        Direct
    }
}
