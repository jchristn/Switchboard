#nullable enable

namespace Switchboard.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using Switchboard.Core.Models;

    /// <summary>
    /// The new identifiers of running listeners renamed since this process started (L4.4c). A listener binds under
    /// the identifier it had at startup and keeps it until a restart, while a rename saved through
    /// <c>PUT /settings</c> changes the endpoints and TCP endpoints that name it at once. This map lets the running
    /// listener answer to its new identifier too, so those endpoints keep being served: HTTP route matching
    /// (<c>RequestFacts.ListenerAlias</c>) and the TCP proxy's endpoint lookup consult it. It lives in memory only, so a restart
    /// clears it (the listener then binds under the new identifier). Identifiers compare without regard to case.
    /// Thread-safe: readers see an immutable snapshot, and <see cref="Apply"/> replaces it under a lock.
    /// </summary>
    public class ListenerAliasMap
    {
        #region Public-Members

        /// <summary>
        /// Number of running listeners that answer to another identifier. Zero by default.
        /// </summary>
        public int Count => _Aliases.Count;

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private volatile Dictionary<string, string> _Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty map.
        /// </summary>
        public ListenerAliasMap()
        {

        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The identifier a running listener has been renamed to, or null when it has not been renamed.
        /// </summary>
        /// <param name="runningId">The identifier the listener runs under; null returns null.</param>
        /// <returns>The new identifier, or null.</returns>
        public string? AliasFor(string? runningId)
        {
            if (String.IsNullOrEmpty(runningId)) return null;
            return _Aliases.TryGetValue(runningId, out string? alias) ? alias : null;
        }

        /// <summary>
        /// The identifier of the running listener that now goes by a configured identifier: the listener renamed to it,
        /// or the listener bound under it when that one has not been renamed away. Compared without regard to case.
        /// </summary>
        /// <param name="id">A configured listener identifier; null returns null.</param>
        /// <returns>The running identifier, or null when the listener bound under <paramref name="id"/> has been
        /// renamed to another identifier and no running listener was renamed to <paramref name="id"/>.</returns>
        public string? RunningIdFor(string? id)
        {
            if (String.IsNullOrEmpty(id)) return null;
            Dictionary<string, string> aliases = _Aliases;
            foreach (KeyValuePair<string, string> pair in aliases)
            {
                if (String.Equals(pair.Value, id, StringComparison.OrdinalIgnoreCase)) return pair.Key;
            }
            return aliases.ContainsKey(id) ? null : id;
        }

        /// <summary>
        /// Check whether a running listener answers to an identifier: its own, or the one it has been renamed to.
        /// Compared without regard to case.
        /// </summary>
        /// <param name="runningId">The identifier the listener runs under; null returns false.</param>
        /// <param name="id">The identifier to check; null returns false.</param>
        /// <returns>True when the listener answers to <paramref name="id"/>.</returns>
        public bool Answers(string? runningId, string? id)
        {
            if (String.IsNullOrEmpty(runningId) || String.IsNullOrEmpty(id)) return false;
            if (String.Equals(runningId, id, StringComparison.OrdinalIgnoreCase)) return true;
            string? alias = AliasFor(runningId);
            return alias != null && String.Equals(alias, id, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Record renames that were saved. Each rename's <c>From</c> is a listener's current identifier: a running
        /// listener already renamed to it (an earlier rename since startup) follows to <c>To</c>, otherwise the running
        /// listener named <c>From</c> does. All renames apply at once, so a swap works. A rename back to the running
        /// identifier removes the alias. Null or empty input does nothing.
        /// </summary>
        /// <param name="renames">The renames saved; may be null.</param>
        public void Apply(IReadOnlyList<ListenerRename>? renames)
        {
            if (renames == null || renames.Count == 0) return;
            lock (_Lock)
            {
                Dictionary<string, string> current = _Aliases;
                Dictionary<string, string> next = new Dictionary<string, string>(current, StringComparer.OrdinalIgnoreCase);

                // The listeners that may be affected: every renamed one, and every rename source no running listener
                // answers to through an alias yet (then the source is the running identifier).
                List<string> running = new List<string>(current.Keys);
                foreach (ListenerRename rename in renames)
                {
                    if (rename == null || String.IsNullOrEmpty(rename.From)) continue;
                    bool aliased = false;
                    foreach (string value in current.Values)
                    {
                        if (String.Equals(value, rename.From, StringComparison.OrdinalIgnoreCase)) { aliased = true; break; }
                    }
                    if (!aliased && !current.ContainsKey(rename.From)) running.Add(rename.From);
                }

                foreach (string runningId in running)
                {
                    string effective = current.TryGetValue(runningId, out string? alias) ? alias : runningId;
                    ListenerRename? match = null;
                    foreach (ListenerRename rename in renames)
                    {
                        if (rename != null && String.Equals(rename.From, effective, StringComparison.OrdinalIgnoreCase)) { match = rename; break; }
                    }
                    if (match == null || String.IsNullOrEmpty(match.To)) continue;
                    if (String.Equals(match.To, runningId, StringComparison.OrdinalIgnoreCase)) next.Remove(runningId);
                    else next[runningId] = match.To;
                }

                _Aliases = next;
            }
        }

        #endregion
    }
}
