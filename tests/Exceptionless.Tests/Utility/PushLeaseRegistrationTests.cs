using Exceptionless.Core.Utility;
using Exceptionless.Core;
using Exceptionless.Insulation.Redis;
using Foundatio.Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Exceptionless.Tests.Utility;

public sealed class PushLeaseRegistrationTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Fact]
    public void RedisMessageBusWithoutDistributedCache_UsesDistributedPushLeases()
    {
        // Arrange
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BaseURL"] = "http://localhost:7110",
            ["ConnectionStrings:Cache"] = "provider=memory;",
            ["ConnectionStrings:MessageBus"] = "provider=redis;server=localhost:6379;"
        }).Build();
        var options = AppOptions.ReadFromConfiguration(configuration);
        var services = new ServiceCollection();
        services.AddSingleton<IConnectionLeaseStore, ConnectionLeaseStore>();

        // Act
        Insulation.Bootstrapper.RegisterServices(services, options, runMaintenanceTasks: false);

        // Assert
        Assert.Equal(typeof(RedisConnectionLeaseStore), Assert.Single(services, service => service.ServiceType == typeof(IConnectionLeaseStore)).ImplementationType);
    }
}
