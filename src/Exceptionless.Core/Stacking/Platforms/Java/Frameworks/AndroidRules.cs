using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// Android libraries outside the platform: Google Play services, Jetpack Compose runtime internals, Square and Facebook libraries.
/// Android wraps an activity's startup failure in RuntimeException("Unable to start activity ..."), which the
/// innermost app frame already sees through.
/// </summary>
public sealed class AndroidRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "android";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["com.google.android.", "com.google.firebase.", "com.squareup.", "com.facebook.", "io.sentry.", "com.bumptech.glide.", "coil.", "com.jakewharton."] }
    ];
}
