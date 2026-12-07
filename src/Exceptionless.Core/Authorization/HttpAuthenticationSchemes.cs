using System.Net;

namespace Exceptionless.Core.Authorization;

public static class HttpAuthenticationSchemes
{
    public const string Basic = nameof(AuthenticationSchemes.Basic);
    public const string Bearer = "Bearer";
}
