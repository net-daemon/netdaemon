using System.Reactive;
using NetDaemon.HassModel.Notifications.Internal;

namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Handle to a tagged notification sent to one or more <see cref="MobileAppTarget"/>s, used to replace it,
/// clear it, or observe when the user dismisses it.
/// </summary>
/// <remarks>
/// The handle holds its own state and NetDaemon keeps no reference to it: a handle that is not observed is simply
/// garbage collected. Its observables only listen to Home Assistant events while subscribed, like any other Rx stream,
/// and complete when <see cref="Clear"/> is called or the app stops. Events are matched by a correlation ID that is
/// unique per handle, so another notification that reuses the same <see cref="Tag"/> replaces this one on the device
/// but never delivers its events to this handle.
/// </remarks>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The AsyncSubject holds no resources; disposing it would only break late subscribers. The handle's lifetime is defined by its subscriptions.")]
public class NotificationHandle
{
    // Completes when the handle is cleared; late subscribers complete immediately.
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Must stay usable after completion so late subscribers complete instead of throwing ObjectDisposedException.")]
    private readonly AsyncSubject<Unit> _closed = new();
    private int _isClosed;
    private NotificationOptions? _options;

    internal NotificationHandle(IReadOnlyList<MobileAppTarget> targets, NotificationOptions? options)
    {
        Targets = targets;
        CorrelationId = Guid.NewGuid().ToString("N")[..12];
        Tag = string.IsNullOrWhiteSpace(options?.Tag) ? $"nd-{CorrelationId}" : options.Tag;
        _options = options;
    }

    /// <summary>
    /// The tag of this notification: <see cref="NotificationOptions.Tag"/>, or a generated <c>nd-…</c> tag.
    /// </summary>
    public string Tag { get; }

    /// <summary>
    /// The targets this notification was sent to.
    /// </summary>
    public IReadOnlyList<MobileAppTarget> Targets { get; }

    internal string CorrelationId { get; }

    /// <summary>
    /// Emits each time the user dismisses this notification on one of its targets (<c>mobile_app_notification_cleared</c>,
    /// Android only). Completes when the handle is cleared or the app stops.
    /// </summary>
    public IObservable<NotificationCleared> Cleared =>
        Events
            .Where(e => e.IsCleared && string.Equals(e.Tag, Tag, StringComparison.Ordinal))
            .Select(e => new NotificationCleared
            {
                Tag = Tag,
                RespondedTarget = NotificationEvents.ResolveResponder(Targets, e.DeviceId),
                DeviceId = e.DeviceId,
                RawEventData = e.Data
            });

    /// <summary>
    /// Notification events for this handle, until it is cleared or the app stops.
    /// </summary>
    private protected IObservable<NotificationEvent> Events =>
        NotificationEvents.For(Targets[0].HaContext, CorrelationId).TakeUntil(_closed);

    /// <summary>
    /// Replaces this notification on all its targets by sending a new one with the same <see cref="Tag"/>
    /// (see "Replacing" in the Companion App notification docs).
    /// </summary>
    /// <param name="message">The new notification body text.</param>
    /// <param name="title">Optional new notification title.</param>
    /// <param name="options">
    /// Optional new options, used for this and later replacements. When omitted, the options of the previous send are kept.
    /// The tag is always <see cref="Tag"/>.
    /// </param>
    public void Replace(string message, string? title = null, NotificationOptions? options = null)
    {
        if (options is not null)
        {
            _options = options;
        }

        Send(message, title);
    }

    /// <summary>
    /// Removes this notification from all its targets (<c>clear_notification</c>) and completes the handle's streams.
    /// </summary>
    public void Clear()
    {
        Targets.Clear(Tag);

        if (Interlocked.Exchange(ref _isClosed, 1) != 0)
        {
            return;
        }

        _closed.OnNext(Unit.Default);
        _closed.OnCompleted();
    }

    internal void Send(string message, string? title)
    {
        ArgumentException.ThrowIfNullOrEmpty(message);

        var data = BuildData(_options);
        foreach (var target in Targets)
        {
            target.DispatchNotification(message, title, data);
        }
    }

    private protected virtual Dictionary<string, object?> BuildData(NotificationOptions? options) =>
        NotificationPayloadBuilder.BuildData(Tag, CorrelationId, options);
}

/// <summary>
/// Handle to an actionable notification, used to observe or await the user's responses, replace it, or clear it.
/// </summary>
/// <typeparam name="TAction">The strongly-typed action key type.</typeparam>
public sealed class NotificationHandle<TAction> : NotificationHandle
{
    private readonly IReadOnlyList<NotificationAction<TAction>> _actions;
    private readonly Dictionary<string, TAction> _actionMap;

