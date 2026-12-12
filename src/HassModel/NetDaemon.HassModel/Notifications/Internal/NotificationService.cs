using System.Reactive;

namespace NetDaemon.HassModel.Notifications.Internal;

/// <summary>
/// A parsed <c>mobile_app_notification_action</c> or <c>mobile_app_notification_cleared</c> event.
/// </summary>
internal sealed record NotificationEvent(
    bool IsCleared,
    string? Tag,
    string? ActionId,
    string? CorrelationId,
    string? DeviceId,
    string? ReplyText,
    JsonElement Data);

/// <summary>
/// Stateless notification service: a thin layer over an <see cref="IHaContext"/>.
/// </summary>
/// <remarks>
/// The service keeps no state between calls and holds no references to the handles it returns, so any number of
/// instances can be created for the same <see cref="IHaContext"/> (the extension methods create one per call). Each
/// handle carries its own tag, correlation ID and targets, and listens to <see cref="IHaContext.Events"/> only while
/// something subscribes to it. When an app stops, its app-scoped <see cref="IHaContext.Events"/> stream completes, which
/// completes all handle streams and makes pending waits return <see cref="NotificationOutcome.Cancelled"/>.
/// </remarks>
internal sealed class NotificationService : INotificationService
{
    private const string ActionEventType = "mobile_app_notification_action";
    private const string ClearedEventType = "mobile_app_notification_cleared";

    private readonly IHaContext _haContext;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger? _logger;

    public NotificationService(
        IHaContext haContext,
        TimeProvider? timeProvider = null,
        ILogger<NotificationService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(haContext);

        _haContext = haContext;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    public NotificationTarget Target(string serviceName, string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        var normalized = serviceName.StartsWith("notify.", StringComparison.OrdinalIgnoreCase)
            ? serviceName[7..]
            : serviceName;

        return new NotificationTarget(_haContext, normalized, displayName);
    }

    public void Send(
        INotificationTarget target,
        string message,
        string? title = null,
        NotificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrEmpty(message);

        var data = NotificationPayloadBuilder.BuildSimpleData(options);
        target.DispatchNotification(message, title, data);
    }

    public void Send(
        IEnumerable<INotificationTarget> targets,
        string message,
        string? title = null,
        NotificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentException.ThrowIfNullOrEmpty(message);

        var data = NotificationPayloadBuilder.BuildSimpleData(options);
        foreach (var target in targets)
        {
            ArgumentNullException.ThrowIfNull(target);
            target.DispatchNotification(message, title, data);
        }
    }

    public INotificationHandle SendTracked(
        INotificationTarget target,
        string message,
        string? title = null,
        NotificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return SendTrackedCore([target], message, title, options);
    }

    public INotificationHandle SendTracked(
        IEnumerable<INotificationTarget> targets,
        string message,
        string? title = null,
        NotificationOptions? options = null)
    {
        var targetList = ValidateNonEmptyTargets(targets);
        return SendTrackedCore(targetList, message, title, options);
    }

    public Task<NotificationResponse<TAction>> AskAsync<TAction>(
        INotificationTarget target,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return AskAsync([target], message, actions, title, options, timeout, cancellationToken);
    }

    public async Task<NotificationResponse<TAction>> AskAsync<TAction>(
        IEnumerable<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var targetList = ValidateNonEmptyTargets(targets);
        ValidateTimeout(timeout);
        var autoClear = options?.AutoClearOnComplete ?? true;
        var isSticky = options?.Sticky ?? false;

        using var handle = CreateActionable(targetList, message, actions, options, out var data);

        // Start listening before dispatching, so a response can never arrive before we observe it.
        var responseTask = handle.WaitForResponseAsync(timeout, cancellationToken);
        Dispatch(targetList, message, title, data);

        var response = await responseTask.ConfigureAwait(false);

        if (autoClear)
        {
            switch (response.Outcome)
            {
                case NotificationOutcome.ActionSelected:
                    ClearRemainingTargets(targetList, handle.Tag, response.RespondedTarget, clearRespondedTarget: isSticky);
                    break;
                case NotificationOutcome.TimedOut:
                    Clear(targetList, handle.Tag);
                    break;
            }
        }

        return response;
    }

    public Task<bool?> AskConfirmationAsync(
        INotificationTarget target,
        string message,
        string? title = null,
        string confirmTitle = "Yes",
        string cancelTitle = "No",
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return AskConfirmationAsync([target], message, title, confirmTitle, cancelTitle, options, timeout, cancellationToken);
    }

    public async Task<bool?> AskConfirmationAsync(
        IEnumerable<INotificationTarget> targets,
        string message,
        string? title = null,
        string confirmTitle = "Yes",
        string cancelTitle = "No",
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        NotificationActionItem<bool>[] actions =
        [
            NotificationAction.Button(true, confirmTitle),
            NotificationAction.Button(false, cancelTitle)
        ];

        var response = await AskAsync(targets, message, actions, title, options, timeout, cancellationToken).ConfigureAwait(false);
        return response.Outcome == NotificationOutcome.ActionSelected ? response.Action : null;
    }

    public INotificationHandle<TAction> SendActionable<TAction>(
        INotificationTarget target,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return SendActionableCore([target], message, actions, title, options);
    }

    public INotificationHandle<TAction> SendActionable<TAction>(
        IEnumerable<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null)
    {
        var targetList = ValidateNonEmptyTargets(targets);
        return SendActionableCore(targetList, message, actions, title, options);
    }

    public void Clear(INotificationTarget target, string tag)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        target.DispatchNotification(
            NotificationPayloadBuilder.ClearNotificationMessage,
            title: null,
            data: NotificationPayloadBuilder.BuildClearData(tag));
    }

