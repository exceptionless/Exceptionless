using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless;

public static class EventExtensions
{
    public static bool HasError(this Event ev)
    {
        return ev.Data is not null && ev.Data.ContainsKey(Event.KnownDataKeys.Error);
    }

    public static Error? GetError(this Event ev, ITextSerializer serializer, ILogger logger)
    {
        if (!ev.HasError())
            return null;

        try
        {
            return ev.Data!.GetValue<Error>(Event.KnownDataKeys.Error, serializer);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize {DataKey} for event type {EventType}", Event.KnownDataKeys.Error, ev.Type);
        }

        return null;
    }

    public static bool HasSimpleError(this Event ev)
    {
        return ev.Data is not null && ev.Data.ContainsKey(Event.KnownDataKeys.SimpleError);
    }

    public static void SetError(this Event ev, Error error)
    {
        ev.Data ??= new DataDictionary();
        ev.Data[Event.KnownDataKeys.Error] = error;
    }

    public static void SetSimpleError(this Event ev, SimpleError error)
    {
        ev.Data ??= new DataDictionary();
        ev.Data[Event.KnownDataKeys.SimpleError] = error;
    }

    public static SimpleError? GetSimpleError(this Event ev, ITextSerializer serializer, ILogger logger)
    {
        if (!ev.HasSimpleError())
            return null;

        try
        {
            return ev.Data!.GetValue<SimpleError>(Event.KnownDataKeys.SimpleError, serializer);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize {DataKey} for event type {EventType}", Event.KnownDataKeys.SimpleError, ev.Type);
        }

        return null;
    }

    public static RequestInfo? GetRequestInfo(this Event ev, ITextSerializer serializer, ILogger logger)
    {
        if (ev.Data is null || !ev.Data.ContainsKey(Event.KnownDataKeys.RequestInfo))
            return null;

        try
        {
            return ev.Data.GetValue<RequestInfo>(Event.KnownDataKeys.RequestInfo, serializer);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize {DataKey} for event type {EventType}", Event.KnownDataKeys.RequestInfo, ev.Type);
        }

        return null;
    }

    public static EnvironmentInfo? GetEnvironmentInfo(this Event ev, ITextSerializer serializer, ILogger logger)
    {
        if (ev.Data is null || !ev.Data.ContainsKey(Event.KnownDataKeys.EnvironmentInfo))
            return null;

        try
        {
            return ev.Data.GetValue<EnvironmentInfo>(Event.KnownDataKeys.EnvironmentInfo, serializer);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize {DataKey} for event type {EventType}", Event.KnownDataKeys.EnvironmentInfo, ev.Type);
        }

        return null;
    }

    public static TagSet RemoveExcessTags(this TagSet tags)
    {
        tags.Trim(
            t => String.IsNullOrEmpty(t) || t.Length > 100,
            t => String.Equals(t, Event.KnownTags.Critical, StringComparison.OrdinalIgnoreCase) || String.Equals(t, Event.KnownTags.Internal, StringComparison.OrdinalIgnoreCase),
            50);

        return tags;
    }

    /// <summary>
    /// Indicates whether the event has been marked as critical.
    /// </summary>
    public static bool IsCritical(this Event ev)
    {
        return ev.Tags is not null && ev.Tags.Contains(Event.KnownTags.Critical);
    }

    /// <summary>
    /// Marks the event as being a critical occurrence.
    /// </summary>
    public static void MarkAsCritical(this Event ev)
    {
        ev.Tags ??= [];
        ev.Tags.Add(Event.KnownTags.Critical);
        ev.Tags.RemoveExcessTags();
    }

    /// <summary>
    /// Returns true if the event type is not found.
    /// </summary>
    public static bool IsNotFound(this Event ev)
    {
        return ev.Type == Event.KnownTypes.NotFound;
    }

    /// <summary>
    /// Returns true if the event type is error.
    /// </summary>
    public static bool IsError(this Event ev)
    {
        return ev.Type == Event.KnownTypes.Error;
    }

    /// <summary>
    /// Returns true if the event type is log.
    /// </summary>
    public static bool IsLog(this Event ev)
    {
        return ev.Type == Event.KnownTypes.Log;
    }

    /// <summary>
    /// Returns true if the event type is feature usage.
    /// </summary>
    public static bool IsFeatureUsage(this Event ev)
    {
        return ev.Type == Event.KnownTypes.FeatureUsage;
    }

