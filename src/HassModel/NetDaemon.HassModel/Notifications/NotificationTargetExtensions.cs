using NetDaemon.HassModel.Notifications.Internal;

namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Sends, updates and clears notifications on one or more notification targets.
/// </summary>
/// <remarks>
/// <para>
/// Plain messages (<see cref="Send(INotificationTarget, string, string?)"/>) work on every <see cref="INotificationTarget"/>.
/// Everything that needs a Companion App <c>data</c> payload (options, tags, actions, clearing) is only available on
/// <see cref="MobileAppTarget"/>. For a <see cref="MobileAppTarget"/>, <c>Send</c> returns a <see cref="NotificationHandle"/>,
/// which C# selects automatically because it is the more specific overload.
/// </para>
/// <para>
/// These methods keep no state: everything they need comes from the targets and their <see cref="IHaContext"/>.
/// All targets of one call should belong to the same app; the first target's <see cref="IHaContext"/> is used for events.
/// </para>
/// </remarks>
public static class NotificationTargetExtensions
{
    /// <summary>
    /// Sends a plain notification (message and title only) to a target.
    /// </summary>
    public static void Send(this INotificationTarget target, string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        Send([target], message, title);
    }

    /// <summary>
    /// Sends a plain notification (message and title only) to each target.
    /// </summary>
    public static void Send(this IEnumerable<INotificationTarget> targets, string message, string? title = null)
    {
        var targetList = Materialize(targets);
        ArgumentException.ThrowIfNullOrEmpty(message);

        foreach (var target in targetList)
        {
            target.DispatchNotification(message, title);
        }
    }

    /// <summary>
    /// Sends a tagged notification to a Companion App and returns a handle to update or clear it, or to observe its dismissal.
    /// </summary>
    public static NotificationHandle Send(this MobileAppTarget target, string message, string? title = null, NotificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Send([target], message, title, options);
    }

    /// <summary>
    /// Sends one tagged notification to each Companion App and returns a handle to update or clear it on all of them,
    /// or to observe its dismissal.
    /// </summary>
    public static NotificationHandle Send(this IEnumerable<MobileAppTarget> targets, string message, string? title = null, NotificationOptions? options = null)
    {
        var handle = new NotificationHandle(MaterializeNonEmpty(targets), options);
        handle.Send(message, title);
        return handle;
    }

    /// <summary>
    /// Sends a notification with actions to a Companion App and returns a handle to observe or await responses.
    /// </summary>
    public static NotificationHandle<TAction> SendActionable<TAction>(
        this MobileAppTarget target,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return SendActionable([target], message, actions, title, options);
    }

    /// <summary>
    /// Sends one notification with actions to each Companion App and returns a handle to observe or await responses from any of them.
    /// </summary>
    public static NotificationHandle<TAction> SendActionable<TAction>(
        this IEnumerable<MobileAppTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null)
    {
        var handle = new NotificationHandle<TAction>(MaterializeNonEmpty(targets), actions, options);
        handle.Send(message, title);
        return handle;
    }

    /// <summary>
    /// Sends a notification with actions to a Companion App and waits for the response.
    /// </summary>
    /// <inheritdoc cref="AskAsync{TAction}(IEnumerable{MobileAppTarget}, string, IReadOnlyList{NotificationActionItem{TAction}}, string?, NotificationOptions?, TimeSpan?, bool, TimeProvider?, CancellationToken)"/>
    public static Task<NotificationResponse<TAction>> AskAsync<TAction>(
        this MobileAppTarget target,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        bool autoClear = true,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return AskAsync([target], message, actions, title, options, timeout, autoClear, timeProvider, cancellationToken);
    }