    internal NotificationHandle(
        IReadOnlyList<MobileAppTarget> targets,
        IReadOnlyList<NotificationAction<TAction>> actions,
        NotificationOptions? options)
        : base(targets, options)
    {
        // Builds (and validates) the payload once to learn the wire action IDs, which only depend on the correlation ID.
        _actionMap = NotificationPayloadBuilder.BuildActionableData(Tag, CorrelationId, actions, options).ActionMap;
        _actions = actions;
    }

    /// <summary>
    /// Emits each response to this notification: <see cref="NotificationOutcome.ActionSelected"/> when the user selects an
    /// action and <see cref="NotificationOutcome.Cleared"/> when they dismiss it. Completes when the handle is cleared or the app stops.
    /// </summary>
    public IObservable<NotificationResponse<TAction>> Responses =>
        Events
            .Select(ToResponse)
            .Where(r => r is not null)
            .Select(r => r!);

    /// <summary>
    /// Waits for the next response to this notification.
    /// </summary>
    /// <param name="timeout">Optional maximum time to wait before returning <see cref="NotificationOutcome.TimedOut"/>.</param>
    /// <param name="timeProvider">Optional clock for the timeout, e.g. a <c>FakeTimeProvider</c> in tests. Defaults to <see cref="TimeProvider.System"/>.</param>
    /// <param name="cancellationToken">Cancels the wait with an <see cref="OperationCanceledException"/>.</param>
    /// <returns>
    /// The response, <see cref="NotificationOutcome.TimedOut"/>, or <see cref="NotificationOutcome.Cancelled"/> when the handle
    /// is cleared or the app stops.
    /// </returns>
    public async Task<NotificationResponse<TAction>> WaitForResponseAsync(
        TimeSpan? timeout = null,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ValidateTimeout(timeout);

        var tcs = new TaskCompletionSource<NotificationResponse<TAction>>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Completes immediately with Cancelled when the handle is already cleared or the app has stopped.
        using var subscription = Responses.Subscribe(
            onNext: response => tcs.TrySetResult(response),
            onError: ex => tcs.TrySetException(ex),
            onCompleted: () => tcs.TrySetResult(new NotificationResponse<TAction>
            {
                Outcome = NotificationOutcome.Cancelled,
                Tag = Tag
            }));

        ITimer? timer = null;
        if (timeout.HasValue)
        {
            timer = (timeProvider ?? TimeProvider.System).CreateTimer(
                static state =>
                {
                    var (completion, tag) = ((TaskCompletionSource<NotificationResponse<TAction>>, string))state!;
                    completion.TrySetResult(new NotificationResponse<TAction>
                    {
                        Outcome = NotificationOutcome.TimedOut,
                        Tag = tag
                    });
                },
                (tcs, Tag),
                timeout.Value,
                Timeout.InfiniteTimeSpan);
        }

        await using var _ = timer;
        await using var cancellationRegistration = cancellationToken.Register(
            static state => ((TaskCompletionSource<NotificationResponse<TAction>>)state!).TrySetCanceled(),
            tcs);

        return await tcs.Task.ConfigureAwait(false);
    }

    internal static void ValidateTimeout(TimeSpan? timeout)
    {
        if (timeout.HasValue && timeout.Value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be greater than zero.");
        }
    }

    private protected override Dictionary<string, object?> BuildData(NotificationOptions? options) =>
        NotificationPayloadBuilder.BuildActionableData(Tag, CorrelationId, _actions, options).Data;

    private NotificationResponse<TAction>? ToResponse(NotificationEvent e)
    {
        if (e.IsCleared)
        {
            return string.Equals(e.Tag, Tag, StringComparison.Ordinal)
                ? new NotificationResponse<TAction>
                {
                    Outcome = NotificationOutcome.Cleared,
                    Tag = Tag,
                    RespondedTarget = NotificationEvents.ResolveResponder(Targets, e.DeviceId),
                    DeviceId = e.DeviceId,
                    RawEventData = e.Data
                }
                : null;
        }

        if (string.IsNullOrEmpty(e.ActionId) || !_actionMap.TryGetValue(e.ActionId, out var action))
        {
            return null;
        }

        // "REPLY" is shared by all single-text-input notifications, so it must also match our tag.
        // Other wire IDs embed our correlation ID (nd:{correlationId}:{index}) and are unique.
        if (string.Equals(e.ActionId, NotificationPayloadBuilder.ReplyActionId, StringComparison.Ordinal) &&
            !string.Equals(e.Tag, Tag, StringComparison.Ordinal))
        {
            return null;
        }

        return new NotificationResponse<TAction>
        {
            Outcome = NotificationOutcome.ActionSelected,
            Action = action,
            ReplyText = e.ReplyText,
            Tag = Tag,
            RespondedTarget = NotificationEvents.ResolveResponder(Targets, e.DeviceId),
            DeviceId = e.DeviceId,
            RawEventData = e.Data
        };
    }
}
