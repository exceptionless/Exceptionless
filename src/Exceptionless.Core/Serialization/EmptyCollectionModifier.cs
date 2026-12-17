using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;

namespace Exceptionless.Core.Serialization;

/// <summary>
/// A type info modifier that skips empty collections during serialization to match Newtonsoft's behavior.
/// </summary>
public static class EmptyCollectionModifier
{
    /// <summary>
    /// Modifies JSON type info to skip empty collections/dictionaries during serialization.
    /// </summary>
    public static void SkipEmptyCollections(JsonTypeInfo typeInfo)
    {
        foreach (var property in typeInfo.Properties)
        {
            // For properties typed as IEnumerable (but not string), check at compile time
            if (typeof(IEnumerable).IsAssignableFrom(property.PropertyType) && property.PropertyType != typeof(string))
            {
                // Compile a zero-boxing Count accessor at setup time to avoid reflection during serialization.
                // Handles types like HashSet<T> / TagSet that implement ICollection<T> but not non-generic ICollection.
                var countGetter = GetCountGetter(property.PropertyType);
                var originalShouldSerialize = property.ShouldSerialize;

                property.ShouldSerialize = (obj, value) =>
                {
                    if (originalShouldSerialize is not null && !originalShouldSerialize(obj, value))
                        return false;

                    return !IsEmptyCollection(value, countGetter);
                };
            }
            // For object-typed properties, check the runtime value
            else if (property.PropertyType == typeof(object))
            {
                var originalShouldSerialize = property.ShouldSerialize;
                property.ShouldSerialize = (obj, value) =>
                {
                    // First check original condition if any
                    if (originalShouldSerialize is not null && !originalShouldSerialize(obj, value))
                        return false;

                    // Then check if runtime value is an empty collection
                    return !IsEmptyCollection(value, null);
                };
            }
        }
    }

    private static bool IsEmptyCollection(object? value, Func<object, int>? countGetter)
    {
        return value switch
        {
            // Setting ShouldSerialize on a property can bypass DefaultIgnoreCondition.WhenWritingNull
            // in some .NET versions, so we must explicitly handle null here.
            null => true,
            string => false, // strings are IEnumerable but should not be treated as collections
            ICollection { Count: 0 } => true, // List<T>, Dictionary<K,V>, arrays
            ICollection<string?> { Count: 0 } => true, // TagSet / HashSet<string?>
            _ => countGetter is not null && countGetter(value) == 0
        };
    }

    /// <summary>
    /// Compiles a Count property getter for types that implement ICollection{T} but not ICollection.
    /// Called once at type-info setup time; the compiled delegate is reused for all serializations.
    /// </summary>
    private static Func<object, int>? GetCountGetter(Type propertyType)
    {
        // Fast pattern matches already handle ICollection and ICollection<string?> (e.g., TagSet).
        if (typeof(ICollection).IsAssignableFrom(propertyType) || typeof(ICollection<string?>).IsAssignableFrom(propertyType))
            return null;

        PropertyInfo? countProperty = null;

        // Check if it implements ICollection<T> (e.g., HashSet<T>)
        var genericCollectionInterface = propertyType.GetInterfaces()
            .FirstOrDefault(iface => iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(ICollection<>));

        if (genericCollectionInterface is not null)
            countProperty = genericCollectionInterface.GetProperty("Count");
        else
            countProperty = propertyType.GetProperty("Count");

        if (countProperty is null || countProperty.PropertyType != typeof(int) || countProperty.DeclaringType is null)
            return null;

        var parameter = Expression.Parameter(typeof(object), "collection");
        var cast = Expression.Convert(parameter, countProperty.DeclaringType);
        var propertyAccess = Expression.Property(cast, countProperty);
        return Expression.Lambda<Func<object, int>>(propertyAccess, parameter).Compile();
    }
}
