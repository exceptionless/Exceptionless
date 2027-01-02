using System.Net;
using System.Text.Json;
using Exceptionless.Core;
using Exceptionless.Core.Authorization;
using Exceptionless.Core.Billing;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Billing;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Utility;
using Exceptionless.Tests.Extensions;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Assistant;
using Exceptionless.Web.Models;
using FluentRest;
using Foundatio.Caching;
using Foundatio.Lock;
using Foundatio.Repositories;
using Xunit;

namespace Exceptionless.Tests.Assistant;

/// <summary>Exie's duplicate suggestions, with a scripted model and events that go through the whole pipeline.</summary>
public sealed class AssistantDuplicateServiceTests : IntegrationTestsBase
{
    private static readonly ScriptedProvider s_provider = new();
    private readonly AssistantDuplicateService _service;
    private readonly IProjectRepository _projectRepository;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly EventPipeline _pipeline;
    private readonly ProjectData _projectData;
    private readonly AssistantPlanOptions _planOptions;

    public AssistantDuplicateServiceTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _service = GetService<AssistantDuplicateService>();
        _projectRepository = GetService<IProjectRepository>();
        _organizationRepository = GetService<IOrganizationRepository>();
        _pipeline = GetService<EventPipeline>();
        _projectData = GetService<ProjectData>();
        var billingPlans = GetService<BillingPlans>();
        _planOptions = billingPlans.MediumPlan.Assistant!;
    }

    protected override void RegisterServices(IServiceCollection services)
    {
        base.RegisterServices(services);
        services.ReplaceSingleton<IHttpClientFactory>(_ => s_provider);
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        var sampleData = GetService<SampleDataService>();
        await sampleData.CreateDataAsync();
        var appOptions = GetService<AppOptions>();
        appOptions.AssistantOptions.Enabled = true;
        appOptions.AssistantOptions.ApiKey = "test-key";
        // Everyone has Exie in development.
        appOptions.AppMode = AppMode.Staging;
        s_provider.Reset();

        // Reading the groups would start a look in the background.
        var cache = GetService<ICacheClient>();
        await cache.SetAsync(AssistantDuplicateService.GetCheckedCacheKey(TestConstants.OrganizationId, null), true);
    }

    [Fact]
    public async Task LookAsync_PairThatTheRulesMiss_IsSuggestedWithTheReasonUntilSomeoneDecides()
    {
        // Arrange
        await TurnOnAsync();
        string first = await AddErrorAsync("Acme.Orders.Place", "Acme.PaymentException", "The payment provider is not answering", count: 2);
        string second = await AddErrorAsync("Acme.Reports.Render", "System.NullReferenceException", "Object reference not set");
        s_provider.Reply(Answer(("S1", "S2", "Both start when\n the payment host is down."), ("S1", "S1", "Itself"), ("S1", "S99", "Made up"), ("S2", "S1", "The same pair again")));

        // Act
        await LookAsync();
        var groups = await GetGroupsAsync();
        var grouping = await SendRequestAsAsync<StackGrouping>(r => r.AsTestOrganizationUser().AppendPath($"stacks/{second}/grouping").StatusCodeShouldBeOk());
        await SendRequestAsync(r => r.Post().AsTestOrganizationUser().AppendPath($"stacks/{first}/not-duplicates").Content(new NotDuplicateStacksRequest { StackIds = [second] }).StatusCodeShouldBeOk());
        var decidedGroups = await GetGroupsAsync();

        // Assert
        var group = Assert.Single(groups);
        Assert.Equal(first, group.Stack.Id);
        var duplicate = Assert.Single(group.Duplicates);
        Assert.Equal(second, duplicate.Id);
        Assert.Equal(["Exie: Both start when the payment host is down."], duplicate.Reasons);
        Assert.Equal(first, Assert.Single(grouping!.Duplicates).Id);
        Assert.Empty(decidedGroups);
        Assert.Contains("at Acme.Orders.Place", Assert.Single(s_provider.Requests));
    }

    [Fact]
    public async Task LookAsync_Again_AsksOnceADayAndOnlyWhenThereIsANewStack()
    {
        // Arrange
        await TurnOnAsync();
        await AddErrorAsync("Acme.Orders.Place", "Acme.PaymentException", "The payment provider is not answering", count: 2);
        await AddErrorAsync("Acme.Reports.Render", "System.NullReferenceException", "Object reference not set");
        s_provider.Reply(Answer(("S1", "S2", "Both start when the payment host is down.")), Answer());

        // Act
        await LookAsync();
        await LookAsync();
        int sameDay = s_provider.Requests.Count;
        TimeProvider.Advance(TimeSpan.FromDays(1));
        await LookAsync();
        int withoutNewStack = s_provider.Requests.Count;
        await AddErrorAsync("Acme.Carts.Checkout", "System.TimeoutException", "The cart did not load");
        await LookAsync();

        // Assert
        Assert.Equal(1, sameDay);
        Assert.Equal(1, withoutNewStack);
        Assert.Equal(2, s_provider.Requests.Count);
        Assert.Single(await GetGroupsAsync());
    }

    [Fact]
    public async Task GetGroupsAsync_ProjectTurnsItOff_HidesWhatExieFoundUntilItIsOnAgain()
    {
        // Arrange
        await TurnOnAsync();
        await AddErrorAsync("Acme.Orders.Place", "Acme.PaymentException", "The payment provider is not answering", count: 2);
        await AddErrorAsync("Acme.Reports.Render", "System.NullReferenceException", "Object reference not set");
        s_provider.Reply(Answer(("S1", "S2", "Both start when the payment host is down.")));
        await LookAsync();

        // Act
        await TurnOnAsync(false);
        var groupsWhileOff = await GetGroupsAsync();
        await TurnOnAsync();
        var groupsWhileOn = await GetGroupsAsync();

        // Assert
        Assert.Empty(groupsWhileOff);
        Assert.Single(groupsWhileOn);
    }

    [Fact]
    public async Task LookAsync_ProviderFails_AsksAboutTheSameStacksTheNextDay()
    {
        // Arrange
        await TurnOnAsync();
        await AddErrorAsync("Acme.Orders.Place", "Acme.PaymentException", "The payment provider is not answering");
        await AddErrorAsync("Acme.Reports.Render", "System.NullReferenceException", "Object reference not set");
        s_provider.Fail();
        s_provider.Reply(Answer(("S1", "S2", "Both start when the payment host is down.")));

        // Act
        await LookAsync();
        await LookAsync();
        int sameDay = s_provider.Requests.Count;
        TimeProvider.Advance(TimeSpan.FromDays(1));
        await LookAsync();

        // Assert
        Assert.Equal(1, sameDay);
        Assert.Equal(2, s_provider.Requests.Count);
        Assert.Single(await GetGroupsAsync());
    }

    [Fact]
    public async Task LookAsync_MoreProjectsThanOnePage_LooksAtTheLastOne()
    {
        // Arrange
        await TurnOnAsync();
        var projects = Enumerable.Range(0, 100).Select(index => _projectData.GenerateProject(generateId: true, organizationId: TestConstants.OrganizationId, name: $"Acme {index}"));
        await _projectRepository.AddAsync(projects, o => o.ImmediateConsistency());
        await AddErrorAsync("Acme.Orders.Place", "Acme.PaymentException", "The payment provider is not answering");
        await AddErrorAsync("Acme.Reports.Render", "System.NullReferenceException", "Object reference not set");
        s_provider.Reply(Answer());

        // Act
        await LookAsync();

        // Assert
        Assert.Single(s_provider.Requests);
    }

    [Fact]
    public async Task LookAsync_MoreTextThanFitsInOneRequest_ComparesTheRestTheNextDay()
    {
        // Arrange
        await TurnOnAsync();
        const int stackCount = 20;
        for (int index = 0; index < stackCount; index++)
        {
            // JSON escapes each of these characters to six.
            string message = new((char)('\u4e00' + index), 300);
            await AddErrorAsync($"Acme.Service{index}.Run", $"Acme.Failure{index}Exception", message, inner: new InnerError { Type = "Acme.InnerException", Message = message, Inner = new InnerError { Type = "Acme.InnerException", Message = message } });
        }

        s_provider.Reply(Answer(), Answer());

        // Act
        await LookAsync();
        TimeProvider.Advance(TimeSpan.FromDays(1));
        await LookAsync();

        // Assert
        Assert.Equal(2, s_provider.Requests.Count);
        var counts = s_provider.Requests.Select(CountStacks).ToList();
        Assert.InRange(counts[0], 2, stackCount - 1);
        Assert.InRange(counts[1], 2, stackCount - 1);
    }

    [Fact]
    public void Describe_NestedErrorsWithManyFrames_KeepsTheFilesAndTheCause()
    {
        // Arrange
        var frames = Enumerable.Range(1, 40).Select(index => new StackFrame { Name = "parse", FileName = $"/app/acme/reports/part{index}.py" }).ToList();
        var error = new Error
        {
            Type = "ReportError",
            Message = "The report failed",
            StackTrace = [frames[0], frames[0], .. frames],
            Inner = new InnerError { Type = "Wrapper1", StackTrace = [.. frames], Inner = new InnerError { Type = "Wrapper2", StackTrace = [.. frames], Inner = new InnerError { Type = "KeyError", Message = "'total'", StackTrace = [frames[7]] } } }
        };

        // Act
        string description = AssistantDuplicateService.Describe(error);

        // Assert
        Assert.StartsWith("ReportError: The report failed\n at parse (reports/part1.py)\n at parse (reports/part2.py)\n", description);
        Assert.EndsWith("KeyError: 'total'\n at parse (reports/part8.py)", description);
        Assert.InRange(description.Length, 1, 1_250);
    }

    [Fact]
    public void ParseReply_MorePairsThanAskedFor_KeepsTheSurest()
    {
        // Arrange
        var stacks = Enumerable.Range(1, 30).Select(index => new Stack { Id = $"stack{index}" }).ToList();
        string reply = Answer([.. Enumerable.Range(2, 29).Select(index => ("S1", $"S{index}", "The same host is down."))]);

        // Act
        var duplicates = AssistantDuplicateService.ParseReply(reply, stacks);

        // Assert
        Assert.Equal(Enumerable.Range(2, 25).Select(index => $"stack{index}"), duplicates.Select(d => d.OtherStackId));
    }

    [Fact]
    public async Task GetDuplicateStacksAsync_ProjectTurnedItOn_LooksInTheBackgroundOnlyForPeople()
    {
        // Arrange
        await TurnOnAsync();
        var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId, o => o.Cache(false));
        var billingPlans = GetService<BillingPlans>();
        organization!.PlanId = billingPlans.TrialPlan.Id;
        organization.TrialEndsUtc = TimeProvider.GetUtcNow().UtcDateTime.AddDays(7);
        await _organizationRepository.SaveAsync(organization, o => o.ImmediateConsistency().Cache());
        var userRepository = GetService<IUserRepository>();
        var user = await userRepository.GetByEmailAddressAsync(SampleDataService.TEST_ORG_USER_EMAIL);
        Assert.NotNull(user);
        user.MarkEmailAddressVerified();
        await userRepository.SaveAsync(user, o => o.ImmediateConsistency().Cache());
        var tokenRepository = GetService<ITokenRepository>();
        var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
        var apiKey = await tokenRepository.AddAsync(new Token { Id = StringExtensions.GetNewToken(), OrganizationId = organization.Id, Type = TokenType.Access, Scopes = [AuthorizationRoles.User], CreatedUtc = utcNow, UpdatedUtc = utcNow }, o => o.ImmediateConsistency().Cache());
        await AddErrorAsync("Acme.Orders.Place", "Acme.PaymentException", "The payment provider is not answering");
        await AddErrorAsync("Acme.Reports.Render", "System.NullReferenceException", "Object reference not set");
        s_provider.Reply(Answer(("S1", "S2", "Both start when the payment host is down.")));
        var cache = GetService<ICacheClient>();
        string cacheKey = AssistantDuplicateService.GetCheckedCacheKey(organization.Id, null);
        await cache.RemoveAsync(cacheKey);

        // Act
        await SendRequestAsync(r => r.BearerToken(apiKey.Id).AppendPath($"organizations/{organization.Id}/duplicate-stacks").StatusCodeShouldBeOk());
        bool startedForApiKey = await cache.ExistsAsync(cacheKey);
        await GetGroupsAsync();
        await WaitForBackgroundLookAsync();
        var groups = await GetGroupsAsync();

        // Assert
        Assert.False(startedForApiKey);
        Assert.Single(groups);
        Assert.Single(s_provider.Requests);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0.0001)]
    public async Task LookAsync_TurnedOffOrHalfOfTheMonthlyLimitUsed_SendsNothing(bool isTurnedOn, double usageLeft)
    {
        // Arrange
        if (isTurnedOn)
            await TurnOnAsync();

        await AddErrorAsync("Acme.Orders.Place", "Acme.PaymentException", "The payment provider is not answering");
        await AddErrorAsync("Acme.Reports.Render", "System.NullReferenceException", "Object reference not set");
        var usageService = GetService<AssistantUsageService>();
        await usageService.RecordProviderUsageAsync(TestConstants.OrganizationId, new AssistantProviderUsage(1, 1, _planOptions.MaximumMonthlyCostUsd * (decimal)(1 - usageLeft) / 2 + 0.001m));

        // Act
        await LookAsync();

        // Assert
        Assert.Empty(s_provider.Requests);
    }

    [Fact]
    public async Task ChangeStackingSettingsAsync_AssistantDuplicates_NeedAPlanWithExieOnlyToTurnOn()
    {
        // Arrange
        var turnOn = new UpdateProjectStackingSettings { AssistantDuplicatesEnabled = true };
        var turnOff = new UpdateProjectStackingSettings { AssistantDuplicatesEnabled = false };
        string freePath = $"projects/{SampleDataService.FREE_PROJECT_ID}/stacking";
        string path = $"projects/{TestConstants.ProjectId}/stacking";
        await AddErrorAsync("Acme.Orders.Place", "Acme.PaymentException", "The payment provider is not answering");
        await AddErrorAsync("Acme.Reports.Render", "System.NullReferenceException", "Object reference not set");
        s_provider.Reply(Answer(("S1", "S2", "Both start when the payment host is down.")));

        // Act
        var problem = await SendRequestAsAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(r => r.Put().AsFreeOrganizationUser().AppendPath(freePath).Content(turnOn).StatusCodeShouldBeUpgradeRequired());
        await SendRequestAsync(r => r.Put().AsFreeOrganizationUser().AppendPath(freePath).Content(turnOff).StatusCodeShouldBeOk());
        var before = await SendRequestAsAsync<ProjectStackingSettings>(r => r.AsTestOrganizationUser().AppendPath(path).StatusCodeShouldBeOk());
        await SendRequestAsync(r => r.Put().AsTestOrganizationUser().AppendPath(path).Content(turnOn).StatusCodeShouldBeOk());
        await WaitForBackgroundLookAsync();
        var groups = await GetGroupsAsync();
        var on = await SendRequestAsAsync<ProjectStackingSettings>(r => r.AsTestOrganizationUser().AppendPath(path).StatusCodeShouldBeOk());
        var off = await SendRequestAsAsync<ProjectStackingSettings>(r => r.Put().AsTestOrganizationUser().AppendPath(path).Content(turnOff).StatusCodeShouldBeOk());

        // Assert
        Assert.Equal("Exie is available on Medium plans and higher.", problem!.Detail ?? problem.Title);
        Assert.Single(groups);
        Assert.False(before!.AssistantDuplicatesEnabled);
        Assert.True(on!.AssistantDuplicatesEnabled);
        Assert.False(off!.AssistantDuplicatesEnabled);
    }

    private Task LookAsync() => _service.LookAsync(TestConstants.OrganizationId, null, _planOptions, TestCancellationToken);

    private async Task WaitForBackgroundLookAsync()
    {
        await s_provider.WaitForRequestAsync(TestCancellationToken);

        // The look holds this until it has saved what it found.
        var lockProvider = GetService<ILockProvider>();
        await using var projectLock = await lockProvider.AcquireAsync(AssistantDuplicateService.GetProjectLockKey(TestConstants.OrganizationId, TestConstants.ProjectId), cancellationToken: TestCancellationToken);
    }

    private static int CountStacks(string request) => request.Split("\\u0022stack\\u0022:").Length - 1;

    private async Task TurnOnAsync(bool isEnabled = true)
    {
        var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false));
        await _projectRepository.SetAssistantDuplicatesEnabledAsync(project!, isEnabled);
    }

    private async Task<string> AddErrorAsync(string method, string type, string message, int count = 1, InnerError? inner = null)
    {
        string[] names = method.Split('.');
        string stackId = String.Empty;
        for (int index = 0; index < count; index++)
        {
            var organization = await _organizationRepository.GetByIdAsync(TestConstants.OrganizationId, o => o.Cache(false));
            var project = await _projectRepository.GetByIdAsync(TestConstants.ProjectId, o => o.Cache(false));
            var error = new Error { Type = type, Message = message, Inner = inner, StackTrace = [new StackFrame { DeclaringNamespace = names[0], DeclaringType = names[1], Name = names[2] }] };
            var context = await _pipeline.RunAsync(new PersistentEvent
            {
                OrganizationId = TestConstants.OrganizationId,
                ProjectId = TestConstants.ProjectId,
                Type = Event.KnownTypes.Error,
                Date = TimeProvider.GetUtcNow(),
                Data = new DataDictionary { [Event.KnownDataKeys.Error] = error }
            }, organization!, project!);
            Assert.False(context.HasError, context.ErrorMessage);
            stackId = context.Stack!.Id;
            if (index > 0)
            {
                var stackRepository = GetService<IStackRepository>();
                var utcNow = TimeProvider.GetUtcNow().UtcDateTime;
                await stackRepository.IncrementEventCounterAsync(TestConstants.OrganizationId, TestConstants.ProjectId, stackId, utcNow, utcNow, 1);
            }

            await RefreshDataAsync();
        }

        return stackId;
    }

    private async Task<IReadOnlyList<DuplicateStackGroup>> GetGroupsAsync()
        => (await SendRequestAsAsync<List<DuplicateStackGroup>>(r => r.AsTestOrganizationUser().AppendPath($"organizations/{TestConstants.OrganizationId}/duplicate-stacks").StatusCodeShouldBeOk()))!;

    private static string Answer(params (string A, string B, string Reason)[] pairs)
        => $"Here it is: {JsonSerializer.Serialize(new { duplicates = pairs.Select(p => new { a = p.A, b = p.B, reason = p.Reason }) })}";

    private sealed class ScriptedProvider : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Queue<string> _answers = new();
        private int _failures;
        private TaskCompletionSource _requested = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> Requests { get; } = [];

        public Task WaitForRequestAsync(CancellationToken cancellationToken) => _requested.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        /// <summary>Fails the next request.</summary>
        public void Fail() => _failures = 1;

        public void Reply(params string[] answers) => Array.ForEach(answers, _answers.Enqueue);

        public void Reset()
        {
            _answers.Clear();
            Requests.Clear();
            _failures = 0;
            _requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            _requested.TrySetResult();
            if (Interlocked.Exchange(ref _failures, 0) > 0)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    choices = new[] { new { message = new { content = _answers.Dequeue() } } },
                    usage = new { prompt_tokens = 1000, completion_tokens = 100, cost = 0.01m }
                })
            };
        }
    }
}
