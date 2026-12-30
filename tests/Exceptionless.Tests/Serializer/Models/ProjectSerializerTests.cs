using Exceptionless.Core.Models;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Serializer.Models;

/// <summary>
/// Tests Project serialization through ITextSerializer.
/// Critical: Project.Configuration contains SettingsDictionary which must
/// survive round-trip through the cache serializer (STJ).
/// </summary>
public class ProjectSerializerTests : TestWithServices
{
    private readonly ITextSerializer _serializer;

    public ProjectSerializerTests(ITestOutputHelper output) : base(output)
    {
        _serializer = GetService<ITextSerializer>();
    }

    [Fact]
    public void Deserialize_RoundTrip_PreservesConfigurationSettings()
    {
        // Arrange — simulates what the cache serializer does in ProjectRepository.GetConfigAsync
        var project = new Project
        {
            Id = "test-project-id",
            OrganizationId = "test-org-id",
            Name = "Test Project"
        };
        project.Configuration.Version = 10;
        project.Configuration.Settings["IncludeConditionalData"] = "true";
        project.Configuration.Settings["DataExclusions"] = "password,secret";

        // Act
        string json = _serializer.SerializeToString(project);
        var deserialized = _serializer.Deserialize<Project>(json);

        // Assert
        Assert.NotNull(deserialized);
        Assert.Equal("test-project-id", deserialized.Id);
        Assert.Equal(10, deserialized.Configuration.Version);
        Assert.Equal(2, deserialized.Configuration.Settings.Count);
        Assert.True(deserialized.Configuration.Settings.GetBoolean("IncludeConditionalData"));
        Assert.Equal("password,secret", deserialized.Configuration.Settings.GetString("DataExclusions"));
    }

    [Fact]
    public void Deserialize_RoundTrip_PreservesBasicProperties()
    {
        // Arrange
        var project = new Project
        {
            Id = "proj1",
            OrganizationId = "org1",
            Name = "My Project",
            NextSummaryEndOfDayTicks = 637500000000000000,
            IsConfigured = true
        };

        // Act
        string json = _serializer.SerializeToString(project);
        var deserialized = _serializer.Deserialize<Project>(json);

        // Assert
        Assert.NotNull(deserialized);
        Assert.Equal("proj1", deserialized.Id);
        Assert.Equal("org1", deserialized.OrganizationId);
        Assert.Equal("My Project", deserialized.Name);
        Assert.True(deserialized.IsConfigured);
    }

    [Fact]
    public void Deserialize_ProjectSavedByANewerRelease_KeepsEnvironmentSettings()
    {
        // Arrange
        /* language=json */
        const string json = """{"id":"proj1","organization_id":"org1","name":"My Project","environments":[{"name":"Staging","notify":false,"created_utc":"2026-12-01T10:30:00Z"}],"discard_unlisted_environments":true,"discard_events_without_environment":true,"notify_other_environments":false}""";

        // Act
        var project = _serializer.Deserialize<Project>(json);
        var saved = _serializer.Deserialize<Project>(_serializer.SerializeToString(project));

        // Assert
        Assert.NotNull(saved);
        var environment = Assert.Single(saved.Environments);
        Assert.Equal("Staging", environment.Name);
        Assert.False(environment.Notify);
        Assert.Equal(new DateTime(2026, 12, 1, 10, 30, 0, DateTimeKind.Utc), environment.CreatedUtc);
        Assert.True(saved.DiscardUnlistedEnvironments);
        Assert.True(saved.DiscardEventsWithoutEnvironment);
        Assert.False(saved.NotifyOtherEnvironments);
    }

    [Fact]
    public void Deserialize_ProjectWithoutEnvironmentSettings_KeepsNotifying()
    {
        // Arrange
        /* language=json */
        const string json = """{"id":"proj1","organization_id":"org1","name":"My Project"}""";

        // Act
        var project = _serializer.Deserialize<Project>(json);

        // Assert
        Assert.NotNull(project);
        Assert.Empty(project.Environments);
        Assert.False(project.DiscardUnlistedEnvironments);
        Assert.True(project.NotifyOtherEnvironments);
    }

    [Fact]
    public void Deserialize_ProjectSavedByANewerRelease_KeepsStackingSettings()
    {
        // Arrange
        /* language=json */
        const string json = """{"id":"proj1","organization_id":"org1","name":"My Project","stacking_version":2,"stacking_version_changed_utc":"2026-12-01T10:30:00Z","stacking_rules":"type:TimeoutException -> group timeouts","disabled_stacking_rules":["dotnet/efcore:library-save-changes@9fc31331"]}""";

        // Act
        var project = _serializer.Deserialize<Project>(json);
        var saved = _serializer.Deserialize<Project>(_serializer.SerializeToString(project));

        // Assert
        Assert.NotNull(saved);
        Assert.Equal(2, saved.StackingVersion);
        Assert.Equal(new DateTime(2026, 12, 1, 10, 30, 0, DateTimeKind.Utc), saved.StackingVersionChangedUtc);
        Assert.Equal("type:TimeoutException -> group timeouts", saved.StackingRules);
        Assert.Equal(["dotnet/efcore:library-save-changes@9fc31331"], saved.DisabledStackingRules);
    }
}
