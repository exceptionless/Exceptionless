using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Exceptionless.Core;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Mail;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.Formatting;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Utility;
using Exceptionless.EmailTemplates;
using Exceptionless.EmailTemplates.Models;
using Exceptionless.Tests.Utility;
using Foundatio.Queues;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Mail;

public sealed class MailerTests : TestWithServices
{
    private static readonly HashSet<string> _expectedExternalHosts = new(StringComparer.OrdinalIgnoreCase) {
        "exceptionless.com",
        "github.com",
        "www.facebook.com",
        "twitter.com"
    };

    private readonly IMailer _mailer;
    private readonly AppOptions _options;
    private readonly BillingManager _billingManager;
    private readonly BillingPlans _plans;
    private readonly OrganizationData _organizationData;
    private readonly ProjectData _projectData;
    private readonly StackData _stackData;
    private readonly EventData _eventData;
    private readonly UserData _userData;

    public MailerTests(ITestOutputHelper output) : base(output)
    {
        _organizationData = GetService<OrganizationData>();
        _projectData = GetService<ProjectData>();
        _stackData = GetService<StackData>();
        _eventData = GetService<EventData>();
        _userData = GetService<UserData>();
        _mailer = GetService<IMailer>();
        _options = GetService<AppOptions>();
        _billingManager = GetService<BillingManager>();
        _plans = GetService<BillingPlans>();

        if (_mailer is NullMailer)
            _mailer = new Mailer(GetService<IQueue<MailMessage>>(), GetService<IEmailTemplateRenderer>(), GetService<FormattingPluginManager>(), GetService<ITextSerializer>(), _options, TimeProvider, Log.CreateLogger<Mailer>());
    }

    [Fact]
    public void Constructor_WithSecureSmtpUri_ParsesComponents()
    {
        // Arrange
        const string value = "smtps://test%40test.com:testpass@smtp.test.com:587";

        // Act
        var uri = new SmtpUri(value);

        // Assert
        Assert.NotNull(uri);
        Assert.True(uri.IsSecure);
        Assert.Equal("smtp.test.com", uri.Host);
        Assert.Equal(587, uri.Port);
        Assert.Equal("test@test.com", uri.User);
        Assert.Equal("testpass", uri.Password);
    }

    [Theory]
    [InlineData("smtp://smtp.test.com", 25, false)]
    [InlineData("smtps://smtp.test.com", 465, true)]
    [InlineData("smtps://smtp.test.com:587", 587, true)]
    public void Constructor_WithOrWithoutPort_UsesSchemeDefaultPort(string value, int expectedPort, bool expectedSecure)
    {
        // Arrange & Act
        var uri = new SmtpUri(value);

        // Assert
        Assert.Equal(expectedPort, uri.Port);
        Assert.Equal(expectedSecure, uri.IsSecure);
    }

    [Theory]
    [InlineData("http://localhost:9001", "http://localhost:9001/organization/organization-1/billing")]
    [InlineData("http://localhost:9001/#!", "http://localhost:9001/organization/organization-1/billing")]
    public void OrganizationBilling_BaseUrlVariant_MatchesExistingTemplate(string baseUrl, string expected)
    {
        // Arrange
        var appUrls = new AppUrlBuilder(baseUrl);

        // Act
        string url = appUrls.OrganizationBilling("organization-1");

        // Assert
        Assert.Equal(expected, url);
    }

    [Theory]
    [InlineData("http://localhost:9001", "http://localhost:9001/account/notifications?project=project-1")]
    [InlineData("http://localhost:9001/#!", "http://localhost:9001/account/notifications?project=project-1")]
    public void ProjectNotifications_BaseUrlVariant_UsesSvelteRoute(string baseUrl, string expected)
    {
        // Arrange
        var appUrls = new AppUrlBuilder(baseUrl);

        // Act
        string url = appUrls.ProjectNotifications("project-1");

        // Assert
        Assert.Equal(expected, url);
    }

