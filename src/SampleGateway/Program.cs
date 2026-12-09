namespace SampleGateway
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Sockets;
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The sample multi-tenant gateway. Starts the built-in origins and the embedded Switchboard, prints how to try
    /// each feature, and runs until Ctrl+C. See README.md and docs/EMBEDDING.md.
    /// </summary>
    public static class Program
    {
        #region Public-Methods

        /// <summary>
        /// Entry point.
        /// </summary>
        /// <param name="args">Optional: the first of four consecutive ports (default 8100): gateway HTTP, gateway TCP, origin HTTP, origin TCP.</param>
        /// <returns>0 after a clean stop, 1 when the gateway could not start.</returns>
        public static async Task<int> Main(string[] args)
        {
            int basePort = SampleGatewayOptions.DefaultBasePort;
            if (args.Length > 0 && (!Int32.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out basePort) || basePort < 1 || basePort > 65532))
            {
                Console.Error.WriteLine("Usage: SampleGateway [base port, 1 to 65532; default " + SampleGatewayOptions.DefaultBasePort + "]");
                return 1;
            }

            SampleGatewayOptions options = SampleGatewayOptions.FromBasePort(basePort);
            options.Output = Console.WriteLine;

            using (DemoHttpOrigin httpOrigin = new DemoHttpOrigin(options.OriginHttpPort) { Output = Console.WriteLine })
            using (DemoTcpEchoOrigin tcpOrigin = new DemoTcpEchoOrigin(options.OriginTcpPort))
            using (SampleGatewayHost gateway = new SampleGatewayHost(options))
            {
                try
                {
                    httpOrigin.Start();
                    tcpOrigin.Start();
                    await gateway.StartAsync().ConfigureAwait(false);
                }
                catch (Exception e) when (e is SocketException || e is InvalidOperationException)
                {
                    Console.Error.WriteLine("The sample gateway could not start (" + e.GetType().Name + "): " + e.Message);
                    Console.Error.WriteLine("Is another program using ports " + basePort + " to " + (basePort + 3) + "? Pass another base port as the first argument.");
                    return 1;
                }

                if (!await gateway.WaitForHealthyOriginsAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false))
                    Console.WriteLine("Warning: the origins are not healthy yet; the first requests may get 502.");

                PrintBanner(options);

                // Ctrl+C (SIGINT) or SIGTERM: stop gracefully instead of letting the runtime exit.
                using (ManualResetEventSlim stop = new ManualResetEventSlim(false))
                using (PosixSignalRegistration sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => { context.Cancel = true; stop.Set(); }))
                using (PosixSignalRegistration sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => { context.Cancel = true; stop.Set(); }))
                {
                    stop.Wait();
                }

                Console.WriteLine();
                Console.WriteLine("Stopping...");
                await gateway.StopAsync().ConfigureAwait(false);
                PrintUsage(gateway.Usage);
            }

            return 0;
        }

        #endregion

        #region Private-Methods

        private static void PrintBanner(SampleGatewayOptions options)
        {
            string url = "http://127.0.0.1:" + options.GatewayHttpPort.ToString(CultureInfo.InvariantCulture);
            string ws = "ws://127.0.0.1:" + options.GatewayHttpPort.ToString(CultureInfo.InvariantCulture);
            string acme = "-H 'Authorization: Bearer acme-token'";

            List<string> lines = new List<string>
            {
                "",
                "Switchboard sample gateway",
                "  gateway  HTTP " + url + "   TCP 127.0.0.1:" + options.GatewayTcpPort,
                "  origins  HTTP 127.0.0.1:" + options.OriginHttpPort + "   TCP echo 127.0.0.1:" + options.OriginTcpPort,
                "  tenants  acme-token (acme), initech-token (initech), globex-token (globex, suspended); admin token admin-secret",
                "",
                "Decision hook: 401, 403, 404, and a path rewrite (the origin's line shows the internal name)",
                "  curl -i " + url + "/v1/projects/images",
                "  curl -i -H 'Authorization: Bearer globex-token' " + url + "/v1/projects/images",
                "  curl -i " + acme + " " + url + "/v1/projects/nope",
                "  curl -i " + acme + " " + url + "/v1/projects/images",
                "Request body rewrite (the origin receives p-7f3a91) and JSON response transform (you see images)",
                "  curl -i " + acme + " -H 'Content-Type: application/json' -d '{\"project\":\"images\",\"query\":\"cats\"}' " + url + "/v1/search",
                "Server-sent events: names mapped back, ping events dropped",
                "  curl -N " + acme + " " + url + "/v1/projects/images/events",
                "WebSocket: the interceptor renames project <-> projectId (type {\"project\":\"images\",\"text\":\"hi\"})",
                "  websocat -H 'Authorization: Bearer acme-token' " + ws + "/v1/projects/images/socket",
                "TCP: a password line, then a relay to the echo origin (type AUTH acme-token, then anything)",
                "  nc 127.0.0.1 " + options.GatewayTcpPort,
                "Admin routes (served by the hook for unmatched requests): usage counters, origins, drain, disconnect",
                "  curl -H 'Authorization: Bearer admin-secret' " + url + "/admin/usage",
                "  curl -H 'Authorization: Bearer admin-secret' " + url + "/admin/origins",
                "  curl -X POST -H 'Authorization: Bearer admin-secret' " + url + "/admin/origins/" + SampleGatewayHost.ApiOriginId + "/drain",
                "  curl -X POST -H 'Authorization: Bearer admin-secret' " + url + "/admin/origins/" + SampleGatewayHost.ApiOriginId + "/undrain",
                "  curl -X POST -H 'Authorization: Bearer admin-secret' " + url + "/admin/tenants/acme/disconnect",
                "",
                "Press Ctrl+C to stop (the usage counters are printed on the way out).",
                ""
            };

            foreach (string line in lines) Console.WriteLine(line);
        }

        private static void PrintUsage(UsageMeter usage)
        {
            Console.WriteLine("Usage by tenant (requests, refused, bytes in, bytes out, TCP sessions, TCP bytes):");
            foreach (KeyValuePair<string, TenantUsage> entry in usage.Snapshot())
            {
                TenantUsage u = entry.Value;
                Console.WriteLine("  " + entry.Key.PadRight(12) + " " + u.Requests + ", " + u.Refused + ", " + u.BytesIn + ", " + u.BytesOut + ", " + u.TcpSessions + ", " + u.TcpBytes);
            }
        }

        #endregion
    }
}
