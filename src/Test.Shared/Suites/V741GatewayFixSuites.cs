#nullable enable

namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Switchboard.Core;
    using Switchboard.Core.Services;
    using Test.Shared.Harness;
    using Touchstone.Core;
    using WatsonWebserver.Core;

    using AuthenticationResultEnum = Switchboard.Core.AuthenticationResultEnum;
    using AuthorizationResultEnum = Switchboard.Core.AuthorizationResultEnum;

    /// <summary>
    /// 7.4.1: the authentication callback must allow both authentication and authorization, and a request that ends while
    /// its listener stops does not fail the shutdown.
    /// </summary>
    public static class V741GatewayFixSuites
    {
        #region Public-Members

        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration => new List<TestSuiteDescriptor> { Callback(), Shutdown() };

        #endregion

        #region Private-Members

        private const string CallbackSuiteId = "V741Int_AuthCallback";
        private const string ShutdownSuiteId = "V741Int_ShutdownRace";

        #endregion

        #region Private-Methods

        private static TestSuiteDescriptor Callback()
        {
            return new TestSuiteDescriptor(CallbackSuiteId, "7.4.1 the authentication callback must allow both results", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(CallbackSuiteId, "EveryCombination", "Only authentication Success with authorization Success reaches the origin, for every pair of results and for a null result", executeAsync: async ct =>
                {
                    using (ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }))
                    using (HttpClient http = new HttpClient())
                    {
                        await h.StartAsync(ct).ConfigureAwait(false);

                        foreach (AuthenticationResultEnum authentication in Enum.GetValues<AuthenticationResultEnum>())
                        {
                            foreach (AuthorizationResultEnum authorization in Enum.GetValues<AuthorizationResultEnum>())
                            {
                                AuthContext result = new AuthContext();
                                result.Authentication.Result = authentication;
                                result.Authorization.Result = authorization;
                                bool authenticated = authentication == AuthenticationResultEnum.Success;
                                bool allowed = authenticated && authorization == AuthorizationResultEnum.Success;
                                bool forbidden = authenticated && authorization == AuthorizationResultEnum.Denied;
                                await CheckCallbackAsync(h, http, result, LegacyDenialStatusEnum.AlwaysUnauthorized, allowed ? 200 : 401, ct).ConfigureAwait(false);
                                await CheckCallbackAsync(h, http, result, LegacyDenialStatusEnum.DistinguishForbidden, allowed ? 200 : (forbidden ? 403 : 401), ct).ConfigureAwait(false);
                            }
                        }

                        await CheckCallbackAsync(h, http, null, LegacyDenialStatusEnum.AlwaysUnauthorized, 401, ct).ConfigureAwait(false);
                        await CheckCallbackAsync(h, http, null, LegacyDenialStatusEnum.DistinguishForbidden, 401, ct).ConfigureAwait(false);
                    }
                })
            });
        }

        private static async Task CheckCallbackAsync(ProxyHarness h, HttpClient http, AuthContext? result, LegacyDenialStatusEnum mode, int expected, CancellationToken ct)
        {
            string label = (result == null ? "null" : result.Authentication.Result + "/" + result.Authorization.Result) + " with " + mode;
            h.Daemon!.Callbacks.AuthenticateAndAuthorize = _ => Task.FromResult(result!);
            h.Daemon.Callbacks.LegacyDenialStatus = mode;
            int before = h.Origins.Sum(o => o.RequestCount);
            using (HttpResponseMessage resp = await http.GetAsync(h.Url("/authenticated"), ct).ConfigureAwait(false))
                Check.Equal(expected, (int)resp.StatusCode, "status for " + label);
            Check.Equal(expected == 200 ? 1 : 0, h.Origins.Sum(o => o.RequestCount) - before, "origin requests for " + label);
        }

        private static TestSuiteDescriptor Shutdown()
        {
            return new TestSuiteDescriptor(ShutdownSuiteId, "7.4.1 requests that end while a listener stops", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(ShutdownSuiteId, "EndedRequest", "A request whose context was already cleared is skipped when the listener stops", executeAsync: ct =>
                {
                    using (EndedHttpContext ctx = new EndedHttpContext())
                    {
                        Check.True(ctx.Request == null, "cleared context");
                        GatewayListener.CloseAfterResponse(ctx);
                    }
                    return Task.CompletedTask;
                }),

                new TestCaseDescriptor(ShutdownSuiteId, "UnderLoad", "Stopping under load, with requests ending all the time, never fails", executeAsync: async ct =>
                {
                    for (int round = 0; round < 5; round++)
                    {
                        using (ProxyHarness h = new ProxyHarness(new List<string> { "Server 1" }))
                        using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                        using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            await h.StartAsync(ct).ConfigureAwait(false);
                            int answered = 0;
                            List<Task> clients = new List<Task>();
                            for (int i = 0; i < 24; i++)
                            {
                                clients.Add(Task.Run(async () =>
                                {
                                    while (!stop.IsCancellationRequested)
                                    {
                                        try
                                        {
                                            using (HttpResponseMessage resp = await http.GetAsync(h.Url("/unauthenticated"), stop.Token).ConfigureAwait(false))
                                                Interlocked.Increment(ref answered);
                                        }
                                        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException)
                                        {
                                            return;
                                        }
                                    }
                                }));
                            }

                            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                            while (Volatile.Read(ref answered) < 100 && DateTime.UtcNow < deadline) await Task.Delay(10, ct).ConfigureAwait(false);
                            Check.True(Volatile.Read(ref answered) >= 100, "requests flow before the stop");

                            // Throws when the shutdown fails.
                            await h.Daemon!.StopAsync(ct).ConfigureAwait(false);
                            stop.Cancel();
                            await Task.WhenAll(clients).ConfigureAwait(false);
                        }
                    }
                })
            });
        }

        #endregion
    }
}
