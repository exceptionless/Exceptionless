using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Runtime.Serialization;
using System.Text.Json.Serialization;
using Exceptionless.Core.Attributes;
using Foundatio.Repositories.Models;

namespace Exceptionless.Core.Models;

[DebuggerDisplay("Id={Id} Type={Type} Status={Status} IsDeleted={IsDeleted} Title={Title} TotalOccurrences={TotalOccurrences}")]
public class Stack : IOwnedByOrganizationAndProjectWithIdentity, IHaveDates, ISupportSoftDeletes, IValidatableObject
{
    /// <summary>
    /// Unique id that identifies a stack.
    /// </summary>
    [ObjectId]
    public string Id { get; set; } = null!;

    /// <summary>
    /// The organization that the stack belongs to.
    /// </summary>
    [Required]
    [ObjectId]
    public string OrganizationId { get; set; } = null!;

    /// <summary>
    /// The project that the stack belongs to.
    /// </summary>
    [Required]
    [ObjectId]
    public string ProjectId { get; set; } = null!;

    /// <summary>
    /// The stack type (ie. error, log message, feature usage). Check <see cref="KnownTypes">Stack.KnownTypes</see> for standard stack types.
    /// </summary>
    [Required]
    [StringLength(100, MinimumLength = 1)]
    public string Type { get; set; } = null!;

    /// <summary>
    /// The stack status (ie. open, fixed, regressed,
    /// </summary>
    public StackStatus Status { get; set; } = StackStatus.Open;

    /// <summary>
    /// The date that the stack should be snoozed until.
    /// </summary>
    public DateTime? SnoozeUntilUtc { get; set; }

    /// <summary>
    /// The signature used for stacking future occurrences.
    /// </summary>
    [Required]
    public string SignatureHash { get; set; } = null!;

    /// <summary>
    /// Other signatures whose events go to this stack: the one its error got when stacking improved, and those of the stacks
    /// that were merged into it.
    /// </summary>
    public ICollection<string>? SignatureAliases { get; set; }

    /// <summary>
    /// The stack this one was merged into. A merged stack is marked as deleted, and is only kept so the merge can be undone.
    /// </summary>
    [ObjectId]
    public string? MergedIntoStackId { get; set; }

    /// <summary>When the stack was merged into <see cref="MergedIntoStackId"/>.</summary>
    public DateTime? MergedUtc { get; set; }

    /// <summary>
    /// Stacks that aren't duplicates of this one: someone said so, or stacking split this one from them. They aren't suggested
    /// or merged automatically.
    /// </summary>
    public ICollection<string>? NotDuplicateStackIds { get; set; }

    /// <summary>
    /// The collection of information that went into creating the signature hash for the stack.
    /// </summary>
    [Required]
    public SettingsDictionary SignatureInfo { get; set; } = new();

    /// <summary>
    /// The version the stack was fixed in.
    /// </summary>
    public string? FixedInVersion { get; set; }

    /// <summary>
    /// The date the stack was fixed.
    /// </summary>
    public DateTime? DateFixed { get; set; }

    /// <summary>
    /// The stack title.
    /// </summary>
    [StringLength(1000)]
    public string Title { get; set; } = null!;

    /// <summary>
    /// The total number of occurrences in the stack.
    /// </summary>
    public int TotalOccurrences { get; set; }

    /// <summary>
    /// The date of the 1st occurrence of this stack in UTC time.
    /// </summary>
    public DateTime FirstOccurrence { get; set; }

    /// <summary>
    /// The date of the last occurrence of this stack in UTC time.
    /// </summary>
    public DateTime LastOccurrence { get; set; }

    /// <summary>
    /// The stack description.
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// If true, all future occurrences will be marked as critical.
    /// </summary>
    public bool OccurrencesAreCritical { get; set; }

