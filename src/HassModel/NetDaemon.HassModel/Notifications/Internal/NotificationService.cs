using System.Collections.Concurrent;

namespace NetDaemon.HassModel.Notifications.Internal;

internal sealed class NotificationService : INotificationService, IAsyncDisposable, IDisposable
{
    private const string ActionEventType = "mobile_app_notification_action";
    private const string ClearedEventType = "mobile_app_notification_cleared";

    private readonly IHaContext _haContext;
    private readonly IHaRegistry? _haRegistry;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger? _logger;
    private readonly string _scopePrefix = Guid.NewGuid().ToString("N")[..6];

    private readonly Lock _subscriptionLock = new();
    private IDisposable? _eventSubscription;
    private bool _disposed;

    private readonly ConcurrentDictionary<string, IPendingNotification> _pendingByTag = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IPendingNotification> _pendingByWireActionId = new(StringComparer.Ordinal);

    public NotificationService(
        IHaContext haContext,
        IHaRegistry? haRegistry = null,
        TimeProvider? timeProvider = null,
        ILogger<NotificationService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(haContext);

        _haContext = haContext;
        _haRegistry = haRegistry;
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
        var autoClear = options?.AutoClearOnComplete ?? true;
        var isSticky = options?.Sticky ?? false;

        using var handle = SendActionableCore(targetList, message, actions, title, options);
        var response = await handle.WaitForResponseAsync(timeout, cancellationToken).ConfigureAwait(false);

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

    private NotificationHandle<TAction> SendActionableCore<TAction>(
        List<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title,
        NotificationOptions? options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(message);

        var correlationId = Guid.NewGuid().ToString("N")[..8];
        var resolvedTag = string.IsNullOrWhiteSpace(options?.Tag)
            ? $"nd-{_scopePrefix}-{correlationId}"
            : options.Tag;

        var built = NotificationPayloadBuilder.BuildActionableData(resolvedTag, correlationId, actions, options, _logger);

        EnsureSubscribed();

        var handle = new NotificationHandle<TAction>(
            this,
            resolvedTag,
            correlationId,
            targets,
            actions,
            built,
            options?.ClearOnAppStop ?? false,
            _timeProvider);

        RegisterPending(handle);

        foreach (var target in targets)
        {
            target.DispatchNotification(message, title, built.Data);
        }

        return handle;
    }

    private void EnsureSubscribed()
    {
        if (Volatile.Read(ref _eventSubscription) is not null)
        {
            return;
        }

        lock (_subscriptionLock)
        {
            if (Volatile.Read(ref _eventSubscription) is not null || _disposed)
            {
                return;
            }

            Volatile.Write(
                ref _eventSubscription,
                _haContext.Events
                    .Where(e => string.Equals(e.EventType, ActionEventType, StringComparison.Ordinal) ||
                                string.Equals(e.EventType, ClearedEventType, StringComparison.Ordinal))
                    .Subscribe(OnNotificationEvent));
        }
    }

    private void RegisterPending(IPendingNotification pending)
    {
        if (_pendingByTag.TryGetValue(pending.Tag, out var existing) && !ReferenceEquals(existing, pending))
        {
            UnregisterPending(existing);
            existing.CancelFromSuperseded();
        }

        _pendingByTag[pending.Tag] = pending;

        foreach (var wireId in pending.UniqueWireActionIds)
        {
            _pendingByWireActionId[wireId] = pending;
        }
    }

    internal void UnregisterPending(IPendingNotification pending)
    {
        _pendingByTag.TryRemove(new KeyValuePair<string, IPendingNotification>(pending.Tag, pending));

        foreach (var wireId in pending.UniqueWireActionIds)
        {
            _pendingByWireActionId.TryRemove(new KeyValuePair<string, IPendingNotification>(wireId, pending));
        }
    }

    internal void UpdateNotification<TAction>(
        NotificationHandle<TAction> handle,
        string message,
        string? title,
        NotificationOptions? options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(message);

        var updatedOptions = options is null
            ? new NotificationOptions { Tag = handle.Tag }
            : options with { Tag = handle.Tag };

        var built = NotificationPayloadBuilder.BuildActionableData(
            handle.Tag,
            handle.CorrelationId,
            handle.Actions,
            updatedOptions,
            _logger);

        foreach (var target in handle.Targets)
        {
            target.DispatchNotification(message, title, built.Data);
        }
    }

    private void OnNotificationEvent(Event haEvent)
    {
        if (haEvent.DataElement is not { ValueKind: JsonValueKind.Object } dataElement)
        {
            return;
        }

        var tag = TryGetStringProperty(dataElement, "tag");
        var deviceId = TryGetStringProperty(dataElement, "device_id");
        var eventCorrelationId = TryGetStringProperty(dataElement, NotificationPayloadBuilder.CorrelationIdField);

        if (string.Equals(haEvent.EventType, ClearedEventType, StringComparison.Ordinal))
        {
            if (!string.IsNullOrEmpty(tag) &&
                _pendingByTag.TryGetValue(tag, out var clearedPending) &&
                CorrelationMatches(eventCorrelationId, clearedPending.CorrelationId))
            {
                var respondedTarget = ResolveRespondedTarget(clearedPending.Targets, deviceId);
                clearedPending.HandleCleared(respondedTarget, deviceId, dataElement);
            }

            return;
        }

        var actionId = TryGetStringProperty(dataElement, "action");
        if (string.IsNullOrEmpty(actionId))
        {
            return;
        }

        IPendingNotification? pending = null;
        if (!string.IsNullOrEmpty(tag))
        {
            _pendingByTag.TryGetValue(tag, out pending);
        }

        if (pending is null && !string.Equals(actionId, NotificationPayloadBuilder.ReplyActionId, StringComparison.Ordinal))
        {
            _pendingByWireActionId.TryGetValue(actionId, out pending);
        }

        if (pending is null || !CorrelationMatches(eventCorrelationId, pending.CorrelationId))
        {
            return;
        }

        var replyText = TryGetStringProperty(dataElement, "reply_text");
        var target = ResolveRespondedTarget(pending.Targets, deviceId);
        pending.HandleAction(actionId, replyText, target, deviceId, dataElement);
    }

    private INotificationTarget? ResolveRespondedTarget(IReadOnlyList<INotificationTarget> targets, string? deviceId)
    {
        if (targets.Count == 1)
        {
            return targets[0];
        }

        if (string.IsNullOrEmpty(deviceId) || _haRegistry is null)
        {
            return null;
        }

        var device = _haRegistry.GetDevice(deviceId);
        if (device is null)
        {
            return null;
        }

        // First match notify.* entities directly linked to this device.
        foreach (var entity in device.Entities)
        {
            var entityMatch = targets.FirstOrDefault(t =>
                string.Equals(t.TargetId, entity.EntityId, StringComparison.OrdinalIgnoreCase));
            if (entityMatch is not null)
            {
                return entityMatch;
            }
        }

        // Fallback: match legacy notify.mobile_app_<slug> targets by normalized device name.
        var deviceName = device.NameByUser ?? device.Name;
        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            var slug = NormalizeSlug(deviceName);
            var expectedTargetId = $"notify.mobile_app_{slug}";
            var slugMatch = targets.FirstOrDefault(t =>
                string.Equals(t.TargetId, expectedTargetId, StringComparison.OrdinalIgnoreCase));
            if (slugMatch is not null)
            {
                return slugMatch;
            }
        }

        return null;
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

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        lock (_subscriptionLock)
        {
            _eventSubscription?.Dispose();
            _eventSubscription = null;
        }

        var active = _pendingByTag.Values.ToArray();
        _pendingByTag.Clear();
        _pendingByWireActionId.Clear();

        foreach (var pending in active)
        {
            if (pending.ClearOnAppStop)
            {
                try
                {
                    Clear(pending.Targets, pending.Tag);
                }
                catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
                {
                    _logger?.LogDebug(ex, "Skipped clearing notification '{Tag}' during app shutdown because context is no longer active.", pending.Tag);
                }
            }

            pending.CancelFromAppStop();
        }
    }
}

