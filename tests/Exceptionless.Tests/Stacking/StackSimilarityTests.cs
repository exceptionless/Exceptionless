using Exceptionless.Core.Models;
using Exceptionless.Core.Services;
using Exceptionless.Core.Stacking;
using Exceptionless.DateTimeExtensions;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

/// <summary>Which stacks are suggested as one problem. A wrong suggestion costs trust, so what isn't suggested matters as much.</summary>
public sealed class StackSimilarityTests : TestWithLoggingBase
{
    private static readonly DateTime s_dateUtc = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    public StackSimilarityTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    // A stack from before platform-aware stacking has the method's parameters.
    [InlineData("Acme.OrderException", "Acme.Orders.OrderService.Place(System.String id)", "Order 5 failed", "Acme.OrderException", "Acme.Orders.OrderService.Place", "Order 7 failed", "Same exception type: OrderException|Same method")]
    // Renamed.
    [InlineData("System.NullReferenceException", "Acme.OrderService.PlaceOrder", "Object reference not set to an instance of an object.", "System.NullReferenceException", "Acme.OrderService.PlaceOrderAsync", "Object reference not set to an instance of an object.", "Same exception type: NullReferenceException|Same message|PlaceOrder and PlaceOrderAsync are in the same class")]
    // Moved.
    [InlineData("TypeError", "src/cart.ts:applyDiscount", "Cannot read properties of undefined (reading 'total')", "TypeError", "src/cart/discounts.ts:applyDiscount", "Cannot read properties of undefined (reading 'total')", "Same exception type: TypeError|Same message|Same method name: applyDiscount, in cart.ts and discounts.ts")]
    [InlineData("panic", "acme/orders.applyDiscount", "runtime error: index out of range [<n>]", "panic", "acme/vendor/orders.applyDiscount", "runtime error: index out of range [<n>]", "Same exception type: panic|Same message|Same method name: applyDiscount, in acme/orders and acme/vendor/orders")]
    // One failure that reaches many places.
    [InlineData("RedisConnectionException", "Acme.Cache.Get", "No connection is available to service this operation", "RedisConnectionException", "Acme.Sessions.Refresh", "No connection is available to service this operation", "Same exception type: RedisConnectionException|Same message")]
    [InlineData("Microsoft.Data.SqlClient.SqlException", "Acme.Reports.Run", "Login failed for the reporting database", "System.Data.SqlClient.SqlException", "Acme.Exports.Start", "Login failed for the reporting database", "Same exception type from another namespace: SqlException|Same message")]
    // Values don't count, and the titles show them.
    [InlineData("Acme.OrderException", "Acme.Orders.OrderService.Place", "Unable to place the order 5", "Acme.OrderException", "Acme.Orders.OrderJob.Place", "Unable to place the order 7", "Same exception type: OrderException|Same message, apart from its values|Same method name: Place, in OrderService and OrderJob")]
    // The same failure with another type.
    [InlineData("Acme.PaymentException", "Acme.Payments.Charge", "The payment provider refused the card", "Acme.CardException", "Acme.Payments.Charge", "The payment provider refused the card", "Different exception types: PaymentException and CardException|Same message|Same method")]
    public void Compare_ErrorsOfOneProblem_SaysWhyTheyMatch(string type, string method, string message, string otherType, string otherMethod, string otherMessage, string expectedReasons)
    {
        // Arrange
        var stack = new StackSimilarity(CreateError(type, method, message));
        var other = new StackSimilarity(CreateError(otherType, otherMethod, otherMessage));

        // Act
        var match = stack.Compare(other);
        var reverse = other.Compare(stack);

        // Assert
        Assert.NotNull(match);
        Assert.Equal(expectedReasons.Split('|'), match.Reasons);
        Assert.Equal(match.Score, reverse?.Score);
    }

