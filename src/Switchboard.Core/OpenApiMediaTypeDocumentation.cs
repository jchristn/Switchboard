#nullable enable

namespace Switchboard.Core
{
    using System.Text.Json.Nodes;

    /// <summary>
    /// OpenAPI media type documentation.
    /// </summary>
    public class OpenApiMediaTypeDocumentation
    {
        #region Public-Members

        /// <summary>
        /// Schema type (string, integer, boolean, array, object). Not used when <see cref="Schema"/> is set.
        /// </summary>
        public string SchemaType { get; set; } = "object";

        /// <summary>
        /// Schema format (e.g., int32, int64, date-time, email, uuid).
        /// </summary>
        public string? SchemaFormat { get; set; } = null;

        /// <summary>
        /// Full JSON schema of the body (7.4.1), given inline as a JSON object and written to the OpenAPI document exactly
        /// as given: <c>type</c>, <c>properties</c>, <c>required</c>, <c>items</c>, <c>enum</c>, <c>allOf</c>, nested
        /// schemas, and <c>{ "$ref": "#/components/schemas/Name" }</c> for a schema in
        /// <see cref="Switchboard.Core.Settings.OpenApiDocumentSettings.Schemas"/>. When set, <see cref="SchemaType"/> and
        /// <see cref="SchemaFormat"/> are not used. Default is null (the schema is built from those two). The JSON Schema
        /// dialect is the one OpenAPI 3.0.3 defines; it is not checked.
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
        public OpenApiMediaTypeDocumentation()
        {

        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
