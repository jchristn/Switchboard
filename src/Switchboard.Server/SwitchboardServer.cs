namespace Switchboard.Server
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Reflection;
    using System.Runtime.InteropServices;
    using System.Runtime.Loader;
    using System.Threading;
    using System.Threading.Tasks;
    using SerializationHelper;
    using Switchboard.Core;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Switchboard server.
    /// </summary>
    public static class SwitchboardServer
    {
#pragma warning disable CS1998 // Async method lacks 'await' operators and will run synchronously

        #region Public-Members

        #endregion

        #region Private-Members

        private static string _SoftwareVersion = "v" + Constants.SoftwareVersion;
        private static SwitchboardSettings _Settings = null;
        private static SwitchboardDaemon _Switchboard = null;
        private static Serializer _Serializer = CreateSerializer();

        #endregion

        #region Entrypoint

        /// <summary>
        /// Entry point.
        /// </summary>
        /// <param name="args">Command line arguments.</param>
        /// <returns>Task.</returns>
        public static async Task Main(string[] args)
        {
            Welcome();
            ParseArguments(args);
            InitializeSettings();

            // An invalid listener or management configuration stops startup. Report it on one line and exit with a
            // non-zero code instead of an unhandled exception and stack trace.
            SwitchboardDaemon daemon;
            try
            {
                daemon = new SwitchboardDaemon(_Settings);
            }
            catch (ListenerConfigurationException e)
            {
                Console.Error.WriteLine("Switchboard could not start: " + e.Message);
                Environment.ExitCode = 1;
                return;
            }

            using (_Switchboard = daemon)
            {
                EventWaitHandle waitHandle = new EventWaitHandle(false, EventResetMode.AutoReset);
                AssemblyLoadContext.Default.Unloading += (ctx) => waitHandle.Set();
                Console.CancelKeyPress += (sender, eventArgs) =>
                {
                    waitHandle.Set();
                    eventArgs.Cancel = true;
                };

                // SIGTERM (docker stop, Kubernetes, systemd) would end the process as soon as the handlers return.
                // Cancel the default action so Main can drain first: readiness reports not ready, the listeners keep
                // serving for Shutdown.ReadinessGraceMs, then requests in flight get Shutdown.DrainTimeoutMs.
                List<PosixSignalRegistration> signals = new List<PosixSignalRegistration>();
                foreach (PosixSignal signal in new[] { PosixSignal.SIGTERM })
                {
                    try
                    {
                        signals.Add(PosixSignalRegistration.Create(signal, (context) =>
                        {
                            context.Cancel = true;
                            waitHandle.Set();
                        }));
                    }
                    catch (PlatformNotSupportedException)
                    {
                    }
                }

                bool waitHandleSignal = false;
                do
                {
                    waitHandleSignal = waitHandle.WaitOne(1000);
                }
                while (!waitHandleSignal);

                await _Switchboard.StopAsync(CancellationToken.None).ConfigureAwait(false);
                foreach (PosixSignalRegistration registration in signals) registration.Dispose();
            }
        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        private static void Welcome()
        {
            Console.WriteLine("");
            Console.WriteLine(Constants.Logo);
            Console.WriteLine("");
            Console.WriteLine("Switchboard Server " + _SoftwareVersion);
            Console.WriteLine("");
        }

        private static void ParseArguments(string[] args)
        {
            if (args != null && args.Length > 0)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i].StartsWith("--settings="))
                    {
                        Constants.SettingsFile = args[i].Substring(11);
                    }
                }
            }
        }

        private static Serializer CreateSerializer()
        {
            Serializer serializer = new Serializer();
            serializer.DefaultOptions.Converters.Add(new Switchboard.Core.Settings.CertificateJsonConverter());
            serializer.DefaultOptions.Converters.Add(new Switchboard.Core.Settings.CertificateCollectionJsonConverter());
            return serializer;
        }

        private static void InitializeSettings()
        {
            if (!File.Exists(Constants.SettingsFile))
            {
                Console.WriteLine("Settings file " + Constants.SettingsFile + " does not exist, creating");
                _Settings = new SwitchboardSettings();

                // Gateway traffic on port 8000, the management API and dashboard backend on port 9000.
                _Settings.Listeners.Http.Add(new Switchboard.Core.Settings.HttpListenerSettings("default", "localhost", 8000));
                _Settings.Management.Hostname = "localhost";
                _Settings.Management.Port = 9000;

                _Settings.Database.Type = Core.Database.DatabaseTypeEnum.Sqlite;
                _Settings.Database.Filename = "sb.db";

                File.WriteAllText(Constants.SettingsFile, _Serializer.SerializeJson(_Settings, true));
                Console.WriteLine("Created default settings file " + Constants.SettingsFile);
            }
            else
            {
                Console.WriteLine("Loading from settings file " + Constants.SettingsFile);
                string json = File.ReadAllText(Constants.SettingsFile);
                string unsupported = UnsupportedDatabaseType(json);
                if (unsupported != null)
                {
                    Console.Error.WriteLine("Database type '" + unsupported + "' in " + Constants.SettingsFile + " is no longer supported. "
                        + "Switchboard supports Sqlite and Postgres; MySQL and SQL Server were removed in v6.0.0.");
                    Environment.Exit(1);
                }
                _Settings = _Serializer.DeserializeJson<SwitchboardSettings>(json);
            }
        }

        /// <summary>
        /// Return the configured database type when it names a removed provider (Mysql or SqlServer, by name or by
        /// their old numeric values 1 and 3), so startup can explain the problem instead of failing to deserialize.
        /// </summary>
        /// <param name="json">Settings file contents.</param>
        /// <returns>The unsupported type as written, or null when the type is supported or absent.</returns>
        private static string UnsupportedDatabaseType(string json)
        {
            try
            {
                System.Text.Json.Nodes.JsonNode type = System.Text.Json.Nodes.JsonNode.Parse(json)?["Database"]?["Type"];
                if (type == null) return null;
                string value = type.ToString();
                if (value.Equals("Mysql", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("SqlServer", StringComparison.OrdinalIgnoreCase)
                    || value == "1"
                    || value == "3")
                    return value;
                return null;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        #endregion

#pragma warning restore CS1998 // Async method lacks 'await' operators and will run synchronously
    }
}
