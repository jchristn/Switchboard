namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;

    using Switchboard.Core.Policies;
    using Touchstone.Core;

    /// <summary>
    /// Network-free unit tests for <see cref="CorsEvaluator"/> and <see cref="CorsPolicy"/>.
    /// </summary>
    public static class V6CorsUnitSuites
    {
        #region Private-Members

        private const string SuiteId = "V6Unit_Cors";
        private const string VaryPreflight = "Origin, Access-Control-Request-Method, Access-Control-Request-Headers";
        private const string App = "https://app.example.com";

        #endregion

        #region Public-Members

        /// <summary>
        /// All CORS unit suites.
        /// </summary>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get { return new List<TestSuiteDescriptor> { Suite() }; }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the CORS unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Suite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // ---- CorsPolicy defaults ----

            cases.Add(C("PolicyDefaults", "CorsPolicy defaults: disabled, no origins, standard methods, '*' headers, 600s max-age", () =>
            {
                CorsPolicy p = new CorsPolicy();
                Check.False(p.Enabled, "disabled");
                Check.Equal(0, p.AllowedOrigins.Count, "no origins");
                Check.Equal("GET,HEAD,POST,PUT,PATCH,DELETE,OPTIONS", String.Join(",", p.AllowedMethods), "methods");
                Check.Equal("*", String.Join(",", p.AllowedHeaders), "headers");
                Check.Equal(0, p.ExposedHeaders.Count, "exposed");
                Check.False(p.AllowCredentials, "credentials");
                Check.Equal(600, p.MaxAgeSeconds, "max-age");
            }));

            cases.Add(C("PolicyNullListsBecomeEmpty", "Setting CorsPolicy lists to null yields empty lists", () =>
            {
                CorsPolicy p = new CorsPolicy { AllowedOrigins = null!, AllowedMethods = null!, AllowedHeaders = null!, ExposedHeaders = null! };
                Check.Equal(0, p.AllowedOrigins.Count + p.AllowedMethods.Count + p.AllowedHeaders.Count + p.ExposedHeaders.Count, "all empty");
            }));

            cases.Add(C("PolicyMaxAgeClamped", "MaxAgeSeconds is clamped to 0..86400", () =>
            {
                Check.Equal(0, new CorsPolicy { MaxAgeSeconds = -5 }.MaxAgeSeconds, "below min");
                Check.Equal(86400, new CorsPolicy { MaxAgeSeconds = 100000 }.MaxAgeSeconds, "above max");
                Check.Equal(86400, new CorsPolicy { MaxAgeSeconds = 86400 }.MaxAgeSeconds, "at max");
                Check.Equal(1, new CorsPolicy { MaxAgeSeconds = 1 }.MaxAgeSeconds, "one");
            }));

            // ---- IsPreflight ----

            cases.Add(C("PreflightTrue", "OPTIONS with Origin and Access-Control-Request-Method is a preflight", () =>
            {
                Check.True(CorsEvaluator.IsPreflight("OPTIONS", PolicyTestKit.Nvc("Origin", App, "Access-Control-Request-Method", "PUT")), "preflight");
            }));

            cases.Add(C("PreflightMethodCaseInsensitive", "The OPTIONS method comparison is case-insensitive", () =>
            {
                Check.True(CorsEvaluator.IsPreflight("options", PolicyTestKit.Nvc("origin", App, "access-control-request-method", "PUT")), "lower-case");
            }));

            cases.Add(C("PreflightNotOptions", "Non-OPTIONS methods are never preflights", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Origin", App, "Access-Control-Request-Method", "PUT");
                Check.False(CorsEvaluator.IsPreflight("GET", h), "GET");
                Check.False(CorsEvaluator.IsPreflight("POST", h), "POST");
                Check.False(CorsEvaluator.IsPreflight(null, h), "null method");
                Check.False(CorsEvaluator.IsPreflight("", h), "empty method");
            }));

            cases.Add(C("PreflightMissingOrigin", "OPTIONS without Origin is not a preflight", () =>
            {
                Check.False(CorsEvaluator.IsPreflight("OPTIONS", PolicyTestKit.Nvc("Access-Control-Request-Method", "PUT")), "missing");
                Check.False(CorsEvaluator.IsPreflight("OPTIONS", PolicyTestKit.Nvc("Origin", "", "Access-Control-Request-Method", "PUT")), "empty");
            }));

            cases.Add(C("PreflightMissingRequestMethod", "OPTIONS without Access-Control-Request-Method is not a preflight", () =>
            {
                Check.False(CorsEvaluator.IsPreflight("OPTIONS", PolicyTestKit.Nvc("Origin", App)), "missing");
                Check.False(CorsEvaluator.IsPreflight("OPTIONS", PolicyTestKit.Nvc("Origin", App, "Access-Control-Request-Method", "")), "empty");
            }));

            cases.Add(C("PreflightNullHeaders", "OPTIONS with null headers is not a preflight", () =>
            {
                Check.False(CorsEvaluator.IsPreflight("OPTIONS", null), "null headers");
            }));

            // ---- IsOriginAllowed ----

            cases.Add(C("OriginNullPolicy", "A null policy permits nothing", () =>
            {
                Check.False(CorsEvaluator.IsOriginAllowed(null, App), "null policy");
            }));

            cases.Add(C("OriginDisabledPolicy", "A disabled policy permits nothing, even '*'", () =>
            {
                CorsPolicy p = new CorsPolicy { Enabled = false, AllowedOrigins = new List<string> { "*" } };
                Check.False(CorsEvaluator.IsOriginAllowed(p, App), "disabled");
            }));

            cases.Add(C("OriginEmptyList", "An enabled policy with no origins permits nothing", () =>
            {
                Check.False(CorsEvaluator.IsOriginAllowed(Policy(), App), "empty list");
            }));

            cases.Add(C("OriginNullOrBlank", "A null, empty, or whitespace request origin is never permitted", () =>
            {
                CorsPolicy p = Policy("*");
                Check.False(CorsEvaluator.IsOriginAllowed(p, null), "null");
                Check.False(CorsEvaluator.IsOriginAllowed(p, ""), "empty");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "   "), "whitespace");
            }));

            cases.Add(C("OriginStar", "'*' permits any origin, including 'null'", () =>
            {
                CorsPolicy p = Policy("*");
                Check.True(CorsEvaluator.IsOriginAllowed(p, App), "app");
                Check.True(CorsEvaluator.IsOriginAllowed(p, "http://localhost:3000"), "localhost");
                Check.True(CorsEvaluator.IsOriginAllowed(p, "null"), "opaque origin");
            }));

            cases.Add(C("OriginExact", "An exact origin is permitted", () =>
            {
                Check.True(CorsEvaluator.IsOriginAllowed(Policy(App), App), "exact");
            }));

            cases.Add(C("OriginExactCaseInsensitive", "Exact origin comparison is case-insensitive", () =>
            {
                Check.True(CorsEvaluator.IsOriginAllowed(Policy("HTTPS://App.Example.COM"), App), "upper-case policy");
                Check.True(CorsEvaluator.IsOriginAllowed(Policy(App), "https://APP.example.com"), "upper-case origin");
            }));

            cases.Add(C("OriginTrimmed", "Policy entries and the request origin are trimmed; a trailing slash on the entry is ignored", () =>
            {
                Check.True(CorsEvaluator.IsOriginAllowed(Policy("  " + App + "  "), App), "entry whitespace");
                Check.True(CorsEvaluator.IsOriginAllowed(Policy(App + "/"), App), "entry trailing slash");
                Check.True(CorsEvaluator.IsOriginAllowed(Policy(App), " " + App + " "), "origin whitespace");
            }));

            cases.Add(C("OriginExactRejects", "Exact entries reject other schemes, ports, hosts, and subdomains", () =>
            {
                CorsPolicy p = Policy(App);
                Check.False(CorsEvaluator.IsOriginAllowed(p, "http://app.example.com"), "scheme");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "https://app.example.com:8443"), "port");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "https://evil.example.com"), "other host");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "https://x.app.example.com"), "subdomain");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "https://app.example.com.evil.com"), "suffix attack");
            }));

            cases.Add(C("OriginBlankEntriesSkipped", "Blank policy entries are skipped", () =>
            {
                CorsPolicy p = Policy("", "  ", App);
                Check.True(CorsEvaluator.IsOriginAllowed(p, App), "listed origin still permitted");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "https://other.com"), "others rejected");
            }));

            cases.Add(C("OriginMultipleEntries", "Any matching entry permits the origin", () =>
            {
                CorsPolicy p = Policy("https://a.com", "https://b.com");
                Check.True(CorsEvaluator.IsOriginAllowed(p, "https://b.com"), "second entry");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "https://c.com"), "unlisted");
            }));

            cases.Add(C("OriginNullLiteral", "The opaque 'null' origin is permitted only when listed", () =>
            {
                Check.False(CorsEvaluator.IsOriginAllowed(Policy(App), "null"), "not listed");
                Check.True(CorsEvaluator.IsOriginAllowed(Policy("null"), "null"), "listed");
            }));

            cases.Add(C("WildcardSubdomain", "A wildcard entry permits a subdomain", () =>
            {
                Check.True(CorsEvaluator.IsOriginAllowed(Policy("https://*.example.com"), App), "subdomain");
            }));

            cases.Add(C("WildcardMultiLevel", "A wildcard entry permits multi-level subdomains (like HostMatcher)", () =>
            {
                Check.True(CorsEvaluator.IsOriginAllowed(Policy("https://*.example.com"), "https://a.b.example.com"), "multi-level");
            }));

            cases.Add(C("WildcardCaseInsensitive", "Wildcard comparison is case-insensitive", () =>
            {
                Check.True(CorsEvaluator.IsOriginAllowed(Policy("HTTPS://*.EXAMPLE.COM"), "https://App.Example.com"), "case");
            }));

            cases.Add(C("WildcardRejectsApex", "A wildcard entry does not permit the apex domain", () =>
            {
                Check.False(CorsEvaluator.IsOriginAllowed(Policy("https://*.example.com"), "https://example.com"), "apex");
            }));

            cases.Add(C("WildcardRejectsScheme", "A wildcard entry requires the same scheme", () =>
            {
                Check.False(CorsEvaluator.IsOriginAllowed(Policy("https://*.example.com"), "http://app.example.com"), "http");
            }));

            cases.Add(C("WildcardRejectsPort", "A wildcard entry without a port rejects an origin with a port", () =>
            {
                Check.False(CorsEvaluator.IsOriginAllowed(Policy("https://*.example.com"), "https://app.example.com:8443"), "port");
            }));

            cases.Add(C("WildcardWithPort", "A wildcard entry with a port requires that port", () =>
            {
                CorsPolicy p = Policy("https://*.example.com:8443");
                Check.True(CorsEvaluator.IsOriginAllowed(p, "https://app.example.com:8443"), "matching port");
                Check.False(CorsEvaluator.IsOriginAllowed(p, App), "no port");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "https://app.example.com:9443"), "other port");
            }));

            cases.Add(C("WildcardRejectsColonInLabel", "A wildcard never matches a label containing ':'", () =>
            {
                Check.False(CorsEvaluator.IsOriginAllowed(Policy("https://*.example.com"), "https://evil.com:1.example.com"), "colon in middle");
            }));

            cases.Add(C("WildcardRejectsPath", "A wildcard never matches a label containing '/'", () =>
            {
                Check.False(CorsEvaluator.IsOriginAllowed(Policy("https://*.example.com"), "https://evil.com/x.example.com"), "slash in middle");
            }));

            cases.Add(C("WildcardRejectsLookalike", "A wildcard entry rejects look-alike domains", () =>
            {
                CorsPolicy p = Policy("https://*.example.com");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "https://evilexample.com"), "no dot");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "https://app.example.com.evil.com"), "suffix attack");
                Check.False(CorsEvaluator.IsOriginAllowed(p, "https://.example.com"), "empty label");
            }));

            cases.Add(C("WildcardNestedNeverMatches", "An entry with two wildcards never matches", () =>
            {
                Check.False(CorsEvaluator.IsOriginAllowed(Policy("https://*.*.example.com"), "https://a.b.example.com"), "double wildcard");
            }));

            cases.Add(C("WildcardWithoutSchemeNeverMatches", "A wildcard entry without a scheme never matches", () =>
            {
                Check.False(CorsEvaluator.IsOriginAllowed(Policy("*.example.com"), App), "no scheme");
            }));

            cases.Add(C("WildcardTrailingSlash", "A trailing slash on a wildcard entry is ignored", () =>
            {
                Check.True(CorsEvaluator.IsOriginAllowed(Policy("https://*.example.com/"), App), "trailing slash");
            }));

            // ---- BuildPreflightHeaders ----

            cases.Add(C("PreflightNullPolicyVaryOnly", "Null policy: only Vary is returned", () =>
            {
                NameValueCollection r = CorsEvaluator.BuildPreflightHeaders(null, Preflight(App, "PUT", null));
                Check.Equal(1, r.Count, "count");
                Check.Equal(VaryPreflight, r.Get("Vary"), "vary");
            }));

            cases.Add(C("PreflightDisabledVaryOnly", "Disabled policy: only Vary is returned", () =>
            {
                CorsPolicy p = Policy(App);
                p.Enabled = false;
                NameValueCollection r = CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, "PUT", null));
                Check.Equal(1, r.Count, "count");
                Check.Equal(VaryPreflight, r.Get("Vary"), "vary");
            }));

            cases.Add(C("PreflightDisallowedOriginVaryOnly", "Disallowed origin: only Vary is returned so the browser blocks", () =>
            {
                NameValueCollection r = CorsEvaluator.BuildPreflightHeaders(Policy(App), Preflight("https://evil.com", "PUT", "X-A"));
                Check.Equal(1, r.Count, "count");
                Check.Equal<string?>(null, r.Get("Access-Control-Allow-Origin"), "no allow-origin");
                Check.Equal(VaryPreflight, r.Get("Vary"), "vary");
            }));

            cases.Add(C("PreflightNullHeadersVaryOnly", "Null request headers: only Vary is returned", () =>
            {
                NameValueCollection r = CorsEvaluator.BuildPreflightHeaders(Policy("*"), null);
                Check.Equal(1, r.Count, "count");
                Check.Equal(VaryPreflight, r.Get("Vary"), "vary");
            }));

            cases.Add(C("PreflightAllowedDefaults", "Allowed origin with defaults: origin echoed, default methods, requested headers echoed, max-age 600", () =>
            {
                NameValueCollection r = CorsEvaluator.BuildPreflightHeaders(Policy(App), Preflight(App, "PUT", "X-Requested-With, Content-Type"));
                Check.Equal(App, r.Get("Access-Control-Allow-Origin"), "origin");
                Check.Equal("GET, HEAD, POST, PUT, PATCH, DELETE, OPTIONS", r.Get("Access-Control-Allow-Methods"), "methods");
                Check.Equal("X-Requested-With, Content-Type", r.Get("Access-Control-Allow-Headers"), "headers echoed");
                Check.Equal("600", r.Get("Access-Control-Max-Age"), "max-age");
                Check.Equal<string?>(null, r.Get("Access-Control-Allow-Credentials"), "no credentials");
                Check.Equal(VaryPreflight, r.Get("Vary"), "vary present");
            }));

            cases.Add(C("PreflightOriginEchoKeepsRequestCase", "The echoed origin is the (trimmed) request origin", () =>
            {
                NameValueCollection r = CorsEvaluator.BuildPreflightHeaders(Policy("https://*.example.com"), Preflight(" https://Sub.example.com ", "GET", null));
                Check.Equal("https://Sub.example.com", r.Get("Access-Control-Allow-Origin"), "echoed trimmed");
            }));

            cases.Add(C("PreflightStarOriginNoCredentials", "'*' origin without credentials answers '*'", () =>
            {
                NameValueCollection r = CorsEvaluator.BuildPreflightHeaders(Policy("*"), Preflight(App, "GET", null));
                Check.Equal("*", r.Get("Access-Control-Allow-Origin"), "star");
            }));

            cases.Add(C("PreflightStarOriginWithCredentials", "'*' origin with credentials echoes the origin (never '*' with credentials)", () =>
            {
                CorsPolicy p = Policy("*");
                p.AllowCredentials = true;
                NameValueCollection r = CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, "GET", null));
                Check.Equal(App, r.Get("Access-Control-Allow-Origin"), "echoed");
                Check.Equal("true", r.Get("Access-Control-Allow-Credentials"), "credentials");
            }));

            cases.Add(C("PreflightCredentials", "AllowCredentials adds Access-Control-Allow-Credentials: true", () =>
            {
                CorsPolicy p = Policy(App);
                p.AllowCredentials = true;
                Check.Equal("true", CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, "GET", null)).Get("Access-Control-Allow-Credentials"), "credentials");
            }));

            cases.Add(C("PreflightMethodsStarEchoes", "Methods '*' echoes the requested method, upper-cased and trimmed", () =>
            {
                CorsPolicy p = Policy(App);
                p.AllowedMethods = new List<string> { "*" };
                Check.Equal("PATCH", CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, " patch ", null)).Get("Access-Control-Allow-Methods"), "echoed");
            }));

            cases.Add(C("PreflightMethodsStarWithoutRequest", "Methods '*' without a requested method answers '*'", () =>
            {
                CorsPolicy p = Policy(App);
                p.AllowedMethods = new List<string> { "GET", "*" };
                Check.Equal("*", CorsEvaluator.BuildPreflightHeaders(p, PolicyTestKit.Nvc("Origin", App)).Get("Access-Control-Allow-Methods"), "star");
            }));

            cases.Add(C("PreflightMethodsListNormalized", "An explicit method list is trimmed, upper-cased, and joined", () =>
            {
                CorsPolicy p = Policy(App);
                p.AllowedMethods = new List<string> { " get", "post " };
                Check.Equal("GET, POST", CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, "DELETE", null)).Get("Access-Control-Allow-Methods"), "list");
            }));

            cases.Add(C("PreflightMethodsEmpty", "An empty method list omits Access-Control-Allow-Methods", () =>
            {
                CorsPolicy p = Policy(App);
                p.AllowedMethods = new List<string>();
                Check.Equal<string?>(null, CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, "GET", null)).Get("Access-Control-Allow-Methods"), "omitted");
            }));

            cases.Add(C("PreflightHeadersStarNoneRequested", "Headers '*' with no requested headers omits Access-Control-Allow-Headers", () =>
            {
                NameValueCollection r = CorsEvaluator.BuildPreflightHeaders(Policy(App), Preflight(App, "GET", null));
                Check.Equal<string?>(null, r.Get("Access-Control-Allow-Headers"), "omitted");
                NameValueCollection r2 = CorsEvaluator.BuildPreflightHeaders(Policy(App), Preflight(App, "GET", "   "));
                Check.Equal<string?>(null, r2.Get("Access-Control-Allow-Headers"), "omitted for whitespace");
            }));

            cases.Add(C("PreflightHeadersStarTrimmed", "Headers '*' echoes the requested headers trimmed", () =>
            {
                Check.Equal("x-a, x-b", CorsEvaluator.BuildPreflightHeaders(Policy(App), Preflight(App, "GET", "  x-a, x-b  ")).Get("Access-Control-Allow-Headers"), "trimmed");
            }));

            cases.Add(C("PreflightHeadersList", "An explicit header list is trimmed and joined regardless of the request", () =>
            {
                CorsPolicy p = Policy(App);
                p.AllowedHeaders = new List<string> { " X-A", "Content-Type " };
                Check.Equal("X-A, Content-Type", CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, "GET", "X-Other")).Get("Access-Control-Allow-Headers"), "list");
            }));

            cases.Add(C("PreflightHeadersEmpty", "An empty header list omits Access-Control-Allow-Headers", () =>
            {
                CorsPolicy p = Policy(App);
                p.AllowedHeaders = new List<string>();
                Check.Equal<string?>(null, CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, "GET", "X-A")).Get("Access-Control-Allow-Headers"), "omitted");
            }));

            cases.Add(C("PreflightMaxAgeZeroOmitted", "MaxAgeSeconds 0 omits Access-Control-Max-Age", () =>
            {
                CorsPolicy p = Policy(App);
                p.MaxAgeSeconds = 0;
                Check.Equal<string?>(null, CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, "GET", null)).Get("Access-Control-Max-Age"), "omitted");
            }));

            cases.Add(C("PreflightMaxAgeClampedValue", "A clamped MaxAgeSeconds is emitted as 86400", () =>
            {
                CorsPolicy p = Policy(App);
                p.MaxAgeSeconds = 999999;
                Check.Equal("86400", CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, "GET", null)).Get("Access-Control-Max-Age"), "clamped");
            }));

            cases.Add(C("PreflightNoExposeHeaders", "Preflight responses never include Access-Control-Expose-Headers", () =>
            {
                CorsPolicy p = Policy(App);
                p.ExposedHeaders = new List<string> { "X-Total" };
                Check.Equal<string?>(null, CorsEvaluator.BuildPreflightHeaders(p, Preflight(App, "GET", null)).Get("Access-Control-Expose-Headers"), "no expose");
            }));

            cases.Add(C("PreflightResultCaseInsensitive", "The returned collection is case-insensitive", () =>
            {
                NameValueCollection r = CorsEvaluator.BuildPreflightHeaders(Policy(App), Preflight(App, "GET", null));
                Check.Equal(App, r.Get("access-control-allow-origin"), "lower-case lookup");
            }));

            // ---- ApplyToResponse ----

            cases.Add(C("ApplyNullHeadersThrows", "ApplyToResponse throws for null response headers", () =>
            {
                Check.Throws<ArgumentNullException>(() => CorsEvaluator.ApplyToResponse(Policy(App), App, null!), "null");
            }));

            cases.Add(C("ApplyNullPolicyUntouched", "Null policy: response headers (including upstream CORS) are untouched", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Access-Control-Allow-Origin", "*");
                Check.False(CorsEvaluator.ApplyToResponse(null, App, h), "returns false");
                Check.Equal("*", h.Get("Access-Control-Allow-Origin"), "upstream kept");
                Check.Equal<string?>(null, h.Get("Vary"), "no vary added");
            }));

            cases.Add(C("ApplyDisabledUntouched", "Disabled policy: upstream CORS headers are passed through untouched", () =>
            {
                CorsPolicy p = Policy(App);
                p.Enabled = false;
                NameValueCollection h = PolicyTestKit.Nvc("Access-Control-Allow-Origin", "https://upstream", "Access-Control-Allow-Credentials", "true");
                Check.False(CorsEvaluator.ApplyToResponse(p, App, h), "returns false");
                Check.Equal("https://upstream", h.Get("Access-Control-Allow-Origin"), "upstream kept");
                Check.Equal("true", h.Get("Access-Control-Allow-Credentials"), "credentials kept");
                Check.Equal<string?>(null, h.Get("Vary"), "no vary added");
            }));

            cases.Add(C("ApplyAllowed", "Allowed origin: Access-Control-Allow-Origin set and Vary: Origin added", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                Check.True(CorsEvaluator.ApplyToResponse(Policy(App), App, h), "returns true");
                Check.Equal(App, h.Get("Access-Control-Allow-Origin"), "origin");
                Check.Equal("Origin", h.Get("Vary"), "vary");
                Check.Equal<string?>(null, h.Get("Access-Control-Allow-Credentials"), "no credentials");
                Check.Equal<string?>(null, h.Get("Access-Control-Expose-Headers"), "no expose");
            }));

            cases.Add(C("ApplyReplacesUpstream", "Enabled policy replaces upstream Allow-Origin, Allow-Credentials, and Expose-Headers", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc(
                    "Access-Control-Allow-Origin", "*",
                    "Access-Control-Allow-Credentials", "true",
                    "Access-Control-Expose-Headers", "X-Upstream");
                CorsPolicy p = Policy(App);
                p.ExposedHeaders = new List<string> { "X-Total" };
                CorsEvaluator.ApplyToResponse(p, App, h);
                Check.Equal(App, h.Get("Access-Control-Allow-Origin"), "single replaced origin");
                Check.Equal<string?>(null, h.Get("Access-Control-Allow-Credentials"), "upstream credentials removed");
                Check.Equal("X-Total", h.Get("Access-Control-Expose-Headers"), "expose replaced");
            }));

            cases.Add(C("ApplyDisallowedStripsUpstream", "Disallowed origin: upstream CORS headers removed, Vary added, returns false", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Access-Control-Allow-Origin", "*", "Access-Control-Allow-Credentials", "true", "Access-Control-Expose-Headers", "X-A");
                Check.False(CorsEvaluator.ApplyToResponse(Policy(App), "https://evil.com", h), "returns false");
                Check.Equal<string?>(null, h.Get("Access-Control-Allow-Origin"), "origin removed");
                Check.Equal<string?>(null, h.Get("Access-Control-Allow-Credentials"), "credentials removed");
                Check.Equal<string?>(null, h.Get("Access-Control-Expose-Headers"), "expose removed");
                Check.Equal("Origin", h.Get("Vary"), "vary");
            }));

            cases.Add(C("ApplyNoRequestOrigin", "No request Origin: nothing added except Vary", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                Check.False(CorsEvaluator.ApplyToResponse(Policy("*"), null, h), "returns false");
                Check.Equal<string?>(null, h.Get("Access-Control-Allow-Origin"), "no origin");
                Check.Equal("Origin", h.Get("Vary"), "vary");
            }));

            cases.Add(C("ApplyStarNoCredentials", "'*' policy without credentials answers '*'", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc();
                CorsEvaluator.ApplyToResponse(Policy("*"), App, h);
                Check.Equal("*", h.Get("Access-Control-Allow-Origin"), "star");
            }));

            cases.Add(C("ApplyStarWithCredentials", "'*' policy with credentials echoes the origin", () =>
            {
                CorsPolicy p = Policy("*");
                p.AllowCredentials = true;
                NameValueCollection h = PolicyTestKit.Nvc();
                CorsEvaluator.ApplyToResponse(p, App, h);
                Check.Equal(App, h.Get("Access-Control-Allow-Origin"), "echoed");
                Check.Equal("true", h.Get("Access-Control-Allow-Credentials"), "credentials");
            }));

            cases.Add(C("ApplyExposedHeadersJoined", "Exposed headers are trimmed and joined", () =>
            {
                CorsPolicy p = Policy(App);
                p.ExposedHeaders = new List<string> { " X-Total", "X-Page " };
                NameValueCollection h = PolicyTestKit.Nvc();
                CorsEvaluator.ApplyToResponse(p, App, h);
                Check.Equal("X-Total, X-Page", h.Get("Access-Control-Expose-Headers"), "joined");
            }));

            cases.Add(C("ApplyLeavesOtherHeaders", "Non-CORS headers and Allow-Methods from the origin are left alone", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Content-Type", "application/json", "Access-Control-Allow-Methods", "GET");
                CorsEvaluator.ApplyToResponse(Policy(App), App, h);
                Check.Equal("application/json", h.Get("Content-Type"), "content-type");
                Check.Equal("GET", h.Get("Access-Control-Allow-Methods"), "allow-methods untouched");
            }));

            cases.Add(C("VaryMergeAppends", "Vary merging appends Origin to an existing Vary", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Vary", "Accept-Encoding");
                CorsEvaluator.ApplyToResponse(Policy(App), App, h);
                Check.Equal("Accept-Encoding, Origin", h.Get("Vary"), "appended");
            }));

            cases.Add(C("VaryMergeNoDuplicate", "Vary merging does not duplicate Origin (case-insensitive)", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Vary", "Accept, origin");
                CorsEvaluator.ApplyToResponse(Policy(App), App, h);
                Check.Equal("Accept, origin", h.Get("Vary"), "unchanged");
            }));

            cases.Add(C("VaryMergeStar", "Vary: * is left unchanged", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Vary", "*");
                CorsEvaluator.ApplyToResponse(Policy(App), App, h);
                Check.Equal("*", h.Get("Vary"), "unchanged");
            }));

            cases.Add(C("VaryMergeSingleValue", "Vary merging leaves a single Vary value", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Vary", "Accept-Encoding");
                CorsEvaluator.ApplyToResponse(Policy(App), App, h);
                string[]? values = h.GetValues("Vary");
                Check.True(values != null && values.Length == 1, "single Vary entry");
            }));

            cases.Add(C("VaryMergeEmptyExisting", "An empty existing Vary is replaced by Origin", () =>
            {
                NameValueCollection h = PolicyTestKit.Nvc("Vary", "");
                CorsEvaluator.ApplyToResponse(Policy(App), App, h);
                Check.Equal("Origin", h.Get("Vary"), "replaced");
            }));

            // ---- Validate ----

            cases.Add(C("ValidateNull", "Validate accepts null", () =>
            {
                Check.Equal(0, CorsEvaluator.Validate(null).Count, "no errors");
            }));

            cases.Add(C("ValidateDefaults", "Validate accepts the default policy", () =>
            {
                Check.Equal(0, CorsEvaluator.Validate(new CorsPolicy()).Count, "no errors");
            }));

            cases.Add(C("ValidateGood", "Validate accepts exact, wildcard, and '*' origins", () =>
            {
                List<string> errors = CorsEvaluator.Validate(Policy(App, "https://*.example.com", "http://localhost:3000", "*"));
                Check.Equal(0, errors.Count, "no errors: " + PolicyTestKit.Join(errors));
            }));

            cases.Add(C("ValidateCredentialsWithStar", "Validate rejects AllowCredentials combined with '*'", () =>
            {
                CorsPolicy p = Policy(" * ");
                p.AllowCredentials = true;
                List<string> errors = CorsEvaluator.Validate(p);
                Check.Equal(1, errors.Count, "one error");
                Check.Contains(errors[0], "AllowCredentials", "message");
            }));

            cases.Add(C("ValidateCredentialsWithExplicit", "Validate accepts AllowCredentials with explicit origins", () =>
            {
                CorsPolicy p = Policy(App);
                p.AllowCredentials = true;
                Check.Equal(0, CorsEvaluator.Validate(p).Count, "no errors");
            }));

            cases.Add(C("ValidateEmptyEntry", "Validate rejects empty origin entries", () =>
            {
                List<string> errors = CorsEvaluator.Validate(Policy(App, " "));
                Check.Equal(1, errors.Count, "one error");
                Check.Contains(errors[0], "empty entry", "message");
            }));

            cases.Add(C("ValidateMissingScheme", "Validate rejects origins without a scheme", () =>
            {
                List<string> errors = CorsEvaluator.Validate(Policy("app.example.com"));
                Check.Equal(1, errors.Count, "one error");
                Check.Contains(errors[0], "scheme", "message");
                Check.Contains(errors[0], "app.example.com", "names the origin");
            }));

            cases.Add(C("ValidateWildcardMissingScheme", "Validate rejects a wildcard without a scheme", () =>
            {
                List<string> errors = CorsEvaluator.Validate(Policy("*.example.com"));
                Check.Equal(1, errors.Count, "one error");
                Check.Contains(errors[0], "scheme", "message");
            }));

            cases.Add(C("ValidateDoubleWildcard", "Validate rejects more than one wildcard", () =>
            {
                List<string> errors = CorsEvaluator.Validate(Policy("https://*.*.example.com"));
                Check.Equal(1, errors.Count, "one error");
                Check.Contains(errors[0], "at most one", "message");
            }));

            cases.Add(C("ValidateNonLabelWildcard", "Validate rejects a wildcard that is not a leading label", () =>
            {
                List<string> errors = CorsEvaluator.Validate(Policy("https://example.*"));
                Check.Equal(1, errors.Count, "one error");
                Check.Contains(errors[0], "wildcard", "message");
            }));

            cases.Add(C("ValidateMultipleErrors", "Validate reports every problem", () =>
            {
                CorsPolicy p = Policy("*", "", "nohost", "https://*.*.x.com");
                p.AllowCredentials = true;
                Check.Equal(4, CorsEvaluator.Validate(p).Count, "four errors");
            }));

            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "v6 CorsEvaluator (unit)",
                cases: cases);
        }

        #endregion

        #region Private-Methods

        private static CorsPolicy Policy(params string[] origins)
        {
            return new CorsPolicy { Enabled = true, AllowedOrigins = new List<string>(origins) };
        }

        private static NameValueCollection Preflight(string origin, string method, string? requestHeaders)
        {
            NameValueCollection h = PolicyTestKit.Nvc("Origin", origin, "Access-Control-Request-Method", method);
            if (requestHeaders != null) h.Add("Access-Control-Request-Headers", requestHeaders);
            return h;
        }

        private static TestCaseDescriptor C(string caseId, string displayName, Action body)
        {
            return PolicyTestKit.Case(SuiteId, caseId, displayName, body);
        }

        #endregion
    }
}
