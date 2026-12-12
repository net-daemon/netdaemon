namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Service for sending rich and strongly-typed actionable notifications through Home Assistant.
/// </summary>
/// <remarks>
/// The implementation is stateless: it only wraps the app's <see cref="IHaContext"/>. Injecting it is optional; the
/// extension methods in <see cref="NotificationTargetExtensions"/> behave identically.
/// </remarks>
public interface INotificationService
{
    /// <summary>
    /// Creates a <see cref="NotificationTarget"/> for a legacy Home Assistant <c>notify.*</c> service by name.
    /// </summary>
    /// <param name="serviceName">Service name with or without the <c>notify.</c> prefix (e.g. <c>mobile_app_tomas_iphone</c>).</param>
    /// <param name="displayName">Optional human-friendly display name.</param>
    NotificationTarget Target(string serviceName, string? displayName = null);

    /// <summary>
    /// Sends a notification to a single target.
    /// </summary>
    void Send(
        INotificationTarget target,
        string message,
        string? title = null,
        NotificationOptions? options = null);

    /// <summary>
    /// Sends a notification to multiple targets.
    /// </summary>
    void Send(
        IEnumerable<INotificationTarget> targets,
        string message,
        string? title = null,
        NotificationOptions? options = null);

    /// <summary>
    /// Sends a notification to a single target and returns a handle to update or clear it later, or to observe its dismissal.
    /// The notification always carries a tag: <see cref="NotificationOptions.Tag"/> when supplied, otherwise a generated one.
    /// Intended for Home Assistant Companion App targets, which support tags.
    /// </summary>
    INotificationHandle SendTracked(
        INotificationTarget target,
        string message,
        string? title = null,
        NotificationOptions? options = null);

    /// <summary>
    /// Sends a notification to multiple targets and returns a handle to update or clear it later, or to observe its dismissal.
    /// The notification always carries a tag: <see cref="NotificationOptions.Tag"/> when supplied, otherwise a generated one.
    /// Intended for Home Assistant Companion App targets, which support tags.
    /// </summary>
    INotificationHandle SendTracked(
        IEnumerable<INotificationTarget> targets,
        string message,
        string? title = null,
        NotificationOptions? options = null);

    /// <summary>
    /// Sends an actionable notification to a single target and awaits the user's response.
    /// </summary>
    Task<NotificationResponse<TAction>> AskAsync<TAction>(
        INotificationTarget target,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends an actionable notification to multiple targets and awaits the first response.
    /// </summary>
    Task<NotificationResponse<TAction>> AskAsync<TAction>(
        IEnumerable<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a binary confirmation prompt to a single target, returning <c>true</c> for confirm, <c>false</c> for cancel,
    /// or <c>null</c> if dismissed, timed out, or cancelled.
    /// </summary>
    Task<bool?> AskConfirmationAsync(
        INotificationTarget target,
        string message,
        string? title = null,
        string confirmTitle = "Yes",
        string cancelTitle = "No",
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a binary confirmation prompt to multiple targets, returning <c>true</c> for confirm, <c>false</c> for cancel,
    /// or <c>null</c> if dismissed, timed out, or cancelled.
    /// </summary>
    Task<bool?> AskConfirmationAsync(
        IEnumerable<INotificationTarget> targets,
        string message,
        string? title = null,
        string confirmTitle = "Yes",
        string cancelTitle = "No",
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends an actionable notification to a single target and returns a handle for reactive observation, updates, and dismissal.
    /// </summary>
    INotificationHandle<TAction> SendActionable<TAction>(
        INotificationTarget target,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null);

    /// <summary>
    /// Sends an actionable notification to multiple targets and returns a handle for reactive observation, updates, and dismissal.
    /// </summary>
    INotificationHandle<TAction> SendActionable<TAction>(
        IEnumerable<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null);

    /// <summary>
    /// Clears a previously sent notification with the specified tag on a single target.
    /// </summary>
    void Clear(INotificationTarget target, string tag);

    /// <summary>
    /// Clears a previously sent notification with the specified tag on multiple targets.
    /// </summary>
    void Clear(IEnumerable<INotificationTarget> targets, string tag);
}
