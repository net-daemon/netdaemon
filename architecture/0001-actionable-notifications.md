# ADR-0001: Strongly-Typed Actionable Notifications

- **Status:** Implemented
- **Date:** 2026-12-09 (Updated 2026-12-10)
- **Authors:** NetDaemon Architecture Proposal
- **Target Version:** NetDaemon V7+ (.NET 11 / C# 14)

## Context

Home Assistant's Companion App (iOS and Android) supports rich **actionable notifications**: push notifications with interactive buttons, inline text replies (`REPLY` / `behavior: "textInput"`), URI actions, camera snapshots, critical alerts, in-place updates via `tag`, dismissal detection (`mobile_app_notification_cleared`), and remote dismissal (`clear_notification`).

Meanwhile, Home Assistant is also transitioning integrations from legacy per-target services (`notify.mobile_app_*`, `notify.<group>`) toward modern **`notify.*` entities** invoked via `notify.send_message`.

Today, NetDaemon users can call generated `notify.mobile_app_*` services via `Services.Notify` or `notify.send_message` on `NotifyEntity`, but building an actionable notification requires significant untyped boilerplate (as seen in the current `hass_model_notifications` documentation):

- Action payloads must be constructed as untyped anonymous objects matching platform-specific JSON schemas.
- Users must manually subscribe to the global `mobile_app_notification_action` event stream on `IHaContext.Events` and manually parse `DataElement`.
- Users must invent unique action IDs and tags by hand to avoid collisions across apps or concurrent notifications.
- Handling timeouts, dismissed notifications (`mobile_app_notification_cleared`), multi-device broadcasts ("first responder clears all other phones"), and app shutdown cleanup must be re-implemented in every app.
- Platform differences between iOS and Android (such as `action: "REPLY"` vs `behavior: "textInput"`, `action: "URI"`, camera snapshot paths, and critical alert payloads) are error-prone and easy to get wrong.

Because actionable notifications require **zero third-party NuGet dependencies** (only `IHaContext`, `IHaRegistry`, `System.Reactive`, and .NET's `TimeProvider`), placing them directly in `NetDaemon.HassModel` under a dedicated `NetDaemon.HassModel.Notifications` namespace — unified across **both modern HA `notify.*` entities and legacy `notify.*` services** via a single `INotificationTarget` interface — gives users a clean, zero-setup, future-proof experience.

## Goals & Non-Goals

### Goals
- **Unified abstraction for `notify` entities and legacy `notify.*` services**: Support both modern `NotifyEntity` (`entities.Notify.*` via `INotifyEntityCore : IEntityCore, INotificationTarget`) and legacy `notify.mobile_app_*` services (`NotificationTargets.*`) through the exact same `INotificationTarget` API from day one.
- **Zero extra injections for `notify` entities**: Apps using Home Assistant `notify` entities only need their existing `Entities` injection (`await _entities.Notify.TomasIphone.AskAsync(...)`).
- **Zero magic strings for targets and actions**: Generate strongly-typed legacy service targets (`NotificationTargets`) via `nd-codegen`, leverage generated `NotifyEntity` via `INotifyEntityCore`, and support `enum`-typed (or strongly-typed key) actions.
- **Zero extra NuGet setup**: Ship directly in `NetDaemon.HassModel` and register automatically in `AddScopedHaContext()`, just like `ITriggerManager`.
- **100% backwards compatibility**: Existing apps, `Services.Notify.*` calls, `IHaContext` mocks, and unit tests must continue working without breaking changes.
- **Idiomatic `async/await` and reactive (`IObservable`) consumption**: Support simple request/response questions (`AskAsync`) as well as long-lived interactive handles (`SendActionable`) for Rx pipelines and in-place notification updates.
- **Automatic correlation & lifecycle management**: Automatically manage unique `tag` and action IDs, correlate action/clear events, handle timeouts, and clean up subscriptions when an app is disabled or disposed.
- **Multi-device coordination**: Send one actionable prompt to multiple targets (even mixing `notify` entities and legacy `notify.mobile_app_*` services) and automatically clear it on remaining devices once any recipient responds (or timeout expires).
- **Cross-platform ergonomics**: Abstract iOS and Android Companion App payload differences cleanly while still offering an escape hatch (`AdditionalData`) for advanced platform-specific options.
- **First-class testability**: Work seamlessly with mocked/faked `IHaContext` as well as direct `INotificationService` mocking, with `TimeProvider`-based deterministic timeouts.

### Non-Goals
- Replacing or altering existing `Services.Notify.*` generated methods (those remain untouched for backwards compatibility and raw service calls).
- Modifying `IHaContext`, `Entity`, `Entities`, or `Services` signatures.
- Generating unnecessary wrapper interfaces such as `INotificationTargets`.
- Building a custom push delivery transport outside Home Assistant.
- Persisting pending notification awaits across full NetDaemon process restarts in v1 (may be revisited in a follow-up ADR).

---

## User-Facing API Proposal

### 1. Code Generated by `nd-codegen`

#### A. Modern Home Assistant `notify.*` entities (automatic via `INotifyEntityCore`)
By adding `INotifyEntityCore : IEntityCore, INotificationTarget` to `NetDaemon.HassModel`'s `CoreInterfaces.cs`, `nd-codegen`'s existing `EntityDomainMetadata` discovery automatically generates:

```csharp
// Generated inside HomeAssistantGenerated.cs (via existing EntitiesGenerator)
public partial record NotifyEntity
    : Entity<NotifyEntity, EntityState<NotifyAttributes>, NotifyAttributes>, INotifyEntityCore
{
    public NotifyEntity(IHaContext haContext, string entityId) : base(haContext, entityId) { }
    public NotifyEntity(IEntityCore entity) : base(entity) { }
}
```

Users with HA `notify` entities immediately get `_entities.Notify.TomasIphone` implementing `INotificationTarget` — with **no extra types to inject**.

#### B. Legacy `notify.*` services (`NotificationTargets`)
For legacy services such as `notify.mobile_app_*` and notify groups (`notify.family_phones`), `nd-codegen` inspects the `notify` domain from Home Assistant's `get_services` metadata and emits a concrete `NotificationTargets` class (no extra `INotificationTargets` interface):

```csharp
// Generated inside HomeAssistantGenerated.cs
using NetDaemon.HassModel.Notifications;

public sealed partial class NotificationTargets
{
    private readonly IHaContext _haContext;

    public NotificationTargets(IHaContext haContext)
    {
        _haContext = haContext;
    }

    /// <summary>Home Assistant service: notify.mobile_app_tomas_iphone</summary>
    public NotificationTarget TomasIphone => new(_haContext, "mobile_app_tomas_iphone", "Tomas iPhone");

    /// <summary>Home Assistant service: notify.mobile_app_anna_pixel</summary>
    public NotificationTarget AnnaPixel => new(_haContext, "mobile_app_anna_pixel", "Anna Pixel");

    /// <summary>Home Assistant service: notify.family_phones</summary>
    public NotificationTarget FamilyPhones => new(_haContext, "family_phones", "Family Phones");

    /// <summary>All discovered Mobile App notification targets (notify.mobile_app_*).</summary>
    public IReadOnlyList<NotificationTarget> MobileApps => [TomasIphone, AnnaPixel];
}
```

And `GeneratedExtensions.AddHomeAssistantGenerated()` registers it with `AddTransient` (mirroring `Entities` and `Services`):

```csharp
serviceCollection.AddTransient<NotificationTargets>();
```

### 2. Host Registration (`Program.cs`)

**No extra host setup is required.** Existing NetDaemon hosts already call `.AddNetDaemonRuntime()` (which invokes `AddScopedHaContext()`) and `.AddHomeAssistantGenerated()`.

### 3. Usage in a NetDaemon App

#### Example A: Asking a strongly-typed question (`async/await` + `enum` actions + camera snapshot + multi-device)

Works identically whether targeting modern `entities.Notify.*` entities, legacy `NotificationTargets`, or a mix of both:

```csharp
using NetDaemon.AppModel;
using NetDaemon.HassModel;
using NetDaemon.HassModel.Entities;
using NetDaemon.HassModel.Notifications;

namespace Apps.Security;

public enum GarageDoorAction
{
    Close,
    Snooze15Min,
    Ignore
}

[NetDaemonApp]
public sealed class GarageDoorReminderApp
{
    private readonly Entities _entities;
    private readonly NotificationTargets _targets;
    private readonly ILogger<GarageDoorReminderApp> _logger;

    public GarageDoorReminderApp(
        Entities entities,
        NotificationTargets targets,
        IScheduler scheduler,
        ILogger<GarageDoorReminderApp> logger)
    {
        _entities = entities;
        _targets = targets;
        _logger = logger;

        entities.BinarySensor.GarageDoorContact
            .StateChanges()
            .WhenStateIsFor(s => s.IsOn(), TimeSpan.FromMinutes(15), scheduler)
            .SubscribeAsyncConcurrent(async (_, ct) => await PromptToCloseGarageAsync(ct));
    }

    private async Task PromptToCloseGarageAsync(CancellationToken ct)
    {
        var response = await new INotificationTarget[] { _targets.TomasIphone, _targets.AnnaPixel }.AskAsync(
            title: "Garage door is open",
            message: "The garage door has been open for 15 minutes.",
            actions:
            [
                NotificationAction.Button(GarageDoorAction.Close, "Close now", destructive: true),
                NotificationAction.Button(GarageDoorAction.Snooze15Min, "Remind in 15 min"),
                NotificationAction.Button(GarageDoorAction.Ignore, "Leave open"),
                NotificationAction.OpenUri("View camera", "/lovelace/cameras")
            ],
            options: new NotificationOptions
            {
                Tag = "garage_door_open",
                Camera = _entities.Camera.Garage,
                AutoClearOnComplete = true
            },
            timeout: TimeSpan.FromMinutes(10),
            cancellationToken: ct);

        switch (response)
        {
            case { Outcome: NotificationOutcome.ActionSelected, Action: GarageDoorAction.Close }:
                _logger.LogInformation("Closing garage door (confirmed by {Target})", response.RespondedTarget?.DisplayName);
                _entities.Cover.GarageDoor.CloseCover();
                break;

            case { Outcome: NotificationOutcome.ActionSelected, Action: GarageDoorAction.Snooze15Min }:
                _logger.LogInformation("Garage reminder snoozed");
                break;

            case { Outcome: NotificationOutcome.Cleared }:
                _logger.LogDebug("Garage notification dismissed by user");
                break;

            case { Outcome: NotificationOutcome.TimedOut }:
                _logger.LogWarning("No response received for open garage door");
                break;
        }
    }
}
```

#### Example B: Using HA `notify.*` entities directly (zero extra injections!)

When targeting modern Home Assistant `notify` entities, the app only injects `Entities`:

```csharp
[NetDaemonApp]
public sealed class DoorbellApp(Entities entities)
{
    public async Task NotifyAsync(CancellationToken ct)
    {
        // Simple send works with ALL HA notify.* entities (message + title)
        entities.Notify.TomasPhone.Send(
            title: "Front door",
            message: "Someone rang the doorbell.");

        // Actionable notifications use the exact same extension methods
        var response = await entities.Notify.TomasPhone.AskAsync(
            title: "Front door",
            message: "Unlock the door?",
            actions:
            [
                NotificationAction.Button(DoorAction.Unlock, "Unlock", authenticationRequired: true),
                NotificationAction.Button(DoorAction.Ignore, "Ignore")
            ],
            timeout: TimeSpan.FromMinutes(2),
            cancellationToken: ct);
    }
}
```

#### Example C: Single-device inline text reply (`REPLY` / `textInput`)

```csharp
public enum AlarmPromptAction
{
    Disarm,
    KeepArmed
}

var response = await _targets.TomasIphone.AskAsync(
    title: "Alarm entry delay",
    message: "Enter your PIN to disarm the alarm.",
    actions:
    [
        NotificationAction.TextInput(
            AlarmPromptAction.Disarm,
            title: "Disarm",
            placeholder: "4-digit PIN",
            submitButtonTitle: "Submit",
            authenticationRequired: true),
        NotificationAction.Button(AlarmPromptAction.KeepArmed, "Keep armed")
    ],
    options: new NotificationOptions
    {
        Critical = true,
        Tag = "alarm_entry_delay"
    },
    timeout: TimeSpan.FromSeconds(45),
    cancellationToken: ct);

if (response is { Outcome: NotificationOutcome.ActionSelected, Action: AlarmPromptAction.Disarm })
{
    _entities.AlarmControlPanel.Home.AlarmDisarm(code: response.ReplyText);
}
```

#### Example D: Reactive / long-lived interactive notification handle (`SendActionable`)

Both single targets and collections support `SendActionable`:

```csharp
public enum LaundryAction { Snooze, Done }

var handle = _targets.MobileApps.SendActionable(
    title: "Washing machine finished",
    message: "Clothes are ready to unload.",
    actions:
    [
        NotificationAction.Button(LaundryAction.Snooze, "Remind in 30 min"),
        NotificationAction.Button(LaundryAction.Done, "Done")
    ],
    options: new NotificationOptions
    {
        Tag = "washing_machine_done",
        Sticky = true
    });

// React to button clicks via Rx
handle.Responses.Subscribe(r =>
{
    if (r is { Outcome: NotificationOutcome.ActionSelected, Action: LaundryAction.Done })
    {
        handle.Clear();
    }
});

// Automatically clear the notification on all phones if the door sensor opens
_entities.BinarySensor.WasherDoor
    .StateChanges()
    .Where(e => e.New.IsOn())
    .Take(1)
    .Subscribe(_ => handle.Clear());
```

#### Example E: Custom user groups via `partial class NotificationTargets`

```csharp
public sealed partial class NotificationTargets
{
    public IReadOnlyList<NotificationTarget> Parents => [TomasIphone, AnnaPixel];
}
```

---

## Detailed Design

### 1. Package & Namespace Architecture

| Package | Additions | Rationale |
| --- | --- | --- |
| `NetDaemon.HassModel` | `INotifyEntityCore` in `NetDaemon.HassModel.Entities` (`CoreInterfaces.cs`), plus new sub-namespace `NetDaemon.HassModel.Notifications` containing `INotificationTarget`, `NotificationTarget`, `NotificationTargetExtensions`, `INotificationService`, `INotificationHandle<TAction>`, `NotificationAction`, `NotificationOptions`, `NotificationResponse<TAction>`, `NotificationOutcome`, and internal `NotificationService`. | Zero external NuGet dependencies; mirrors `ITriggerManager` and `IHaRegistry`; unifies modern `notify` entities and legacy `notify.*` services under one API without extra package installation or version drift. |
| `NetDaemon.HassModel.CodeGenerator` | `NotificationTargetsGenerator` + registration in `HelpersGenerator`. (`NotifyEntity` automatically picks up `INotifyEntityCore` via existing `EntityDomainMetadata`.) | Generates `NotificationTargets` from legacy `notify.*` service metadata while `EntitiesGenerator` automatically emits `NotifyEntity : ..., INotifyEntityCore`. |

### 2. Unified `INotificationTarget` Abstraction

```csharp
namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Represents any Home Assistant notification target, whether a modern notify.* entity
/// (invoked via notify.send_message) or a legacy notify.* service (e.g. notify.mobile_app_*).
/// </summary>
public interface INotificationTarget
{
    /// <summary>The Home Assistant context associated with this target.</summary>
    IHaContext HaContext { get; }

    /// <summary>Stable identifier used for target equality and responder correlation.</summary>
    string TargetId { get; }

    /// <summary>Optional human-friendly display name.</summary>
    string? DisplayName => null;

    /// <summary>Dispatches a notification payload to this target in Home Assistant.</summary>
    void DispatchNotification(string message, string? title, object? data);
}
```

#### Implementation 1: Modern HA `notify.*` entities (`INotifyEntityCore`)

```csharp
namespace NetDaemon.HassModel.Entities;

/// <summary>Core interface for notify entities</summary>
public interface INotifyEntityCore : IEntityCore, INotificationTarget
{
    string INotificationTarget.TargetId => EntityId;

    string? INotificationTarget.DisplayName => HaContext.GetState(EntityId)?.Attributes?.GetValueOrDefault("friendly_name")?.ToString();

    void INotificationTarget.DispatchNotification(string message, string? title, object? data)
    {
        // Only include optional fields when supplied so simple Send() works across
        // all Home Assistant notify.* entities regardless of integration capabilities.
        var payload = NotificationPayloadBuilder.BuildEntityServicePayload(message, title, data);
        HaContext.CallService("notify", "send_message", ServiceTarget.FromEntity(EntityId), payload);
    }
}
```

> **HA `notify.send_message` compatibility note:** In Home Assistant, all `notify.*` entities support `message` and `title`, while integration-specific `data` fields (such as Companion App `actions`, `tag`, `image`) are only accepted by integrations that support them. Omitting `data` when null/empty guarantees that `_entities.Notify.AnyEntity.Send("Hello", "Title")` works with every `notify` entity today, while automatically supporting full actionable payloads as `mobile_app` and other integrations adopt `notify` entities.

#### Implementation 2: Legacy `notify.*` services (`NotificationTarget`)

```csharp
namespace NetDaemon.HassModel.Notifications;

public sealed record NotificationTarget(
    IHaContext HaContext,
    string ServiceName,
    string? DisplayName = null) : INotificationTarget
{
    public string TargetId => $"notify.{ServiceName}";

    public bool Equals(NotificationTarget? other) =>
        other is not null &&
        string.Equals(ServiceName, other.ServiceName, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() =>
        StringComparer.OrdinalIgnoreCase.GetHashCode(ServiceName);

    public void DispatchNotification(string message, string? title, object? data)
    {
        var payload = NotificationPayloadBuilder.BuildLegacyServicePayload(message, title, data);
        HaContext.CallService("notify", ServiceName, data: payload);
    }
}
```

### 3. Fluent Extension Methods (`NotificationTargetExtensions`)

Because `Send`, `AskAsync`, `SendActionable`, and `Clear` are extension methods on `INotificationTarget` and `IEnumerable<INotificationTarget>`, they work identically on `NotifyEntity`, `NotificationTarget`, `IEnumerable<NotifyEntity>`, `IEnumerable<NotificationTarget>`, and mixed `IEnumerable<INotificationTarget>`:

```csharp
public static class NotificationTargetExtensions
{
    // Single target
    public static void Send(this INotificationTarget target, string message, string? title = null, NotificationOptions? options = null);
    public static Task<NotificationResponse<TAction>> AskAsync<TAction>(this INotificationTarget target, string message, IReadOnlyList<NotificationActionItem<TAction>> actions, string? title = null, NotificationOptions? options = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default);
    public static Task<bool?> AskConfirmationAsync(this INotificationTarget target, string message, string? title = null, string confirmTitle = "Yes", string cancelTitle = "No", NotificationOptions? options = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default);
    public static INotificationHandle<TAction> SendActionable<TAction>(this INotificationTarget target, string message, IReadOnlyList<NotificationActionItem<TAction>> actions, string? title = null, NotificationOptions? options = null);
    public static void Clear(this INotificationTarget target, string tag);

    // Multiple targets
    public static void Send(this IEnumerable<INotificationTarget> targets, string message, string? title = null, NotificationOptions? options = null);
    public static Task<NotificationResponse<TAction>> AskAsync<TAction>(this IEnumerable<INotificationTarget> targets, string message, IReadOnlyList<NotificationActionItem<TAction>> actions, string? title = null, NotificationOptions? options = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default);
    public static Task<bool?> AskConfirmationAsync(this IEnumerable<INotificationTarget> targets, string message, string? title = null, string confirmTitle = "Yes", string cancelTitle = "No", NotificationOptions? options = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default);
    public static INotificationHandle<TAction> SendActionable<TAction>(this IEnumerable<INotificationTarget> targets, string message, IReadOnlyList<NotificationActionItem<TAction>> actions, string? title = null, NotificationOptions? options = null);
    public static void Clear(this IEnumerable<INotificationTarget> targets, string tag);
}
```

#### Resolving the scoped `INotificationService` from `IHaContext`
Just as `AppScopedHaContextProvider` already exposes its app-scoped `HaRegistry` internally without adding members to public `IHaContext`:

1. `AppScopedHaContextProvider` implements an internal interface `INotificationServiceProvider` backed by a **lazy** `NotificationService` (created on first notification call, disposed automatically when the app scope disposes).
2. `NotificationTargetExtensions` resolves `INotificationService` from `target.HaContext`:
   - If `target.HaContext is INotificationServiceProvider provider` -> returns `provider.NotificationService` (fast path in production and for custom test fakes implementing it).
   - Otherwise (e.g. a user's existing `Mock<IHaContext>` or `FakeHaContext` in unit tests) -> resolves a cached `NotificationService` via `ConditionalWeakTable<IHaContext, NotificationService>` that runs directly against the mocked `IHaContext.CallService` and `IHaContext.Events`.
3. `INotificationService` is **also** registered in `AddScopedHaContext()` forwarding to `AppScopedHaContextProvider`'s instance, so apps that prefer injecting `INotificationService` directly share the exact same correlation registry and lifecycle:

```csharp
services.AddScoped<INotificationService>(sp => sp.GetRequiredService<AppScopedHaContextProvider>().NotificationService);
```

### 4. `INotificationService`, `INotificationHandle<TAction>`, and Supporting Types

Every operation on `INotificationService` provides consistent overloads for both single and multiple `INotificationTarget`s:

```csharp
public interface INotificationService
{
    NotificationTarget Target(string serviceName, string? displayName = null);

    void Send(INotificationTarget target, string message, string? title = null, NotificationOptions? options = null);
    void Send(IEnumerable<INotificationTarget> targets, string message, string? title = null, NotificationOptions? options = null);

    Task<NotificationResponse<TAction>> AskAsync<TAction>(
        INotificationTarget target,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    Task<NotificationResponse<TAction>> AskAsync<TAction>(
        IEnumerable<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    Task<bool?> AskConfirmationAsync(
        INotificationTarget target,
        string message,
        string? title = null,
        string confirmTitle = "Yes",
        string cancelTitle = "No",
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    Task<bool?> AskConfirmationAsync(
        IEnumerable<INotificationTarget> targets,
        string message,
        string? title = null,
        string confirmTitle = "Yes",
        string cancelTitle = "No",
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    INotificationHandle<TAction> SendActionable<TAction>(
        INotificationTarget target,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null);

    INotificationHandle<TAction> SendActionable<TAction>(
        IEnumerable<INotificationTarget> targets,
        string message,
        IReadOnlyList<NotificationActionItem<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null);

    void Clear(INotificationTarget target, string tag);
    void Clear(IEnumerable<INotificationTarget> targets, string tag);
}

public interface INotificationHandle<TAction> : IDisposable
{
    string Tag { get; }
    IReadOnlyList<INotificationTarget> Targets { get; }
    IObservable<NotificationResponse<TAction>> Responses { get; }

    Task<NotificationResponse<TAction>> WaitForResponseAsync(
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    void Update(string message, string? title = null, NotificationOptions? options = null);
    void Clear();
}
```

Supporting types:

```csharp
public enum NotificationOutcome
{
    ActionSelected,
    Cleared,
    TimedOut,
    Cancelled
}

public sealed record NotificationResponse<TAction>
{
    public required NotificationOutcome Outcome { get; init; }
    public TAction? Action { get; init; }
    public string? ReplyText { get; init; }
    public string Tag { get; init; } = string.Empty;
    public INotificationTarget? RespondedTarget { get; init; }
    public string? DeviceId { get; init; }
    public JsonElement? RawEventData { get; init; }
}

public abstract record NotificationActionItem;

public sealed record NotificationAction<TAction> : NotificationActionItem
{
    public required TAction Key { get; init; }
    public required string Title { get; init; }
    public bool IsTextInput { get; init; }
    public string? TextInputPlaceholder { get; init; }
    public string? TextInputButtonTitle { get; init; }
    public bool Destructive { get; init; }
    public bool AuthenticationRequired { get; init; }
    public string? Icon { get; init; }
}

public sealed record NotificationUriAction : NotificationActionItem
{
    public required string Title { get; init; }
    public required string Uri { get; init; }
    public string? Icon { get; init; }
}

public static class NotificationAction
{
    public static NotificationAction<TAction> Button<TAction>(
        TAction key,
        string title,
        bool destructive = false,
        bool authenticationRequired = false,
        string? icon = null) => ...;

    public static NotificationAction<TAction> TextInput<TAction>(
        TAction key,
        string title,
        string? placeholder = null,
        string? submitButtonTitle = null,
        bool authenticationRequired = false,
        string? icon = null) => ...;

    public static NotificationUriAction OpenUri(
        string title,
        string uri,
        string? icon = null) => ...;
}
```

### 5. Correlation, Event Routing & Cross-Platform Payload Serialization

```mermaid
sequenceDiagram
    participant App as NetDaemon App
    participant Svc as NotificationService (Scoped, Lazy)
    participant HA as Home Assistant
    participant PhoneA as Tomas iPhone
    participant PhoneB as Anna Pixel

    App->>Svc: [TomasIphone, AnnaPixel].AskAsync(actions, tag, timeout)
    Svc->>Svc: Generate correlationId & wire action IDs, create handle
    Svc->>HA: Subscribe to notification events (shared, ref-counted)
    Svc->>HA: DispatchNotification(PhoneA) -> notify.* or notify.send_message
    Svc->>HA: DispatchNotification(PhoneB) -> notify.* or notify.send_message
    HA-->>PhoneA: Push notification
    HA-->>PhoneB: Push notification
    PhoneA-->>HA: Tap "Close now"
    HA-->>Svc: Event: mobile_app_notification_action (action, tag, device_id)
    Svc->>Svc: Handle filters on correlationId & maps wire ID -> GarageDoorAction.Close
    Svc->>HA: DispatchNotification(PhoneB, "clear_notification", tag)
    Svc-->>App: NotificationResponse(ActionSelected, Close, RespondedTarget=TomasIphone)
```

#### Wire-Format Details & iOS/Android Compatibility
1. **Correlation Tag**:
   - Every actionable notification is guaranteed to have a `tag`. If `options.Tag` is omitted, the service generates `nd-{shortScopeHash}-{shortGuid}`.
   - If a new actionable notification is sent with a `tag` that an observed handle already uses, that handle's streams complete (pending waiters get `NotificationOutcome.Cancelled`), mirroring how iOS/Android replace the notification in-place.
2. **Action ID Encoding**:
   - Standard button actions are encoded as `nd:{correlationId}:{index}` on the wire, preventing collisions across apps and removing string-length/character restrictions on user action keys.
   - **Text Input actions**:
     - On Android, inline reply requires `action: "REPLY"`. On iOS, `behavior: "textInput"` works with both `"REPLY"` and custom IDs.
     - When a notification contains a single `TextInput` action, the serializer emits `action: "REPLY"` **and** `behavior: "textInput"` (along with `textInputPlaceholder` and `textInputButtonTitle`). When `mobile_app_notification_action` arrives with `action == "REPLY"`, the handle with that exact `tag` (and matching `nd_correlation_id`) maps it back to the user's typed `TAction` key + `reply_text`.
     - If a user registers more than one `TextInput` action on a single notification, the serializer falls back to unique `nd:{correlationId}:{index}` IDs with `behavior: "textInput"` and logs a warning that multiple text inputs are iOS-only.
   - **URI actions**:
     - Serialized with `action: "URI"` and `uri: action.Uri`, which works on both Android and iOS.
3. **Camera & Media Attachments**:
   - When `options.Camera` (`ICameraEntityCore` / `Entity` from `camera.*`) is supplied, the serializer populates:
     - `entity_id`: `camera.EntityId` (used by iOS Companion App for live preview).
     - `image`: `"/api/camera_proxy/{camera.EntityId}"` (used by Android and as fallback snapshot).
4. **Critical Alerts & Urgency**:
   - When `options.Critical == true`, the serializer emits cross-platform urgency fields:
     - Android: `ttl: 0`, `priority: "high"`, `channel: options.Channel ?? "alarm_stream"`
     - iOS: `push.interruption-level: "critical"`, `push.sound.critical: 1`, `push.sound.volume: options.CriticalVolume ?? 1.0`
5. **Escape Hatch (`AdditionalData`)**:
   - `NotificationOptions.AdditionalData` (`IDictionary<string, object?>?`) is merged last into the `data` dictionary so users are never blocked by newly added Companion App fields (e.g., `car_ui`, `vibrationPattern`, `ledColor`, `apns_headers`).
6. **Responder Target Resolution**:
   - `mobile_app_notification_action` includes `device_id` (and `tag`). When `IHaRegistry` is available, `NotificationService` resolves `device_id` to the matching `INotificationTarget` / device name to populate `RespondedTarget` and avoid redundantly clearing the device that already tapped the button (unless `Sticky == true`).

### 6. App Lifecycle & Zero Overhead

- **Lazy activation**: `AppScopedHaContextProvider` creates `NotificationService` lazily on first access. Apps that never use notifications allocate nothing and create zero event subscriptions.
- **No handle registry**: The service keeps no references to the handles it returns. Each handle holds its own tag, correlation ID, targets and action map, and its `Responses` stream filters one shared, ref-counted subscription to `IHaContext.Events`. Consequences:
  - A handle nobody observes is garbage collected as soon as the caller drops it; sending many actionable notifications without clearing them does not accumulate state.
  - `IHaContext.Events` is only subscribed while at least one handle stream is observed (e.g. during an `AskAsync`).
  - An observed handle keeps working even if the caller drops the handle variable: the subscription, not the handle, defines the lifetime, as with any Rx stream. Unsubscribe (or `Clear`/`Dispose` the handle) to stop.
  - Superseding by tag only affects handles that are observed at the moment the new notification is sent; `AskAsync` subscribes before it dispatches, so it never misses a fast response.
  - GC-based cleanup (finalizers or weak references to handles) was rejected: a handle that is still being observed could be collected and silently stop delivering responses.
- **Scoped cleanup (`IAsyncDisposable`)**: When an app is disabled, reloaded, or disposed:
  - All handle streams complete and the `IHaContext.Events` subscription is disposed.
  - All pending `AskAsync` tasks are completed cleanly with `NotificationOutcome.Cancelled` (or `OperationCanceledException` when triggered by the caller's `CancellationToken`).
  - If `options.ClearOnAppStop` is enabled, active notifications are cleared via `clear_notification`. This is the only per-notification state the service keeps: tag, targets and correlation ID (never the handle), removed when the handle is cleared or disposed or the tag is reused.
- Timeouts use .NET's `TimeProvider` (resolved optionally from DI, defaulting to `TimeProvider.System`), enabling deterministic, instant timeout testing with `FakeTimeProvider`.

### 7. Backwards Compatibility

1. **Existing apps updating NuGet packages without re-running `nd-codegen`**:
   - **100% compatible.** `IHaContext`, `Entity`, `IHaRegistry`, `Entities`, and `Services` are not modified.
   - Zero runtime overhead for apps that do not use notifications.
2. **Existing apps re-running `nd-codegen`**:
   - All existing `Services.Notify.*` methods remain completely untouched.
   - Existing `NotifyEntity` classes gain `INotifyEntityCore` (purely additive).
   - New core types live in the dedicated `NetDaemon.HassModel.Notifications` namespace so existing `using NetDaemon.HassModel;` files will not experience type collisions.
   - `NotificationTargets` is added as a new concrete class in `HomeAssistantGenerated.cs`.
   - As with all NetDaemon releases, `nd-codegen` and `NetDaemon.HassModel` versions must match (enforced by `DependencyValidator`).
3. **Existing user unit tests**:
   - **100% compatible.** Existing `Mock<IHaContext>` / `FakeHaContext` implementations and `new Entities(haMock)` / `new Services(haMock)` calls remain unaffected.

### 8. Code Generator (`nd-codegen`) Design

1. **`NotifyEntity` (`EntitiesGenerator` + `EntityDomainMetadata`)**:
   - No special-case codegen needed! Adding `INotifyEntityCore : IEntityCore, INotificationTarget` to `CoreInterfaces.cs` causes `EntityDomainMetadata.CoreInterfaceName` to automatically match the `notify` domain and emit `NotifyEntity : ..., INotifyEntityCore`.
2. **`NotificationTargets` (`NotificationTargetsGenerator`)**:
   - Inspects `HassServiceDomain` where `Domain == "notify"`.
   - Filters out non-target helper services (`persistent_notification`, `send_message`).
   - Distinguishes Mobile App targets (`service.StartsWith("mobile_app_", StringComparison.OrdinalIgnoreCase)`):
     - Property name strips the `mobile_app_` prefix and converts via `NamingHelper` (e.g., `mobile_app_tomas_iphone` -> `TomasIphone`), resolving naming collisions cleanly (e.g., appending `MobileApp` if a notify group shares the same name).
     - Populates `MobileApps` collection with all `mobile_app_*` targets.
   - Also generates properties for other `notify.*` services (such as notify groups like `notify.family_phones` -> `FamilyPhones`).
   - Emits `public sealed partial class NotificationTargets(IHaContext haContext)` (no `INotificationTargets` interface).
   - Registers `serviceCollection.AddTransient<NotificationTargets>();` in `HelpersGenerator.BuildAddHomeAssistantGenerated(...)`.

### 9. Testing Strategy

Apps can be tested cleanly at **either** level:

1. **Direct `INotificationService` mocking** (when injecting `INotificationService`):
   ```csharp
   var fakeNotifications = Substitute.For<INotificationService>();
   fakeNotifications
       .AskAsync<GarageDoorAction>(...)
       .Returns(new NotificationResponse<GarageDoorAction>
       {
           Outcome = NotificationOutcome.ActionSelected,
           Action = GarageDoorAction.Close
       });
   ```
2. **End-to-end against `FakeHaContext` / `Mock<IHaContext>`** (works identically for `entities.Notify.TomasPhone.AskAsync(...)` and `targets.TomasIphone.AskAsync(...)`):
   - `FakeHaContext` captures the `CallService("notify", ...)` call, extracts the generated `tag` and wire `action` ID, emits a `mobile_app_notification_action` event on `Events`, and verifies the app's resulting service calls.

Internal tests in `NetDaemon.HassModel.Tests` will verify:
- Both `INotifyEntityCore` (`notify.send_message` with and without `data`) and `NotificationTarget` (`notify.<service>`) dispatch paths.
- Wire payload serialization for iOS/Android (buttons, single/multiple text inputs, URI, camera entity, critical alerts, `AdditionalData` merge).
- Correlation across concurrent prompts, duplicate `tag` superseding, `mobile_app_notification_cleared`, timeout via `FakeTimeProvider`, multi-target `clear_notification`, mixed entity + legacy service broadcasts, and scoped app disposal cleanup.
- Handle lifetime: unobserved handles are garbage collected, `IHaContext.Events` is only subscribed while a handle is observed, observed handles keep working after the caller drops them, closed handles complete immediately, and `AskAsync` catches responses emitted during dispatch.
- `NotificationTargetsGenerator` output (prefix stripping, collision handling, `AddHomeAssistantGenerated` registration) and `NotifyEntity` implementing `INotifyEntityCore`.

---

## Alternatives Considered

### Option A: Ship as a separate `NetDaemon.Extensions.Notifications` package
- **Pros:** Keeps `NetDaemon.HassModel` strictly limited to generic HA concepts; isolates Companion App payload evolution in an opt-in package.
- **Cons:**
  - Adds a new NuGet package to version, publish, document, and wire into templates even though it has **zero** external dependencies.
  - Prevents `INotifyEntityCore` / `NotifyEntity` and `HomeAssistantGenerated.cs` from exposing fluent notification methods without forcing every user to install an extra extension package.
- **Why not chosen:** Unnecessary package friction and prevents seamless integration with `NotifyEntity`.

### Option B: Generate actionable methods directly on `Services.Notify`
- **Pros:** No new `NotificationTargets` class in `HomeAssistantGenerated.cs`.
- **Cons:**
  - Mixes raw 1:1 Home Assistant service wrappers (`Services`) with stateful event correlation.
  - Awkward API for multi-device broadcasts and cannot unify with `NotifyEntity`.
- **Why not chosen:** Breaks the clean separation of `Services` and prevents unifying legacy services with HA `notify` entities.

### Option C: Support only legacy `notify.mobile_app_*` services and defer HA `notify` entities
- **Pros:** Smaller initial scope.
- **Cons:**
  - Forces either breaking changes or a duplicate API later when Home Assistant completes its migration from `notify.*` services to `notify.*` entities.
- **Why not chosen:** Introducing the unified `INotificationTarget` interface + `INotifyEntityCore` now costs almost nothing and avoids future API fragmentation.

### Option D: Unified `INotificationTarget` (`INotifyEntityCore` + `NotificationTarget`) in `NetDaemon.HassModel.Notifications` _(Chosen)_
- **Pros:** Zero extra NuGet packages or host setup, zero extra injections when using HA `notify` entities, fluent `AskAsync`/`SendActionable`/`Send`/`Clear` across both entities and legacy services, no unnecessary `INotificationTargets` interface, and 100% backwards compatibility.
- **Cons:** Adds Companion App-specific serialization logic into `NetDaemon.HassModel`, which must stay stable across releases.

---

## Consequences

### Positive
- Eliminates ~30–50 lines of error-prone boilerplate per actionable notification flow.
- Future-proofs NetDaemon for Home Assistant's migration toward `notify.*` entities while fully supporting today's `notify.mobile_app_*` services.
- Works out of the box with zero extra NuGet packages or `Program.cs` changes.
- Prevents action ID collisions and leaked event subscriptions across apps.
- Makes multi-device actionable prompts with automatic cross-device dismissal effortless.
- Preserves 100% backwards compatibility with all existing apps, tests, and `Services.Notify.*` calls.

### Negative / Trade-offs
- `NetDaemon.HassModel` takes on responsibility for Companion App notification payload conventions; platform changes must be tracked cleanly (mitigated by `AdditionalData`).
- Pending `AskAsync` calls do not survive a full NetDaemon container/add-on restart (if a user taps a button after a restart, no handler will be waiting in memory).

---

## Decisions Made on Open Questions

1. **Default `ClearOnAppStop` behavior:** Defaults to `false` so quick app reloads do not unexpectedly clear unread notifications; apps can opt in via `ClearOnAppStop = true`.
2. **Built-in `YesNo` convenience overload:** Included as `AskConfirmationAsync(...) -> Task<bool?>` on both `INotificationService` and `NotificationTargetExtensions` (single and multi-target), returning `true` for confirm, `false` for cancel, and `null` for cleared/timed-out/cancelled.
3. **Empty `NotificationTargets` generation:** Always generated (with `MobileApps => []` when no legacy `notify.*` services exist) so `AddHomeAssistantGenerated()` stays predictable.
4. **Handling responses after NetDaemon restart:** Deferred to a future follow-up ADR (`OnAction(string actionId)` stateless registration).
