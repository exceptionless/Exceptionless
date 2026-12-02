using Exceptionless.Core.Models.Data;

namespace Exceptionless.Core.Stacking.Platforms.Generic;

/// <summary>
/// Errors from platforms the server can't parse yet. Frames sent as objects are used as-is; a raw stack trace is kept
/// for display and the signature uses its shape with line numbers and addresses removed.
/// </summary>
public sealed class GenericPlatform : StackingPlatform
{
    public const string PlatformName = "generic";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["other", "unknown"];

    public override int CountFrameLines(string rawStackTrace, int version) => 0;

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version) => 0;

    public override ParsedStackTrace Parse(string rawStackTrace, int version) => new();

    public override FrameDescription Describe(Method method, int version)
    {
        string? fileName = (method as StackFrame)?.FileName;
        return new FrameDescription(DotNet.DotNetPlatform.GetQualifiedName(method), fileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
        => new(description.QualifiedName ?? description.FileName ?? String.Empty, description.QualifiedName is not null);
}
