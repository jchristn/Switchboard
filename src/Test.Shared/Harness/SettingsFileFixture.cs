#nullable enable

namespace Test.Shared.Harness
{
    using System;
    using System.IO;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    using SerializationHelper;
    using Switchboard.Core;
    using Switchboard.Core.Settings;

    /// <summary>
    /// A settings file on disk for a daemon started by a <see cref="ProxyHarness"/>, so settings saves
    /// (<c>PUT /settings</c>) are written somewhere a test can read, and a later harness can start from what was written
    /// (a restart). The daemon takes the file path from <see cref="Constants.SettingsFile"/> when it is constructed, so
    /// <see cref="StartAsync"/> sets it only while the harness starts. <see cref="Dispose"/> removes the directory.
    /// </summary>
    public sealed class SettingsFileFixture : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Path of the settings file.
        /// </summary>
        public string Path { get; }

        #endregion

        #region Private-Members

        private static readonly SemaphoreSlim _StartLock = new SemaphoreSlim(1, 1);
        private readonly string _Directory;
        private readonly Serializer _Serializer;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create an empty temporary directory for the settings file. The file itself is written by <see cref="Write"/>.
        /// </summary>
        public SettingsFileFixture()
        {
            _Directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sb_settingsfile_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_Directory);
            Path = System.IO.Path.Combine(_Directory, "sb.json");
            _Serializer = new Serializer();
            _Serializer.DefaultOptions.Converters.Add(new CertificateJsonConverter());
            _Serializer.DefaultOptions.Converters.Add(new CertificateCollectionJsonConverter());
            _Serializer.DefaultOptions.Converters.Add(new CertificateSelectorJsonConverter());
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write settings to the file, as the server does when it creates one.
        /// </summary>
        /// <param name="settings">Settings.</param>
        public void Write(SwitchboardSettings settings)
        {
            File.WriteAllText(Path, _Serializer.SerializeJson(settings, true));
        }

        /// <summary>
        /// Read the file as settings, as the server does at startup.
        /// </summary>
        /// <returns>Settings.</returns>
        public SwitchboardSettings Load()
        {
            return _Serializer.DeserializeJson<SwitchboardSettings>(File.ReadAllText(Path));
        }

        /// <summary>
        /// Read the file as a JSON object.
        /// </summary>
        /// <returns>The root object.</returns>
        public JsonObject Read()
        {
            return JsonNode.Parse(File.ReadAllText(Path))!.AsObject();
        }

        /// <summary>
        /// One top-level section of the file as compact JSON, or an empty string when the file has none.
        /// </summary>
        /// <param name="name">Section name.</param>
        /// <returns>JSON text.</returns>
        public string Section(string name)
        {
            JsonNode? node = Read()[name];
            return node == null ? "" : node.ToJsonString();
        }

        /// <summary>
        /// Start a harness whose daemon saves its settings to this file.
        /// </summary>
        /// <param name="harness">Harness to start.</param>
        /// <param name="token">Cancellation token.</param>
        public async Task StartAsync(ProxyHarness harness, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(harness);
            await _StartLock.WaitAsync(token).ConfigureAwait(false);
            string original = Constants.SettingsFile;
            try
            {
                Constants.SettingsFile = Path;
                await harness.StartAsync(token).ConfigureAwait(false);
            }
            finally
            {
                Constants.SettingsFile = original;
                _StartLock.Release();
            }
        }

        /// <summary>
        /// Remove the directory and the file.
        /// </summary>
        public void Dispose()
        {
            try { Directory.Delete(_Directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        #endregion
    }
}
