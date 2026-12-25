using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Exceptionless.Core.Extensions;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Exceptionless.Web.Utility.OpenApi;

/// <summary>
/// Schema transformer that populates Delta&lt;T&gt; schemas with the properties from T.
/// All properties are optional to represent PATCH semantics (partial updates).
/// </summary>
public class DeltaSchemaTransformer : IOpenApiSchemaTransformer
{
    private static readonly NullabilityInfoContext NullabilityContext = new();

    public async Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        var type = context.JsonTypeInfo.Type;

        // Check if this is a Delta<T> type
        if (!IsDeltaType(type))
            return;

        // Get the inner type T from Delta<T>
        var innerType = type.GetGenericArguments().FirstOrDefault();
        if (innerType is null)
            return;

        // Set the type to object
        schema.Type = JsonSchemaType.Object;

        // Add properties from the inner type
        schema.Properties ??= new Dictionary<string, IOpenApiSchema>();
        var unknownPropertiesProperty = type.GetProperty(nameof(Delta<object>.UnknownProperties));
        if (unknownPropertiesProperty is not null)
        {
            string? unknownPropertiesName = JsonPropertyNameResolver.GetJsonPropertyName(context.JsonTypeInfo, unknownPropertiesProperty);
            if (unknownPropertiesName is not null)
                schema.Properties.Remove(unknownPropertiesName);
        }

        foreach (var property in innerType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite))
        {
            bool isNullable = IsPropertyNullable(property);
            if (IsComplexType(property.PropertyType) && !TryGetEnumerableElementType(property.PropertyType, out _))
            {
                var objectSchema = await context.GetOrCreateSchemaAsync(property.PropertyType, null, cancellationToken);
                schema.Properties[property.Name.ToLowerUnderscoredWords()] = isNullable
                    ? new OpenApiSchema { OneOf = [new OpenApiSchema { Type = JsonSchemaType.Null }, objectSchema] }
                    : objectSchema;
                continue;
            }

            var propertySchema = CreateSchemaForType(property.PropertyType, isNullable);
            await PopulateNestedSchemaAsync(propertySchema, property.PropertyType, context, cancellationToken);

            // Apply data annotations from the inner type's property
            DataAnnotationHelper.ApplyToSchema(propertySchema, property);
            ApplyArrayAnnotations(propertySchema, property);

            string propertyName = property.Name.ToLowerUnderscoredWords();
            schema.Properties[propertyName] = propertySchema;
        }

        // Ensure no required array - all properties are optional for PATCH
        schema.Required = null;

    }

    private static async Task PopulateNestedSchemaAsync(
        OpenApiSchema schema,
        Type type,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;

        if (type.IsGenericType && type.GetInterfaces().Concat([type]).Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>)))
        {
            var valueType = type.GetGenericArguments().ElementAtOrDefault(1);
            if (valueType is not null && IsComplexType(valueType))
                schema.AdditionalProperties = await context.GetOrCreateSchemaAsync(valueType, null, cancellationToken);

            return;
        }

        if (TryGetEnumerableElementType(type, out var elementType) && IsComplexType(elementType))
            schema.Items = await context.GetOrCreateSchemaAsync(elementType, null, cancellationToken);
    }

    private static bool IsComplexType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type != typeof(string)
            && type != typeof(bool)
            && type != typeof(int)
            && type != typeof(long)
            && type != typeof(short)
            && type != typeof(byte)
            && type != typeof(double)
            && type != typeof(float)
            && type != typeof(decimal)
            && type != typeof(DateTime)
            && type != typeof(DateTimeOffset)
            && type != typeof(Guid)
            && !type.IsEnum;
    }

    private static bool IsDeltaType(Type type)
    {
        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Delta<>);
    }

    private static bool IsPropertyNullable(PropertyInfo property)
    {
        // Check for Nullable<T> value types
        if (Nullable.GetUnderlyingType(property.PropertyType) is not null)
            return true;

        // Check for nullable reference types using NullabilityInfo
        try
        {
            var nullabilityInfo = NullabilityContext.Create(property);
            return nullabilityInfo.WriteState == NullabilityState.Nullable;
        }
        catch
        {
            // If we can't determine nullability, assume not nullable
            return false;
        }
    }

    private static OpenApiSchema CreateSchemaForType(Type type, bool isNullable)
    {
        var schema = new OpenApiSchema();
        JsonSchemaType schemaType = default;

        // Handle nullable value types (int?, DateTime?, etc.)
        var underlyingType = Nullable.GetUnderlyingType(type);
        if (underlyingType is not null)
        {
            type = underlyingType;
            isNullable = true;
        }

        // Add null type if nullable
        if (isNullable)
        {
            schemaType |= JsonSchemaType.Null;
        }

        if (type == typeof(string))
        {
            schemaType |= JsonSchemaType.String;
        }
        else if (type == typeof(bool))
        {
            schemaType |= JsonSchemaType.Boolean;
        }
        else if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte))
        {
            schemaType |= JsonSchemaType.Integer;
        }
        else if (type == typeof(double) || type == typeof(float) || type == typeof(decimal))
        {
            schemaType |= JsonSchemaType.Number;
        }
        else if (type == typeof(DateTime) || type == typeof(DateTimeOffset))
        {
            schemaType |= JsonSchemaType.String;
            schema.Format = "date-time";
        }
        else if (type == typeof(Guid))
        {
            schemaType |= JsonSchemaType.String;
            schema.Format = "uuid";
        }
        else if (type.IsEnum)
        {
            schemaType |= JsonSchemaType.String;
        }
        else if (type.IsGenericType && type.GetInterfaces().Concat([type]).Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>)))
        {
            schemaType |= JsonSchemaType.Object;
            var valueType = type.GetGenericArguments().ElementAtOrDefault(1);
            if (valueType is not null)
            {
                schema.AdditionalProperties = CreateSchemaForType(valueType, false);
            }
        }
        else if (TryGetEnumerableElementType(type, out var elementType))
        {
            schemaType |= JsonSchemaType.Array;
            schema.Items = CreateSchemaForType(elementType, false);
        }
        else
        {
            schemaType = JsonSchemaType.Object;
        }

        schema.Type = schemaType;
        return schema;
    }

    private static void ApplyArrayAnnotations(OpenApiSchema schema, PropertyInfo property)
    {
        if (!schema.Type.HasValue || (schema.Type.Value & JsonSchemaType.Array) != JsonSchemaType.Array)
        {
            return;
        }

        var maxLength = property.GetCustomAttribute<MaxLengthAttribute>();
        if (maxLength is { Length: > -1 })
        {
            schema.MaxItems = maxLength.Length;
        }
    }

    private static bool TryGetEnumerableElementType(Type type, out Type elementType)
    {
        if (type.IsArray)
        {
            elementType = type.GetElementType() ?? typeof(object);
            return true;
        }

        if (type == typeof(string) || !typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
        {
            elementType = typeof(object);
            return false;
        }

        var enumerableType = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));

        elementType = enumerableType?.GetGenericArguments()[0] ?? typeof(object);
        return true;
    }
}