    [Fact]
    public void AppUrlBuilder_ProductionBaseUrl_UsesRootSvelteRoutes()
    {
        // Arrange
        const string baseUrl = "https://be.exceptionless.io";
        var appUrls = new AppUrlBuilder(baseUrl);

        // Act
        (string Path, string Url)[] routes =
        [
            ("", appUrls.Home()),
            ("event/event-1", appUrls.Event("event-1")),
            ("stack/stack-1", appUrls.Stack("stack-1")),
            ("stack/stack-1/mark-fixed", appUrls.MarkStackFixed("stack-1")),
            ("stack/stack-1/ignored", appUrls.IgnoreStack("stack-1")),
            ("stack/stack-1/discarded", appUrls.DiscardStack("stack-1")),
            ("account/notifications?project=project-1", appUrls.ProjectNotifications("project-1")),
            ("organization/organization-1/dashboard", appUrls.OrganizationDashboard("organization-1")),
            ("signup?token=token-1", appUrls.Signup("token-1")),
            ("organization/organization-1/upgrade", appUrls.OrganizationUpgrade("organization-1")),
            ("organization/organization-1/dashboard?view=stacks", appUrls.OrganizationFrequent("organization-1")),
            ("organization/organization-1/usage", appUrls.OrganizationManage("organization-1")),
            ("organization/organization-1/billing", appUrls.OrganizationBilling("organization-1")),
            ("project/project-1/dashboard?type=error", appUrls.ProjectTimeline("project-1")),
            ("project/project-1/configure", appUrls.ProjectConfigure("project-1")),
            ("project/project-1/dashboard?type=error&view=stacks", appUrls.ProjectMostFrequent("project-1")),
            ("project/project-1/dashboard?type=error&view=stacks", appUrls.ProjectNewest("project-1")),
            ("account/notifications", appUrls.AccountNotifications()),
            ("account/verify?token=token-1", appUrls.VerifyEmail("token-1")),
            ("reset-password/token-1", appUrls.PasswordReset("token-1")),
            ("reset-password/token-1?cancel=true", appUrls.PasswordReset("token-1", cancel: true))
        ];

        // Assert
        Assert.All(routes, route => Assert.Equal($"{baseUrl}/{route.Path}", route.Url));
    }

