#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.Threading;

    /// <summary>
    /// One Redis server in Docker owned by a single test (unlike the shared <see cref="CacheStoreFixture"/>), so the test
    /// can stop it. Uses the fixture's pinned image, Docker helper, and skip rule (<see cref="CacheStoreFixture.SkipReason"/>).
    /// Removed on <see cref="Dispose"/> and at process exit.
    /// </summary>
    public sealed class RedisContainer : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Host port Redis is published on (127.0.0.1).
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Endpoint, <c>127.0.0.1:port</c>.
        /// </summary>
        public string Endpoint => "127.0.0.1:" + Port;

        #endregion

        #region Private-Members

        private readonly string _Name;
        private int _Removed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start a Redis container and wait until it answers PING.
        /// </summary>
        /// <param name="role">Short name used in the container name.</param>
        /// <exception cref="InvalidOperationException">Thrown when Docker is unavailable or Redis does not start.</exception>
        public RedisContainer(string role)
        {
            if (CacheStoreFixture.SkipReason != null) throw new InvalidOperationException(CacheStoreFixture.SkipReason);
            Port = TestPorts.Next();
            _Name = "sbtcph-" + role + "-" + Guid.NewGuid().ToString("N").Substring(0, 10);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
            try
            {
                CacheStoreFixture.Docker("run -d --rm --name " + _Name + " -p 127.0.0.1:" + Port + ":6379 " + CacheStoreFixture.RedisImage, 300000);
                CacheStoreFixture.WaitFor(() => CacheStoreFixture.Ping(Endpoint), "Redis " + role);
            }
            catch
            {
                Stop();
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop and remove the container; its connections close. Safe to call more than once.
        /// </summary>
        public void Stop()
        {
            if (Interlocked.Exchange(ref _Removed, 1) != 0) return;
            CacheStoreFixture.Docker("rm -f " + _Name, 60000, false);
        }

        /// <summary>
        /// Stop and remove the container.
        /// </summary>
        public void Dispose()
        {
            Stop();
        }

        #endregion
    }
}
