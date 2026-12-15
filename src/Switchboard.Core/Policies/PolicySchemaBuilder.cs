#nullable enable

namespace Switchboard.Core.Policies
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Linq;
    using System.Reflection;
    using System.Runtime.Serialization;
    using System.Text.Json.Nodes;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Builds OpenAPI 3 component schemas for policy types by reflection, so the management API document
    /// always matches the policy models. Thread-safe.
    /// </summary>
    public static class PolicySchemaBuilder
    {
        #region Public-Members

        /// <summary>
        /// Policy types published as named component schemas.
        /// </summary>
        public static readonly IReadOnlyList<Type> PolicyTypes = new List<Type>
        {
            typeof(HeaderRule),
            typeof(RateLimitPolicy),
            typeof(CorsPolicy),
            typeof(AffinityCookieSettings),
            typeof(AffinityPolicy),
            typeof(StaticApiKey),
            typeof(ApiKeyAuthSettings),
            typeof(JwtAuthSettings),
            typeof(BasicAuthUser),
            typeof(BasicAuthSettings),
            typeof(ForwardAuthSettings),
            typeof(EndpointAuthenticationPolicy),
            typeof(IpFilterPolicy),
            typeof(MatchCondition),
            typeof(MatchExpression),
            typeof(MaintenancePolicy),
            typeof(RetryPolicy),
            typeof(TimeoutPolicy),
            typeof(CompressionPolicy),
            typeof(CachePolicy),
            typeof(PinningRule),
            typeof(HistoryPolicy),
            typeof(HistoryRedactionPolicy),
            typeof(RedactionRule),
            typeof(EndpointHooksPolicy),
            typeof(GatewayResponseModeRule),
            typeof(LoadBalancingKeyPolicy),
            typeof(StaticResponse),
            typeof(RedirectResponse),
            typeof(ResponseRuleMatch),
            typeof(ResponseRuleTemplate),
            typeof(ResponseRuleForward),
            typeof(ResponseRule),
            typeof(OpenApiEndpointMetadata),
            typeof(OpenApiRouteDocumentation),
            typeof(OpenApiParameterDocumentation),
            typeof(OpenApiRequestBodyDocumentation),
            typeof(OpenApiResponseDocumentation),
            typeof(OpenApiMediaTypeDocumentation),
            typeof(ErrorResponseTemplate),
            typeof(ForwardingSettings),
            typeof(HealthCheckRules),
            typeof(OriginConnectionSettings),
            typeof(OriginSrvSettings),
            typeof(OriginTlsSettings)
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a component schema for every policy type to a schema dictionary.
        /// </summary>
        /// <param name="schemas">Component schemas, keyed by name.</param>
        /// <exception cref="ArgumentNullException">Thrown when schemas is null.</exception>
        public static void AddPolicySchemas(Dictionary<string, object> schemas)
        {
            ArgumentNullException.ThrowIfNull(schemas);
            foreach (Type t in PolicyTypes)
                schemas[t.Name] = BuildObjectSchema(t);
        }

        /// <summary>
        /// Add the properties declared by a policy interface (for example <see cref="IEndpointPolicies"/>)
        /// to an object schema's property dictionary.
        /// </summary>
        /// <param name="properties">Property schemas, keyed by property name.</param>
        /// <param name="policyInterface">Interface whose properties are added.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is null.</exception>
        public static void AddInterfaceProperties(Dictionary<string, object> properties, Type policyInterface)
        {
            ArgumentNullException.ThrowIfNull(properties);
            ArgumentNullException.ThrowIfNull(policyInterface);
            foreach (PropertyInfo p in policyInterface.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                properties[p.Name] = BuildPropertySchema(p.PropertyType, IsNullable(p));
        }

        /// <summary>
        /// Build an object schema for a type from its public read/write instance properties, plus its public read-only
        /// properties (computed values such as <see cref="RateLimitPolicy.EffectiveBurst"/>) marked readOnly. Properties
        /// marked <see cref="JsonIgnoreAttribute"/> (always) are left out.
        /// </summary>
        /// <param name="type">Type.</param>
        /// <returns>Schema.</returns>
        /// <exception cref="ArgumentNullException">Thrown when type is null.</exception>
        public static Dictionary<string, object> BuildObjectSchema(Type type)
        {
            ArgumentNullException.ThrowIfNull(type);
            Dictionary<string, object> props = new Dictionary<string, object>();
            foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!p.CanRead || p.GetGetMethod() == null || p.GetIndexParameters().Length > 0) continue;
                JsonIgnoreAttribute? ignore = p.GetCustomAttribute<JsonIgnoreAttribute>();
                if (ignore != null && ignore.Condition == JsonIgnoreCondition.Always) continue;
                Dictionary<string, object> schema = BuildPropertySchema(p.PropertyType, IsNullable(p));
                if (!p.CanWrite || p.GetSetMethod() == null) schema["readOnly"] = true;
                props[p.Name] = schema;
            }

            return new Dictionary<string, object>
            {
                ["type"] = "object",
                ["properties"] = props
            };
        }

        /// <summary>
        /// Get the JSON names of an enum's values (honoring <see cref="EnumMemberAttribute"/>).
        /// </summary>
        /// <param name="enumType">Enum type.</param>
        /// <returns>Names.</returns>
        /// <exception cref="ArgumentException">Thrown when enumType is not an enum.</exception>
        public static List<string> EnumNames(Type enumType)
        {
            ArgumentNullException.ThrowIfNull(enumType);
            if (!enumType.IsEnum) throw new ArgumentException("Type " + enumType.Name + " is not an enum.", nameof(enumType));
            return enumType.GetFields(BindingFlags.Public | BindingFlags.Static)
                .Select(f => f.GetCustomAttribute<EnumMemberAttribute>()?.Value ?? f.Name)
                .ToList();
        }

        #endregion

        #region Private-Methods

        private static bool IsNullable(PropertyInfo p)
        {
            if (Nullable.GetUnderlyingType(p.PropertyType) != null) return true;
            if (p.PropertyType.IsValueType) return false;
            NullabilityInfo info = new NullabilityInfoContext().Create(p);
            return info.WriteState == NullabilityState.Nullable || info.ReadState == NullabilityState.Nullable;
        }

        private static Dictionary<string, object> BuildPropertySchema(Type type, bool nullable)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            Dictionary<string, object> schema;

            if (t == typeof(object)) return new Dictionary<string, object> { ["description"] = "Any JSON value." };
            if (t == typeof(JsonObject)) schema = new Dictionary<string, object> { ["type"] = "object", ["additionalProperties"] = true, ["description"] = "A JSON schema object, kept exactly as given." };
            else if (t == typeof(string)) schema = new Dictionary<string, object> { ["type"] = "string" };
            else if (t == typeof(bool)) schema = new Dictionary<string, object> { ["type"] = "boolean" };
            else if (t == typeof(int) || t == typeof(short)) schema = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int32" };
            else if (t == typeof(long)) schema = new Dictionary<string, object> { ["type"] = "integer", ["format"] = "int64" };
            else if (t == typeof(double) || t == typeof(float) || t == typeof(decimal)) schema = new Dictionary<string, object> { ["type"] = "number" };
            else if (t.IsEnum) schema = new Dictionary<string, object> { ["type"] = "string", ["enum"] = EnumNames(t) };
            else if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>))
                schema = new Dictionary<string, object> { ["type"] = "object", ["additionalProperties"] = BuildPropertySchema(t.GetGenericArguments()[1], false) };
            else if (t != typeof(string) && typeof(IEnumerable).IsAssignableFrom(t))
            {
                Type item = t.IsArray ? t.GetElementType()! : (t.IsGenericType ? t.GetGenericArguments()[0] : typeof(object));
                schema = new Dictionary<string, object> { ["type"] = "array", ["items"] = BuildPropertySchema(item, false) };
            }
            else if (PolicyTypes.Contains(t)) schema = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + t.Name };
            else schema = new Dictionary<string, object> { ["type"] = "object" };

            if (nullable && !schema.ContainsKey("$ref")) schema["nullable"] = true;
            if (nullable && schema.ContainsKey("$ref"))
            {
                // OpenAPI 3.0 cannot mark a $ref nullable directly; wrap it.
                return new Dictionary<string, object>
                {
                    ["nullable"] = true,
                    ["allOf"] = new List<object> { schema }
                };
            }

            return schema;
        }

        #endregion
    }
}