    /// <summary>
    /// Sends one notification with actions to each Companion App and waits for the first response from any of them.
    /// </summary>
    /// <param name="targets">The Companion Apps to ask.</param>
    /// <param name="message">The notification body text.</param>
    /// <param name="actions">The actions to offer.</param>
    /// <param name="title">Optional notification title.</param>
    /// <param name="options">Optional Companion App options.</param>
    /// <param name="timeout">Optional maximum time to wait before returning <see cref="NotificationOutcome.TimedOut"/>.</param>
    /// <param name="autoClear">
    /// When <c>true</c> (the default), clears the notification from the other targets after a response (and also from the
    /// responding target when <see cref="NotificationOptions.Sticky"/> is set), and from all targets after a timeout.
    /// </param>
    /// <param name="timeProvider">Optional clock for the timeout, e.g. a <c>FakeTimeProvider</c> in tests. Defaults to <see cref="TimeProvider.System"/>.</param>
    /// <param name="cancellationToken">Cancels the wait with an <see cref="OperationCanceledException"/>; the notification is not cleared.</param>
    public static async Task<NotificationResponse<TAction>> AskAsync<TAction>(
        this IEnumerable<MobileAppTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        bool autoClear = true,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        NotificationHandle<TAction>.ValidateTimeout(timeout);
        ArgumentException.ThrowIfNullOrEmpty(message);

        var handle = new NotificationHandle<TAction>(MaterializeNonEmpty(targets), actions, options);

        // Start listening before sending, so a response can never arrive before we observe it.
        var responseTask = handle.WaitForResponseAsync(timeout, timeProvider, cancellationToken);
        handle.Send(message, title);

        var response = await responseTask.ConfigureAwait(false);

        if (autoClear)
        {
            switch (response.Outcome)
            {
                case NotificationOutcome.ActionSelected:
                    var clearResponder = options?.Sticky ?? false;
                    handle.Targets
                        .Where(t => clearResponder || !t.Equals(response.RespondedTarget))
                        .Clear(handle.Tag);
                    break;
                case NotificationOutcome.TimedOut:
                    handle.Targets.Clear(handle.Tag);
                    break;
            }
        }

        return response;
    }

    /// <summary>
    /// Asks a yes/no question on a Companion App.
    /// </summary>
    /// <inheritdoc cref="AskConfirmationAsync(IEnumerable{MobileAppTarget}, string, string?, string, string, NotificationOptions?, TimeSpan?, bool, TimeProvider?, CancellationToken)"/>
    public static Task<bool?> AskConfirmationAsync(
        this MobileAppTarget target,
        string message,
        string? title = null,
        string confirmTitle = "Yes",
        string cancelTitle = "No",
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        bool autoClear = true,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return AskConfirmationAsync([target], message, title, confirmTitle, cancelTitle, options, timeout, autoClear, timeProvider, cancellationToken);
    }

    /// <summary>
    /// Asks a yes/no question on each Companion App and waits for the first answer.
    /// </summary>
    /// <returns><c>true</c> or <c>false</c> for the selected button; <c>null</c> when dismissed, timed out, or the app stopped.</returns>
    /// <inheritdoc cref="AskAsync{TAction}(IEnumerable{MobileAppTarget}, string, IReadOnlyList{NotificationActionItem{TAction}}, string?, NotificationOptions?, TimeSpan?, bool, TimeProvider?, CancellationToken)"/>
    public static async Task<bool?> AskConfirmationAsync(
        this IEnumerable<MobileAppTarget> targets,
        string message,
        string? title = null,
        string confirmTitle = "Yes",
        string cancelTitle = "No",
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        bool autoClear = true,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        NotificationActionItem<bool>[] actions =
        [
            NotificationAction.Button(true, confirmTitle),
            NotificationAction.Button(false, cancelTitle)
        ];

        var response = await targets.AskAsync(message, actions, title, options, timeout, autoClear, timeProvider, cancellationToken)
            .ConfigureAwait(false);

        return response.Outcome == NotificationOutcome.ActionSelected ? response.Action : null;
    }

    /// <summary>
    /// Removes the notification with the given tag from a Companion App (<c>clear_notification</c>).
    /// </summary>
    public static void Clear(this MobileAppTarget target, string tag)
    {
        ArgumentNullException.ThrowIfNull(target);
        Clear([target], tag);
    }

    /// <summary>
    /// Removes the notification with the given tag from each Companion App (<c>clear_notification</c>).
    /// </summary>
    public static void Clear(this IEnumerable<MobileAppTarget> targets, string tag)
    {
        var targetList = Materialize(targets);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        var data = NotificationPayloadBuilder.BuildClearData(tag);
        foreach (var target in targetList)
        {
            target.DispatchNotification(NotificationPayloadBuilder.ClearNotificationMessage, title: null, data);
        }
    }

    private static List<T> Materialize<T>(IEnumerable<T> targets) where T : INotificationTarget
    {
        ArgumentNullException.ThrowIfNull(targets);

        var list = targets.ToList();
        foreach (var target in list)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(targets));
        }

        return list;
    }

    private static List<MobileAppTarget> MaterializeNonEmpty(IEnumerable<MobileAppTarget> targets)
    {
        var list = Materialize(targets);
        if (list.Count == 0)
        {
            throw new ArgumentException("At least one notification target must be provided.", nameof(targets));
        }

        return list;
    }
}
