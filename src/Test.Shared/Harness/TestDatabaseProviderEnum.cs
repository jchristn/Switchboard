namespace Test.Shared.Harness
{
    /// <summary>
    /// The database the shared suites run against. Selected with <c>--provider</c> on Test.Automated, or with the
    /// <c>SWITCHBOARD_TEST_PROVIDER</c> environment variable for the other runners.
    /// </summary>
    public enum TestDatabaseProviderEnum
    {
        /// <summary>
        /// A temporary SQLite file per test (the default).
        /// </summary>
        Sqlite,

        /// <summary>
        /// A temporary PostgreSQL database per test, created on the server named by <c>SWITCHBOARD_TEST_POSTGRES</c>.
        /// </summary>
        Postgresql
    }
}
