using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Php;

/// <summary>
/// PHP: parses <c>Throwable::getTraceAsString()</c> output (<c>#0 /app/src/File.php(42): Class-&gt;method()</c>) and
/// <c>(string)$exception</c>, whose "Next" sections are the errors that wrap it, and stacks by class and method, with
/// closures and anonymous classes folded away. Each trace line names a function and the place it was called from, which
/// is in the next line's function; frames get the file their own function runs in instead, so library and app code are
/// told apart by where the code is, not by who called it.
/// </summary>
public sealed partial class PhpPlatform : StackingPlatform
{
    public const string PlatformName = "php";

    private const string InternalFunction = "[internal function]";
    private const string MainFunction = "{main}";
    private const string Anonymous = "@anonymous";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["laravel", "symfony"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-php"];

    /// <summary>Namespaces are separated by backslashes, such as <c>App\Http\Controllers</c>.</summary>
    public override char NamespaceSeparator => '\\';

    /// <summary>A namespaced function outside a class (<c>App\Support\format_price</c>) is in the namespace its name starts with.</summary>
    public override string? GetNamespace(Method method)
    {
        if (IsForeignClosure(method))
        {
            int closure = method.Name!.IndexOf("{closure", StringComparison.Ordinal);
            return closure > 1 ? method.Name[..(closure - 1)] : null;
        }

        if (!String.IsNullOrEmpty(method.DeclaringNamespace))
            return method.DeclaringNamespace;

        int separator = method.DeclaringType is null ? method.Name?.LastIndexOf('\\') ?? -1 : -1;
        return separator > 0 ? method.Name![..separator] : null;
    }

    public override int CountFrameLines(IReadOnlyList<string> lines, int version)
    {
        int count = 0;
        for (int i = 0; i < Math.Min(lines.Count, 40); i++)
        {
            string line = lines[i];
            // A fatal error's whole trace can be "#0 {main}", which no other language prints.
            if (line.StartsWith('#') && (SafeIsMatch(FrameRegex(), line) || SafeIsMatch(MainRegex(), line)))
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => f.FileName?.EndsWith(".php", StringComparison.OrdinalIgnoreCase) == true);

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        // (string)$exception prints the innermost error first, then each error that wraps it after a "Next" line, each
        // with its own header and trace. The client sends the outermost error, so the last section's frames are its own
        // and the sections before it are its inner errors.
        var sections = new List<Section>(1) { new(null) };
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            var section = sections[^1];
            if (line.StartsWith('#'))
                section.AddFrameLine(line);
            else if (section.HasTrace && line.StartsWith("Next ", StringComparison.Ordinal))
                sections.Add(new Section(line[5..]));
            else
                section.AddHeaderLine(line);
        }

        var result = new ParsedStackTrace();
        result.Frames.AddRange(sections[^1].Frames);
        for (int index = sections.Count - 2; index >= 0; index--)
            result.InnerErrors.Add(sections[index].ToParsedError());

        return result;
    }

