namespace Switchboard.Server
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using Switchboard.Core;

    /// <summary>
    /// The standalone server's parsed command line (7.4.0). With no arguments, or with only <c>--settings=&lt;path&gt;</c>,
    /// the server runs from its settings file as before; <c>proxy</c>, <c>validate</c>, <c>help</c>, and <c>version</c>
    /// select the other commands. Arguments the run command does not know are reported in <see cref="Warnings"/> and
    /// ignored, as earlier versions ignored them. Not thread safe.
    /// </summary>
    public class ServerCommandLine
    {
        #region Public-Members

        /// <summary>
        /// The command. Default is <see cref="ServerCommandEnum.Run"/>.
        /// </summary>
        public ServerCommandEnum Command { get; set; } = ServerCommandEnum.Run;

        /// <summary>
        /// For <see cref="ServerCommandEnum.Help"/>: the command whose usage was asked for (<c>proxy --help</c>), or null for
        /// the general usage.
        /// </summary>
        public ServerCommandEnum? HelpTopic { get; set; } = null;

        /// <summary>
        /// For <see cref="ServerCommandEnum.Run"/>: the settings file from <c>--settings</c>, or null for the default
        /// (<c>./sb.json</c>).
        /// </summary>
        public string SettingsFile { get; set; } = null;

        /// <summary>
        /// For <see cref="ServerCommandEnum.Validate"/>: the settings file to check. Default is <c>sb.json</c>.
        /// </summary>
        public string ValidatePath { get; set; } = "sb.json";

        /// <summary>
        /// For <see cref="ServerCommandEnum.Validate"/>: true to print the result as JSON (<c>--json</c>).
        /// </summary>
        public bool Json { get; set; } = false;

        /// <summary>
        /// For <see cref="ServerCommandEnum.Proxy"/>: the quick proxy's options. Never null.
        /// </summary>
        public QuickProxyOptions Proxy
        {
            get => _Proxy;
            set => _Proxy = value ?? new QuickProxyOptions();
        }

        /// <summary>
        /// The problem with the arguments, or null when they parsed. With an error the server prints it and the usage of
        /// the command, and exits with <see cref="ExitUsage"/>.
        /// </summary>
        public string Error { get; set; } = null;

        /// <summary>
        /// Notes about arguments that were ignored. Never null.
        /// </summary>
        public List<string> Warnings
        {
            get => _Warnings;
            set => _Warnings = value ?? new List<string>();
        }

        /// <summary>
        /// Exit code for arguments that cannot be used: 2.
        /// </summary>
        public const int ExitUsage = 2;

        #endregion

        #region Private-Members

        private QuickProxyOptions _Proxy = new QuickProxyOptions();
        private List<string> _Warnings = new List<string>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse the command line. Options take their value either after <c>=</c> or as the next argument
        /// (<c>--from :8080</c> or <c>--from=:8080</c>), except <c>--management</c>, whose port is given only after
        /// <c>=</c>. Never throws for bad input; see <see cref="Error"/>.
        /// </summary>
        /// <param name="args">Arguments; null is treated as none.</param>
        /// <returns>The parsed command line. Never null.</returns>
        public static ServerCommandLine Parse(string[] args)
        {
            ServerCommandLine result = new ServerCommandLine();
            if (args == null || args.Length == 0) return result;

            string first = args[0];
            switch (first)
            {
                case "proxy":
                    result.Command = ServerCommandEnum.Proxy;
                    ParseProxy(result, args);
                    return result;
                case "validate":
                    result.Command = ServerCommandEnum.Validate;
                    ParseValidate(result, args);
                    return result;
                case "help":
                case "--help":
                case "-h":
                case "-?":
                    result.Command = ServerCommandEnum.Help;
                    if (args.Length > 1) result.HelpTopic = TopicOf(args[1]);
                    return result;
                case "version":
                case "--version":
                    result.Command = ServerCommandEnum.Version;
                    return result;
                default:
                    ParseRun(result, args);
                    return result;
            }
        }

        #endregion

        #region Private-Methods

        private static ServerCommandEnum? TopicOf(string arg)
        {
            if (arg == "proxy") return ServerCommandEnum.Proxy;
            if (arg == "validate") return ServerCommandEnum.Validate;
            return null;
        }

        private static bool IsHelp(string arg)
        {
            return arg == "--help" || arg == "-h" || arg == "-?";
        }

        private static void ParseRun(ServerCommandLine result, string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.StartsWith("--settings=", StringComparison.Ordinal))
                {
                    result.SettingsFile = arg.Substring(11);
                }
                else if (arg == "--settings")
                {
                    if (i + 1 >= args.Length) { result.Error = "--settings needs a file path."; return; }
                    result.SettingsFile = args[++i];
                }
                else if (IsHelp(arg))
                {
                    result.Command = ServerCommandEnum.Help;
                    return;
                }
                else if (arg == "--version")
                {
                    result.Command = ServerCommandEnum.Version;
                    return;
                }
                else
                {
                    result.Warnings.Add("Ignoring unknown argument '" + arg + "'.");
                }
            }

            if (result.SettingsFile != null && String.IsNullOrWhiteSpace(result.SettingsFile))
                result.Error = "--settings needs a file path.";
        }

        private static void ParseValidate(ServerCommandLine result, string[] args)
        {
            bool pathSeen = false;
            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (IsHelp(arg))
                {
                    result.Command = ServerCommandEnum.Help;
                    result.HelpTopic = ServerCommandEnum.Validate;
                    return;
                }
                if (arg == "--json")
                {
                    result.Json = true;
                }
                else if (arg.StartsWith("--settings=", StringComparison.Ordinal) && !pathSeen)
                {
                    result.ValidatePath = arg.Substring(11);
                    pathSeen = true;
                }
                else if (arg.StartsWith("-", StringComparison.Ordinal) && arg.Length > 1)
                {
                    result.Error = "validate: unknown option '" + arg + "'.";
                    return;
                }
                else if (!pathSeen)
                {
                    result.ValidatePath = arg;
                    pathSeen = true;
                }
                else
                {
                    result.Error = "validate: only one settings file can be checked at a time ('" + arg + "').";
                    return;
                }
            }

            if (String.IsNullOrWhiteSpace(result.ValidatePath)) result.Error = "validate: the settings file path is empty.";
        }

        private static void ParseProxy(ServerCommandLine result, string[] args)
        {
            QuickProxyOptions options = result.Proxy;
            bool fromSeen = false;

            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (IsHelp(arg))
                {
                    result.Command = ServerCommandEnum.Help;
                    result.HelpTopic = ServerCommandEnum.Proxy;
                    return;
                }

                string name = arg;
                string inlineValue = null;
                int eq = arg.IndexOf('=');
                if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 2)
                {
                    name = arg.Substring(0, eq);
                    inlineValue = arg.Substring(eq + 1);
                }

                switch (name)
                {
                    case "--from":
                        {
                            string value = TakeValue(result, args, ref i, name, inlineValue);
                            if (value == null) return;
                            if (!TryParseListen(value, out string host, out int port, out string error))
                            {
                                result.Error = "proxy: --from " + error;
                                return;
                            }
                            options.ListenHostname = host;
                            options.ListenPort = port;
                            fromSeen = true;
                            break;
                        }
                    case "--to":
                        {
                            string value = TakeValue(result, args, ref i, name, inlineValue);
                            if (value == null) return;
                            if (!TryParseOrigin(value, out Uri origin, out string error))
                            {
                                result.Error = "proxy: --to " + error;
                                return;
                            }
                            options.Origins.Add(origin);
                            break;
                        }
                    case "--lb":
                        {
                            string value = TakeValue(result, args, ref i, name, inlineValue);
                            if (value == null) return;
                            if (!Enum.TryParse(value.Trim(), true, out LoadBalancingMode mode)
                                || !Enum.IsDefined(typeof(LoadBalancingMode), mode)
                                || Int32.TryParse(value.Trim(), out _))
                            {
                                result.Error = "proxy: --lb '" + value + "' is not a load balancing mode; use one of "
                                    + String.Join(", ", Enum.GetNames(typeof(LoadBalancingMode))) + ".";
                                return;
                            }
                            options.LoadBalancing = mode;
                            break;
                        }
                    case "--management":
                        {
                            options.ManagementEnabled = true;
                            if (inlineValue != null)
                            {
                                if (!Int32.TryParse(inlineValue.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port < 1 || port > 65535)
                                {
                                    result.Error = "proxy: --management port '" + inlineValue + "' must be a number from 1 to 65535.";
                                    return;
                                }
                                options.ManagementPort = port;
                            }
                            break;
                        }
                    default:
                        result.Error = "proxy: unknown argument '" + arg + "'.";
                        return;
                }
            }

            if (!fromSeen)
            {
                result.Error = "proxy: --from is required, for example --from :8080.";
                return;
            }
            if (options.Origins.Count == 0)
            {
                result.Error = "proxy: at least one --to is required, for example --to http://localhost:3000.";
                return;
            }
            if (options.ManagementEnabled && options.ManagementPort == options.ListenPort)
            {
                result.Error = "proxy: the management port " + options.ManagementPort + " is the gateway port; use --management=<another port>.";
                return;
            }
        }

        private static string TakeValue(ServerCommandLine result, string[] args, ref int i, string name, string inlineValue)
        {
            if (inlineValue != null)
            {
                if (String.IsNullOrWhiteSpace(inlineValue)) { result.Error = "proxy: " + name + " needs a value."; return null; }
                return inlineValue;
            }
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                result.Error = "proxy: " + name + " needs a value.";
                return null;
            }
            return args[++i];
        }

        /// <summary>
        /// Parse a listen address: <c>:8080</c> or <c>8080</c> (every interface), <c>host:8080</c>, <c>[::1]:8080</c>, or
        /// <c>http://host:8080</c>.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="host">Host name or address; <c>*</c> for every interface.</param>
        /// <param name="port">Port.</param>
        /// <param name="error">Problem, starting with the value.</param>
        /// <returns>True if parsed.</returns>
        internal static bool TryParseListen(string value, out string host, out int port, out string error)
        {
            host = "*";
            port = 0;
            error = null;
            string v = (value ?? "").Trim();

            if (v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (v.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    error = "'" + value + "': the quick proxy listens on plain HTTP; use a settings file for TLS.";
                    return false;
                }
                if (!Uri.TryCreate(v, UriKind.Absolute, out Uri uri) || (uri.AbsolutePath != "/" && uri.AbsolutePath != ""))
                {
                    error = "'" + value + "' is not a listen address such as :8080 or localhost:8080.";
                    return false;
                }
                host = uri.Host.Trim('[', ']');
                port = uri.Port;
                return true;
            }

            string portText;
            if (v.StartsWith("[", StringComparison.Ordinal))
            {
                int close = v.IndexOf("]:", StringComparison.Ordinal);
                if (close < 0)
                {
                    error = "'" + value + "' needs a port, for example [::1]:8080.";
                    return false;
                }
                host = v.Substring(1, close - 1);
                portText = v.Substring(close + 2);
            }
            else
            {
                int colon = v.LastIndexOf(':');
                if (colon < 0)
                {
                    portText = v;
                }
                else
                {
                    if (v.IndexOf(':') != colon)
                    {
                        error = "'" + value + "': put an IPv6 address in brackets, for example [::1]:8080.";
                        return false;
                    }
                    host = colon == 0 ? "*" : v.Substring(0, colon);
                    portText = v.Substring(colon + 1);
                }
            }

            if (!Int32.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
            {
                error = "'" + value + "' needs a port from 1 to 65535, for example :8080.";
                return false;
            }
            if (String.IsNullOrWhiteSpace(host)) host = "*";
            return true;
        }

        /// <summary>
        /// Parse an origin URL: <c>http</c> or <c>https</c>, a host, an optional port, and no path, query, or user info.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="origin">Origin URL.</param>
        /// <param name="error">Problem, starting with the value.</param>
        /// <returns>True if parsed.</returns>
        internal static bool TryParseOrigin(string value, out Uri origin, out string error)
        {
            origin = null;
            error = null;
            string v = (value ?? "").Trim();
            if (!v.Contains("://", StringComparison.Ordinal)) v = "http://" + v;
            if (!Uri.TryCreate(v, UriKind.Absolute, out Uri uri) || String.IsNullOrEmpty(uri.Host))
            {
                error = "'" + value + "' is not a URL such as http://localhost:3000.";
                return false;
            }
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            {
                error = "'" + value + "' must use http or https.";
                return false;
            }
            if ((uri.AbsolutePath != "/" && uri.AbsolutePath != "") || !String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment))
            {
                error = "'" + value + "' has a path or query; the quick proxy forwards each request's own path, so give only the scheme, host, and port.";
                return false;
            }
            if (!String.IsNullOrEmpty(uri.UserInfo))
            {
                error = "'" + value + "' must not contain user information.";
                return false;
            }
            origin = uri;
            return true;
        }

        #endregion
    }
}
