namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Raised when a user dismisses a tracked or actionable notification on one of its targets.
/// </summary>
public sealed record NotificationCleared
{
    /// <summary>
    /// The tag of the dismissed notification.
    /// </summary>
    public string Tag { get; init; } = string.Empty;

    /// <summary>
    /// The target on which the notification was dismissed, when it could be resolved from the event metadata.
    /// </summary>
    public INotificationTarget? RespondedTarget { get; init; }

    /// <summary>
    /// The Home Assistant device ID reported in the notification event, if present.
    /// </summary>
    public string? DeviceId { get; init; }

    /// <summary>
    /// The raw Home Assistant event data payload, if available.
    /// </summary>
    public JsonElement? RawEventData { get; init; }
}
