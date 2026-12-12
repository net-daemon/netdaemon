using NetDaemon.HassModel.Notifications.Internal;

namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Fluent extension methods for sending and interacting with notifications on <see cref="INotificationTarget"/> instances
/// (including both modern Home Assistant <c>notify.*</c> entities and legacy <c>notify.*</c> service targets).
/// </summary>
public static class NotificationTargetExtensions
{
    /// <summary>
    /// Sends a notification to this target.
    /// </summary>
    public static void Send(
        this INotificationTarget target,
        string message,
        string? title = null,
        NotificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        NotificationServiceResolver.Resolve(target.HaContext).Send(target, message, title, options);
    }

    /// <summary>
    /// Sends a notification to all targets in this sequence.
    /// </summary>
    public static void Send(
        this IEnumerable<INotificationTarget> targets,
        string message,
        string? title = null,
        NotificationOptions? options = null)
    {
        var targetList = MaterializeTargets(targets);
        if (targetList.Count == 0) return;

        NotificationServiceResolver.Resolve(targetList[0].HaContext).Send(targetList, message, title, options);
    }

    /// <summary>
    /// Sends a notification to this target and returns a handle to update or clear it later, or to observe its dismissal.
    /// The notification always carries a tag: <see cref="NotificationOptions.Tag"/> when supplied, otherwise a generated one.
    /// </summary>
    public static INotificationHandle SendTracked(
        this INotificationTarget target,
        string message,
        string? title = null,
        NotificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return NotificationServiceResolver.Resolve(target.HaContext).SendTracked(target, message, title, options);
    }

    /// <summary>
    /// Sends a notification to all targets in this sequence and returns a handle to update or clear it later, or to observe its dismissal.
    /// The notification always carries a tag: <see cref="NotificationOptions.Tag"/> when supplied, otherwise a generated one.
    /// </summary>
    public static INotificationHandle SendTracked(
        this IEnumerable<INotificationTarget> targets,
        string message,
        string? title = null,
        NotificationOptions? options = null)
    {
        var targetList = MaterializeNonEmptyTargets(targets);
        return NotificationServiceResolver.Resolve(targetList[0].HaContext).SendTracked(targetList, message, title, options);
    }

    /// <summary>
    /// Sends an actionable notification to this target and awaits the user's response.
    /// </summary>
    public static Task<NotificationResponse<TAction>> AskAsync<TAction>(
        this INotificationTarget target,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return NotificationServiceResolver.Resolve(target.HaContext)
            .AskAsync(target, message, actions, title, options, timeout, cancellationToken);
    }

    /// <summary>
    /// Sends an actionable notification to all targets in this sequence and awaits the first response.
    /// </summary>
    public static Task<NotificationResponse<TAction>> AskAsync<TAction>(
        this IEnumerable<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var targetList = MaterializeNonEmptyTargets(targets);
        return NotificationServiceResolver.Resolve(targetList[0].HaContext)
            .AskAsync(targetList, message, actions, title, options, timeout, cancellationToken);
    }

    /// <summary>
    /// Sends a binary confirmation prompt to this target, returning <c>true</c> for confirm, <c>false</c> for cancel,
    /// or <c>null</c> if dismissed, timed out, or cancelled.
    /// </summary>
    public static Task<bool?> AskConfirmationAsync(
        this INotificationTarget target,
        string message,
        string? title = null,
        string confirmTitle = "Yes",
        string cancelTitle = "No",
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return NotificationServiceResolver.Resolve(target.HaContext)
            .AskConfirmationAsync(target, message, title, confirmTitle, cancelTitle, options, timeout, cancellationToken);
    }

    /// <summary>
    /// Sends a binary confirmation prompt to all targets in this sequence, returning <c>true</c> for confirm, <c>false</c> for cancel,
    /// or <c>null</c> if dismissed, timed out, or cancelled.
    /// </summary>
    public static Task<bool?> AskConfirmationAsync(
        this IEnumerable<INotificationTarget> targets,
        string message,
        string? title = null,
        string confirmTitle = "Yes",
        string cancelTitle = "No",
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var targetList = MaterializeNonEmptyTargets(targets);
        return NotificationServiceResolver.Resolve(targetList[0].HaContext)
            .AskConfirmationAsync(targetList, message, title, confirmTitle, cancelTitle, options, timeout, cancellationToken);
    }

    /// <summary>
    /// Sends an actionable notification to this target and returns a handle for reactive observation, updates, and dismissal.
    /// </summary>
    public static INotificationHandle<TAction> SendActionable<TAction>(
        this INotificationTarget target,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return NotificationServiceResolver.Resolve(target.HaContext)
            .SendActionable(target, message, actions, title, options);
    }

    /// <summary>
    /// Sends an actionable notification to all targets in this sequence and returns a handle for reactive observation, updates, and dismissal.
    /// </summary>
    public static INotificationHandle<TAction> SendActionable<TAction>(
        this IEnumerable<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null)
    {
        var targetList = MaterializeNonEmptyTargets(targets);
        return NotificationServiceResolver.Resolve(targetList[0].HaContext)
            .SendActionable(targetList, message, actions, title, options);
    }

    /// <summary>
    /// Clears a previously sent notification with the specified tag on this target.
    /// </summary>
    public static void Clear(this INotificationTarget target, string tag)
    {
        ArgumentNullException.ThrowIfNull(target);
        NotificationServiceResolver.Resolve(target.HaContext).Clear(target, tag);
    }

    /// <summary>
    /// Clears a previously sent notification with the specified tag on all targets in this sequence.
    /// </summary>
    public static void Clear(this IEnumerable<INotificationTarget> targets, string tag)
    {
        var targetList = MaterializeTargets(targets);
        if (targetList.Count == 0) return;

        NotificationServiceResolver.Resolve(targetList[0].HaContext).Clear(targetList, tag);
    }

    private static List<INotificationTarget> MaterializeTargets(IEnumerable<INotificationTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return targets.ToList();
    }

    private static List<INotificationTarget> MaterializeNonEmptyTargets(IEnumerable<INotificationTarget> targets)
    {
        var targetList = MaterializeTargets(targets);
        if (targetList.Count == 0)
        {
            throw new ArgumentException("At least one notification target must be provided.", nameof(targets));
        }

        return targetList;
    }
}
