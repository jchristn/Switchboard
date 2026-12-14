#nullable enable

namespace Switchboard.Core.Settings
{
    using System;

    /// <summary>
    /// Settings for request history capture.
    /// </summary>
    public class RequestHistorySettings
    {
        #region Public-Members

        /// <summary>
        /// Enable or disable request history capture.
        /// Default is true.
        /// </summary>
        public bool Enable { get; set; } = true;

        /// <summary>
        /// Capture request body.
        /// Default is false.
        /// </summary>
        public bool CaptureRequestBody { get; set; } = false;

        /// <summary>
        /// Capture response body.
        /// Default is false.
        /// </summary>
        public bool CaptureResponseBody { get; set; } = false;

        /// <summary>
        /// Capture request headers.
        /// Default is true.
        /// </summary>
        public bool CaptureRequestHeaders { get; set; } = true;

        /// <summary>
        /// Capture response headers.
        /// Default is true.
        /// </summary>
        public bool CaptureResponseHeaders { get; set; } = true;

        /// <summary>
        /// Maximum request body size to capture in bytes.
        /// Bodies larger than this are not captured.
        /// Default is 65536 (64KB).
        /// </summary>
        public int MaxRequestBodySize
        {
            get => _MaxRequestBodySize;
            set
            {
                if (value < 0) value = 0;
                if (value > 10485760) value = 10485760; // Max 10MB
                _MaxRequestBodySize = value;
            }
        }

        /// <summary>
        /// Maximum response body size to capture in bytes.
        /// Bodies larger than this are not captured.
        /// Default is 65536 (64KB).
        /// </summary>
        public int MaxResponseBodySize
        {
            get => _MaxResponseBodySize;
            set
            {
                if (value < 0) value = 0;
                if (value > 10485760) value = 10485760; // Max 10MB
                _MaxResponseBodySize = value;
            }
        }

        /// <summary>
        /// Retention period in days.
        /// Records older than this are automatically deleted.
        /// Default is 7 days.
        /// Set to 0 for no retention limit.
        /// </summary>
        public int RetentionDays
        {
            get => _RetentionDays;
            set
            {
                if (value < 0) value = 0;
                _RetentionDays = value;
            }
        }

        /// <summary>
        /// Maximum number of records to retain.
        /// When exceeded, oldest records are deleted.
        /// Default is 100000.
        /// Set to 0 for no limit.
        /// </summary>
        public int MaxRecords
        {
            get => _MaxRecords;
            set
            {
                if (value < 0) value = 0;
                _MaxRecords = value;
            }
        }

        /// <summary>
        /// Cleanup interval in seconds.
        /// How often to run the retention cleanup.
        /// Default is 3600 (1 hour).
        /// </summary>
        public int CleanupIntervalSeconds
        {
            get => _CleanupIntervalSeconds;
            set
            {
                if (value < 60) value = 60;
                if (value > 86400) value = 86400; // Max 24 hours
                _CleanupIntervalSeconds = value;
            }
        }

        /// <summary>
        /// Records waiting to be written. Records are written to the database by a background writer, never on the
        /// request path; when this many are waiting, further records are dropped (counted as <c>dropped</c> in
        /// <c>switchboard_history_records_total</c>) rather than slowing requests. Read once at startup.
        /// Default is 10000. Minimum is 1. Maximum is 1000000. Values are clamped.
        /// </summary>
        public int QueueCapacity
        {
            get => _QueueCapacity;
            set => _QueueCapacity = Math.Clamp(value, 1, 1000000);
        }

        /// <summary>
        /// Most records the background writer stores in one database transaction. Larger batches write faster;
        /// a batch that fails is retried one record at a time. Read once at startup.
        /// Default is 100. Minimum is 1 (one transaction per record). Maximum is 1000. Values are clamped.
        /// </summary>
        public int BatchSize
        {
            get => _BatchSize;
            set => _BatchSize = Math.Clamp(value, 1, 1000);
        }

        /// <summary>
        /// Longest time in milliseconds the background writer waits for more records to fill a batch once it has
        /// at least one. Records are therefore stored at most about this long after they are queued (plus the time
        /// the write takes). Read once at startup.
        /// Default is 50. Minimum is 0 (write whatever is queued at once). Maximum is 10000. Values are clamped.
        /// </summary>
        public int BatchMaxWaitMs
        {
            get => _BatchMaxWaitMs;
            set => _BatchMaxWaitMs = Math.Clamp(value, 0, 10000);
        }

        /// <summary>
        /// Redaction rules and the hash key for request history (v7.4.0). Applies immediately. Null sets the default
        /// (no rules). Never null.
        /// </summary>
        public RequestHistoryRedactionSettings Redaction
        {
            get => _Redaction;
            set => _Redaction = value ?? new RequestHistoryRedactionSettings();
        }

        #endregion

        #region Private-Members

        private RequestHistoryRedactionSettings _Redaction = new RequestHistoryRedactionSettings();
        private int _QueueCapacity = 10000;
        private int _BatchSize = 100;
        private int _BatchMaxWaitMs = 50;
        private int _MaxRequestBodySize = 65536;
        private int _MaxResponseBodySize = 65536;
        private int _RetentionDays = 7;
        private int _MaxRecords = 100000;
        private int _CleanupIntervalSeconds = 3600;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RequestHistorySettings()
        {
        }

        #endregion
    }
}
