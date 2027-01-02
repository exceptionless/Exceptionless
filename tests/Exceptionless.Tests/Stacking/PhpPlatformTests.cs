using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Platforms.Php;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

public sealed class PhpPlatformTests : TestWithLoggingBase
{
    private readonly PhpPlatform _platform = new();

    public PhpPlatformTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void Parse_ToStringWithNextSections_ReadsTheWrappedErrorsAsInnerErrors()
    {
        // Arrange
        const string trace = """
            PDOException: SQLSTATE[23000]: Integrity constraint violation: 1062 Duplicate entry 'a@example.com' in /var/www/app/vendor/doctrine/dbal/src/Driver/PDO/Statement.php:130
            Stack trace:
            #0 /var/www/app/vendor/doctrine/dbal/src/Driver/PDO/Statement.php(130): PDOStatement->execute(NULL)
            #1 /var/www/app/src/Service/UserRegistrar.php(41): Doctrine\DBAL\Driver\PDO\Statement->execute()
            #2 /var/www/app/src/Controller/RegistrationController.php(22): App\Service\UserRegistrar->register(Object(App\Entity\User))
            #3 {main}

            Next Doctrine\DBAL\Exception\UniqueConstraintViolationException: An exception occurred while executing a query: SQLSTATE[23000]: Integrity constraint violation: 1062 Duplicate entry 'a@example.com' in /var/www/app/vendor/doctrine/dbal/src/Driver/API/MySQL/ExceptionConverter.php:56
            Stack trace:
            #0 /var/www/app/src/Service/UserRegistrar.php(41): Doctrine\DBAL\Driver\API\MySQL\ExceptionConverter->convert(Object(PDOException))
            #1 /var/www/app/src/Controller/RegistrationController.php(22): App\Service\UserRegistrar->register(Object(App\Entity\User))
            #2 {main}
            """;

        // Act
        var parsed = _platform.Parse(trace, StackingVersions.Latest);

        // Assert
        Assert.Equal("Doctrine\\DBAL\\Driver\\API\\MySQL", parsed.Frames[0].DeclaringNamespace);
        Assert.Equal(3, parsed.Frames.Count);
        var inner = Assert.Single(parsed.InnerErrors);
        Assert.Equal("PDOException", inner.Type);
        Assert.Equal("SQLSTATE[23000]: Integrity constraint violation: 1062 Duplicate entry 'a@example.com'", inner.Message);
        Assert.Equal("PDOStatement", inner.Frames[0].DeclaringType);
        Assert.Equal("/var/www/app/src/Service/UserRegistrar.php", inner.Frames[2].FileName);
    }

    [Fact]
    public void Parse_Php5ToString_ReadsTheQuotedTypeAndMessage()
    {
        // Arrange
        const string trace = """
            exception 'PDOException' with message 'SQLSTATE[40001]: Serialization failure: 1213 Deadlock found' in /var/www/app/vendor/laravel/framework/src/Illuminate/Database/Connection.php:380
            Stack trace:
            #0 /var/www/app/vendor/laravel/framework/src/Illuminate/Database/Connection.php(380): PDOStatement->execute(Array)
            #1 {main}

            Next exception 'Illuminate\Database\QueryException' with message 'SQLSTATE[40001]: Serialization failure: 1213 Deadlock found (SQL: update `jobs` set `reserved` = 1)' in /var/www/app/vendor/laravel/framework/src/Illuminate/Database/Connection.php:614
            Stack trace:
            #0 /var/www/app/vendor/laravel/framework/src/Illuminate/Database/Connection.php(570): Illuminate\Database\Connection->runQueryCallback('update `jobs` s...', Array, Object(Closure))
            #1 {main}
            """;

        // Act
        var inner = Assert.Single(_platform.Parse(trace, StackingVersions.Latest).InnerErrors);

        // Assert
        Assert.Equal("PDOException", inner.Type);
        Assert.Equal("SQLSTATE[40001]: Serialization failure: 1213 Deadlock found", inner.Message);
    }

