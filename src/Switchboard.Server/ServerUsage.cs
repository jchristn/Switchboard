namespace Switchboard.Server
{
    using System;
    using System.Text;
    using Switchboard.Core;

    /// <summary>
    /// Usage text of the standalone server's command line (7.4.0). Thread safe.
    /// </summary>
    public static class ServerUsage
    {
        #region Public-Methods

        /// <summary>
        /// Usage text for a command, or the general usage.
        /// </summary>
        /// <param name="topic">Command, or null for the general usage.</param>
        /// <returns>Text, lines separated by <see cref="Environment.NewLine"/>. Never null.</returns>
        public static string Text(ServerCommandEnum? topic)
        {
            StringBuilder sb = new StringBuilder();
            if (topic == ServerCommandEnum.Proxy)
            {
                sb.AppendLine("Usage: switchboard proxy --from <[host]:port> --to <url> [--to <url> ...] [--management[=port]] [--lb <mode>]");
                sb.AppendLine();
                sb.AppendLine("Start a reverse proxy with no settings file: one endpoint forwards every path and method to the origins.");
                sb.AppendLine("The configuration lives in an in-memory database and is gone when the process exits.");
                sb.AppendLine();
                sb.AppendLine("  --from <[host]:port>  Where to listen, plain HTTP. ':8080' or '8080' listens on every interface;");
                sb.AppendLine("                        'localhost:8080', '127.0.0.1:8080', or '[::1]:8080' on one address.");
                sb.AppendLine("  --to <url>            Origin base URL (http or https, host, optional port, no path). Repeat for more origins.");
                sb.AppendLine("  --management[=port]   Also run the management API (default port " + QuickProxyOptions.DefaultManagementPort + ") with the default admin token.");
                sb.AppendLine("  --lb <mode>           Load balancing: " + String.Join(", ", Enum.GetNames(typeof(LoadBalancingMode))) + " (default RoundRobin).");
                sb.AppendLine();
                sb.AppendLine("Origins are health checked every " + QuickProxy.HealthCheckIntervalMs / 1000 + " s at '/'; any answer below 500 counts as up.");
                sb.AppendLine();
                sb.AppendLine("Example: switchboard proxy --from :8080 --to http://localhost:3000 --to http://localhost:3001");
                return sb.ToString();
            }

            if (topic == ServerCommandEnum.Validate)
            {
                sb.AppendLine("Usage: switchboard validate [path] [--json]");
                sb.AppendLine();
                sb.AppendLine("Check a settings file without starting: listener rules, identifiers, routes, origins, policies, TCP");
                sb.AppendLine("endpoints, and global settings. No port is bound or probed and no database is opened.");
                sb.AppendLine();
                sb.AppendLine("  path      Settings file (default sb.json).");
                sb.AppendLine("  --json    Print one JSON document: file, valid, errorCount, warningCount, errors, warnings.");
                sb.AppendLine();
                sb.AppendLine("Exit codes: 0 valid (warnings allowed), 1 errors found, 2 the file cannot be read or parsed.");
                return sb.ToString();
            }

            sb.AppendLine("Usage:");
            sb.AppendLine("  switchboard [--settings=<path>]   Run from a settings file (default ./sb.json; created on first start).");
            sb.AppendLine("  switchboard proxy --from <[host]:port> --to <url> [--to <url> ...] [--management[=port]] [--lb <mode>]");
            sb.AppendLine("                                    Run a quick reverse proxy with no settings file.");
            sb.AppendLine("  switchboard validate [path] [--json]");
            sb.AppendLine("                                    Check a settings file and exit (0 valid, 1 errors, 2 unreadable).");
            sb.AppendLine("  switchboard help [proxy|validate] Show this text, or a command's options.");
            sb.AppendLine("  switchboard --version             Show the version.");
            sb.AppendLine();
            sb.AppendLine("'switchboard' stands for 'dotnet Switchboard.Server.dll' (or the Switchboard.Server executable).");
            return sb.ToString();
        }

        #endregion
    }
}
