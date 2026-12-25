using Exceptionless.Core.Utility;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Utility;

public sealed class UserAgentParserTests : TestWithLoggingBase
{
    public UserAgentParserTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(512, 1)]
    [InlineData(513, 0)]
    public async Task ParseAsync_LongUserAgent_OnlyCachesUpTo512Characters(int length, int expectedCachedCount)
    {
        // Arrange
        var parser = new UserAgentParser(TimeProvider.System, Log);
        string userAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36 ".PadRight(length, 'x');

        // Act
        var result = await parser.ParseAsync(userAgent);

        // Assert
        Assert.Equal("Chrome", result?.UA.Family);
        Assert.Equal(expectedCachedCount, parser.CachedCount);
    }
}