internal interface IPendingNotification
{
    string Tag { get; }
    string CorrelationId { get; }
    bool ClearOnAppStop { get; }
    IReadOnlyList<INotificationTarget> Targets { get; }
    IEnumerable<string> UniqueWireActionIds { get; }

    void HandleAction(string wireActionId, string? replyText, INotificationTarget? respondedTarget, string? deviceId, JsonElement rawEventData);
    void HandleCleared(INotificationTarget? respondedTarget, string? deviceId, JsonElement rawEventData);
    void CancelFromSuperseded();
    void CancelFromAppStop();
}

internal sealed class NotificationHandle<TAction> : INotificationHandle<TAction>, IPendingNotification
{
    private readonly NotificationService _service;
    private readonly BuiltActionablePayload<TAction> _payload;
    private readonly TimeProvider _timeProvider;
    private readonly Subject<NotificationResponse<TAction>> _responses = new();
    private readonly Lock _stateLock = new();
    private bool _completed;

    public NotificationHandle(
        NotificationService service,
        string tag,
        string correlationId,
        IReadOnlyList<INotificationTarget> targets,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        BuiltActionablePayload<TAction> payload,
        bool clearOnAppStop,
        TimeProvider timeProvider)
    {
        _service = service;
        Tag = tag;
        CorrelationId = correlationId;
        Targets = targets;
        Actions = actions;
        _payload = payload;
        ClearOnAppStop = clearOnAppStop;
        _timeProvider = timeProvider;
    }

