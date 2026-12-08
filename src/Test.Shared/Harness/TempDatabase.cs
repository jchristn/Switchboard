namespace Test.Shared.Harness
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    using Switchboard.Core.Client;
    using Switchboard.Core.Database;

    /// <summary>
    /// A throwaway database with an initialized schema and a connected <see cref="SwitchboardClient"/>, on the provider
    /// selected by <see cref="TestDatabaseProvider"/>: a unique temporary SQLite file, or a PostgreSQL database created for
    /// the instance. The file is deleted, or the database dropped, on dispose. Suitable for exercising the client and
    /// services directly.
    /// </summary>
    public sealed class TempDatabase
    {
        /// <summary>
        /// Path to the temporary SQLite database file. Empty under the PostgreSQL provider.
        /// </summary>
        public string DbPath
        {
            get { return Lease.FilePath; }
        }

        /// <summary>
        /// The database this instance owns.
        /// </summary>
        public TestDatabaseLease Lease { get; private set; } = null!;

        /// <summary>
        /// True under the PostgreSQL provider.
        /// </summary>
        public bool IsPostgres
        {
            get { return Lease.IsPostgres; }
        }

        /// <summary>
        /// The open database driver.
        /// </summary>
        public IDatabaseDriver Driver { get; private set; } = null!;

        /// <summary>
        /// A client over the open driver.
        /// </summary>
        public SwitchboardClient Client { get; private set; } = null!;

        /// <summary>
        /// Create and initialize a new temporary database.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>An initialized <see cref="TempDatabase"/>.</returns>
        public static async Task<TempDatabase> CreateAsync(CancellationToken token = default)
        {
            TestDatabaseLease lease = await TestDatabaseLease.CreateAsync(null, token).ConfigureAwait(false);
            try
            {
                IDatabaseDriver driver = lease.CreateDriver();
                await driver.OpenAsync(token).ConfigureAwait(false);
                await driver.InitializeSchemaAsync(token).ConfigureAwait(false);

                return new TempDatabase
                {
                    Lease = lease,
                    Driver = driver,
                    Client = new SwitchboardClient(driver)
                };
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Create and open a second driver on the same database (for example after a raw schema change).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Open driver; the caller disposes it.</returns>
        public Task<IDatabaseDriver> OpenDriverAsync(CancellationToken token = default)
        {
            return Lease.OpenDriverAsync(token);
        }

        /// <summary>
        /// Run one SQL statement on a raw connection that bypasses the driver. See <see cref="TestDatabaseLease.ExecuteRawAsync"/>.
        /// </summary>
        /// <param name="sql">SQL valid on the provider.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows affected.</returns>
        public Task<int> ExecuteRawAsync(string sql, CancellationToken token = default)
        {
            return Lease.ExecuteRawAsync(sql, token);
        }

        /// <summary>
        /// Run one SQL query on a raw connection and return the first value as a number. See <see cref="TestDatabaseLease.ScalarRawAsync"/>.
        /// </summary>
        /// <param name="sql">SQL valid on the provider.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value; 0 for no row or NULL.</returns>
        public Task<long> ScalarRawAsync(string sql, CancellationToken token = default)
        {
            return Lease.ScalarRawAsync(sql, token);
        }

        /// <summary>
        /// Count how many of the named columns exist on a table. See <see cref="TestDatabaseLease.CountColumnsAsync"/>.
        /// </summary>
        /// <param name="table">Table name.</param>
        /// <param name="columns">Column names.</param>
        /// <returns>Number of the columns present.</returns>
        public Task<long> CountColumnsAsync(string table, params string[] columns)
        {
            return Lease.CountColumnsAsync(table, columns);
        }

        /// <summary>
        /// Dispose the client and driver and delete the database file or drop the database.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task DisposeAsync()
        {
            try
            {
                Client?.Dispose();
            }
            catch (Exception)
            {
                // ignore
            }

            try
            {
                if (Driver != null) await Driver.CloseAsync().ConfigureAwait(false);
                Driver?.Dispose();
            }
            catch (Exception)
            {
                // ignore
            }

            Lease?.Dispose();
        }
    }
}
