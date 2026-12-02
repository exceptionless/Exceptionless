using System.Text.RegularExpressions;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java.Frameworks;

/// <summary>
/// Spring Framework and Spring Boot. Request handling wraps controller errors in servlet exceptions, and Spring's data access
/// exceptions translate the JDBC or JPA error inside them; the stack uses the error that happened. HTTP client errors carry
/// their status code.
/// </summary>
public sealed partial class SpringRules : StackingRuleSet
{
    public override string Platform => JavaPlatform.PlatformName;
    public override string Name => "spring";

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule { Kind = FrameKind.Library, Prefixes = ["org.springframework."] },
        new WrapperErrorRule
        {
            Types =
            [
                "org.springframework.web.util.NestedServletException", "org.springframework.web.servlet.ServletException",
                "jakarta.servlet.ServletException", "javax.servlet.ServletException",
                "org.springframework.dao.DataIntegrityViolationException", "org.springframework.dao.InvalidDataAccessResourceUsageException",
                "org.springframework.dao.InvalidDataAccessApiUsageException", "org.springframework.jdbc.UncategorizedSQLException",
                "org.springframework.orm.jpa.JpaSystemException", "org.springframework.transaction.TransactionSystemException",
                "org.springframework.beans.factory.BeanCreationException", "org.springframework.beans.factory.UnsatisfiedDependencyException"
            ]
        },
        new ErrorCodeRule
        {
            Key = "HttpStatus",
            Types =
            [
                "org.springframework.web.client.HttpClientErrorException", "org.springframework.web.client.HttpServerErrorException",
                "org.springframework.web.client.RestClientResponseException", "org.springframework.web.client.UnknownHttpStatusCodeException",
                "org.springframework.web.reactive.function.client.WebClientResponseException", "org.springframework.web.server.ResponseStatusException"
            ],
            MessagePattern = HttpStatusRegex()
        }
    ];

    // "404 Not Found: ..." (RestTemplate), "404 Not Found from GET ..." (WebClient), "404 NOT_FOUND ..." (ResponseStatusException)
    [GeneratedRegex(@"^(?<code>[1-5][0-9]{2})\b", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex HttpStatusRegex();
}