    /// <summary>
    /// Returns true if the event type is session heartbeat.
    /// </summary>
    public static bool IsSessionHeartbeat(this Event ev)
    {
        return ev.Type == Event.KnownTypes.SessionHeartbeat;
    }

    /// <summary>
    /// Returns true if the event type is session start.
    /// </summary>
    public static bool IsSessionStart(this Event ev)
    {
        return ev.Type == Event.KnownTypes.Session;
    }

    /// <summary>
    /// Returns true if the event type is session end.
    /// </summary>
    public static bool IsSessionEnd(this Event ev)
    {
        return ev.Type == Event.KnownTypes.SessionEnd;
    }

    /// <summary>
    /// Adds the request info to the event.
    /// </summary>
    public static void AddRequestInfo(this Event ev, RequestInfo request)
    {
        ev.Data ??= new DataDictionary();
        ev.Data[Event.KnownDataKeys.RequestInfo] = request;
    }

    /// <summary>
    /// Gets the user info object from extended data.
    /// </summary>
    public static UserInfo? GetUserIdentity(this Event ev, ITextSerializer serializer, ILogger logger)
    {
        if (ev.Data is null || !ev.Data.TryGetValue(Event.KnownDataKeys.UserInfo, out object? rawValue) || rawValue is null)
            return null;

        if (rawValue is UserInfo userInfo)
            return userInfo;

        if (rawValue is Dictionary<string, object?> dictionary && TryCreateUserInfoFromDictionary(dictionary, out var parsedUserInfo))
            return parsedUserInfo;

        try
        {
            return ev.Data.GetValue<UserInfo>(Event.KnownDataKeys.UserInfo, serializer);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize {DataKey} for event type {EventType}", Event.KnownDataKeys.UserInfo, ev.Type);
        }

        return null;
    }

    private static bool TryCreateUserInfoFromDictionary(Dictionary<string, object?> dictionary, out UserInfo? userInfo)
    {
        userInfo = null;
        if (!ReferenceEquals(dictionary.Comparer, StringComparer.OrdinalIgnoreCase))
            return false;

        string? identity = null;
        string? name = null;
        DataDictionary? data = null;

        foreach (var (key, value) in dictionary)
        {
            if (String.Equals(key, nameof(UserInfo.Identity), StringComparison.OrdinalIgnoreCase))
            {
                if (value is not null && value is not string)
                    return false;

                identity = (string?)value;
            }
            else if (String.Equals(key, nameof(UserInfo.Name), StringComparison.OrdinalIgnoreCase))
            {
                if (value is not null && value is not string)
                    return false;

                name = (string?)value;
            }
            else if (String.Equals(key, nameof(UserInfo.Data), StringComparison.OrdinalIgnoreCase))
            {
                if (value is DataDictionary existingData)
                    data = existingData;
                else if (value is Dictionary<string, object?> rawData)
                    data = new DataDictionary(rawData);
                else if (value is not null)
                    return false;
            }
        }

        userInfo = new UserInfo
        {
            Identity = identity,
            Name = name,
            Data = data ?? new DataDictionary()
        };
        return true;
    }

    public static string? GetVersion(this Event ev)
    {
        return ev.Data != null && ev.Data.TryGetValue(Event.KnownDataKeys.Version, out object? value) ? value as string : null;
    }

    /// <summary>
    /// Sets the version that the event happened on.
    /// </summary>
    /// <param name="ev">The event</param>
    /// <param name="version">The version.</param>
    public static void SetVersion(this Event ev, string? version)
    {
        ev.Data ??= new DataDictionary();
        if (String.IsNullOrWhiteSpace(version))
            ev.Data.Remove(Event.KnownDataKeys.Version);
        else
            ev.Data[Event.KnownDataKeys.Version] = version.Trim();
    }

    public static SubmissionClient? GetSubmissionClient(this Event ev, ITextSerializer serializer, ILogger logger)
    {
        if (ev.Data is null || !ev.Data.ContainsKey(Event.KnownDataKeys.SubmissionClient))
            return null;

        try
        {
            return ev.Data.GetValue<SubmissionClient>(Event.KnownDataKeys.SubmissionClient, serializer);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize {DataKey} for event type {EventType}", Event.KnownDataKeys.SubmissionClient, ev.Type);
        }

        return null;
    }

    public static bool HasLocation(this Event ev)
    {
        return ev.Data != null && ev.Data.ContainsKey(Event.KnownDataKeys.Location);
    }

