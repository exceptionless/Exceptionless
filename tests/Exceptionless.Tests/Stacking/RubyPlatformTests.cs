using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Platforms.Ruby;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

public sealed class RubyPlatformTests : TestWithLoggingBase
{
    private readonly RubyPlatform _platform = new();

    public RubyPlatformTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData("undefined method `call' for nil:NilClass", "undefined method 'call' for nil")]
    [InlineData("undefined method 'call' for nil", "undefined method 'call' for nil")]
    [InlineData("undefined method `jid=' for #<TestJob:0x000055d5c1a0b2c8>", "undefined method 'jid=' for an instance of TestJob")]
    [InlineData("undefined method `jid=' for an instance of TestJob", "undefined method 'jid=' for an instance of TestJob")]
    [InlineData("undefined method `paid?' for #<Billing::Invoice id: 4, total: 5>", "undefined method 'paid?' for an instance of Billing::Invoice")]
    [InlineData("undefined method `upcase' for 3:Integer", "undefined method 'upcase' for an instance of Integer")]
    [InlineData("undefined method `find_by_slug' for Order:Class", "undefined method 'find_by_slug' for class Order")]
    [InlineData("undefined method `helper' for Admin::Helpers:Module", "undefined method 'helper' for module Admin::Helpers")]
    [InlineData("undefined local variable or method `usr' for main:Object", "undefined local variable or method 'usr' for main")]
    [InlineData("private method `secret' called for #<Order:0x00007f>", "private method 'secret' called for an instance of Order")]
    [InlineData("undefined method `nmae' for #<User:0x1>\nDid you mean?  name", "undefined method 'nmae' for an instance of User")]
    [InlineData("uninitialized constant Foo", "uninitialized constant Foo")]
    public void NormalizeMessage_OlderNoMethodErrorWording_ReadsLikeRuby34(string message, string expected)
    {
        // Arrange is provided by the theory data.

        // Act
        string normalized = _platform.NormalizeMessage(message, "NoMethodError", StackingVersions.Latest);

        // Assert
        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void NormalizeMessage_OtherErrorType_LeavesMessageAlone()
    {
        // Arrange
        const string message = "undefined method `call' for nil:NilClass";

        // Act
        string normalized = _platform.NormalizeMessage(message, "RuntimeError", StackingVersions.Latest);

        // Assert
        Assert.Equal(message, normalized);
    }

    [Theory]
    [InlineData("/app/app/models/order.rb:42:in 'Order#place'", "models/order.rb:place")]
    [InlineData("/app/app/models/order.rb:42:in `place'", "models/order.rb:place")]
    [InlineData("/app/app/models/order.rb:42:in 'block (2 levels) in Order.import'", "models/order.rb:import")]
    [InlineData("/app/app/views/orders/show.html.erb:7:in '_app_views_orders_show_html_erb___2283749385610392731_21180'", "orders/show.html.erb:_app_views_orders_show_html_erb")]
    [InlineData("/app/app/views/orders/show.html.erb:7:in `_app_views_orders_show_html_erb__1342384470282611009_21200'", "orders/show.html.erb:_app_views_orders_show_html_erb")]
    [InlineData("(eval at /app/lib/report.rb:12):3:in 'Report#total'", "lib/report.rb:total")]
    [InlineData("/app/lib/tasks/import.rake:5:in '<top (required)>'", "tasks/import.rake:<top (required)>")]
    public void GetKey_RubyVersionsAndCompiledViews_UseTheSameKey(string line, string expected)
    {
        // Arrange
        var frame = Assert.Single(_platform.Parse(line, StackingVersions.Latest).Frames);

        // Act
        var key = _platform.GetKey(frame, _platform.Describe(frame, StackingVersions.Latest), StackingVersions.Latest);

        // Assert
        Assert.Equal(expected, key.Key);
    }

    [Fact]
    public void Parse_InternalFrame_IsParsedAsARuntimeFrame()
    {
        // Arrange
        const string trace = "<internal:kernel>:168:in 'Kernel#loop'\n/app/lib/tasks/importer.rb:31:in 'Importer#run'";

        // Act
        var frames = _platform.Parse(trace, StackingVersions.Latest).Frames;

        // Assert
        Assert.Equal(2, frames.Count);
        Assert.Equal("<internal:kernel>", frames[0].FileName);
        Assert.True(_platform.IsRuntimeFrame(frames[0], _platform.Describe(frames[0], StackingVersions.Latest), StackingVersions.Latest));
        Assert.False(_platform.IsRuntimeFrame(frames[1], _platform.Describe(frames[1], StackingVersions.Latest), StackingVersions.Latest));
    }
}
