using System.ComponentModel.DataAnnotations;

namespace Exceptionless.Core.Models;

public class NotificationSettings
{
    public bool SendDailySummary { get; set; }
    public bool ReportNewErrors { get; set; }
    public bool ReportCriticalErrors { get; set; }
    public bool ReportEventRegressions { get; set; }
    public bool ReportNewEvents { get; set; }
    public bool ReportCriticalEvents { get; set; }

    /// <summary>
    /// The user's rate notification rules. Leave this out when saving to keep the current rules.
    /// </summary>
    [MaxLength(RateNotification.MaximumPerUser)]
    public List<RateNotification>? RateNotifications { get; set; }
}
