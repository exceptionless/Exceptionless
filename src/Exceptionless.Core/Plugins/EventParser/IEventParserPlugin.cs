using Exceptionless.Core.Models;

namespace Exceptionless.Core.Plugins.EventParser;

public interface IEventParserPlugin : IPlugin
{
    List<PersistentEvent>? ParseEvents(ReadOnlySpan<byte> utf8Input, int apiVersion, string? userAgent);
}
