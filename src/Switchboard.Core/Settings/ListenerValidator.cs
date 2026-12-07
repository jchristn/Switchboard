#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Validates the listener configuration (<c>Listeners</c> and the management listener's bind settings) at startup
    /// and for <c>POST /config/validate</c>. Each rule has its own code. Errors stop startup; warnings are logged.
    /// </summary>
    /// <remarks>Stateless; thread safe.</remarks>
    public static class ListenerValidator
    {
        #region Public-Members

        /// <summary>
        /// Error: a listener has no <c>Id</c>.
        /// </summary>
        public const string CodeIdRequired = "ListenerIdRequired";

        /// <summary>
        /// Error: a listener <c>Id</c> has characters other than letters, digits, <c>-</c>, and <c>_</c>, or is longer
        /// than 64 characters.
        /// </summary>
        public const string CodeIdInvalid = "ListenerIdInvalid";

        /// <summary>
        /// Error: two listeners (HTTP or TCP) have the same <c>Id</c> (compared without regard to case).
        /// </summary>
        public const string CodeIdDuplicate = "ListenerIdDuplicate";

        /// <summary>
        /// Error: a listener port is outside 1 to 65535.
        /// </summary>
        public const string CodePortInvalid = "ListenerPortInvalid";

        /// <summary>
        /// Error: two listeners share an address and port (a wildcard address shares every address).
        /// </summary>
        public const string CodeAddressConflict = "ListenerAddressConflict";

        /// <summary>
        /// Error: the management listener's port is outside 1 to 65535.
        /// </summary>
        public const string CodeManagementPortInvalid = "ManagementPortInvalid";

        /// <summary>
        /// Error: the management listener uses the same port as a gateway listener.
        /// </summary>
        public const string CodeManagementPortConflict = "ManagementPortConflict";

        /// <summary>
        /// Error: endpoints are configured but <c>Listeners.Http</c> is empty, so nothing would be proxied.
        /// </summary>
        public const string CodeHttpListenersRequired = "HttpListenersRequired";

        /// <summary>
        /// Warning: none of an endpoint's listeners exists on this instance, so the endpoint is inactive here.
        /// </summary>
        public const string CodeEndpointListenersNotFound = "EndpointListenersNotFound";

        /// <summary>
        /// Warning: an endpoint names a listener that does not exist on this instance (other listeners it names do).
        /// </summary>
        public const string CodeEndpointListenerNotFound = "EndpointListenerNotFound";

        /// <summary>
        /// Warning: an HTTP listener serves no endpoint.
        /// </summary>
        public const string CodeListenerWithoutEndpoints = "ListenerWithoutEndpoints";

        /// <summary>
        /// The upgrade guide named in errors about the v7 listener changes.
        /// </summary>
        public const string MigrationGuide = "docs/V6_TO_V7_MIGRATION.md";

        /// <summary>
        /// Identifier used for the management listener in issues.
        /// </summary>
        public const string ManagementListenerId = "management";

        #endregion

        #region Private-Members

        private static readonly Regex _IdPattern = new Regex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check whether a string is a valid listener identifier: 1 to 64 letters, digits, <c>-</c>, or <c>_</c>.
        /// </summary>
        /// <param name="id">Identifier; may be null.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidId(string? id)
        {
            return !String.IsNullOrEmpty(id) && _IdPattern.IsMatch(id);
        }

        /// <summary>
        /// Validate the listeners and the management listener's bind settings: identifiers (required, valid, unique
        /// across both lists), ports (1 to 65535), no two listeners on the same address and port, and the management
        /// port differing from every listener port (when the management API is enabled).
        /// </summary>
        /// <param name="listeners">Listeners; null is treated as none.</param>
        /// <param name="management">Management settings; null skips the management checks.</param>
        /// <returns>Errors; empty when the configuration is valid. Never null.</returns>
        public static List<ListenerValidationIssue> Validate(ListenersSettings? listeners, ManagementSettings? management)
        {
            List<ListenerValidationIssue> issues = new List<ListenerValidationIssue>();
            List<ListenerBinding> sockets = new List<ListenerBinding>();
            Dictionary<string, string> ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            List<HttpListenerSettings> http = listeners?.Http ?? new List<HttpListenerSettings>();
            List<TcpListenerSettings> tcp = listeners?.Tcp ?? new List<TcpListenerSettings>();

            for (int i = 0; i < http.Count; i++)
            {
                HttpListenerSettings? l = http[i];
                string path = "Listeners.Http[" + i + "]";
                if (l == null)
                {
                    issues.Add(new ListenerValidationIssue(CodeIdRequired, path + " is null.", null, path));
                    continue;
                }
                CheckId(l.Id, path, ids, issues);
                if (CheckPort(l.Port, l.Id, path, issues))
                    sockets.Add(new ListenerBinding(l.Id ?? path, path, l.Hostname, l.Port));
            }

            for (int i = 0; i < tcp.Count; i++)
            {
                TcpListenerSettings? l = tcp[i];
                string path = "Listeners.Tcp[" + i + "]";
                if (l == null)
                {
                    issues.Add(new ListenerValidationIssue(CodeIdRequired, path + " is null.", null, path));
                    continue;
                }
                CheckId(l.Id, path, ids, issues);
                if (CheckPort(l.Port, l.Id, path, issues))
                    sockets.Add(new ListenerBinding(l.Id ?? path, path, l.IpAddress, l.Port));
            }

            for (int i = 0; i < sockets.Count; i++)
            {
                for (int j = i + 1; j < sockets.Count; j++)
                {
                    if (sockets[i].Port != sockets[j].Port) continue;
                    if (!AddressesOverlap(sockets[i].Address, sockets[j].Address)) continue;
                    issues.Add(new ListenerValidationIssue(
                        CodeAddressConflict,
                        "Listener '" + sockets[j].Id + "' (" + sockets[j].Path + ") binds " + sockets[j].Address + ":" + sockets[j].Port
                            + ", which listener '" + sockets[i].Id + "' (" + sockets[i].Path + ") already uses (" + sockets[i].Address + ":" + sockets[i].Port + ").",
                        sockets[j].Id,
                        sockets[j].Path + ".Port"));
                }
            }

            if (management != null && management.Enable)
            {
                if (management.Port < 1 || management.Port > 65535)
                {
                    issues.Add(new ListenerValidationIssue(
                        CodeManagementPortInvalid,
                        "Management.Port is " + management.Port + "; it must be from 1 to 65535.",
                        ManagementListenerId,
                        "Management.Port"));
                }
                else
                {
                    foreach (ListenerBinding socket in sockets.Where(s => s.Port == management.Port))
                    {
                        issues.Add(new ListenerValidationIssue(
                            CodeManagementPortConflict,
                            "Management.Port " + management.Port + " is also used by listener '" + socket.Id + "' (" + socket.Path
                                + "). The management API needs a port of its own; see " + MigrationGuide + ".",
                            socket.Id,
                            "Management.Port"));
                    }
                }
            }

            return issues;
        }

        /// <summary>
        /// The error for a configuration that has endpoints but no HTTP listener, or null when there is none.
        /// </summary>
        /// <param name="listeners">Listeners; null is treated as none.</param>
        /// <param name="endpointCount">Number of configured endpoints (settings file and database).</param>
        /// <returns>The error, or null.</returns>
        public static ListenerValidationIssue? CheckHttpListenersPresent(ListenersSettings? listeners, int endpointCount)
        {
            if (endpointCount <= 0) return null;
            if (listeners != null && listeners.Http.Count > 0) return null;
            return new ListenerValidationIssue(
                CodeHttpListenersRequired,
                endpointCount + " endpoint(s) are configured but Listeners.Http is empty, so no port would serve them. "
                    + "In v7 the Webserver section no longer carries gateway traffic: add an entry to Listeners.Http "
                    + "(for example { \"Id\": \"default\", \"Hostname\": \"*\", \"Port\": 8000 }). See " + MigrationGuide + ".",
                null,
                "Listeners.Http");
        }

        /// <summary>
        /// Warnings about endpoint bindings: an endpoint none of whose listeners exists here (inactive on this instance,
        /// which is expected when instances with different listener sets share a database), an endpoint naming one
        /// listener that does not exist, and an HTTP listener that serves no endpoint.
        /// </summary>
        /// <param name="listeners">Listeners; null is treated as none.</param>
        /// <param name="endpoints">Endpoint identifier and its <c>Listeners</c> list (null or empty means every HTTP listener).</param>
        /// <returns>Warnings. Never null.</returns>
        public static List<ListenerValidationIssue> EndpointWarnings(ListenersSettings? listeners, IEnumerable<KeyValuePair<string, List<string>>>? endpoints)
        {
            List<ListenerValidationIssue> warnings = new List<ListenerValidationIssue>();
            List<HttpListenerSettings> http = (listeners?.Http ?? new List<HttpListenerSettings>()).Where(l => l != null && l.Id != null).ToList();
            HashSet<string> httpIds = new HashSet<string>(http.Select(l => l.Id!), StringComparer.OrdinalIgnoreCase);
            HashSet<string> served = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool anyEndpoint = false;

            foreach (KeyValuePair<string, List<string>> endpoint in endpoints ?? Enumerable.Empty<KeyValuePair<string, List<string>>>())
            {
                anyEndpoint = true;
                List<string> named = (endpoint.Value ?? new List<string>()).Where(n => !String.IsNullOrWhiteSpace(n)).ToList();
                if (named.Count == 0)
                {
                    foreach (string id in httpIds) served.Add(id);
                    continue;
                }

                List<string> missing = named.Where(n => !httpIds.Contains(n)).ToList();
                foreach (string present in named.Where(n => httpIds.Contains(n))) served.Add(present);

                if (missing.Count == named.Count)
                {
                    warnings.Add(new ListenerValidationIssue(
                        CodeEndpointListenersNotFound,
                        "Endpoint '" + endpoint.Key + "' names listener(s) " + String.Join(", ", missing)
                            + " and none of them is an HTTP listener on this instance, so the endpoint is inactive here.",
                        missing[0],
                        "Listeners",
                        endpoint.Key,
                        true));
                }
                else
                {
                    foreach (string m in missing)
                    {
                        warnings.Add(new ListenerValidationIssue(
                            CodeEndpointListenerNotFound,
                            "Endpoint '" + endpoint.Key + "' names listener '" + m + "', which is not an HTTP listener on this instance.",
                            m,
                            "Listeners",
                            endpoint.Key,
                            true));
                    }
                }
            }

            if (anyEndpoint)
            {
                foreach (HttpListenerSettings l in http)
                {
                    if (served.Contains(l.Id!)) continue;
                    warnings.Add(new ListenerValidationIssue(
                        CodeListenerWithoutEndpoints,
                        "HTTP listener '" + l.Id + "' (port " + l.Port + ") serves no endpoint; every request to it is answered 400.",
                        l.Id,
                        "Listeners.Http",
                        null,
                        true));
                }
            }

            return warnings;
        }

        /// <summary>
        /// Check whether two bind addresses overlap: equal (ignoring case and IPv6 brackets, with <c>localhost</c> as
        /// <c>127.0.0.1</c>), or either is a wildcard (<c>*</c>, <c>+</c>, <c>0.0.0.0</c>, <c>::</c>).
        /// </summary>
        /// <param name="a">First address; may be null (treated as a wildcard).</param>
        /// <param name="b">Second address; may be null (treated as a wildcard).</param>
        /// <returns>True when a socket bound to one would conflict with the other on the same port.</returns>
        public static bool AddressesOverlap(string? a, string? b)
        {
            string na = NormalizeAddress(a);
            string nb = NormalizeAddress(b);
            if (na == "*" || nb == "*") return true;
            return String.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        #region Private-Methods

        private static void CheckId(string? id, string path, Dictionary<string, string> ids, List<ListenerValidationIssue> issues)
        {
            if (String.IsNullOrEmpty(id))
            {
                issues.Add(new ListenerValidationIssue(CodeIdRequired, path + ".Id is required.", null, path + ".Id"));
                return;
            }

            if (!IsValidId(id))
            {
                issues.Add(new ListenerValidationIssue(
                    CodeIdInvalid,
                    path + ".Id '" + id + "' is invalid: use 1 to 64 letters, digits, '-', or '_'.",
                    id,
                    path + ".Id"));
                return;
            }

            if (ids.TryGetValue(id, out string? first))
            {
                issues.Add(new ListenerValidationIssue(
                    CodeIdDuplicate,
                    path + ".Id '" + id + "' is already used by " + first + "; listener identifiers must be unique across Listeners.Http and Listeners.Tcp.",
                    id,
                    path + ".Id"));
                return;
            }

            ids[id] = path;
        }

        private static bool CheckPort(int port, string? id, string path, List<ListenerValidationIssue> issues)
        {
            if (port >= 1 && port <= 65535) return true;
            issues.Add(new ListenerValidationIssue(
                CodePortInvalid,
                "Listener '" + (id ?? path) + "' (" + path + ") has port " + port + "; it must be from 1 to 65535.",
                id,
                path + ".Port"));
            return false;
        }

        private static string NormalizeAddress(string? address)
        {
            if (String.IsNullOrWhiteSpace(address)) return "*";
            string a = address.Trim();
            if (a.StartsWith("[", StringComparison.Ordinal) && a.EndsWith("]", StringComparison.Ordinal)) a = a.Substring(1, a.Length - 2);
            if (a == "*" || a == "+" || a == "0.0.0.0" || a == "::") return "*";
            if (a.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return "127.0.0.1";
            return a;
        }

        #endregion
    }
}
