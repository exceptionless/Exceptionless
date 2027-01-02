using Exceptionless.Core.Models;
using Exceptionless.Core.Stacking;
using Xunit;

namespace Exceptionless.Tests.Stacking;

public sealed class LogMessageTemplateTests
{
    private static readonly string[] _names = ["anna", "bob", "carlos", "dewei", "emma", "farid", "grace", "hiro"];

    [Fact]
    public void Find_MessagesThatDifferInOneWord_AreOneTemplate()
    {
        // Arrange
        var stacks = CreateStacks(_names.Select(n => $"Customer {n} bought <n> items in the web shop"));

        // Act
        var templates = LogMessageTemplate.Find(stacks);

        // Assert
        var template = Assert.Single(templates);
        Assert.Equal("Customer * bought * items in the web shop", template.Pattern);
        Assert.Equal(stacks, template.Stacks);
    }

    [Fact]
    public void Find_TwoTemplatesAndOtherMessages_KeepsThemApart()
    {
        // Arrange
        var stacks = CreateStacks(
        [
            .. _names.Select(n => $"Customer {n} signed in from the web"),
            .. _names.Select(n => $"Customer {n} signed in from the phone"),
            "Customer export is done for the day", "Cache was cleared after the last deploy"
        ]);

        // Act
        var templates = LogMessageTemplate.Find(stacks);

        // Assert
        Assert.Equal(["Customer * signed in from the phone", "Customer * signed in from the web"], templates.Select(t => t.Pattern).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Order export {0} on the worker", "started", "stopped", "failed", "paused", "resumed", "finished", "timed-out")]
    [InlineData("{0} done", "a", "b", "c", "d", "e", "f", "g", "h", "i")]
    public void Find_FewValuesOrShortMessages_AreNotATemplate(string format, params string[] values)
    {
        // Arrange
        var stacks = CreateStacks(values.Select(v => String.Format(format, v)));

        // Act
        var templates = LogMessageTemplate.Find(stacks);

        // Assert
        Assert.Empty(templates);
    }

    [Fact]
    public void Find_MessagesWithNothingInCommon_AreNotATemplate()
    {
        // Arrange
        var stacks = CreateStacks(Enumerable.Range(0, 20).Select(i => $"alpha{i} beta{i} gamma{i} delta{i}"));

        // Act
        var templates = LogMessageTemplate.Find(stacks);

        // Assert
        Assert.Empty(templates);
    }

    private static List<Stack> CreateStacks(IEnumerable<string> messages)
        => messages.Select((message, index) => new Stack { Id = index.ToString(), Type = Stack.KnownTypes.Log, Title = message, SignatureInfo = new SettingsDictionary { ["Type"] = "log", ["Message"] = message } }).ToList();
}
