using Exceptionless.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Migrations;

public sealed class AddStackPredefinedSavedViews : AddPredefinedSavedViewsMigration
{
    internal static readonly IReadOnlyList<string> PredefinedKeys = ["stacks:new-errors", "stacks:most-frequent-logs"];

    public AddStackPredefinedSavedViews(IOrganizationRepository organizationRepository, ISavedViewRepository savedViewRepository, ILoggerFactory loggerFactory)
        : base(13, PredefinedKeys, organizationRepository, savedViewRepository, loggerFactory)
    {
    }
}
