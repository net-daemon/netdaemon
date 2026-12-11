namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Options controlling presentation, media, delivery urgency, and lifecycle of a Home Assistant notification.
/// </summary>
public sealed record NotificationOptions
{
    /// <summary>
    /// Optional correlation tag used to replace or clear the notification.
    /// For actionable notifications, a unique tag is automatically generated when omitted.
    /// </summary>
    public string? Tag { get; init; }

    /// <summary>
    /// Optional notification group identifier for grouping related notifications on the device.
    /// </summary>
    public string? Group { get; init; }

    /// <summary>
    /// Optional camera entity to attach as a live preview (iOS <c>entity_id</c>) and snapshot (Android/iOS <c>image</c>).
    /// </summary>
    public ICameraEntityCore? Camera { get; init; }

    /// <summary>
    /// Optional image URL or Home Assistant path (e.g. <c>/local/snapshot.jpg</c>).
    /// </summary>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Home Assistant Companion App accepts relative media paths.")]
    public string? ImageUrl { get; init; }

    /// <summary>
    /// Optional video URL or Home Assistant path.
    /// </summary>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Home Assistant Companion App accepts relative media paths.")]
    public string? VideoUrl { get; init; }

    /// <summary>
    /// Optional URL or relative Home Assistant dashboard path opened when tapping the notification body.
    /// </summary>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Home Assistant Companion App accepts relative dashboard paths.")]
    public string? ClickActionUrl { get; init; }

    /// <summary>
    /// Optional Android notification channel name.
    /// </summary>
    public string? Channel { get; init; }

    /// <summary>
    /// Optional Android notification importance (e.g. <c>high</c>, <c>default</c>, <c>low</c>, <c>min</c>).
    /// </summary>
    public string? Importance { get; init; }

    /// <summary>
    /// When <c>true</c>, sends the notification as a high-priority critical alert across Android and iOS.
    /// </summary>
    public bool Critical { get; init; }

    /// <summary>
    /// Optional volume (0.0 to 1.0) used for iOS critical alerts when <see cref="Critical"/> is <c>true</c>. Defaults to <c>1.0</c>.
    /// </summary>
    public double? CriticalVolume { get; init; }

    /// <summary>
    /// When <c>true</c>, keeps the notification visible after it is tapped (Android <c>sticky</c>).
    /// </summary>
    public bool Sticky { get; init; }

    /// <summary>
    /// When <c>true</c>, prevents the user from swiping away the notification (Android <c>persistent</c>).
    /// </summary>
    public bool Persistent { get; init; }

    /// <summary>
    /// When <c>true</c> (the default), automatically sends <c>clear_notification</c> to remaining targets once a response is received
    /// or to all targets when an <c>AskAsync</c> call times out.
    /// </summary>
    public bool AutoClearOnComplete { get; init; } = true;

    /// <summary>
    /// When <c>true</c>, automatically clears pending notifications sent by this app when the app stops or is reloaded.
    /// Defaults to <c>false</c>.
    /// </summary>
    public bool ClearOnAppStop { get; init; }

    /// <summary>
    /// Optional dictionary of additional platform-specific fields merged into the notification <c>data</c> payload.
    /// </summary>
    public IDictionary<string, object?>? AdditionalData { get; init; }
}
