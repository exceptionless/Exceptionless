using System.Configuration;
using System.Security.Claims;
using Exceptionless.Core;
using Exceptionless.Core.Authentication;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Mail;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Validation;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Api.Handlers;
using Exceptionless.Web.Api.Messages;
using Exceptionless.Web.Extensions;
using Exceptionless.Web.Models;
using Exceptionless.Web.Security;
using Foundatio.Caching;
using Foundatio.Mediator;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Api.Handlers;

public sealed class AuthHandlerTests : TestWithServices
{
    public AuthHandlerTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Handle_LinkExternalAccountOwnedByAnotherUser_RevokesPreviousOwnerSessions(bool cleanupFails, bool hasPreviousVersion)
    {
        // Arrange
        const string provider = "github";
        const string providerId = "123456789";
        string? previousVersion = hasPreviousVersion ? StringExtensions.GetNewToken() : null;
        string currentVersion = StringExtensions.GetNewToken();
        var displaced = GetService<UserData>().GenerateUser(id: TestConstants.UserId, emailAddress: TestConstants.UserEmail) with { AuthenticationVersion = previousVersion };
        displaced.AddOAuthAccount(provider, providerId, displaced.EmailAddress);
        displaced.AddOAuthAccount("google", "104567890123456789012", displaced.EmailAddress);
        var current = GetService<UserData>().GenerateUser(id: TestConstants.UserId2, emailAddress: TestConstants.UserEmail2) with { AuthenticationVersion = currentVersion };
        displaced.MarkEmailAddressVerified();
        current.MarkEmailAddressVerified();
        await GetService<MiniValidationValidator>().ValidateAndThrowAsync(displaced);
        await GetService<MiniValidationValidator>().ValidateAndThrowAsync(current);
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(IdentityUtils.UserAuthenticationType)) };
        context.Request.SetUser(current);
        var calls = new List<string>();
        string? persistedVersion = null;
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        users.Setup(repository => repository.GetUserByOAuthProviderAsync(provider, providerId)).ReturnsAsync(displaced);
        users.Setup(repository => repository.SaveAsync(displaced, It.IsAny<CommandOptionsDescriptor<User>>()))
            .Callback(() =>
            {
                persistedVersion = displaced.AuthenticationVersion;
                calls.Add("save-displaced");
            }).ReturnsAsync(displaced);
        users.Setup(repository => repository.SaveAsync(current, It.IsAny<CommandOptionsDescriptor<User>>()))
            .Callback(() => calls.Add("save-current")).ReturnsAsync(current);
        users.Setup(repository => repository.UpdateLinkedAccountDisplayAsync(current, provider, providerId, String.Empty, displaced.EmailAddress))
            .Callback(() => calls.Add("update-current-display")).Returns(Task.CompletedTask);
        var tokens = new Mock<ITokenRepository>(MockBehavior.Strict);
        tokens.Setup(repository => repository.RemoveAllByUserIdAsync(displaced.Id, null)).Returns(() =>
        {
            calls.Add("remove-tokens");
            return cleanupFails ? Task.FromException<long>(new IOException("Token store unavailable.")) : Task.FromResult(1L);
        });
        tokens.Setup(repository => repository.GetByTypeAndUserIdAsync(TokenType.Authentication, current.Id, null)).ReturnsAsync(FindResults<Token>.Empty);
        tokens.Setup(repository => repository.AddAsync(It.IsAny<Token>(), It.IsAny<CommandOptionsDescriptor<Token>>()))
            .ReturnsAsync((Token token, CommandOptionsDescriptor<Token> _) => token);
        var oauthTokens = new Mock<IOAuthTokenRepository>(MockBehavior.Strict);
        oauthTokens.Setup(repository => repository.RemoveAllByUserIdAsync(displaced.Id, null))
            .Returns(() =>
            {
                calls.Add("remove-oauth-tokens");
                return cleanupFails ? Task.FromException<long>(new IOException("OAuth token store unavailable.")) : Task.FromResult(1L);
            });
        var providerClient = new Mock<IOAuthProviderClient>(MockBehavior.Strict);
        providerClient.Setup(client => client.GetGitHubUserInfoAsync(It.IsAny<ExternalAuthInfo>(), "test-client", "test-secret"))
            .ReturnsAsync(new OAuth2.Models.UserInfo { ProviderName = provider, Id = providerId, Email = displaced.EmailAddress });
        var options = GetService<AppOptions>().AuthOptions;
        options.GitHubId = "test-client";
        options.GitHubSecret = "test-secret";
        var handler = CreateHandler(users.Object, tokens.Object, oauthTokens.Object, providerClient.Object);

        // Act
        var result = await handler.Handle(new GitHubLogin(new ExternalAuthInfo(), context));

        // Assert
        Assert.Equal(ResultStatus.Success, result.Status);
        Assert.False(String.IsNullOrEmpty(persistedVersion));
        Assert.False(String.Equals(previousVersion, persistedVersion, StringComparison.Ordinal));
        Assert.Equal(["save-displaced", "remove-tokens", "remove-oauth-tokens", "save-current", "update-current-display"], calls);
        Assert.DoesNotContain(displaced.OAuthAccounts, account => String.Equals(account.ProviderUserId, providerId, StringComparison.Ordinal));
        Assert.Contains(current.OAuthAccounts, account => String.Equals(account.ProviderUserId, providerId, StringComparison.Ordinal));
        Assert.Equal(currentVersion, current.AuthenticationVersion);
        users.VerifyAll();
        tokens.VerifyAll();
        oauthTokens.VerifyAll();
        providerClient.VerifyAll();
    }

    [Theory]
    [InlineData("github", "GitHub")]
    [InlineData("google", "Google")]
    [InlineData("microsoft", "Microsoft")]
    public async Task Handle_LinkExternalAccountThatIsAnotherUsersOnlyLogin_ReturnsConflictWithoutChanges(string provider, string displayName)
    {
        // Arrange
        const string providerId = "123456789";
        var owner = GetService<UserData>().GenerateUser(id: TestConstants.UserId, emailAddress: TestConstants.UserEmail) with { Password = null };
        owner.AddOAuthAccount(provider, providerId, owner.EmailAddress);
        var current = GetService<UserData>().GenerateUser(id: TestConstants.UserId2, emailAddress: TestConstants.UserEmail2);
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(IdentityUtils.UserAuthenticationType)) };
        context.Request.SetUser(current);
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        users.Setup(repository => repository.GetUserByOAuthProviderAsync(provider, providerId)).ReturnsAsync(owner);
        var tokens = new Mock<ITokenRepository>(MockBehavior.Strict);
        var oauthTokens = new Mock<IOAuthTokenRepository>(MockBehavior.Strict);
        var providerClient = new Mock<IOAuthProviderClient>(MockBehavior.Strict);
        SetupUserInfo(providerClient, provider, providerId, owner.EmailAddress);
        var handler = CreateHandler(users.Object, tokens.Object, oauthTokens.Object, providerClient.Object);

        // Act
        var result = await ExternalLoginAsync(handler, provider, context);

        // Assert
        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Contains($"This {displayName} account", result.Message);
        Assert.DoesNotContain(owner.EmailAddress, result.Message);
        Assert.Contains(owner.OAuthAccounts, account => String.Equals(account.ProviderUserId, providerId, StringComparison.Ordinal));
        Assert.DoesNotContain(current.OAuthAccounts, account => String.Equals(account.ProviderUserId, providerId, StringComparison.Ordinal));
        users.VerifyAll();
        users.VerifyNoOtherCalls();
        tokens.VerifyNoOtherCalls();
        oauthTokens.VerifyNoOtherCalls();
    }

    [Theory]
    [MemberData(nameof(LoginRepositoryExceptions))]
    public async Task Handle_LoginRepositoryException_ReturnsUnauthorizedResult(Exception exception)
    {
        // Arrange
        var userRepository = new Mock<IUserRepository>(MockBehavior.Strict);
        userRepository.Setup(repository => repository.GetByEmailAddressAsync("test@example.com"))
            .ThrowsAsync(exception);
        var handler = CreateHandler(userRepository.Object, GetService<ITokenRepository>(), GetService<IOAuthTokenRepository>(), GetService<IOAuthProviderClient>());
        var message = new LoginMessage(
            new Login { Email = "test@example.com", Password = TestConstants.UserPassword },
            new DefaultHttpContext());

        // Act
        var result = await handler.Handle(message);

        // Assert
        Assert.Equal(ResultStatus.Unauthorized, result.Status);
        Assert.Equal("Login failed.", result.Message);
        userRepository.Verify(repository => repository.GetByEmailAddressAsync("test@example.com"), Times.Once);
        userRepository.VerifyNoOtherCalls();
    }

    public static TheoryData<Exception> LoginRepositoryExceptions => new()
    {
        new Exception("Repository failed."),
        new OperationCanceledException("Repository operation was canceled.")
    };

    [Theory]
    [InlineData("facebook")]
    [InlineData("windowslive")]
    public async Task Handle_RemoveLastUsableExternalLogin_ReturnsBadRequest(string retiredProvider)
    {
        // Arrange
        var user = GetService<UserData>().GenerateUser(id: TestConstants.UserId, emailAddress: TestConstants.UserEmail);
        user.Password = null;
        user.AddOAuthAccount("google", "google-user", user.EmailAddress);
        user.AddOAuthAccount(retiredProvider, "retired-user", user.EmailAddress);
        var context = new DefaultHttpContext();
        context.Request.SetUser(user);
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        var tokens = new Mock<ITokenRepository>(MockBehavior.Strict);
        var oauthTokens = new Mock<IOAuthTokenRepository>(MockBehavior.Strict);
        var handler = CreateHandler(users.Object, tokens.Object, oauthTokens.Object, GetService<IOAuthProviderClient>());

        // Act
        var result = await handler.Handle(new RemoveExternalLogin("google", new ValueFromBody<string>("google-user"), context));

        // Assert
        Assert.Equal(ResultStatus.BadRequest, result.Status);
        Assert.Equal(2, user.OAuthAccounts.Count);
        users.VerifyNoOtherCalls();
        tokens.VerifyNoOtherCalls();
        oauthTokens.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_MicrosoftProviderFails_DoesNotAccessUserRepository()
    {
        // Arrange
        var userRepository = new Mock<IUserRepository>(MockBehavior.Strict);
        var oauthProvider = new Mock<IOAuthProviderClient>(MockBehavior.Strict);
        oauthProvider.Setup(provider => provider.GetMicrosoftUserInfoAsync(It.IsAny<ExternalAuthInfo>(), "microsoft-client-id", "microsoft-client-secret"))
            .ThrowsAsync(new InvalidOperationException("Microsoft provider failed."));
        var handler = CreateHandler(
            userRepository.Object,
            GetService<ITokenRepository>(),
            GetService<IOAuthTokenRepository>(),
            oauthProvider.Object);

        // Act
        var exception = await Record.ExceptionAsync(async () =>
        {
            _ = await handler.Handle(new MicrosoftLogin(
                new ExternalAuthInfo { ClientId = "microsoft-client-id", Code = "provider-failure", RedirectUri = "http://localhost" },
                new DefaultHttpContext()));
        });

        // Assert
        Assert.IsType<InvalidOperationException>(exception);
        userRepository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("github")]
    [InlineData("microsoft")]
    public async Task Handle_LinkExternalAccountAlreadyLinkedToCurrentUser_RemovesOnlyRetiredMicrosoftLink(string provider)
    {
        // Arrange
        const string providerId = "123456789";
        var userData = GetService<UserData>();
        var current = userData.GenerateUser(id: TestConstants.UserId, emailAddress: TestConstants.UserEmail);
        current.AddOAuthAccount(provider, providerId, current.EmailAddress);
        current.AddOAuthAccount("windowslive", "retired-user", current.EmailAddress);
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(IdentityUtils.UserAuthenticationType)) };
        context.Request.SetUser(current);
        bool isMicrosoft = String.Equals(provider, "microsoft", StringComparison.Ordinal);
        var users = new Mock<IUserRepository>();
        users.Setup(repository => repository.GetUserByOAuthProviderAsync(provider, providerId)).ReturnsAsync(current);
        users.Setup(repository => repository.SaveAsync(current, It.IsAny<CommandOptionsDescriptor<User>>())).ReturnsAsync(current);
        var tokens = CreateTokenRepository(current);
        var oauthTokens = new Mock<IOAuthTokenRepository>(MockBehavior.Strict);
        var providerClient = new Mock<IOAuthProviderClient>(MockBehavior.Strict);
        SetupUserInfo(providerClient, provider, providerId, current.EmailAddress);
        var handler = CreateHandler(users.Object, tokens.Object, oauthTokens.Object, providerClient.Object);

        // Act
        var result = await ExternalLoginAsync(handler, provider, context);

        // Assert
        Assert.Equal(ResultStatus.Success, result.Status);
        Assert.Single(current.OAuthAccounts, account => String.Equals(account.ProviderUserId, providerId, StringComparison.Ordinal));
        Assert.Equal(isMicrosoft ? 1 : 2, current.OAuthAccounts.Count);
        users.Verify(repository => repository.SaveAsync(current, It.IsAny<CommandOptionsDescriptor<User>>()), isMicrosoft ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData(null, "test-secret")]
    [InlineData("test-client", null)]
    public async Task Handle_ExternalLoginWithoutProviderConfiguration_Throws(string? clientId, string? clientSecret)
    {
        // Arrange
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        var tokens = new Mock<ITokenRepository>(MockBehavior.Strict);
        var oauthTokens = new Mock<IOAuthTokenRepository>(MockBehavior.Strict);
        var providerClient = new Mock<IOAuthProviderClient>(MockBehavior.Strict);
        var handler = CreateHandler(users.Object, tokens.Object, oauthTokens.Object, providerClient.Object);
        var appOptions = GetService<AppOptions>();
        appOptions.AuthOptions.GitHubId = clientId;
        appOptions.AuthOptions.GitHubSecret = clientSecret;

        // Act
        var exception = await Record.ExceptionAsync(async () => _ = await handler.Handle(new GitHubLogin(new ExternalAuthInfo(), new DefaultHttpContext())));

        // Assert
        Assert.IsType<ConfigurationErrorsException>(exception);
        providerClient.VerifyNoOtherCalls();
        users.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_ExternalLoginUserLookupFails_ThrowsWithoutCreatingToken()
    {
        // Arrange
        const string providerId = "123456789";
        var failure = new IOException("User store unavailable.");
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        users.Setup(repository => repository.GetUserByOAuthProviderAsync("github", providerId)).ThrowsAsync(failure);
        var tokens = new Mock<ITokenRepository>(MockBehavior.Strict);
        var oauthTokens = new Mock<IOAuthTokenRepository>(MockBehavior.Strict);
        var providerClient = new Mock<IOAuthProviderClient>(MockBehavior.Strict);
        SetupUserInfo(providerClient, "github", providerId, TestConstants.UserEmail);
        var handler = CreateHandler(users.Object, tokens.Object, oauthTokens.Object, providerClient.Object);

        // Act
        var exception = await Record.ExceptionAsync(async () => _ = await ExternalLoginAsync(handler, "github", new DefaultHttpContext()));

        // Assert
        Assert.Same(failure, exception);
        tokens.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("valid", true)]
    [InlineData("no-expiration", true)]
    [InlineData("disabled", false)]
    [InlineData("suspended", false)]
    [InlineData("expired", false)]
    [InlineData("previous-version", false)]
    public async Task Handle_ExternalLoginWithExistingToken_ReusesOnlyValidToken(string tokenState, bool isReused)
    {
        // Arrange
        const string providerId = "123456789";
        var userData = GetService<UserData>();
        var user = userData.GenerateUser(id: TestConstants.UserId, emailAddress: TestConstants.UserEmail) with { AuthenticationVersion = "current" };
        user.MarkEmailAddressVerified();
        user.AddOAuthAccount("github", providerId, user.EmailAddress);
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        var existing = new Token
        {
            Id = StringExtensions.GetNewToken(),
            UserId = user.Id,
            Type = TokenType.Authentication,
            AuthenticationVersion = tokenState is "previous-version" ? "previous" : user.AuthenticationVersion,
            IsDisabled = tokenState is "disabled",
            IsSuspended = tokenState is "suspended",
            ExpiresUtc = tokenState switch
            {
                "no-expiration" => null,
                "expired" => utcNow.AddMinutes(-1),
                _ => utcNow.AddDays(1)
            }
        };
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        users.Setup(repository => repository.GetUserByOAuthProviderAsync("github", providerId)).ReturnsAsync(user);
        var tokens = CreateTokenRepository(user, existing);
        var oauthTokens = new Mock<IOAuthTokenRepository>(MockBehavior.Strict);
        var providerClient = new Mock<IOAuthProviderClient>(MockBehavior.Strict);
        SetupUserInfo(providerClient, "github", providerId, user.EmailAddress);
        var handler = CreateHandler(users.Object, tokens.Object, oauthTokens.Object, providerClient.Object);

        // Act
        var result = await ExternalLoginAsync(handler, "github", new DefaultHttpContext());

        // Assert
        Assert.Equal(ResultStatus.Success, result.Status);
        Assert.False(String.IsNullOrEmpty(result.Value.Token));
        Assert.Equal(isReused, String.Equals(existing.Id, result.Value.Token, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(" ", "github-user")]
    [InlineData("github", null)]
    public async Task Handle_RemoveExternalLoginWithoutProviderDetails_ReturnsBadRequest(string providerName, string? providerUserId)
    {
        // Arrange
        var userData = GetService<UserData>();
        var user = userData.GenerateUser(id: TestConstants.UserId, emailAddress: TestConstants.UserEmail);
        user.AddOAuthAccount("github", "github-user", user.EmailAddress);
        var context = new DefaultHttpContext();
        context.Request.SetUser(user);
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        var tokens = new Mock<ITokenRepository>(MockBehavior.Strict);
        var oauthTokens = new Mock<IOAuthTokenRepository>(MockBehavior.Strict);
        var providerClient = new Mock<IOAuthProviderClient>(MockBehavior.Strict);
        var handler = CreateHandler(users.Object, tokens.Object, oauthTokens.Object, providerClient.Object);
        var body = providerUserId is null ? null : new ValueFromBody<string>(providerUserId);

        // Act
        var result = await handler.Handle(new RemoveExternalLogin(providerName, body!, context));

        // Assert
        Assert.Equal(ResultStatus.BadRequest, result.Status);
        Assert.Single(user.OAuthAccounts);
        users.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_RemoveExternalLoginSaveFails_ThrowsAndKeepsSessions()
    {
        // Arrange
        var userData = GetService<UserData>();
        var user = userData.GenerateUser(id: TestConstants.UserId, emailAddress: TestConstants.UserEmail) with { Password = "local-password-hash" };
        user.AddOAuthAccount("github", "github-user", user.EmailAddress);
        var context = new DefaultHttpContext();
        context.Request.SetUser(user);
        var failure = new IOException("User store unavailable.");
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        users.Setup(repository => repository.SaveAsync(user, It.IsAny<CommandOptionsDescriptor<User>>())).ThrowsAsync(failure);
        var tokens = new Mock<ITokenRepository>(MockBehavior.Strict);
        var oauthTokens = new Mock<IOAuthTokenRepository>(MockBehavior.Strict);
        var providerClient = new Mock<IOAuthProviderClient>(MockBehavior.Strict);
        var handler = CreateHandler(users.Object, tokens.Object, oauthTokens.Object, providerClient.Object);

        // Act
        var exception = await Record.ExceptionAsync(async () => _ = await handler.Handle(new RemoveExternalLogin("github", new ValueFromBody<string>("github-user"), context)));

        // Assert
        Assert.Same(failure, exception);
        tokens.VerifyNoOtherCalls();
        oauthTokens.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_LinkedAccountDisplayUpdateFails_ReturnsAuthenticationToken()
    {
        // Arrange
        const string code = "display-unavailable";
        string providerEmail = TestOAuthProviderClient.GetEmailAddress(code);
        var userData = GetService<UserData>();
        var oauthTokenRepository = GetService<IOAuthTokenRepository>();
        var oauthProvider = GetService<IOAuthProviderClient>();
        var user = userData.GenerateUser(id: TestConstants.UserId, emailAddress: TestConstants.UserEmail);
        user.AddOAuthAccount("microsoft", code, user.EmailAddress);
        user.MarkEmailAddressVerified();
        var failure = new IOException("Unable to save the linked account");
        var users = new Mock<IUserRepository>(MockBehavior.Strict);
        users.Setup(repository => repository.GetUserByOAuthProviderAsync("Microsoft", code)).ReturnsAsync(user);
        users.Setup(repository => repository.UpdateLinkedAccountDisplayAsync(user, "Microsoft", code, "Microsoft User", providerEmail))
            .ThrowsAsync(failure);
        var tokens = new Mock<ITokenRepository>(MockBehavior.Strict);
        tokens.Setup(repository => repository.GetByTypeAndUserIdAsync(TokenType.Authentication, user.Id, null)).ReturnsAsync(FindResults<Token>.Empty);
        tokens.Setup(repository => repository.AddAsync(It.IsAny<Token>(), It.IsAny<CommandOptionsDescriptor<Token>>()))
            .ReturnsAsync((Token token, CommandOptionsDescriptor<Token> _) => token);
        var handler = CreateHandler(users.Object, tokens.Object, oauthTokenRepository, oauthProvider);

        // Act
        var result = await handler.Handle(new MicrosoftLogin(new ExternalAuthInfo { Code = code }, new DefaultHttpContext()));

        // Assert
        Assert.Equal(ResultStatus.Success, result.Status);
        Assert.False(String.IsNullOrEmpty(result.Value.Token));
        users.VerifyAll();
        var warning = Assert.Single(Log.LogEntries, entry => entry.LogLevel is LogLevel.Warning);
        Assert.Same(failure, warning.Exception);
        Assert.Contains(failure.Message, warning.Message, StringComparison.Ordinal);
    }

    private static Mock<ITokenRepository> CreateTokenRepository(User user, params Token[] existingTokens)
    {
        var tokens = new Mock<ITokenRepository>(MockBehavior.Strict);
        tokens.Setup(repository => repository.GetByTypeAndUserIdAsync(TokenType.Authentication, user.Id, null))
            .ReturnsAsync(new FindResults<Token>(existingTokens.Select(token => new FindHit<Token>(token.Id, token, 0)), existingTokens.Length));
        tokens.Setup(repository => repository.AddAsync(It.IsAny<Token>(), It.IsAny<CommandOptionsDescriptor<Token>>()))
            .ReturnsAsync((Token token, CommandOptionsDescriptor<Token> _) => token);
        return tokens;
    }

    private void SetupUserInfo(Mock<IOAuthProviderClient> providerClient, string provider, string providerId, string emailAddress)
    {
        var userInfo = new OAuth2.Models.UserInfo { ProviderName = provider, Id = providerId, Email = emailAddress };
        providerClient.Setup(client => client.GetGitHubUserInfoAsync(It.IsAny<ExternalAuthInfo>(), "test-client", "test-secret")).ReturnsAsync(userInfo);
        providerClient.Setup(client => client.GetGoogleUserInfoAsync(It.IsAny<ExternalAuthInfo>(), "test-client", "test-secret")).ReturnsAsync(userInfo);
        providerClient.Setup(client => client.GetMicrosoftUserInfoAsync(It.IsAny<ExternalAuthInfo>(), "microsoft-client-id", "microsoft-client-secret")).ReturnsAsync(userInfo);

        var appOptions = GetService<AppOptions>();
        appOptions.AuthOptions.GitHubId = appOptions.AuthOptions.GoogleId = "test-client";
        appOptions.AuthOptions.GitHubSecret = appOptions.AuthOptions.GoogleSecret = "test-secret";
    }

    private static Task<Result<TokenResult>> ExternalLoginAsync(AuthHandler handler, string provider, HttpContext context)
    {
        var authInfo = new ExternalAuthInfo();
        return provider switch
        {
            "github" => handler.Handle(new GitHubLogin(authInfo, context)),
            "google" => handler.Handle(new GoogleLogin(authInfo, context)),
            "microsoft" => handler.Handle(new MicrosoftLogin(authInfo, context)),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
        };
    }

    private AuthHandler CreateHandler(IUserRepository userRepository, ITokenRepository tokenRepository, IOAuthTokenRepository oauthTokenRepository, IOAuthProviderClient oauthProvider)
    {
        var appOptions = GetService<AppOptions>();
        appOptions.AuthOptions.MicrosoftId = "microsoft-client-id";
        appOptions.AuthOptions.MicrosoftSecret = "microsoft-client-secret";

        return new AuthHandler(
            appOptions.AuthOptions,
            appOptions.IntercomOptions,
            GetService<IOrganizationRepository>(),
            userRepository,
            tokenRepository,
            oauthTokenRepository,
            oauthProvider,
            GetService<ICacheClient>(),
            GetService<AuthService>(),
            GetService<IMailer>(),
            GetService<IDomainLoginProvider>(),
            TimeProvider,
            Log.CreateLogger<AuthHandler>());
    }
}