    /// <summary>
    /// True when the stack was created by an event from an environment that does not send notifications and no notifying
    /// environment has reported it yet. The first occurrence in a notifying environment clears this and is reported as new.
    /// Stacks created before this field existed are not pending, so they never produce a new notification for it.
    /// </summary>
    public bool IsNewNotificationPending { get; set; }

    /// <summary>
    /// True when the stack regressed from an environment that does not send notifications and no notifying environment has
    /// reported the regression yet. The first notifying occurrence clears this and is reported as the regression.
    /// Changing the stack's status clears it.
    /// </summary>
    public bool IsRegressionNotificationPending { get; set; }

    /// <summary>
    /// The stack the errors of this one went to before the project's stacking rules or Exceptionless's stacking changed. This
    /// stack started with its status, references and description.
    /// </summary>
    [ObjectId]
    public string? PreviousStackId { get; set; }

    /// <summary>
    /// A list of references.
    /// </summary>
    public ICollection<string> References { get; set; } = new Collection<string>();

    /// <summary>
    /// A list of tags used to categorize this stack.
    /// </summary>
    public TagSet Tags { get; set; } = new();

    /// <summary>
    /// The signature used for finding duplicate stacks. (ProjectId, SignatureHash)
    /// </summary>
    public string DuplicateSignature { get; set; } = null!;

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public bool IsDeleted { get; set; }

    public bool AllowNotifications => Status != StackStatus.Fixed && Status != StackStatus.Ignored && Status != StackStatus.Discarded && Status != StackStatus.Snoozed;

    public static class KnownTypes
    {
        public const string Error = "error";
        public const string FeatureUsage = "usage";
        public const string SessionHeartbeat = "heartbeat";
        public const string Log = "log";
        public const string NotFound = "404";
        public const string Session = "session";
        public const string SessionEnd = "sessionend";
    }

    /// <summary>What a stack had before a merge named it after the pattern of its messages, so it can have it back.</summary>
    public static class KnownSignatureInfoKeys
    {
        public const string TitleBeforeMerge = "TitleBeforeMerge";
        public const string MessageBeforeMerge = "MessageBeforeMerge";
    }

    public static class KnownStatuses
    {
        public const string Open = "open";
        public const string Fixed = "fixed";
        public const string Regressed = "regressed";
        public const string Snoozed = "snoozed";
        public const string Ignored = "ignored";
        public const string Discarded = "discarded";
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // NOTE: We need to write a migration to cleanup all old stacks of 50 or more tags so there never is an error while saving.
        //if (Tags.Count > 50)
        //    yield return new ValidationResult("Tags can't include more than 50 tags.", [nameof(Tags)]);

        foreach (string? tag in Tags)
        {
            if (String.IsNullOrEmpty(tag))
            {
                yield return new ValidationResult("Tags can't be empty.", [nameof(Tags)]);
            }
            else if (tag.Length > 255)
            {
                yield return new ValidationResult("A tag cannot be longer than 255 characters.", [nameof(Tags)]);
            }
        }
    }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StackStatus
{
    [JsonStringEnumMemberName(Stack.KnownStatuses.Open)]
    [EnumMember(Value = Stack.KnownStatuses.Open)]
    Open,
    [JsonStringEnumMemberName(Stack.KnownStatuses.Fixed)]
    [EnumMember(Value = Stack.KnownStatuses.Fixed)]
    Fixed,
    [JsonStringEnumMemberName(Stack.KnownStatuses.Regressed)]
    [EnumMember(Value = Stack.KnownStatuses.Regressed)]
    Regressed,
    [JsonStringEnumMemberName(Stack.KnownStatuses.Snoozed)]
    [EnumMember(Value = Stack.KnownStatuses.Snoozed)]
    Snoozed,
    [JsonStringEnumMemberName(Stack.KnownStatuses.Ignored)]
    [EnumMember(Value = Stack.KnownStatuses.Ignored)]
    Ignored,
    [JsonStringEnumMemberName(Stack.KnownStatuses.Discarded)]
    [EnumMember(Value = Stack.KnownStatuses.Discarded)]
    Discarded
}
