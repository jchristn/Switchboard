namespace Test.Benchmark
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// Command-line arguments: a command word, then <c>--name value</c> pairs, with a bare <c>--flag</c> meaning true.
    /// Every option a command reads, including defaults, is recorded in <see cref="EffectiveOptions"/> so the report can
    /// reproduce the run. Not thread safe; read options before starting concurrent work.
    /// </summary>
    public class BenchmarkArguments
    {
        #region Public-Members

        /// <summary>
        /// The command word, lower case. Empty when none was given. Never null.
        /// </summary>
        public string Command { get; private set; } = "";

        /// <summary>
        /// The raw arguments, joined with spaces, for the report. Never null.
        /// </summary>
        public string CommandLine { get; private set; } = "";

        /// <summary>
        /// Every option read so far with its effective value (given or default). Sorted by name. Never null.
        /// </summary>
        public SortedDictionary<string, string> EffectiveOptions
        {
            get { return _Effective; }
        }

        #endregion

        #region Private-Members

        private readonly Dictionary<string, string> _Given = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly SortedDictionary<string, string> _Effective = new SortedDictionary<string, string>(StringComparer.Ordinal);
        private readonly List<string> _Errors = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Parse arguments.
        /// </summary>
        /// <param name="args">Arguments as given to Main. Null is treated as empty.</param>
        public BenchmarkArguments(string[]? args)
        {
            string[] list = args ?? Array.Empty<string>();
            CommandLine = "Switchboard.Benchmark " + String.Join(" ", list);

            int i = 0;
            if (list.Length > 0 && !list[0].StartsWith("--", StringComparison.Ordinal))
            {
                Command = list[0].ToLowerInvariant();
                i = 1;
            }

            while (i < list.Length)
            {
                string token = list[i];
                if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length < 3)
                {
                    _Errors.Add("Unexpected argument '" + token + "'.");
                    i++;
                    continue;
                }

                string name = token.Substring(2);
                if (i + 1 < list.Length && !list[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    _Given[name] = list[i + 1];
                    i += 2;
                }
                else
                {
                    _Given[name] = "true";
                    i++;
                }
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse errors found so far (unexpected tokens, malformed values). Never null.
        /// </summary>
        /// <returns>Error messages.</returns>
        public IReadOnlyList<string> Errors()
        {
            return _Errors;
        }

        /// <summary>
        /// Record a usage error found while interpreting an option's value.
        /// </summary>
        /// <param name="message">Error message. Null is ignored.</param>
        public void AddError(string? message)
        {
            if (!String.IsNullOrEmpty(message)) _Errors.Add(message);
        }

        /// <summary>
        /// Names of options that were given but never read by the command. Call after the command has read its options.
        /// </summary>
        /// <returns>Unused option names. Never null.</returns>
        public List<string> UnusedOptions()
        {
            List<string> unused = new List<string>();
            foreach (string name in _Given.Keys)
            {
                if (!_Effective.ContainsKey(name)) unused.Add(name);
            }
            return unused;
        }

        /// <summary>
        /// True when the option was given on the command line.
        /// </summary>
        /// <param name="name">Option name without dashes.</param>
        /// <returns>True when given.</returns>
        public bool Has(string name)
        {
            return _Given.ContainsKey(name);
        }

        /// <summary>
        /// Replace the recorded value of an option already read, for example with a path made relative to the
        /// repository root so reports carry no home folder.
        /// </summary>
        /// <param name="name">Option name without dashes.</param>
        /// <param name="value">Value to record. Null records <c>(none)</c>.</param>
        public void Record(string name, string? value)
        {
            _Effective[name] = value ?? "(none)";
        }

        /// <summary>
        /// Read a string option.
        /// </summary>
        /// <param name="name">Option name without dashes.</param>
        /// <param name="defaultValue">Value when the option is absent. May be null.</param>
        /// <param name="record">False to keep the value out of the report (credentials).</param>
        /// <returns>The value, or the default.</returns>
        public string? GetString(string name, string? defaultValue, bool record = true)
        {
            string? value = _Given.TryGetValue(name, out string? given) ? given : defaultValue;
            _Effective[name] = record ? (value ?? "(none)") : "(redacted)";
            return value;
        }

        /// <summary>
        /// Read a boolean flag. A bare <c>--flag</c> is true; <c>--flag false</c> is false.
        /// </summary>
        /// <param name="name">Option name without dashes.</param>
        /// <param name="defaultValue">Value when the option is absent.</param>
        /// <returns>The value.</returns>
        public bool GetBool(string name, bool defaultValue)
        {
            bool value = defaultValue;
            if (_Given.TryGetValue(name, out string? given))
            {
                if (!Boolean.TryParse(given, out value))
                {
                    _Errors.Add("Option --" + name + " expects true or false, got '" + given + "'.");
                    value = defaultValue;
                }
            }
            _Effective[name] = value ? "true" : "false";
            return value;
        }

        /// <summary>
        /// Read an integer option.
        /// </summary>
        /// <param name="name">Option name without dashes.</param>
        /// <param name="defaultValue">Value when the option is absent.</param>
        /// <param name="minimum">Smallest accepted value; smaller values are a usage error.</param>
        /// <param name="maximum">Largest accepted value; larger values are a usage error.</param>
        /// <returns>The value.</returns>
        public int GetInt(string name, int defaultValue, int minimum = Int32.MinValue, int maximum = Int32.MaxValue)
        {
            int value = defaultValue;
            if (_Given.TryGetValue(name, out string? given))
            {
                if (!Int32.TryParse(given, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < minimum || value > maximum)
                {
                    _Errors.Add("Option --" + name + " expects an integer from " + minimum + " to " + maximum + ", got '" + given + "'.");
                    value = defaultValue;
                }
            }
            _Effective[name] = value.ToString(CultureInfo.InvariantCulture);
            return value;
        }

        /// <summary>
        /// Read a floating point option.
        /// </summary>
        /// <param name="name">Option name without dashes.</param>
        /// <param name="defaultValue">Value when the option is absent.</param>
        /// <returns>The value.</returns>
        public double GetDouble(string name, double defaultValue)
        {
            double value = defaultValue;
            if (_Given.TryGetValue(name, out string? given))
            {
                if (!Double.TryParse(given, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                {
                    _Errors.Add("Option --" + name + " expects a number, got '" + given + "'.");
                    value = defaultValue;
                }
            }
            _Effective[name] = value.ToString(CultureInfo.InvariantCulture);
            return value;
        }

        /// <summary>
        /// Read a comma-separated list of positive integers.
        /// </summary>
        /// <param name="name">Option name without dashes.</param>
        /// <param name="defaultValue">Comma-separated default.</param>
        /// <returns>The values. Never null.</returns>
        public List<int> GetIntList(string name, string defaultValue)
        {
            string raw = _Given.TryGetValue(name, out string? given) ? given : defaultValue;
            List<int> values = new List<int>();
            foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Int32.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0) values.Add(v);
                else _Errors.Add("Option --" + name + " expects positive integers separated by commas, got '" + raw + "'.");
            }
            _Effective[name] = raw;
            return values;
        }

        #endregion
    }
}