    public string Tag { get; }
    public string CorrelationId { get; }
    internal IReadOnlyList<NotificationActionItem<TAction>> Actions { get; }
    public bool ClearOnAppStop { get; }
    public IReadOnlyList<INotificationTarget> Targets { get; }
    public IObservable<NotificationResponse<TAction>> Responses => _responses.AsObservable();

    public IEnumerable<string> UniqueWireActionIds =>
        _payload.ActionMap.Keys.Where(k => !string.Equals(k, NotificationPayloadBuilder.ReplyActionId, StringComparison.Ordinal));

    public async Task<NotificationResponse<TAction>> WaitForResponseAsync(
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (timeout.HasValue && timeout.Value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be greater than zero.");
        }

        if (_completed)
        {
            return new NotificationResponse<TAction>
            {
                Outcome = NotificationOutcome.Cancelled,
                Tag = Tag
            };
        }

        var tcs = new TaskCompletionSource<NotificationResponse<TAction>>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var subscription = _responses.Subscribe(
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

    public void Update(string message, string? title = null, NotificationOptions? options = null)
    {
        _service.UpdateNotification(this, message, title, options);
    }

    public void Clear()
    {
        _service.Clear(Targets, Tag);
        Dispose();
    }

    public void HandleAction(
        string wireActionId,
        string? replyText,
        INotificationTarget? respondedTarget,
        string? deviceId,
        JsonElement rawEventData)
    {
        if (!TryResolveActionKey(wireActionId, out var actionKey))
        {
            return;
        }

        Emit(new NotificationResponse<TAction>
        {
            Outcome = NotificationOutcome.ActionSelected,
            Action = actionKey,
            ReplyText = replyText,
            Tag = Tag,
            RespondedTarget = respondedTarget,
            DeviceId = deviceId,
            RawEventData = rawEventData.Clone()
        });
    }

    public void HandleCleared(INotificationTarget? respondedTarget, string? deviceId, JsonElement rawEventData)
    {
        Emit(new NotificationResponse<TAction>
        {
            Outcome = NotificationOutcome.Cleared,
            Tag = Tag,
            RespondedTarget = respondedTarget,
            DeviceId = deviceId,
            RawEventData = rawEventData.Clone()
        });
    }

    public void CancelFromSuperseded() => CompleteAndDispose();

    public void CancelFromAppStop() => CompleteAndDispose();

    public void Dispose()
    {
        _service.UnregisterPending(this);
        CompleteAndDispose();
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

    private void Emit(NotificationResponse<TAction> response)
    {
        lock (_stateLock)
        {
            if (_completed)
            {
                return;
            }

            _responses.OnNext(response);
        }
    }

    private void CompleteAndDispose()
    {
        lock (_stateLock)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            _responses.OnCompleted();
            _responses.Dispose();
        }
    }
}