    [Theory]
    // The message of a bug in code names the kind of mistake, not the mistake.
    [InlineData("System.NullReferenceException", "Acme.Orders.Place", "Object reference not set to an instance of an object.", "System.NullReferenceException", "Acme.Carts.Clear", "Object reference not set to an instance of an object.")]
    [InlineData("TypeError", "src/cart.ts:clear", "Cannot read properties of undefined (reading 'id')", "TypeError", "src/orders.ts:submit", "Cannot read properties of undefined (reading 'id')")]
    [InlineData("panic", "acme/orders.Place", "runtime error: index out of range [<n>] with length <n>", "panic", "acme/carts.Clear", "runtime error: index out of range [<n>] with length <n>")]
    [InlineData("panic", "orders::place", "called `Option::unwrap()` on a `None` value", "panic", "carts::clear", "called `Option::unwrap()` on a `None` value")]
    // Too common to mean the code moved.
    [InlineData("System.NullReferenceException", "Acme.Orders.Handle", "Object reference not set to an instance of an object.", "System.NullReferenceException", "Acme.Carts.Handle", "Object reference not set to an instance of an object.")]
    // Another method of the class.
    [InlineData("System.NullReferenceException", "Acme.OrderService.PlaceOrder", "Object reference not set to an instance of an object.", "System.NullReferenceException", "Acme.OrderService.CancelOrder", "Object reference not set to an instance of an object.")]
    // Too few words to tell.
    [InlineData("Acme.ApiException", "Acme.Orders.Place", "Not found", "Acme.ApiException", "Acme.Users.Find", "Not found")]
    [InlineData("Acme.ApiException", "Acme.Orders.Place", "The order has no items to ship", "Acme.ApiException", "Acme.Users.Find", "The user has no address to bill")]
    [InlineData("Acme.OrderException", "Acme.Orders.Place", "The order has no items", "Acme.UserException", "Acme.Users.Find", "The user has no address")]
    public void Compare_DifferentProblems_AreNotSuggested(string type, string method, string message, string otherType, string otherMethod, string otherMessage)
    {
        // Arrange
        var stack = new StackSimilarity(CreateError(type, method, message));
        var other = new StackSimilarity(CreateError(otherType, otherMethod, otherMessage));

        // Act
        var match = stack.Compare(other);

        // Assert
        Assert.Null(match);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(20, false)]
    public void Compare_RenamedMethodWithAnotherMessage_MatchesWhenOneStartedAsTheOtherStopped(int hoursLater, bool expected)
    {
        // Arrange
        var before = CreateError("Acme.ApiException", "Acme.Api.GetOrder", "Order 5 is locked by alice");
        before.TotalOccurrences = 40;
        before.LastOccurrence = s_dateUtc;
        var after = CreateError("Acme.ApiException", "Acme.Api.GetOrderAsync", "Could not read the order");
        after.FirstOccurrence = expected ? s_dateUtc.AddHours(hoursLater) : s_dateUtc.SubtractHours(hoursLater);

        // Act
        var match = new StackSimilarity(before).Compare(new StackSimilarity(after));

        // Assert
        Assert.Equal(expected, match?.Reasons.Contains("One started when the other stopped") is true);
    }

    [Theory]
    [InlineData("Conversion failed when converting the value to data type int", "Cannot drop the column because it doesn't exist in the table", false)]
    [InlineData("Login failed for the reporting database", "Login failed for the reporting database server", true)]
    [InlineData("Login failed for the reporting database", "2 errors while nightly export ran on worker three: Login failed for the reporting database", true)]
    public void Compare_OneLibraryMethod_MatchesWhenTheMessagesAreAlike(string message, string otherMessage, bool expected)
    {
        // Arrange
        var stack = CreateError("SqlException", "Microsoft.Data.SqlClient.SqlConnection.OnError", message);
        stack.SignatureInfo["Message"] = message;
        var other = CreateError("SqlException", "Microsoft.Data.SqlClient.SqlConnection.OnError", otherMessage);
        other.SignatureInfo["Message"] = otherMessage;

        // Act
        var match = new StackSimilarity(stack).Compare(new StackSimilarity(other));

        // Assert
        Assert.Equal(expected, match is not null);
    }

    [Fact]
    public void Compare_ErrorsWithDifferentCodes_AreNotSuggested()
    {
        // Arrange
        var deadlock = CreateError("SqlException", "Acme.Orders.Save", "The statement was stopped by the server");
        deadlock.SignatureInfo["Number"] = "1205";
        var timeout = CreateError("SqlException", "Acme.Orders.Save", "The statement was stopped by the server");
        timeout.SignatureInfo["Number"] = "-2";

        // Act
        var match = new StackSimilarity(deadlock).Compare(new StackSimilarity(timeout));

        // Assert
        Assert.Null(match);
    }

    [Theory]
    [InlineData("User alice signed in", "User bob signed in", true)]
    [InlineData("Import of customers finished in <n> ms", "Import of products finished in <n> ms", true)]
    [InlineData("Order accepted", "Order rejected", false)]
    [InlineData("User alice signed in", "User alice locked out", false)]
    [InlineData("User alice signed in", "User alice signed in from Berlin", false)]
    public void Compare_LogMessages_MatchWhenTheyComeFromOneTemplate(string message, string other, bool expected)
    {
        // Arrange
        var stack = new StackSimilarity(CreateLog("Acme.Auth", message));

        // Act
        var match = stack.Compare(new StackSimilarity(CreateLog("Acme.Auth", other)));
        var otherSource = stack.Compare(new StackSimilarity(CreateLog("Acme.Other", other)));

        // Assert
        Assert.Equal(expected, match is not null);
        Assert.Null(otherSource);
    }

    [Theory]
    [InlineData("info", "info", true)]
    [InlineData("info", null, true)]
    [InlineData("info", "error", false)]
    public void Compare_LogMessagesOfAnotherLevel_AreNotSuggested(string level, string? otherLevel, bool expected)
    {
        // Arrange
        var stack = CreateLog("Acme.Auth", "User alice signed in");
        stack.SignatureInfo["Level"] = level;
        var other = CreateLog("Acme.Auth", "User bob signed in");
        if (otherLevel is not null)
            other.SignatureInfo["Level"] = otherLevel;

        // Act
        var match = new StackSimilarity(stack).Compare(new StackSimilarity(other));

        // Assert
        Assert.Equal(expected, match is not null);
    }

