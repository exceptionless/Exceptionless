using Exceptionless.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Migrations;

public sealed class AddSessionsPredefinedSavedView : AddPredefinedSavedViewsMigration
{
    internal const string PredefinedKey = "sessions:all";

    public AddSessionsPredefinedSavedView(IOrganizationRepository organizationRepository, ISavedViewRepository savedViewRepository, ILoggerFactory loggerFactory)
        : base(9, [PredefinedKey], organizationRepository, savedViewRepository, loggerFactory)
    {
    }
}
