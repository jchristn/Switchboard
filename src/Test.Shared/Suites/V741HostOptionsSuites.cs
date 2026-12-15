#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Reflection;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// 7.4.1: the daemon keeps every <see cref="SwitchboardHostOptions"/> value the host set. The on-demand TLS callback was
    /// left out of the copy its constructor takes, so it was never called (see also V74Int_Certificates HostGateOnly).
    /// </summary>
    public static class V741HostOptionsSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites (a daemon is constructed on a test database; nothing listens).
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { Suite() };

        #endregion

        #region Private-Members

        private const string SuiteId = "V741Int_HostOptions";

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor Suite()
        {
            return new TestSuiteDescriptor(SuiteId, "7.4.1 host options reach the daemon", new List<TestCaseDescriptor>
            {
                PolicyTestKit.AsyncCase(SuiteId, "EveryOptionIsKept", "Every SwitchboardHostOptions property set by the host is kept by the daemon, whatever is added later; later changes to the instance are not", async () =>
                {
                    SwitchboardHostOptions defaults = new SwitchboardHostOptions();
                    SwitchboardHostOptions options = new SwitchboardHostOptions();
                    PropertyInfo[] properties = typeof(SwitchboardHostOptions).GetProperties(BindingFlags.Instance | BindingFlags.Public);
                    Dictionary<string, object?> expected = new Dictionary<string, object?>();
                    foreach (PropertyInfo property in properties)
                    {
                        property.SetValue(options, OtherValue(property, property.GetValue(defaults)));
                        expected[property.Name] = property.GetValue(options);
                        Check.False(Equals(expected[property.Name], property.GetValue(defaults)), property.Name + " is set to something other than its default");
                    }

                    string path = Path.Combine(Path.GetTempPath(), "switchboard_hostoptions_" + Guid.NewGuid().ToString("N") + ".db");
                    using (TestDatabaseLease database = await TestDatabaseLease.CreateAsync(path).ConfigureAwait(false))
                    {
                        SwitchboardSettings settings = new SwitchboardSettings();
                        settings.Logging.ConsoleLogging = false;
                        settings.Management.Enable = false;
                        database.ApplyTo(settings.Database);
                        using (SwitchboardDaemon daemon = new SwitchboardDaemon(settings, options))
                        {
                            foreach (PropertyInfo property in properties) property.SetValue(options, property.GetValue(defaults));
                            object kept = typeof(SwitchboardDaemon).GetField("_Options", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(daemon)!;
                            foreach (PropertyInfo property in properties)
                                Check.True(Equals(expected[property.Name], property.GetValue(kept)), property.Name + " is kept by the daemon");
                        }
                    }
                })
            });
        }

        // A value other than the default, for any type an option has today. A new type fails here, so the test is extended.
        private static object OtherValue(PropertyInfo property, object? current)
        {
            if (property.PropertyType == typeof(bool)) return !(bool)current!;
            if (property.PropertyType == typeof(int)) return (int)current! + 1;
            if (property.PropertyType == typeof(string)) return Path.Combine(Path.GetTempPath(), "switchboard-no-such-file-" + Guid.NewGuid().ToString("N") + ".json");
            if (property.PropertyType == typeof(Func<string, CancellationToken, Task<bool>>)) return new Func<string, CancellationToken, Task<bool>>((name, token) => Task.FromResult(false));
            if (property.PropertyType.IsInterface) return UnusedProxy.Create(property.PropertyType);
            throw new InvalidOperationException("Add a test value for " + property.Name + " (" + property.PropertyType.Name + ")");
        }

        #endregion
    }
}
