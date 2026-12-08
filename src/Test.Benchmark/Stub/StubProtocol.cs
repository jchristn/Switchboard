namespace Test.Benchmark.Stub
{
    using System;
    using System.Globalization;

    /// <summary>
    /// The wire contract between the harness and its stub origins. A stub answers any path; the <c>op</c> query
    /// parameter picks the behavior, so the same stub serves every route prefix Switchboard forwards.
    /// </summary>
    public static class StubProtocol
    {
        /// <summary>
        /// Response header naming the stub origin that answered.
        /// </summary>
        public const string StubIdHeader = "X-Stub-Id";

        /// <summary>
        /// Response header naming the stub's group.
        /// </summary>
        public const string StubGroupHeader = "X-Stub-Group";

        /// <summary>
        /// Health check path.
        /// </summary>
        public const string HealthPath = "/health";

        /// <summary>
        /// Small fixed response (the default when no <c>op</c> is given).
        /// </summary>
        public const string OpSmall = "small";

        /// <summary>
        /// Deterministic payload of <c>size</c> bytes from <c>seed</c>; <c>chunked=1</c> omits Content-Length.
        /// </summary>
        public const string OpDownload = "download";

        /// <summary>
        /// Read the request body as a stream and answer <c>{length}:{sha256}</c>.
        /// </summary>
        public const string OpUpload = "upload";

        /// <summary>
        /// Answer with the request body, unchanged.
        /// </summary>
        public const string OpEcho = "echo";

        /// <summary>
        /// Body of the small response.
        /// </summary>
        public const string SmallBody = "ok";

        /// <summary>
        /// Build the query string for an operation.
        /// </summary>
        /// <param name="op">Operation name.</param>
        /// <param name="size">Payload size for <see cref="OpDownload"/>; ignored otherwise.</param>
        /// <param name="seed">Payload seed for <see cref="OpDownload"/>; ignored otherwise.</param>
        /// <param name="chunked">True to omit Content-Length on a download.</param>
        /// <returns>Query string starting with <c>?</c>. Never null.</returns>
        public static string Query(string op, long size, ulong seed, bool chunked)
        {
            if (String.Equals(op, OpDownload, StringComparison.Ordinal))
            {
                return "?op=" + op
                    + "&size=" + size.ToString(CultureInfo.InvariantCulture)
                    + "&seed=" + seed.ToString(CultureInfo.InvariantCulture)
                    + (chunked ? "&chunked=1" : "");
            }
            return "?op=" + op;
        }

        /// <summary>
        /// Format the upload answer.
        /// </summary>
        /// <param name="length">Bytes received.</param>
        /// <param name="sha256Hex">Lower-case hex SHA-256 of the bytes received.</param>
        /// <returns>The answer. Never null.</returns>
        public static string UploadAnswer(long length, string sha256Hex)
        {
            return length.ToString(CultureInfo.InvariantCulture) + ":" + sha256Hex;
        }
    }
}
