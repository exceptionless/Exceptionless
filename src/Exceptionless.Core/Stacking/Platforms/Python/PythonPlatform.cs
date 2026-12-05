using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Python;

/// <summary>
/// Python: parses <c>traceback</c> output (most recent call last), including the explicit cause chain
/// (<c>raise ... from</c>) and the boxed sub-exceptions of an exception group that <c>traceback.format_exception</c>
/// prints, and stacks by function and source file.
/// </summary>
public sealed partial class PythonPlatform : StackingPlatform
{
    public const string PlatformName = "python";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["py", "python3", "cpython", "django", "flask", "fastapi"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-python"];

    public override int CountFrameLines(string rawStackTrace, int version)
    {
        int count = 0;
        int lines = 0;
        foreach (string rawLine in EnumerateLines(rawStackTrace))
        {
            if (++lines > 40)
                break;

            // Frames inside an exception group's box are printed as "  |   File ...".
            string line = StripAnsi(rawLine);
            var content = line.AsSpan().TrimStart();
            if (content.Length > 0 && content[0] == '|')
                content = content[1..].TrimStart();

            if (content.StartsWith("File \"", StringComparison.Ordinal) && SafeMatch(FrameRegex(), content.ToString()).Success)
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => f.FileName?.EndsWith(".py", StringComparison.OrdinalIgnoreCase) == true);

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        // Python prints the error itself last, so an over-long trace keeps its end. Each box column of an exception
        // group is its own block of traceback text: the top level (and a top-level group's own box) is column -1, and a
        // group's sub-exceptions are blocks two columns further in.
        var root = new Block(-1, null);
        var blocks = new List<Block> { root };
        foreach (string rawLine in EnumerateLastLines(rawStackTrace))
        {
            string line = StripAnsi(rawLine);
            int column = IndexOfBox(line);
            if (column < 0)
            {
                root.Add(line);
                continue;
            }

            char box = line[column];
            string rest = line[(column + 1)..];
            if (box == '+' && rest.StartsWith('-'))
            {
                // "+-+---- 1 ----" opens a group's first sub-exception one level in; "+---- 2 ----" (or "+---- ... ----"
                // before "and N more exceptions") opens the next one at this level; a separator without a label closes them.
                bool first = rest.StartsWith("-+", StringComparison.Ordinal);
                int childColumn = first ? column + 2 : column;
                Block? parent = first ? FindBlock(blocks, column) : FindBlock(blocks, column)?.Parent;
                CloseBlocks(blocks, childColumn);
                if (parent is not null && (first || HasLabel(rest)))
                    blocks.Add(new Block(childColumn, parent));

                continue;
            }

            // "  + Exception Group Traceback": a top-level group, whose box continues the top-level text.
            if (box == '+')
            {
                if (FindBlock(blocks, column) is null)
                    blocks.Add(new Block(column, null) { Alias = FindBlock(blocks, column - 2) ?? root });

                (FindBlock(blocks, column) ?? root).Add(rest.TrimStart());
                continue;
            }

            (FindBlock(blocks, column) ?? root).Add(rest.Length > 0 && rest[0] == ' ' ? rest[1..] : rest);
        }

        CloseBlocks(blocks, -1);

        var sections = root.Finish();
        var result = new ParsedStackTrace();
        var last = sections[^1];
        result.Frames.AddRange(last.Frames);
        result.AggregateErrors.AddRange(last.AggregateErrors);
        for (int index = sections.Count - 2; index >= 0; index--)
            result.InnerErrors.Add(sections[index]);

        return result;
    }

    public override string? NormalizeErrorType(string? type, int version)
    {
        if (String.IsNullOrWhiteSpace(type))
            return null;

        type = type.Trim();
        if (type.StartsWith("builtins.", StringComparison.Ordinal))
            type = type["builtins.".Length..];

        // asyncio's and concurrent.futures' own TimeoutError and socket.timeout became aliases of the builtin
        // TimeoutError in Python 3.10 and 3.11, so a Python upgrade doesn't move the error to a new stack.
        return type switch
        {
            "asyncio.TimeoutError" or "asyncio.exceptions.TimeoutError" or "concurrent.futures.TimeoutError" or "concurrent.futures._base.TimeoutError" or "socket.timeout" => "TimeoutError",
            _ => type
        };
    }

    public override FrameDescription Describe(Method method, int version)
    {
        string? name = String.IsNullOrWhiteSpace(method.Name) ? null : method.Name;
        return new FrameDescription(name, (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
    {
        string? path = GetKeyPath(description.FileName);
        string? function = description.QualifiedName switch
        {
            null => null,
            "<module>" => "module",
            "<lambda>" => "lambda",
            { } name when name.StartsWith('<') => name.Trim('<', '>'),
            { } name => name
        };

        if (function is null)
            return new FrameKey(path ?? String.Empty, false);

        return new FrameKey(path is null ? function : String.Concat(path, ":", function), true);
    }

    /// <summary>
    /// The last two parts of the file's path, without the folder an app is deployed to: <c>/app/main.py</c>,
    /// <c>/workspace/main.py</c> and <c>/var/task/main.py</c> are all <c>main.py</c>. Notebook cells drop the kernel's
    /// process id and the execution count, which change every run.
    /// </summary>
    private static string? GetKeyPath(string? fileName)
    {
        if (String.IsNullOrWhiteSpace(fileName))
            return null;

        if (fileName.StartsWith("<ipython-input-", StringComparison.Ordinal))
            return IPythonInputRegex().Replace(fileName, "<ipython-input-");

        string? path = SourcePaths.LastSegments(fileName);
        if (path is null)
            return null;

        int slash = path.IndexOf('/');
        if (slash < 0)
            return path;

        var folder = path.AsSpan(0, slash);
        if (folder.StartsWith("ipykernel_", StringComparison.Ordinal))
            return String.Concat("ipykernel", path.AsSpan(slash));

        return IsDeploymentRoot(fileName, folder) ? path[(slash + 1)..] : path;
    }

    /// <summary>
    /// True when <paramref name="folder"/>, the file's own folder, is where the app was deployed rather than a package:
    /// a folder right under the root (<c>/app</c>, <c>/workspace</c>, <c>/code</c>), a user's home folder, or a
    /// well-known deployment folder (AWS Lambda's <c>/var/task</c>, the <c>/usr/src/app</c> Docker convention, Azure's
    /// <c>/home/site/wwwroot</c>, <c>/opt/*</c> and <c>/srv/*</c>).
    /// </summary>
    private static bool IsDeploymentRoot(string fileName, ReadOnlySpan<char> folder)
    {
        var path = fileName.AsSpan().Trim();
        if (path.Length > 2 && path[1] == ':' && Char.IsAsciiLetter(path[0]))
            path = path[2..];

        // The parts of the path above the file's folder.
        int end = path.LastIndexOfAny('/', '\\');
        if (end <= 0)
            return false;

        var parent = path[..end];
        int start = parent.LastIndexOfAny('/', '\\');
        if (start < 0 || !parent[(start + 1)..].Equals(folder, StringComparison.Ordinal))
            return false;

        var above = parent[..start].Trim('/').Trim('\\');
        if (above.IsEmpty)
            return true;

        if (above.IndexOfAny('/', '\\') < 0)
            return above is "home" or "Users" or "opt" or "srv" || above.Equals("var", StringComparison.Ordinal) && folder is "task";

        return folder is "app" && (above is "usr/src" or "usr\\src") || folder is "wwwroot" && (above is "home/site" or "home\\site");
    }

    private enum ChainSeparator { None, Cause, Context }

    private static ChainSeparator GetChainSeparator(string line)
    {
        var span = line.AsSpan().Trim();
        if (span.StartsWith("The above exception was the direct cause", StringComparison.Ordinal))
            return ChainSeparator.Cause;

        return span.StartsWith("During handling of the above exception", StringComparison.Ordinal) ? ChainSeparator.Context : ChainSeparator.None;
    }

    /// <summary>
    /// The CancelledError that interrupts the awaited code when an asyncio timeout expires is printed as the
    /// TimeoutError's cause. It's how timeouts work, not the problem, and the same as a real cancellation.
    /// </summary>
    private static bool IsCancellation(string? type)
        => type is "CancelledError" or "asyncio.CancelledError" or "asyncio.exceptions.CancelledError" or "concurrent.futures.CancelledError" or "concurrent.futures._base.CancelledError";

    /// <summary>The column of the "|" or "+" an exception group's box starts a line with, or -1.</summary>
    private static int IndexOfBox(string line)
    {
        int index = 0;
        while (index < line.Length && line[index] == ' ')
            index++;

        if (index >= line.Length)
            return -1;

        char c = line[index];
        if (c == '|' && (index + 1 == line.Length || line[index + 1] == ' '))
            return index;

        // "+ Exception Group Traceback" or a separator such as "+-+---- 1 ----".
        return c == '+' && index + 1 < line.Length && (line[index + 1] == '-' || line.AsSpan(index + 1).StartsWith(" Exception Group Traceback", StringComparison.Ordinal)) ? index : -1;
    }

    private static bool HasLabel(string separator) => separator.AsSpan().Trim('-').Trim().Length > 0;

    private static Block? FindBlock(List<Block> blocks, int column)
    {
        for (int index = blocks.Count - 1; index >= 0; index--)
        {
            if (blocks[index].Column == column)
                return blocks[index].Alias ?? blocks[index];
        }

        return null;
    }

    /// <summary>Closes the sub-exception blocks at or beyond the column, adding each to the group it belongs to.</summary>
    private static void CloseBlocks(List<Block> blocks, int column)
    {
        for (int index = blocks.Count - 1; index > 0 && blocks[index].Column >= column; index--)
        {
            var block = blocks[index];
            blocks.RemoveAt(index);
            if (block.Alias is null && block.Parent is not null)
                block.Parent.AddChild(block.Finish()[0]);
        }
    }

    private static string StripAnsi(string line) => line.Contains('\u001b') ? AnsiRegex().Replace(line, String.Empty) : line;

    /// <summary>The traceback text at one box column: the top level, or one sub-exception of a group.</summary>
    private sealed class Block(int column, Block? parent)
    {
        private readonly List<ParsedError> _sections = [new()];

        public int Column { get; } = column;

        /// <summary>The block whose current section is the group this sub-exception belongs to.</summary>
        public Block? Parent { get; } = parent;

        /// <summary>For a top-level group's box: the block its text continues.</summary>
        public Block? Alias { get; init; }

        public void AddChild(ParsedError child) => _sections[^1].AggregateErrors.Add(child);

        public void Add(string line)
        {
            switch (GetChainSeparator(line))
            {
                case ChainSeparator.Cause:
                    // A timeout's CancelledError is dropped like a context, so the TimeoutError stands on its own.
                    if (IsCancellation(_sections[^1].Type))
                        _sections.Clear();

                    Trim(_sections.LastOrDefault());
                    _sections.Add(new ParsedError());
                    return;
                case ChainSeparator.Context:
                    // An exception raised while handling another one (__context__) is a new problem, not a consequence
                    // of the one being handled: only explicit causes (raise ... from) stay in the chain.
                    _sections.Clear();
                    _sections.Add(new ParsedError());
                    return;
            }

            var section = _sections[^1];
            var match = line.AsSpan().TrimStart().StartsWith("File \"", StringComparison.Ordinal) ? SafeMatch(FrameRegex(), line) : Match.Empty;
            if (match.Success)
            {
                var frame = new StackFrame { FileName = match.Groups["file"].Value };
                if (Int32.TryParse(match.Groups["line"].ValueSpan, out int lineNumber))
                    frame.LineNumber = lineNumber;
                if (match.Groups["function"].Success)
                    frame.Name = match.Groups["function"].Value.Trim();

                // The innermost frames are printed last; a section far longer than any real one keeps its end.
                if (section.Frames.Count >= MaximumFrames * 2)
                    section.Frames.RemoveRange(0, MaximumFrames);

                section.Frames.Add(frame);
                return;
            }

            // The unindented "Type: message" line after a section's frames. A cause that was never raised
            // (raise X from ValueError("...")) prints the line alone, with no traceback.
            if (section.Type is null && SafeMatch(ExceptionLineRegex(), line) is { Success: true } header)
            {
                section.Type = header.Groups["type"].Value;
                section.Message = header.Groups["message"].Success ? header.Groups["message"].Value : null;
            }
        }

        /// <summary>The sections, the error itself last, with frames innermost first.</summary>
        public List<ParsedError> Finish()
        {
            Trim(_sections[^1]);
            foreach (var section in _sections)
                section.Frames.Reverse();

            if (Parent is null)
                return _sections;

            // A sub-exception is one error with its causes.
            var error = _sections[^1];
            for (int index = _sections.Count - 2; index >= 0; index--)
                error.InnerErrors.Add(_sections[index]);

            return [error];
        }

        private static void Trim(ParsedError? section)
        {
            if (section is { Frames.Count: > MaximumFrames })
                section.Frames.RemoveRange(0, section.Frames.Count - MaximumFrames);
        }
    }

    // '  File "/app/users.py", line 40, in load_user'
    [GeneratedRegex(@"^\s*File ""(?<file>[^""]+)"", line (?<line>\d+)(?:, in (?<function>.+))?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex FrameRegex();

    // "KeyError: 'user_id'" or "requests.exceptions.HTTPError: 500 Server Error"
    [GeneratedRegex(@"^(?<type>[A-Za-z_][\w.]*)(?::\s?(?<message>.*))?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ExceptionLineRegex();

    // Python 3.13+ colors tracebacks on a terminal: "\x1b[35m".
    [GeneratedRegex(@"\x1b\[[0-9;]*m", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex AnsiRegex();

    // "<ipython-input-6-729c3e87d98c>": the execution count changes every run, the hash of the cell's code doesn't.
    [GeneratedRegex(@"^<ipython-input-\d+-", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex IPythonInputRegex();
}