    public void Clear(IEnumerable<INotificationTarget> targets, string tag)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        var clearData = NotificationPayloadBuilder.BuildClearData(tag);
        foreach (var target in targets)
        {
            ArgumentNullException.ThrowIfNull(target);
            target.DispatchNotification(NotificationPayloadBuilder.ClearNotificationMessage, title: null, data: clearData);
        }
    }

    /// <summary>
    /// Notification events whose correlation ID matches the given handle. Subscribes to
    /// <see cref="IHaContext.Events"/> per subscriber, and completes when that stream completes (app stop).
    /// </summary>
    internal IObservable<NotificationEvent> EventsFor(NotificationHandleBase handle) =>
        Observable.Defer(() => _haContext.Events)
            .Select(TryParseEvent)
            .Where(e => e is not null && CorrelationMatches(e.CorrelationId, handle.CorrelationId))
            .Select(e => e!);

    internal void UpdateNotification(
        NotificationHandleBase handle,
        string message,
        string? title,
        NotificationOptions? options)
    {
        ArgumentException.ThrowIfNullOrEmpty(message);

        var updatedOptions = options is null
            ? new NotificationOptions { Tag = handle.Tag }
            : options with { Tag = handle.Tag };

        Dispatch(handle.Targets, message, title, handle.BuildUpdateData(updatedOptions, _logger));
    }

    /// <summary>
    /// Resolves which of the targets a responding device (<c>device_id</c> from the event) corresponds to,
    /// using the entity registrations available from <see cref="IHaContext"/>.
    /// </summary>
    internal INotificationTarget? ResolveRespondedTarget(IReadOnlyList<INotificationTarget> targets, string? deviceId)
    {
        if (targets.Count == 1)
        {
            return targets[0];
        }

        if (string.IsNullOrEmpty(deviceId))
        {
            return null;
        }

        // notify.* entities registered on the responding device.
        var entityMatch = targets.FirstOrDefault(t =>
            string.Equals(_haContext.GetEntityRegistration(t.TargetId)?.Device?.Id, deviceId, StringComparison.Ordinal));
        if (entityMatch is not null)
        {
            return entityMatch;
        }

        // Legacy notify.mobile_app_<slug> targets: look up the device name through any entity registered on it.
        // Only needed for multi-target notifications that include legacy targets, so the scan is rare.
        var device = _haContext.GetAllEntities()?
            .Select(e => e.Registration?.Device)
            .FirstOrDefault(d => string.Equals(d?.Id, deviceId, StringComparison.Ordinal));

        var deviceName = device?.NameByUser ?? device?.Name;
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return null;
        }

        var expectedTargetId = $"notify.mobile_app_{NormalizeSlug(deviceName)}";
        return targets.FirstOrDefault(t =>
            string.Equals(t.TargetId, expectedTargetId, StringComparison.OrdinalIgnoreCase));
    }

    private TrackedNotificationHandle SendTrackedCore(
        List<INotificationTarget> targets,
        string message,
        string? title,
        NotificationOptions? options)
    {
        ArgumentException.ThrowIfNullOrEmpty(message);

        var correlationId = NewCorrelationId();
        var resolvedTag = ResolveTag(options, correlationId);
        var data = NotificationPayloadBuilder.BuildTrackedData(resolvedTag, correlationId, options);

        var handle = new TrackedNotificationHandle(this, resolvedTag, correlationId, targets);
        Dispatch(targets, message, title, data);
        return handle;
    }

    private NotificationHandle<TAction> SendActionableCore<TAction>(
        List<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title,
        NotificationOptions? options)
    {
        var handle = CreateActionable(targets, message, actions, options, out var data);
        Dispatch(targets, message, title, data);
        return handle;
    }

    private NotificationHandle<TAction> CreateActionable<TAction>(
        List<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        NotificationOptions? options,
        out Dictionary<string, object?> data)
    {
        ArgumentException.ThrowIfNullOrEmpty(message);

        var correlationId = NewCorrelationId();
        var resolvedTag = ResolveTag(options, correlationId);
        var built = NotificationPayloadBuilder.BuildActionableData(resolvedTag, correlationId, actions, options, _logger);

        data = built.Data;
        return new NotificationHandle<TAction>(this, resolvedTag, correlationId, targets, actions, built, _timeProvider);
    }

    private static void Dispatch(
        IReadOnlyList<INotificationTarget> targets,
        string message,
        string? title,
        Dictionary<string, object?> data)
    {
        foreach (var target in targets)
        {
            target.DispatchNotification(message, title, data);
        }
    }

    private static string NewCorrelationId() => Guid.NewGuid().ToString("N")[..12];

    private static string ResolveTag(NotificationOptions? options, string correlationId) =>
        string.IsNullOrWhiteSpace(options?.Tag)
            ? $"nd-{correlationId}"
            : options.Tag;

    private static NotificationEvent? TryParseEvent(Event haEvent)
    {
        var isCleared = string.Equals(haEvent.EventType, ClearedEventType, StringComparison.Ordinal);
        if (!isCleared && !string.Equals(haEvent.EventType, ActionEventType, StringComparison.Ordinal))
        {
            return null;
        }

        if (haEvent.DataElement is not { ValueKind: JsonValueKind.Object } dataElement)
        {
            return null;
        }

        return new NotificationEvent(
            isCleared,
            TryGetStringProperty(dataElement, "tag"),
            isCleared ? null : TryGetStringProperty(dataElement, "action"),
            TryGetStringProperty(dataElement, NotificationPayloadBuilder.CorrelationIdField),
            TryGetStringProperty(dataElement, "device_id"),
            TryGetStringProperty(dataElement, "reply_text"),
            dataElement.Clone());
    }

    private void ClearRemainingTargets(
        IReadOnlyList<INotificationTarget> targets,
        string tag,
        INotificationTarget? respondedTarget,
        bool clearRespondedTarget)
    {
        foreach (var target in targets)
        {
            if (!clearRespondedTarget &&
                respondedTarget is not null &&
                string.Equals(target.TargetId, respondedTarget.TargetId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Clear(target, tag);
        }
    }

    private static List<INotificationTarget> ValidateNonEmptyTargets(IEnumerable<INotificationTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);

        var list = targets.ToList();
        if (list.Count == 0)
        {
            throw new ArgumentException("At least one notification target must be provided.", nameof(targets));
        }

        foreach (var target in list)
        {
            ArgumentNullException.ThrowIfNull(target);
        }

        return list;
    }

    internal static void ValidateTimeout(TimeSpan? timeout)
    {
        if (timeout.HasValue && timeout.Value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be greater than zero.");
        }
    }

    private static bool CorrelationMatches(string? eventCorrelationId, string expectedCorrelationId) =>
        string.IsNullOrEmpty(eventCorrelationId) ||
        string.Equals(eventCorrelationId, expectedCorrelationId, StringComparison.Ordinal);

    private static string? TryGetStringProperty(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        return null;
    }

    private static string NormalizeSlug(string value)
    {
        var chars = new char[value.Length];
        var length = 0;
        var previousWasUnderscore = false;

        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                chars[length++] = char.ToLowerInvariant(ch);
                previousWasUnderscore = false;
            }
            else if (!previousWasUnderscore && length > 0)
            {
                chars[length++] = '_';
                previousWasUnderscore = true;
            }
        }

        if (length > 0 && chars[length - 1] == '_')
        {
            length--;
        }

        return new string(chars, 0, length);
    }
}