    [Fact]
    public void FindGroups_StacksOfSeveralProblems_GroupsEachWithItsBiggestStack()
    {
        // Arrange
        var users = new[] { "alice", "bob", "carol", "dave" }.Select((name, index) => CreateLog("Acme.Auth", $"User {name} signed in", occurrences: index + 1)).ToList();
        var redis = new[] { "Acme.Cache.Get", "Acme.Sessions.Refresh" }.Select((method, index) => CreateError("RedisConnectionException", method, "No connection is available to service this operation", 100 - index)).ToList();
        var unrelated = CreateError("Acme.OrderException", "Acme.Orders.Place", "The order has no items");
        var separated = CreateLog("Acme.Auth", "User erin signed in");
        separated.NotDuplicateStackIds = [users[3].Id];

        // Act
        var groups = StackDuplicateService.FindGroups([.. users, .. redis, unrelated, separated]);

        // Assert
        Assert.Equal(2, groups.Count);
        var logins = Assert.Single(groups, g => g.Stack.Type is Stack.KnownTypes.Log);
        Assert.Equal(users[3].Id, logins.Stack.Id);
        Assert.Equal(users.Take(3).Select(s => s.Id).Order(), logins.Duplicates.Select(d => d.Stack.Id).Order());
        var outage = Assert.Single(groups, g => g.Stack.Type is Stack.KnownTypes.Error);
        Assert.Equal(redis[0].Id, outage.Stack.Id);
        Assert.Equal(redis[1].Id, Assert.Single(outage.Duplicates).Stack.Id);
    }

    [Theory]
    [InlineData("error", "ExceptionType=System.NullReferenceException;Method=Acme.Orders.Place", "NullReferenceException errors in Acme.Orders.Place.")]
    [InlineData("error", "ExceptionType=SqlException;Method=Acme.Orders.Place;Number=1205", "SqlException errors in Acme.Orders.Place, with Number 1205.")]
    [InlineData("error", "ExceptionType=IOException;Message=The file <path> is locked", "IOException errors, with the message “The file <path> is locked”.")]
    [InlineData("error", "Rule=timeouts", "Everything the project's stacking rule “timeouts” matches.")]
    [InlineData("error", "ExceptionType=IOException;Method=Acme.Orders.Place;Rule=disk", "IOException errors in Acme.Orders.Place, that the project's stacking rule “disk” matches.")]
    [InlineData("error", "ExceptionType=Error;StackTrace=7b0b1f", "Error errors with the same stack trace.")]
    [InlineData("error", "Feature=Checkout", "Your app decides which events belong here.")]
    [InlineData("log", "Type=log;Source=Acme.Auth;Level=warn;Message=User <n> is locked", "Log messages from Acme.Auth at level warn, with the message “User <n> is locked”.")]
    [InlineData("log", "Type=log;Rule=logins", "Everything the project's stacking rule “logins” matches.")]
    [InlineData("404", "Type=404;Source=/orders/<n>", "Requests for /orders/<n>, which doesn't exist.")]
    [InlineData("usage", "Type=usage;Source=Checkout", "Events of type usage from Checkout.")]
    public void Describe_EachKindOfStack_SaysWhichEventsBelongToIt(string type, string signature, string expected)
    {
        // Arrange
        var stack = new Stack { Type = type };
        foreach (string part in signature.Split(';'))
            stack.SignatureInfo[part[..part.IndexOf('=')]] = part[(part.IndexOf('=') + 1)..];

        // Act
        string explanation = StackExplanation.Describe(stack);

        // Assert
        Assert.Equal(expected, explanation);
    }

    private static int s_id;

    private static Stack CreateError(string type, string method, string message, int occurrences = 1) => new()
    {
        Id = $"{++s_id:x24}",
        ProjectId = "537650f3b77efe23a47914f4",
        Type = Stack.KnownTypes.Error,
        Title = message,
        SignatureInfo = new SettingsDictionary { ["ExceptionType"] = type, ["Method"] = method },
        TotalOccurrences = occurrences,
        FirstOccurrence = s_dateUtc.SubtractDays(10),
        LastOccurrence = s_dateUtc
    };

    private static Stack CreateLog(string source, string message, int occurrences = 1) => new()
    {
        Id = $"{++s_id:x24}",
        ProjectId = "537650f3b77efe23a47914f4",
        Type = Stack.KnownTypes.Log,
        Title = message,
        SignatureInfo = new SettingsDictionary { ["Type"] = "log", ["Source"] = source, ["Level"] = "info", ["Message"] = message },
        TotalOccurrences = occurrences,
        FirstOccurrence = s_dateUtc.SubtractDays(10),
        LastOccurrence = s_dateUtc
    };
}
