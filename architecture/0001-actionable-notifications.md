# ADR-0001: Strongly-Typed Actionable Notifications

- **Status:** Implemented
- **Date:** 2026-12-09 (Updated 2026-12-13: Companion App targets as their own type, extension methods only, no `INotificationService`)
- **Authors:** NetDaemon Architecture Proposal
- **Target Version:** NetDaemon V7+ (.NET 11 / C# 14)

## Context

Home Assistant's Companion App (iOS and Android) supports rich **actionable notifications**: push notifications with interactive buttons, inline text replies (`REPLY` / `behavior: "textInput"`), URI actions, camera snapshots, critical alerts, replacing a notification via `tag`, dismissal detection (`mobile_app_notification_cleared`), and remote dismissal (`clear_notification`).

Meanwhile, Home Assistant is also transitioning integrations from legacy per-target services (`notify.mobile_app_*`, `notify.<group>`) toward modern **`notify.*` entities** invoked via `notify.send_message`. `notify.send_message` only accepts `message` and `title`; the Companion App features above still require the legacy `notify.mobile_app_*` services with a `data` payload.

Today, NetDaemon users can call generated `notify.mobile_app_*` services via `Services.Notify` or `notify.send_message` on `NotifyEntity`, but building an actionable notification requires significant untyped boilerplate (as seen in the current `hass_model_notifications` documentation):

- Action payloads must be constructed as untyped anonymous objects matching platform-specific JSON schemas.
- Users must manually subscribe to the global `mobile_app_notification_action` event stream on `IHaContext.Events` and manually parse `DataElement`.
- Users must invent unique action IDs and tags by hand to avoid collisions across apps or concurrent notifications.
- Handling timeouts, dismissed notifications (`mobile_app_notification_cleared`), and multi-device broadcasts ("first responder clears all other phones") must be re-implemented in every app.
- Platform differences between iOS and Android (such as `action: "REPLY"` vs `behavior: "textInput"`, `action: "URI"`, camera snapshot paths, and critical alert payloads) are error-prone and easy to get wrong.

Because actionable notifications require **zero third-party NuGet dependencies** (only `IHaContext`, `System.Reactive`, and .NET's `TimeProvider`), placing them directly in `NetDaemon.HassModel` under a dedicated `NetDaemon.HassModel.Notifications` namespace gives users a clean, zero-setup experience.

## Goals & Non-Goals

### Goals
- **One API for all notify targets, with capabilities in the type system**: plain messages work on every target (`notify.*` entities via `INotifyEntityCore`, any legacy `notify.*` service); options, tags, actions, replacing and clearing are only available on Companion App targets (`MobileAppTarget`), so a call Home Assistant would reject does not compile.
- **Zero extra injections for `notify` entities**: Apps sending plain messages to Home Assistant `notify` entities only need their existing `Entities` injection (`_entities.Notify.TomasPhone.Send(...)`).
- **Zero magic strings for targets and actions**: Generate strongly-typed targets (`NotificationTargets`) via `nd-codegen`, leverage generated `NotifyEntity` via `INotifyEntityCore`, and support `enum`-typed (or strongly-typed key) actions.
- **Zero extra NuGet or host setup**: Ship directly in `NetDaemon.HassModel`; the API consists of extension methods, so nothing needs to be registered.
- **100% backwards compatibility**: Existing apps, `Services.Notify.*` calls, `IHaContext` mocks, and unit tests must continue working without breaking changes.
- **Idiomatic `async/await` and reactive (`IObservable`) consumption**: Support simple request/response questions (`AskAsync`) as well as long-lived interactive handles (`SendActionable`) for Rx pipelines and replacing notifications.
- **Clearable notifications without bookkeeping**: Sending to a Companion App returns a handle to replace or clear the notification later, or to detect when the user dismissed it, without inventing and tracking tags by hand.
- **Automatic correlation**: Automatically manage unique `tag` and action IDs, correlate action/clear events, and handle timeouts, without keeping state between calls.
- **Multi-device coordination**: Send one actionable prompt to multiple Companion Apps and automatically clear it on the remaining devices once any recipient responds (or the timeout expires).
- **Cross-platform ergonomics**: Abstract iOS and Android Companion App payload differences cleanly while still offering an escape hatch (`AdditionalData`) for advanced platform-specific options.
- **First-class testability**: Work with a mocked/faked `IHaContext`, with deterministic timeouts through an optional `TimeProvider` parameter.

### Non-Goals
- Replacing or altering existing `Services.Notify.*` generated methods (those remain untouched for backwards compatibility and raw service calls).
- Modifying `IHaContext`, `Entity`, `Entities`, or `Services` signatures.
- Generating unnecessary wrapper interfaces such as `INotificationTargets`.
- Building a custom push delivery transport outside Home Assistant.
- Persisting pending notification awaits across full NetDaemon process restarts in v1 (may be revisited in a follow-up ADR).

---

## User-Facing API Proposal

### 1. Code Generated by `nd-codegen`

#### A. Home Assistant `notify.*` entities (automatic via `INotifyEntityCore`)
By adding the marker interface `INotifyEntityCore : IEntityCore {}` to `NetDaemon.HassModel`'s `CoreInterfaces.cs`, `nd-codegen`'s existing `EntityDomainMetadata` discovery picks up the `notify` domain. `EntitiesGenerator` additionally makes the `notify` entity type an `INotificationTarget`:

```csharp
// Generated inside HomeAssistantGenerated.cs (via existing EntitiesGenerator)
public partial record NotifyEntity
    : Entity<NotifyEntity, EntityState<NotifyAttributes>, NotifyAttributes>, INotifyEntityCore, INotificationTarget
{
    public NotifyEntity(IHaContext haContext, string entityId) : base(haContext, entityId) { }
    public NotifyEntity(IEntityCore entity) : base(entity) { }

    void INotificationTarget.DispatchNotification(string message, string? title) =>
        NotificationTargetExtensions.AsNotificationTarget(this).DispatchNotification(message, title);
}
```

Like the other core interfaces, `INotifyEntityCore` stays a pure marker. The generated `NotifyEntity` is an `INotificationTarget`, so users with HA `notify` entities immediately get `_entities.Notify.TomasPhone.Send(...)` and can mix entities with other targets — with **no extra types to inject**.

#### B. Legacy `notify.*` services (`NotificationTargets`)
For legacy services such as `notify.mobile_app_*` and notify groups (`notify.family_phones`), `nd-codegen` inspects the `notify` domain from Home Assistant's `get_services` metadata and emits a concrete `NotificationTargets` class (no extra `INotificationTargets` interface). Companion App services become `MobileAppTarget`, all others `NotificationTarget`:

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
    public MobileAppTarget TomasIphone => new(_haContext, "mobile_app_tomas_iphone", "Tomas Iphone");

    /// <summary>Home Assistant service: notify.mobile_app_anna_pixel</summary>
    public MobileAppTarget AnnaPixel => new(_haContext, "mobile_app_anna_pixel", "Anna Pixel");

    /// <summary>Home Assistant service: notify.family_phones</summary>
    public NotificationTarget FamilyPhones => new(_haContext, "family_phones", "Family Phones");

    /// <summary>All discovered Mobile App notification targets (notify.mobile_app_*).</summary>
    public IReadOnlyList<MobileAppTarget> MobileApps => [AnnaPixel, TomasIphone];
}
```

And `GeneratedExtensions.AddHomeAssistantGenerated()` registers it with `AddTransient` (mirroring `Entities` and `Services`):

```csharp
serviceCollection.AddTransient<NotificationTargets>();
```

### 2. Host Registration (`Program.cs`)

**No extra host setup is required.** The API consists of extension methods on the targets; `NotificationTargets` is registered by the existing `.AddHomeAssistantGenerated()`.

### 3. Usage in a NetDaemon App

#### Example A: Asking a strongly-typed question (`async/await` + `enum` actions + camera snapshot + multi-device)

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
        var response = await new[] { _targets.TomasIphone, _targets.AnnaPixel }.AskAsync(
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
                Camera = _entities.Camera.Garage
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

#### Example B: Plain messages to any target (zero extra injections for `notify` entities)

```csharp
[NetDaemonApp]
public sealed class DoorbellApp(Entities entities, NotificationTargets targets)
{
    public void Notify()
    {
        // Works with every HA notify entity and every legacy notify service: message + title only
        entities.Notify.KitchenDisplay.Send("Someone rang the doorbell.", "Front door");
        targets.FamilyPhones.Send("Someone rang the doorbell.");

        // Mixed lists of plain targets work too
        new INotificationTarget[] { entities.Notify.KitchenDisplay, targets.FamilyPhones }.Send("Doorbell");

        // Options, tags, actions and clearing are Companion App features: this does not compile
        // entities.Notify.KitchenDisplay.AskAsync(...);
    }
}
```

#### Example C: Single-device inline text reply (`textInput`)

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

#### Example E: Updating and clearing a notification without actions

`Send` on a `MobileAppTarget` (or a list of them) always tags the notification (`options.Tag`, or a generated `nd-…` tag) and returns a `NotificationHandle`:

```csharp
var handle = _targets.TomasIphone.Send(
    title: "Heads up",
    message: "The garage door is still open",
    options: new NotificationOptions { Tag = "garage_door_open", Channel = "garage" });

// Detect the user swiping the notification away (Android)
handle.Cleared.Subscribe(c => _logger.LogDebug("Garage notification dismissed on {Target}", c.RespondedTarget?.DisplayName));

// Later: replace it (the channel is kept), or remove it
handle.Replace("The garage door is closed");
handle.Clear();
```

A fixed `Tag` remains the right choice when a notification must also be cleared after an app restart (the handle only lives in memory): `_targets.TomasIphone.Clear("garage_door_open")` works without a handle.

#### Example F: Custom user groups via `partial class NotificationTargets`

```csharp
public sealed partial class NotificationTargets
{
    public IReadOnlyList<MobileAppTarget> Parents => [TomasIphone, AnnaPixel];
}
```

---

## Detailed Design

### 1. Package & Namespace Architecture

| Package | Additions | Rationale |
| --- | --- | --- |
| `NetDaemon.HassModel` | `INotifyEntityCore` in `NetDaemon.HassModel.Entities` (`CoreInterfaces.cs`), plus new sub-namespace `NetDaemon.HassModel.Notifications` containing `INotificationTarget`, `NotificationTarget`, `MobileAppTarget`, `NotificationTargetExtensions`, `NotificationHandle`, `NotificationHandle<TAction>`, `NotificationAction`, `NotificationOptions`, `NotificationResponse<TAction>`, `NotificationCleared`, `NotificationOutcome`, and internal `NotificationPayloadBuilder` and `NotificationEvents`. | Zero external NuGet dependencies; unifies `notify` entities and legacy `notify.*` services under one API without extra package installation or version drift. |
| `NetDaemon.HassModel.CodeGenerator` | `NotificationTargetsGenerator` + registration in `HelpersGenerator`; `EntitiesGenerator` adds `INotificationTarget` to the `notify` entity type. (`NotifyEntity` picks up `INotifyEntityCore` via existing `EntityDomainMetadata`.) | Generates `NotificationTargets` from legacy `notify.*` service metadata while `EntitiesGenerator` emits `NotifyEntity : ..., INotifyEntityCore, INotificationTarget`. |

The code is split by responsibility:

| Layer | Types | Responsibility |
| --- | --- | --- |
| Targets (public) | `INotificationTarget`, `NotificationTarget`, `MobileAppTarget`, `INotifyEntityCore` | What a target is and how to call Home Assistant for it. No send/ask/clear logic. |
| API (public, static) | `NotificationTargetExtensions` | Every user-facing operation, for a single target and for a list. Single-target overloads delegate to the list overloads, which hold the implementation. |
| Handles (public classes, internal constructors) | `NotificationHandle`, `NotificationHandle<TAction>` | The state of one sent notification (targets, tag, correlation ID, options, actions) and its event streams, `Replace`, `Clear` and `WaitForResponseAsync`. |
| Internal helpers (static) | `NotificationPayloadBuilder`, `NotificationEvents` | Building service payloads and Companion App `data`; parsing and filtering notification events and resolving the responding target. |
| Data (public records) | `NotificationOptions`, `NotificationAction*`, `NotificationResponse<TAction>`, `NotificationCleared`, `NotificationOutcome` | Plain data, no behaviour. |

There is no service object: nothing is registered in DI and nothing is stored between calls.

### 2. Targets

```csharp
namespace NetDaemon.HassModel.Notifications;

/// <summary>Any notify target that can show a plain message; the common type for mixed lists and "any target" parameters.</summary>
public interface INotificationTarget
{
    /// <summary>Sends a plain notification (message and title only).</summary>
    void DispatchNotification(string message, string? title);
}

/// <summary>A legacy notify.* service that is not a Companion App (notify group, Telegram, SMTP, …).</summary>
public sealed record NotificationTarget(IHaContext HaContext, string ServiceName, string? DisplayName = null) : INotificationTarget;

/// <summary>A Companion App notify service (notify.mobile_app_*): supports data, tags, actions and clearing.</summary>
public sealed record MobileAppTarget(IHaContext HaContext, string ServiceName, string? DisplayName = null) : INotificationTarget
{
    internal void DispatchNotification(string message, string? title, IReadOnlyDictionary<string, object?>? data);
}
```

Both records compare `ServiceName` case-insensitively. A notify group that only forwards to Companion Apps also accepts the Companion App payload and can be wrapped in a `MobileAppTarget` by hand; the responding device is then not resolved to a target.

`INotificationTarget` has only the one member the extension methods need. Target identity, display names and the `IHaContext` live on the concrete records, where `NotificationHandle` and responder resolution use them.

`notify` entities keep `INotifyEntityCore` as a pure marker interface, consistent with every other core interface: it does not derive from `INotificationTarget` and has no members of its own. The generated `NotifyEntity` implements `INotificationTarget` itself (see section 1.A). Code that only knows `INotifyEntityCore`, such as a 3rd party library, uses `AsNotificationTarget()`, which wraps the entity in an internal adapter that sends with `notify.send_message` (message and title only). The generated `DispatchNotification` delegates to that same adapter, so the payload logic lives in one place:

```csharp
namespace NetDaemon.HassModel.Entities;

public interface INotifyEntityCore : IEntityCore {}
```

### 3. Extension Methods (`NotificationTargetExtensions`)

```csharp
public static class NotificationTargetExtensions
{
    // Any target: plain message, never any data
    public static void Send(this INotificationTarget target, string message, string? title = null);
    public static void Send(this IEnumerable<INotificationTarget> targets, string message, string? title = null);

    // notify.* entities known only as INotifyEntityCore (the generated NotifyEntity already is an INotificationTarget)
    public static INotificationTarget AsNotificationTarget(this INotifyEntityCore entity);

    // Companion Apps: always tagged, returns a handle
    public static NotificationHandle Send(this MobileAppTarget target, string message, string? title = null, NotificationOptions? options = null);
    public static NotificationHandle Send(this IEnumerable<MobileAppTarget> targets, string message, string? title = null, NotificationOptions? options = null);

    public static NotificationHandle<TAction> SendActionable<TAction>(this MobileAppTarget target, string message, IReadOnlyList<NotificationAction<TAction>> actions, string? title = null, NotificationOptions? options = null);
    public static NotificationHandle<TAction> SendActionable<TAction>(this IEnumerable<MobileAppTarget> targets, /* same */);

    public static Task<NotificationResponse<TAction>> AskAsync<TAction>(
        this MobileAppTarget target,
        string message,
        IReadOnlyList<NotificationAction<TAction>> actions,
        string? title = null,
        NotificationOptions? options = null,
        TimeSpan? timeout = null,
        bool autoClear = true,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default);
    public static Task<NotificationResponse<TAction>> AskAsync<TAction>(this IEnumerable<MobileAppTarget> targets, /* same */);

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
        CancellationToken cancellationToken = default);
    public static Task<bool?> AskConfirmationAsync(this IEnumerable<MobileAppTarget> targets, /* same */);

    public static void Clear(this MobileAppTarget target, string tag);
    public static void Clear(this IEnumerable<MobileAppTarget> targets, string tag);
}
```

C# overload resolution prefers the more specific receiver, so `phone.Send(...)` on a `MobileAppTarget` (or `IEnumerable<MobileAppTarget>`) binds to the overload that returns a handle, and `Send` on any other target (or a mixed `IEnumerable<INotificationTarget>`) binds to the plain overload. Using options, actions or `Clear` on a target that is not a `MobileAppTarget` is a compile error.

All targets of one call should belong to the same app: the first target's `IHaContext` is used to listen for events. `Send` and `Clear` on an empty list do nothing; the other list overloads throw `ArgumentException`.

`AskAsync` creates the handle, starts waiting **before** sending (so a fast response is never missed), sends, and waits for the first response, timeout, app stop, or cancellation. With `autoClear` (the default) it then clears the notification from the other targets after a response (and also from the responding target when `Sticky` is set), or from all targets after a timeout. Cancelling through the `CancellationToken` throws `OperationCanceledException` and clears nothing.

### 4. Handles and Supporting Types

```csharp
public class NotificationHandle
{
    public string Tag { get; }
    public IReadOnlyList<MobileAppTarget> Targets { get; }
    public IObservable<NotificationCleared> Cleared { get; }

