using System.Reflection;
using Exceptionless.Core;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Jobs.WorkItemHandlers;
using Exceptionless.Core.Mail;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Tests.Mail;
using Foundatio.Jobs;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Foundatio.Repositories.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Exceptionless.Tests.Jobs.WorkItemHandlers;

public sealed class UsageBudgetNotificationTests : TestWithServices
{
    private const string OrganizationId = "664ec4c1f12e4f2b7a0d3101";
    private const string ProjectId = "664ec4c1f12e4f2b7a0d3201";
    private const string UserId = "664ec4c1f12e4f2b7a0d3301";

    public UsageBudgetNotificationTests(ITestOutputHelper output) : base(output) { }

    private OrganizationRepositoryProxy OrganizationRepository => (OrganizationRepositoryProxy)(object)GetService<IOrganizationRepository>();
    private ProjectRepositoryProxy ProjectRepository => (ProjectRepositoryProxy)(object)GetService<IProjectRepository>();
    private UserRepositoryProxy UserRepository => (UserRepositoryProxy)(object)GetService<IUserRepository>();
    private CountingMailer Mailer => GetService<CountingMailer>();
    private UsageService UsageService => GetService<UsageService>();

    protected override void RegisterServices(IServiceCollection services, AppOptions options)
    {
        base.RegisterServices(services, options);

        var organizationRepository = DispatchProxy.Create<IOrganizationRepository, OrganizationRepositoryProxy>();
        var projectRepository = DispatchProxy.Create<IProjectRepository, ProjectRepositoryProxy>();
        var userRepository = DispatchProxy.Create<IUserRepository, UserRepositoryProxy>();
        services.Replace(ServiceDescriptor.Singleton<IOrganizationRepository>(organizationRepository));
        services.Replace(ServiceDescriptor.Singleton<IProjectRepository>(projectRepository));
        services.Replace(ServiceDescriptor.Singleton<IUserRepository>(userRepository));

        services.AddSingleton<CountingMailer>();
        services.Replace(ServiceDescriptor.Singleton<IMailer>(serviceProvider => serviceProvider.GetRequiredService<CountingMailer>()));
    }

    [Fact]
    public async Task OrganizationHandler_LaterPageFailureRetry_SendsAllEligibleRecipientsOnce()
    {
        var (organization, _, expectedUserIds) = SetUpPagedRecipients();
        organization.BudgetAlertSettings = new OrganizationBudgetAlertSettings { Enabled = true, Thresholds = [50] };
        organization.GetCurrentUsage(TimeProvider).Total = 600_000;
        var workItem = new OrganizationBudgetAlertWorkItem
        {
            OrganizationId = OrganizationId,
            Threshold = 50,
            ThresholdEventCount = 1,
            CurrentEventCount = 1,
            EventLimit = 1,
            UsagePeriod = TimeProvider.GetUtcNow().UtcDateTime.StartOfMonth().ToEpoch()
        };
        Mailer.ThrowOnOrganizationBudgetAlertAttempt = 9;

        await Assert.ThrowsAsync<InvalidOperationException>(() => HandleAsync(GetService<OrganizationBudgetAlertWorkItemHandler>(), workItem));

        Assert.Equal(expectedUserIds.Take(8), Mailer.OrganizationBudgetAlertCalls.Select(call => call.UserId));

        Mailer.ThrowOnOrganizationBudgetAlertAttempt = null;
        await HandleAsync(GetService<OrganizationBudgetAlertWorkItemHandler>(), workItem);
        await HandleAsync(GetService<OrganizationBudgetAlertWorkItemHandler>(), workItem);

        Assert.Equal(expectedUserIds, Mailer.OrganizationBudgetAlertCalls.Select(call => call.UserId));
    }

    private (Organization Organization, Project Project, string[] ExpectedUserIds) SetUpPagedRecipients()
    {
        TimeProvider.SetUtcNow(new DateTimeOffset(2026, 8, 2, 12, 0, 0, TimeSpan.Zero));
        var organization = new Organization
        {
            Id = OrganizationId,
            Name = "Budget Organization",
            PlanId = "EX_XL",
            MaxEventsPerMonth = 1_000_000
        };
        var project = new Project { Id = ProjectId, OrganizationId = OrganizationId, Name = "Noisy Project" };
        OrganizationRepository.Organization = organization;
        ProjectRepository.Project = project;
        ProjectRepository.ProjectCount = 3;

        var users = Enumerable.Range(0, 13).Select(index => new User
        {
            Id = $"664ec4c1f12e4f2b7a0d33{index:D2}",
            OrganizationIds = new HashSet<string> { OrganizationId },
            EmailAddress = $"recipient-{index:D2}@example.org",
            IsEmailAddressVerified = index != 0,
            EmailNotificationsEnabled = index != 1
        }).ToArray();
        UserRepository.PagedUsers = users;

        return (organization, project, users.Skip(2).Select(user => user.Id).ToArray());
    }

    private static async Task HandleAsync(WorkItemHandlerBase handler, object workItem)
    {
        await using var workItemLock = await handler.GetWorkItemLockAsync(workItem, TestContext.Current.CancellationToken);
        Assert.NotNull(workItemLock);
        var context = new WorkItemContext(workItem, "test-job", workItemLock, TestContext.Current.CancellationToken, static (_, _) => Task.CompletedTask);
        await handler.HandleItemAsync(context);
    }

    private class OrganizationRepositoryProxy : DispatchProxy
    {
        public Organization? Organization { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "GetByIdAsync")
                return Task.FromResult(Organization);

            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    private class ProjectRepositoryProxy : DispatchProxy
    {
        public Project? Project { get; set; }
        public int ProjectCount { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name switch
            {
                "GetByIdAsync" => Task.FromResult(Project),
                "GetCountByOrganizationIdAsync" => Task.FromResult(new CountResult(ProjectCount, null, null)),
                _ => throw new NotSupportedException(targetMethod?.Name)
            };
        }
    }

    private class UserRepositoryProxy : DispatchProxy
    {
        public FindResults<User> Users { get; set; } = new();
        public User[]? PagedUsers { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "GetByOrganizationIdAsync")
            {
                if (PagedUsers is not null)
                {
                    string organizationId = (string)args![0]!;
                    var commandOptions = (args[1] as CommandOptionsDescriptor<User>).Configure();
                    var users = PagedUsers.Where(user => user.OrganizationIds.Contains(organizationId))
                        .OrderBy(user => user.EmailAddress, StringComparer.Ordinal).ToArray();
                    return Task.FromResult(GetPage(users, 1, commandOptions.GetLimit()));
                }

                return Task.FromResult(Users);
            }

            throw new NotSupportedException(targetMethod?.Name);
        }

        private static FindResults<User> GetPage(User[] users, int page, int pageSize)
        {
            var hits = users.Skip((page - 1) * pageSize).Take(pageSize)
                .Select(user => new FindHit<User>(user.Id, user, 0, null, null, null));
            var results = new FindResults<User>(hits, users.Length,
                getNextPageFunc: previous => Task.FromResult(GetPage(users, previous.Page + 1, pageSize)));
            ((IFindResults<User>)results).Page = page;
            ((IFindResults<User>)results).HasMore = page * pageSize < users.Length;

            return results;
        }
    }
}
