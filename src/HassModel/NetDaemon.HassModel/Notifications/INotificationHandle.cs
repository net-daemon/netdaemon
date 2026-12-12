namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Handle to a notification that was sent with a tag, supporting in-place updates, dismissal, and dismissal detection.
/// </summary>
/// <remarks>
/// The handle holds its own state and is not retained by NetDaemon: if you drop it without observing it, it is simply
/// garbage collected. Its observables only listen for Home Assistant events while subscribed, like any other Rx
/// stream, and they complete when <see cref="Clear"/> or <see cref="IDisposable.Dispose"/> is called, or when the app stops.
/// Sending another notification with the same <see cref="Tag"/> replaces it on the device but does not complete this handle:
/// events are matched by correlation ID, so this handle simply receives no further events.
/// </remarks>
public interface INotificationHandle : IDisposable
{
    /// <summary>
    /// The tag assigned to this notification.
    /// </summary>
    string Tag { get; }

    /// <summary>
    /// The targets to which this notification was dispatched.
    /// </summary>
    IReadOnlyList<INotificationTarget> Targets { get; }

    /// <summary>
    /// Observable stream that emits each time a user dismisses this notification on one of its targets
    /// (Home Assistant <c>mobile_app_notification_cleared</c> event). Completes when the handle is cleared or disposed.
    /// </summary>
    IObservable<NotificationCleared> Cleared { get; }

    /// <summary>
    /// Updates this notification in-place on all targets using its <see cref="Tag"/>.
    /// </summary>
    /// <param name="message">The updated notification body text.</param>
    /// <param name="title">Optional updated notification title.</param>
    /// <param name="options">Optional updated notification options (its tag is always bound to <see cref="Tag"/>).</param>
    void Update(string message, string? title = null, NotificationOptions? options = null);

    /// <summary>
    /// Dismisses this notification on all targets via <c>clear_notification</c> and completes its tracking lifecycle.
    /// </summary>
    void Clear();
}

/// <summary>
/// Handle to a live actionable notification, supporting reactive observation, awaiting responses, in-place updates, and dismissal.
/// </summary>
/// <typeparam name="TAction">The strongly-typed action key type.</typeparam>
public interface INotificationHandle<TAction> : INotificationHandle
{
    /// <summary>
    /// Observable stream emitting responses (<see cref="NotificationOutcome.ActionSelected"/> and <see cref="NotificationOutcome.Cleared"/>)
    /// for this notification.
    /// </summary>
    IObservable<NotificationResponse<TAction>> Responses { get; }

    /// <summary>
    /// Asynchronously waits for the next response to this notification, or until the optional timeout or cancellation occurs.
    /// </summary>
    /// <param name="timeout">Optional maximum time to wait before returning <see cref="NotificationOutcome.TimedOut"/>.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    Task<NotificationResponse<TAction>> WaitForResponseAsync(
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);
}