    public static Location? GetLocation(this Event ev, ITextSerializer serializer, ILogger logger)
    {
        if (ev.Data is null || !ev.Data.ContainsKey(Event.KnownDataKeys.Location))
            return null;

        try
        {
            return ev.Data.GetValue<Location>(Event.KnownDataKeys.Location, serializer);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize {DataKey} for event type {EventType}", Event.KnownDataKeys.Location, ev.Type);
        }

        return null;
    }

    public static string? GetLevel(this Event ev)
    {
        return ev.Data != null && ev.Data.TryGetValue(Event.KnownDataKeys.Level, out object? value) ? value as string : null;
    }

    public static void SetLevel(this Event ev, string level)
    {
        ev.Data ??= new DataDictionary();
        ev.Data[Event.KnownDataKeys.Level] = level;
    }

    public static string? GetSubmissionMethod(this Event ev)
    {
        return ev.Data != null && ev.Data.TryGetValue(Event.KnownDataKeys.SubmissionMethod, out object? value) ? value as string : null;
    }

    public static void SetSubmissionClient(this Event ev, SubmissionClient client)
    {
        ev.Data ??= new DataDictionary();
        ev.Data[Event.KnownDataKeys.SubmissionClient] = client;
    }

    public static void SetLocation(this Event ev, Location? location)
    {
        ev.Data ??= new DataDictionary();
        if (location is null)
            ev.Data.Remove(Event.KnownDataKeys.Location);
        else
            ev.Data[Event.KnownDataKeys.Location] = location;
    }

    public static void SetEnvironmentInfo(this Event ev, EnvironmentInfo? environmentInfo)
    {
        ev.Data ??= new DataDictionary();
        if (environmentInfo is null)
            ev.Data.Remove(Event.KnownDataKeys.EnvironmentInfo);
        else
            ev.Data[Event.KnownDataKeys.EnvironmentInfo] = environmentInfo;
    }

    /// <summary>
    /// Gets the stacking info from extended data.
    /// </summary>
    public static ManualStackingInfo? GetManualStackingInfo(this Event ev, ITextSerializer serializer, ILogger logger)
    {
        if (ev.Data is null || !ev.Data.ContainsKey(Event.KnownDataKeys.ManualStackingInfo))
            return null;

        try
        {
            return ev.Data.GetValue<ManualStackingInfo>(Event.KnownDataKeys.ManualStackingInfo, serializer);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize {DataKey} for event type {EventType}", Event.KnownDataKeys.ManualStackingInfo, ev.Type);
        }

        return null;
    }

    /// <summary>
    /// Changes default stacking behavior
    /// </summary>
    /// <param name="ev">The event</param>
    /// <param name="signatureData">Key value pair that determines how the event is stacked.</param>
    public static void SetManualStackingInfo(this Event ev, IDictionary<string, string> signatureData)
    {
        ev.Data ??= new DataDictionary();
        if (signatureData.Count == 0)
            ev.Data.Remove(Event.KnownDataKeys.ManualStackingInfo);
        else
            ev.Data[Event.KnownDataKeys.ManualStackingInfo] = new ManualStackingInfo(signatureData);
    }

    /// <summary>
    /// Changes default stacking behavior
    /// </summary>
    /// <param name="ev">The event</param>
    /// <param name="title">The stack title.</param>
    /// <param name="signatureData">Key value pair that determines how the event is stacked.</param>
    public static void SetManualStackingInfo(this Event ev, string title, IDictionary<string, string> signatureData)
    {
        ev.Data ??= new DataDictionary();
        if (String.IsNullOrWhiteSpace(title) || signatureData is null || signatureData.Count == 0)
            ev.Data.Remove(Event.KnownDataKeys.ManualStackingInfo);
        else
            ev.Data[Event.KnownDataKeys.ManualStackingInfo] = new ManualStackingInfo(title, signatureData);
    }

    /// <summary>
    /// Changes default stacking behavior by setting the stacking info.
    /// </summary>
    /// <param name="ev">The event</param>
    /// <param name="manualStackingKey">The manual stacking key.</param>
    public static void SetManualStackingKey(this Event ev, string manualStackingKey)
    {
        ev.Data ??= new DataDictionary();
        if (String.IsNullOrWhiteSpace(manualStackingKey))
            ev.Data.Remove(Event.KnownDataKeys.ManualStackingInfo);
        else
            ev.Data[Event.KnownDataKeys.ManualStackingInfo] = new ManualStackingInfo(null, new Dictionary<string, string> { { "ManualStackingKey", manualStackingKey } });
    }

