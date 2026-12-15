namespace Test.BenchmarkHost
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Runtime.Loader;
    using System.Threading;
    using System.Threading.Tasks;
    using SerializationHelper;
    using Switchboard.Core;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Entry point of <c>Switchboard.BenchmarkHost</c>: Switchboard embedded the way an application embeds it, with the
    /// hooks of one benchmark arm assigned in code. Arguments: <c>--settings=&lt;path&gt;</c> (the <c>sb.json</c> the
    /// harness wrote) and <c>--hooks=&lt;arm&gt;</c> (see <see cref="HookArms"/>). The daemon is built with
    /// <see cref="SwitchboardHostOptions.AutoStart"/> false, the callbacks are assigned, then <see cref="SwitchboardDaemon.StartAsync"/>
    /// opens the listeners, so the first request already sees the hooks. Everything else (seeding, the settings file,
    /// logging) is as in <c>Switchboard.Server</c>. Exit codes: 0 after a clean stop, 1 when the daemon cannot start,
    /// 2 on bad arguments.
    /// </summary>
    public static class BenchmarkHostProgram
    {
        #region Public-Methods

        /// <summary>
        /// Run until SIGTERM, Ctrl+C, or the process is killed.
        /// </summary>
        /// <param name="args">Command line arguments.</param>
        /// <returns>Exit code.</returns>
        public static async Task<int> Main(string[] args)
        {
            string? settingsPath = null;
            string arm = HookArms.None;
            foreach (string arg in args ?? Array.Empty<string>())
            {
                if (arg.StartsWith("--settings=", StringComparison.Ordinal)) settingsPath = arg.Substring(11);
                else if (arg.StartsWith("--hooks=", StringComparison.Ordinal)) arm = arg.Substring(8);
                else
                {
                    Console.Error.WriteLine("Unknown argument '" + arg + "'. Usage: Switchboard.BenchmarkHost --settings=<sb.json> --hooks=<" + String.Join("|", HookArms.All) + ">");
                    return 2;
                }
            }
            if (settingsPath == null || !File.Exists(settingsPath))
            {
                Console.Error.WriteLine("Settings file not found: " + (settingsPath ?? "(none; pass --settings=<path>)"));
                return 2;
            }

            SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
            if (!HookArms.Apply(arm, callbacks))
            {
                Console.Error.WriteLine("Unknown hooks arm '" + arm + "'. Expected one of: " + String.Join(", ", HookArms.All) + ".");
                return 2;
            }

            Constants.SettingsFile = settingsPath;
            SwitchboardSettings settings = LoadSettings(settingsPath);
            Console.WriteLine("Switchboard benchmark host v" + Constants.SoftwareVersion + ", hooks arm " + arm + ", settings " + settingsPath);

            SwitchboardDaemon daemon;
            try
            {
                daemon = new SwitchboardDaemon(settings, new SwitchboardHostOptions { AutoStart = false });
            }
            catch (ListenerConfigurationException e)
            {
                Console.Error.WriteLine("Switchboard could not start: " + e.Message);
                return 1;
            }

            using (daemon)
            {
                daemon.Callbacks = callbacks;
                await daemon.StartAsync(CancellationToken.None).ConfigureAwait(false);
                Console.WriteLine("Started with hooks arm " + arm + ".");

                using (EventWaitHandle stop = new EventWaitHandle(false, EventResetMode.AutoReset))
                {
                    AssemblyLoadContext.Default.Unloading += (ctx) => stop.Set();
                    Console.CancelKeyPress += (sender, e) =>
                    {
                        e.Cancel = true;
                        stop.Set();
                    };

                    List<PosixSignalRegistration> signals = new List<PosixSignalRegistration>();
                    try
                    {
                        signals.Add(PosixSignalRegistration.Create(PosixSignal.SIGTERM, (context) =>
                        {
                            context.Cancel = true;
                            stop.Set();
                        }));
                    }
                    catch (PlatformNotSupportedException)
                    {
                    }

                    stop.WaitOne();
                    await daemon.StopAsync(CancellationToken.None).ConfigureAwait(false);
                    foreach (PosixSignalRegistration registration in signals) registration.Dispose();
                }
            }
            return 0;
        }

        #endregion

        #region Private-Methods

        private static SwitchboardSettings LoadSettings(string path)
        {
            Serializer serializer = new Serializer();
            serializer.DefaultOptions.Converters.Add(new CertificateJsonConverter());
            serializer.DefaultOptions.Converters.Add(new CertificateCollectionJsonConverter());
            serializer.DefaultOptions.Converters.Add(new CertificateSelectorJsonConverter());
            return serializer.DeserializeJson<SwitchboardSettings>(File.ReadAllText(path));
        }

        #endregion
    }
}
