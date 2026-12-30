using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Utility;

namespace Exceptionless.Core.Plugins.EventProcessor;

public class EventContext : ExtensibleObject, IPipelineContext
{
    public EventContext(PersistentEvent ev, Organization organization, Project project, EventPostInfo? epi = null)
    {
        Organization = organization;
        Project = project;
        Event = ev;
        Event.OrganizationId = organization.Id;
        Event.ProjectId = project.Id;
        IncludePrivateInformation = project.Configuration.Settings.GetBoolean(SettingsDictionary.KnownKeys.IncludePrivateInformation, true);
        EventPostInfo = epi;
        StackSignatureData = new Dictionary<string, string>();
    }

    public PersistentEvent Event { get; set; }
    public EventPostInfo? EventPostInfo { get; set; }
    public Stack? Stack { get; set; }
    public Project Project { get; set; }
    public Organization Organization { get; set; }
    public bool IsDiscarded { get; set; }
    public bool IsNew { get; set; }
    public bool IsRegression { get; set; }
    public bool IncludePrivateInformation { get; set; }
    public bool AllowExtendedEventDateRange { get; set; }
    /// <summary>
    /// The stack signature hash. Set by the stacking plugin for platform stacking, otherwise computed from
    /// <see cref="StackSignatureData"/> when the event is assigned to a stack.
    /// </summary>
    public string? SignatureHash { get; set; }

    public IDictionary<string, string> StackSignatureData { get; private set; }

    /// <summary>The title a new stack gets instead of the formatting plugins' title, such as a log message's text.</summary>
    public string? StackTitle { get; set; }

    /// <summary>
    /// True when a log event stacks by its message as well as its source. A source can only start so many of those stacks.
    /// </summary>
    public bool IsLogMessageSignature { get; set; }

    /// <summary>
    /// True when a log event would stack by its message, but its source already started as many of those stacks as it can.
    /// </summary>
    public bool IsLogMessageLimitReached { get; set; }

    /// <summary>
    /// The hashes the error had with the project's earlier stacking versions, newest first. Set only after an upgrade.
    /// </summary>
    public IReadOnlyList<string> PreviousSignatureHashes { get; set; } = [];

    /// <summary>
    /// The stack this event went to before the project's stacking version or rules changed, when a new stack continues it.
    /// </summary>
    public Stack? PreviousStack { get; set; }

    public bool IsCancelled { get; set; }
    public bool IsProcessed { get; set; }

    /// <summary>
    /// The event is stored in Elasticsearch, even if a later step failed. Saved events must not be retried.
    /// </summary>
    public bool IsSaved { get; set; }

    public bool HasError => ErrorMessage is not null || Exception is not null;

    public void SetError(string message, Exception? ex = null)
    {
        ErrorMessage = message;
        Exception = ex;
    }

    public string? ErrorMessage { get; private set; }
    public Exception? Exception { get; private set; }
}