    /// <summary>
    /// Changes default stacking behavior by setting the stacking info.
    /// </summary>
    /// <param name="ev">The event</param>
    /// <param name="title">The stack title.</param>
    /// <param name="manualStackingKey">The manual stacking key.</param>
    public static void SetManualStackingKey(this Event ev, string title, string manualStackingKey)
    {
        ev.Data ??= new DataDictionary();
        if (String.IsNullOrWhiteSpace(title) || String.IsNullOrWhiteSpace(manualStackingKey))
            ev.Data.Remove(Event.KnownDataKeys.ManualStackingInfo);
        else
            ev.Data[Event.KnownDataKeys.ManualStackingInfo] = new ManualStackingInfo(title, new Dictionary<string, string> { { "ManualStackingKey", manualStackingKey } });
    }

    /// <summary>
    /// Sets the user's identity (ie. email address, username, user id) that the event happened to.
    /// </summary>
    /// <param name="ev">The event</param>
    /// <param name="identity">The user's identity that the event happened to.</param>
    public static void SetUserIdentity(this Event ev, string identity)
    {
        ev.SetUserIdentity(identity, null);
    }

    /// <summary>
    /// Sets the user's identity (ie. email address, username, user id) and name that the event happened to.
    /// </summary>
    /// <param name="ev">The event</param>
    /// <param name="identity">The user's identity that the event happened to.</param>
    /// <param name="name">The user's friendly name that the event happened to.</param>
    public static void SetUserIdentity(this Event ev, string identity, string? name)
    {
        ev.Data ??= new DataDictionary();
        if (String.IsNullOrWhiteSpace(identity) && String.IsNullOrWhiteSpace(name))
            ev.Data.Remove(Event.KnownDataKeys.UserInfo);
        else
            ev.SetUserIdentity(new UserInfo(identity, name));
    }

    /// <summary>
    /// Sets the user's identity (ie. email address, username, user id) and name that the event happened to.
    /// </summary>
    /// <param name="ev">The event</param>
    /// <param name="userInfo">The user's identity that the event happened to.</param>
    public static void SetUserIdentity(this Event ev, UserInfo? userInfo)
    {
        ev.Data ??= new DataDictionary();
        if (userInfo is null)
            ev.Data.Remove(Event.KnownDataKeys.UserInfo);
        else
            ev.Data[Event.KnownDataKeys.UserInfo] = userInfo;
    }

    public static void RemoveUserIdentity(this Event ev)
    {
        ev.Data?.Remove(Event.KnownDataKeys.UserInfo);
    }

    /// <summary>
    /// Gets the user description from extended data.
    /// </summary>
    public static UserDescription? GetUserDescription(this Event ev, ITextSerializer serializer, ILogger logger)
    {
        if (ev.Data is null || !ev.Data.ContainsKey(Event.KnownDataKeys.UserDescription))
            return null;

        try
        {
            return ev.Data.GetValue<UserDescription>(Event.KnownDataKeys.UserDescription, serializer);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to deserialize {DataKey} for event type {EventType}", Event.KnownDataKeys.UserDescription, ev.Type);
        }

        return null;
    }

    /// <summary>
    /// Sets the user's description of the event.
    /// </summary>
    /// <param name="ev">The event</param>
    /// <param name="emailAddress">The email address</param>
    /// <param name="description">The user's description of the event.</param>
    public static void SetUserDescription(this Event ev, string emailAddress, string description)
    {
        ev.Data ??= new DataDictionary();
        if (String.IsNullOrWhiteSpace(emailAddress) && String.IsNullOrWhiteSpace(description))
            ev.Data.Remove(Event.KnownDataKeys.UserDescription);
        else
            ev.Data[Event.KnownDataKeys.UserDescription] = new UserDescription(emailAddress, description);
    }

    /// <summary>
    /// Sets the user's description of the event.
    /// </summary>
    /// <param name="ev">The event.</param>
    /// <param name="description">The user's description.</param>
    public static void SetUserDescription(this Event ev, UserDescription description)
    {
        ev.Data ??= new DataDictionary();
        if (String.IsNullOrWhiteSpace(description.EmailAddress) && String.IsNullOrWhiteSpace(description.Description))
            ev.Data.Remove(Event.KnownDataKeys.UserDescription);
        else
            ev.Data[Event.KnownDataKeys.UserDescription] = description;
    }

    /// <summary>
    /// Serializes an event to UTF-8 JSON bytes using the specified serializer.
    /// </summary>
    public static byte[] GetBytes(this Event ev, ITextSerializer serializer)
    {
        return serializer.SerializeToBytes(ev);
    }
}
