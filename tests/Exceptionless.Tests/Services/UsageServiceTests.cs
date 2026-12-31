using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Utility;
using Foundatio.AsyncEx;
using Foundatio.Caching;
using Foundatio.Messaging;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch;
using Foundatio.Repositories.Models;
using Moq;
using Xunit;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Tests.Services;

public sealed class UsageServiceTests : IntegrationTestsBase
{
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly UsageService _usageService;
    private readonly NotificationService _notificationService;
    private readonly BillingManager _billingManager;
    private readonly BillingPlans _plans;

    public UsageServiceTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        TimeProvider.SetUtcNow(new DateTime(2015, 2, 13, 0, 0, 0, DateTimeKind.Utc));
        Log.SetLogLevel<OrganizationRepository>(LogLevel.Information);
        _usageService = GetService<UsageService>();
        _notificationService = GetService<NotificationService>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _projectRepository = GetService<IProjectRepository>();
        _billingManager = GetService<BillingManager>();
        _plans = GetService<BillingPlans>();
    }

    private Task SetMonthlySentMarkerAsync(string organizationId)
    {
        return _notificationService.SetOrganizationNotificationSentAsync(organizationId, isOverMonthlyLimit: true);
    }

    private Task<bool> MonthlySentMarkerExistsAsync(string organizationId)
    {
        return _notificationService.IsOrganizationNotificationSentAsync(organizationId, isOverMonthlyLimit: true);
    }

    [Fact]
    public async Task HandleOrganizationChangeAsync_WhenMonthlyPlanLimitIncreases_ShouldResetOverageNotificationSentMarker()
    {
        // Arrange
        var original = new Organization
        {
            Id = "664ec4c1f12e4f2b7a0d3001",
            Name = "Primary Organization",
            PlanId = _plans.SmallPlan.Id,
            MaxEventsPerMonth = 100
        };

        var modified = new Organization
        {
            Id = original.Id,
            Name = original.Name,
            PlanId = _plans.MediumPlan.Id,
            MaxEventsPerMonth = 200
        };

        await SetMonthlySentMarkerAsync(original.Id);

        // Act
        await _usageService.HandleOrganizationChangeAsync(modified, original);

        // Assert
        Assert.False(await MonthlySentMarkerExistsAsync(original.Id));
    }

    [Fact]
    public async Task HandleOrganizationChangeAsync_WhenMonthlyPlanLimitIncreasesButOrganizationIsStillOverLimit_ShouldKeepOverageNotificationSentMarker()
    {
        // Arrange
        var original = new Organization
        {
            Id = "664ec4c1f12e4f2b7a0d3005",
            Name = "Primary Organization",
            PlanId = _plans.SmallPlan.Id,
            MaxEventsPerMonth = 100
        };
        original.GetCurrentUsage(TimeProvider).Total = 250;

        var modified = new Organization
        {
            Id = original.Id,
            Name = original.Name,
            PlanId = _plans.MediumPlan.Id,
            MaxEventsPerMonth = 200
        };
        modified.GetCurrentUsage(TimeProvider).Total = 250;

        await SetMonthlySentMarkerAsync(original.Id);

        // Act
        await _usageService.HandleOrganizationChangeAsync(modified, original);

        // Assert
        Assert.True(await MonthlySentMarkerExistsAsync(original.Id));
    }

    [Fact]
    public async Task HandleOrganizationChangeAsync_WhenPlanChangesToUnlimited_ShouldResetOverageNotificationSentMarker()
    {
        // Arrange
        var original = new Organization
        {
            Id = "664ec4c1f12e4f2b7a0d3002",
            Name = "Primary Organization",
            PlanId = _plans.EnterprisePlan.Id,
            MaxEventsPerMonth = _plans.EnterprisePlan.MaxEventsPerMonth
        };

        var modified = new Organization
        {
            Id = original.Id,
            Name = original.Name,
            PlanId = _plans.UnlimitedPlan.Id,
            MaxEventsPerMonth = _plans.UnlimitedPlan.MaxEventsPerMonth
        };

        await SetMonthlySentMarkerAsync(original.Id);

        // Act
        await _usageService.HandleOrganizationChangeAsync(modified, original);

        // Assert
        Assert.False(await MonthlySentMarkerExistsAsync(original.Id));
    }

    [Fact]
    public async Task HandleOrganizationChangeAsync_WhenPlanLimitDecreasesBelowCurrentUsage_ShouldResetMarkerAndPublishMonthlyOverage()
    {
        // Arrange
        var messageBus = GetService<IMessageBus>();
        var countdown = new AsyncCountdownEvent(1);
        PlanOverage? overage = null;
        await messageBus.SubscribeAsync<PlanOverage>(po =>
        {
            overage = po;
            countdown.Signal();
        }, TestCancellationToken);

        var original = new Organization
        {
            Id = "664ec4c1f12e4f2b7a0d3003",
            Name = "Primary Organization",
            PlanId = _plans.MediumPlan.Id,
            MaxEventsPerMonth = 200
        };

        var modified = new Organization
        {
            Id = original.Id,
            Name = original.Name,
            PlanId = _plans.SmallPlan.Id,
            MaxEventsPerMonth = 100
        };
        modified.GetCurrentUsage(TimeProvider).Total = 150;

        await SetMonthlySentMarkerAsync(original.Id);

        // Act
        await _usageService.HandleOrganizationChangeAsync(modified, original);
        await countdown.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        Assert.False(await MonthlySentMarkerExistsAsync(original.Id));
        Assert.NotNull(overage);
        Assert.Equal(modified.Id, overage.OrganizationId);
        Assert.False(overage.IsHourly);
    }

    [Fact]
    public async Task HandleOrganizationChangeAsync_WhenAlreadyOverMonthlyLimitAndPlanLimitDecreases_ShouldKeepMarkerAndNotPublishMonthlyOverage()
    {
        // Arrange
        var messageBus = GetService<IMessageBus>();
        var countdown = new AsyncCountdownEvent(1);
        await messageBus.SubscribeAsync<PlanOverage>(po =>
        {
            if (!po.IsHourly)
                countdown.Signal();
        }, TestCancellationToken);

        var original = new Organization
        {
            Id = "664ec4c1f12e4f2b7a0d3004",
            Name = "Primary Organization",
            PlanId = _plans.MediumPlan.Id,
            MaxEventsPerMonth = 200
        };
        original.GetCurrentUsage(TimeProvider).Total = 250;

        var modified = new Organization
        {
            Id = original.Id,
            Name = original.Name,
            PlanId = _plans.SmallPlan.Id,
            MaxEventsPerMonth = 100
        };
        modified.GetCurrentUsage(TimeProvider).Total = 250;

        await SetMonthlySentMarkerAsync(original.Id);

        // Act
        await _usageService.HandleOrganizationChangeAsync(modified, original);

        // Assert
        await Assert.ThrowsAsync<TimeoutException>(() => countdown.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.True(await MonthlySentMarkerExistsAsync(original.Id));
    }

    [Fact]
    public async Task CanIncrementUsageAsync()
    {
        var messageBus = GetService<IMessageBus>();

        var countdown = new AsyncCountdownEvent(2);
        await messageBus.SubscribeAsync<PlanOverage>(po =>
        {
            _logger.LogInformation("Plan Overage for {Organization} (Hourly: {IsHourly})", po.OrganizationId, po.IsHourly);
            countdown.Signal();
        }, TestCancellationToken);

        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        int eventsLeftInBucket = await _usageService.GetEventsLeftAsync(organization.Id);
        Assert.InRange(eventsLeftInBucket, 1, 750);
        Assert.Empty(organization.Usage);
        Assert.Empty(organization.UsageHours);

        int totalToIncrement = eventsLeftInBucket - 1;
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, totalToIncrement);
        await Assert.ThrowsAsync<TimeoutException>(async () => await countdown.WaitAsync(TimeSpan.FromMilliseconds(150)));
        Assert.Equal(2, countdown.CurrentCount);

        int eventsLeft = await _usageService.GetEventsLeftAsync(organization.Id);
        Assert.Equal(1, eventsLeft);

        await _usageService.IncrementTotalAsync(organization.Id, project.Id, eventsLeft);
        await countdown.WaitAsync(TimeSpan.FromMilliseconds(150));
        Assert.Equal(0, countdown.CurrentCount);

        eventsLeft = await _usageService.GetEventsLeftAsync(organization.Id);
        Assert.Equal(0, eventsLeft);

        // move clock forward so that pending usages are saved
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        await _usageService.SavePendingUsageAsync();
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        Assert.Single(organization.UsageHours);
        var usage = organization.Usage.Single();
        Assert.Equal(organization.MaxEventsPerMonth, usage.Limit);
        Assert.Equal(eventsLeftInBucket, usage.Total);
        Assert.Equal(0, usage.Blocked);
        Assert.Equal(0, usage.TooBig);
        Assert.Equal(0, usage.Deleted);

        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        Assert.Single(project.UsageHours);
        usage = project.Usage.Single();
        Assert.Equal(eventsLeftInBucket, usage.Total);
        Assert.Equal(0, usage.Blocked);
        Assert.Equal(0, usage.TooBig);
        Assert.Equal(0, usage.Deleted);
    }

    [Fact]
    public async Task AssistantUsage_IsPersistedByOrganizationAndMonth()
    {
        var organization = await _organizationRepository.AddAsync(new Organization
        {
            Name = "Assistant Usage",
            MaxEventsPerMonth = 75_000,
            PlanId = _plans.MediumPlan.Id
        }, options => options.ImmediateConsistency().Cache());

        await _usageService.RecordAssistantUsageAsync(organization.Id, new AssistantUsageIncrement
        {
            Turns = 2,
            Completed = 1,
            Failed = 1,
            ProviderRequests = 3,
            ToolCalls = 4,
            PromptTokens = 12_000,
            CompletionTokens = 750,
            CostInMicrodollars = 2345,
            BlockedByRateLimit = 1
        });
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        await _usageService.SavePendingUsageAsync();

        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        Assert.Empty(organization.Usage);
        Assert.Empty(organization.UsageHours);
        var usage = Assert.Single(organization.AssistantUsage);
        Assert.Equal(_plans.MediumPlan.Id, usage.PlanId);
        Assert.Equal(2, usage.Turns);
        Assert.Equal(1, usage.Completed);
        Assert.Equal(1, usage.Failed);
        Assert.Equal(3, usage.ProviderRequests);
        Assert.Equal(4, usage.ToolCalls);
        Assert.Equal(12_000, usage.PromptTokens);
        Assert.Equal(750, usage.CompletionTokens);
        Assert.Equal(2345, usage.CostInMicrodollars);
        Assert.Equal(1, usage.BlockedByRateLimit);
        Assert.Equal(new DateTime(2015, 2, 13, 0, 5, 0, DateTimeKind.Utc), usage.LastUsedUtc);

    }

    [Fact]
    public async Task AssistantUsage_ProviderUsageDateUtc_PersistsInOriginalMonth()
    {
        TimeProvider.SetUtcNow(new DateTime(2026, 3, 1, 0, 1, 0, DateTimeKind.Utc));
        var organization = await _organizationRepository.AddAsync(new Organization
        {
            Name = "Cross-Month Assistant Usage",
            MaxEventsPerMonth = 75_000,
            PlanId = _plans.MediumPlan.Id
        }, options => options.ImmediateConsistency().Cache());

        await _usageService.RecordAssistantUsageAsync(organization.Id, new AssistantUsageIncrement
        {
            ProviderUsageDateUtc = new DateTime(2026, 2, 28, 23, 59, 0, DateTimeKind.Utc),
            PromptTokens = 2_000,
            CompletionTokens = 500,
            CostInMicrodollars = 10_000
        });
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        await _usageService.SavePendingUsageAsync();

        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        var usage = Assert.Single(organization.AssistantUsage);
        Assert.Equal(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), usage.Date);
        Assert.Equal(2_000, usage.PromptTokens);
        Assert.Equal(500, usage.CompletionTokens);
        Assert.Equal(10_000, usage.CostInMicrodollars);
    }

    [Fact]
    public async Task SavePendingUsageAsync_AssistantSaveFails_RetainsUsageForRetry()
    {
        var organization = await _organizationRepository.AddAsync(new Organization
        {
            Name = "Assistant Usage Retry",
            MaxEventsPerMonth = 75_000,
            PlanId = _plans.MediumPlan.Id
        }, options => options.ImmediateConsistency().Cache());
        var repository = new Mock<IOrganizationRepository>();
        repository.Setup(repository => repository.GetByIdAsync(organization.Id, (ICommandOptions?)null))
            .Returns((Id id, ICommandOptions? options) => _organizationRepository.GetByIdAsync(id, options));
        int saveAttempts = 0;
        repository.Setup(repository => repository.SaveAsync(It.Is<Organization>(document => document.Id == organization.Id), It.IsAny<CommandOptionsDescriptor<Organization>>()))
            .Returns((Organization document, CommandOptionsDescriptor<Organization>? options) =>
                Interlocked.Increment(ref saveAttempts) == 1
                    ? Task.FromException<Organization>(new InvalidOperationException("Simulated organization usage save failure."))
                    : _organizationRepository.SaveAsync(document, options));
        var usageService = new UsageService(
            repository.Object,
            _projectRepository,
            GetService<ICacheClient>(),
            GetService<IMessagePublisher>(),
            _notificationService,
            TimeProvider,
            GetService<ILoggerFactory>());
        await usageService.RecordAssistantUsageAsync(organization.Id, new AssistantUsageIncrement
        {
            Turns = 2,
            PromptTokens = 1_000,
            CostInMicrodollars = 2_500
        });
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        await Assert.ThrowsAsync<InvalidOperationException>(() => usageService.SavePendingUsageAsync());
        await usageService.SavePendingUsageAsync();

        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        var usage = Assert.Single(organization.AssistantUsage);
        Assert.Equal(2, usage.Turns);
        Assert.Equal(1_000, usage.PromptTokens);
        Assert.Equal(2_500, usage.CostInMicrodollars);
        repository.Verify(repository => repository.SaveAsync(It.Is<Organization>(document => document.Id == organization.Id), It.IsAny<CommandOptionsDescriptor<Organization>>()), Times.Exactly(2));
    }

    [Fact]
    public async Task SavePendingUsageAsync_UsageOnlyChanges_DoesNotPublishEntityChangedMessages()
    {
        // Arrange
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 1_000_000, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        var organizationRepository = Assert.IsAssignableFrom<ElasticRepositoryBase<Organization>>(_organizationRepository);
        var projectRepository = Assert.IsAssignableFrom<ElasticRepositoryBase<Project>>(_projectRepository);
        int notificationCount = 0;
        Func<object, BeforePublishEntityChangedEventArgs<Organization>, Task> organizationHandler = (_, _) =>
        {
            Interlocked.Increment(ref notificationCount);
            return Task.CompletedTask;
        };
        Func<object, BeforePublishEntityChangedEventArgs<Project>, Task> projectHandler = (_, _) =>
        {
            Interlocked.Increment(ref notificationCount);
            return Task.CompletedTask;
        };
        organizationRepository.BeforePublishEntityChanged.AddHandler(organizationHandler);
        projectRepository.BeforePublishEntityChanged.AddHandler(projectHandler);

        try
        {
            // Act
            await _usageService.IncrementTotalAsync(organization.Id, project.Id);
            TimeProvider.Advance(TimeSpan.FromMinutes(10));
            await _usageService.SavePendingUsageAsync();

            // Assert
            Assert.Equal(0, notificationCount);
        }
        finally
        {
            organizationRepository.BeforePublishEntityChanged.RemoveHandler(organizationHandler);
            projectRepository.BeforePublishEntityChanged.RemoveHandler(projectHandler);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavePendingUsageAsync_HourlyThrottleClears_PublishesOrganizationChangedMessage(bool removeTransitionMarker)
    {
        // Arrange
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        int eventsLeftInBucket = await _usageService.GetEventsLeftAsync(organization.Id);
        var organizationRepository = Assert.IsAssignableFrom<ElasticRepositoryBase<Organization>>(_organizationRepository);
        int notificationCount = 0;
        Func<object, BeforePublishEntityChangedEventArgs<Organization>, Task> organizationHandler = (_, _) =>
        {
            Interlocked.Increment(ref notificationCount);
            return Task.CompletedTask;
        };
        organizationRepository.BeforePublishEntityChanged.AddHandler(organizationHandler);

        try
        {
            await _usageService.IncrementTotalAsync(organization.Id, project.Id, eventsLeftInBucket);
            Assert.True((await _usageService.GetUsageAsync(organization.Id)).IsThrottled);
            if (removeTransitionMarker)
            {
                int bucket = TimeProvider.GetUtcNow().UtcDateTime.Floor(TimeSpan.FromMinutes(5)).ToEpoch();
                await GetService<ICacheClient>().RemoveAsync($"usage:{bucket}:{organization.Id}:throttled-transition");
            }

            // Act
            TimeProvider.Advance(TimeSpan.FromMinutes(10));
            await _usageService.SavePendingUsageAsync();

            // Assert
            Assert.False((await _usageService.GetUsageAsync(organization.Id)).IsThrottled);
            Assert.Equal(1, notificationCount);
        }
        finally
        {
            organizationRepository.BeforePublishEntityChanged.RemoveHandler(organizationHandler);
        }
    }

    [Fact]
    public async Task SavePendingUsageAsync_WhenMonthRollsOver_DoesNotPublishOrganizationChangedMessage()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2015, 2, 28, 23, 55, 0, DateTimeKind.Utc));
        var organization = new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id };
        organization.GetCurrentUsage(TimeProvider).Total = organization.MaxEventsPerMonth;
        organization.MaxEventsPerMonth = 1_500;
        organization = await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        var organizationRepository = Assert.IsAssignableFrom<ElasticRepositoryBase<Organization>>(_organizationRepository);
        int notificationCount = 0;
        Func<object, BeforePublishEntityChangedEventArgs<Organization>, Task> organizationHandler = (_, _) =>
        {
            Interlocked.Increment(ref notificationCount);
            return Task.CompletedTask;
        };
        organizationRepository.BeforePublishEntityChanged.AddHandler(organizationHandler);

        try
        {
            TimeProvider.SetUtcNow(new DateTime(2015, 3, 1, 0, 0, 0, DateTimeKind.Utc));
            await _usageService.IncrementTotalAsync(organization.Id, project.Id);

            // Act
            TimeProvider.Advance(TimeSpan.FromMinutes(10));
            await _usageService.SavePendingUsageAsync();

            // Assert
            organization = await _organizationRepository.GetByIdAsync(organization.Id);
            Assert.NotNull(organization);
            Assert.False(organization.IsOverMonthlyLimit(TimeProvider));
            Assert.Equal(0, notificationCount);

            await _usageService.IncrementTotalAsync(organization.Id, project.Id);
            TimeProvider.Advance(TimeSpan.FromMinutes(10));
            await _usageService.SavePendingUsageAsync();
            Assert.Equal(0, notificationCount);
        }
        finally
        {
            organizationRepository.BeforePublishEntityChanged.RemoveHandler(organizationHandler);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SavePendingUsageAsync_LimitChangesAfterMonthEnds_KeepsRecordedLimit(bool projectHasRecord)
    {
        // Arrange
        var mayUtc = new DateTime(2015, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var juneUtc = mayUtc.AddMonths(1);
        TimeProvider.SetUtcNow(juneUtc.SubtractMinutes(5));
        var organization = new Organization { Name = "Test", CreatedUtc = mayUtc };
        _billingManager.ApplyBillingPlan(organization, _plans.SmallPlan, new User { Id = TestConstants.UserId });
        _billingManager.ApplyBonus(organization, 5_000, juneUtc);
        organization.StripeCustomerId = "cus_test";
        organization.CardLast4 = "4242";
        organization.SubscribeDate = mayUtc;
        organization = await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project
        {
            Name = "Test",
            OrganizationId = organization.Id,
            NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks,
            Usage = projectHasRecord ? [new UsageInfo { Date = mayUtc, Limit = _plans.SmallPlan.MaxEventsPerMonth }] : []
        }, o => o.ImmediateConsistency().Cache());
        await _usageService.IncrementTotalAsync(organization.Id, project.Id);

        TimeProvider.SetUtcNow(juneUtc);
        _billingManager.ApplyBillingPlan(organization, _plans.MediumPlan);
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache().Originals());
        await _usageService.IncrementTotalAsync(organization.Id, project.Id);
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        // Act
        await _usageService.SavePendingUsageAsync();

        // Assert
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(organization);
        Assert.NotNull(project);
        foreach (var usage in new[] { organization.Usage, project.Usage })
        {
            Assert.Equal([(mayUtc, 20_000, 1), (juneUtc, _plans.MediumPlan.MaxEventsPerMonth, 1)],
                usage.OrderBy(u => u.Date).Select(u => (u.Date, u.Limit, u.Total)));
        }
    }

    [Fact]
    public async Task SavePendingUsageAsync_BonusEndedWithMonthOfFirstUsage_RecordsLimitWithBonus()
    {
        // Arrange
        var mayUtc = new DateTime(2015, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var juneUtc = mayUtc.AddMonths(1);
        TimeProvider.SetUtcNow(juneUtc.SubtractMinutes(5));
        var organization = await _organizationRepository.AddAsync(new Organization
        {
            Name = "Test",
            PlanId = _plans.SmallPlan.Id,
            MaxEventsPerMonth = 15_000,
            BonusEventsPerMonth = 5_000,
            BonusExpiration = juneUtc,
            StripeCustomerId = "cus_test",
            CardLast4 = "4242",
            SubscribeDate = mayUtc
        }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project
        {
            Name = "Test",
            OrganizationId = organization.Id,
            NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks
        }, o => o.ImmediateConsistency().Cache());
        await _usageService.IncrementTotalAsync(organization.Id, project.Id);
        TimeProvider.SetUtcNow(juneUtc.AddMinutes(1));

        // Act
        await _usageService.SavePendingUsageAsync();

        // Assert
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(organization);
        Assert.NotNull(project);
        foreach (var usage in new[] { organization.Usage, project.Usage })
        {
            var mayUsage = Assert.Single(usage);
            Assert.Equal((mayUtc, 20_000, 1), (mayUsage.Date, mayUsage.Limit, mayUsage.Total));
        }
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task SavePendingUsageAsync_BonusEndedDuringMonth_RecordsLimitWithoutBonus(int savedMinutesAfterMonthEnd, bool planChangesFirst)
    {
        // Arrange
        var mayUtc = new DateTime(2015, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var juneUtc = mayUtc.AddMonths(1);
        TimeProvider.SetUtcNow(mayUtc);
        var organization = new Organization { Name = "Test", CreatedUtc = mayUtc };
        _billingManager.ApplyBillingPlan(organization, _plans.SmallPlan, new User { Id = TestConstants.UserId });
        _billingManager.ApplyBonus(organization, 5_000, mayUtc.AddDays(14));
        organization.StripeCustomerId = "cus_test";
        organization.CardLast4 = "4242";
        organization.SubscribeDate = mayUtc;
        organization = await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project
        {
            Name = "Test",
            OrganizationId = organization.Id,
            NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks
        }, o => o.ImmediateConsistency().Cache());

        // A bucket can only be saved once its five minutes are over, so the event before midnight is one bucket earlier.
        TimeProvider.SetUtcNow(juneUtc.SubtractMinutes(savedMinutesAfterMonthEnd < 0 ? 10 : 5));
        await _usageService.IncrementTotalAsync(organization.Id, project.Id);
        TimeProvider.SetUtcNow(juneUtc.AddMinutes(savedMinutesAfterMonthEnd));
        if (planChangesFirst)
        {
            _billingManager.ApplyBillingPlan(organization, _plans.MediumPlan);
            await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache().Originals());
        }

        // Act
        await _usageService.SavePendingUsageAsync();

        // Assert
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(organization);
        Assert.NotNull(project);
        foreach (var usage in new[] { organization.Usage, project.Usage })
        {
            var mayUsage = Assert.Single(usage, u => u.Date.Equals(mayUtc));
            Assert.Equal((_plans.SmallPlan.MaxEventsPerMonth, 1), (mayUsage.Limit, mayUsage.Total));
        }
    }

    [Fact]
    public async Task SavePendingUsageAsync_OrganizationMissingAfterMonthEnds_KeepsProjectLimit()
    {
        // Arrange
        var mayUtc = new DateTime(2015, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var juneUtc = mayUtc.AddMonths(1);
        TimeProvider.SetUtcNow(juneUtc.SubtractMinutes(5));
        var project = await _projectRepository.AddAsync(new Project
        {
            Name = "Test",
            OrganizationId = TestConstants.OrganizationId,
            NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks,
            Usage = [new UsageInfo { Date = mayUtc, Limit = 15_000, Total = 10 }]
        }, o => o.ImmediateConsistency().Cache());
        await _usageService.IncrementTotalAsync(project.OrganizationId, project.Id);
        TimeProvider.SetUtcNow(juneUtc.AddMinutes(1));

        // Act
        await _usageService.SavePendingUsageAsync();

        // Assert
        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        var mayUsage = Assert.Single(project.Usage, u => u.Date.Equals(mayUtc));
        Assert.Equal((15_000, 11), (mayUsage.Limit, mayUsage.Total));
    }

    [Fact]
    public async Task GetEventsLeftAsync_WhenMonthRollsOver_IgnoresLastBucketOfPreviousMonth()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2015, 2, 28, 23, 57, 0, DateTimeKind.Utc));
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 750);
        int eventsLeftInFebruary = await _usageService.GetEventsLeftAsync(organization.Id);

        // Act
        TimeProvider.Advance(TimeSpan.FromMinutes(4));
        int eventsLeftBeforeSave = await _usageService.GetEventsLeftAsync(organization.Id);
        var usageBeforeSave = await _usageService.GetUsageAsync(organization.Id);
        await _usageService.SavePendingUsageAsync();
        int eventsLeftAfterSave = await _usageService.GetEventsLeftAsync(organization.Id);

        // Assert
        Assert.Equal(0, eventsLeftInFebruary);
        Assert.Equal(750, eventsLeftBeforeSave);
        Assert.Equal(0, usageBeforeSave.CurrentUsage.Total);
        Assert.Equal(750, eventsLeftAfterSave);
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.Equal(750, Assert.Single(organization!.Usage).Total);
    }

    [Fact]
    public async Task SavePendingUsageAsync_WhenMonthRollsOver_SavesEachMonthSeparately()
    {
        // Arrange
        var februaryUtc = new DateTime(2015, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var marchUtc = new DateTime(2015, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        TimeProvider.SetUtcNow(marchUtc.SubtractMinutes(3));
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 750);
        TimeProvider.SetUtcNow(marchUtc.AddMinutes(1));
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 10);

        // Act
        var organizationUsageBeforeSave = await _usageService.GetUsageAsync(organization.Id);
        var projectUsageBeforeSave = await _usageService.GetUsageAsync(organization.Id, project.Id);
        await _usageService.SavePendingUsageAsync();
        int eventsLeftAfterFebruarySave = await _usageService.GetEventsLeftAsync(organization.Id);
        TimeProvider.SetUtcNow(marchUtc.AddMinutes(6));
        await _usageService.SavePendingUsageAsync();
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        project = await _projectRepository.GetByIdAsync(project.Id);

        // Assert
        Assert.Equal(10, organizationUsageBeforeSave.CurrentUsage.Total);
        Assert.Equal(10, projectUsageBeforeSave.CurrentUsage.Total);
        Assert.Equal(740, eventsLeftAfterFebruarySave);
        Assert.NotNull(organization);
        Assert.NotNull(project);
        Assert.Equal([(februaryUtc, 750), (marchUtc, 10)], organization.Usage.OrderBy(u => u.Date).Select(u => (u.Date, u.Total)));
        Assert.Equal([(februaryUtc, 750), (marchUtc, 10)], project.Usage.OrderBy(u => u.Date).Select(u => (u.Date, u.Total)));
    }

    [Fact]
    public async Task SavePendingUsageAsync_WhenSaveIsHoursLateAfterMonthRollsOver_SavesEachMonthSeparately()
    {
        // Arrange
        var februaryUtc = new DateTime(2015, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var marchUtc = new DateTime(2015, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        TimeProvider.SetUtcNow(marchUtc.SubtractHours(2));
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        await _usageService.SavePendingUsageAsync();
        foreach (var (minutesFromMonthStart, eventCount) in new[] { (-90, 100), (-3, 20), (1, 3), (90, 7) })
        {
            TimeProvider.SetUtcNow(marchUtc.AddMinutes(minutesFromMonthStart));
            await _usageService.IncrementTotalAsync(organization.Id, project.Id, eventCount);
        }

        // Act
        TimeProvider.SetUtcNow(marchUtc.AddHours(2));
        var organizationUsageBeforeSave = await _usageService.GetUsageAsync(organization.Id);
        var projectUsageBeforeSave = await _usageService.GetUsageAsync(organization.Id, project.Id);
        await _usageService.SavePendingUsageAsync();
        var organizationUsageAfterSave = await _usageService.GetUsageAsync(organization.Id);
        var projectUsageAfterSave = await _usageService.GetUsageAsync(organization.Id, project.Id);
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        project = await _projectRepository.GetByIdAsync(project.Id);

        // Assert
        Assert.Equal(10, organizationUsageBeforeSave.CurrentUsage.Total);
        Assert.Equal(10, projectUsageBeforeSave.CurrentUsage.Total);
        Assert.Equal(10, organizationUsageAfterSave.CurrentUsage.Total);
        Assert.Equal(10, projectUsageAfterSave.CurrentUsage.Total);
        Assert.NotNull(organization);
        Assert.NotNull(project);
        Assert.Equal([(februaryUtc, 120), (marchUtc, 10)], organization.Usage.OrderBy(u => u.Date).Select(u => (u.Date, u.Total)));
        Assert.Equal([(februaryUtc, 120), (marchUtc, 10)], project.Usage.OrderBy(u => u.Date).Select(u => (u.Date, u.Total)));
    }

    [Fact]
    public async Task CanGetEventsLeft()
    {
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        int eventsLeftInBucket = await _usageService.GetEventsLeftAsync(organization.Id);
        Assert.InRange(eventsLeftInBucket, 1, 750);
        Assert.Empty(organization.Usage);
        Assert.Empty(organization.UsageHours);

        await _usageService.IncrementTotalAsync(organization.Id, project.Id, eventsLeftInBucket);

        int eventsLeft = await _usageService.GetEventsLeftAsync(organization.Id);
        Assert.Equal(0, eventsLeft);

        // move clock forward past current time bucket
        TimeProvider.Advance(TimeSpan.FromMinutes(5));

        eventsLeft = await _usageService.GetEventsLeftAsync(organization.Id);
        Assert.Equal(0, eventsLeft);
    }

    [Fact]
    public async Task IncrementTotalAsync_WhenHourlyLimitCrosses_PublishesAfterThrottleStateIsSet()
    {
        // Arrange
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        int eventsLeftInBucket = await _usageService.GetEventsLeftAsync(organization.Id);
        var throttleState = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageBus = GetService<IMessageBus>();
        await messageBus.SubscribeAsync<PlanOverage>(async overage =>
        {
            if (overage.OrganizationId != organization.Id || !overage.IsHourly)
            {
                return;
            }

            var usage = await _usageService.GetUsageAsync(organization.Id);
            throttleState.TrySetResult(usage.IsThrottled);
        }, TestCancellationToken);

        // Act
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, eventsLeftInBucket);

        // Assert
        Assert.True(await throttleState.Task.WaitAsync(TimeSpan.FromSeconds(5), TestCancellationToken));
    }

    [Fact]
    public async Task IncrementTotalAsync_WhenHourlyOveragePublicationFails_RetriesDuringPendingUsageSave()
    {
        // Arrange
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        int eventsLeftInBucket = await _usageService.GetEventsLeftAsync(organization.Id);
        var cache = GetService<ICacheClient>();
        var messageBus = GetService<IMessageBus>();
        var publisher = new FailOnceHourlyPlanOveragePublisher(messageBus);
        var usageService = new UsageService(
            _organizationRepository,
            _projectRepository,
            cache,
            publisher,
            _notificationService,
            TimeProvider,
            GetService<ILoggerFactory>());
        var published = new AsyncCountdownEvent(1);
        await messageBus.SubscribeAsync<PlanOverage>(overage =>
        {
            if (overage.OrganizationId == organization.Id && overage.IsHourly)
                published.Signal();
        }, TestCancellationToken);

        int bucket = TimeProvider.GetUtcNow().UtcDateTime.Floor(TimeSpan.FromMinutes(5)).ToEpoch();
        string pendingPublicationKey = $"usage:{bucket}:{organization.Id}:hourly-overage-pending";

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() => usageService.IncrementTotalAsync(organization.Id, project.Id, eventsLeftInBucket));

        // Assert
        Assert.True((await cache.GetAsync<bool>(pendingPublicationKey)).Value);

        TimeProvider.Advance(TimeSpan.FromMinutes(10));
        await usageService.SavePendingUsageAsync();
        await published.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, publisher.HourlyAttempts);
        Assert.False((await cache.GetAsync<bool>(pendingPublicationKey)).HasValue);
    }

    [Fact]
    public async Task CanIncrementOverageUsageAsync()
    {
        var messageBus = GetService<IMessageBus>();

        var countdown = new AsyncCountdownEvent(2);
        await messageBus.SubscribeAsync<PlanOverage>(po =>
        {
            _logger.LogInformation("Plan Overage for {Organization} (Hourly: {IsHourly})", po.OrganizationId, po.IsHourly);
            countdown.Signal();
        }, TestCancellationToken);

        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        int eventsLeftInBucket = await _usageService.GetEventsLeftAsync(organization.Id);
        Assert.InRange(eventsLeftInBucket, 1, 750);
        Assert.Empty(organization.Usage);
        Assert.Empty(organization.UsageHours);

        await _usageService.IncrementTotalAsync(organization.Id, project.Id, eventsLeftInBucket + 1);
        await countdown.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, countdown.CurrentCount);

        await _usageService.IncrementBlockedAsync(organization.Id, project.Id, 1);

        int eventsLeft = await _usageService.GetEventsLeftAsync(organization.Id);
        Assert.Equal(0, eventsLeft);

        // move clock forward so that pending usages are saved
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        await _usageService.SavePendingUsageAsync();
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        var overage = organization.UsageHours.Single();
        Assert.Equal(eventsLeftInBucket + 1, overage.Total);
        Assert.Equal(1, overage.Blocked);
        Assert.Equal(0, overage.TooBig);

        var usage = organization.Usage.Single();
        Assert.Equal(organization.MaxEventsPerMonth, usage.Limit);
        Assert.Equal(eventsLeftInBucket + 1, usage.Total);
        Assert.Equal(1, usage.Blocked);
        Assert.Equal(0, usage.TooBig);

        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        overage = project.UsageHours.Single();
        Assert.Equal(eventsLeftInBucket + 1, overage.Total);
        Assert.Equal(1, overage.Blocked);
        Assert.Equal(0, overage.TooBig);

        usage = project.Usage.Single();
        Assert.Equal(eventsLeftInBucket + 1, usage.Total);
        Assert.Equal(1, usage.Blocked);
        Assert.Equal(0, usage.TooBig);

        await _usageService.IncrementBlockedAsync(organization.Id, project.Id, 1000);

        // move clock forward so that pending usages are saved
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        await _usageService.SavePendingUsageAsync();
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        overage = organization.UsageHours.Single();
        Assert.Equal(eventsLeftInBucket + 1, overage.Total);
        Assert.Equal(1001, overage.Blocked);
        Assert.Equal(0, overage.TooBig);

        usage = organization.Usage.Single();
        Assert.Equal(organization.MaxEventsPerMonth, usage.Limit);
        Assert.Equal(eventsLeftInBucket + 1, usage.Total);
        Assert.Equal(1001, usage.Blocked);
        Assert.Equal(0, usage.TooBig);

        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        overage = project.UsageHours.Single();
        Assert.Equal(eventsLeftInBucket + 1, overage.Total);
        Assert.Equal(1001, overage.Blocked);
        Assert.Equal(0, overage.TooBig);

        usage = project.Usage.Single();
        Assert.Equal(eventsLeftInBucket + 1, usage.Total);
        Assert.Equal(1001, usage.Blocked);
        Assert.Equal(0, usage.TooBig);
    }

    [Fact]
    public async Task CanIncrementBlockedAsync()
    {
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        await _usageService.IncrementBlockedAsync(organization.Id, project.Id);

        // move clock forward so that pending usages are saved
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        await _usageService.SavePendingUsageAsync();
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        Assert.Single(organization.UsageHours);
        var usage = organization.Usage.Single();
        Assert.Equal(organization.MaxEventsPerMonth, usage.Limit);
        Assert.Equal(0, usage.Total);
        Assert.Equal(1, usage.Blocked);
        Assert.Equal(0, usage.TooBig);
        Assert.Equal(0, usage.Deleted);
        var overage = organization.UsageHours.Single();
        Assert.Equal(0, overage.Total);
        Assert.Equal(1, overage.Blocked);
        Assert.Equal(0, overage.TooBig);
        Assert.Equal(0, overage.Deleted);

        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        Assert.Single(project.UsageHours);

        usage = project.Usage.Single();
        Assert.Equal(0, usage.Total);
        Assert.Equal(1, usage.Blocked);
        Assert.Equal(0, usage.TooBig);
        Assert.Equal(0, usage.Deleted);

        overage = project.UsageHours.Single();
        Assert.Equal(0, overage.Total);
        Assert.Equal(1, overage.Blocked);
        Assert.Equal(0, overage.TooBig);
        Assert.Equal(0, overage.Deleted);
    }

    [Fact]
    public async Task CanIncrementDiscardedAsync()
    {
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        await _usageService.IncrementDiscardedAsync(organization.Id, project.Id);

        // move clock forward so that pending usages are saved
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        await _usageService.SavePendingUsageAsync();
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        Assert.Single(organization.UsageHours);
        var usage = organization.Usage.Single();
        Assert.Equal(organization.MaxEventsPerMonth, usage.Limit);
        Assert.Equal(0, usage.Total);
        Assert.Equal(1, usage.Discarded);
        Assert.Equal(0, usage.TooBig);
        Assert.Equal(0, usage.Deleted);
        var overage = organization.UsageHours.Single();
        Assert.Equal(0, overage.Total);
        Assert.Equal(1, overage.Discarded);
        Assert.Equal(0, overage.TooBig);
        Assert.Equal(0, overage.Deleted);

        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        Assert.Single(project.UsageHours);

        usage = project.Usage.Single();
        Assert.Equal(0, usage.Total);
        Assert.Equal(1, usage.Discarded);
        Assert.Equal(0, usage.TooBig);
        Assert.Equal(0, usage.Deleted);

        overage = project.UsageHours.Single();
        Assert.Equal(0, overage.Total);
        Assert.Equal(1, overage.Discarded);
        Assert.Equal(0, overage.TooBig);
        Assert.Equal(0, overage.Deleted);
    }

    [Fact]
    public async Task CanIncrementTooBigAsync()
    {
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        await _usageService.IncrementTooBigAsync(organization.Id, project.Id);

        // move clock forward so that pending usages are saved
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        await _usageService.SavePendingUsageAsync();
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        Assert.Single(organization.UsageHours);
        var usage = organization.Usage.Single();
        Assert.Equal(organization.MaxEventsPerMonth, usage.Limit);
        Assert.Equal(0, usage.Total);
        Assert.Equal(0, usage.Blocked);
        Assert.Equal(1, usage.TooBig);
        Assert.Equal(0, usage.Deleted);

        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        Assert.Single(project.UsageHours);
        usage = project.Usage.Single();
        Assert.Equal(0, usage.Total);
        Assert.Equal(0, usage.Blocked);
        Assert.Equal(1, usage.TooBig);
        Assert.Equal(0, usage.Deleted);
    }

    [Fact]
    public async Task IncrementDeletedAsync_WithProjectId_PersistsOrgAndProjectUsage()
    {
        // Arrange
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        // Act
        await _usageService.IncrementDeletedAsync(organization.Id, project.Id, 5);
        TimeProvider.Advance(TimeSpan.FromMinutes(10));
        await _usageService.SavePendingUsageAsync();

        // Assert
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        Assert.Single(organization.UsageHours);
        var usage = organization.Usage.Single();
        Assert.Equal(organization.MaxEventsPerMonth, usage.Limit);
        Assert.Equal(0, usage.Total);
        Assert.Equal(0, usage.Blocked);
        Assert.Equal(0, usage.TooBig);
        Assert.Equal(0, usage.Discarded);
        Assert.Equal(5, usage.Deleted);
        var hourUsage = organization.UsageHours.Single();
        Assert.Equal(0, hourUsage.Total);
        Assert.Equal(0, hourUsage.Blocked);
        Assert.Equal(0, hourUsage.TooBig);
        Assert.Equal(0, hourUsage.Discarded);
        Assert.Equal(5, hourUsage.Deleted);

        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        Assert.Single(project.UsageHours);
        usage = project.Usage.Single();
        Assert.Equal(0, usage.Total);
        Assert.Equal(0, usage.Blocked);
        Assert.Equal(0, usage.TooBig);
        Assert.Equal(0, usage.Discarded);
        Assert.Equal(5, usage.Deleted);
        hourUsage = project.UsageHours.Single();
        Assert.Equal(0, hourUsage.Total);
        Assert.Equal(0, hourUsage.Blocked);
        Assert.Equal(0, hourUsage.TooBig);
        Assert.Equal(0, hourUsage.Discarded);
        Assert.Equal(5, hourUsage.Deleted);
    }

    [Fact]
    public async Task IncrementDeletedAsync_WithoutProjectId_OnlyIncrementsOrgUsage()
    {
        // Arrange
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        // Act
        await _usageService.IncrementDeletedAsync(organization.Id, null, 10);
        TimeProvider.Advance(TimeSpan.FromMinutes(10));
        await _usageService.SavePendingUsageAsync();

        // Assert
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        Assert.Single(organization.UsageHours);
        var usage = organization.Usage.Single();
        Assert.Equal(10, usage.Deleted);
        Assert.Equal(0, usage.Total);

        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        Assert.Empty(project.Usage);
    }

    [Fact]
    public async Task IncrementDeletedAsync_LargeCount_DoesNotReduceEventsLeft()
    {
        // Arrange
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        int eventsLeftBefore = await _usageService.GetEventsLeftAsync(organization.Id);

        // Act
        await _usageService.IncrementDeletedAsync(organization.Id, project.Id, 100);

        // Assert
        int eventsLeftAfter = await _usageService.GetEventsLeftAsync(organization.Id);
        Assert.Equal(eventsLeftBefore, eventsLeftAfter);
    }

    [Fact]
    public async Task IncrementDeletedAsync_MultipleCalls_AccumulatesCorrectly()
    {
        // Arrange
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        // Act
        await _usageService.IncrementDeletedAsync(organization.Id, project.Id, 3);
        await _usageService.IncrementDeletedAsync(organization.Id, project.Id, 7);
        TimeProvider.Advance(TimeSpan.FromMinutes(10));
        await _usageService.SavePendingUsageAsync();

        // Assert
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.NotNull(organization);
        var usage = organization.Usage.Single();
        Assert.Equal(10, usage.Deleted);

        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        usage = project.Usage.Single();
        Assert.Equal(10, usage.Deleted);
    }

    [Fact]
    public async Task GetUsageAsync_PendingDeleted_IncludesInCurrentUsage()
    {
        // Arrange
        var organization = await _organizationRepository.AddAsync(new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id }, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());

        // Act
        await _usageService.IncrementDeletedAsync(organization.Id, project.Id, 5);

        // Assert
        var usageResponse = await _usageService.GetUsageAsync(organization.Id);
        Assert.Equal(5, usageResponse.CurrentUsage.Deleted);
        Assert.Equal(5, usageResponse.CurrentHourUsage.Deleted);

        var projectUsageResponse = await _usageService.GetUsageAsync(organization.Id, project.Id);
        Assert.Equal(5, projectUsageResponse.CurrentUsage.Deleted);
        Assert.Equal(5, projectUsageResponse.CurrentHourUsage.Deleted);
    }

    [Fact]
    public async Task GetUsageAsync_SavedAndPendingUsage_AddsEveryCounter()
    {
        // Arrange
        var (organization, project) = await AddOrganizationAndProjectAsync();
        await IncrementAllAsync(organization.Id, project.Id, 1);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.SavePendingUsageAsync();

        // The usage of these four buckets is not saved yet.
        for (int bucket = 0; bucket < 4; bucket++)
        {
            await IncrementAllAsync(organization.Id, project.Id, 10);
            if (bucket < 3)
                TimeProvider.Advance(TimeSpan.FromMinutes(5));
        }

        // Act
        var organizationUsage = await _usageService.GetUsageAsync(organization.Id);
        var projectUsage = await _usageService.GetUsageAsync(organization.Id, project.Id);

        // Assert
        foreach (var usage in new[] { organizationUsage, projectUsage })
        {
            Assert.False(usage.IsThrottled);
            Assert.Equal((41, 82, 123, 5, 164), (usage.CurrentUsage.Total, usage.CurrentUsage.Blocked, usage.CurrentUsage.Discarded, usage.CurrentUsage.TooBig, usage.CurrentUsage.Deleted));
            Assert.Equal((41, 82, 123, 5, 164), (usage.CurrentHourUsage.Total, usage.CurrentHourUsage.Blocked, usage.CurrentHourUsage.Discarded, usage.CurrentHourUsage.TooBig, usage.CurrentHourUsage.Deleted));
        }
    }

    [Fact]
    public async Task GetUsageAsync_NothingSavedYet_AddsCurrentAndPreviousBucket()
    {
        // Arrange
        var (organization, project) = await AddOrganizationAndProjectAsync();
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 1);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 10);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 100);

        // Act
        var organizationUsage = await _usageService.GetUsageAsync(organization.Id);
        var projectUsage = await _usageService.GetUsageAsync(organization.Id, project.Id);

        // Assert
        Assert.Equal(110, organizationUsage.CurrentUsage.Total);
        Assert.Equal(110, projectUsage.CurrentUsage.Total);
    }

    [Fact]
    public async Task GetUsageAsync_WhenMonthRollsOver_IgnoresBucketsOfPreviousMonth()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2015, 2, 28, 23, 55, 0, DateTimeKind.Utc));
        var (organization, project) = await AddOrganizationAndProjectAsync();
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 10);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 1);

        // Act
        var organizationUsage = await _usageService.GetUsageAsync(organization.Id);
        var projectUsage = await _usageService.GetUsageAsync(organization.Id, project.Id);

        // Assert
        Assert.Equal(1, organizationUsage.CurrentUsage.Total);
        Assert.Equal(1, projectUsage.CurrentUsage.Total);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(TestConstants.ProjectId)]
    public async Task GetUsageAsync_MissingOrganizationOrProject_Throws(string? projectId)
    {
        // Arrange
        string missingId = projectId ?? TestConstants.OrganizationId;

        // Act
        var exception = await Assert.ThrowsAsync<UsageServiceException>(() => _usageService.GetUsageAsync(TestConstants.OrganizationId, projectId));

        // Assert
        Assert.Contains(missingId, exception.Message);
    }

    [Fact]
    public async Task SavePendingUsageAsync_AlreadySavedInThisBucket_KeepsCurrentBucketPending()
    {
        // Arrange
        var (organization, project) = await AddOrganizationAndProjectAsync();
        await _usageService.SavePendingUsageAsync();
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 10);

        // Act
        await _usageService.SavePendingUsageAsync();

        // Assert
        var savedOrganization = await _organizationRepository.GetByIdAsync(organization.Id);
        var savedProject = await _projectRepository.GetByIdAsync(project.Id);
        Assert.Empty(savedOrganization!.Usage);
        Assert.Empty(savedProject!.Usage);
        Assert.Equal(10, (await _usageService.GetUsageAsync(organization.Id)).CurrentUsage.Total);
    }

    [Fact]
    public async Task HandleOrganizationChangeAsync_SameLimit_KeepsOverageNotificationSentMarker()
    {
        // Arrange
        var (organization, _) = await AddOrganizationAndProjectAsync();
        await SetMonthlySentMarkerAsync(organization.Id);

        // Act
        await _usageService.HandleOrganizationChangeAsync(organization, organization);

        // Assert
        Assert.True(await MonthlySentMarkerExistsAsync(organization.Id));
    }

    [Fact]
    public async Task HandleOrganizationChangeAsync_LimitChanges_ReplacesCachedLimit()
    {
        // Arrange
        var (organization, _) = await AddOrganizationAndProjectAsync();
        int limitBeforeChange = await _usageService.GetMaxEventsPerMonthAsync(organization.Id);
        var modified = await _organizationRepository.GetByIdAsync(organization.Id);
        modified!.MaxEventsPerMonth = 1000;
        await _organizationRepository.SaveAsync(modified, o => o.ImmediateConsistency().Cache());

        // Act
        await _usageService.HandleOrganizationChangeAsync(modified, organization);

        // Assert
        Assert.Equal(750, limitBeforeChange);
        Assert.Equal(1000, await _usageService.GetMaxEventsPerMonthAsync(organization.Id));
    }

    [Theory]
    [InlineData(750, 600, true)]
    [InlineData(-1, 600, true)]
    [InlineData(750, 499, false)]
    public async Task HandleOrganizationChangeAsync_LimitDecreases_ThrottlesWhenBucketIsOverNewLimit(int originalLimit, int eventCount, bool isThrottled)
    {
        // Arrange
        var (organization, project) = await AddOrganizationAndProjectAsync(originalLimit);
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, eventCount);
        var usageBeforeChange = await _usageService.GetUsageAsync(organization.Id);
        var modified = new Organization { Id = organization.Id, Name = organization.Name, PlanId = organization.PlanId, MaxEventsPerMonth = 500 };

        // Act
        await _usageService.HandleOrganizationChangeAsync(modified, organization);

        // Assert
        Assert.False(usageBeforeChange.IsThrottled);
        var usage = await _usageService.GetUsageAsync(organization.Id);
        Assert.Equal(isThrottled, usage.IsThrottled);
    }

    [Theory]
    [InlineData(-1, 0, 13, Int32.MaxValue)]
    [InlineData(750, 750, 13, 0)]
    [InlineData(10_000, 0, 13, 22)]
    [InlineData(10_000, 0, 28, 10_000)]
    public async Task GetEventsLeftAsync_LimitAndSavedUsage_ReturnsEventsLeftInBucket(int limit, int savedTotal, int day, int expectedEventsLeft)
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2015, 2, day, 0, 5, 0, DateTimeKind.Utc));
        var (organization, _) = await AddOrganizationAndProjectAsync(limit, savedTotal);

        // Act
        int eventsLeft = await _usageService.GetEventsLeftAsync(organization.Id);

        // Assert
        Assert.Equal(expectedEventsLeft, eventsLeft);
    }

    [Fact]
    public async Task GetEventsLeftAsync_MonthTotalNotCached_CountsSavedAndPendingEvents()
    {
        // Arrange
        var (organization, project) = await AddOrganizationAndProjectAsync(750, 100);
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 400);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 250);

        // Act
        int eventsLeft = await _usageService.GetEventsLeftAsync(organization.Id);

        // Assert
        Assert.Equal(0, eventsLeft);
    }

    [Fact]
    public async Task GetEventsLeftAsync_WhenUsageIsSavedWhileLoadingOrganization_CountsEventsOnce()
    {
        // Arrange
        var (organization, project) = await AddOrganizationAndProjectAsync();
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, 400);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));

        var repository = new Mock<IOrganizationRepository>(MockBehavior.Strict);
        repository.Setup(r => r.GetByIdAsync(It.IsAny<Id>(), It.IsAny<CommandOptionsDescriptor<Organization>>()))
            .Returns(async (Id id, CommandOptionsDescriptor<Organization>? options) =>
            {
                await _usageService.SavePendingUsageAsync();
                return await _organizationRepository.GetByIdAsync(id, options);
            });
        var cache = GetService<ICacheClient>();
        var publisher = GetService<IMessagePublisher>();
        var usageService = new UsageService(repository.Object, _projectRepository, cache, publisher, _notificationService, TimeProvider, Log);

        // Act
        int eventsLeft = await usageService.GetEventsLeftAsync(organization.Id);

        // Assert
        Assert.Equal(750, eventsLeft);
        repository.VerifyAll();
    }

    [Fact]
    public async Task GetEventsLeftAsync_MissingOrganization_Throws()
    {
        // Arrange
        const string missingId = TestConstants.OrganizationId;

        // Act
        var exception = await Assert.ThrowsAsync<UsageServiceException>(() => _usageService.GetEventsLeftAsync(missingId));

        // Assert
        Assert.Contains(missingId, exception.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task IncrementAsync_NoEvents_ChangesNothing(int eventCount)
    {
        // Arrange
        var (organization, project) = await AddOrganizationAndProjectAsync();

        // Act
        await _usageService.IncrementTotalAsync(organization.Id, project.Id, eventCount);
        await _usageService.IncrementBlockedAsync(organization.Id, project.Id, eventCount);
        await _usageService.IncrementDiscardedAsync(organization.Id, project.Id, eventCount);
        await _usageService.IncrementDeletedAsync(organization.Id, project.Id, eventCount);
        await _usageService.RecordAssistantUsageAsync(organization.Id, new AssistantUsageIncrement());
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.SavePendingUsageAsync();

        // Assert
        var savedOrganization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.Empty(savedOrganization!.Usage);
        Assert.Empty(savedOrganization.AssistantUsage);
    }

    [Fact]
    public async Task IncrementAsync_WithoutProject_CountsOrganizationOnce()
    {
        // Arrange
        var (organization, _) = await AddOrganizationAndProjectAsync();

        // Act
        await _usageService.IncrementBlockedAsync(organization.Id, null, 2);
        await _usageService.IncrementTooBigAsync(organization.Id, null);

        // Assert
        var usage = await _usageService.GetUsageAsync(organization.Id);
        Assert.Equal((2, 1), (usage.CurrentUsage.Blocked, usage.CurrentUsage.TooBig));
    }

    [Fact]
    public async Task SavePendingUsageAsync_MissingOrganization_SavesProjectUsage()
    {
        // Arrange
        var project = await _projectRepository.AddAsync(new Project
        {
            Name = "Test",
            OrganizationId = TestConstants.OrganizationId,
            NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks
        }, o => o.ImmediateConsistency().Cache());
        await _usageService.IncrementTotalAsync(project.OrganizationId, project.Id, 10);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));

        // Act
        await _usageService.SavePendingUsageAsync();

        // Assert
        project = await _projectRepository.GetByIdAsync(project.Id);
        Assert.NotNull(project);
        Assert.Equal(10, Assert.Single(project.Usage).Total);
    }

    [Fact]
    public async Task SavePendingUsageAsync_AlreadySavedUsage_AddsToCurrentMonthOnly()
    {
        // Arrange
        var organization = new Organization { Name = "Test", MaxEventsPerMonth = 750, PlanId = _plans.SmallPlan.Id };
        organization.Usage.Add(new UsageInfo { Date = new DateTime(2014, 3, 1, 0, 0, 0, DateTimeKind.Utc), Total = 700 });
        organization = await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        await _usageService.IncrementTotalAsync(organization.Id, TestConstants.ProjectId, 10);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));
        await _usageService.SavePendingUsageAsync();
        await _usageService.IncrementTotalAsync(organization.Id, TestConstants.ProjectId, 5);
        TimeProvider.Advance(TimeSpan.FromMinutes(5));

        // Act
        await _usageService.SavePendingUsageAsync();

        // Assert
        organization = await _organizationRepository.GetByIdAsync(organization.Id);
        Assert.Equal(15, organization!.GetCurrentUsage(TimeProvider).Total);
    }

    [Fact]
    public async Task AssistantUsage_NoTokensForPreviousMonth_OnlyAddsCurrentMonth()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2015, 3, 1, 0, 1, 0, DateTimeKind.Utc));
        var (organization, _) = await AddOrganizationAndProjectAsync();
        await _usageService.RecordAssistantUsageAsync(organization.Id, new AssistantUsageIncrement
        {
            ProviderUsageDateUtc = new DateTime(2015, 2, 28, 23, 59, 0, DateTimeKind.Utc),
            Turns = 1
        });
        TimeProvider.Advance(TimeSpan.FromMinutes(5));

        // Act
        await _usageService.SavePendingUsageAsync();

        // Assert
        organization = (await _organizationRepository.GetByIdAsync(organization.Id))!;
        var usage = Assert.Single(organization.AssistantUsage);
        Assert.Equal(new DateTime(2015, 3, 1, 0, 0, 0, DateTimeKind.Utc), usage.Date);
        Assert.Equal(1, usage.Turns);
    }

    private async Task<(Organization Organization, Project Project)> AddOrganizationAndProjectAsync(int maxEventsPerMonth = 750, int savedTotal = 0)
    {
        var organization = new Organization { Name = "Test", MaxEventsPerMonth = maxEventsPerMonth, PlanId = _plans.SmallPlan.Id };
        if (savedTotal > 0)
            organization.GetCurrentUsage(TimeProvider).Total = savedTotal;

        organization = await _organizationRepository.AddAsync(organization, o => o.ImmediateConsistency().Cache());
        var project = await _projectRepository.AddAsync(new Project { Name = "Test", OrganizationId = organization.Id, NextSummaryEndOfDayTicks = TimeProvider.GetUtcNow().UtcDateTime.Ticks }, o => o.ImmediateConsistency().Cache());
        return (organization, project);
    }

    private async Task IncrementAllAsync(string organizationId, string projectId, int eventCount)
    {
        await _usageService.IncrementTotalAsync(organizationId, projectId, eventCount);
        await _usageService.IncrementBlockedAsync(organizationId, projectId, eventCount * 2);
        await _usageService.IncrementDiscardedAsync(organizationId, projectId, eventCount * 3);
        await _usageService.IncrementTooBigAsync(organizationId, projectId);
        await _usageService.IncrementDeletedAsync(organizationId, projectId, eventCount * 4);
    }

    private sealed class FailOnceHourlyPlanOveragePublisher(IMessagePublisher inner) : IMessagePublisher
    {
        private int _hourlyAttempts;

        public int HourlyAttempts => _hourlyAttempts;

        public Task PublishAsync(Type messageType, object message, MessageOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (message is PlanOverage { IsHourly: true } && Interlocked.Increment(ref _hourlyAttempts) == 1)
                return Task.FromException(new InvalidOperationException("Simulated hourly overage publication failure."));

            return inner.PublishAsync(messageType, message, options, cancellationToken);
        }
    }
}
