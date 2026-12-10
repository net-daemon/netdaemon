namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Represents any Home Assistant notification target, whether a modern <c>notify.*</c> entity
/// (invoked via <c>notify.send_message</c>) or a legacy <c>notify.*</c> service (such as <c>notify.mobile_app_*</c>).
/// </summary>
public interface INotificationTarget
{
    /// <summary>
    /// The Home Assistant context associated with this notification target.
    /// </summary>
    IHaContext HaContext { get; }

    /// <summary>
    /// Stable identifier used for target equality and responder correlation (e.g. <c>notify.mobile_app_tomas_iphone</c>).
    /// </summary>
    string TargetId { get; }

    /// <summary>
    /// Optional human-friendly display name for this target.
    /// </summary>
    string? DisplayName => null;

    /// <summary>
    /// Dispatches a notification payload to this target in Home Assistant.
    /// </summary>
    /// <param name="message">The notification body text (or command such as <c>clear_notification</c>).</param>
    /// <param name="title">Optional notification title.</param>
    /// <param name="data">Optional platform-specific notification data payload.</param>
    void DispatchNotification(string message, string? title, object? data);
}
