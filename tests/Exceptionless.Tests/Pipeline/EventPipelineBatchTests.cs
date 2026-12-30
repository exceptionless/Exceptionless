using Exceptionless.Core;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Foundatio.Repositories.Utility;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Pipeline;

public sealed class EventPipelineBatchTests : TestWithServices
{
    private readonly EventPipeline _pipeline;
    private readonly Organization _organization = new() { Id = ObjectId.GenerateNewId().ToString() };
    private readonly Project _project = new() { Id = ObjectId.GenerateNewId().ToString() };

    public EventPipelineBatchTests(ITestOutputHelper output) : base(output)
    {
        var services = GetService<IServiceProvider>();
        var options = GetService<AppOptions>();
        var pluginManager = GetService<EventPluginManager>();
        _pipeline = new PipelineWithoutActions(pluginManager, services, options, Log);
    }

    [Fact]
    public async Task RunAsync_NoEvents_ReturnsEmpty()
    {
        // Arrange
        PersistentEvent[] events = [];

        // Act
        var contexts = await _pipeline.RunAsync(events, _organization, _project);

        // Assert
        Assert.Empty(contexts);
    }

    [Fact]
    public async Task RunAsync_EventAlreadyHasId_ThrowsArgumentException()
    {
        // Arrange
        var ev = new PersistentEvent { Id = ObjectId.GenerateNewId().ToString() };

        // Act
        var exception = await Record.ExceptionAsync(async () => await _pipeline.RunAsync(ev, _organization, _project));

        // Assert
        Assert.Equal("All Event Ids should not be populated.", Assert.IsType<ArgumentException>(exception).Message);
    }

    [Fact]
    public async Task RunAsync_ProjectWithoutId_ThrowsArgumentException()
    {
        // Arrange
        var project = new Project();

        // Act
        var exception = await Record.ExceptionAsync(async () => await _pipeline.RunAsync(new PersistentEvent(), _organization, project));

        // Assert
        Assert.Equal("All Project Ids must be populated.", Assert.IsType<ArgumentException>(exception).Message);
    }

    [Fact]
    public async Task RunAsync_EventsFromDifferentProjects_ThrowsArgumentException()
    {
        // Arrange
        var otherProject = new Project { Id = ObjectId.GenerateNewId().ToString() };
        List<EventContext> contexts = [new(new PersistentEvent(), _organization, _project), new(new PersistentEvent(), _organization, otherProject)];

        // Act
        var exception = await Record.ExceptionAsync(async () => await _pipeline.RunAsync(contexts));

        // Assert
        Assert.Equal("All Project Ids must be the same for a batch of events.", Assert.IsType<ArgumentException>(exception).Message);
    }

    [Fact]
    public async Task RunAsync_OrganizationAndProjectData_ProjectOverridesOrganization()
    {
        // Arrange
        _organization.Data = new DataDictionary { ["CommonMethods"] = "Organization.Save", ["UserNamespaces"] = "Organization" };
        _project.Data = new DataDictionary { ["UserNamespaces"] = "Project" };

        // Act
        var contexts = await _pipeline.RunAsync([new PersistentEvent(), new PersistentEvent()], _organization, _project);

        // Assert
        Assert.Equal(2, contexts.Count);
        Assert.All(contexts, c => Assert.Equal(("Organization.Save", "Project"), (c.GetProperty<string>("CommonMethods"), c.GetProperty<string>("UserNamespaces"))));
    }

    private sealed class PipelineWithoutActions(EventPluginManager pluginManager, IServiceProvider services, AppOptions options, ILoggerFactory loggerFactory)
        : EventPipeline(pluginManager, services, options, loggerFactory)
    {
        protected override IList<Type> GetActionTypes() => [];
    }
}
