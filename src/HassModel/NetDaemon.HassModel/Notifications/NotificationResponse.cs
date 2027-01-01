namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Represents the result of a user interacting with (or dismissing) an actionable notification.
/// </summary>
/// <typeparam name="TAction">The strongly-typed action key type.</typeparam>
public sealed record NotificationResponse<TAction>
{
    /// <summary>
    /// How the notification interaction concluded.
    /// </summary>
    public required NotificationOutcome Outcome { get; init; }

    /// <summary>
    /// The selected action key when <see cref="Outcome"/> is <see cref="NotificationOutcome.ActionSelected"/>.
    /// </summary>
    public TAction? Action { get; init; }

    /// <summary>
    /// The text entered by the user when replying to a text-input action.
    /// </summary>
    public string? ReplyText { get; init; }

    /// <summary>
    /// The notification tag associated with this interaction.
    /// </summary>
    public string Tag { get; init; } = string.Empty;

    /// <summary>
    /// The target that responded, when it could be resolved. With several targets this is <c>null</c> when an iOS device
    /// responds, because its events do not identify the device.
    /// </summary>
    public MobileAppTarget? RespondedTarget { get; init; }

    /// <summary>
    /// The Companion App's own device ID from the notification event, if present (Android only). This is not the
    /// Home Assistant device registry ID.
    /// </summary>
    public string? DeviceId { get; init; }

    /// <summary>
    /// The raw Home Assistant event data payload, if available.
    /// </summary>
    public JsonElement? RawEventData { get; init; }
}
