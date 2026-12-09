namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading.Tasks;

    using RestWrapper;
    using Switchboard.Core;
    using Test.Shared.Harness;
    using Touchstone.Core;

    using AuthenticationResultEnum = Switchboard.Core.AuthenticationResultEnum;
    using AuthorizationResultEnum = Switchboard.Core.AuthorizationResultEnum;

    /// <summary>
    /// v7.0.x embedding fixes: library code writes no secrets to standard output on first start, and
    /// <see cref="SwitchboardDaemon.Callbacks"/> assignments after construction take effect.
    /// </summary>
    public static class V7EmbeddingSuites
    {
        /// <summary>
        /// Integration suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> Integration
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    new TestSuiteDescriptor(suiteId: "V7Int_Embedding", displayName: "v7 embedding fixes (integration)", cases: new List<TestCaseDescriptor>
                    {
                        new TestCaseDescriptor("V7Int_Embedding", "FirstStartWritesNoSecretsToStdout",
                            "First start seeds the default admin without writing its password or bearer token to standard output",
                            executeAsync: async ct =>
                            {
                                TextWriter original = Console.Out;
                                StringWriter captured = new StringWriter();
                                Console.SetOut(captured);
                                try
                                {
                                    using (ProxyHarness h = new ProxyHarness(new[] { "o1" }))
                                    {
                                        await h.StartAsync(ct).ConfigureAwait(false);
                                    }
                                }
                                finally
                                {
                                    Console.SetOut(original);
                                }
                                string output = captured.ToString();
                                Check.False(output.Contains(Constants.DefaultAdminToken, StringComparison.Ordinal), "bearer token not written to stdout");
                                Check.False(output.Contains("Password:", StringComparison.Ordinal), "password line not written to stdout");
                                Check.False(output.Contains("DEFAULT ADMINISTRATOR ACCOUNT CREATED", StringComparison.Ordinal), "banner not written to stdout");

                                // E0.3: the harness turns console logging off, so library code writes nothing at all.
                                Check.Equal("", output, "nothing written to stdout with console logging off");
                            }),

                        new TestCaseDescriptor("V7Int_Embedding", "CallbacksReassignedAfterConstruction",
                            "A SwitchboardCallbacks instance assigned after construction is used by the next request",
                            executeAsync: async ct =>
                            {
                                using (ProxyHarness h = new ProxyHarness(new[] { "o1" }))
                                {
                                    await h.StartAsync(ct).ConfigureAwait(false);
                                    using (RestRequest req = new RestRequest(h.Url("/authenticated")))
                                    using (RestResponse resp = await req.SendAsync())
                                        Check.Equal(401, resp.StatusCode, "harness callback denies a request without Authorization");

                                    SwitchboardCallbacks replacement = new SwitchboardCallbacks();
                                    replacement.AuthenticateAndAuthorize = _ =>
                                    {
                                        AuthContext allow = new AuthContext();
                                        allow.Authentication.Result = AuthenticationResultEnum.Success;
                                        allow.Authorization.Result = AuthorizationResultEnum.Success;
                                        return Task.FromResult(allow);
                                    };
                                    h.Daemon!.Callbacks = replacement;

                                    using (RestRequest req = new RestRequest(h.Url("/authenticated")))
                                    using (RestResponse resp = await req.SendAsync())
                                        Check.Equal(200, resp.StatusCode, "replacement callback allows the request");
                                }
                            }),

                        new TestCaseDescriptor("V7Int_Embedding", "NullCallbacksInstallsEmptyInstance",
                            "Assigning null installs an empty instance: the property is never null and authenticated routes deny",
                            executeAsync: async ct =>
                            {
                                using (ProxyHarness h = new ProxyHarness(new[] { "o1" }))
                                {
                                    await h.StartAsync(ct).ConfigureAwait(false);
                                    h.Daemon!.Callbacks = null!;
                                    Check.True(h.Daemon.Callbacks != null, "Callbacks is never null");
                                    Check.True(h.Daemon.Callbacks!.AuthenticateAndAuthorize == null, "empty instance has no callback");

                                    using (RestRequest req = new RestRequest(h.Url("/authenticated")))
                                    {
                                        req.Headers.Add("Authorization", "Bearer anything");
                                        using (RestResponse resp = await req.SendAsync())
                                            Check.Equal(401, resp.StatusCode, "no callback denies an authenticated route");
                                    }
                                }
                            })
                    })
                };
            }
        }
    }
}
