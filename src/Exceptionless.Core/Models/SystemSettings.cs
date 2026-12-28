using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Exceptionless.Core.Attributes;
using Exceptionless.Core.Messaging.Models;
using Foundatio.Repositories.Models;

namespace Exceptionless.Core.Models;

public sealed class SystemSettings : IIdentity, IHaveDates
{
    public const string DefaultId = "000000000000000000000001";

    [ObjectId]
    public string Id { get; set; } = DefaultId;

    [MaxLength(200)]
    public string? AssistantModel { get; set; }

    public bool? AssistantEnabled { get; set; }

    public bool AssistantConversationSharingDefaultEnabled { get; set; }

    public bool? EventSubmissionEnabled { get; set; }

    public SystemNotification? SystemNotification { get; set; }

    /// <summary>
    /// Email domains that can't start a free trial. Null uses <see cref="Exceptionless.Core.Billing.TrialEmailAddress.DefaultBlockedDomains"/>. An empty list blocks no domains.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public List<string>? TrialBlockedEmailDomains { get; set; }

    [ObjectId]
    public string CreatedByUserId { get; set; } = null!;

    [ObjectId]
    public string UpdatedByUserId { get; set; } = null!;

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