    [Fact]
    public async Task SendContactRequestAsync_WithCompleteRequest_RendersAllFields()
    {
        // Arrange
        const string message = "First line\nSecond line";

        // Act
        bool queued = await _mailer.SendContactRequestAsync(
            "Test User",
            "test@example.com",
            "Example Company",
            "Need help",
            message,
            "127.0.0.1",
            "Test Browser",
            "contact-referrer");
        string body = await RunMailJobAsync(requireUrls: false);

        // Assert
        Assert.True(queued);
        Assert.Contains("Test User", body, StringComparison.Ordinal);
        Assert.Contains("Example Company", body, StringComparison.Ordinal);
        Assert.Contains("First line", body, StringComparison.Ordinal);
        Assert.Contains("Second line", body, StringComparison.Ordinal);
        Assert.Contains("127.0.0.1", body, StringComparison.Ordinal);
        Assert.Contains("Test Browser", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendContactRequestAsync_WithHtmlInput_EncodesBody()
    {
        // Arrange
        const string name = "<script>alert('name')</script>";
        const string message = "<img src=x onerror=alert(1)>";

        // Act
        bool queued = await _mailer.SendContactRequestAsync(
            name,
            "sender@example.com",
            "Example & Sons",
            "Need help",
            message,
            "127.0.0.1",
            "Test Agent",
            "https://example.com");
        string body = await RunMailJobAsync(requireUrls: false);

        // Assert
        Assert.True(queued);
        Assert.Contains("&lt;script&gt;", body, StringComparison.Ordinal);
        Assert.Contains("&lt;img", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert('name')</script>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<img src=x onerror=alert(1)>", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenderAsync_WithConcurrentTemplates_RendersEachModel()
    {
        // Arrange
        var renderer = GetService<IEmailTemplateRenderer>();

        // Act
        var renderTasks = Enumerable.Range(0, 16).Select(index => renderer.RenderAsync(
            new UserEmailVerifyEmail(
                $"Verify account {index}",
                $"User {index}",
                false,
                "https://example.com/",
                new EmailAction("Confirm Email Address", $"https://example.com/verify/{index}"))));

        string[] bodies = await Task.WhenAll(renderTasks);

        // Assert
        Assert.Equal(16, bodies.Length);
        for (int index = 0; index < bodies.Length; index++)
        {
            Assert.Contains($"Hello User {index}", bodies[index], StringComparison.Ordinal);
            Assert.Contains($"https://example.com/verify/{index}", bodies[index], StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithSimpleError_RendersEventNotice()
    {
        // Arrange
        var exception = GetException();
        var ev = new PersistentEvent
        {
            Type = Event.KnownTypes.Error,
            Data = new Core.Models.DataDictionary {
                    {
                        Event.KnownDataKeys.SimpleError, new SimpleError {
                            Message = exception.Message,
                            Type = exception.GetType().FullName,
                            StackTrace = exception.StackTrace
                        }
                    }
                }
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        Assert.Contains(exception.Message, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithHostileEnvironment_EncodesItInTheBody()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Type = Event.KnownTypes.Error,
            Environment = "<!channel> <b>login</b>",
            Data = new Core.Models.DataDictionary {
                    { Event.KnownDataKeys.SimpleError, new SimpleError { Message = "Boom" } }
                }
        };

        ev.Id = TestConstants.EventId;
        ev.OrganizationId = TestConstants.OrganizationId;
        ev.ProjectId = TestConstants.ProjectId;
        ev.StackId = TestConstants.StackId;
        var project = _projectData.GenerateSampleProject();
        project.Name = "<script>alert(1)</script>";

        // Act
        await _mailer.SendEventNoticeAsync(_userData.GenerateSampleUser(), ev, project, true, false, 1);
        string body = await RunMailJobAsync();

        // Assert
        Assert.DoesNotContain("<b>login</b>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<!channel>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)</script>", body, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithStructuredError_RendersEventNotice()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Type = Event.KnownTypes.Error,
            Data = new Core.Models.DataDictionary {
                    {
                        Event.KnownDataKeys.Error, _eventData.GenerateError()
                    }
                }
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        Assert.Contains("Generated exception message.", body, StringComparison.Ordinal);
    }


    [Fact]
    public async Task SendEventNoticeAsync_WithDetailedError_RendersEventNotice()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Type = Event.KnownTypes.Error,
            Geo = "44.5241,-87.9056",
            ReferenceId = "ex_blake_dreams_of_cookies",
            Tags = new TagSet(new[] { "Out", "Of", "Cookies", "Critical" }),
            Count = 2,
            Value = 500,
            Data = new Core.Models.DataDictionary {
                    { Event.KnownDataKeys.Error, _eventData.GenerateError() },
                    { Event.KnownDataKeys.Version, "1.2.3" },
                    { Event.KnownDataKeys.UserInfo, new UserInfo("niemyjski", "Blake Niemyjski")  },
                    { Event.KnownDataKeys.UserDescription, new UserDescription("noreply@exceptionless.io", "Blake ate two boxes of cookies and needs help") }
                }
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        Assert.Contains("Blake Niemyjski", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithNotFoundEvent_RendersSourceUrl()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Source = "[GET] /not-found?page=20",
            Type = Event.KnownTypes.NotFound
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        Assert.Contains("[GET] /not-found?page=20", WebUtility.HtmlDecode(body), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithFeatureEvent_RendersEventNotice()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Source = "My Feature Usage",
            Value = 1,
            Type = Event.KnownTypes.FeatureUsage
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        Assert.Contains("My Feature Usage", body, StringComparison.Ordinal);
    }

    [Fact]
    public Task SendEventNoticeAsync_WithEmptyLogEvent_RendersEventNotice()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Value = 1,
            Type = Event.KnownTypes.Log
        };

        // Act
        return SendEventNoticeAsync(ev);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithLogMessage_RendersEventNotice()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Message = "Only Message",
            Type = Event.KnownTypes.Log
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        Assert.Contains("Only Message", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithLogSource_RendersEventNotice()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Source = "Only Source",
            Type = Event.KnownTypes.Log
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        Assert.Contains("Only Source", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithLongLogSource_RendersEventNotice()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Source = "Soooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooooorce",
            Type = Event.KnownTypes.Log
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        Assert.Contains("Soooooooo", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithLogDetails_RendersEventNotice()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Message = "My Message",
            Source = "My Source",
            Type = Event.KnownTypes.Log,
            Data = new Core.Models.DataDictionary {
                    { Event.KnownDataKeys.Level, "Warn" }
                }
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        Assert.Contains("My Message", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithDefaultEvent_RendersEventNotice()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Message = "Default Test Message",
            Source = "Default Test Source"
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        Assert.Contains("Default Test Message", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithQuotedSubject_RendersValidJsonLd()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Type = Event.KnownTypes.Error,
            Message = "Failure in the \"Acme\" worker"
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        JsonElement metadata = Assert.Single(GetStructuredData(body));
        Assert.Contains("Failure in the \"Acme\" worker", metadata.GetProperty("description").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendEventNoticeAsync_WithHostileUserDescription_EncodesHtmlAndMailtoComponents()
    {
        // Arrange
        var ev = new PersistentEvent
        {
            Type = Event.KnownTypes.Error,
            Message = "Hostile user description",
            Data = new Core.Models.DataDictionary {
                    { Event.KnownDataKeys.UserInfo, new UserInfo("user-id", "<img src=x onerror=alert(1)>") },
                    { Event.KnownDataKeys.UserDescription, new UserDescription("\"alerts@prod\"@example.com", "hello&bcc=attacker@example.com") }
                }
        };

        // Act
        string body = await SendEventNoticeAsync(ev);

        // Assert
        string mailto = Assert.Single(GetHrefs(body), href => href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase));
        int bodySeparatorIndex = mailto.IndexOf("?body=", StringComparison.OrdinalIgnoreCase);
        Assert.True(bodySeparatorIndex > 0);
        Assert.Equal("\"alerts@prod\"@example.com", Uri.UnescapeDataString(mailto["mailto:".Length..bodySeparatorIndex]));
        Assert.Equal("hello&bcc=attacker@example.com", Uri.UnescapeDataString(mailto[(bodySeparatorIndex + "?body=".Length)..]));
        Assert.DoesNotContain("&bcc=", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;img", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<img src=x onerror=alert(1)>", body, StringComparison.Ordinal);
    }

    private async Task<string> SendEventNoticeAsync(PersistentEvent ev)
    {
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();

        ev.Id = TestConstants.EventId;
        ev.OrganizationId = TestConstants.OrganizationId;
        ev.ProjectId = TestConstants.ProjectId;
        ev.StackId = TestConstants.StackId;

        await _mailer.SendEventNoticeAsync(user, ev, project, RandomData.GetBool(), RandomData.GetBool(), 1);
        var body = await RunMailJobAsync();
        Assert.Contains("View Event Details", body, StringComparison.Ordinal);
        Assert.Contains("Mark event as fixed", body, StringComparison.Ordinal);
        Assert.Contains("Stop sending notifications for this event", body, StringComparison.Ordinal);
        Assert.Contains("Discard future event occurrences", body, StringComparison.Ordinal);
        string baseUrl = _options.BaseURL.GetOrigin();
        foreach (string action in new[] { "mark-fixed", "ignored", "discarded" })
            Assert.Contains($"href=\"{baseUrl}/stack/{ev.StackId}/{action}\"", body, StringComparison.Ordinal);
        return body;
    }

    [Fact]
    public async Task SendOrganizationAddedAsync_WithOrganization_RendersOrganizationLink()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);

        // Act
        await _mailer.SendOrganizationAddedAsync(user, organization, user);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("View Organization", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendOrganizationInviteAsync_WithInvite_RendersSignupLink()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        var invite = new Invite
        {
            DateAdded = DateTime.UtcNow,
            EmailAddress = "test@exceptionless.com",
            Token = "1"
        };

        // Act
        await _mailer.SendOrganizationInviteAsync(user, organization, invite);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("Join Organization", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendOrganizationNoticeAsync_WithHourlyOverage_RendersUsageLinks()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);

        // Act
        await _mailer.SendOrganizationNoticeAsync(user, organization, false, true);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("throttled", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendOrganizationNoticeAsync_WithMonthlyOverage_RendersUsageLinks()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);

        // Act
        await _mailer.SendOrganizationNoticeAsync(user, organization, true, false);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("monthly plan limit", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendOrganizationPaymentFailedAsync_WithOrganization_RendersBillingLinks()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);

        // Act
        await _mailer.SendOrganizationPaymentFailedAsync(user, organization);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("Payment failed", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendOrganizationTrialEndingAsync_WithTrialOrganization_RendersUpgradeLink()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var organization = _organizationData.GenerateSampleOrganization(_billingManager, _plans);
        _billingManager.ApplyTrialPlan(organization);

        // Act
        await _mailer.SendOrganizationTrialEndingAsync(user, organization);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("Your trial ends soon", body, StringComparison.Ordinal);
        Assert.Contains($"organization/{organization.Id}/upgrade", body, StringComparison.Ordinal);
        Assert.Contains("Events older than 3 days will be deleted", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendProjectDailySummaryAsync_WithSubmittedEvents_RendersTimelineLinks()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();
        var mostFrequent = _stackData.GenerateStacks(3, generateId: true, type: Event.KnownTypes.Error).ToArray();
        for (int index = 0; index < mostFrequent.Length; index++)
            mostFrequent[index].Id = $"frequent-stack-{index}";

        // Act
        await _mailer.SendProjectDailySummaryAsync(user, project, mostFrequent, null, DateTime.UtcNow.Date, true, 12, 1, 0, 1, 0, 0, false);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("View Timeline", body, StringComparison.Ordinal);
        Assert.Contains("Most Frequent", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendProjectDailySummaryAsync_WithAllEventsBlocked_RendersThrottleContent()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();
        var mostFrequent = _stackData.GenerateStacks(3, generateId: true, type: Event.KnownTypes.Error);

        // Act
        await _mailer.SendProjectDailySummaryAsync(user, project, mostFrequent, null, DateTime.UtcNow.Date, true, 123456, 1, 0, 1, 123456, 0, false);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("discarded due to throttling", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendProjectDailySummaryAsync_WithUnconfiguredProject_RendersConfigureLink()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();

        // Act
        await _mailer.SendProjectDailySummaryAsync(user, project, null, null, DateTime.UtcNow.Date, false, 0, 0, 0, 0, 0, 0, false);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("Configure Project", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendProjectDailySummaryAsync_WithOnlyFixedEvents_RendersFixedContent()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();

        // Act
        await _mailer.SendProjectDailySummaryAsync(user, project, null, null, DateTime.UtcNow.Date, true, 0, 0, 0, 10, 0, 0, false);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("marked as fixed", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendProjectDailySummaryAsync_WithFixedAndOversizedEvents_RendersFixedContent()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();

        // Act
        await _mailer.SendProjectDailySummaryAsync(user, project, null, null, DateTime.UtcNow.Date, true, 0, 0, 0, 10, 123456, 23, false);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("marked as fixed", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SendProjectDailySummaryAsync_WithFreeProject_RendersPlanContent()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();
        var mostFrequent = _stackData.GenerateStacks(3, generateId: true, type: Event.KnownTypes.Error).ToArray();
        var newest = _stackData.GenerateStacks(1, generateId: true, type: Event.KnownTypes.Error).ToArray();
        for (int index = 0; index < mostFrequent.Length; index++)
            mostFrequent[index].Id = $"frequent-stack-{index}";
        newest[0].Id = "newest-stack-0";

        // Act
        await _mailer.SendProjectDailySummaryAsync(user, project, mostFrequent, newest, DateTime.UtcNow.Date, true, 12, 1, 1, 2, 0, 0, true);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("free plan", body, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(1, "1 event (threshold: 1)")]
    [InlineData(2, "2 events (threshold: 1)")]
    public async Task SendRateNotificationUsesCorrectEventNounAsync(long observedCount, string expectedText)
    {
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();
        var rule = new RateNotificationRule
        {
            Id = TestConstants.WebHookId,
            OrganizationId = project.OrganizationId,
            ProjectId = project.Id,
            UserId = user.Id,
            Name = "Production error storm",
            IsEnabled = true,
            Signal = RateNotificationSignal.Errors,
            Subject = RateNotificationSubject.Project,
            Threshold = 1,
            Window = TimeSpan.FromMinutes(1),
            Cooldown = TimeSpan.FromMinutes(30)
        };

        await _mailer.SendRateNotificationAsync(user, project, rule, observedCount, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow);
        await RunMailJobAsync();

        var sender = Assert.IsType<InMemoryMailSender>(GetService<IMailSender>());
        Assert.Contains(expectedText, sender.LastMessage?.Body);
    }

    [Fact]
    public async Task SendRateNotificationAsync_WithStackScope_EncodesValuesAndRendersStackLink()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();
        project.Name = "Project <img src=x onerror=alert(1)>";
        var stack = _stackData.GenerateStack(
            id: TestConstants.StackId,
            organizationId: project.OrganizationId,
            projectId: project.Id,
            title: "Stack <img src=x onerror=alert(1)>");
        var rule = new RateNotificationRule
        {
            Id = TestConstants.WebHookId,
            OrganizationId = project.OrganizationId,
            ProjectId = project.Id,
            UserId = user.Id,
            Name = "Rule <script>alert(1)</script>",
            IsEnabled = true,
            Signal = RateNotificationSignal.Errors,
            Subject = RateNotificationSubject.Stack,
            StackId = stack.Id,
            Threshold = 10,
            Window = TimeSpan.FromMinutes(5),
            Cooldown = TimeSpan.FromMinutes(30)
        };

        // Act
        await _mailer.SendRateNotificationAsync(user, project, rule, 12, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow, stack);
        string body = await RunMailJobAsync();

        // Assert
        Assert.Contains("&lt;img", body, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<img src=x onerror=alert(1)>", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>alert(1)</script>", body, StringComparison.Ordinal);
        Assert.Contains("View Stack", body, StringComparison.Ordinal);
        Assert.Contains("Manage rate notification rules", body, StringComparison.Ordinal);
        Assert.Contains($"/account/notifications?project={project.Id}", WebUtility.HtmlDecode(body), StringComparison.Ordinal);
        Assert.Contains($"/stack/{stack.Id}", WebUtility.HtmlDecode(body), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendRateNotificationAsync_WithProjectScope_RendersProjectTimelineLink()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();
        var rule = new RateNotificationRule
        {
            Id = TestConstants.WebHookId,
            OrganizationId = project.OrganizationId,
            ProjectId = project.Id,
            UserId = user.Id,
            Name = "Production error storm",
            IsEnabled = true,
            Signal = RateNotificationSignal.CriticalErrors,
            Subject = RateNotificationSubject.Project,
            Threshold = 10,
            Window = TimeSpan.FromMinutes(5),
            Cooldown = TimeSpan.FromMinutes(30)
        };

        // Act
        await _mailer.SendRateNotificationAsync(user, project, rule, 12, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow);
        string body = await RunMailJobAsync();

        // Assert
        Assert.Contains("View Project Timeline", body, StringComparison.Ordinal);
        Assert.Contains("Manage rate notification rules", body, StringComparison.Ordinal);
        Assert.Contains($"/project/{project.Id}/dashboard?type=error", WebUtility.HtmlDecode(body), StringComparison.Ordinal);
        Assert.Contains($"/account/notifications?project={project.Id}", WebUtility.HtmlDecode(body), StringComparison.Ordinal);
        Assert.DoesNotContain("/stack/", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendProjectDailySummaryAsync_WithRegressedStack_RendersRegressedLabel()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();
        var regressedStack = _stackData.GenerateStack(generateId: true, type: Event.KnownTypes.Error, status: StackStatus.Regressed);
        regressedStack.Id = "regressed-stack";

        // Act
        await _mailer.SendProjectDailySummaryAsync(user, project, new[] { regressedStack }, null, DateTime.UtcNow.Date, true, 5, 3, 1, 0, 0, 0, false);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("[REGRESSED]", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendProjectDailySummaryAsync_WithNonRegressedStack_OmitsRegressedLabel()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        var project = _projectData.GenerateSampleProject();
        var openStack = _stackData.GenerateStack(generateId: true, type: Event.KnownTypes.Error, status: StackStatus.Open);
        openStack.Id = "open-stack";

        // Act
        await _mailer.SendProjectDailySummaryAsync(user, project, new[] { openStack }, null, DateTime.UtcNow.Date, true, 5, 3, 1, 0, 0, 0, false);
        var body = await RunMailJobAsync();

        // Assert
        Assert.DoesNotContain("[REGRESSED]", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendUserPasswordResetAsync_WithResetToken_RendersResetLinks()
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        user.CreatePasswordResetToken(TimeProvider);

        // Act
        await _mailer.SendUserPasswordResetAsync(user);
        var body = await RunMailJobAsync();

        // Assert
        Assert.Contains("Reset Password", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("?cancel=true", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("click here to cancel the password reset request", body, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true, "Welcome to Exceptionless — confirm your email")]
    [InlineData(false, "Confirm your Exceptionless email address")]
    public async Task SendUserEmailVerifyAsync_WithVerificationToken_RendersVerificationLink(bool isNewAccount, string expectedSubject)
    {
        // Arrange
        var user = _userData.GenerateSampleUser();
        user.ResetVerifyEmailAddressTokenAndExpiration(TimeProvider);
        string appUrl = $"{_options.BaseURL.GetOrigin()}/";

        // Act
        await _mailer.SendUserEmailVerifyAsync(user, isNewAccount);
        var body = await RunMailJobAsync();

        // Assert
        var sender = Assert.IsType<InMemoryMailSender>(GetService<IMailSender>());
        // Non-production mail goes to the test address with the original recipient prefixed to the subject.
        Assert.EndsWith($"] {expectedSubject}", sender.LastMessage?.Subject);
        var hrefs = GetHrefs(body);
        Assert.Contains($"{_options.BaseURL.GetOrigin()}/account/verify?token={user.VerifyEmailAddressToken}", hrefs);
        Assert.Contains("Confirm Email Address", body, StringComparison.Ordinal);
        Assert.Contains("This link expires in 24 hours.", body, StringComparison.Ordinal);
        Assert.Contains("turn on email notifications", body, StringComparison.Ordinal);
        Assert.Equal(isNewAccount, hrefs.Contains(appUrl));
        Assert.Equal(isNewAccount, body.Contains("connect your app", StringComparison.Ordinal));
    }

    private async Task<string> RunMailJobAsync(bool requireUrls = true)
    {
        var job = GetService<MailMessageJob>();
        await job.RunAsync();

        var sender = Assert.IsType<InMemoryMailSender>(GetService<IMailSender>());
        var body = sender.LastMessage?.Body;
        Assert.NotNull(body);

        _logger.LogTrace("To:      {To}", sender.LastMessage?.To);
        _logger.LogTrace("Subject: {Subject}", sender.LastMessage?.Subject);
        _logger.LogTrace("Body:\n{Body}", body);

        Assert.NotEmpty(body);
        Assert.Contains("<!DOCTYPE html", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("{{", body, StringComparison.Ordinal);
        Assert.DoesNotContain("<!--Blazor:", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("=\"Model.", body, StringComparison.Ordinal);
        AssertValidUrls(body, requireUrls);

        return body;
    }

    private void AssertValidUrls(string body, bool requireUrls)
    {
        var hrefs = GetHrefs(body);
        var structuredDataUrls = GetStructuredDataUrls(body);
        var structuredDataActionUrls = GetStructuredDataUrls(body, actionOnly: true);
        var urls = hrefs.Concat(structuredDataUrls).ToArray();
        if (!requireUrls)
        {
            Assert.Empty(urls);
            return;
        }

        Assert.NotEmpty(urls);
        Assert.NotEmpty(structuredDataActionUrls);
        Assert.All(structuredDataActionUrls, actionUrl => Assert.Contains(actionUrl, hrefs));

        var baseUri = new Uri(_options.BaseURL);
        foreach (string url in urls)
        {
            if (url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Matches(@"^mailto:[^?]+(?:\?body=.+)?$", url);
                continue;
            }

            Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var uri), $"Expected an absolute email URL but found '{url}'.");
            Assert.Contains(uri.Scheme, new[] { Uri.UriSchemeHttp, Uri.UriSchemeHttps });

            if (!String.Equals(uri.Authority, baseUri.Authority, StringComparison.OrdinalIgnoreCase))
            {
                Assert.Contains(uri.Authority, _expectedExternalHosts);
                continue;
            }

            Assert.True(String.Equals(uri.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase), $"Expected internal email URL scheme '{baseUri.Scheme}' but found '{uri.Scheme}'.");
            AssertValidInternalUrl(uri);
        }
    }

    private static void AssertValidInternalUrl(Uri uri)
    {
        Assert.Empty(uri.Fragment);
        Assert.Matches(@"^/(?:$|event/[^/]+|stack/[^/]+(?:/(?:mark-fixed|ignored|discarded))?|project/[^/]+/(?:configure|dashboard)|account/(?:notifications|verify)|organization/[^/]+/(?:dashboard|usage|billing|upgrade)|signup|reset-password/[^/]+)$", uri.AbsolutePath);

        if (uri.AbsolutePath is "/account/verify" or "/signup")
        {
            Assert.Matches(@"^\?token=[^?&#]+$", uri.Query);
            return;
        }

        if (uri.AbsolutePath == "/account/notifications")
        {
            Assert.Matches(@"^(?:|\?project=[^?&#]+)$", uri.Query);
            return;
        }

        if (Regex.IsMatch(uri.AbsolutePath, @"^/organization/[^/]+/billing$"))
        {
            Assert.Matches(@"^(?:|\?changePlan=true)$", uri.Query);
            return;
        }

        if (Regex.IsMatch(uri.AbsolutePath, @"^/reset-password/[^/]+$"))
        {
            Assert.Matches(@"^(?:|\?cancel=true)$", uri.Query);
            return;
        }

        if (Regex.IsMatch(uri.AbsolutePath, @"^/(?:project|organization)/[^/]+/dashboard$"))
        {
            Assert.Matches(@"^(?:|\?(?:type=error(?:&view=stacks)?|view=stacks))$", uri.Query);
            return;
        }

        Assert.Empty(uri.Query);
    }

    private static string[] GetHrefs(string body)
    {
        string decodedBody = WebUtility.HtmlDecode(body);
        return Regex.Matches(decodedBody, "href\\s*=\\s*[\"'](?<url>[^\"']+)[\"']", RegexOptions.IgnoreCase)
            .Select(match => match.Groups["url"].Value)
            .ToArray();
    }

    private static string[] GetStructuredDataUrls(string body, bool actionOnly = false)
    {
        var urls = new List<string>();
        foreach (JsonElement element in GetStructuredData(body))
            AddStructuredDataUrls(element, urls, actionOnly);

        return urls.ToArray();
    }

    private static JsonElement[] GetStructuredData(string body)
    {
        string decodedBody = WebUtility.HtmlDecode(body);
        var scripts = Regex.Matches(
            decodedBody,
            "<script\\b(?=[^>]*\\btype\\s*=\\s*[\"']application/ld\\+json[\"'])[^>]*>(?<json>.*?)</script>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        var elements = new List<JsonElement>();
        foreach (Match script in scripts)
        {
            using JsonDocument document = JsonDocument.Parse(script.Groups["json"].Value);
            elements.Add(document.RootElement.Clone());
        }

        return elements.ToArray();
    }

    private static void AddStructuredDataUrls(JsonElement element, ICollection<string> urls, bool actionOnly, bool isAction = false)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                AddStructuredDataUrls(item, urls, actionOnly, isAction);

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
            return;

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if ((!actionOnly || isAction) && (property.NameEquals("target") || property.NameEquals("url")))
            {
                Assert.Equal(JsonValueKind.String, property.Value.ValueKind);
                urls.Add(property.Value.GetString()!);
            }

            AddStructuredDataUrls(property.Value, urls, actionOnly, isAction || property.NameEquals("potentialAction"));
        }
    }

    private Exception GetException()
    {
        void TestInner()
        {
            void TestInnerInner()
            {
                throw new ApplicationException("Random Test Exception");
            }

            TestInnerInner();
        }

        try
        {
            TestInner();
            throw new InvalidOperationException("Expected exception was not thrown.");
        }
        catch (ApplicationException ex)
        {
            return ex;
        }
    }
}