    /// <summary>Sends again with the same tag, which replaces the notification. Without options, the options of the previous send are kept.</summary>
    public void Replace(string message, string? title = null, NotificationOptions? options = null);

    /// <summary>Sends clear_notification to all targets and completes the handle's streams.</summary>
    public void Clear();
}

public sealed class NotificationHandle<TAction> : NotificationHandle
{
    public IObservable<NotificationResponse<TAction>> Responses { get; }

    public Task<NotificationResponse<TAction>> WaitForResponseAsync(
        TimeSpan? timeout = null,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default);
}
```

Supporting types:

```csharp
public enum NotificationOutcome
{
    ActionSelected,
    Cleared,
    TimedOut,
    Cancelled   // the handle was cleared or the app stopped
}

public sealed record NotificationResponse<TAction>
{
    public required NotificationOutcome Outcome { get; init; }
    public TAction? Action { get; init; }
    public string? ReplyText { get; init; }
    public string Tag { get; init; } = string.Empty;
    public MobileAppTarget? RespondedTarget { get; init; }
    public string? DeviceId { get; init; }
    public JsonElement? RawEventData { get; init; }
}

public sealed record NotificationCleared
{
    public string Tag { get; init; } = string.Empty;
    public MobileAppTarget? RespondedTarget { get; init; }
    public string? DeviceId { get; init; }
    public JsonElement? RawEventData { get; init; }
}

