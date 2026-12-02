using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// HTTP clients: OkHttp, Retrofit, Apache HttpClient, Feign and others.
/// </summary>
public sealed class HttpClientRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "http-clients";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["okhttp3.", "okio.", "retrofit2.", "org.apache.http.", "org.apache.hc.", "feign.", "io.github.openfeign.", "org.asynchttpclient.", "com.github.tomakehurst.wiremock."] }
    ];
}
