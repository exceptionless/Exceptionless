using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// JSON, XML and binary serializers.
/// </summary>
public sealed class SerializationRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "serialization";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["com.fasterxml.jackson.", "com.google.gson.", "org.json.", "com.squareup.moshi.", "kotlinx.serialization.", "com.google.protobuf.", "org.yaml.snakeyaml.", "jakarta.xml.", "org.glassfish.jaxb.", "com.thoughtworks.xstream.", "org.apache.avro."] }
    ];
}