// One entry in the Companion App `actions` list. As in Home Assistant, buttons, text inputs and URIs are all actions.
public abstract record NotificationAction<TAction>
{
    public required string Title { get; init; }
    public string? Icon { get; init; }
}

public sealed record NotificationButtonAction<TAction> : NotificationAction<TAction>
{
    public required TAction Key { get; init; }
    public bool Destructive { get; init; }
    public bool AuthenticationRequired { get; init; }
}

public sealed record NotificationTextInputAction<TAction> : NotificationAction<TAction>   // behavior: textInput
{
    public required TAction Key { get; init; }
    public string? TextInputPlaceholder { get; init; }
    public string? TextInputButtonTitle { get; init; }
    public bool Destructive { get; init; }
    public bool AuthenticationRequired { get; init; }
}

public sealed record NotificationUriAction<TAction> : NotificationAction<TAction>         // action: URI
{
    public required string Uri { get; init; }
}

public static class NotificationAction
{
    public static NotificationButtonAction<TAction> Button<TAction>(TAction key, string title, bool destructive = false, bool authenticationRequired = false, string? icon = null);
    public static NotificationTextInputAction<TAction> TextInput<TAction>(TAction key, string title, string? placeholder = null, string? submitButtonTitle = null, bool authenticationRequired = false, string? icon = null);
    public static NotificationUriAction OpenUri(string title, string uri, string? icon = null); // converts implicitly to any NotificationAction<TAction>
}
```

### 5. Correlation, Event Routing & Cross-Platform Payload Serialization

```mermaid
sequenceDiagram
    participant App as NetDaemon App
    participant Ext as NotificationTargetExtensions
    participant Handle as NotificationHandle<TAction>
    participant HA as Home Assistant
    participant PhoneA as Tomas iPhone
    participant PhoneB as Anna Pixel

    App->>Ext: [TomasIphone, AnnaPixel].AskAsync(actions, tag, timeout)
    Ext->>Handle: Create (correlationId, tag, wire action IDs)
    Ext->>Handle: WaitForResponseAsync (subscribes to IHaContext.Events)
    Ext->>HA: notify.mobile_app_tomas_iphone (data: tag, nd_correlation_id, actions)
    Ext->>HA: notify.mobile_app_anna_pixel (same data)
    HA-->>PhoneA: Push notification
    HA-->>PhoneB: Push notification
    PhoneB-->>HA: Tap "Close now"
    HA-->>Handle: Event: mobile_app_notification_action (action, tag, device_id)
    Handle->>Handle: Filter on correlationId, map wire ID -> GarageDoorAction.Close
    Ext->>HA: notify.mobile_app_tomas_iphone ("clear_notification", tag)
    Ext-->>App: NotificationResponse(ActionSelected, Close, RespondedTarget=AnnaPixel)
