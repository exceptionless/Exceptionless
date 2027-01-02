using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories.Queries;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;

namespace Exceptionless.Core.Repositories;

public interface IProjectRepository : IRepositoryOwnedByOrganization<Project>
{
    Task<FindResults<Project>> GetByNextSummaryNotificationOffsetAsync(byte hourToSendNotificationsAfterUtcMidnight, int limit = 50);
    Task IncrementNextSummaryEndOfDayTicksAsync(IReadOnlyCollection<Project> projects);
    Task<CountResult> GetCountByOrganizationIdAsync(string organizationId);

    /// <summary>
    /// Counts the projects of many organizations with one query. Organizations without projects are left out.
    /// </summary>
    Task<IReadOnlyDictionary<string, long>> GetCountsByOrganizationIdsAsync(IReadOnlyCollection<string> organizationIds);

    Task<FindResults<Project>> GetByOrganizationIdsAsync(ICollection<string> organizationIds, CommandOptionsDescriptor<Project>? options = null);
    Task<FindResults<Project>> GetByFilterAsync(AppFilter systemFilter, string? userFilter, string? sort, CommandOptionsDescriptor<Project>? options = null);
    Task<Project?> GetConfigAsync(string? projectId);
    Task<bool> SetIsConfiguredAsync(Project project, bool isConfigured);
    Task<bool> AddEnvironmentAsync(Project project, ProjectEnvironment environment);
    Task<bool> SetEnvironmentNotifyAsync(Project project, string name, bool notify);
    Task<bool> RemoveEnvironmentAsync(Project project, string name);
    Task<bool> SetEnvironmentSettingsAsync(Project project, bool? discardUnlistedEnvironments, bool? discardEventsWithoutEnvironment, bool? notifyOtherEnvironments);

    /// <summary>
    /// Changes the project's stacking rules and the built-in rules it turned off, in one update. A null argument keeps that
    /// setting; whitespace rules remove them. New events stack with the new settings. The old ones are remembered, so events
    /// that get another signature find the stack they went to.
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="rules">The project's stacking rules.</param>
    /// <param name="disabledRules">The built-in rules the project turned off.</param>
    /// <param name="rememberPrevious">
    /// False when every event the change affects already has a stack for its new signature. Only a few old settings are kept,
    /// so that change shouldn't push out ones that are needed.
    /// </param>
    Task<bool> SetStackingSettingsAsync(Project project, string? rules, IReadOnlyCollection<string>? disabledRules = null, bool rememberPrevious = true);

    /// <summary>Turns Exie's duplicate suggestions on or off.</summary>
    Task<bool> SetAssistantDuplicatesEnabledAsync(Project project, bool enabled);
}
