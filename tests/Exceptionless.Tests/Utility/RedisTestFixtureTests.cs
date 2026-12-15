using Aspire.Hosting.ApplicationModel;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Utility;

public sealed class RedisTestFixtureTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Fact]
    public async Task CreateBuilderAsync_RegistersOnlyAnIsolatedRedisContainer()
    {
        // Arrange
        var cancellationToken = TestCancellationToken;

        // Act
        await using var builder = await RedisTestFixture.CreateBuilderAsync(cancellationToken);

        // Assert
        var resource = Assert.IsType<RedisResource>(Assert.Single(builder.Resources.OfType<ContainerResource>()));
        Assert.Equal("Redis", resource.Name);
        Assert.Null(Assert.Single(resource.Annotations.OfType<EndpointAnnotation>()).Port);
        Assert.DoesNotContain(resource.Annotations, annotation => annotation is ContainerLifetimeAnnotation { Lifetime: ContainerLifetime.Persistent });
    }
}
