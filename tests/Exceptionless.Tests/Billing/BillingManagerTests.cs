using Exceptionless.Core.Billing;
using Exceptionless.Core.Configuration;
using Exceptionless.Core.Models;
using Exceptionless.Web.Models;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Exceptionless.Tests.Billing;

public class BillingManagerTests : TestWithServices
{
    private readonly BillingManager _billingManager;
    private readonly BillingPlans _plans;

    public BillingManagerTests(ITestOutputHelper output) : base(output)
    {
        _billingManager = GetService<BillingManager>();
        _plans = GetService<BillingPlans>();
    }

    [Fact]
    public void ApplyBillingPlanAndApplyBonus_QuietLastMonth_RecordOutgoingLimit()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization
        {
            CreatedUtc = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            PlanId = _plans.SmallPlan.Id,
            MaxEventsPerMonth = _plans.SmallPlan.MaxEventsPerMonth
        };

        // Act
        _billingManager.ApplyBonus(organization, 5_000, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc));

        // Assert
        Assert.Equal([(5, 15_000), (6, 20_000)], GetRecordedLimits(organization));

        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 8, 15, 0, 0, 0, DateTimeKind.Utc));

        // Act
        _billingManager.ApplyBillingPlan(organization, _plans.FreePlan);

        // Assert
        Assert.Equal([(5, 15_000), (6, 20_000), (7, 20_000), (8, 8_000)], GetRecordedLimits(organization));
    }

    [Fact]
    public void ApplyBillingPlan_BonusEndedThisMonth_DoesNotRecordLastMonthWithoutBonus()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 4, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization
        {
            CreatedUtc = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
            PlanId = _plans.SmallPlan.Id,
            MaxEventsPerMonth = _plans.SmallPlan.MaxEventsPerMonth
        };
        _billingManager.ApplyBonus(organization, 5_000, new DateTime(2026, 6, 1, 5, 0, 0, DateTimeKind.Utc));
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));

        // Act
        _billingManager.ApplyBillingPlan(organization, _plans.FreePlan);

        // Assert: May still had the bonus, so its limit is read from April's record.
        Assert.Equal([(4, 20_000), (6, 3_000)], GetRecordedLimits(organization));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    public void ApplyBillingPlan_BonusEndedMonthsAgo_KeepsBaseLimitInHistory(int bonusEndDay)
    {
        // Arrange
        var organization = CreateOrganizationWithBonusEndedInMarch(bonusEndDay);
        var historyBeforeChange = GetLimitHistory(organization);

        // Act
        _billingManager.ApplyBillingPlan(organization, _plans.MediumPlan);

        // Assert
        Assert.Equal((4, 15_000), historyBeforeChange[3]);
        Assert.Equal([.. historyBeforeChange.Take(5), (6, 75_000)], GetLimitHistory(organization));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    public void ApplyBonus_BonusEndedMonthsAgo_KeepsBaseLimitInHistory(int bonusEndDay)
    {
        // Arrange
        var organization = CreateOrganizationWithBonusEndedInMarch(bonusEndDay);
        var historyBeforeChange = GetLimitHistory(organization);

        // Act
        _billingManager.ApplyBonus(organization, 10_000, new DateTime(2026, 7, 1, 5, 0, 0, DateTimeKind.Utc));

        // Assert
        Assert.Equal((4, 15_000), historyBeforeChange[3]);
        Assert.Equal([.. historyBeforeChange.Take(5), (6, 25_000)], GetLimitHistory(organization));
    }

    [Fact]
    public void ApplyBillingPlan_PlanChangedAfterBonusEnded_DoesNotRecordNewerLimit()
    {
        // Arrange: the plan changed in April, before outgoing limits were recorded.
        var organization = CreateOrganizationWithBonusEndedInMarch(bonusEndDay: 1);
        organization.MaxEventsPerMonth = _plans.MediumPlan.MaxEventsPerMonth;
        organization.Usage.Add(new UsageInfo { Date = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 75_000 });

        // Act
        _billingManager.ApplyBillingPlan(organization, _plans.FreePlan);

        // Assert
        Assert.Equal([(1, 20_000), (4, 75_000), (5, 75_000), (6, 3_000)], GetRecordedLimits(organization));
    }

    [Fact]
    public void ApplyBillingPlan_SameLimit_DoesNotRecordLastMonth()
    {
        // Arrange: plan maintenance reapplies the plan, which may have changed earlier this month.
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization
        {
            CreatedUtc = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            PlanId = _plans.SmallPlan.Id,
            MaxEventsPerMonth = _plans.SmallPlan.MaxEventsPerMonth
        };

        // Act
        _billingManager.ApplyBillingPlan(organization, _plans.SmallPlan);

        // Assert
        Assert.Equal([(6, 15_000)], GetRecordedLimits(organization));
    }

    [Fact]
    public void ApplyBillingPlan_OrganizationCreatedThisMonth_DoesNotRecordEarlierMonth()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization();
        _billingManager.ApplyBillingPlan(organization, _plans.FreePlan);
        organization.CreatedUtc = TimeProvider.GetUtcNow().UtcDateTime;

        // Act
        _billingManager.ApplyBillingPlan(organization, _plans.SmallPlan);

        // Assert
        Assert.Equal([(6, 15_000)], GetRecordedLimits(organization));
    }

    [Fact]
    public void GetBillingPlan()
    {
        Assert.Equal(_plans.FreePlan.Id, _billingManager.GetBillingPlan(_plans.FreePlan.Id)?.Id);
    }

    [Fact]
    public void GetBillingPlanByUpsellingRetentionPeriod()
    {
        var plan = _billingManager.GetBillingPlanByUpsellingRetentionPeriod(_plans.FreePlan.RetentionDays);
        Assert.NotNull(plan);
        Assert.Equal(_plans.SmallPlan.Id, plan.Id);
        Assert.Equal(_plans.SmallPlan.RetentionDays, plan.RetentionDays);

        plan = _billingManager.GetBillingPlanByUpsellingRetentionPeriod(_plans.SmallPlan.RetentionDays);
        Assert.NotNull(plan);
        Assert.Equal(_plans.MediumPlan.Id, plan.Id);
        Assert.Equal(_plans.MediumPlan.RetentionDays, plan.RetentionDays);

        plan = _billingManager.GetBillingPlanByUpsellingRetentionPeriod(_plans.MediumPlan.RetentionDays);
        Assert.NotNull(plan);
        Assert.Equal(_plans.LargePlan.Id, plan.Id);
        Assert.Equal(_plans.LargePlan.RetentionDays, plan.RetentionDays);

        plan = _billingManager.GetBillingPlanByUpsellingRetentionPeriod(_plans.LargePlan.RetentionDays);
        Assert.Null(plan);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task TryAcquireOrganizationLockAsync_InvalidOrganizationId_Throws(string? organizationId)
    {
        // Arrange
        Func<Task> acquireLock = async () =>
        {
            _ = await _billingManager.TryAcquireOrganizationLockAsync(organizationId!);
        };

        // Act
        var exception = await Record.ExceptionAsync(acquireLock);

        // Assert
        Assert.IsAssignableFrom<ArgumentException>(exception);
    }

    [Fact]
    public void SetStripeSubscriptionId_ChangedOwner_ResetsEventWatermark()
    {
        // Arrange
        var organization = new Organization
        {
            StripeSubscriptionId = "sub_old",
            StripeSubscriptionEventDate = DateTime.UtcNow
        };

        // Act
        _billingManager.SetStripeSubscriptionId(organization, "sub_new");

        // Assert
        Assert.Equal("sub_new", organization.StripeSubscriptionId);
        Assert.Null(organization.StripeSubscriptionEventDate);
    }

    [Fact]
    public void SetStripeSubscriptionId_UnchangedOwner_PreservesEventWatermark()
    {
        // Arrange
        var eventWatermarkUtc = DateTime.UtcNow;
        var organization = new Organization
        {
            StripeSubscriptionId = "sub_current",
            StripeSubscriptionEventDate = eventWatermarkUtc
        };

        // Act
        _billingManager.SetStripeSubscriptionId(organization, "sub_current");

        // Assert
        Assert.Equal(eventWatermarkUtc, organization.StripeSubscriptionEventDate);
    }

    [Fact]
    public void ReadFromConfiguration_NoTrialSettings_UsesFourteenDayTrialWithThreeDayReminder()
    {
        // Arrange
        var configuration = new ConfigurationBuilder().Build();

        // Act
        var options = BillingOptions.ReadFromConfiguration(configuration);

        // Assert
        Assert.Equal(14, options.TrialDays);
        Assert.Equal(3, options.TrialReminderDays);
    }

    [Fact]
    public void ApplyTrialPlan_DefaultOptions_EndsTrialInFourteenDays()
    {
        // Arrange
        var utcNow = new DateTime(2026, 10, 22, 12, 0, 0, DateTimeKind.Utc);
        TimeProvider.SetUtcNow(utcNow);
        var organization = new Organization { TrialReminderSentUtc = utcNow };

        // Act
        _billingManager.ApplyTrialPlan(organization);

        // Assert
        Assert.Equal(_plans.TrialPlan.Id, organization.PlanId);
        Assert.Equal(utcNow.AddDays(14), organization.TrialEndsUtc);
        Assert.Null(organization.TrialReminderSentUtc);
    }

    [Fact]
    public void ReadFromConfiguration_HostedBilling_EnablesTrialsWithoutAdditionalConfiguration()
    {
        // Arrange
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BaseURL"] = "http://localhost",
            ["StripeApiKey"] = "sk_test_local",
            ["AppMode"] = "Staging"
        }).Build();

        // Act
        var options = Exceptionless.Core.AppOptions.ReadFromConfiguration(config);

        // Assert
        Assert.True(options.StripeOptions.EnableBilling);
        Assert.Equal(14, options.BillingOptions.TrialDays);
    }

    /// <summary>
    /// The last event was received while the bonus was active: in January, or in March when the bonus ended later that month.
    /// </summary>
    private Organization CreateOrganizationWithBonusEndedInMarch(int bonusEndDay)
    {
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
        return new Organization
        {
            CreatedUtc = new DateTime(2025, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            PlanId = _plans.SmallPlan.Id,
            MaxEventsPerMonth = _plans.SmallPlan.MaxEventsPerMonth,
            BonusEventsPerMonth = 5_000,
            BonusExpiration = new DateTime(2026, 3, bonusEndDay, 5, 0, 0, DateTimeKind.Utc),
            Usage = [new UsageInfo { Date = new DateTime(2026, bonusEndDay == 1 ? 1 : 3, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 20_000 }]
        };
    }

    private List<(int Month, int Limit)> GetLimitHistory(Organization organization)
    {
        var viewOrganization = new ViewOrganization
        {
            MaxEventsPerMonth = organization.MaxEventsPerMonth,
            BonusEventsPerMonth = organization.BonusEventsPerMonth,
            BonusExpiration = organization.BonusExpiration,
            Usage = [.. organization.Usage]
        };
        viewOrganization.EnsureUsage(TimeProvider);
        return viewOrganization.Usage.Where(usage => usage.Date.Year == 2026).OrderBy(usage => usage.Date).Select(usage => (usage.Date.Month, usage.Limit)).ToList();
    }

    private static IEnumerable<(int Month, int Limit)> GetRecordedLimits(Organization organization) =>
        organization.Usage.OrderBy(usage => usage.Date).Select(usage => (usage.Date.Month, usage.Limit));
}