/// <summary>
/// Shared tag, target, update, dismissal and lifecycle handling for tracked and actionable notification handles.
/// The handle holds all of its own state; nothing outside it references the handle.
/// </summary>
internal abstract class NotificationHandleBase : INotificationHandle
{
    // Completes when the handle is cleared or disposed; late subscribers complete immediately.
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Must stay usable after completion so late subscribers complete instead of throwing ObjectDisposedException.")]
    private readonly AsyncSubject<Unit> _closed = new();
    private int _isClosed;

    protected NotificationHandleBase(
        NotificationService service,
        string tag,
        string correlationId,
        IReadOnlyList<INotificationTarget> targets)
    {
        Service = service;
        Tag = tag;
        CorrelationId = correlationId;
        Targets = targets;
    }

    protected NotificationService Service { get; }

    public string Tag { get; }
    public string CorrelationId { get; }
    public IReadOnlyList<INotificationTarget> Targets { get; }

    /// <summary>
    /// Notification events for this handle, until it is cleared or disposed, or the app stops.
    /// </summary>
    protected IObservable<NotificationEvent> Events => Service.EventsFor(this).TakeUntil(_closed);

    public IObservable<NotificationCleared> Cleared =>
        Events
            .Where(e => e.IsCleared && string.Equals(e.Tag, Tag, StringComparison.Ordinal))
            .Select(e => new NotificationCleared
            {
                Tag = Tag,
                RespondedTarget = Service.ResolveRespondedTarget(Targets, e.DeviceId),
                DeviceId = e.DeviceId,
                RawEventData = e.Data
            });

