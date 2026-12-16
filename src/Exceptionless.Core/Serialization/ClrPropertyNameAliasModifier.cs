using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;
using Exceptionless.Core.Models.Data;

namespace Exceptionless.Core.Serialization;

/// <summary>
/// Adds deserialization-only CLR property-name aliases (e.g., <c>HttpMethod</c>, <c>OSName</c>, <c>StackTrace</c>)
/// to known event data models so legacy PascalCase/camelCase payloads bind directly during UTF-8 deserialization
/// without intermediate dictionary normalization.
/// </summary>
internal static class ClrPropertyNameAliasModifier
{
    private static readonly FrozenSet<Type> _aliasedTypes = new Type[]
    {
        typeof(Error),
        typeof(InnerError),
        typeof(StackFrame),
        typeof(Method),
        typeof(Parameter),
        typeof(Models.Data.Module),
        typeof(SimpleError),
        typeof(RequestInfo),
        typeof(EnvironmentInfo),
        typeof(UserInfo),
        typeof(UserDescription),
        typeof(Location),
        typeof(ManualStackingInfo),
        typeof(SubmissionClient)
    }.ToFrozenSet();

    public static void AddClrPropertyNameAliases(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object || !_aliasedTypes.Contains(typeInfo.Type))
            return;

        int existingCount = typeInfo.Properties.Count;
        var existingNames = new HashSet<string>(existingCount, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < existingCount; i++)
            existingNames.Add(typeInfo.Properties[i].Name);

        for (int i = 0; i < existingCount; i++)
        {
            var property = typeInfo.Properties[i];
            if (property.Set is null || property.AttributeProvider is not PropertyInfo clrProperty)
                continue;

            string aliasName = clrProperty.Name;
            if (!existingNames.Add(aliasName))
                continue;

            var alias = typeInfo.CreateJsonPropertyInfo(property.PropertyType, aliasName);
            alias.Get = null;
            alias.Set = property.Set;
            alias.ShouldSerialize = static (_, _) => false;
            alias.CustomConverter = property.CustomConverter;
            alias.NumberHandling = property.NumberHandling;
            alias.ObjectCreationHandling = property.ObjectCreationHandling;
            typeInfo.Properties.Add(alias);
        }
    }
}
