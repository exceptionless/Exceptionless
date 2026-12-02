using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript.Frameworks;

/// <summary>
/// Analytics, tag manager, chat and payment scripts loaded from their own hosts, plus public CDNs. Errors that only pass through them are grouped by where they happened, not blamed on the app.
/// </summary>
public sealed class ThirdPartyScriptRules : StackingRuleSet
{
    public override string Platform => JavaScriptPlatform.PlatformName;
    public override string Name => "third-party";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths =
            [
                "googletagmanager.com/", "google-analytics.com/", "googleadservices.com/", "googlesyndication.com/", "doubleclick.net/",
                "connect.facebook.net/", "static.hotjar.com/", "script.hotjar.com/", "js.stripe.com/", "cdn.segment.com/",
                "widget.intercom.io/", "js.intercomcdn.com/", "snap.licdn.com/", "static.ads-twitter.com/", "cdn.mxpnl.com/",
                "js.hs-scripts.com/", "js.hsforms.net/", "cdn.jsdelivr.net/", "unpkg.com/", "cdnjs.cloudflare.com/",
                "code.jquery.com/", "ajax.googleapis.com/", "polyfill.io/", "challenges.cloudflare.com/", "www.gstatic.com/",
                "maps.googleapis.com/", "www.google.com/recaptcha/", "clarity.ms/", "cdn.amplitude.com/", "cdn.optimizely.com/"
            ]
        }
    ];
}