    /// <summary>
    /// Builds the <c>data</c> payload used to re-send this notification in-place for <see cref="Update"/>.
    /// </summary>
    internal abstract Dictionary<string, object?> BuildUpdateData(NotificationOptions options, ILogger? logger);

    public void Update(string message, string? title = null, NotificationOptions? options = null)
    {
        Service.UpdateNotification(this, message, title, options);
    }

    public void Clear()
    {
        Service.Clear(Targets, Tag);
        Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isClosed, 1) != 0)
        {
            return;
        }

        _closed.OnNext(Unit.Default);
        _closed.OnCompleted();
    }
}

/// <summary>
/// Handle for a non-actionable notification sent via <c>SendTracked</c>.
/// </summary>
internal sealed class TrackedNotificationHandle(
    NotificationService service,
    string tag,
    string correlationId,
    IReadOnlyList<INotificationTarget> targets)
    : NotificationHandleBase(service, tag, correlationId, targets)
{
    internal override Dictionary<string, object?> BuildUpdateData(NotificationOptions options, ILogger? logger) =>
        NotificationPayloadBuilder.BuildTrackedData(Tag, CorrelationId, options);
}

internal sealed class NotificationHandle<TAction> : NotificationHandleBase, INotificationHandle<TAction>
{
    private readonly BuiltActionablePayload<TAction> _payload;
    private readonly TimeProvider _timeProvider;

    public NotificationHandle(
        NotificationService service,
        string tag,
        string correlationId,
        IReadOnlyList<INotificationTarget> targets,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        BuiltActionablePayload<TAction> payload,
        TimeProvider timeProvider)
        : base(service, tag, correlationId, targets)
    {
        Actions = actions;
        _payload = payload;
        _timeProvider = timeProvider;
    }

    internal IReadOnlyList<NotificationActionItem<TAction>> Actions { get; }

    public IObservable<NotificationResponse<TAction>> Responses =>
        Events
            .Select(ToResponse)
            .Where(r => r is not null)
            .Select(r => r!);

    internal override Dictionary<string, object?> BuildUpdateData(NotificationOptions options, ILogger? logger) =>
        NotificationPayloadBuilder.BuildActionableData(Tag, CorrelationId, Actions, options, logger).Data;

    public async Task<NotificationResponse<TAction>> WaitForResponseAsync(
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        NotificationService.ValidateTimeout(timeout);

        var tcs = new TaskCompletionSource<NotificationResponse<TAction>>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Completes immediately with Cancelled when the handle is already closed or the app has stopped.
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
            timer = _timeProvider.CreateTimer(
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

    private NotificationResponse<TAction>? ToResponse(NotificationEvent e)
    {
        if (e.IsCleared)
        {
            return string.Equals(e.Tag, Tag, StringComparison.Ordinal)
                ? new NotificationResponse<TAction>
                {
                    Outcome = NotificationOutcome.Cleared,
                    Tag = Tag,
                    RespondedTarget = Service.ResolveRespondedTarget(Targets, e.DeviceId),
                    DeviceId = e.DeviceId,
                    RawEventData = e.Data
                }
                : null;
        }

        if (string.IsNullOrEmpty(e.ActionId))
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

        if (!TryResolveActionKey(e.ActionId, out var actionKey))
        {
            return null;
        }

        return new NotificationResponse<TAction>
        {
            Outcome = NotificationOutcome.ActionSelected,
            Action = actionKey,
            ReplyText = e.ReplyText,
            Tag = Tag,
            RespondedTarget = Service.ResolveRespondedTarget(Targets, e.DeviceId),
            DeviceId = e.DeviceId,
            RawEventData = e.Data
        };
    }

    private bool TryResolveActionKey(string wireActionId, out TAction? actionKey)
    {
        if (_payload.ActionMap.TryGetValue(wireActionId, out actionKey))
        {
            return true;
        }

        if (_payload.HasSingleTextInput &&
            string.Equals(wireActionId, NotificationPayloadBuilder.ReplyActionId, StringComparison.Ordinal))
        {
            actionKey = _payload.SingleTextInputKey;
            return true;
        }

        actionKey = default;
        return false;
    }
}
