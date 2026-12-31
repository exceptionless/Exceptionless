using Exceptionless.Core.Configuration;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Configuration;

public sealed class OAuthServerOptionsTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Theory]
    [InlineData("http://127.0.0.1:49152/callback", true)]
    [InlineData("https://127.0.0.1/callback", true)]
    [InlineData("http://[::1]:49152/callback", true)]
    [InlineData("http://localhost/callback", true)]
    [InlineData("https://localhost/callback", true)]
    [InlineData("https://claude.ai/callback", true)]
    [InlineData("https://CLAUDE.com/callback", true)]
    [InlineData("https://chatgpt.com/callback", true)]
    [InlineData("https://chat.openai.com/callback", true)]
    [InlineData("https://vscode.dev/redirect", true)]
    [InlineData("https://insiders.vscode.dev/redirect", true)]
    [InlineData("https://www.cursor.com/agents/mcp/oauth/callback", true)]
    [InlineData("https://grok.com/connectors-oauth-exchange-code/", true)]
    [InlineData("https://agent.example.com/callback", true)]
    [InlineData("https://b\u00fccher.example/callback", true)]
    [InlineData("https://xn--bcher-kva.example/callback", true)]
    [InlineData("http://claude.ai/callback", false)]
    [InlineData("http://agent.example.com/callback", false)]
    [InlineData("https://attacker.example/callback", false)]
    [InlineData("https://cl\u00e4ude.ai/callback", false)]
    [InlineData("https://claude.ai.attacker.example/callback", false)]
    [InlineData("https://claude.ai@attacker.example/callback", false)]
    [InlineData("https://sub.claude.ai/callback", false)]
    [InlineData("https://notclaude.ai/callback", false)]
    [InlineData("https://localhost.attacker.example/callback", false)]
    public void IsRedirectHostAllowed_RedirectUri_AllowsOnlyLoopbackAndTrustedHttpsHosts(string redirectUri, bool expected)
    {
        // Arrange
        var options = ReadOptions(" Agent.Example.com ", "b\u00fccher.example");

        // Act
        bool allowed = options.IsRedirectHostAllowed(new Uri(redirectUri));

        // Assert
        Assert.Equal(expected, allowed);
    }

    [Theory]
    [InlineData("https://agent.example.com")]
    [InlineData("agent.example.com:8443")]
    [InlineData("agent.example.com/callback")]
    [InlineData("*.example.com")]
    public void ReadFromConfiguration_InvalidRedirectHost_Throws(string host)
    {
        // Arrange
        string[] hosts = ["agent.example.com", host];

        // Act
        var exception = Record.Exception(() => ReadOptions(hosts));

        // Assert
        Assert.IsType<ArgumentException>(exception);
        Assert.Contains("OAuthServer:AllowedRedirectHosts", exception.Message);
    }

    private static OAuthServerOptions ReadOptions(params string[] hosts)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(hosts.Select((host, index) => KeyValuePair.Create($"OAuthServer:AllowedRedirectHosts:{index}", (string?)host)))
            .Build();
        return OAuthServerOptions.ReadFromConfiguration(configuration);
    }
}
