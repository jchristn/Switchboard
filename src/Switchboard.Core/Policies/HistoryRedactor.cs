#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.RegularExpressions;
    using Switchboard.Core.Models;
    using Switchboard.Core.Security;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Applies request history redaction rules (v7.4.0) to one request's values. Build one with
    /// <see cref="Create"/> from the global <c>RequestHistory.Redaction</c> settings and the request's effective
    /// <see cref="HistoryPolicy"/>; the instance then redacts headers, the query string, the client address, the path,
    /// and bodies, and collects a <see cref="HistoryRedactionMark"/> for each value a rule changed. Rules run in order
    /// (global first, then the policy's), after the built-in credential redaction of <see cref="SecretRedactor"/>.
    /// Regular expressions run with <c>RegexOptions.NonBacktracking</c> and a <see cref="RegexTimeout"/>; compiled
    /// expressions are cached process-wide. An instance is not thread-safe (it collects marks); the static members are.
    /// </summary>
    public sealed class HistoryRedactor
    {
        #region Public-Members

        /// <summary>
        /// Most rules in <c>RequestHistory.Redaction.Rules</c> and in one <see cref="HistoryRedactionPolicy"/>.
        /// </summary>
        public const int MaxRules = 32;

        /// <summary>
        /// Longest <see cref="RedactionRule.Name"/>, <see cref="RedactionRule.NamePattern"/>,
        /// <see cref="RedactionRule.Pattern"/>, and <see cref="RedactionRule.Replacement"/>, in characters.
        /// </summary>
        public const int MaxPatternLength = 1024;

        /// <summary>
        /// Shortest <see cref="RequestHistoryRedactionSettings.HashKey"/>, in characters.
        /// </summary>
        public const int MinHashKeyLength = 16;

        /// <summary>
        /// Prefix of a value replaced by a <see cref="RedactionActionEnum.Hash"/> rule.
        /// </summary>
        public const string HashPrefix = "hmac:";

        /// <summary>
        /// Hexadecimal characters of the HMAC kept after <see cref="HashPrefix"/> (64 bits).
        /// </summary>
        public const int HashHexLength = 16;

        /// <summary>
        /// Match timeout of every redaction regular expression.
        /// </summary>
        public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// A redactor with no rules: every method returns its input (after the built-in credential redaction where the
        /// method applies it). Shared; collects no marks.
        /// </summary>
        public static HistoryRedactor None
        {
            get => _None;
        }

        /// <summary>
        /// True when the redactor has at least one rule.
        /// </summary>
        public bool HasRules
        {
            get => _Rules.Count > 0;
        }

        /// <summary>
        /// The rules, in the order they run.
        /// </summary>
        public IReadOnlyList<RedactionRule> Rules
        {
            get => _Rules;
        }

        /// <summary>
        /// Marks for the values the rules changed so far, or null when none.
        /// </summary>
        public List<HistoryRedactionMark>? Marks
        {
            get => _Marks;
        }

        #endregion

        #region Private-Members

        private static readonly HistoryRedactor _None = new HistoryRedactor(Array.Empty<RedactionRule>(), Array.Empty<byte>(), false);
        private static readonly ConcurrentDictionary<string, Regex?> _Regexes = new ConcurrentDictionary<string, Regex?>(StringComparer.Ordinal);
        private static readonly byte[] _ProcessKey = RandomNumberGenerator.GetBytes(32);
        private static readonly byte[] _DerivationInfo = Encoding.UTF8.GetBytes("switchboard request history redaction v1");
        private static readonly object _KeyLock = new object();
        private static string? _KeySourceCache = null;
        private static byte[] _KeyCache = Array.Empty<byte>();

        private readonly IReadOnlyList<RedactionRule> _Rules;
        private readonly byte[] _Key;
        private readonly bool _CollectMarks;
        private List<HistoryRedactionMark>? _Marks = null;

        #endregion

        #region Constructors-and-Factories

        private HistoryRedactor(IReadOnlyList<RedactionRule> rules, byte[] key, bool collectMarks)
        {
            _Rules = rules;
            _Key = key;
            _CollectMarks = collectMarks;
        }

        /// <summary>
        /// Build a redactor for one request.
        /// </summary>
        /// <param name="settings">Global redaction settings (<c>RequestHistory.Redaction</c>); may be null.</param>
        /// <param name="policy">The request's effective history policy (<see cref="HistoryPolicyResolver.Resolve"/>);
        /// may be null.</param>
        /// <param name="fallbackSecret">Secret the hash key is derived from when <see cref="RequestHistoryRedactionSettings.HashKey"/>
        /// is not set: the base64 <c>Management.SecretEncryptionKey</c>; may be null.</param>
        /// <returns><see cref="None"/> when there are no rules, otherwise a new redactor that collects marks.</returns>
        public static HistoryRedactor Create(RequestHistoryRedactionSettings? settings, HistoryPolicy? policy, string? fallbackSecret)
        {
            List<RedactionRule>? globalRules = settings?.Rules;
            HistoryRedactionPolicy? own = policy?.Redaction;
            bool useGlobal = globalRules != null && globalRules.Count > 0 && (own == null || !own.ReplaceGlobalRules);
            bool useOwn = own != null && own.Rules.Count > 0;
            if (!useGlobal && !useOwn) return _None;

            List<RedactionRule> rules = new List<RedactionRule>((useGlobal ? globalRules!.Count : 0) + (useOwn ? own!.Rules.Count : 0));
            if (useGlobal)
            {
                foreach (RedactionRule r in globalRules!) if (r != null) rules.Add(r);
            }
            if (useOwn)
            {
                foreach (RedactionRule r in own!.Rules) if (r != null) rules.Add(r);
            }

            bool needsKey = false;
            foreach (RedactionRule r in rules)
            {
                if (r.Action == RedactionActionEnum.Hash)
                {
                    needsKey = true;
                    break;
                }
            }

            return new HistoryRedactor(rules, needsKey ? ResolveHashKey(settings?.HashKey, fallbackSecret) : Array.Empty<byte>(), true);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the global settings or the policy hold any rule. Cheap; use it to skip building a redactor.
        /// </summary>
        /// <param name="settings">Global redaction settings; may be null.</param>
        /// <param name="policy">Effective history policy; may be null.</param>
        /// <returns>True when at least one rule would run.</returns>
        public static bool AnyRules(RequestHistoryRedactionSettings? settings, HistoryPolicy? policy)
        {
            HistoryRedactionPolicy? own = policy?.Redaction;
            if (own != null && own.Rules.Count > 0) return true;
            return settings != null && settings.Rules.Count > 0 && (own == null || !own.ReplaceGlobalRules);
        }

        /// <summary>
        /// Whether any rule of the global settings or the policy uses <see cref="RedactionActionEnum.Hash"/>.
        /// </summary>
        /// <param name="rules">Rules; may be null.</param>
        /// <returns>True when a rule hashes.</returns>
        public static bool AnyHashRule(IEnumerable<RedactionRule>? rules)
        {
            if (rules == null) return false;
            foreach (RedactionRule r in rules)
            {
                if (r != null && r.Action == RedactionActionEnum.Hash) return true;
            }
            return false;
        }

        /// <summary>
        /// Redact headers: the built-in credential redaction (<see cref="SecretRedactor.RedactHeaders"/>), then the
        /// rules for <paramref name="target"/>.
        /// </summary>
        /// <param name="headers">Headers; may be null.</param>
        /// <param name="target"><see cref="RedactionTargetEnum.RequestHeader"/> or <see cref="RedactionTargetEnum.ResponseHeader"/>.</param>
        /// <param name="endpoint">Endpoint whose API key header is redacted too; may be null.</param>
        /// <returns>A new dictionary (case-insensitive keys), or null when headers is null.</returns>
        public Dictionary<string, string>? RedactHeaders(IDictionary<string, string>? headers, RedactionTargetEnum target, ApiEndpoint? endpoint)
        {
            Dictionary<string, string>? result = SecretRedactor.RedactHeaders(headers, endpoint);
            if (result == null || _Rules.Count == 0) return result;

            foreach (RedactionRule rule in _Rules)
            {
                if (rule.Target != target) continue;
                List<string>? names = null;
                foreach (string name in result.Keys)
                {
                    if (NameMatches(rule, name))
                    {
                        names ??= new List<string>();
                        names.Add(name);
                    }
                }
                if (names == null) continue;

                foreach (string name in names)
                {
                    string? updated = ApplyValue(rule, result[name], decodedForHash: null, out bool deleted, out RedactionActionEnum applied);
                    if (deleted)
                    {
                        result.Remove(name);
                        AddMark(target, name, applied);
                    }
                    else if (!String.Equals(updated, result[name], StringComparison.Ordinal))
                    {
                        result[name] = updated!;
                        AddMark(target, name, applied);
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// Redact a query string: the endpoint's API key parameter (<see cref="SecretRedactor.RedactQuery"/>), then the
        /// <see cref="RedactionTargetEnum.QueryParameter"/> rules. Names are compared decoded; Hash and Mask see the
        /// decoded value, Replace the raw (percent-encoded) value.
        /// </summary>
        /// <param name="query">Query string, with or without a leading '?'; may be null.</param>
        /// <param name="endpoint">Endpoint whose API key query parameter is redacted; may be null.</param>
        /// <returns>The query string; null when null was given; empty when every parameter was deleted.</returns>
        public string? RedactQuery(string? query, ApiEndpoint? endpoint)
        {
            string? redacted = SecretRedactor.RedactQuery(query, endpoint);
            if (String.IsNullOrEmpty(redacted) || !HasTarget(RedactionTargetEnum.QueryParameter)) return redacted;

            bool leadingMark = redacted.StartsWith("?", StringComparison.Ordinal);
            string body = leadingMark ? redacted.Substring(1) : redacted;
            if (body.Length == 0) return redacted;

            List<string?> pairs = new List<string?>(body.Split('&'));
            bool changed = false;
            foreach (RedactionRule rule in _Rules)
            {
                if (rule.Target != RedactionTargetEnum.QueryParameter) continue;
                for (int i = 0; i < pairs.Count; i++)
                {
                    string? pair = pairs[i];
                    if (pair == null) continue;
                    int eq = pair.IndexOf('=');
                    string rawName = eq < 0 ? pair : pair.Substring(0, eq);
                    string name = Decode(rawName);
                    if (!NameMatches(rule, name)) continue;

                    string rawValue = eq < 0 ? "" : pair.Substring(eq + 1);
                    string? updated = ApplyValue(rule, rawValue, Decode(rawValue), out bool deleted, out RedactionActionEnum applied);
                    if (deleted)
                    {
                        pairs[i] = null;
                        changed = true;
                        AddMark(RedactionTargetEnum.QueryParameter, name, applied);
                    }
                    else if (!String.Equals(updated, rawValue, StringComparison.Ordinal))
                    {
                        pairs[i] = rawName + "=" + updated;
                        changed = true;
                        AddMark(RedactionTargetEnum.QueryParameter, name, applied);
                    }
                }
            }
            if (!changed) return redacted;

            List<string> kept = new List<string>(pairs.Count);
            foreach (string? p in pairs) if (p != null) kept.Add(p);
            if (kept.Count == 0) return "";
            return (leadingMark ? "?" : "") + String.Join("&", kept);
        }

        /// <summary>
        /// Redact the client address with the <see cref="RedactionTargetEnum.ClientIp"/> rules.
        /// </summary>
        /// <param name="clientIp">Client address; may be null.</param>
        /// <returns>The address, its mask or hash, or null when a rule deleted it.</returns>
        public string? RedactClientIp(string? clientIp)
        {
            return RedactWhole(RedactionTargetEnum.ClientIp, clientIp);
        }

        /// <summary>
        /// Redact the request path with the <see cref="RedactionTargetEnum.Path"/> rules.
        /// </summary>
        /// <param name="path">Path without the query; may be null.</param>
        /// <returns>The path after the rules; null only when null was given.</returns>
        public string? RedactPath(string? path)
        {
            return RedactWhole(RedactionTargetEnum.Path, path);
        }

        /// <summary>
        /// Redact a URL or path with a query string: the path rules, then the query rules (with the endpoint's API key
        /// parameter, as <see cref="SecretRedactor.RedactUrl"/>).
        /// </summary>
        /// <param name="url">Path and query; may be null.</param>
        /// <param name="endpoint">Endpoint whose API key query parameter is redacted; may be null.</param>
        /// <returns>The redacted URL, or null when null was given.</returns>
        public string? RedactUrl(string? url, ApiEndpoint? endpoint)
        {
            if (String.IsNullOrEmpty(url)) return url;
            int q = url.IndexOf('?');
            if (q < 0) return RedactPath(url);
            string? query = RedactQuery(url.Substring(q), endpoint);
            return RedactPath(url.Substring(0, q)) + (String.IsNullOrEmpty(query) || query == "?" ? "" : query);
        }

        /// <summary>
        /// Redact a captured body with the rules for <paramref name="target"/>.
        /// </summary>
        /// <param name="body">Body text; may be null.</param>
        /// <param name="target"><see cref="RedactionTargetEnum.RequestBody"/> or <see cref="RedactionTargetEnum.ResponseBody"/>.</param>
        /// <returns>The body after the rules, or null when a rule deleted it.</returns>
        public string? RedactBody(string? body, RedactionTargetEnum target)
        {
            return RedactWhole(target, body);
        }

        /// <summary>
        /// The keyed hash a <see cref="RedactionActionEnum.Hash"/> rule writes: <see cref="HashPrefix"/> and the first
        /// <see cref="HashHexLength"/> lowercase hexadecimal characters of HMAC-SHA256(key, UTF-8 value).
        /// </summary>
        /// <param name="value">Value; null is hashed as empty.</param>
        /// <param name="key">HMAC key.</param>
        /// <returns>The hash text.</returns>
        /// <exception cref="ArgumentNullException">Thrown when key is null.</exception>
        public static string Hash(string? value, byte[] key)
        {
            ArgumentNullException.ThrowIfNull(key);
            byte[] mac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value ?? ""));
            return HashPrefix + Convert.ToHexString(mac, 0, HashHexLength / 2).ToLowerInvariant();
        }

        /// <summary>
        /// Truncate one IP address to a prefix and write it as a CIDR range (for example <c>203.0.113.0/24</c> or
        /// <c>2001:db8:1:2::/64</c>). An IPv4-mapped IPv6 address is treated as IPv4. A port (<c>203.0.113.7:443</c>,
        /// <c>[2001:db8::1]:443</c>) is dropped.
        /// </summary>
        /// <param name="value">Address text; may be null.</param>
        /// <param name="ipv4PrefixLength">Bits kept of an IPv4 address (clamped to 0-32).</param>
        /// <param name="ipv6PrefixLength">Bits kept of an IPv6 address (clamped to 0-128).</param>
        /// <returns>The masked range, or null when the value is not an IP address.</returns>
        public static string? MaskAddress(string? value, int ipv4PrefixLength, int ipv6PrefixLength)
        {
            IPAddress? address = ParseAddress(value);
            if (address == null) return null;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            bool v4 = address.AddressFamily == AddressFamily.InterNetwork;
            int prefix = v4 ? Math.Clamp(ipv4PrefixLength, 0, 32) : Math.Clamp(ipv6PrefixLength, 0, 128);
            byte[] bytes = address.GetAddressBytes();
            for (int i = 0; i < bytes.Length; i++)
            {
                int bitsKept = Math.Clamp(prefix - i * 8, 0, 8);
                bytes[i] = (byte)(bytes[i] & (byte)(0xFF << (8 - bitsKept)));
            }
            return new IPAddress(bytes).ToString() + "/" + prefix;
        }

        /// <summary>
        /// The HMAC key for <see cref="RedactionActionEnum.Hash"/> rules: the UTF-8 bytes of the configured key; else a
        /// key derived with HKDF-SHA256 from the base64 <paramref name="fallbackSecret"/> (the management secret
        /// encryption key); else a random key for this process.
        /// </summary>
        /// <param name="hashKey">Configured <see cref="RequestHistoryRedactionSettings.HashKey"/>; may be null.</param>
        /// <param name="fallbackSecret">Base64 management secret encryption key; may be null.</param>
        /// <returns>Key bytes.</returns>
        public static byte[] ResolveHashKey(string? hashKey, string? fallbackSecret)
        {
            if (!String.IsNullOrEmpty(hashKey)) return Encoding.UTF8.GetBytes(hashKey);
            if (String.IsNullOrWhiteSpace(fallbackSecret)) return _ProcessKey;

            lock (_KeyLock)
            {
                if (String.Equals(_KeySourceCache, fallbackSecret, StringComparison.Ordinal)) return _KeyCache;
            }

            byte[] derived;
            try
            {
                byte[] secret = Convert.FromBase64String(fallbackSecret.Trim());
                if (secret.Length == 0) return _ProcessKey;
                derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, Array.Empty<byte>(), _DerivationInfo);
            }
            catch (FormatException)
            {
                derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(fallbackSecret), 32, Array.Empty<byte>(), _DerivationInfo);
            }

            lock (_KeyLock)
            {
                _KeySourceCache = fallbackSecret;
                _KeyCache = derived;
            }
            return derived;
        }

        /// <summary>
        /// Whether a hash key would be a per-process random key (no <c>HashKey</c> and no usable fallback secret), so
        /// hashes would differ after a restart and between instances.
        /// </summary>
        /// <param name="hashKey">Configured hash key; may be null.</param>
        /// <param name="fallbackSecret">Base64 management secret encryption key; may be null.</param>
        /// <returns>True when the process key would be used.</returns>
        public static bool UsesProcessKey(string? hashKey, string? fallbackSecret)
        {
            return ReferenceEquals(ResolveHashKey(hashKey, fallbackSecret), _ProcessKey);
        }

        /// <summary>
        /// Validate a list of rules.
        /// </summary>
        /// <param name="rules">Rules; null is valid.</param>
        /// <param name="field">Field path used in messages, for example <c>History.Redaction.Rules</c>.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> Validate(IReadOnlyList<RedactionRule>? rules, string field)
        {
            List<string> errors = new List<string>();
            if (rules == null) return errors;
            if (rules.Count > MaxRules) errors.Add(field + " has " + rules.Count + " rules; at most " + MaxRules + " are allowed.");

            for (int i = 0; i < rules.Count; i++)
            {
                RedactionRule? r = rules[i];
                string label = field + "[" + i + "]";
                if (r == null)
                {
                    errors.Add(label + " is null.");
                    continue;
                }

                bool named = r.Target == RedactionTargetEnum.RequestHeader
                    || r.Target == RedactionTargetEnum.ResponseHeader
                    || r.Target == RedactionTargetEnum.QueryParameter;
                bool body = r.Target == RedactionTargetEnum.RequestBody || r.Target == RedactionTargetEnum.ResponseBody;

                if (named && r.Name == null && r.NamePattern == null)
                    errors.Add(label + " (" + r.Target + ") needs Name or NamePattern.");
                if (!named && (r.Name != null || r.NamePattern != null))
                    errors.Add(label + " (" + r.Target + ") does not take Name or NamePattern.");
                if (r.Target == RedactionTargetEnum.Path && r.Action == RedactionActionEnum.Delete)
                    errors.Add(label + " cannot delete the path; use Replace or Hash.");
                if (r.Action == RedactionActionEnum.Mask && (body || r.Target == RedactionTargetEnum.Path))
                    errors.Add(label + " cannot Mask " + r.Target + "; Mask applies to IP addresses in headers, query parameters, and ClientIp.");
                if (r.Action != RedactionActionEnum.Replace && (r.Pattern != null || r.Replacement != null))
                    errors.Add(label + " sets Pattern or Replacement, which only a Replace rule uses.");

                CheckLength(errors, label + ".Name", r.Name);
                CheckLength(errors, label + ".NamePattern", r.NamePattern);
                CheckLength(errors, label + ".Pattern", r.Pattern);
                CheckLength(errors, label + ".Replacement", r.Replacement);
                if (r.Name != null && r.Target != RedactionTargetEnum.QueryParameter && !IsToken(r.Name))
                    errors.Add(label + ".Name '" + r.Name + "' is not a valid header name.");
                if (r.NamePattern != null && !IsValidRegex(r.NamePattern, true, out string? nameError))
                    errors.Add(label + ".NamePattern is not a valid regular expression: " + nameError);
                if (r.Pattern != null && !IsValidRegex(r.Pattern, false, out string? patternError))
                    errors.Add(label + ".Pattern is not a valid regular expression: " + patternError);
            }
            return errors;
        }

        /// <summary>
        /// Validate global redaction settings: the rules and the hash key length.
        /// </summary>
        /// <param name="settings">Settings; null is valid.</param>
        /// <returns>Error messages; empty when valid.</returns>
        public static List<string> Validate(RequestHistoryRedactionSettings? settings)
        {
            List<string> errors = new List<string>();
            if (settings == null) return errors;
            errors.AddRange(Validate(settings.Rules, "RequestHistory.Redaction.Rules"));
            if (settings.HashKey != null && settings.HashKey.Length < MinHashKeyLength && settings.HashKey != "********")
                errors.Add("RequestHistory.Redaction.HashKey must be at least " + MinHashKeyLength + " characters.");
            return errors;
        }

        /// <summary>
        /// Whether a pattern compiles as a redaction regular expression (NonBacktracking; constructs it does not support,
        /// such as backreferences and lookarounds, are rejected).
        /// </summary>
        /// <param name="pattern">Pattern.</param>
        /// <param name="ignoreCase">True for a name pattern (matched case-insensitively).</param>
        /// <param name="error">The parser's message when invalid.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidRegex(string? pattern, bool ignoreCase, out string? error)
        {
            error = null;
            if (pattern == null)
            {
                error = "A pattern is required.";
                return false;
            }
            try
            {
                _ = new Regex(pattern, Options(ignoreCase), RegexTimeout);
                return true;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException)
            {
                error = e.Message;
                return false;
            }
        }

        #endregion

        #region Private-Methods

        private static RegexOptions Options(bool ignoreCase)
        {
            RegexOptions options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
            if (ignoreCase) options |= RegexOptions.IgnoreCase;
            return options;
        }

        private static Regex? GetRegex(string pattern, bool ignoreCase)
        {
            string key = (ignoreCase ? "i:" : "s:") + pattern;
            if (_Regexes.Count > 1024) _Regexes.Clear();
            return _Regexes.GetOrAdd(key, _ =>
            {
                try
                {
                    return new Regex(pattern, Options(ignoreCase), RegexTimeout);
                }
                catch (Exception e) when (e is ArgumentException || e is NotSupportedException)
                {
                    return null;
                }
            });
        }

        private bool HasTarget(RedactionTargetEnum target)
        {
            foreach (RedactionRule r in _Rules)
            {
                if (r.Target == target) return true;
            }
            return false;
        }

        private string? RedactWhole(RedactionTargetEnum target, string? value)
        {
            if (value == null || _Rules.Count == 0) return value;
            string? current = value;
            foreach (RedactionRule rule in _Rules)
            {
                if (rule.Target != target || current == null) continue;
                string? updated = ApplyValue(rule, current, decodedForHash: null, out bool deleted, out RedactionActionEnum applied);
                if (target == RedactionTargetEnum.Path && deleted)
                {
                    // Validation refuses Delete for the path; a path is never empty.
                    deleted = false;
                    updated = SecretRedactor.Redacted;
                }
                if (deleted)
                {
                    current = null;
                    AddMark(target, null, applied);
                }
                else if (!String.Equals(updated, current, StringComparison.Ordinal))
                {
                    current = updated;
                    AddMark(target, null, applied);
                }
            }
            return current;
        }

        // Apply one rule to one value. decodedForHash is the decoded form of a query value (Hash and Mask use it).
        private string? ApplyValue(RedactionRule rule, string value, string? decodedForHash, out bool deleted, out RedactionActionEnum applied)
        {
            deleted = false;
            applied = rule.Action;
            switch (rule.Action)
            {
                case RedactionActionEnum.Delete:
                    deleted = true;
                    return null;

                case RedactionActionEnum.Hash:
                    return Hash(decodedForHash ?? value, _Key);

                case RedactionActionEnum.Mask:
                    return MaskList(decodedForHash ?? value, rule.IPv4PrefixLength, rule.IPv6PrefixLength);

                default:
                    string replacement = rule.Replacement ?? SecretRedactor.Redacted;
                    if (rule.Pattern == null) return replacement;
                    Regex? regex = GetRegex(rule.Pattern, false);
                    if (regex == null) return SecretRedactor.Redacted;
                    try
                    {
                        return regex.Replace(value, replacement);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        return SecretRedactor.Redacted;
                    }
            }
        }

        private static string MaskList(string value, int ipv4PrefixLength, int ipv6PrefixLength)
        {
            string[] parts = value.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (part.Length == 0) continue;
                parts[i] = MaskAddress(part, ipv4PrefixLength, ipv6PrefixLength) ?? SecretRedactor.Redacted;
            }
            return String.Join(", ", parts);
        }

        private static IPAddress? ParseAddress(string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            string text = value.Trim();
            if (text.StartsWith("[", StringComparison.Ordinal))
            {
                int close = text.IndexOf(']');
                if (close < 0) return null;
                text = text.Substring(1, close - 1);
            }
            else if (text.IndexOf(':') > 0 && text.IndexOf(':') == text.LastIndexOf(':') && text.Contains('.'))
            {
                text = text.Substring(0, text.IndexOf(':'));
            }
            return IPAddress.TryParse(text, out IPAddress? address) ? address : null;
        }

        private static bool NameMatches(RedactionRule rule, string name)
        {
            if (rule.Name != null && String.Equals(rule.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
            if (rule.NamePattern == null) return false;
            Regex? regex = GetRegex(rule.NamePattern, true);
            if (regex == null) return false;
            try
            {
                return regex.IsMatch(name);
            }
            catch (RegexMatchTimeoutException)
            {
                // A name that cannot be checked in time is treated as a match: redacting too much is the safe side.
                return true;
            }
        }

        private void AddMark(RedactionTargetEnum target, string? name, RedactionActionEnum action)
        {
            if (!_CollectMarks) return;
            _Marks ??= new List<HistoryRedactionMark>();
            foreach (HistoryRedactionMark m in _Marks)
            {
                if (m.Matches(target, name, action)) return;
            }
            _Marks.Add(new HistoryRedactionMark(target, name, action));
        }

        private static string Decode(string raw)
        {
            try
            {
                return Uri.UnescapeDataString(raw.Replace('+', ' '));
            }
            catch (UriFormatException)
            {
                return raw;
            }
        }

        private static void CheckLength(List<string> errors, string label, string? value)
        {
            if (value != null && value.Length > MaxPatternLength)
                errors.Add(label + " is longer than " + MaxPatternLength + " characters.");
        }

        private static bool IsToken(string value)
        {
            foreach (char c in value)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || "!#$%&'*+-.^_`|~".IndexOf(c) >= 0;
                if (!ok) return false;
            }
            return value.Length > 0;
        }

        #endregion
    }
}
