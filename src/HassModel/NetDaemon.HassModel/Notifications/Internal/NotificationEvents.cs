namespace NetDaemon.HassModel.Notifications.Internal;

/// <summary>
/// A parsed <c>mobile_app_notification_action</c> or <c>mobile_app_notification_cleared</c> event.
/// </summary>
internal sealed record NotificationEvent(
    bool IsCleared,
    string? Tag,
    string? ActionId,
    string? DeviceId,
    string? ReplyText,
    JsonElement Data);

/// <summary>
/// Reads Companion App notification events from Home Assistant.
/// </summary>
internal static class NotificationEvents
{
    private const string ActionEventType = "mobile_app_notification_action";
    private const string ClearedEventType = "mobile_app_notification_cleared";
    private const string MobileAppDomain = "mobile_app";

    /// <summary>
    /// Notification events that belong to the notification with the given correlation ID. Subscribes to
    /// <see cref="IHaContext.Events"/> per subscriber, and completes when that stream completes (app stop).
    /// </summary>
    /// <remarks>
    /// Events without a correlation ID are passed on; callers match actions by the unique wire action ID and dismissals by tag.
    /// </remarks>
    public static IObservable<NotificationEvent> For(IHaContext haContext, string correlationId) =>
        Observable.Defer(() => haContext.Events)
            .Select(e => TryParse(e, correlationId))
            .Where(e => e is not null)
            .Select(e => e!);

    /// <summary>
    /// Resolves which of the targets a responding device (<c>device_id</c> from the event) corresponds to.
    /// </summary>
    /// <remarks>
    /// The <c>device_id</c> is the app's own ID, which the <c>mobile_app</c> integration registers as an identifier of the
    /// device; it is not the registry ID of the device. Only Android sends it, so with several targets an iOS responder
    /// cannot be resolved. The device is looked up through any entity registered on it, and its name is matched to the
    /// notify service of the Companion App: <c>notify.mobile_app_&lt;slug of the device name&gt;</c>.
    /// </remarks>
    public static MobileAppTarget? ResolveResponder(IReadOnlyList<MobileAppTarget> targets, string? deviceId)
    {
        if (targets.Count == 1)
        {
            return targets[0];
        }

        if (string.IsNullOrEmpty(deviceId))
        {
            return null;
        }

        var device = targets[0].HaContext.GetAllEntities()?
            .Select(e => e.Registration?.Device)
            .FirstOrDefault(d => d?.Identifiers?.Contains((MobileAppDomain, deviceId)) == true);

        if (device is null)
        {
            return null;
        }

        var serviceNames = new[] { device.Name, device.NameByUser }
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => $"mobile_app_{NormalizeSlug(name!)}")
            .ToArray();

        return targets.FirstOrDefault(t =>
            serviceNames.Contains(t.ServiceName, StringComparer.OrdinalIgnoreCase));
    }

    private static NotificationEvent? TryParse(Event haEvent, string correlationId)
    {
        var isCleared = string.Equals(haEvent.EventType, ClearedEventType, StringComparison.Ordinal);
        if (!isCleared && !string.Equals(haEvent.EventType, ActionEventType, StringComparison.Ordinal))
        {
            return null;
        }

        if (haEvent.DataElement is not { ValueKind: JsonValueKind.Object } data)
        {
            return null;
        }

        var eventCorrelationId = TryGetString(data, NotificationPayloadBuilder.CorrelationIdField);
        if (!string.IsNullOrEmpty(eventCorrelationId) &&
            !string.Equals(eventCorrelationId, correlationId, StringComparison.Ordinal))
        {
            return null;
        }

        return new NotificationEvent(
            isCleared,
            TryGetString(data, "tag"),
            isCleared ? null : TryGetString(data, "action"),
            TryGetString(data, "device_id"),
            TryGetString(data, "reply_text"),
            data.Clone());
    }

    private static string? TryGetString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static string NormalizeSlug(string value)
    {
        var chars = new char[value.Length];
        var length = 0;
        var previousWasUnderscore = false;

        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                chars[length++] = char.ToLowerInvariant(ch);
                previousWasUnderscore = false;
            }
            else if (!previousWasUnderscore && length > 0)
            {
                chars[length++] = '_';
                previousWasUnderscore = true;
            }
        }

        if (length > 0 && chars[length - 1] == '_')
        {
            length--;
        }

        return new string(chars, 0, length);
    }
}
