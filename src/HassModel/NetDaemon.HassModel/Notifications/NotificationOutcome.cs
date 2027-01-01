namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Represents the outcome of an actionable notification interaction.
/// </summary>
public enum NotificationOutcome
{
    /// <summary>
    /// The user selected one of the notification actions (or submitted an inline text reply).
    /// </summary>
    ActionSelected,

    /// <summary>
    /// The user dismissed or swiped away the notification (<c>mobile_app_notification_cleared</c>).
    /// </summary>
    Cleared,

    /// <summary>
    /// No response was received before the specified timeout elapsed.
    /// </summary>
    TimedOut,

    /// <summary>
    /// The wait ended without a response because the handle was cleared or the app stopped.
    /// </summary>
    Cancelled
}
