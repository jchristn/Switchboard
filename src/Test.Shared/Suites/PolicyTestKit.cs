namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Threading.Tasks;

    using Switchboard.Core.Policies;
    using Touchstone.Core;

    /// <summary>
    /// Shared builders for the v6 policy test suites.
    /// </summary>
    public static class PolicyTestKit
    {
        /// <summary>
        /// Build a synchronous test case.
        /// </summary>
        /// <param name="suiteId">Suite identifier.</param>
        /// <param name="caseId">Case identifier.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="body">Body.</param>
        /// <returns>Case descriptor.</returns>
        public static TestCaseDescriptor Case(string suiteId, string caseId, string displayName, Action body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: _ =>
                {
                    body();
                    return Task.CompletedTask;
                });
        }

        /// <summary>
        /// Build an asynchronous test case.
        /// </summary>
        /// <param name="suiteId">Suite identifier.</param>
        /// <param name="caseId">Case identifier.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="body">Body.</param>
        /// <returns>Case descriptor.</returns>
        public static TestCaseDescriptor AsyncCase(string suiteId, string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(
                suiteId: suiteId,
                caseId: caseId,
                displayName: displayName,
                executeAsync: _ => body());
        }

        /// <summary>
        /// Build a header collection from alternating name/value strings.
        /// </summary>
        /// <param name="pairs">Name, value, name, value, ...</param>
        /// <returns>Headers.</returns>
        public static NameValueCollection Nvc(params string[] pairs)
        {
            NameValueCollection ret = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) ret.Add(pairs[i], pairs[i + 1]);
            return ret;
        }

        /// <summary>
        /// Build request facts.
        /// </summary>
        /// <param name="headers">Headers; may be null.</param>
        /// <param name="query">Query; may be null.</param>
        /// <param name="clientIp">Client IP; may be null.</param>
        /// <returns>Facts.</returns>
        public static RequestFacts Facts(NameValueCollection? headers = null, NameValueCollection? query = null, string? clientIp = "203.0.113.7")
        {
            return new RequestFacts
            {
                Method = "GET",
                Path = "/api/items/42",
                Host = "api.example.com",
                Scheme = "https",
                Headers = headers ?? Nvc(),
                Query = query ?? Nvc(),
                ClientIp = clientIp,
                PeerIp = "10.0.0.1",
                RequestId = "req-1",
                EndpointId = "ep-1",
                OriginId = "origin-1",
                Identity = "alice"
            };
        }

        /// <summary>
        /// Build a deterministic clock that can be advanced.
        /// </summary>
        public sealed class ManualClock
        {
            /// <summary>
            /// Current time.
            /// </summary>
            public DateTime Now { get; set; } = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

            /// <summary>
            /// Advance by seconds.
            /// </summary>
            /// <param name="seconds">Seconds.</param>
            public void Advance(double seconds)
            {
                Now = Now.AddSeconds(seconds);
            }

            /// <summary>
            /// Clock function.
            /// </summary>
            /// <returns>Function.</returns>
            public Func<DateTime> Func()
            {
                return () => Now;
            }
        }

        /// <summary>
        /// Join list entries for messages.
        /// </summary>
        /// <param name="items">Items.</param>
        /// <returns>Joined text.</returns>
        public static string Join(IEnumerable<string> items)
        {
            return String.Join(" | ", items);
        }
    }
}
