using Exceptionless.Core.Authorization;
using Exceptionless.Core.Configuration;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Mail;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Mail;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Models;
using FluentRest;
using Foundatio.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ProblemDetails = Microsoft.AspNetCore.Mvc.ProblemDetails;

namespace Exceptionless.Tests.Api.Endpoints;

public sealed class MicrosoftAuthEndpointTests : IntegrationTestsBase
{
    private readonly AuthOptions _authOptions;
    private readonly bool _originalEnableAccountCreation;
    private readonly string? _originalMicrosoftId;
    private readonly string? _originalMicrosoftSecret;
    private readonly string? _originalGitHubId;
    private readonly string? _originalGitHubSecret;
    private readonly string? _originalGoogleId;
    private readonly string? _originalGoogleSecret;
    private readonly IUserRepository _userRepository;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly CountingMailer _mailer;

    public MicrosoftAuthEndpointTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _authOptions = GetService<AuthOptions>();
        _originalEnableAccountCreation = _authOptions.EnableAccountCreation;
        _originalMicrosoftId = _authOptions.MicrosoftId;
        _originalMicrosoftSecret = _authOptions.MicrosoftSecret;
        _originalGitHubId = _authOptions.GitHubId;
        _originalGitHubSecret = _authOptions.GitHubSecret;
        _originalGoogleId = _authOptions.GoogleId;
        _originalGoogleSecret = _authOptions.GoogleSecret;
        _userRepository = GetService<IUserRepository>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _mailer = GetService<CountingMailer>();
    }

    protected override void RegisterServices(IServiceCollection services)
    {
        base.RegisterServices(services);
        services.AddSingleton<CountingMailer>();
        services.ReplaceSingleton<IMailer>(provider => provider.GetRequiredService<CountingMailer>());
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        _authOptions.EnableAccountCreation = true;
        _authOptions.MicrosoftId = TestOAuthProviderClient.MicrosoftClientId;
        _authOptions.MicrosoftSecret = "microsoft-client-secret";
        _authOptions.GitHubId = "github-client-id";
        _authOptions.GitHubSecret = "github-client-secret";
        _authOptions.GoogleId = "google-client-id";
        _authOptions.GoogleSecret = "google-client-secret";
        await GetService<SampleDataService>().CreateDataAsync();
        _mailer.Reset();
    }

    [Fact]
    public async Task MicrosoftAsync_AuthenticatedLinkWithDifferentEmail_ReplacesLegacyIdentity()
    {
        // Arrange
        const string code = "authenticated-microsoft-user";
        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(user);
        user.MarkEmailAddressVerified();
        user.AddOAuthAccount("WindowsLive", "legacy-user", user.EmailAddress);
        await _userRepository.SaveAsync(user, o => o.ImmediateConsistency().Cache());

        // Act
        var result = await SendMicrosoftLoginAsync(code, isAuthenticated: true);

        // Assert
        Assert.NotNull(result);
        Assert.False(String.IsNullOrEmpty(result.Token));
        var updatedUser = await _userRepository.GetByIdAsync(user.Id);
        Assert.NotNull(updatedUser);
        Assert.Equal(SampleDataService.TEST_ORG_USER_EMAIL, updatedUser.EmailAddress);
        Assert.True(updatedUser.IsEmailAddressVerified);
        var account = Assert.Single(updatedUser.OAuthAccounts);
        Assert.Equal("microsoft", account.Provider);
        Assert.Equal(code, account.ProviderUserId);
        Assert.Equal(TestOAuthProviderClient.GetEmailAddress(code), account.Username);
        Assert.Empty(_mailer.UserEmailVerifyCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MicrosoftAsync_ExistingModernIdentity_PreservesEmailVerification(bool isEmailVerified)
    {
        // Arrange
        const string code = "existing-microsoft-user";
        var user = CreateUser("existing-microsoft-owner@exceptionless.test");
        if (!isEmailVerified)
            user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);
        string? verificationToken = user.VerifyEmailAddressToken;
        var verificationExpiration = user.VerifyEmailAddressTokenExpiration;
        user.AddOAuthAccount("WindowsLive", "legacy-user", user.EmailAddress);
        user.AddOAuthAccount("Microsoft", code, user.EmailAddress);
        await _userRepository.AddAsync(user, o => o.ImmediateConsistency());

        // Act
        var result = await SendMicrosoftLoginAsync(code);

        // Assert
        Assert.NotNull(result);
        var token = await GetService<ITokenRepository>().GetByIdAsync(result.Token);
        Assert.NotNull(token);
        Assert.Equal(user.Id, token.UserId);
        var updatedUser = await _userRepository.GetByIdAsync(user.Id);
        Assert.NotNull(updatedUser);
        Assert.Equal(user.EmailAddress, updatedUser.EmailAddress);
        var account = Assert.Single(updatedUser.OAuthAccounts);
        Assert.Equal("microsoft", account.Provider);
        Assert.Equal(code, account.ProviderUserId);
        Assert.Equal(isEmailVerified, updatedUser.IsEmailAddressVerified);
        Assert.Equal(verificationToken, updatedUser.VerifyEmailAddressToken);
        Assert.Equal(verificationExpiration, updatedUser.VerifyEmailAddressTokenExpiration);
        Assert.Empty(_mailer.UserEmailVerifyCalls);
    }

    [Fact]
    public async Task MicrosoftAsync_ExactEmailMatch_RequiresAuthenticatedLink()
    {
        // Arrange
        const string code = "matching-email-user";
        var user = CreateUser(TestOAuthProviderClient.GetEmailAddress(code));
        user.AddOAuthAccount("WindowsLive", "legacy-user", user.EmailAddress);
        await _userRepository.AddAsync(user, o => o.ImmediateConsistency());

        // Act
        var problem = await SendRequestAsAsync<ProblemDetails>(request => request
            .Post()
            .AppendPaths("auth", "microsoft")
            .Content(new ExternalAuthInfo { ClientId = TestOAuthProviderClient.MicrosoftClientId, Code = code, RedirectUri = "http://localhost" })
            .StatusCodeShouldBeForbidden());

        // Assert
        var updatedUser = await _userRepository.GetByEmailAddressAsync(user.EmailAddress);
        Assert.NotNull(updatedUser);
        Assert.Equal(user.Id, updatedUser.Id);
        var account = Assert.Single(updatedUser.OAuthAccounts);
        Assert.Equal("windowslive", account.Provider);
        Assert.Equal("legacy-user", account.ProviderUserId);
        Assert.NotNull(problem);
        Assert.Equal("Sign in to your existing account first, then link Microsoft from your account settings.", problem.Title);
        Assert.Empty(_mailer.UserEmailVerifyCalls);
    }

    [Fact]
    public async Task MicrosoftAsync_UnmatchedEmail_CreatesUnverifiedUserAndSendsOneVerification()
    {
        // Arrange
        const string code = "new-microsoft-user";
        string emailAddress = TestOAuthProviderClient.GetEmailAddress(code);

        // Act
        var signup = await SendMicrosoftLoginAsync(code);
        await RefreshDataAsync();
        var login = await SendMicrosoftLoginAsync(code);

        // Assert
        Assert.NotNull(signup);
        Assert.False(String.IsNullOrEmpty(signup.Token));
        Assert.NotNull(login);
        Assert.False(String.IsNullOrEmpty(login.Token));
        var microsoftUser = await _userRepository.GetByEmailAddressAsync(emailAddress);
        Assert.NotNull(microsoftUser);
        var token = await GetService<ITokenRepository>().GetByIdAsync(signup.Token);
        Assert.NotNull(token);
        Assert.Equal(microsoftUser.Id, token.UserId);
        Assert.False(microsoftUser.IsEmailAddressVerified);
        Assert.NotNull(microsoftUser.VerifyEmailAddressToken);
        Assert.True(microsoftUser.HasValidVerifyEmailAddressTokenExpiration(TimeProvider));
        var account = Assert.Single(microsoftUser.OAuthAccounts);
        Assert.Equal("microsoft", account.Provider);
        Assert.Equal(code, account.ProviderUserId);
        Assert.Single(_mailer.UserEmailVerifyCalls);
    }

    [Fact]
    public async Task MicrosoftAsync_MatchingInvitation_CreatesUserAndJoinsOrganization()
    {
        // Arrange
        const string code = "invited-microsoft-user";
        _authOptions.EnableAccountCreation = false;
        string emailAddress = TestOAuthProviderClient.GetEmailAddress(code);
        var organization = (await _organizationRepository.GetAllAsync()).Documents.First();
        var invite = new Invite {
            Token = StringExtensions.GetNewToken(),
            EmailAddress = emailAddress,
            DateAdded = TimeProvider.GetUtcNow().UtcDateTime
        };
        organization.Invites.Add(invite);
        await _organizationRepository.SaveAsync(organization, options => options.ImmediateConsistency());

        // Act
        var result = await SendMicrosoftLoginAsync(code, inviteToken: invite.Token);

        // Assert
        Assert.NotNull(result);
        Assert.False(String.IsNullOrEmpty(result.Token));
        var user = await _userRepository.GetByEmailAddressAsync(emailAddress);
        Assert.NotNull(user);
        Assert.True(user.IsEmailAddressVerified);
        Assert.Contains(organization.Id, user.OrganizationIds);
        var updatedOrganization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(updatedOrganization);
        Assert.DoesNotContain(updatedOrganization.Invites, existing => existing.Token == invite.Token);
        Assert.Null(user.VerifyEmailAddressToken);
        Assert.Empty(_mailer.UserEmailVerifyCalls);
    }

    [Fact]
    public async Task MicrosoftAsync_UnverifiedAuthenticatedUser_CanLinkIdentity()
    {
        // Arrange
        var user = await _userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(user);
        user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);
        string? verificationToken = user.VerifyEmailAddressToken;
        user.AddOAuthAccount("WindowsLive", "legacy-user", user.EmailAddress);
        await _userRepository.SaveAsync(user, o => o.ImmediateConsistency().Cache());

        // Act
        var result = await SendMicrosoftLoginAsync("unverified-link", isAuthenticated: true);

        // Assert
        Assert.NotNull(result);
        Assert.False(String.IsNullOrEmpty(result.Token));
        var unchangedUser = await _userRepository.GetByIdAsync(user.Id);
        Assert.NotNull(unchangedUser);
        Assert.False(unchangedUser.IsEmailAddressVerified);
        Assert.Equal(verificationToken, unchangedUser.VerifyEmailAddressToken);
        Assert.Contains(unchangedUser.OAuthAccounts, account => account.Provider == "microsoft" && account.ProviderUserId == "unverified-link");
        Assert.Empty(_mailer.UserEmailVerifyCalls);
    }

    [Theory]
    [InlineData("github")]
    [InlineData("google")]
    public async Task TrustedProviderLogin_ExactEmailMatch_LinksAndVerifiesExistingUser(string provider)
    {
        // Arrange
        string code = $"trusted-{provider}-match";
        var user = CreateUser(TestOAuthProviderClient.GetEmailAddress(code));
        user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);
        await _userRepository.AddAsync(user, o => o.ImmediateConsistency());

        // Act
        var result = await SendExternalLoginAsync(provider, code);

        // Assert
        Assert.NotNull(result);
        var updatedUser = await _userRepository.GetByIdAsync(user.Id);
        Assert.NotNull(updatedUser);
        Assert.True(updatedUser.IsEmailAddressVerified);
        var account = Assert.Single(updatedUser.OAuthAccounts);
        Assert.Equal(provider, account.Provider);
        Assert.Empty(_mailer.UserEmailVerifyCalls);
    }

    [Theory]
    [InlineData("github")]
    [InlineData("google")]
    public async Task TrustedProviderLogin_UnmatchedEmail_CreatesVerifiedUser(string provider)
    {
        // Arrange
        string code = $"trusted-{provider}-new";

        // Act
        var result = await SendExternalLoginAsync(provider, code);

        // Assert
        Assert.NotNull(result);
        var user = await _userRepository.GetByEmailAddressAsync(TestOAuthProviderClient.GetEmailAddress(code));
        Assert.NotNull(user);
        Assert.True(user.IsEmailAddressVerified);
        Assert.Empty(_mailer.UserEmailVerifyCalls);
    }

    [Theory]
    [InlineData("github")]
    [InlineData("google")]
    public async Task TrustedProviderLogin_AccountCreatedWithMicrosoft_RemovesUnverifiedMicrosoftLogin(string provider)
    {
        // Arrange
        const string code = "squatted-microsoft-user";
        var squatterLogin = await SendMicrosoftLoginAsync(code);
        Assert.NotNull(squatterLogin);
        await RefreshDataAsync();

        // Act
        var ownerLogin = await SendExternalLoginAsync(provider, code);

        // Assert
        Assert.NotNull(ownerLogin);
        var user = await _userRepository.GetByEmailAddressAsync(TestOAuthProviderClient.GetEmailAddress(code));
        Assert.NotNull(user);
        Assert.True(user.IsEmailAddressVerified);
        var account = Assert.Single(user.OAuthAccounts);
        Assert.Equal(provider, account.Provider);
        var tokenRepository = GetService<ITokenRepository>();
        Assert.Null(await tokenRepository.GetByIdAsync(squatterLogin.Token));
        Assert.NotNull(await tokenRepository.GetByIdAsync(ownerLogin.Token));

        // Act
        var squatterRetry = await SendRequestAsAsync<ProblemDetails>(request => request
            .Post()
            .AppendPaths("auth", "microsoft")
            .Content(new ExternalAuthInfo { ClientId = TestOAuthProviderClient.MicrosoftClientId, Code = code, RedirectUri = "http://localhost" })
            .StatusCodeShouldBeForbidden());

        // Assert
        Assert.NotNull(squatterRetry);
    }

    [Fact]
    public async Task MicrosoftAsync_IdMatchesAnotherProvidersAccount_DoesNotSignIntoThatUser()
    {
        // Arrange
        const string sharedId = "shared-provider-id";
        var user = CreateUser("multi-provider-owner@exceptionless.test");
        user.AddOAuthAccount("Google", sharedId, user.EmailAddress);
        user.AddOAuthAccount("Microsoft", "owner-microsoft-id", user.EmailAddress);
        await _userRepository.AddAsync(user, o => o.ImmediateConsistency());

        // Act
        var result = await SendMicrosoftLoginAsync(sharedId);

        // Assert
        Assert.NotNull(result);
        var token = await GetService<ITokenRepository>().GetByIdAsync(result.Token);
        Assert.NotNull(token);
        Assert.NotEqual(user.Id, token.UserId);
        var unchangedUser = await _userRepository.GetByIdAsync(user.Id);
        Assert.NotNull(unchangedUser);
        Assert.Equal(2, unchangedUser.OAuthAccounts.Count);
    }

    [Theory]
    [InlineData("linked-google-same-email", true)]
    [InlineData("linked-google-other-email", false)]
    public async Task GoogleAsync_LinkedIdentity_VerifiesOnlyTheAddressItProves(string code, bool isSameEmail)
    {
        // Arrange
        string accountEmail = isSameEmail ? TestOAuthProviderClient.GetEmailAddress(code) : "local-only-address@exceptionless.test";
        var user = CreateUser(accountEmail);
        user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);
        user.AddOAuthAccount("Google", code, TestOAuthProviderClient.GetEmailAddress(code));
        user.AddOAuthAccount("Microsoft", "unverified-microsoft-id", accountEmail);
        await _userRepository.AddAsync(user, o => o.ImmediateConsistency());

        // Act
        var result = await SendExternalLoginAsync("google", code);

        // Assert
        Assert.NotNull(result);
        var updatedUser = await _userRepository.GetByIdAsync(user.Id);
        Assert.NotNull(updatedUser);
        Assert.Equal(isSameEmail, updatedUser.IsEmailAddressVerified);
        Assert.Equal(!isSameEmail, updatedUser.OAuthAccounts.Any(account => account.Provider == "microsoft"));
    }

    [Fact]
    public async Task TrustedProviderLink_WhileSignedInToMicrosoftAccount_KeepsMicrosoftLogin()
    {
        // Arrange
        const string code = "linking-microsoft-user";
        var microsoftLogin = await SendMicrosoftLoginAsync(code);
        Assert.NotNull(microsoftLogin);
        await RefreshDataAsync();

        // Act
        var linkResult = await SendExternalLoginAsync("google", "linked-google-identity", microsoftLogin.Token);

        // Assert
        Assert.NotNull(linkResult);
        var user = await _userRepository.GetByEmailAddressAsync(TestOAuthProviderClient.GetEmailAddress(code));
        Assert.NotNull(user);
        Assert.Contains(user.OAuthAccounts, account => account.Provider == "microsoft" && account.ProviderUserId == code);
        Assert.Contains(user.OAuthAccounts, account => account.Provider == "google" && account.ProviderUserId == "linked-google-identity");
    }

    [Fact]
    public async Task GoogleLogin_AfterEmailChange_PreservesEstablishedMicrosoftLink()
    {
        // Arrange
        const string code = "changed-email-owner";
        var user = CreateUser("old-address@exceptionless.test");
        user.AddOAuthAccount("Microsoft", "established-microsoft-id", user.EmailAddress);
        user.EmailAddress = TestOAuthProviderClient.GetEmailAddress(code);
        user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);
        await _userRepository.AddAsync(user, o => o.ImmediateConsistency());

        // Act
        var result = await SendExternalLoginAsync("google", code);

        // Assert
        Assert.NotNull(result);
        var updatedUser = await _userRepository.GetByIdAsync(user.Id);
        Assert.NotNull(updatedUser);
        Assert.True(updatedUser.IsEmailAddressVerified);
        Assert.Contains(updatedUser.OAuthAccounts, account =>
            account.Provider == "microsoft" && account.ProviderUserId == "established-microsoft-id");
    }

    [Fact]
    public async Task ResetPassword_AccountCreatedWithMicrosoft_RemovesUnverifiedMicrosoftLogin()
    {
        // Arrange
        const string code = "reset-squatted-microsoft-user";
        var squatterLogin = await SendMicrosoftLoginAsync(code);
        Assert.NotNull(squatterLogin);
        var user = await _userRepository.GetByEmailAddressAsync(TestOAuthProviderClient.GetEmailAddress(code));
        Assert.NotNull(user);
        user.CreatePasswordResetToken(TimeProvider);
        string? passwordResetToken = user.PasswordResetToken;
        Assert.NotNull(passwordResetToken);
        await _userRepository.SaveAsync(user, o => o.ImmediateConsistency().Cache());

        // Act
        await SendRequestAsync(request => request
            .Post()
            .AppendPath("auth/reset-password")
            .Content(new ResetPasswordModel { PasswordResetToken = passwordResetToken, Password = "Owner-P@ssword1" })
            .StatusCodeShouldBeOk());

        // Assert
        var updatedUser = await _userRepository.GetByIdAsync(user.Id);
        Assert.NotNull(updatedUser);
        Assert.True(updatedUser.IsEmailAddressVerified);
        Assert.Empty(updatedUser.OAuthAccounts);
        Assert.Null(await GetService<ITokenRepository>().GetByIdAsync(squatterLogin.Token));
    }

    private static User CreateUser(string emailAddress)
    {
        var user = new User
        {
            EmailAddress = emailAddress,
            FullName = "Microsoft User",
            Roles = new HashSet<string> { AuthorizationRoles.Client, AuthorizationRoles.User }
        };
        user.MarkEmailAddressVerified();
        return user;
    }

    private Task<TokenResult?> SendExternalLoginAsync(string provider, string code, string? bearerToken = null)
    {
        return SendRequestAsAsync<TokenResult>(request =>
        {
            request
                .Post()
                .AppendPaths("auth", provider)
                .Content(new ExternalAuthInfo
                {
                    ClientId = $"{provider}-client-id",
                    Code = code,
                    RedirectUri = "http://localhost/callback"
                })
                .StatusCodeShouldBeOk();

            if (bearerToken is not null)
                request.BearerToken(bearerToken);
        });
    }

    private Task<TokenResult?> SendMicrosoftLoginAsync(string code, bool isAuthenticated = false, string? inviteToken = null)
    {
        return SendRequestAsAsync<TokenResult>(request =>
        {
            request
                .Post()
                .AppendPaths("auth", "microsoft")
                .Content(new ExternalAuthInfo
                {
                    ClientId = TestOAuthProviderClient.MicrosoftClientId,
                    Code = code,
                    InviteToken = inviteToken,
                    RedirectUri = "http://localhost/callback"
                })
                .StatusCodeShouldBeOk();

            if (isAuthenticated)
                request.AsTestOrganizationUser();
        });
    }

    public override ValueTask DisposeAsync()
    {
        _authOptions.EnableAccountCreation = _originalEnableAccountCreation;
        _authOptions.MicrosoftId = _originalMicrosoftId;
        _authOptions.MicrosoftSecret = _originalMicrosoftSecret;
        _authOptions.GitHubId = _originalGitHubId;
        _authOptions.GitHubSecret = _originalGitHubSecret;
        _authOptions.GoogleId = _originalGoogleId;
        _authOptions.GoogleSecret = _originalGoogleSecret;
        return base.DisposeAsync();
    }
}