    [Theory]
    [InlineData("#0 /var/www/app/vendor/laravel/framework/src/Illuminate/Routing/Controller.php(54): App\\Http\\Controllers\\OrderController->show('42')\n#1 /var/www/app/vendor/laravel/framework/src/Illuminate/Routing/ControllerDispatcher.php(43): Illuminate\\Routing\\Controller->callAction('show', Array)", null)]
    [InlineData("#0 /var/www/vendor/stripe/stripe-php/lib/ApiRequestor.php(196): Stripe\\Exception\\CardException::factory('Your card was d...', 402)\n#1 /var/www/vendor/stripe/stripe-php/lib/ApiRequestor.php(156): Stripe\\ApiRequestor::_specificAPIError('{...', 402)", "/var/www/vendor/stripe/stripe-php/lib/ApiRequestor.php")]
    [InlineData("#0 /var/www/html/vendor/magento/framework/Interception/Interceptor.php(58): Acme\\Checkout\\Model\\FeeCalculator->calculate()\n#1 /var/www/html/generated/code/Acme/Checkout/Model/FeeCalculator/Interceptor.php(23): Acme\\Checkout\\Model\\FeeCalculator\\Interceptor->___callParent('calculate', Array)", null)]
    [InlineData("#0 /var/www/html/checkout.php(31): format_price('12,50')\n#1 {main}", "/var/www/html/checkout.php")]
    public void Parse_FirstFrameWithoutThrowSite_RunsWhereItsCallerDoesOnlyInTheSamePackage(string trace, string? expectedFile)
    {
        // Arrange is provided by the theory data.

        // Act
        var frames = _platform.Parse(trace, StackingVersions.Latest).Frames;

        // Assert
        Assert.Equal(expectedFile, frames[0].FileName);
    }

    [Theory]
    [InlineData("JsonException: Syntax error in /var/www/app/src/Importer.php:31\nStack trace:\n#0 /var/www/app/src/Importer.php(31): json_decode('{', true, 512, 4194304)\n#1 {main}", true)]
    [InlineData("ErrorException: Undefined variable $qty in /var/www/html/templates/cart.php:12\nStack trace:\n#0 /var/www/html/templates/cart.php(12): exception_error_handler(2, 'Undefined varia...', '/var/www/html/t...', 12)\n#1 {main}", true)]
    [InlineData("RuntimeException: Out of stock in /var/www/app/src/Cart.php:44\nStack trace:\n#0 /var/www/app/src/Checkout.php(18): App\\Cart->reserve()\n#1 {main}", false)]
    public void IsRuntimeFrame_FirstFrameThrownOnTheLineThatCalledIt_IsSkipped(string trace, bool expected)
    {
        // Arrange is provided by the theory data.

        // Act
        var frame = _platform.Parse(trace, StackingVersions.Latest).Frames[0];

        // Assert
        Assert.Equal(expected, _platform.IsRuntimeFrame(frame, _platform.Describe(frame, StackingVersions.Latest), StackingVersions.Latest));
    }

    [Theory]
    [InlineData("#0 /var/www/app/storage/framework/views/4b2e1f0c.php(5): Illuminate\\Foundation\\Bootstrap\\HandleExceptions->handleError(2)\n#1 /var/www/app/vendor/laravel/framework/src/Illuminate/Filesystem/Filesystem.php(123): require('/var/www/app/st...')", 1, "views/4b2e1f0c.php")]
    [InlineData("#0 /var/www/html/wp-content/themes/acme/template-parts/hero.php(9): get_field('headline')\n#1 /var/www/html/wp-includes/template.php(812): require('/var/www/html/w...')", 1, "template-parts/hero.php")]
    [InlineData("#0 /var/www/app/scripts/add_status_column.php(14): PDO->prepare('ALTER TABLE...')\n#1 {main}", 1, "scripts/add_status_column.php")]
    [InlineData("#0 /var/www/app/src/Pricing/RuleEngine.php(27) : eval()'d code(7): discount_rule_42(Array)\n#1 /var/www/app/src/Pricing/RuleEngine.php(27): eval()", 1, "Pricing/RuleEngine.php")]
    public void GetKey_IncludedFilesAndScripts_AreNamedByTheirFile(string trace, int index, string expected)
    {
        // Arrange is provided by the theory data.

        // Act
        var frames = _platform.Parse(trace, StackingVersions.Latest).Frames;

        // Assert
        Assert.Equal(expected, GetKey(frames[index]));
    }

