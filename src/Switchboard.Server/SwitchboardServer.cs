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
    using Switchboard.Scripting;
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
        private static Serializer _Serializer = SettingsFileLoader.CreateSerializer();

        #endregion

        #region Entrypoint

        /// <summary>
        /// Entry point.
        /// </summary>
        /// <param name="args">Command line arguments: none (or <c>--settings=&lt;path&gt;</c>) to run from the settings file,
        /// or a command (<c>proxy</c>, <c>validate</c>, <c>help</c>, <c>--version</c>); see <see cref="ServerUsage"/>.</param>
        /// <returns>Exit code: 0 after a clean stop, 1 when startup fails, 2 for unusable arguments; <c>validate</c> returns
        /// <see cref="ValidateCommand.ExitValid"/>, <see cref="ValidateCommand.ExitErrors"/>, or
        /// <see cref="ValidateCommand.ExitUnreadable"/>.</returns>
        public static async Task<int> Main(string[] args)
        {
            // 7.4.0: no arguments (or --settings=<path>) runs from the settings file as before; proxy, validate, help, and
            // version are commands. Library code never writes to the console; all printing is here.
            ServerCommandLine commandLine = ServerCommandLine.Parse(args);
            if (commandLine.Error != null)
            {
                Console.Error.WriteLine(commandLine.Error);
                Console.Error.WriteLine();
                Console.Error.Write(ServerUsage.Text(commandLine.Command == ServerCommandEnum.Run ? null : commandLine.Command));
                return ServerCommandLine.ExitUsage;
            }

            switch (commandLine.Command)
            {
                case ServerCommandEnum.Help:
                    Console.Write(ServerUsage.Text(commandLine.HelpTopic));
                    return 0;
                case ServerCommandEnum.Version:
                    Console.WriteLine("Switchboard Server " + _SoftwareVersion);
                    return 0;
                case ServerCommandEnum.Validate:
                    return ValidateCommand.Run(commandLine.ValidatePath, commandLine.Json, Console.Out, Console.Error);
            }

            Welcome();
            foreach (string warning in commandLine.Warnings) Console.Error.WriteLine(warning);

            SwitchboardHostOptions hostOptions;
            if (commandLine.Command == ServerCommandEnum.Proxy)
            {
                _Settings = QuickProxy.BuildSettings(commandLine.Proxy);
                hostOptions = QuickProxy.BuildHostOptions();
                foreach (string line in QuickProxy.Describe(commandLine.Proxy)) Console.WriteLine(line);
                Console.WriteLine("");
            }
            else
            {
                if (commandLine.SettingsFile != null) Constants.SettingsFile = commandLine.SettingsFile;
                if (!InitializeSettings()) return 1;
                hostOptions = new SwitchboardHostOptions();
            }

            // Scripts are in place before the first request, so the daemon starts after them (7.5.0).
            hostOptions.AutoStart = false;

            // An invalid listener or management configuration stops startup. Report it on one line and exit with a
            // non-zero code instead of an unhandled exception and stack trace.
            SwitchboardDaemon daemon;
            try
            {
                daemon = new SwitchboardDaemon(_Settings, hostOptions);
            }
            catch (ListenerConfigurationException e)
            {
                Console.Error.WriteLine("Switchboard could not start: " + e.Message);
                return 1;
            }

            ScriptHost scripts = null;
            try
            {
                using (_Switchboard = daemon)
                {
                    // A stop request also ends a startup that is still installing packages for scripts.
                    using CancellationTokenSource stopping = new CancellationTokenSource();
                    EventWaitHandle waitHandle = new EventWaitHandle(false, EventResetMode.AutoReset);
                    void RequestStop()
                    {
                        waitHandle.Set();
                        try { stopping.Cancel(); } catch (ObjectDisposedException) { }
                    }

                    AssemblyLoadContext.Default.Unloading += (ctx) => RequestStop();
                    Console.CancelKeyPress += (sender, eventArgs) =>
                    {
                        RequestStop();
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
                                RequestStop();
                            }));
                        }
                        catch (PlatformNotSupportedException)
                        {
                        }
                    }

                    try
                    {
                        scripts = await ScriptHost.AttachAsync(_Switchboard, _Settings, stopping.Token).ConfigureAwait(false);
                        await _Switchboard.StartAsync(stopping.Token).ConfigureAwait(false);
                    }
                    catch (ListenerConfigurationException e)
                    {
                        Console.Error.WriteLine("Switchboard could not start: " + e.Message);
                        return 1;
                    }
                    catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                    {
                        return Environment.ExitCode;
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
            finally
            {
                // After the daemon, whose last requests may still run scripts.
                scripts?.Dispose();
            }

            return Environment.ExitCode;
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

        private static bool InitializeSettings()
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
                return true;
            }

            Console.WriteLine("Loading from settings file " + Constants.SettingsFile);
            try
            {
                _Settings = SettingsFileLoader.Load(Constants.SettingsFile);
                return true;
            }
            catch (SettingsFileException e)
            {
                Console.Error.WriteLine(e.Message);
                return false;
            }
        }

        #endregion

#pragma warning restore CS1998 // Async method lacks 'await' operators and will run synchronously
    }
}
