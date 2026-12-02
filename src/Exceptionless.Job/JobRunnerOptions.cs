namespace Exceptionless.Job;

public class JobRunnerOptions
{
    public JobRunnerOptions(string[] args)
    {
        if (args.Length == 3
            && String.Equals(args[0], nameof(Migration), StringComparison.OrdinalIgnoreCase)
            && String.Equals(args[1], "--rerun", StringComparison.OrdinalIgnoreCase)
            && !String.IsNullOrWhiteSpace(args[2]))
        {
            Migration = true;
            RerunMigrationId = args[2];
            JobName = $"{nameof(Migration)} Rerun {RerunMigrationId}";
            ConfigurationArguments = [];
            return;
        }

        if (args.Length > 1)
            throw new ArgumentException("Specify one named job, no arguments to run all jobs, or 'Migration --rerun <id>' to rerun a supported migration.");

        ConfigurationArguments = args;

        AllJobs = args.Length == 0;

        CleanupData = args.Length == 0 || args.Contains(nameof(CleanupData), StringComparer.OrdinalIgnoreCase);
        if (CleanupData && args.Length != 0)
            JobName = nameof(CleanupData);

        CleanupOrphanedData = args.Length == 0 || args.Contains(nameof(CleanupOrphanedData), StringComparer.OrdinalIgnoreCase);
        if (CleanupOrphanedData && args.Length != 0)
            JobName = nameof(CleanupOrphanedData);

        CloseInactiveSessions = args.Length == 0 || args.Contains(nameof(CloseInactiveSessions), StringComparer.OrdinalIgnoreCase);
        if (CloseInactiveSessions && args.Length != 0)
            JobName = nameof(CloseInactiveSessions);

        DailySummary = args.Length == 0 || args.Contains(nameof(DailySummary), StringComparer.OrdinalIgnoreCase);
        if (DailySummary && args.Length != 0)
            JobName = nameof(DailySummary);

        DataMigration = args.Contains(nameof(DataMigration), StringComparer.OrdinalIgnoreCase);
        if (DataMigration && args.Length != 0)
            JobName = nameof(DataMigration);

        DownloadGeoIPDatabase = args.Length == 0 || args.Contains(nameof(DownloadGeoIPDatabase), StringComparer.OrdinalIgnoreCase);
        if (DownloadGeoIPDatabase && args.Length != 0)
            JobName = nameof(DownloadGeoIPDatabase);

        EventNotifications = args.Length == 0 || args.Contains(nameof(EventNotifications), StringComparer.OrdinalIgnoreCase);
        if (EventNotifications && args.Length != 0)
            JobName = nameof(EventNotifications);

        EventPosts = args.Length == 0 || args.Contains(nameof(EventPosts), StringComparer.OrdinalIgnoreCase);
        if (EventPosts && args.Length != 0)
            JobName = nameof(EventPosts);

        EventUsage = args.Length == 0 || args.Contains(nameof(EventUsage), StringComparer.OrdinalIgnoreCase);
        if (EventUsage && args.Length != 0)
            JobName = nameof(EventUsage);

        EventUserDescriptions = args.Length == 0 || args.Contains(nameof(EventUserDescriptions), StringComparer.OrdinalIgnoreCase);
        if (EventUserDescriptions && args.Length != 0)
            JobName = nameof(EventUserDescriptions);

        MailMessage = args.Length == 0 || args.Contains(nameof(MailMessage), StringComparer.OrdinalIgnoreCase);
        if (MailMessage && args.Length != 0)
            JobName = nameof(MailMessage);

        RateNotificationEvaluator = args.Length == 0 || args.Contains(nameof(RateNotificationEvaluator), StringComparer.OrdinalIgnoreCase);
        if (RateNotificationEvaluator && args.Length != 0)
            JobName = nameof(RateNotificationEvaluator);

        RateNotifications = args.Length == 0 || args.Contains(nameof(RateNotifications), StringComparer.OrdinalIgnoreCase);
        if (RateNotifications && args.Length != 0)
            JobName = nameof(RateNotifications);

        MaintainIndexes = args.Length == 0 || args.Contains(nameof(MaintainIndexes), StringComparer.OrdinalIgnoreCase);
        if (MaintainIndexes && args.Length != 0)
            JobName = nameof(MaintainIndexes);

        Migration = args.Length == 0 || args.Contains(nameof(Migration), StringComparer.OrdinalIgnoreCase);
        if (Migration && args.Length != 0)
            JobName = nameof(Migration);

        StackStatus = args.Length == 0 || args.Contains(nameof(StackStatus), StringComparer.OrdinalIgnoreCase);
        if (StackStatus && args.Length != 0)
            JobName = nameof(StackStatus);

        StackEventCount = args.Length == 0 || args.Contains(nameof(StackEventCount), StringComparer.OrdinalIgnoreCase);
        if (StackEventCount && args.Length != 0)
            JobName = nameof(StackEventCount);

        TrialExpiration = args.Length is 0 || args.Contains(nameof(TrialExpiration), StringComparer.OrdinalIgnoreCase);
        if (TrialExpiration && args.Length is not 0)
            JobName = nameof(TrialExpiration);

        WebHooks = args.Length == 0 || args.Contains(nameof(WebHooks), StringComparer.OrdinalIgnoreCase);
        if (WebHooks && args.Length != 0)
            JobName = nameof(WebHooks);

        WorkItem = args.Length == 0 || args.Contains(nameof(WorkItem), StringComparer.OrdinalIgnoreCase);
        if (WorkItem && args.Length != 0)
            JobName = nameof(WorkItem);
    }

    public string JobName { get; } = "All";
    public string[] ConfigurationArguments { get; }
    public bool AllJobs { get; }
    public bool CleanupData { get; }
    public bool CleanupOrphanedData { get; }
    public bool CloseInactiveSessions { get; }
    public bool DailySummary { get; }
    public bool DataMigration { get; }
    public bool DownloadGeoIPDatabase { get; }
    public bool EventNotifications { get; }
    public bool EventPosts { get; }
    public bool EventUsage { get; }
    public bool EventUserDescriptions { get; }
    public bool MailMessage { get; }
    public bool RateNotificationEvaluator { get; }
    public bool RateNotifications { get; }
    public bool MaintainIndexes { get; }
    public bool Migration { get; }
    public string? RerunMigrationId { get; }
    public bool RunDataSeedStartupAction => !Migration;
    public bool StackStatus { get; }
    public bool StackEventCount { get; }
    public bool TrialExpiration { get; }
    public bool WebHooks { get; }
    public bool WorkItem { get; }
}