    [Theory]
    [InlineData("App\\Services\\PriceService->App\\Services\\{closure}(Array)")]
    [InlineData("App\\Services\\PriceService->{closure:App\\Services\\PriceService::totals():40}(Array)")]
    [InlineData("App\\Services\\PriceService->{closure:{closure:App\\Services\\PriceService::totals():40}:41}(Array)")]
    public void GetKey_ClosureOnAnyPhpVersion_IsNamedByItsClass(string function)
    {
        // Arrange
        string trace = $"#0 /var/www/app/app/Services/PriceService.php(41): array_map(Object(Closure), Array)\n#1 [internal function]: {function}\n#2 /var/www/app/app/Services/PriceService.php(40): array_map(Object(Closure), Array)";

        // Act
        var frames = _platform.Parse(trace, StackingVersions.Latest).Frames;

        // Assert
        Assert.Equal("App\\Services\\PriceService::closure", GetKey(frames[1]));
    }

    [Theory]
    [InlineData("Illuminate\\Routing\\RouteFileRegistrar->{closure}()")]
    [InlineData("Illuminate\\Routing\\RouteFileRegistrar->{closure:/var/www/app/routes/web.php:12}()")]
    public void Describe_ClosureBoundToAnotherFilesClass_IsTheCodeOfItsFile(string function)
    {
        // Arrange
        string trace = $"#0 /var/www/app/routes/web.php(14): GuzzleHttp\\Client->get('https://...')\n#1 /var/www/app/vendor/laravel/framework/src/Illuminate/Routing/Route.php(238): {function}";

        // Act
        var frame = _platform.Parse(trace, StackingVersions.Latest).Frames[1];

        // Assert
        Assert.Null(_platform.GetNamespace(frame));
        Assert.Equal("routes/web.php:closure", GetKey(frame));
    }

    [Theory]
    [InlineData("App\\Contracts\\PaymentGateway@anonymous\0/var/www/html/app/Providers/AppServiceProvider.php:28$0->charge(Object(App\\Models\\Order))")]
    [InlineData("App\\Contracts\\PaymentGateway@anonymous\0/var/www/releases/20250301/app/Providers/AppServiceProvider.php:31$1->charge(Object(App\\Models\\Order))")]
    [InlineData("App\\Contracts\\PaymentGateway@anonymousC:\\inetpub\\shop\\app\\Providers\\AppServiceProvider.php:28$0->charge(Object(App\\Models\\Order))")]
    public void GetKey_AnonymousClass_LeavesOutWhereItIsDeclared(string function)
    {
        // Arrange
        string trace = $"#0 /var/www/html/app/Services/CheckoutService.php(51): {function}";

        // Act
        var frame = _platform.Parse(trace, StackingVersions.Latest).Frames[0];

        // Assert
        Assert.Equal("App\\Contracts", frame.DeclaringNamespace);
        Assert.Equal("App\\Contracts\\PaymentGateway@anonymous::charge", GetKey(frame));
    }

    [Theory]
    [InlineData("SQLSTATE[23000]: Integrity constraint violation: 1062 Duplicate entry 'a@example.com' for key 'users_email_unique' (Connection: mysql, SQL: insert into `users` (`email`) values (a@example.com))")]
    [InlineData("SQLSTATE[23000]: Integrity constraint violation: 1062 Duplicate entry 'a@example.com' for key 'users_email_unique' (SQL: insert into `users` (`email`) values (a@example.com))")]
    public void NormalizeMessage_QueryException_LeavesOutTheQuery(string message)
    {
        // Arrange is provided by the theory data.

        // Act
        string normalized = _platform.NormalizeMessage(message, "Illuminate\\Database\\QueryException", StackingVersions.Latest);

        // Assert
        Assert.Equal("SQLSTATE[23000]: Integrity constraint violation: 1062 Duplicate entry 'a@example.com' for key 'users_email_unique'", normalized);
    }

    [Fact]
    public void CountFrameLines_FatalErrorWithOnlyMain_IsPhp()
    {
        // Arrange
        const string trace = "#0 {main}";

        // Act
        int count = _platform.CountFrameLines(trace, StackingVersions.Latest);
        string? shape = _platform.GetTraceShape(trace, "Symfony\\Component\\ErrorHandler\\Error\\FatalError", "Allowed memory size of 134217728 bytes exhausted", StackingVersions.Latest);

        // Assert
        Assert.Equal(1, count);
        Assert.Null(shape);
    }

    private string GetKey(StackFrame frame)
    {
        var description = _platform.Describe(frame, StackingVersions.Latest);
        return _platform.GetKey(frame, description, StackingVersions.Latest).Key;
    }
}
