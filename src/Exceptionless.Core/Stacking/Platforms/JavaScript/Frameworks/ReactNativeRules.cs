using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// React Native: renderer, bridge and Hermes runtime frames.
/// </summary>
public sealed class ReactNativeRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "react-native";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths = ["InternalBytecode.js", "ReactNativeRenderer", "ReactFabric", "MessageQueue.js", "/Libraries/Renderer/", "/Libraries/BatchedBridge/", "/Libraries/Core/"]
        }
    ];
}
