using Exceptionless.Web.Hubs;
using Exceptionless.Tests.Utility;
using Xunit;

namespace Exceptionless.Tests.Hubs;

public sealed class PushConnectionRegistryTests
{
    [Fact]
    public void TryRegister_RevocationArrivesFirst_RejectsInFlightConnection()
    {
        // Arrange
        var registry = new PushConnectionRegistry(new ProxyTimeProvider());

        // Act
        var revoked = registry.RevokeToken("token");
        bool registered = registry.TryRegister("connection", "user", "token", ["organization"]);

        // Assert
        Assert.Empty(revoked);
        Assert.False(registered);
    }

    [Fact]
    public void RevokeToken_RegisteredConnection_ReturnsOnlyLocalTokenConnections()
    {
        // Arrange
        var registry = new PushConnectionRegistry(new ProxyTimeProvider());
        Assert.True(registry.TryRegister("target", "user", "token", ["organization"]));
        Assert.True(registry.TryRegister("other", "user", "other-token", ["organization"]));

        // Act
        var revoked = registry.RevokeToken("token");

        // Assert
        Assert.Equal(["target"], revoked);
    }

    [Fact]
    public void MembershipAndUnregister_KeepRoutingIndexesConsistent()
    {
        // Arrange
        var registry = new PushConnectionRegistry(new ProxyTimeProvider());
        Assert.True(registry.TryRegister("connection", "user", "token", ["first"]));

        // Act
        registry.AddGroup("connection", "second");
        registry.RemoveGroup("connection", "first");

        // Assert
        Assert.Equal(["connection"], registry.GetUserConnections("user"));
        Assert.Empty(registry.GetGroupConnections("first"));
        Assert.Equal(["connection"], registry.GetGroupConnections("second"));

        // Act
        registry.Unregister("connection");

        // Assert
        Assert.Empty(registry.GetUserConnections("user"));
        Assert.Empty(registry.GetGroupConnections("second"));
        Assert.Empty(registry.RevokeToken("token"));
    }
}
