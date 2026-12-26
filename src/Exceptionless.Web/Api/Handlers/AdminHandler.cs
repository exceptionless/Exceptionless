using Elastic.Clients.Elasticsearch.Snapshot;
using Elastic.Clients.Elasticsearch.SnapshotLifecycleManagement;
using Exceptionless.Core;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Migrations;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Utility;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Web.Api.Messages;
using Exceptionless.Web.Api.Results;
using Exceptionless.Web.Extensions;
using Exceptionless.Web.Models.Admin;
using Foundatio.Jobs;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Elasticsearch.Extensions;
using Foundatio.Repositories.Migrations;
using Foundatio.Storage;
using Foundatio.Mediator;

namespace Exceptionless.Web.Api.Handlers;

public class AdminHandler(
    ExceptionlessElasticConfiguration configuration,
    IFileStorage fileStorage,
    IMessagePublisher messagePublisher,
    IOrganizationRepository organizationRepository,
    IProjectRepository projectRepository,
    IStackRepository stackRepository,
    IEventRepository eventRepository,
    IUserRepository userRepository,
    IQueue<EventPost> eventPostQueue,
    IQueue<WorkItemData> workItemQueue,
    AppOptions appOptions,
    BillingManager billingManager,
    BillingPlans plans,
    IMigrationStateRepository migrationStateRepository,
    MigrationRerunService migrationRerunService,
    SampleDataService sampleDataService,
    TimeProvider timeProvider,
    ILoggerFactory loggerFactory)
{
    private readonly ILogger _logger = loggerFactory.CreateLogger<AdminHandler>();

    [HandlerEndpoint(HandlerMethod.Get, "settings", Group = "Admin")]
    public Task<Result<object>> Handle(GetAdminSettings message)
    {
        return Task.FromResult<Result<object>>(appOptions);
    }

    [HandlerEndpoint(HandlerMethod.Get, "stats", Group = "Admin")]
    public async Task<Result<object>> Handle(GetAdminStats message)
    {
        var organizationCountTask = organizationRepository.CountAsync(q => q
            .AggregationsExpression("terms:billing_status date:created_utc~1M"));

        var userCountTask = userRepository.CountAsync();
        var projectCountTask = projectRepository.CountAsync();

        var stackCountTask = stackRepository.CountAsync(q => q
            .AggregationsExpression("terms:status terms:(type terms:status)"));

        var eventCountTask = eventRepository.CountAsync(q => q
            .AggregationsExpression("date:date~1M"));

        await Task.WhenAll(organizationCountTask, userCountTask, projectCountTask, stackCountTask, eventCountTask);

        return new AdminStatsResponse(
            Organizations: await organizationCountTask,
            Users: await userCountTask,
            Projects: await projectCountTask,
            Stacks: await stackCountTask,
            Events: await eventCountTask
        );
    }

    public async Task<Result<object>> Handle(GetAdminAssistantUsage message)
    {
        var requestedMonth = message.Month ?? timeProvider.GetUtcNow().UtcDateTime;
        var month = new DateTime(requestedMonth.Year, requestedMonth.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var results = await organizationRepository.FindAsync(
            query => query.FieldEquals(organization => organization.AssistantUsage.First().Date, month),
            options => options.SearchAfterPaging().PageLimit(500));
        var organizations = new List<Organization>();
        do
        {
            organizations.AddRange(results.Documents);
        } while (!message.Context.RequestAborted.IsCancellationRequested && await results.NextPageAsync());

        var rows = organizations
            .Select(organization =>
            {
                var usage = organization.AssistantUsage.First(item => item.Date.Year == month.Year && item.Date.Month == month.Month);
                var planOptions = plans.GetPlan(usage.PlanId)?.Assistant;
                long totalTokens = usage.PromptTokens + usage.CompletionTokens;
                decimal costUsd = usage.CostInMicrodollars / 1_000_000m;
                return new AdminAssistantOrganizationUsage(
                    organization.Id,
                    organization.Name,
                    usage.PlanId ?? organization.PlanId,
                    usage.LastUsedUtc,
                    usage.Turns,
                    usage.Completed,
                    usage.Failed,
                    usage.Cancelled,
                    usage.ProviderRequests,
                    usage.ToolCalls,
                    usage.PromptTokens,
                    usage.CompletionTokens,
                    costUsd,
                    usage.BlockedByConcurrency,
                    usage.BlockedByRateLimit,
                    usage.BlockedByTokenLimit,
                    usage.BlockedByCostLimit,
                    planOptions?.MaximumMonthlyTokens,
                    planOptions?.MaximumMonthlyCostUsd,
                    planOptions is not null && planOptions.MaximumMonthlyTokens > 0 ? Decimal.Round(totalTokens / (decimal)planOptions.MaximumMonthlyTokens, 4) : null,
                    planOptions is not null && planOptions.MaximumMonthlyCostUsd > 0 ? Decimal.Round(costUsd / planOptions.MaximumMonthlyCostUsd, 4) : null);
            })
            .OrderByDescending(row => row.CostUsd)
            .ThenByDescending(row => row.PromptTokens + row.CompletionTokens)
            .ThenByDescending(row => row.Turns)
            .ToArray();

        int limit = Math.Clamp(message.Limit, 1, 500);
        return new AdminAssistantUsageResponse(
            month,
            rows.LongLength,
            rows.Sum(row => row.Turns),
            rows.Sum(row => row.PromptTokens),
            rows.Sum(row => row.CompletionTokens),
            rows.Sum(row => row.CostUsd),
            rows.Take(limit).ToArray());
    }

    [HandlerEndpoint(HandlerMethod.Get, "migrations", Group = "Admin")]
    public async Task<Result<object>> Handle(GetAdminMigrations message)
    {
        var result = await migrationStateRepository.GetAllAsync(o => o.SearchAfterPaging().PageLimit(1000));
        var migrationStates = new List<MigrationState>(result.Documents.Count);

        while (result.Documents.Count > 0)
        {
            migrationStates.AddRange(result.Documents);

            if (!await result.NextPageAsync())
                break;
        }

        var rerunnableMigrationIds = migrationRerunService.GetRerunnableMigrationIds();
        var states = migrationStates
            .OrderByDescending(s => s.Version)
            .ThenByDescending(s => s.StartedUtc)
            .Select(state => new MigrationStateResponse(
                state.Id,
                state.MigrationType,
                state.Version,
                state.StartedUtc,
                state.CompletedUtc,
                state.ErrorMessage,
                state.CompletedUtc.HasValue && rerunnableMigrationIds.Contains(state.Id)))
            .ToArray();

        int currentVersion = states
            .Where(s => s.MigrationType != MigrationType.Repeatable && s.CompletedUtc.HasValue)
            .Select(s => s.Version)
            .DefaultIfEmpty(-1)
            .Max();

        return new MigrationsResponse(currentVersion, states);
    }

    public async Task<Result<WorkInProgressResult>> Handle(AdminRerunMigration message)
    {
        string migrationId = message.Version.ToString();
        string expectedConfirmation = $"RERUN {message.Version}";
        if (!String.Equals(message.Confirmation?.Trim(), expectedConfirmation, StringComparison.Ordinal))
            return Result.Invalid(ValidationError.Create("confirmation", $"Enter '{expectedConfirmation}' to confirm the migration rerun."));

        try
        {
            var operation = await migrationRerunService.QueueAsync(
                migrationId,
                MigrationRerunSource.UserInterface,
                message.Context.Request.GetUser().Id,
                message.Context.RequestAborted);
            try
            {
                await workItemQueue.EnqueueAsync(new RerunMigrationWorkItem { OperationId = operation.Id });
            }
            catch (Exception ex)
            {
                await migrationRerunService.FailQueuedOperationAsync(operation.Id, ex);
                throw;
            }

            return new WorkInProgressResult([operation.Id]);
        }
        catch (KeyNotFoundException)
        {
            return Result.NotFound($"Migration '{migrationId}' was not found.");
        }
        catch (MigrationRerunAlreadyActiveException ex)
        {
            return Result.Conflict(ex.Message);
        }
        catch (MigrationRerunUnavailableException ex)
        {
            return Result.Unavailable(ex.Message);
        }
        catch (MigrationRerunValidationException ex)
        {
            return Result.Invalid(ValidationError.Create("version", ex.Message));
        }
    }

    public async Task<Result<MigrationRerunOperationResponse>> Handle(GetAdminMigrationRerun message)
    {
        var operation = await migrationRerunService.GetOperationAsync(message.OperationId);
        return operation is null
            ? Result.NotFound("Migration rerun operation not found.")
            : ToResponse(operation);
    }

    private static MigrationRerunOperationResponse ToResponse(MigrationRerunOperation operation)
    {
        return new MigrationRerunOperationResponse(
            operation.Id,
            operation.MigrationId,
            operation.Version,
            operation.Source.ToString(),
            operation.Status.ToString(),
            operation.RequestedByUserId,
            operation.RequestedUtc,
            operation.StartedUtc,
            operation.CompletedUtc,
            operation.AttemptCount,
            operation.ErrorMessage);
    }

    public Task<Result<object>> Handle(GetAdminEcho message)
    {
        var httpContext = message.Context;
        return Task.FromResult<Result<object>>(new
        {
            httpContext.Request.Headers,
            IpAddress = httpContext.Request.GetClientIpAddress(),
            httpContext.Request.Scheme
        });
    }

    [HandlerEndpoint(HandlerMethod.Get, "assemblies", Group = "Admin")]
    public Task<Result<object>> Handle(GetAdminAssemblies message)
    {
        var details = AssemblyDetail.ExtractAll().Select(AssemblyDetailResponse.FromAssemblyDetail).ToArray();
        return Task.FromResult(Result<object>.Success(details));
    }

    public async Task<Result<object>> Handle(AdminChangePlan message)
    {
        var httpContext = message.Context;
        if (String.IsNullOrEmpty(message.OrganizationId) || !httpContext.Request.CanAccessOrganization(message.OrganizationId))
            return new ChangePlanResponse(false, "Invalid Organization Id.");

        // Share the billing lock with user plan changes and the trial expiration job, and reload inside it.
        await using var billingLock = await billingManager.AcquireOrganizationLockAsync(message.OrganizationId);
        var organization = await organizationRepository.GetByIdAsync(message.OrganizationId);
        if (organization is null)
            return new ChangePlanResponse(false, "Invalid Organization Id.");

        var plan = billingManager.GetBillingPlan(message.PlanId);
        if (plan is null)
            return new ChangePlanResponse(false, "Invalid PlanId.");

        if (message.TrialEndsUtc is not null && !plans.IsTrialPlan(plan.Id))
            return new ChangePlanResponse(false, "A trial end date can only be set for a trial plan.");

        // Trials start or extend a no-card trial. A paying organization keeps its subscription, so don't move it onto one.
        if (plans.IsTrialPlan(plan.Id) && !plans.IsFreeOrTrialPlan(organization.PlanId))
            return new ChangePlanResponse(false, "Only free or trial organizations can be put on a trial.");

        organization.BillingStatus = !plans.IsFreeOrTrialPlan(plan.Id) ? BillingStatus.Active : BillingStatus.Trialing;
        organization.RemoveSuspension();
        var currentUser = httpContext.Request.GetUser();
        if (plans.IsTrialPlan(plan.Id))
        {
            billingManager.ApplyTrialPlan(organization, currentUser);
            if (message.TrialEndsUtc is not null)
                organization.TrialEndsUtc = message.TrialEndsUtc.Value.UtcDateTime;
        }
        else
            billingManager.ApplyBillingPlan(organization, plan, currentUser, false);

        await organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache().Originals());
        await messagePublisher.PublishAsync(new PlanChanged
        {
            OrganizationId = organization.Id
        });

        return new ChangePlanResponse(true);
    }

    public async Task<Result> Handle(AdminSetBonus message)
    {
        var httpContext = message.Context;
        if (String.IsNullOrEmpty(message.OrganizationId) || !httpContext.Request.CanAccessOrganization(message.OrganizationId))
            return Result.Invalid(ValidationError.Create("organizationId", "Invalid Organization Id"));

        var organization = await organizationRepository.GetByIdAsync(message.OrganizationId);
        if (organization is null)
            return Result.Invalid(ValidationError.Create("organizationId", "Invalid Organization Id"));

        billingManager.ApplyBonus(organization, message.BonusEvents, message.Expires);
        await organizationRepository.SaveAsync(organization, o => o.Cache().Originals());

        return Result.Success();
    }

    [HandlerEndpoint(HandlerMethod.Get, "requeue", Group = "Admin")]
    public async Task<Result<object>> Handle(AdminRequeue message)
    {
        string path = String.IsNullOrEmpty(message.Path) ? @"q\*" : message.Path;

        int enqueued = 0;
        foreach (var file in await fileStorage.GetFileListAsync(path))
        {
            await eventPostQueue.EnqueueAsync(new EventPost(appOptions.EnableArchive && message.Archive) { FilePath = file.Path });
            enqueued++;
        }

        return new { Enqueued = enqueued };
    }

    [HandlerEndpoint(HandlerMethod.Get, "maintenance/{name:minlength(1)}", Group = "Admin")]
    public async Task<Result> Handle(AdminRunMaintenance message)
    {
        switch (message.Name.ToLowerInvariant())
        {
            case "fix-stack-stats":
                var effectiveUtcStart = message.UtcStart ?? timeProvider.GetUtcNow().UtcDateTime.AddDays(-90);

                if (message.UtcEnd.HasValue && message.UtcEnd.Value.IsBefore(effectiveUtcStart))
                    return Result.Invalid(ValidationError.Create("utc_end", "utcEnd must be greater than or equal to utcStart."));

                await workItemQueue.EnqueueAsync(new FixStackStatsWorkItem
                {
                    UtcStart = effectiveUtcStart,
                    UtcEnd = message.UtcEnd,
                    OrganizationId = message.OrganizationId
                });
                break;
            case "increment-project-configuration-version":
                await workItemQueue.EnqueueAsync(new ProjectMaintenanceWorkItem { IncrementConfigurationVersion = true });
                break;
            case "indexes":
                if (!appOptions.ElasticsearchOptions.DisableIndexConfiguration)
                    await configuration.ConfigureIndexesAsync(beginReindexingOutdated: false);
                break;
            case "normalize-user-email-address":
                await workItemQueue.EnqueueAsync(new UserMaintenanceWorkItem { Normalize = true });
                break;
            case "remove-old-organization-usage":
                await workItemQueue.EnqueueAsync(new OrganizationMaintenanceWorkItem { RemoveOldUsageStats = true });
                break;
            case "remove-old-project-usage":
                await workItemQueue.EnqueueAsync(new ProjectMaintenanceWorkItem { RemoveOldUsageStats = true });
                break;
            case "reset-verify-email-address-token-and-expiration":
                await workItemQueue.EnqueueAsync(new UserMaintenanceWorkItem { ResetVerifyEmailAddressToken = true });
                break;
            case "update-organization-plans":
                await workItemQueue.EnqueueAsync(new OrganizationMaintenanceWorkItem { UpgradePlans = true });
                break;
            case "update-project-default-bot-lists":
                await workItemQueue.EnqueueAsync(new ProjectMaintenanceWorkItem { UpdateDefaultBotList = true, IncrementConfigurationVersion = true });
                break;
            case "update-project-notification-settings":
                await workItemQueue.EnqueueAsync(new UpdateProjectNotificationSettingsWorkItem
                {
                    OrganizationId = message.OrganizationId
                });
                break;
            default:
                return Result.NotFound("Maintenance action not found.");
        }

        return Result.Success();
    }

    [HandlerEndpoint(HandlerMethod.Get, "elasticsearch", Group = "Admin")]
    public async Task<Result<object>> Handle(GetAdminElasticsearch message)
    {
        var client = configuration.Client;
        var healthTask = client.Cluster.HealthAsync(r => r.Level(Elastic.Clients.Elasticsearch.Level.Indices));
        var statsTask = client.Cluster.StatsAsync();
        var indicesStatsTask = client.Indices.StatsAsync();
        await Task.WhenAll(healthTask, statsTask, indicesStatsTask);

        var healthResponse = await healthTask;
        var statsResponse = await statsTask;
        var indicesStatsResponse = await indicesStatsTask;

        if (!healthResponse.IsValidResponse || !statsResponse.IsValidResponse || !indicesStatsResponse.IsValidResponse)
            return Result.Error("Elasticsearch cluster information is unavailable.");

        var unassignedByIndex = (healthResponse.Indices ?? new Dictionary<string, Elastic.Clients.Elasticsearch.Cluster.IndexHealthStats>())
            .Where(kvp => kvp.Value.UnassignedShards > 0)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value.UnassignedShards, StringComparer.OrdinalIgnoreCase);

        var indexDetails = (indicesStatsResponse.Indices ?? new Dictionary<string, Elastic.Clients.Elasticsearch.IndexManagement.IndicesStats>())
            .OrderByDescending(kvp => kvp.Value.Total?.Store?.SizeInBytes ?? 0)
            .Select(kvp => new ElasticsearchIndexDetailResponse(
                Index: kvp.Key,
                Health: kvp.Value.Health?.ToString().ToLowerInvariant(),
                Status: kvp.Value.Status?.ToString().ToLowerInvariant(),
                Primary: healthResponse.Indices?.GetValueOrDefault(kvp.Key)?.NumberOfShards ?? 0,
                Replica: healthResponse.Indices?.GetValueOrDefault(kvp.Key)?.NumberOfReplicas ?? 0,
                DocsCount: kvp.Value.Total?.Docs?.Count ?? 0,
                StoreSizeInBytes: kvp.Value.Total?.Store?.SizeInBytes ?? 0,
                UnassignedShards: unassignedByIndex.GetValueOrDefault(kvp.Key, 0)
            ))
            .ToArray();

        return new ElasticsearchInfoResponse(
            Health: new ElasticsearchHealthResponse(
                Status: (int)healthResponse.Status,
                ClusterName: healthResponse.ClusterName,
                NumberOfNodes: healthResponse.NumberOfNodes,
                NumberOfDataNodes: healthResponse.NumberOfDataNodes,
                ActiveShards: healthResponse.ActiveShards,
                RelocatingShards: healthResponse.RelocatingShards,
                UnassignedShards: healthResponse.UnassignedShards,
                ActivePrimaryShards: healthResponse.ActivePrimaryShards
            ),
            Indices: new ElasticsearchIndicesResponse(
                Count: statsResponse.Indices.Count,
                DocsCount: statsResponse.Indices.Docs.Count,
                StoreSizeInBytes: statsResponse.Indices.Store.SizeInBytes
            ),
            IndexDetails: indexDetails
        );
    }

    [HandlerEndpoint(HandlerMethod.Get, "elasticsearch/snapshots", Group = "Admin")]
    public async Task<Result<object>> Handle(GetAdminElasticsearchSnapshots message)
    {
        var client = configuration.Client;
        try
        {
            var repositoryResponse = await client.Snapshot.GetRepositoryAsync();
            _logger.LogRequest(repositoryResponse);
            if (!repositoryResponse.IsValidResponse)
                return Result.Error("Snapshot repository information is unavailable.");

            if (repositoryResponse.Repositories is null || !repositoryResponse.Repositories.Any())
                return new ElasticsearchSnapshotsResponse([], [], []);

            var repositoryNames = repositoryResponse.Repositories.Select(r => r.Key).ToArray();
            var policiesTask = GetSnapshotPoliciesAsync();

            var snapshotTasks = repositoryNames
                .Select(async repositoryName =>
                {
                    var snapshotResponse = await client.Snapshot.GetAsync(repositoryName, "*");
                    _logger.LogRequest(snapshotResponse);
                    if (!snapshotResponse.IsValidResponse)
                        return (
                            RepositoryName: repositoryName,
                            Snapshots: Array.Empty<ElasticsearchSnapshotResponse>(),
                            PolicySnapshots: Array.Empty<PolicySnapshot>(),
                            Error: $"Unable to retrieve snapshots for repository: {repositoryName}."
                        );

                    var snapshots = snapshotResponse.Snapshots?.ToArray() ?? [];
                    return (
                        RepositoryName: repositoryName,
                        Snapshots: snapshots.Select(s => new ElasticsearchSnapshotResponse(
                            Repository: repositoryName,
                            Name: s.Snapshot,
                            Status: s.State ?? String.Empty,
                            StartTime: s.StartTime?.UtcDateTime,
                            EndTime: s.EndTime?.UtcDateTime,
                            Duration: FormatSnapshotDuration(s.Duration?.ToString(), s.DurationInMillis, s.StartTime?.UtcDateTime, s.EndTime?.UtcDateTime),
                            IndicesCount: s.Indices?.Count ?? 0,
                            SuccessfulShards: s.Shards?.Successful ?? 0,
                            FailedShards: s.Shards?.Failed ?? 0,
                            TotalShards: s.Shards?.Total ?? 0
                        )).ToArray(),
                        PolicySnapshots: snapshots.Select(s => new PolicySnapshot(repositoryName, GetSnapshotPolicyName(s), s.StartTime?.UtcDateTime)).ToArray(),
                        Error: (string?)null
                    );
                })
                .ToArray();

            var snapshotResults = await Task.WhenAll(snapshotTasks);

            var failedSnapshotResults = snapshotResults
                .Where(r => r.Error is not null)
                .ToArray();

            if (failedSnapshotResults.Length is > 0)
            {
                _logger.LogWarning("Unable to retrieve snapshots for one or more repositories: {Repositories}",
                    String.Join(", ", failedSnapshotResults.Select(r => r.RepositoryName)));
            }

            var successfulSnapshotResults = snapshotResults
                .Where(r => r.Error is null)
                .ToArray();

            if (successfulSnapshotResults.Length is 0)
                return Result.Error("Unable to retrieve snapshot information.");

            var snapshots = successfulSnapshotResults
                .SelectMany(r => r.Snapshots)
                .OrderByDescending(s => s.StartTime)
                .ToArray();

            var successfulRepositoryNames = successfulSnapshotResults
                .Select(r => r.RepositoryName)
                .ToArray();

            var policies = await policiesTask;
            var retention = policies is null
                ? null
                : GetSnapshotRetention(successfulRepositoryNames, policies, successfulSnapshotResults.SelectMany(r => r.PolicySnapshots).ToArray());

            return new ElasticsearchSnapshotsResponse(successfulRepositoryNames, snapshots, retention);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to retrieve snapshot information");
            return Result.Error("Unable to retrieve snapshot information.");
        }
    }

    /// <summary>
    /// Gets the snapshot lifecycle policies by name, or null when they can't be read. Reading them needs the read_slm
    /// privilege, which listing snapshots does not, so a failure must not hide the snapshots.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, SlmPolicy>?> GetSnapshotPoliciesAsync()
    {
        try
        {
            var response = await configuration.Client.SnapshotLifecycleManagement.GetLifecycleAsync();
            _logger.LogRequest(response);
            if (response.IsValidResponse)
                return response.Lifecycles.ToDictionary(lifecycle => lifecycle.Key, lifecycle => lifecycle.Value.Policy, StringComparer.Ordinal);

            _logger.LogWarning("Unable to retrieve snapshot lifecycle policies: {Message}", response.ElasticsearchServerError?.Error?.Reason ?? response.DebugInformation);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unable to retrieve snapshot lifecycle policies: {Message}", ex.Message);
        }

        return null;
    }

    /// <summary>
    /// Elasticsearch records the lifecycle policy that created a snapshot in the snapshot's metadata.
    /// </summary>
    private static string? GetSnapshotPolicyName(SnapshotInfo snapshot)
    {
        return snapshot.Metadata is not null && snapshot.Metadata.TryGetValue("policy", out object? policy) ? policy?.ToString() : null;
    }

    internal static ElasticsearchSnapshotRetentionResponse[] GetSnapshotRetention(
        IReadOnlyCollection<string> repositoryNames,
        IReadOnlyDictionary<string, SlmPolicy> policies,
        IReadOnlyCollection<PolicySnapshot> snapshots)
    {
        var results = new List<ElasticsearchSnapshotRetentionResponse>();
        foreach (string repositoryName in repositoryNames.Order(StringComparer.Ordinal))
        {
            var repositorySnapshots = snapshots.Where(s => String.Equals(s.Repository, repositoryName, StringComparison.Ordinal)).ToArray();
            var repositoryPolicies = policies
                .Where(p => String.Equals(p.Value.Repository, repositoryName, StringComparison.Ordinal))
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .ToArray();

            foreach (var (policyName, policy) in repositoryPolicies)
                results.Add(Summarize(policyName, policy.Retention, repositorySnapshots.Where(s => String.Equals(s.Policy, policyName, StringComparison.Ordinal))));

            // Retention only deletes snapshots that belong to a current policy, so manual snapshots and those of deleted policies stay.
            var unmanagedSnapshots = repositorySnapshots.Where(s => !repositoryPolicies.Any(p => String.Equals(p.Key, s.Policy, StringComparison.Ordinal))).ToArray();
            if (unmanagedSnapshots.Length > 0)
                results.Add(Summarize(null, null, unmanagedSnapshots));

            ElasticsearchSnapshotRetentionResponse Summarize(string? policyName, Retention? retention, IEnumerable<PolicySnapshot> policySnapshots)
            {
                var currentSnapshots = policySnapshots.ToArray();

                // Special values such as -1 have no interval and can't be converted to a time span.
                long? expireAfterMilliseconds = retention?.ExpireAfter is { Interval: not null } expireAfter ? (long)expireAfter.ToTimeSpan().TotalMilliseconds : null;
                return new ElasticsearchSnapshotRetentionResponse(
                    Repository: repositoryName,
                    Policy: policyName,
                    ExpireAfterMilliseconds: expireAfterMilliseconds,
                    MinCount: retention?.MinCount is > 0 ? retention.MinCount : null,
                    MaxCount: retention?.MaxCount is > 0 ? retention.MaxCount : null,
                    SnapshotCount: currentSnapshots.Length,
                    OldestSnapshotUtc: currentSnapshots.Min(s => s.StartedUtc));
            }
        }

        return results.ToArray();
    }

    internal sealed record PolicySnapshot(string Repository, string? Policy, DateTime? StartedUtc);

    internal static string FormatSnapshotDuration(string? duration, TimeSpan? durationInMillis, DateTime? startTime, DateTime? endTime)
    {
        if (!String.IsNullOrWhiteSpace(duration))
            return duration;

        var elapsed = durationInMillis;
        if (elapsed is null && startTime.HasValue && endTime.HasValue)
            elapsed = endTime.Value - startTime.Value;

        return elapsed?.Round(TimeSpan.FromMilliseconds(100)).ToWords(shortForm: true, maxParts: 2) ?? String.Empty;
    }

    public async Task<Result<object>> Handle(AdminGenerateSampleEvents message)
    {
        if (message.EventCount < 1 || message.EventCount > 10000)
            return Result.Invalid(ValidationError.Create("eventCount", "Event count must be between 1 and 10,000."));

        if (message.DaysBack < 1 || message.DaysBack > 365)
            return Result.Invalid(ValidationError.Create("daysBack", "Days back must be between 1 and 365."));

        await sampleDataService.EnqueueSampleEventsAsync(message.EventCount, message.DaysBack);
        return new { Success = true, Message = $"Enqueued generation of {message.EventCount} sample events over {message.DaysBack} days. Events will appear shortly." };
    }
}
