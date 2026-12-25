using Exceptionless.Core.Models;

namespace Exceptionless.Core.Plugins.EventParser;

public interface IEventParserPlugin : IPlugin
{
    List<PersistentEvent>? ParseEvents(string input, int apiVersion, string? userAgent);
}

/// <summary>
/// A parser that can read valid UTF-8 without decoding it to a string first.
/// </summary>
internal interface IUtf8EventParserPlugin : IEventParserPlugin
{
    List<PersistentEvent>? ParseEvents(ReadOnlySpan<byte> utf8Input, int apiVersion, string? userAgent);
}
