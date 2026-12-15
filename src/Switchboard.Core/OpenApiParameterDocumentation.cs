#nullable enable

namespace Switchboard.Core
{
    using System.Text.Json.Nodes;

    /// <summary>
    /// OpenAPI parameter documentation.
    /// </summary>
    public class OpenApiParameterDocumentation
    {
        #region Public-Members

        /// <summary>
        /// Parameter name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Parameter location (path, query, header, cookie).
        /// </summary>
        public string In { get; set; } = "query";

        /// <summary>
        /// Parameter description.
        /// </summary>
        public string? Description { get; set; } = null;

        /// <summary>
        /// Whether the parameter is required.
        /// </summary>
        public bool Required { get; set; } = false;

        /// <summary>
        /// Whether the parameter is deprecated.
        /// </summary>
        public bool Deprecated { get; set; } = false;

        /// <summary>
        /// Schema type (string, integer, boolean, array, object). Not used when <see cref="Schema"/> is set.
        /// </summary>
        public string SchemaType { get; set; } = "string";

        /// <summary>
        /// Schema format (e.g., int32, int64, date-time, email).
        /// </summary>
        public string? SchemaFormat { get; set; } = null;

        /// <summary>
        /// Full JSON schema of the parameter (7.4.1), given inline as a JSON object and written to the OpenAPI document
        /// exactly as given (for example an <c>enum</c>, a <c>pattern</c>, or an array with <c>items</c>). When set,
        /// <see cref="SchemaType"/> and <see cref="SchemaFormat"/> are not used. Default is null.
        /// </summary>
        /// <exception cref="System.ArgumentException">Thrown when an object in the schema has the same property twice.</exception>
        public JsonObject? Schema
        {
            get => _Schema;
            set => _Schema = OpenApiSchemaReader.Read(value, nameof(Schema));
        }

        /// <summary>
        /// Example value: any JSON value, written to the document as given. Default is null (no example).
        /// </summary>
        public object? Example { get; set; } = null;

        #endregion

        #region Private-Members

        private JsonObject? _Schema = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OpenApiParameterDocumentation()
        {

        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