    public override FrameDescription Describe(Method method, int version)
    {
        if (String.IsNullOrEmpty(method.Name))
            return new FrameDescription(null, (method as StackFrame)?.FileName);

        string qualifiedName = method.DeclaringType is null || IsForeignClosure(method)
            ? method.Name
            : String.Concat(method.DeclaringNamespace is null ? null : method.DeclaringNamespace + "\\", method.DeclaringType, "::", method.Name);

        return new FrameDescription(qualifiedName, (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
    {
        string? qualifiedName = description.QualifiedName;
        if (qualifiedName is null)
            return new FrameKey(SourcePaths.LastSegments(description.FileName) ?? String.Empty, false);

        // require, include, eval and the main script are named by the file they run: a Blade view, a theme template or
        // a CLI script.
        if (method.DeclaringType is null && IsFileFunction(qualifiedName))
        {
            return GetFilePath(description.FileName) is { } path
                ? new FrameKey(path, true)
                : new FrameKey(qualifiedName, false);
        }

        int closure = qualifiedName.IndexOf("{closure", StringComparison.Ordinal);
        if (closure < 0)
            return new FrameKey(qualifiedName, true);

        // A closure outside its class's own file (a route file's closures run bound to the router) or outside any class
        // is named by its file; others by their class, without the line PHP 8.4 adds or the namespace older versions add.
        if ((method.DeclaringType is null || IsForeignClosure(method)) && GetFilePath(description.FileName) is { } file)
            return new FrameKey(file + ":closure", true);

        return new FrameKey(String.Concat(qualifiedName.AsSpan(0, GetClosureStart(qualifiedName, closure)), "closure"), true);
    }

    /// <summary>
    /// PHP's own functions and classes (json_decode, PDOStatement::execute), and error handlers that run where a warning
    /// was raised: the line that called them is the location.
    /// </summary>
    public override bool IsRuntimeFrame(Method frame, in FrameDescription description, int version)
        => IsSkippedFrame(frame, version)
            || String.Equals(description.FileName, InternalFunction, StringComparison.Ordinal)
            || frame.DeclaringNamespace is null && frame.DeclaringType is { } type && _internalClasses.Contains(type)
            || frame.Name is { } name && _errorHandlers.Contains(name)
            || frame.DeclaringType is { } handlerType && _errorHandlerTypes.Contains(handlerType);

    /// <summary>Laravel's query exceptions end with the query and its bindings, which change with every call.</summary>
    public override string NormalizeMessage(string message, string? type, int version)
    {
        if (type is null || !type.EndsWith("QueryException", StringComparison.Ordinal))
            return message;

        int query = message.IndexOf(" (Connection: ", StringComparison.Ordinal);
        if (query < 0)
            query = message.IndexOf(" (SQL: ", StringComparison.Ordinal);

        return query > 0 ? message[..query] : message;
    }

    /// <summary>A trace of nothing but "#0 {main}" (a fatal error) has no shape that tells errors apart.</summary>
    public override string? GetTraceShape(string rawStackTrace, string? type, string? message, int version)
    {
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (line.StartsWith('#') && !SafeMatch(MainRegex(), line).Success)
                return base.GetTraceShape(rawStackTrace, type, message, version);
        }

        return null;
    }

    /// <summary>
    /// A closure defined outside its class's file and bound to it, such as a route file's closures bound to Laravel's
    /// router. It is the code of the file it's in, not of the class.
    /// </summary>
    private static bool IsForeignClosure(Method method)
        => method.DeclaringType is not null
            && method.Name?.Contains("{closure", StringComparison.Ordinal) == true
            && method is StackFrame { FileName: { } fileName and not InternalFunction }
            && !IsDeclaringFile(fileName, method.DeclaringType);

    private static bool IsFileFunction(string name)
        => name is "require" or "require_once" or "include" or "include_once" or "eval" or MainFunction;

    private static string? GetFilePath(string? fileName)
        => fileName is null or InternalFunction ? null : SourcePaths.LastSegments(fileName);

    /// <summary>True when the file is the class's own, such as <c>PriceService.php</c> for <c>PriceService</c>.</summary>
    private static bool IsDeclaringFile(string fileName, string type)
    {
        int start = fileName.LastIndexOfAny(['/', '\\']) + 1;
        var name = fileName.AsSpan(start);
        int extension = name.LastIndexOf('.');
        return (extension > 0 ? name[..extension] : name).Equals(type, StringComparison.Ordinal);
    }

    /// <summary>Where a closure's name starts, including the namespace PHP 8.3 and older put in front of it.</summary>
    private static int GetClosureStart(string name, int closure)
    {
        int start = closure;
        while (start > 0 && name[start - 1] == '\\')
        {
            int segment = start - 1;
            while (segment > 0 && (Char.IsAsciiLetterOrDigit(name[segment - 1]) || name[segment - 1] == '_'))
                segment--;

            if (segment == start - 1)
                break;

            start = segment;
        }

        return start;
    }

    /// <summary>
    /// The package a frame's code belongs to: the first part of its namespace, or the prefix of an old-style class
    /// name such as <c>Zend</c> in <c>Zend_Locale_Math</c>. Empty for global functions.
    /// </summary>
    private static ReadOnlySpan<char> GetPackage(StackFrame frame)
    {
        string? name = frame.DeclaringNamespace ?? frame.DeclaringType ?? (frame.Name?.Contains('\\') == true ? frame.Name : null);
        if (name is null)
            return default;

        int end = name.IndexOf('\\');
        if (end < 0 && frame.DeclaringNamespace is null)
            end = name.IndexOf('_');

        return end > 0 ? name.AsSpan(0, end) : name;
    }

    private static string? GetFullType(StackFrame frame)
        => frame.DeclaringType is null ? null : frame.DeclaringNamespace is null ? frame.DeclaringType : frame.DeclaringNamespace + "\\" + frame.DeclaringType;

    private static void SetName(StackFrame frame, string function)
    {
        // An anonymous class is named "Parent@anonymous" followed by a NUL, the file and line it is declared at and a
        // counter, which change with every edit and deploy.
        int anonymous = function.IndexOf(Anonymous, StringComparison.Ordinal);
        int start = anonymous >= 0 ? anonymous + Anonymous.Length : 0;

        // PHP 8.4 names a closure after where it was defined ("{closure:App\Cart::total():40}"); its separators aren't
        // the frame's.
        int closure = function.IndexOf('{', start);
        var head = function.AsSpan(start, (closure >= 0 ? closure : function.Length) - start);
        int separator = head.IndexOf("->", StringComparison.Ordinal);
        if (separator < 0)
            separator = head.IndexOf("::", StringComparison.Ordinal);

        if (separator < 0 || separator == 0 && anonymous < 0)
        {
            frame.Name = function;
            return;
        }

        string type = anonymous >= 0 ? function[..start] : function[..separator];
        int namespaceEnd = anonymous >= 0 ? type.LastIndexOf('\\', anonymous) : type.LastIndexOf('\\');
        frame.DeclaringNamespace = namespaceEnd > 0 ? type[..namespaceEnd] : null;
        frame.DeclaringType = namespaceEnd > 0 ? type[(namespaceEnd + 1)..] : type;
        frame.Name = function[(start + separator + 2)..];
    }

    /// <summary>One error's header and trace in <c>(string)$exception</c>.</summary>
    private sealed class Section(string? firstHeaderLine)
    {
        private readonly List<string> _header = firstHeaderLine is null ? [] : [firstHeaderLine];
        private int _throwSiteIndex = -1;
        private string? _throwFile;
        private int? _throwLine;

        // Where the function on the previous line runs: the throw site for the first frame ("... in /app/File.php:12"),
        // then each line's call site.
        private string? _file;
        private int? _line;
        private bool _firstFrameGuessed;

        public List<StackFrame> Frames { get; } = [];

        public bool HasTrace { get; private set; }

        public void AddHeaderLine(string line)
        {
            // Lines after the trace, such as "  thrown in /app/File.php on line 12", say nothing new.
            if (!HasTrace && line != "Stack trace:")
                _header.Add(line);
        }

        public void AddFrameLine(string line)
        {
            if (!HasTrace)
            {
                HasTrace = true;
                ReadThrowSite();
            }

            if (Frames.Count >= MaximumFrames)
                return;

            var match = SafeMatch(FrameRegex(), line);
            if (!match.Success)
            {
                if (SafeMatch(MainRegex(), line).Success && _file is not null and not InternalFunction)
                    AddFrame(new StackFrame { Name = MainFunction, FileName = _file, LineNumber = _line });

                return;
            }

            string calledFrom = match.Groups["file"].Success ? match.Groups["file"].Value.Trim() : InternalFunction;
            var calledAtGroup = match.Groups["eval"].Success ? match.Groups["eval"] : match.Groups["line"];
            int? calledAt = calledAtGroup.Success && Int32.TryParse(calledAtGroup.ValueSpan, out int number) ? number : null;

            var frame = new StackFrame();
            if (Frames.Count > 0)
            {
                frame.FileName = _file;
                frame.LineNumber = _line;
            }
            else if (_throwFile is not null)
            {
                frame.FileName = _throwFile;
                frame.LineNumber = _throwLine;

                // Thrown on the very line that called it: a PHP function (json_decode, PDOStatement::execute) or an
                // error handler turning a warning into an exception, so the caller is where it happened.
                if (_throwLine == calledAt && String.Equals(_throwFile, calledFrom, StringComparison.Ordinal))
                {
                    frame.Data ??= [];
                    frame.Data[SkipFrameDataKey] = true;
                }
            }
            else
            {
                // Without the throw site, the first frame is guessed to run where it was called from until its caller
                // shows whether they're in the same package.
                frame.FileName = calledFrom;
                frame.LineNumber = calledAt;
                _firstFrameGuessed = true;
            }

            _file = calledFrom;
            _line = calledAt;

            SetName(frame, match.Groups["function"].Value);
            AddFrame(frame);
        }

        private void AddFrame(StackFrame frame)
        {
            Frames.Add(frame);
            if (Frames.Count != 2 || !_firstFrameGuessed)
                return;

            // Code called from a library is library code itself when it's in the library's package (Stripe's
            // ApiRequestor calling Stripe's CardException::factory), but a controller, job or hook called from the
            // framework is not: its file is unknown, so rules decide by its name.
            var first = Frames[0];
            if (first.FileName is InternalFunction || IsFileFunction(first.Name ?? String.Empty) || !IsSamePackage(first, frame))
            {
                first.FileName = null;
                first.LineNumber = null;
            }
        }

        private static bool IsSamePackage(StackFrame callee, StackFrame caller)
        {
            if (!GetPackage(callee).Equals(GetPackage(caller), StringComparison.Ordinal))
                return false;

            // A class Magento generates around another (Acme\Fee\Interceptor around Acme\Fee) runs in the framework.
            string? calleeType = GetFullType(callee);
            string? callerType = GetFullType(caller);
            return calleeType is null || callerType is null || !callerType.StartsWith(calleeType + "\\", StringComparison.Ordinal);
        }

        private void ReadThrowSite()
        {
            for (int index = _header.Count - 1; index >= 0; index--)
            {
                if (String.IsNullOrWhiteSpace(_header[index]))
                    continue;

                // "PDOException: Integrity constraint violation in /var/www/app/Db.php:42", or WP-CLI's "in acme.php:12" on its own line.
                string line = _header[index];
                int inWord = line.StartsWith("in ", StringComparison.Ordinal) ? 0 : -1;
                int lastIn = line.LastIndexOf(" in ", StringComparison.Ordinal);
                if (lastIn >= 0)
                    inWord = lastIn + 1;
                if (inWord < 0)
                    return;

                var match = SafeMatch(ThrowSiteRegex(), line[(inWord + 3)..]);
                if (match.Success)
                {
                    _throwSiteIndex = index;
                    _header[index] = line[..Math.Max(inWord - 1, 0)];
                    _throwFile = _file = match.Groups["file"].Value;
                    _throwLine = _line = Int32.TryParse(match.Groups["line"].ValueSpan, out int number) ? number : null;
                }

                return;
            }
        }

        /// <summary>The error this section's header names, such as "Next PDOException: SQLSTATE[23000]: ... in /app/Db.php:12".</summary>
        public ParsedError ToParsedError()
        {
            string header = String.Join('\n', _throwSiteIndex >= 0 ? _header.Take(_throwSiteIndex + 1) : _header).Trim();
            var match = SafeMatch(HeaderRegex(), header);
            var error = new ParsedError();
            if (match.Success)
            {
                error.Type = match.Groups["type"].Value;
                error.Message = match.Groups["message"].Success && match.Groups["message"].Length > 0 ? match.Groups["message"].Value : null;
            }

            error.Frames.AddRange(Frames);
            return error;
        }
    }

    // PHP's own classes, whose methods (PDOStatement::execute, DateTime::__construct) are never where an error is.
    private static readonly FrozenSet<string> _internalClasses = new[]
    {
        "PDO", "PDOStatement", "mysqli", "mysqli_stmt", "mysqli_result", "SQLite3", "SQLite3Stmt", "Redis", "RedisCluster", "Memcached",
        "SoapClient", "DateTime", "DateTimeImmutable", "DateTimeZone", "DateInterval", "ReflectionClass", "ReflectionMethod",
        "ReflectionFunction", "ReflectionProperty", "SimpleXMLElement", "DOMDocument", "ZipArchive", "SplFileObject", "Closure",
        "Generator", "IntlDateFormatter", "NumberFormatter"
    }.ToFrozenSet(StringComparer.Ordinal);

    // The methods and functions frameworks and apps install with set_error_handler().
    private static readonly FrozenSet<string> _errorHandlers = new[]
    {
        "handleError", "errorHandler", "handle_error", "handlePhpError", "exception_error_handler", "error_handler", "_drupal_error_handler",
        "_drupal_error_handler_real"
    }.ToFrozenSet(StringComparer.Ordinal);

    // Laravel's, Symfony's, Yii's and Magento's error handler classes, whose closures wrap the handler method.
    private static readonly FrozenSet<string> _errorHandlerTypes = new[] { "HandleExceptions", "ErrorHandler" }.ToFrozenSet(StringComparer.Ordinal);

    // "#0 /var/www/app/src/Service/OrderService.php(42): App\Service\OrderService->place(Object(App\Entity\Order))"
    // "#1 [internal function]: App\Http\Controller->__invoke()"
    // "#2 /var/www/app/src/Rules.php(27) : eval()'d code(7): discount_rule(Array)"
    [GeneratedRegex(@"^#\d+\s+(?:(?<file>[^\s\[].*?)\((?<line>\d+)\)(?: : eval\(\)'d code\((?<eval>\d+)\))?|\[internal function\]):\s+(?<function>(?:[^\s({]|\{[^}]*\})+)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex FrameRegex();

    [GeneratedRegex(@"^#\d+\s+\{main\}\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex MainRegex();

    // What follows the last "in": "/var/www/app/Repositories/OrderRepository.php:42", "/var/www/app/src/Rules.php(27) : eval()'d code:3",
    // or a relative "wp-content/plugins/acme/acme.php:12". Only an absolute path may have spaces.
    [GeneratedRegex(@"^(?<file>(?:\S+?|(?:/|[A-Za-z]:[/\\]).*?)\.(?:php\d?|phtml|inc|module|install|theme|profile|engine|tpl|ctp))(?:\(\d+\) : eval\(\)'d code)?:(?<line>\d+)\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ThrowSiteRegex();

    // "PHP Fatal error:  Uncaught App\PaymentException: Declined", or PHP 5's "exception 'PDOException' with message 'Deadlock'"
    [GeneratedRegex(@"^(?:PHP )?(?:Fatal error:\s+)?(?:Uncaught\s+)?(?:exception '(?<type>[^'\s]+)' with message '(?<message>[\s\S]*)'|(?<type>[\w\\]+(?:@anonymous)?)(?::\s(?<message>[\s\S]*))?)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex HeaderRegex();
}
