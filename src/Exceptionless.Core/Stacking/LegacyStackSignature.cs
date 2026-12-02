using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Utility;
using Foundatio.Serializer;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Stacking version 1: the algorithm every project used before stacking versions existed. Kept unchanged so projects
/// that haven't upgraded keep their stacks.
/// </summary>
public static class LegacyStackSignature
{
    private static readonly string[] _defaultCommonMethods = ["DataContext.SubmitChanges", "Entities.SaveChanges"];

    /// <summary>
    /// The signature of an <c>@error</c>: its type and the first frame in a user namespace, plus SQL and error codes.
    /// </summary>
    public static SettingsDictionary? GetErrorSignature(Error error, ITextSerializer serializer, string? userNamespaces, string? commonMethods, bool flagSignatureTarget)
    {
        string[]? userCommonMethods = commonMethods is null ? _defaultCommonMethods : commonMethods.SplitAndTrim([',']);
        string[]? namespaces = userNamespaces?.SplitAndTrim([',']);

        var signature = new ErrorSignature(error, serializer, namespaces, userCommonMethods, shouldFlagSignatureTarget: flagSignatureTarget);
        var info = signature.SignatureInfo;

        // A raw stack trace no parser understood stacks like a simple error, by type and a hash of the whole trace,
        // instead of by type alone.
        if (!HasFrames(error) && !String.IsNullOrWhiteSpace(error.RawStackTrace))
        {
            info.Remove("NoStackingInformation");
            info.AddItemIfNotEmpty("ExceptionType", error.Type);
            info["StackTrace"] = error.RawStackTrace.ToSHA1();
        }

        return info.Count > 0 ? info : null;
    }

    private static bool HasFrames(InnerError error)
    {
        for (InnerError? current = error; current is not null; current = current.Inner)
        {
            if (current.StackTrace is { Count: > 0 } || current.TargetMethod is not null)
                return true;
        }

        return false;
    }

    /// <summary>
    /// The signature of a <c>@simple_error</c>: its type and a hash of its whole stack trace.
    /// </summary>
    public static SettingsDictionary GetSimpleErrorSignature(SimpleError error)
    {
        var signature = new SettingsDictionary();
        if (!String.IsNullOrEmpty(error.Type))
            signature.Add("ExceptionType", error.Type);

        if (!String.IsNullOrEmpty(error.StackTrace))
            signature.Add("StackTrace", error.StackTrace.ToSHA1());

        return signature;
    }

    /// <summary>
    /// AngularJS reports unhandled promise rejections without a stack; stack them by type instead of one stack per event.
    /// </summary>
    public static bool ApplyAngularUnhandledRejection(IDictionary<string, string> signature, Error error, string? submissionMethod, string? message)
    {
        if (!String.Equals("$exceptionHandler", submissionMethod))
            return false;

        if (signature.Count != 1 || !signature.ContainsKey("NoStackingInformation"))
            return false;

        if (String.IsNullOrEmpty(message) || !message.StartsWith("Possibly unhandled rejection"))
            return false;

        signature.Remove("NoStackingInformation");
        signature.Add("ExceptionType", error.Type ?? "Error");
        signature.Add("Source", "unhandledRejection");
        return true;
    }

    /// <summary>The legacy stack hash: the signature's values, concatenated.</summary>
    public static string ComputeHash(IDictionary<string, string> signature) => signature.Values.ToSHA1();
}
