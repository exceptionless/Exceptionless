using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Jobs.WorkItemHandlers;
using Exceptionless.Core.Mail;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Mail;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Utility;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Messaging;
using Foundatio.Repositories;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Xunit;

namespace Exceptionless.Tests.Jobs.WorkItemHandlers;

public class UsageBudgetNotificationWorkItemHandlerTests : IntegrationTestsBase
{
    private const string OrganizationId = "664ec4c1f12e4f2b7a0d3101";
    private const string UserId = "664ec4c1f12e4f2b7a0d3301";

    public UsageBudgetNotificationWorkItemHandlerTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory) { }

    private CountingMailer Mailer => GetService<CountingMailer>();
    private IOrganizationRepository OrganizationRepository => GetService<IOrganizationRepository>();
    private IUserRepository UserRepository => GetService<IUserRepository>();
    private UsageService UsageService => GetService<UsageService>();

    protected override void RegisterServices(IServiceCollection services)
    {
        base.RegisterServices(services);
        services.AddSingleton<CountingMailer>();
        services.ReplaceSingleton<IMailer>(serviceProvider => serviceProvider.GetRequiredService<CountingMailer>());
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        Mailer.Reset();

        var billingManager = GetService<BillingManager>();
        var billingPlans = GetService<BillingPlans>();
        var organization = GetService<OrganizationData>().GenerateOrganization(billingManager, billingPlans, id: OrganizationId, name: "Budget Organization", plan: billingPlans.ExtraLargePlan);
        organization.MaxEventsPerMonth = 1_000_000;
        organization.BudgetAlertSettings = new OrganizationBudgetAlertSettings { Enabled = true, Thresholds = [50] };
        await OrganizationRepository.AddAsync(organization, options => options.ImmediateConsistency().Cache());

        var user = GetService<UserData>().GenerateUser(id: UserId, organizationId: OrganizationId, emailAddress: "budget-owner@example.org");
        user.IsEmailAddressVerified = true;
        user.EmailNotificationsEnabled = true;
        await UserRepository.AddAsync(user, options => options.ImmediateConsistency().Cache());
    }

    [Fact]
    public async Task OrganizationHandler_CurrentCrossing_SendsCurrentUsageAndPlan()
    {
        // Arrange
        var organization = await OrganizationRepository.GetByIdAsync(OrganizationId);
        Assert.NotNull(organization);
        organization.GetCurrentUsage(TimeProvider).Total = 600_000;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());

        // Act
        await HandleAsync(GetService<OrganizationBudgetAlertWorkItemHandler>(), new OrganizationBudgetAlertWorkItem
        {
            OrganizationId = OrganizationId,
            Threshold = 50,
            ThresholdEventCount = 1,
            CurrentEventCount = 1,
            EventLimit = 1
        });

        // Assert
        var call = Assert.Single(Mailer.OrganizationBudgetAlertCalls);
        Assert.Equal(500_000, call.ThresholdEventCount);
        Assert.Equal(600_000, call.CurrentEventCount);
        Assert.Equal(1_000_000, call.EventLimit);
    }

    [Fact]
    public async Task OrganizationHandler_UpgradeBeforeDelivery_AllowsLaterCrossing()
    {
        // Arrange
        var organization = await OrganizationRepository.GetByIdAsync(OrganizationId);
        Assert.NotNull(organization);
        organization.GetCurrentUsage(TimeProvider).Total = 500_000;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());
        var messages = new List<OrganizationBudgetAlert>();
        var service = CreateRecordingUsageService(messages);
        var handler = GetService<OrganizationBudgetAlertWorkItemHandler>();
        await service.EvaluateBudgetAlertsAfterSettingsChangeAsync(organization, [50]);
        var first = JsonSerializer.Deserialize<OrganizationBudgetAlertWorkItem>(JsonSerializer.Serialize(Assert.Single(messages)))!;
        organization.MaxEventsPerMonth = 2_000_000;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());

        // Act
        await HandleAsync(handler, first);

        // Assert
        Assert.Empty(Mailer.OrganizationBudgetAlertCalls);

        // Arrange
        organization.GetCurrentUsage(TimeProvider).Total = 1_000_000;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());

        // Act
        await service.EvaluateBudgetAlertsAfterSettingsChangeAsync(organization, [50]);

        // Assert
        Assert.Equal(2, messages.Count);
        var second = JsonSerializer.Deserialize<OrganizationBudgetAlertWorkItem>(JsonSerializer.Serialize(messages[1]))!;

        // Arrange
        organization.GetCurrentUsage(TimeProvider).Total = 999_999;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());

        // Act
        await HandleAsync(handler, first);
        organization.GetCurrentUsage(TimeProvider).Total = 1_000_000;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());
        await service.EvaluateBudgetAlertsAfterSettingsChangeAsync(organization, [50]);
        await HandleAsync(handler, second);
        await HandleAsync(handler, first);

        // Assert
        Assert.Equal(2, messages.Count);
        Assert.Equal(1_000_000, Assert.Single(Mailer.OrganizationBudgetAlertCalls).ThresholdEventCount);
    }

    [Fact]
    public void UsageNotificationContracts_LegacyPayloadWithoutPeriod_Deserializes()
    {
        // Arrange
        const string organizationPayload = """{"OrganizationId":"organization","Threshold":50,"ThresholdEventCount":500,"CurrentEventCount":600,"EventLimit":1000}""";

        // Act
        var alert = JsonSerializer.Deserialize<OrganizationBudgetAlert>(organizationPayload);
        var workItem = JsonSerializer.Deserialize<OrganizationBudgetAlertWorkItem>(organizationPayload);

        // Assert
        Assert.Equal(0, alert!.UsagePeriod);
        Assert.Equal(0, workItem!.UsagePeriod);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrganizationHandler_SettingsRestoredAfterSkippedWarning_SendsOnce(bool removeThreshold)
    {
        // Arrange
        var organization = await OrganizationRepository.GetByIdAsync(OrganizationId);
        Assert.NotNull(organization);
        var enabled = new OrganizationBudgetAlertSettings { Enabled = true, Thresholds = [50] };
        var suspended = new OrganizationBudgetAlertSettings { Enabled = removeThreshold, Thresholds = removeThreshold ? [80] : [50] };
        organization.GetCurrentUsage(TimeProvider).Total = 600_000;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());
        var messages = new List<OrganizationBudgetAlert>();
        var service = CreateRecordingUsageService(messages);
        var handler = GetService<OrganizationBudgetAlertWorkItemHandler>();
        await service.EvaluateBudgetAlertsAfterSettingsChangeAsync(organization, [50]);
        var first = JsonSerializer.Deserialize<OrganizationBudgetAlertWorkItem>(JsonSerializer.Serialize(Assert.Single(messages)))!;
        organization.BudgetAlertSettings = suspended;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());

        // Act
        await HandleAsync(handler, first);

        // Assert
        Assert.Empty(Mailer.OrganizationBudgetAlertCalls);

        // Arrange
        organization.BudgetAlertSettings = enabled;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());

        // Act
        await service.EvaluateBudgetAlertsAfterSettingsChangeAsync(organization, [50]);

        // Assert
        Assert.Equal(2, messages.Count);

        // Arrange
        var replacement = JsonSerializer.Deserialize<OrganizationBudgetAlertWorkItem>(JsonSerializer.Serialize(messages[1]))!;
        organization.BudgetAlertSettings = suspended;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());

        // Act
        await HandleAsync(handler, first);
        organization.BudgetAlertSettings = enabled;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());
        await service.EvaluateBudgetAlertsAfterSettingsChangeAsync(organization, [50]);
        await HandleAsync(handler, replacement);
        await HandleAsync(handler, first);

        // Assert
        Assert.Equal(2, messages.Count);
        Assert.Single(Mailer.OrganizationBudgetAlertCalls);
    }

    [Fact]
    public async Task OrganizationHandler_PartialFailureRetry_SendsEachRecipientOnce()
    {
        // Arrange
        var organization = await OrganizationRepository.GetByIdAsync(OrganizationId);
        Assert.NotNull(organization);
        organization.GetCurrentUsage(TimeProvider).Total = 600_000;
        await OrganizationRepository.SaveAsync(organization, options => options.ImmediateConsistency().Cache());

        var secondUser = GetService<UserData>().GenerateUser(generateId: true, organizationId: OrganizationId, emailAddress: "second-owner@example.org");
        secondUser.IsEmailAddressVerified = true;
        secondUser.EmailNotificationsEnabled = true;
        await UserRepository.AddAsync(secondUser, options => options.ImmediateConsistency().Cache());

        var workItem = new OrganizationBudgetAlertWorkItem
        {
            OrganizationId = OrganizationId,
            Threshold = 50,
            ThresholdEventCount = 500_000,
            CurrentEventCount = 600_000,
            EventLimit = 1_000_000,
            UsagePeriod = TimeProvider.GetUtcNow().UtcDateTime.StartOfMonth().ToEpoch()
        };
        Mailer.ThrowOnOrganizationBudgetAlertAttempt = 2;

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() => HandleAsync(GetService<OrganizationBudgetAlertWorkItemHandler>(), workItem));
        Mailer.ThrowOnOrganizationBudgetAlertAttempt = null;
        await HandleAsync(GetService<OrganizationBudgetAlertWorkItemHandler>(), workItem);

        // Assert
        Assert.Equal(2, Mailer.OrganizationBudgetAlertCalls.Count);
        Assert.Equal(2, Mailer.OrganizationBudgetAlertCalls.Select(call => call.UserId).Distinct().Count());
    }

    private UsageService CreateRecordingUsageService(List<OrganizationBudgetAlert> messages)
    {
        var publisher = new Moq.Mock<IMessagePublisher>();
        publisher.Setup(p => p.PublishAsync(typeof(OrganizationBudgetAlert), Moq.It.IsAny<object>(), Moq.It.IsAny<MessageOptions>(), Moq.It.IsAny<CancellationToken>()))
            .Callback<Type, object, MessageOptions?, CancellationToken>((_, message, _, _) => messages.Add((OrganizationBudgetAlert)message))
            .Returns(Task.CompletedTask);
        return new UsageService(OrganizationRepository, GetService<IProjectRepository>(), GetService<ICacheClient>(),
            publisher.Object, GetService<NotificationService>(), TimeProvider, GetService<ILoggerFactory>());
    }

    private static async Task HandleAsync(WorkItemHandlerBase handler, object workItem)
    {
        await using var workItemLock = await handler.GetWorkItemLockAsync(workItem, TestContext.Current.CancellationToken);
        Assert.NotNull(workItemLock);
        var context = new WorkItemContext(workItem, "test-job", workItemLock, TestContext.Current.CancellationToken, static (_, _) => Task.CompletedTask);
        await handler.HandleItemAsync(context);
    }
}