```

#### Wire-Format Details & iOS/Android Compatibility
1. **Tag and correlation ID**:
   - Every notification sent to a `MobileAppTarget` has a `tag`: `options.Tag`, or `nd-{correlationId}` when omitted. It also carries `nd_correlation_id`, a value unique to the handle, so action and dismissal events of an older notification that used the same tag are ignored.
   - A plain `Send` to any other target never adds a tag or any `data`.
   - Sending a new notification with a `tag` that an older handle uses replaces it on the device but does not complete the older handle (see Decision 7). Avoid reusing an explicit tag while an older `AskAsync` with that tag is still waiting: when it times out, its auto-clear would remove the newer notification. Cancel it first, or use a different tag.
2. **Action ID Encoding**:
   - Button and text input actions are encoded as `nd:{correlationId}:{index}` on the wire, preventing collisions across apps and removing string-length/character restrictions on user action keys.
   - **Text Input actions**:
     - The serializer emits the unique action ID with `behavior: "textInput"` (along with `textInputPlaceholder` and `textInputButtonTitle`). iOS supports this, and so does Android since [home-assistant/android#4763](https://github.com/home-assistant/android/pull/4763) (October 2024).
     - The shared `action: "REPLY"` ID is not used. iOS events contain only `action`, `reply_text` and `action_data`, not the `tag` or `nd_correlation_id`, so a `REPLY` could not be matched to its notification.
   - **URI actions**:
     - Serialized with `action: "URI"` and `uri: action.Uri`, which works on both Android and iOS.
3. **Camera & Media Attachments**:
   - When `options.Camera` (`ICameraEntityCore`) is supplied, the serializer populates:
     - `entity_id`: `camera.EntityId` (used by iOS Companion App for live preview).
     - `image`: `"/api/camera_proxy/{camera.EntityId}"` (used by Android and as fallback snapshot), unless `ImageUrl` is set.
4. **Critical Alerts & Urgency**:
   - When `options.Critical == true`, the serializer emits cross-platform urgency fields:
     - Android: `ttl: 0`, `priority: "high"`, `channel: options.Channel ?? "alarm_stream"`
     - iOS: `push.interruption-level: "critical"`, `push.sound.critical: 1`, `push.sound.volume: options.CriticalVolume ?? 1.0`
5. **Escape Hatch (`AdditionalData`)**:
   - `NotificationOptions.AdditionalData` (`IDictionary<string, object?>?`) is merged last into the `data` dictionary so users are never blocked by newly added Companion App fields (e.g., `car_ui`, `vibrationPattern`, `ledColor`, `apns_headers`).
6. **Responder Target Resolution**:
   - With a single target, that target is the responder. With several, the `device_id` in the event is used. This is the Android app's own ID, which the `mobile_app` integration registers as a device identifier (`("mobile_app", device_id)`), not the device registry ID. The device with that identifier is looked up through any entity registered on it (`IHaContext.GetAllEntities()`), and its name is matched to the `notify.mobile_app_<slug of device name>` service the Companion App registered. This populates `RespondedTarget` and avoids redundantly clearing the device that already tapped the button (unless `Sticky == true`).
   - iOS events have no `device_id`. With several targets, `RespondedTarget` is `null` when an iOS device responds, and auto-clear also sends `clear_notification` to that device.

### 6. App Lifecycle & Zero Overhead

- **No state outside the handles**: Nothing about notifications is stored in DI, the app scope, `IHaContext`, or statically. Apps that never use notifications allocate nothing and create zero event subscriptions.
- **No handle registry**: Each handle holds its own tag, correlation ID, targets, options and action map, and its `Responses`/`Cleared` streams subscribe to `IHaContext.Events` only while subscribed. Consequences:
  - A handle nobody observes is garbage collected as soon as the caller drops it; sending many notifications without clearing them does not accumulate state.
  - `IHaContext.Events` is only subscribed while a handle stream is observed (e.g. during an `AskAsync`).
  - An observed handle keeps working even if the caller drops the handle variable: the subscription, not the handle, defines the lifetime, as with any Rx stream. Dispose the subscription (or `Clear` the handle) to stop.
  - GC-based cleanup (finalizers or weak references to handles) was rejected: a handle that is still being observed could be collected and silently stop delivering responses.
- **Handles are not `IDisposable`**: there is nothing to release that the subscription does not already own, and `phone.Send(...)` returns a handle that is usually ignored; a disposable return value would make analyzers (CA2000) flag every plain send.
- **App stop**: When an app is disabled, reloaded, or disposed, its app-scoped `IHaContext.Events` stream completes. That completes all handle streams, and pending waits return `NotificationOutcome.Cancelled`. Notifications are **not** cleared on app stop (see Decision 1); an app that wants that implements `IAsyncDisposable` and calls `handle.Clear()` or `target.Clear(tag)` in `DisposeAsync`.
- **Timeouts** use .NET's `TimeProvider`: `TimeProvider.System` by default, or the optional `timeProvider` argument of `AskAsync`, `AskConfirmationAsync` and `WaitForResponseAsync` (e.g. `FakeTimeProvider` in tests).

### 7. Backwards Compatibility

1. **Existing apps updating NuGet packages without re-running `nd-codegen`**:
   - **100% compatible.** `IHaContext`, `Entity`, `IHaRegistry`, `Entities`, and `Services` are not modified, and nothing is added to DI.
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
   - Adding the marker `INotifyEntityCore : IEntityCore {}` to `CoreInterfaces.cs` causes `EntityDomainMetadata.CoreInterfaceName` to automatically match the `notify` domain and emit `NotifyEntity : ..., INotifyEntityCore`.
   - One small special case: when the core interface is `INotifyEntityCore`, `EntitiesGenerator` also adds `INotificationTarget` and an explicit `DispatchNotification` that delegates to `AsNotificationTarget(this)`. This keeps the core interface a marker while letting entities be used wherever any target is accepted. There is no `Send(this INotifyEntityCore)` overload, because on the generated entity it would be ambiguous with `Send(this INotificationTarget)`.
2. **`NotificationTargets` (`NotificationTargetsGenerator`)**:
   - Inspects `HassServiceDomain` where `Domain == "notify"`.
   - Filters out non-target helper services (`persistent_notification`, `send_message`).
   - Companion App services (`service.StartsWith("mobile_app_", StringComparison.OrdinalIgnoreCase)`) become `MobileAppTarget` properties:
     - Property name strips the `mobile_app_` prefix and converts via `NamingHelper` (e.g., `mobile_app_tomas_iphone` -> `TomasIphone`), resolving naming collisions cleanly (e.g., keeping the `MobileApp` prefix if a notify group shares the same name).
     - Populates the `MobileApps` collection (`IReadOnlyList<MobileAppTarget>`) with all of them.
   - Other `notify.*` services (such as notify groups like `notify.family_phones` -> `FamilyPhones`) become `NotificationTarget` properties.
   - Emits `public sealed partial class NotificationTargets` with an injected `IHaContext` (no `INotificationTargets` interface).
   - Registers `serviceCollection.AddTransient<NotificationTargets>();` in `HelpersGenerator.BuildAddHomeAssistantGenerated(...)`.

### 9. Testing Strategy

Apps are tested end-to-end against a `FakeHaContext` / `Mock<IHaContext>`, the same way as entity and service calls: capture the `CallService("notify", ...)` call, read the generated `tag`, `nd_correlation_id` and wire `action` ID from its data, emit a `mobile_app_notification_action` event on `Events`, and verify the app's resulting service calls. Timeouts are made deterministic by passing a `FakeTimeProvider` as `timeProvider`.

Internal tests in `NetDaemon.HassModel.Tests` verify:
- Plain sends to `notify` entities (`notify.send_message`), legacy services and mixed lists carry no `data`.
- Wire payload serialization for iOS/Android (buttons, single/multiple text inputs, URI, camera entity, critical alerts, `AdditionalData` merge).
- `Send` on Companion Apps: generated vs explicit tags, `Replace` keeping tag, correlation ID and options (and new options replacing them), `Cleared` emitting only for matching correlation IDs, reused tags, multi-target dispatch and clear.
- `AskAsync`: correlation across concurrent prompts and across apps, reused tags, `mobile_app_notification_cleared`, timeout via `FakeTimeProvider`, `autoClear`, sticky, responder resolution through `IHaContext`, cancellation, and app stop (completing `IHaContext.Events`).
- Handle lifetime: unobserved handles are garbage collected, `IHaContext.Events` is only subscribed while a handle is observed, observed handles keep working after the caller drops them, cleared handles complete immediately, and `AskAsync` catches responses emitted while sending.
- `NotificationTargetsGenerator` output (`MobileAppTarget` vs `NotificationTarget`, prefix stripping, collision handling, `AddHomeAssistantGenerated` registration), `NotifyEntity` implementing `INotifyEntityCore` and `INotificationTarget`, and a sample app (including a mixed target list) using the generated targets compiling and running.

---

## Alternatives Considered

### Option A: Ship as a separate `NetDaemon.Extensions.Notifications` package
- **Pros:** Keeps `NetDaemon.HassModel` strictly limited to generic HA concepts; isolates Companion App payload evolution in an opt-in package.
- **Cons:**
  - Adds a new NuGet package to version, publish, document, and wire into templates even though it has **zero** external dependencies.
  - Prevents `INotifyEntityCore` / `NotifyEntity` from exposing notification methods without forcing every user to install an extra package.
- **Why not chosen:** Unnecessary package friction and prevents seamless integration with `NotifyEntity`.

### Option B: Generate actionable methods directly on `Services.Notify`
- **Pros:** No new `NotificationTargets` class in `HomeAssistantGenerated.cs`.
- **Cons:**
  - Mixes raw 1:1 Home Assistant service wrappers (`Services`) with event correlation.
  - Awkward API for multi-device broadcasts and cannot unify with `NotifyEntity`.
- **Why not chosen:** Breaks the clean separation of `Services` and prevents unifying legacy services with HA `notify` entities.

### Option C: Support only legacy `notify.mobile_app_*` services and defer HA `notify` entities
- **Pros:** Smaller initial scope.
- **Cons:** Forces a duplicate API later when Home Assistant completes its migration from `notify.*` services to `notify.*` entities.
- **Why not chosen:** Introducing `INotificationTarget` + `INotifyEntityCore` for plain messages now costs almost nothing and avoids future API fragmentation.

### Option D: All operations on every `INotificationTarget`, plus an injectable `INotificationService` _(previous version of this ADR)_
- Every target accepted options, tags, actions and `Clear`; a stateless `NotificationService` implemented them, exposed both as `INotificationService` (registered in `AddScopedHaContext`) and through extension methods that created a service per call; handles were interfaces (`INotificationHandle`, `INotificationHandle<TAction>`) so the service could be mocked or reimplemented; button-less notifications with a handle needed a separate `SendTracked`.
- **Why not chosen:**
  - Options, tags, actions and `clear_notification` compiled on `notify` entities and non-Companion-App services but failed (or showed the literal text `clear_notification`) at runtime.
  - Once the service kept no state, it was a third copy of the same API (interface, extension methods, implementation) that only added an injection point for `TimeProvider` and logging; apps already test notifications by mocking `IHaContext`.
  - `SendTracked` existed only because `Send` could not safely add a tag on every target, which the target split solves.

### Option E: Separate target types with extension methods only _(Chosen)_
- **Pros:** Unsupported calls do not compile; one implementation of each operation; no DI registration or state; `Send` returns a handle where that is possible; handles are concrete types that are easy to discover.
- **Cons:** A notify group of phones is a plain `NotificationTarget` (use a list of `MobileAppTarget`s instead, which also resolves the responding device); `TimeProvider` is passed per call instead of injected; there is no service interface to decorate.

---

## Consequences

### Positive
- Eliminates ~30–50 lines of error-prone boilerplate per actionable notification flow.
- Calls Home Assistant would reject (data on `notify.send_message`, `clear_notification` on a Telegram service) are compile errors instead of runtime errors.
- Works out of the box with zero extra NuGet packages, DI registrations or `Program.cs` changes.
- Prevents action ID collisions and leaked event subscriptions across apps.
- Makes multi-device actionable prompts with automatic cross-device dismissal effortless.
- Preserves 100% backwards compatibility with all existing apps, tests, and `Services.Notify.*` calls.

### Negative / Trade-offs
- `NetDaemon.HassModel` takes on responsibility for Companion App notification payload conventions; platform changes must be tracked cleanly (mitigated by `AdditionalData`).
- If the Companion App starts offering `notify` entities that accept `data`, they need to be added as an additional Companion App target kind.
- Pending `AskAsync` calls do not survive a full NetDaemon container/add-on restart (if a user taps a button after a restart, no handler will be waiting in memory).

---

## Decisions Made on Open Questions

1. **No automatic clearing on app stop:** An earlier version offered an opt-in `ClearOnAppStop` option. It was removed: apps also stop on deploys, configuration reloads and Home Assistant reconnects, which would remove notifications the user has not read yet; it is not reliable (a crash or killed process clears nothing); and it required per-app state. Apps that want it implement `IAsyncDisposable` and clear their own notifications in `DisposeAsync`, which is explicit and visible.
2. **Built-in `YesNo` convenience overload:** Included as `AskConfirmationAsync(...) -> Task<bool?>` (single and multi-target), returning `true` for confirm, `false` for cancel, and `null` for cleared/timed-out/cancelled.
3. **Empty `NotificationTargets` generation:** Always generated (with `MobileApps => []` when no legacy `notify.*` services exist) so `AddHomeAssistantGenerated()` stays predictable.
4. **Handling responses after NetDaemon restart:** Deferred to a future follow-up ADR (`OnAction(string actionId)` stateless registration).
5. **Companion App targets are their own type, and `Send` on them returns a handle.** Tags, actions, options and `clear_notification` only work on Companion App services; `notify.send_message` accepts only `message` and `title`, and other legacy services interpret `data` in their own way. Making `MobileAppTarget` a separate type turns that into a compile-time rule instead of documentation, and the code generator already knows which services are Companion Apps. It also removes the reason for a separate `SendTracked`: on a `MobileAppTarget`, `Send` can always add a tag and return a handle, while `Send` on any other target stays `void` and sends exactly `message` and `title`. `SendActionable` remains separate because a notification with actions has a typed handle.
6. **No service object; handles are classes.** All operations are extension methods on the targets, with the single-target overloads delegating to the list overloads. With no state, an injectable `INotificationService` would only duplicate the API; apps test notifications through `IHaContext` like everything else. Without a service interface to reimplement, the handles no longer need to be interfaces either: `NotificationHandle` and `NotificationHandle<TAction>` are public classes with internal constructors. Data types stay records.
7. **No same-tag superseding.** An earlier version completed older handles when a notification with the same tag was sent, which required per-app state. It only matters when an app reuses an explicit tag while an older `AskAsync` with that tag is still waiting (generated tags never collide, and it never worked across apps). Correlation IDs already keep events of the older and newer notification apart, so that narrow case is documented instead: cancel the older `AskAsync` or use a different tag.
8. **`TimeProvider` as an optional parameter.** Without a service there is no DI injection point for a clock. `AskAsync`, `AskConfirmationAsync` and `WaitForResponseAsync` take an optional `timeProvider` (default `TimeProvider.System`), which keeps timeout tests deterministic without hidden configurable state. Testing through a `CancellationToken` was rejected as the only option because it yields `OperationCanceledException` instead of `NotificationOutcome.TimedOut`.
9. **`Replace` keeps the options.** A handle remembers the options of the last send, so `handle.Replace("…")` keeps the channel, priority, icon and other `data`; passing new options replaces them for this and later replacements. The tag is always the handle's tag.
