using Exceptionless.Core;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Jobs.Elastic;
using Exceptionless.Job;
using Foundatio.Extensions.Hosting.Jobs;
using Foundatio.Jobs;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Jobs;

[Collection(nameof(JobRegistrationTests))]
[CollectionDefinition(nameof(JobRegistrationTests), DisableParallelization = true)]
public sealed class JobRegistrationTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    private static readonly Dictionary<string, string> _schedules = new()
    {
        [nameof(CleanupDataJob)] = "30 */4 * * *",
        [nameof(CleanupOrphanedDataJob)] = "45 */8 * * *",
        [nameof(DownloadGeoIPDatabaseJob)] = "0 1 * * *",
        [nameof(MaintainIndexesJob)] = "10 */2 * * *",
        [nameof(TrialExpirationJob)] = "15 * * * *"
    };

    private static readonly string[] _continuousJobs =
    [
        nameof(CloseInactiveSessionsJob), nameof(DailySummaryJob), nameof(EventNotificationsJob), nameof(EventPostsJob), nameof(EventUserDescriptionsJob), nameof(MailMessageJob),
        nameof(MigrationJob), nameof(StackEventCountJob), nameof(StackStatusJob), nameof(WebHooksJob), nameof(WorkItemJob)
    ];

    [Fact]
    public void RegisterServices_JobsInProcess_RegistersJobsAndSchedules()
    {
        // Arrange
        var options = CreateOptions();
        var services = new ServiceCollection();

        // Act
        Web.Bootstrapper.RegisterServices(services, options, Log);

        // Assert
        Dictionary<string, string> expectedSchedules = new(_schedules) { [nameof(EventUsageJob)] = "* * * * *" };
        Assert.Equal(_continuousJobs.Concat(expectedSchedules.Keys).Order(StringComparer.Ordinal), GetHostedJobs(services));
        var schedules = GetSchedules(services);
        Assert.Equal(expectedSchedules, schedules.ToDictionary(s => s.Job, s => s.Schedule));
        Assert.All(schedules, s => Assert.True(s.IsDistributed));
    }

    [Fact]
    public void CreateHostBuilder_AllJobs_RegistersJobsAndSchedules()
    {
        // Arrange
        IServiceCollection? services = null;
        var builder = CreateJobHostBuilder().ConfigureServices(s => services = s);

        // Act
        using var host = builder.Build();

        // Assert
        Assert.NotNull(services);
        Assert.Equal(_continuousJobs.Append(nameof(EventUsageJob)).Concat(_schedules.Keys).Order(StringComparer.Ordinal), GetHostedJobs(services));
        Assert.Equal(_schedules, GetSchedules(services).ToDictionary(s => s.Job, s => s.Schedule));
    }

    [Theory]
    [InlineData("CleanupData", nameof(CleanupDataJob))]
    [InlineData("CleanupOrphanedData", nameof(CleanupOrphanedDataJob))]
    [InlineData("DataMigration", nameof(DataMigrationJob))]
    [InlineData("DownloadGeoIPDatabase", nameof(DownloadGeoIPDatabaseJob))]
    [InlineData("EventPosts", nameof(EventPostsJob))]
    [InlineData("MaintainIndexes", nameof(MaintainIndexesJob))]
    [InlineData("TrialExpiration", nameof(TrialExpirationJob))]
    [InlineData("Migration --rerun 2", nameof(RerunMigrationJob))]
    public void CreateHostBuilder_NamedJob_OnlyRegistersThatJob(string arguments, string expectedJob)
    {
        // Arrange
        IServiceCollection? services = null;
        var builder = CreateJobHostBuilder(arguments.Split(' ')).ConfigureServices(s => services = s);

        // Act
        using var host = builder.Build();

        // Assert
        Assert.NotNull(services);
        Assert.Equal([expectedJob], GetHostedJobs(services));
        Assert.Empty(GetSchedules(services));
    }

    /// <summary>
    /// The job host requires a URL and only reads settings from the working directory and the environment, so the variable is set while the builder is created.
    /// Tests that run in parallel would see it too, so this collection runs on its own.
    /// </summary>
    private static IHostBuilder CreateJobHostBuilder(params string[] arguments)
    {
        const string variable = "EX_BaseURL";
        string? previousValue = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "http://localhost:7110");
        try
        {
            return Exceptionless.Job.Program.CreateHostBuilder(arguments);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previousValue);
        }
    }

    private static IEnumerable<string> GetHostedJobs(IServiceCollection services)
    {
        // Every job can be resolved. A job that the host runs is registered a second time.
        var availableJobs = new ServiceCollection();
        Core.Bootstrapper.RegisterServices(availableJobs, CreateOptions());

        var jobs = GetJobTypes(services).ToList();
        foreach (var job in GetJobTypes(availableJobs))
            jobs.Remove(job);

        return jobs.Select(t => t.Name).Order(StringComparer.Ordinal);
    }

    private static IEnumerable<Type> GetJobTypes(IServiceCollection services)
    {
        return services.Select(s => s.ServiceType).Where(t => t.IsAssignableTo(typeof(IJob)));
    }

    private static AppOptions CreateOptions()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("BaseURL", "http://localhost:7110"), new("RunJobsInProcess", "true")]).Build();
        return AppOptions.ReadFromConfiguration(configuration);
    }

    private static List<(string Job, string Schedule, bool IsDistributed)> GetSchedules(IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        return provider.GetServices<ScheduledJobRegistration>()
            .Select(r => r.Options)
            .Select(o => ($"{o.Name!.Replace(" ", String.Empty)}Job", o.CronSchedule!, o.IsDistributed))
            .ToList();
    }
}
