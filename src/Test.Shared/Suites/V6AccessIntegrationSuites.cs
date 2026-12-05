namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading.Tasks;

    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;
    using Test.Shared.Harness;
    using Touchstone.Core;

    /// <summary>
    /// v6 integration suites for access policies: IP allow/deny filters, maintenance mode, and
    /// error response templates, driven through a real <see cref="SwitchboardDaemon"/>.
    /// </summary>
    public static class V6AccessIntegrationSuites
    {
        private const string IpSuite = "V6Int_IpFilter";
        private const string MaintenanceSuite = "V6Int_Maintenance";
        private const string TemplatesSuite = "V6Int_ErrorTemplates";

        /// <summary>
        /// All suites in this file.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    IpFilterSuite(),
                    MaintenanceSuiteDescriptor(),
                    ErrorTemplateSuite()
                };
            }
        }

        #region IP-Filter

        private static IpFilterPolicy Filter(IpFilterModeEnum mode, params string[] cidrs)
        {
            return new IpFilterPolicy { Enabled = true, Mode = mode, Cidrs = new List<string>(cidrs) };
        }

        private static TestCaseDescriptor Ip(string caseId, string name, IpFilterPolicy filter, bool permitted)
        {
            return V6IntKit.Case(IpSuite, caseId, name, 1, V6IntKit.Single(ep => ep.IpFilter = filter), async h =>
            {
                int before = h.Origins[0].RequestCount;
                V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                if (permitted)
                {
                    V6IntKit.ServedBy("o1", r, "permitted");
                    Check.Equal(before + 1, h.Origins[0].RequestCount, "origin contacted");
                }
                else
                {
                    V6IntKit.Status(403, r, "forbidden");
                    Check.Equal(before, h.Origins[0].RequestCount, "origin not contacted");
                    V6IntKit.NoHeader(r, "x-sb-origin-id", "no origin id on rejection");
                }
            });
        }

        private static TestCaseDescriptor I(string caseId, string name, Action<SwitchboardSettings> configure, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(IpSuite, caseId, name, 1, configure, body);
        }

        /// <summary>
        /// IP filter suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor IpFilterSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: IpSuite,
                displayName: "V6 Integration: IP Allow/Deny Filters",
                cases: new List<TestCaseDescriptor>
                {
                    Ip("AllowListed", "Allow list containing 127.0.0.1 passes", Filter(IpFilterModeEnum.Allow, "127.0.0.1"), true),
                    Ip("AllowNotListed", "Allow list without the client returns 403", Filter(IpFilterModeEnum.Allow, "10.0.0.1"), false),
                    Ip("AllowCidrMatch", "Allow CIDR 127.0.0.0/8 passes", Filter(IpFilterModeEnum.Allow, "127.0.0.0/8"), true),
                    Ip("AllowCidrNoMatch", "Allow CIDR 10.0.0.0/8 returns 403", Filter(IpFilterModeEnum.Allow, "10.0.0.0/8"), false),
                    Ip("AllowSecondEntry", "Allow list matches any entry, not only the first", Filter(IpFilterModeEnum.Allow, "192.0.2.1", "127.0.0.1/32"), true),
                    Ip("AllowEmpty", "An enabled Allow filter with no entries denies everyone", Filter(IpFilterModeEnum.Allow), false),
                    Ip("AllowZeroPrefix", "Allow 0.0.0.0/0 permits every IPv4 client", Filter(IpFilterModeEnum.Allow, "0.0.0.0/0"), true),
                    Ip("AllowIpv6Loopback", "Allow ::1 does not admit an IPv4 loopback client", Filter(IpFilterModeEnum.Allow, "::1"), false),
                    Ip("AllowIpv6AllNoIpv4", "Allow ::/0 does not admit IPv4 clients (address family mismatch)", Filter(IpFilterModeEnum.Allow, "::/0"), false),
                    Ip("AllowIpv4MappedIpv6", "Allow ::ffff:127.0.0.1 (IPv4-mapped IPv6) admits 127.0.0.1", Filter(IpFilterModeEnum.Allow, "::ffff:127.0.0.1"), true),
                    Ip("AllowIpv4MappedCidrInvalid", "An IPv4-mapped IPv6 CIDR (::ffff:127.0.0.0/104) is treated as an invalid entry, so an Allow list of it denies", Filter(IpFilterModeEnum.Allow, "::ffff:127.0.0.0/104"), false),
                    Ip("AllowInvalidEntriesIgnored", "Invalid entries are ignored and valid ones still apply", Filter(IpFilterModeEnum.Allow, "not-an-ip", "127.0.0.1/99", "127.0.0.1"), true),
                    Ip("AllowOnlyInvalidEntries", "An Allow list of only invalid entries denies everyone", Filter(IpFilterModeEnum.Allow, "not-an-ip", "300.1.1.1"), false),
                    Ip("DenyListed", "Deny list containing 127.0.0.1 returns 403", Filter(IpFilterModeEnum.Deny, "127.0.0.1"), false),
                    Ip("DenyNotListed", "Deny list without the client passes", Filter(IpFilterModeEnum.Deny, "10.0.0.0/8"), true),
                    Ip("DenyCidr", "Deny CIDR 127.0.0.0/24 returns 403", Filter(IpFilterModeEnum.Deny, "127.0.0.0/24"), false),
                    Ip("DenyEmpty", "An enabled Deny filter with no entries permits everyone", Filter(IpFilterModeEnum.Deny), true),
                    Ip("DenyIpv6Only", "Deny of IPv6 ranges does not block an IPv4 client", Filter(IpFilterModeEnum.Deny, "::1", "fe80::/10", "2001:db8::/32"), true),
                    Ip("Disabled", "A disabled filter is ignored even if it would deny", new IpFilterPolicy { Enabled = false, Mode = IpFilterModeEnum.Allow, Cidrs = new List<string> { "10.0.0.1" } }, true),

                    I("ErrorBodyStandardJson", "A 403 uses the standard error JSON with a request id", V6IntKit.Single(ep => ep.IpFilter = Filter(IpFilterModeEnum.Deny, "127.0.0.1")), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        V6IntKit.Status(403, r, "forbidden");
                        Check.Contains(r.Header("Content-Type") ?? "", "application/json", "content type");
                        Check.Equal("Forbidden", V6IntKit.JsonString(r.Body, "Error"), "Error");
                        Check.Equal("403", V6IntKit.JsonString(r.Body, "StatusCode"), "StatusCode");
                        Check.Contains(V6IntKit.JsonString(r.Body, "Description") ?? "", "not permitted", "Description");
                        Check.True(Guid.TryParse(r.Header("x-sb-request-id"), out _), "request id header");
                    }),

                    I("ErrorTemplateUsed", "With a 403 error template configured the rejection uses the template", s =>
                    {
                        V6IntKit.Single(ep => ep.IpFilter = Filter(IpFilterModeEnum.Deny, "127.0.0.1"))(s);
                        s.ErrorResponses.Add(new ErrorResponseTemplate(403, "text/plain", "blocked {client_ip} on {endpoint}: {error}"));
                    }, async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        V6IntKit.Status(403, r, "forbidden");
                        Check.Contains(r.Header("Content-Type") ?? "", "text/plain", "content type");
                        Check.Equal("blocked 127.0.0.1 on ep1: Forbidden", r.Body, "templated body");
                    }),

                    I("PerEndpointScope", "A filter on one endpoint does not affect another", s =>
                    {
                        ApiEndpoint a = V6IntKit.Endpoint("ep-a", "o1", "/a");
                        a.IpFilter = Filter(IpFilterModeEnum.Deny, "127.0.0.1");
                        ApiEndpoint b = V6IntKit.Endpoint("ep-b", "o1", "/b");
                        s.Endpoints.Clear();
                        s.Endpoints.Add(a);
                        s.Endpoints.Add(b);
                    }, async h =>
                    {
                        V6IntKit.Status(403, await V6IntKit.GetAsync(h, "/a").ConfigureAwait(false), "filtered endpoint");
                        V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/b").ConfigureAwait(false), "unfiltered endpoint");
                    }),

                    I("LiveToggle", "Enabling and changing the filter at runtime takes effect immediately", V6IntKit.Single(null), async h =>
                    {
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "before");
                        h.Settings.Endpoints[0].IpFilter = Filter(IpFilterModeEnum.Allow, "10.0.0.0/8");
                        V6IntKit.Status(403, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "after enabling");
                        h.Settings.Endpoints[0].IpFilter.Cidrs = new List<string> { "10.0.0.0/8", "127.0.0.1" };
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "after allowing");
                        h.Settings.Endpoints[0].IpFilter.Enabled = false;
                        h.Settings.Endpoints[0].IpFilter.Cidrs = new List<string>();
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "after disabling");
                    }),

                    I("PrecedesMaintenance", "The IP filter is evaluated before maintenance mode", V6IntKit.Single(ep =>
                    {
                        ep.IpFilter = Filter(IpFilterModeEnum.Deny, "127.0.0.1");
                        ep.Maintenance = new MaintenancePolicy { Enabled = true };
                    }), async h =>
                    {
                        V6IntKit.Status(403, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "403 wins over 503");
                    }),

                    I("PrecedesAuthentication", "The IP filter rejects before authentication runs", V6IntKit.Single(ep => ep.IpFilter = Filter(IpFilterModeEnum.Deny, "127.0.0.1")), async h =>
                    {
                        V6IntKit.Status(403, await V6IntKit.GetAsync(h, "/api/secure").ConfigureAwait(false), "403 not 401");
                    }),

                    I("AppliesToAllMethods", "The IP filter applies to POST as well as GET", V6IntKit.Single(ep => ep.IpFilter = Filter(IpFilterModeEnum.Deny, "127.0.0.1")), async h =>
                    {
                        V6Response r = await V6IntKit.SendAsync(h, HttpMethod.Post, "/api/users", null, "{}").ConfigureAwait(false);
                        V6IntKit.Status(403, r, "POST denied");
                        Check.Equal(0, h.Origins[0].RequestCount, "origin not contacted");
                    }),
                }
            );
        }

        #endregion

        #region Maintenance

        private static TestCaseDescriptor M(string caseId, string name, Action<ApiEndpoint> mutate, Func<ProxyHarness, Task> body, Action<SwitchboardSettings>? global = null)
        {
            return V6IntKit.Case(MaintenanceSuite, caseId, name, 1, s =>
            {
                V6IntKit.Single(mutate)(s);
                global?.Invoke(s);
            }, body);
        }

        /// <summary>
        /// Maintenance mode suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor MaintenanceSuiteDescriptor()
        {
            return new TestSuiteDescriptor(
                suiteId: MaintenanceSuite,
                displayName: "V6 Integration: Maintenance Mode",
                cases: new List<TestCaseDescriptor>
                {
                    M("Default503Json", "Default maintenance returns 503 standard JSON and never contacts the origin",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true },
                        async h =>
                        {
                            int before = h.Origins[0].RequestCount;
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(503, r, "maintenance");
                            Check.Contains(r.Header("Content-Type") ?? "", "application/json", "content type");
                            Check.Equal("ServiceUnavailable", V6IntKit.JsonString(r.Body, "Error"), "Error");
                            Check.Contains(V6IntKit.JsonString(r.Body, "Description") ?? "", "'ep1' is under maintenance", "Description");
                            Check.Equal(before, h.Origins[0].RequestCount, "origin not contacted");
                            V6IntKit.NoHeader(r, "Retry-After", "no Retry-After by default");
                            Check.True(r.Header("x-sb-request-id") != null, "request id");
                        }),

                    M("RetryAfter", "RetryAfterSeconds adds a Retry-After header",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true, RetryAfterSeconds = 120 },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(503, r, "maintenance");
                            Check.Equal("120", r.Header("Retry-After"), "Retry-After");
                        }),

                    M("RetryAfterClamped", "RetryAfterSeconds above 86400 is clamped",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true, RetryAfterSeconds = 1000000 },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("86400", r.Header("Retry-After"), "clamped Retry-After");
                        }),

                    M("RetryAfterWithCustomBody", "Retry-After is also sent with a custom body",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true, RetryAfterSeconds = 30, Body = "later" },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("30", r.Header("Retry-After"), "Retry-After");
                            Check.Equal("later", r.Body, "body");
                        }),

                    M("CustomStatusTypeBody", "Custom status, content type and body are returned verbatim",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true, StatusCode = 418, ContentType = "text/plain", Body = "brewing" },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(418, r, "custom status");
                            Check.Contains(r.Header("Content-Type") ?? "", "text/plain", "content type");
                            Check.Equal("brewing", r.Body, "body");
                        }),

                    M("BodyTemplates", "Custom body expands request template variables",
                        ep => ep.Maintenance = new MaintenancePolicy
                        {
                            Enabled = true,
                            ContentType = "text/html",
                            Body = "<p>{endpoint}|{method}|{path}|{client_ip}|{host}|{request_id}</p>"
                        },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetHostAsync(h, "status.example.com", "/api/users?x=1").ConfigureAwait(false);
                            V6IntKit.Status(503, r, "maintenance");
                            Check.Contains(r.Header("Content-Type") ?? "", "text/html", "content type");
                            Check.Equal("<p>ep1|GET|/api/users|127.0.0.1|status.example.com|" + r.Header("x-sb-request-id") + "</p>", r.Body, "templated body");
                        }),

                    M("BodyHeaderQueryTemplates", "Custom body expands {header:X}, {query:x} and {route:x}",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true, Body = "{\"user\":\"{header:X-User}\",\"q\":\"{query:q}\",\"id\":\"{route:id}\"}" },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/items/7?q=search", "X-User", "alice").ConfigureAwait(false);
                            Check.Equal("{\"user\":\"alice\",\"q\":\"search\",\"id\":\"7\"}", r.Body, "templated body");
                            Check.Contains(r.Header("Content-Type") ?? "", "application/json", "default content type");
                        }),

                    M("EmptyBodyIsCustom", "An empty (non-null) Body sends an empty custom response, not the default JSON",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true, Body = "", StatusCode = 503 },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(503, r, "maintenance");
                            Check.Equal("", r.Body, "empty body");
                        }),

                    M("CustomStatusDefaultBody", "A custom status with no body keeps the standard error JSON",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true, StatusCode = 500 },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(500, r, "custom status");
                            Check.Equal("ServiceUnavailable", V6IntKit.JsonString(r.Body, "Error"), "Error");
                            Check.Equal("500", V6IntKit.JsonString(r.Body, "StatusCode"), "StatusCode reflects override");
                        }),

                    M("StatusClampedHigh", "StatusCode above 599 is clamped to 599",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true, StatusCode = 700, Body = "x" },
                        async h =>
                        {
                            V6IntKit.Status(599, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "clamped");
                        }),

                    M("StatusClampedLow", "StatusCode below 200 is clamped to 200 (a maintenance page can be a 200)",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true, StatusCode = 100, ContentType = "text/plain", Body = "static page" },
                        async h =>
                        {
                            int before = h.Origins[0].RequestCount;
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(200, r, "clamped");
                            Check.Equal("static page", r.Body, "body");
                            Check.Equal(before, h.Origins[0].RequestCount, "origin not contacted");
                        }),

                    M("DefaultUsesErrorTemplate", "With no custom body, a 503 error template renders the maintenance response",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(503, r, "maintenance");
                            Check.Equal("down: {status=503} ServiceUnavailable / Endpoint 'ep1' is under maintenance", r.Body, "template");
                        },
                        s => s.ErrorResponses.Add(new ErrorResponseTemplate(503, "text/plain", "down: {status={status}} {error} / {description}"))),

                    M("CustomBodyBypassesTemplate", "A custom maintenance body takes precedence over error templates",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true, ContentType = "text/plain", Body = "custom" },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            Check.Equal("custom", r.Body, "custom body");
                        },
                        s => s.ErrorResponses.Add(new ErrorResponseTemplate(503, "text/plain", "template"))),

                    M("LiveToggle", "Toggling maintenance on the live settings takes effect immediately",
                        ep => { },
                        async h =>
                        {
                            V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "before");
                            int count = h.Origins[0].RequestCount;
                            h.Settings.Endpoints[0].Maintenance.Enabled = true;
                            V6IntKit.Status(503, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "during");
                            V6IntKit.Status(503, await V6IntKit.GetAsync(h, "/api/headers-test").ConfigureAwait(false), "during (other route)");
                            Check.Equal(count, h.Origins[0].RequestCount, "origin not contacted during maintenance");
                            h.Settings.Endpoints[0].Maintenance.Enabled = false;
                            V6IntKit.ServedBy("o1", await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "after");
                            Check.Equal(count + 1, h.Origins[0].RequestCount, "origin contacted again");
                        }),

                    M("LiveReplacePolicy", "Replacing the maintenance policy object at runtime takes effect",
                        ep => { },
                        async h =>
                        {
                            h.Settings.Endpoints[0].Maintenance = new MaintenancePolicy { Enabled = true, StatusCode = 502, Body = "swap" };
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                            V6IntKit.Status(502, r, "replaced");
                            Check.Equal("swap", r.Body, "body");
                        }),

                    V6IntKit.Case(MaintenanceSuite, "PerEndpoint", "Maintenance on one endpoint leaves others serving", 2, s =>
                    {
                        ApiEndpoint a = V6IntKit.Endpoint("ep-a", "o1", "/a");
                        a.Maintenance = new MaintenancePolicy { Enabled = true };
                        ApiEndpoint b = V6IntKit.Endpoint("ep-b", "o2", "/b");
                        s.Endpoints.Clear();
                        s.Endpoints.Add(a);
                        s.Endpoints.Add(b);
                    }, async h =>
                    {
                        V6IntKit.Status(503, await V6IntKit.GetAsync(h, "/a").ConfigureAwait(false), "maintenance endpoint");
                        V6IntKit.ServedBy("o2", await V6IntKit.GetAsync(h, "/b").ConfigureAwait(false), "other endpoint");
                        Check.Equal(0, h.Origins[0].RequestCount, "maintenance origin untouched");
                    }),

                    M("PrecedesAuthentication", "Maintenance answers before authentication (no 401)",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true },
                        async h =>
                        {
                            V6IntKit.Status(503, await V6IntKit.GetAsync(h, "/api/secure").ConfigureAwait(false), "503 not 401");
                        }),

                    M("PrecedesRateLimit", "Maintenance answers before rate limiting consumes permits",
                        ep =>
                        {
                            ep.Maintenance = new MaintenancePolicy { Enabled = true };
                            ep.RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 1, WindowSeconds = 3600 };
                        },
                        async h =>
                        {
                            for (int i = 0; i < 3; i++)
                                V6IntKit.Status(503, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "maintenance " + i);
                            h.Settings.Endpoints[0].Maintenance.Enabled = false;
                            V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "first permit still available");
                        }),

                    M("ResponseRulesAndCors", "Response header rules and CORS decorate the maintenance response",
                        ep =>
                        {
                            ep.Maintenance = new MaintenancePolicy { Enabled = true, Body = "x" };
                            ep.HeaderRules.Add(new HeaderRule(HeaderRulePhaseEnum.Response, HeaderRuleActionEnum.Set, "X-Maint", "{endpoint}"));
                            ep.Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "https://app.example.com" } };
                        },
                        async h =>
                        {
                            V6Response r = await V6IntKit.GetAsync(h, "/api/users", "Origin", "https://app.example.com").ConfigureAwait(false);
                            V6IntKit.Status(503, r, "maintenance");
                            Check.Equal("ep1", r.Header("X-Maint"), "response rule");
                            Check.Equal("https://app.example.com", r.Header("Access-Control-Allow-Origin"), "CORS");
                        }),

                    M("NoMatchStill400", "Maintenance does not change unmatched routes (400)",
                        ep => ep.Maintenance = new MaintenancePolicy { Enabled = true },
                        async h =>
                        {
                            V6IntKit.Status(400, await V6IntKit.GetAsync(h, "/not-routed").ConfigureAwait(false), "no endpoint");
                        }),
                }
            );
        }

        #endregion

        #region Error-Templates

        private static TestCaseDescriptor T(string caseId, string name, Action<SwitchboardSettings> configure, Func<ProxyHarness, Task> body)
        {
            return V6IntKit.Case(TemplatesSuite, caseId, name, 1, configure, body);
        }

        private static Action<SwitchboardSettings> WithTemplates(Action<ApiEndpoint>? mutate, params ErrorResponseTemplate[] templates)
        {
            return s =>
            {
                V6IntKit.Single(mutate)(s);
                foreach (ErrorResponseTemplate t in templates) s.ErrorResponses.Add(t);
            };
        }

        private const string StdJson = "{\"code\":{status},\"err\":\"{error}\",\"msg\":\"{message}\",\"desc\":\"{description}\",\"rid\":\"{request_id}\"}";

        private static void AssertStdJson(V6Response r, int status, string error, string label)
        {
            V6IntKit.Status(status, r, label);
            Check.Contains(r.Header("Content-Type") ?? "", "application/problem+json", label + " content type");
            Check.Equal(status.ToString(), V6IntKit.JsonString(r.Body, "code"), label + " code");
            Check.Equal(error, V6IntKit.JsonString(r.Body, "err"), label + " err");
            Check.True(!String.IsNullOrEmpty(V6IntKit.JsonString(r.Body, "msg")), label + " msg present");
            Check.Equal(r.Header("x-sb-request-id"), V6IntKit.JsonString(r.Body, "rid"), label + " rid matches header");
        }

        /// <summary>
        /// Error response template suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor ErrorTemplateSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: TemplatesSuite,
                displayName: "V6 Integration: Error Response Templates",
                cases: new List<TestCaseDescriptor>
                {
                    T("DefaultJsonShape", "Without templates errors use the standard JSON shape", V6IntKit.Single(null), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/not-routed").ConfigureAwait(false);
                        V6IntKit.Status(400, r, "no endpoint");
                        Check.Contains(r.Header("Content-Type") ?? "", "application/json", "content type");
                        Check.Equal("BadRequest", V6IntKit.JsonString(r.Body, "Error"), "Error");
                        Check.Equal("400", V6IntKit.JsonString(r.Body, "StatusCode"), "StatusCode");
                        Check.Contains(V6IntKit.JsonString(r.Body, "Message") ?? "", "unable to discern", "Message");
                        Check.Equal("No matching API endpoint found", V6IntKit.JsonString(r.Body, "Description"), "Description");
                    }),

                    T("Template400", "400 (no matching endpoint) renders the 400 template",
                        WithTemplates(null, new ErrorResponseTemplate(400, "application/problem+json", StdJson)), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/not-routed").ConfigureAwait(false);
                        AssertStdJson(r, 400, "BadRequest", "400");
                        Check.Equal("No matching API endpoint found", V6IntKit.JsonString(r.Body, "desc"), "desc");
                    }),

                    T("Template403", "403 (IP filter) renders the 403 template",
                        WithTemplates(ep => ep.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "127.0.0.1" } },
                            new ErrorResponseTemplate(403, "application/problem+json", StdJson)), async h =>
                    {
                        AssertStdJson(await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), 403, "Forbidden", "403");
                    }),

                    T("Template429", "429 (rate limit) renders the 429 template and keeps Retry-After",
                        WithTemplates(ep => ep.RateLimit = new RateLimitPolicy { Enabled = true, PermitLimit = 1, WindowSeconds = 3600 },
                            new ErrorResponseTemplate(429, "application/problem+json", StdJson)), async h =>
                    {
                        V6IntKit.Status(200, await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), "first");
                        V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        AssertStdJson(r, 429, "SlowDown", "429");
                        Check.True(r.Header("Retry-After") != null, "Retry-After kept");
                        Check.Contains(V6IntKit.JsonString(r.Body, "desc") ?? "", "Rate limit exceeded", "desc");
                    }),

                    T("Template502", "502 (no origin available) renders the 502 template",
                        WithTemplates(ep => ep.OriginServers = new List<string> { "ghost-origin" },
                            new ErrorResponseTemplate(502, "application/problem+json", StdJson)), async h =>
                    {
                        AssertStdJson(await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), 502, "BadGateway", "502");
                    }),

                    T("Template503", "503 (maintenance) renders the 503 template",
                        WithTemplates(ep => ep.Maintenance = new MaintenancePolicy { Enabled = true },
                            new ErrorResponseTemplate(503, "application/problem+json", StdJson)), async h =>
                    {
                        AssertStdJson(await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false), 503, "ServiceUnavailable", "503");
                    }),

                    T("Template504", "504 (origin response-headers timeout) renders the 504 template",
                        WithTemplates(ep => ep.Timeouts = new TimeoutPolicy { ResponseHeadersTimeoutMs = 300 },
                            new ErrorResponseTemplate(504, "application/problem+json", StdJson)), async h =>
                    {
                        h.Origins[0].ArtificialDelayMs = 3000;
                        V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        AssertStdJson(r, 504, "GatewayTimeout", "504");
                        Check.Contains(V6IntKit.JsonString(r.Body, "desc") ?? "", "timeout", "desc mentions timeout");
                    }),

                    T("Template401", "401 (callback authentication failure) renders the 401 template",
                        WithTemplates(null, new ErrorResponseTemplate(401, "text/plain", "{status} {error}")), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/api/secure").ConfigureAwait(false);
                        V6IntKit.Status(401, r, "unauthenticated");
                        Check.Equal("401 AuthenticationFailed", r.Body, "template");
                    }),

                    T("NonMatchingStatusDefault", "A status without a template keeps the default JSON",
                        WithTemplates(null, new ErrorResponseTemplate(404, "text/plain", "nope"), new ErrorResponseTemplate(503, "text/plain", "nope")), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/not-routed").ConfigureAwait(false);
                        V6IntKit.Status(400, r, "no endpoint");
                        Check.Contains(r.Header("Content-Type") ?? "", "application/json", "default content type");
                        Check.Equal("BadRequest", V6IntKit.JsonString(r.Body, "Error"), "default Error");
                    }),

                    T("LastTemplateWins", "When two templates target the same status the last one wins",
                        WithTemplates(null, new ErrorResponseTemplate(400, "text/plain", "first"), new ErrorResponseTemplate(400, "text/plain", "second")), async h =>
                    {
                        Check.Equal("second", (await V6IntKit.GetAsync(h, "/not-routed").ConfigureAwait(false)).Body, "last template");
                    }),

                    T("PlainTextNoEscaping", "Non-JSON templates insert values without JSON escaping",
                        WithTemplates(null, new ErrorResponseTemplate(400, "text/plain", "[{header:X-Evil}]")), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/not-routed", "X-Evil", "a\"b\\c").ConfigureAwait(false);
                        Check.Contains(r.Header("Content-Type") ?? "", "text/plain", "content type");
                        Check.Equal("[a\"b\\c]", r.Body, "raw value");
                    }),

                    T("JsonEscaping", "JSON templates escape inserted values so the document stays valid",
                        WithTemplates(null, new ErrorResponseTemplate(400, "application/json", "{\"evil\":\"{header:X-Evil}\",\"q\":\"{query:q}\",\"path\":\"{path}\"}")), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/not-routed?q=%22%7D%2C%22x", "X-Evil", "a\"b\\c</script>").ConfigureAwait(false);
                        V6IntKit.Status(400, r, "no endpoint");
                        Check.Equal("a\"b\\c</script>", V6IntKit.JsonString(r.Body, "evil"), "escaped header round-trips");
                        Check.Equal("%22%7D%2C%22x", V6IntKit.JsonString(r.Body, "q"), "query values are inserted raw (not URL-decoded), so they cannot break the JSON");
                        Check.Equal("/not-routed", V6IntKit.JsonString(r.Body, "path"), "path");
                    }),

                    T("JsonContentTypeVariant", "Any content type containing 'json' enables escaping",
                        WithTemplates(null, new ErrorResponseTemplate(400, "application/vnd.api+json; charset=utf-8", "{\"e\":\"{header:X-Evil}\"}")), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/not-routed", "X-Evil", "quote\"here").ConfigureAwait(false);
                        Check.Contains(r.Header("Content-Type") ?? "", "application/vnd.api+json", "content type");
                        Check.Equal("quote\"here", V6IntKit.JsonString(r.Body, "e"), "escaped");
                    }),

                    T("RequestFactsVariables", "Templates can use request facts: {client_ip}, {method}, {host}, {endpoint}",
                        WithTemplates(ep => ep.IpFilter = new IpFilterPolicy { Enabled = true, Mode = IpFilterModeEnum.Deny, Cidrs = new List<string> { "127.0.0.0/8" } },
                            new ErrorResponseTemplate(403, "text/plain", "{client_ip} {method} {host} {endpoint} {path}")), async h =>
                    {
                        V6Response r = await V6IntKit.GetHostAsync(h, "gw.example.com", "/api/users").ConfigureAwait(false);
                        Check.Equal("127.0.0.1 GET gw.example.com ep1 /api/users", r.Body, "facts");
                    }),

                    T("UnknownVariableLiteral", "Unknown template variables are left as-is",
                        WithTemplates(null, new ErrorResponseTemplate(400, "text/plain", "{status}{bogus}")), async h =>
                    {
                        Check.Equal("400{bogus}", (await V6IntKit.GetAsync(h, "/not-routed").ConfigureAwait(false)).Body, "literal");
                    }),

                    T("EmptyBodyTemplate", "An empty-body template returns the status with an empty body",
                        WithTemplates(null, new ErrorResponseTemplate(400, "text/plain", "")), async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/not-routed").ConfigureAwait(false);
                        V6IntKit.Status(400, r, "status kept");
                        Check.Equal("", r.Body, "empty");
                    }),

                    T("LiveUpdate", "Templates added to live settings apply on the next error", V6IntKit.Single(null), async h =>
                    {
                        Check.Equal("BadRequest", V6IntKit.JsonString((await V6IntKit.GetAsync(h, "/not-routed").ConfigureAwait(false)).Body, "Error"), "before");
                        h.Settings.ErrorResponses = new List<ErrorResponseTemplate> { new ErrorResponseTemplate(400, "text/plain", "live {status}") };
                        Check.Equal("live 400", (await V6IntKit.GetAsync(h, "/not-routed").ConfigureAwait(false)).Body, "after");
                    }),

                    T("OriginErrorsNotTemplated", "Errors returned by the origin are proxied verbatim, not templated",
                        WithTemplates(null, new ErrorResponseTemplate(503, "text/plain", "templated")), async h =>
                    {
                        h.Origins[0].ForcedStatusCode = 503;
                        V6Response r = await V6IntKit.GetAsync(h, "/api/users").ConfigureAwait(false);
                        V6IntKit.Status(503, r, "origin status");
                        Check.Equal("o1", r.OriginId, "from origin");
                        Check.Contains(r.Body, "\"server\"", "origin body");
                        Check.False(r.Body == "templated", "not templated");
                    }),

                    T("TemplateKeepsRequestIdHeader", "Templated errors still carry x-sb-request-id and CORS from the global policy",
                        s =>
                        {
                            WithTemplates(null, new ErrorResponseTemplate(400, "text/plain", "{request_id}"))(s);
                            s.Cors = new CorsPolicy { Enabled = true, AllowedOrigins = new List<string> { "*" } };
                        }, async h =>
                    {
                        V6Response r = await V6IntKit.GetAsync(h, "/not-routed", "Origin", "https://x.example").ConfigureAwait(false);
                        Check.Equal(r.Header("x-sb-request-id"), r.Body, "body is the request id");
                        Check.Equal("*", r.Header("Access-Control-Allow-Origin"), "CORS");
                    }),
                }
            );
        }

        #endregion
    }
}
