using Exceptionless.Core.Billing;
using Exceptionless.Core.Configuration;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Models;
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ApplyBillingPlan_ExistingOrganization_AppliesPlanAndKeepsUsage(bool updateBillingPrice)
    {
        // Arrange
        var utcNow = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc);
        TimeProvider.SetUtcNow(utcNow);
        var user = new User { Id = TestConstants.UserId };
        var plan = _plans.MediumPlan;
        var organization = new Organization
        {
            BillingPrice = 1,
            MaxEventsPerMonth = 3_000,
            Usage =
            [
                new UsageInfo { Date = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 3_000, Total = 10 },
                new UsageInfo { Date = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 3_000, Total = 20 }
            ]
        };

        // Act
        _billingManager.ApplyBillingPlan(organization, plan, user, updateBillingPrice);

        // Assert
        Assert.Equal((plan.Id, plan.Name, plan.Description), (organization.PlanId, organization.PlanName, organization.PlanDescription));
        Assert.Equal((plan.MaxUsers, plan.MaxProjects, plan.RetentionDays), (organization.MaxUsers, organization.MaxProjects, organization.RetentionDays));
        Assert.Equal((plan.MaxEventsPerMonth, plan.HasPremiumFeatures), (organization.MaxEventsPerMonth, organization.HasPremiumFeatures));
        Assert.Equal((user.Id, utcNow), (organization.BillingChangedByUserId, organization.BillingChangeDate));
        Assert.Equal(updateBillingPrice ? plan.Price : 1, organization.BillingPrice);
        Assert.Equal([(5, 3_000, 10), (6, plan.MaxEventsPerMonth, 20)], organization.Usage.OrderBy(usage => usage.Date).Select(usage => (usage.Date.Month, usage.Limit, usage.Total)));
    }

    [Theory]
    [InlineData(15_000, 16, 20_000)]
    [InlineData(15_000, 15, 15_000)]
    [InlineData(15_000, null, 15_000)]
    [InlineData(-1, 16, -1)]
    public void ApplyBonus_ExistingOrganization_RecordsCurrentLimitAndKeepsUsage(int maxEventsPerMonth, int? expirationDay, int expectedLimit)
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
        DateTime? bonusExpirationUtc = expirationDay.HasValue ? new DateTime(2026, 6, expirationDay.Value, 0, 0, 0, DateTimeKind.Utc) : null;
        var organization = new Organization
        {
            MaxEventsPerMonth = maxEventsPerMonth,
            Usage =
            [
                new UsageInfo { Date = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 3_000, Total = 10 },
                new UsageInfo { Date = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 3_000, Total = 20 }
            ]
        };

        // Act
        _billingManager.ApplyBonus(organization, 5_000, bonusExpirationUtc);

        // Assert
        Assert.Equal((5_000, bonusExpirationUtc), (organization.BonusEventsPerMonth, organization.BonusExpiration));
        Assert.Equal([(5, 3_000, 10), (6, expectedLimit, 20)], organization.Usage.OrderBy(usage => usage.Date).Select(usage => (usage.Date.Month, usage.Limit, usage.Total)));
    }

    [Fact]
    public void ApplyBonus_NoUsageRecords_RecordsLastMonthWithoutBonus()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization { MaxEventsPerMonth = 15_000 };

        // Act
        _billingManager.ApplyBonus(organization, 5_000, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc));

        // Assert
        Assert.Equal([(5, 15_000), (6, 20_000)], GetRecordedLimits(organization));
    }

    [Fact]
    public void ApplyBillingPlan_BonusStillActive_RecordsLastMonthWithBonus()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 8, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization
        {
            MaxEventsPerMonth = 15_000,
            BonusEventsPerMonth = 5_000,
            BonusExpiration = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc),
            Usage = [new UsageInfo { Date = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 20_000 }]
        };

        // Act
        _billingManager.ApplyBillingPlan(organization, _plans.FreePlan);

        // Assert
        Assert.Equal([(6, 20_000), (7, 20_000), (8, 8_000)], GetRecordedLimits(organization));
    }

    [Theory]
    [InlineData(15_000, 3, 15_000, 15_000, 15_000)]
    [InlineData(15_000, 4, 20_000, 15_000, 15_000)]
    [InlineData(15_000, 6, 20_000, 20_000, 20_000)]
    [InlineData(-1, 6, -1, -1, -1)]
    public void ApplyBillingPlan_BonusEndedSinceLastRecord_RecordsLimitOfEachMonth(int maxEventsPerMonth, int bonusEndMonth, int marchLimit, int aprilLimit, int mayLimit)
    {
        // Arrange: the admin dialog ends a bonus at the administrator's local midnight, a few hours into the UTC month.
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization
        {
            MaxEventsPerMonth = maxEventsPerMonth,
            BonusEventsPerMonth = 5_000,
            BonusExpiration = new DateTime(2026, bonusEndMonth, 1, 5, 0, 0, DateTimeKind.Utc),
            Usage = [new UsageInfo { Date = new DateTime(2026, 2, 15, 0, 0, 0, DateTimeKind.Utc), Limit = 20_000 }]
        };

        // Act
        _billingManager.ApplyBillingPlan(organization, _plans.FreePlan);

        // Assert
        Assert.Equal([(2, 20_000), (3, marchLimit), (4, aprilLimit), (5, mayLimit), (6, 3_000)], GetRecordedLimits(organization));
    }

    [Theory]
    [InlineData(false, 5, false)]
    [InlineData(false, 5, true)]
    [InlineData(true, 5, false)]
    [InlineData(true, 5, true)]
    [InlineData(true, 3, false)]
    public void ApplyPlanOrBonus_BonusEndedBeforeNewestRecord_KeepsShownHistory(bool hasRecordWhenBonusEnded, int newestRecordedMonth, bool changesBonus)
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization
        {
            MaxEventsPerMonth = 15_000,
            BonusEventsPerMonth = 5_000,
            BonusExpiration = new DateTime(2026, 2, 15, 0, 0, 0, DateTimeKind.Utc),
            Usage =
            [
                new UsageInfo { Date = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 20_000 },
                new UsageInfo { Date = new DateTime(2026, newestRecordedMonth, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 15_000 }
            ]
        };
        if (hasRecordWhenBonusEnded)
            organization.Usage.Add(new UsageInfo { Date = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 20_000 });

        var shownBefore = GetShownLimits(organization);

        // Act
        if (changesBonus)
            _billingManager.ApplyBonus(organization, 1_000, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc));
        else
            _billingManager.ApplyBillingPlan(organization, _plans.MediumPlan);

        // Assert
        Assert.Equal([20_000, hasRecordWhenBonusEnded ? 20_000 : 15_000, 15_000, 15_000, 15_000], shownBefore);
        Assert.Equal(shownBefore, GetShownLimits(organization));
    }

    [Theory]
    [InlineData(1, 4, 20_000)]
    [InlineData(4, 4, 20_000)]
    [InlineData(4, 3, 3_000)]
    public void ApplyBillingPlan_NoRecordWithEndedBonus_KeepsRecordedMonths(int bonusEndMonth, int recordedMonth, int recordedLimit)
    {
        // Arrange: an earlier plan's limit can equal the current limit plus the bonus that ended.
        TimeProvider.SetUtcNow(new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization
        {
            MaxEventsPerMonth = 15_000,
            BonusEventsPerMonth = 5_000,
            BonusExpiration = new DateTime(2026, bonusEndMonth, 1, 0, 0, 0, DateTimeKind.Utc),
            Usage =
            [
                new UsageInfo { Date = new DateTime(2026, recordedMonth, 1, 0, 0, 0, DateTimeKind.Utc), Limit = recordedLimit },
                new UsageInfo { Date = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 15_000 }
            ]
        };

        // Act
        _billingManager.ApplyBillingPlan(organization, _plans.FreePlan);

        // Assert
        Assert.Equal([(recordedMonth, recordedLimit), (6, 15_000), (7, 3_000)], GetRecordedLimits(organization));
    }

    [Fact]
    public void RecordMonthsWithoutUsage_BonusEndsLaterThisMonth_KeepsBonusInLimit()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization
        {
            MaxEventsPerMonth = 15_000,
            BonusEventsPerMonth = 5_000,
            BonusExpiration = new DateTime(2026, 6, 20, 0, 0, 0, DateTimeKind.Utc),
            Usage = [new UsageInfo { Date = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 20_000 }]
        };

        // Act
        organization.RecordMonthsWithoutUsage(TimeProvider);

        // Assert
        Assert.Equal([(6, 20_000)], GetRecordedLimits(organization));
    }

    [Fact]
    public void ApplyBillingPlan_NewOrganization_RecordsOnlyCurrentMonth()
    {
        // Arrange
        TimeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
        var organization = new Organization();
        _billingManager.ApplyBillingPlan(organization, _plans.FreePlan);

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
    /// The limits that the usage history shows from January to May.
    /// </summary>
    private IReadOnlyList<int> GetShownLimits(Organization organization)
    {
        var viewOrganization = new ViewOrganization
        {
            MaxEventsPerMonth = organization.MaxEventsPerMonth,
            BonusEventsPerMonth = organization.BonusEventsPerMonth,
            BonusExpiration = organization.BonusExpiration,
            Usage = organization.Usage.ToList()
        };
        viewOrganization.EnsureUsage(TimeProvider);

        return viewOrganization.Usage.Where(usage => usage.Date is { Year: 2026, Month: < 6 }).OrderBy(usage => usage.Date).Select(usage => usage.Limit).ToList();
    }

    private static IEnumerable<(int Month, int Limit)> GetRecordedLimits(Organization organization) =>
        organization.Usage.OrderBy(usage => usage.Date).Select(usage => (usage.Date.Month, usage.Limit));
}
