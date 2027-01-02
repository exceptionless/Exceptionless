using System.Text.RegularExpressions;
using Exceptionless.Core.Models;

namespace Exceptionless.Core.Stacking;

/// <summary>The one message several log stacks come from, with <c>*</c> where it varies: "Customer * signed in".</summary>
/// <param name="Pattern">The message with its wildcards.</param>
/// <param name="Stacks">The stacks of its messages.</param>
public sealed partial record LogMessageTemplate(string Pattern, IReadOnlyList<Stack> Stacks)
{
    /// <summary>
    /// A word varies when it had this many values. Fewer can be a choice that matters, such as "started", "stopped" and "failed".
    /// </summary>
    public const int MinimumValues = 8;

    private const int MinimumWords = 4;

    /// <summary>
    /// The templates of one source's messages. A message logs its variable parts in the same places every time, so messages
    /// of one template have the same number of words and differ in few of them.
    /// </summary>
    public static IReadOnlyList<LogMessageTemplate> Find(IEnumerable<Stack> stacks)
    {
        var templates = new List<LogMessageTemplate>();
        var messages = stacks
            .Select(s => new Message(s, s.SignatureInfo.TryGetValue("Message", out string? message) ? message.Split(' ') : []))
            .Where(m => m.Words.Length >= MinimumWords);

        foreach (var group in messages.GroupBy(m => m.Words.Length))
            AddTemplates(group.ToList(), templates);

        return templates;
    }

    private static void AddTemplates(IReadOnlyList<Message> messages, List<LogMessageTemplate> templates)
    {
        if (messages.Count < MinimumValues)
            return;

        int length = messages[0].Words.Length;
        var values = Enumerable.Range(0, length)
            .Select(index => (Index: index, Count: messages.Select(m => m.Words[index]).Distinct(StringComparer.Ordinal).Count()))
            .ToList();

        var varying = values.Where(v => v.Count > 1).ToList();
        if (varying.Count == 0)
            return;

        if (varying.All(v => v.Count >= MinimumValues) && varying.Count <= Math.Max(1, length / 4))
        {
            var variable = varying.Select(v => v.Index).ToHashSet();
            var words = messages[0].Words.Select((word, index) => variable.Contains(index) || PlaceholderRegex().IsMatch(word) ? "*" : word).ToList();
            if (words.Count(w => w.Any(Char.IsLetter)) >= Math.Max(2, length / 2))
                templates.Add(new LogMessageTemplate(String.Join(' ', words.Where((word, index) => word is not "*" || index == 0 || words[index - 1] is not "*")), messages.Select(m => m.Stack).ToList()));

            return;
        }

        // Different templates, or a word with a few values: each of those is its own kind of message.
        int separator = varying.MinBy(v => v.Count).Index;
        foreach (var group in messages.GroupBy(m => m.Words[separator], StringComparer.Ordinal))
            AddTemplates(group.ToList(), templates);
    }

    /// <summary>What the signature has in place of an id, a number or a date.</summary>
    [GeneratedRegex("<[a-z]+>")]
    internal static partial Regex PlaceholderRegex();

    private sealed record Message(Stack Stack, string[] Words);
}
