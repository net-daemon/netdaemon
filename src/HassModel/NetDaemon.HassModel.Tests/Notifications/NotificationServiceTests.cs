using System.Reactive.Subjects;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NetDaemon.Client;
using NetDaemon.Client.HomeAssistant.Model;
using NetDaemon.HassModel.Entities;
using NetDaemon.HassModel.Internal;
using NetDaemon.HassModel.Notifications;
using NetDaemon.HassModel.Notifications.Internal;

namespace NetDaemon.HassModel.Tests.Notifications;

public class NotificationServiceTests
{
    private enum GarageAction
    {
        Close,
        Snooze,
        Ignore
    }

    private enum AlarmAction
    {
        Disarm,
        KeepArmed
    }

    private sealed record TestNotifyEntity(IHaContext HaContext, string EntityId)
        : Entity(HaContext, EntityId), INotifyEntityCore;

    private sealed record DispatchedCall(string Domain, string Service, ServiceTarget? Target, Dictionary<string, object?>? Data);

    private static (Mock<IHaContext> HaMock, Subject<Event> Events, List<DispatchedCall> Calls) CreateFakeHaContext()
    {
        var events = new Subject<Event>();
        var calls = new List<DispatchedCall>();
        var haMock = new Mock<IHaContext>();

        haMock.SetupGet(h => h.Events).Returns(events);
        haMock.Setup(h => h.CallService(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ServiceTarget?>(), It.IsAny<object?>()))
            .Callback<string, string, ServiceTarget?, object?>((domain, service, target, data) =>
                calls.Add(new DispatchedCall(domain, service, target, data as Dictionary<string, object?>)));

        return (haMock, events, calls);
    }

    private static Event CreateHaEvent(string eventType, object data)
    {
        var json = JsonSerializer.SerializeToElement(data);
        return new Event
        {
            EventType = eventType,
            DataElement = json
        };
    }

    private static (string Tag, string FirstActionId, string CorrelationId) ExtractNotificationMetadata(DispatchedCall call, int actionIndex = 0)
    {
        var nestedData = call.Data!["data"].Should().BeOfType<Dictionary<string, object?>>().Subject;
        var tag = nestedData["tag"].Should().BeOfType<string>().Subject;
        var correlationId = nestedData[NotificationPayloadBuilder.CorrelationIdField].Should().BeOfType<string>().Subject;
        var actions = nestedData["actions"].Should().BeOfType<List<Dictionary<string, object?>>>().Subject;
        var actionId = actions[actionIndex]["action"].Should().BeOfType<string>().Subject;
        return (tag, actionId, correlationId);
    }

    private static (string Tag, string FirstActionId) ExtractTagAndAction(DispatchedCall call, int actionIndex = 0)
    {
        var (tag, actionId, _) = ExtractNotificationMetadata(call, actionIndex);
        return (tag, actionId);
    }

    [Fact]
    public async Task AskAsync_ReturnsSelectedAction_AndHandlesUriImplicitConversion()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone", "Tomas iPhone");

        var askTask = service.AskAsync(
            target,
            message: "Garage door is open",
            actions:
            [
                NotificationAction.Button(GarageAction.Close, "Close now", destructive: true),
                NotificationAction.Button(GarageAction.Ignore, "Leave open"),
                NotificationAction.OpenUri("View camera", "/lovelace/cameras")
            ],
            title: "Garage alert");

        calls.Should().ContainSingle();
        calls[0].Domain.Should().Be("notify");
        calls[0].Service.Should().Be("mobile_app_tomas_iphone");

        var (tag, closeWireId) = ExtractTagAndAction(calls[0], actionIndex: 0);

        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = closeWireId,
            tag
        }));

        var response = await askTask;

        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(GarageAction.Close);
        response.Tag.Should().Be(tag);
        response.RespondedTarget.Should().Be(target);
    }

    [Fact]
    public async Task AskAsync_TextInputReply_CorrelatesByTagAndReturnsReplyText()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var askTask = service.AskAsync(
            target,
            message: "Enter PIN",
            actions:
            [
                NotificationAction.TextInput(AlarmAction.Disarm, "Disarm", placeholder: "4-digit PIN"),
                NotificationAction.Button(AlarmAction.KeepArmed, "Keep armed")
            ],
            options: new NotificationOptions { Tag = "alarm_prompt" });

        var (tag, replyWireId) = ExtractTagAndAction(calls[0], actionIndex: 0);
        tag.Should().Be("alarm_prompt");
        replyWireId.Should().Be("REPLY");

        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = "REPLY",
            tag = "alarm_prompt",
            reply_text = "1234"
        }));

        var response = await askTask;

        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(AlarmAction.Disarm);
        response.ReplyText.Should().Be("1234");
    }

    [Fact]
    public async Task AskAsync_ActionEventWithoutTag_FallsBackToUniqueWireActionId()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var askTask = service.AskAsync(
            target,
            message: "Close garage?",
            actions: [NotificationAction.Button(GarageAction.Close, "Close")]);

        var (_, wireActionId) = ExtractTagAndAction(calls[0]);

        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = wireActionId
        }));

        var response = await askTask;
        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(GarageAction.Close);
    }

    [Fact]
    public async Task AskAsync_ClearedEvent_ReturnsClearedOutcome()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var askTask = service.AskAsync(
            target,
            message: "Close garage?",
            actions: [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "garage_clear_test" });

        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new
        {
            tag = "garage_clear_test"
        }));

        var response = await askTask;
        response.Outcome.Should().Be(NotificationOutcome.Cleared);
        response.Tag.Should().Be("garage_clear_test");
    }

    [Fact]
    public async Task AskAsync_TimeoutWithFakeTimeProvider_ReturnsTimedOutAndClearsTargets()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        var fakeTime = new FakeTimeProvider();
        using var service = new NotificationService(haMock.Object, timeProvider: fakeTime);
        var target = service.Target("mobile_app_tomas_iphone");

        var askTask = service.AskAsync(
            target,
            message: "Close garage?",
            actions: [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "garage_timeout", AutoClearOnComplete = true },
            timeout: TimeSpan.FromMinutes(5));

        askTask.IsCompleted.Should().BeFalse();

        fakeTime.Advance(TimeSpan.FromMinutes(5));

        var response = await askTask;
        response.Outcome.Should().Be(NotificationOutcome.TimedOut);
        response.Tag.Should().Be("garage_timeout");

        calls.Should().HaveCount(2);
        calls[1].Service.Should().Be("mobile_app_tomas_iphone");
        calls[1].Data!["message"].Should().Be("clear_notification");
        var clearData = calls[1].Data!["data"].Should().BeOfType<Dictionary<string, object?>>().Subject;
        clearData["tag"].Should().Be("garage_timeout");
    }

    [Fact]
    public async Task AskAsync_MultiTargetMixedEntityAndLegacyService_ClearsOtherDeviceOnFirstResponse()
    {
        var (haMock, events, calls) = CreateFakeHaContext();

        var notifyEntity = new TestNotifyEntity(haMock.Object, "notify.tomas_phone");
        var legacyTarget = new NotificationTarget(haMock.Object, "mobile_app_anna_pixel", "Anna Pixel");

        var navigatorMock = new Mock<IHaRegistryNavigator>();
        navigatorMock.Setup(n => n.GetEntitiesForDevice(It.IsAny<Device>()))
            .Returns([notifyEntity]);

        var registryMock = new Mock<IHaRegistry>();
        var tomasDevice = new Device(navigatorMock.Object)
        {
            Id = "device_tomas",
            Name = "Tomas Phone"
        };
        registryMock.Setup(r => r.GetDevice("device_tomas")).Returns(tomasDevice);

        using var service = new NotificationService(haMock.Object, haRegistry: registryMock.Object);

        var askTask = service.AskAsync(
            [notifyEntity, legacyTarget],
            message: "Garage open",
            actions: [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "shared_garage", AutoClearOnComplete = true });

        // First call: notify.send_message targeting notify.tomas_phone
        // Second call: notify.mobile_app_anna_pixel
        calls.Should().HaveCount(2);
        calls[0].Domain.Should().Be("notify");
        calls[0].Service.Should().Be("send_message");
        calls[0].Target!.EntityIds.Should().ContainSingle().Which.Should().Be("notify.tomas_phone");
        calls[1].Domain.Should().Be("notify");
        calls[1].Service.Should().Be("mobile_app_anna_pixel");

        var (tag, closeWireId) = ExtractTagAndAction(calls[0]);

        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = closeWireId,
            tag,
            device_id = "device_tomas"
        }));

        var response = await askTask;

        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(GarageAction.Close);
        response.RespondedTarget.Should().BeSameAs(notifyEntity);

        // Only Anna's phone should be cleared since Tomas already tapped the non-sticky notification
        calls.Should().HaveCount(3);
        calls[2].Service.Should().Be("mobile_app_anna_pixel");
        calls[2].Data!["message"].Should().Be("clear_notification");
    }

    [Fact]
    public async Task AskAsync_SameTagSupersedesPreviousPendingNotification()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var firstAsk = service.AskAsync(
            target,
            message: "First prompt",
            actions: [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "reused_tag", AutoClearOnComplete = false });

        var secondAsk = service.AskAsync(
            target,
            message: "Updated prompt",
            actions: [NotificationAction.Button(GarageAction.Snooze, "Snooze")],
            options: new NotificationOptions { Tag = "reused_tag", AutoClearOnComplete = false });

        var firstResponse = await firstAsk;
        firstResponse.Outcome.Should().Be(NotificationOutcome.Cancelled);

        var (tag, snoozeWireId) = ExtractTagAndAction(calls[1]);
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = snoozeWireId,
            tag
        }));

        var secondResponse = await secondAsk;
        secondResponse.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        secondResponse.Action.Should().Be(GarageAction.Snooze);
    }

    [Fact]
    public async Task AskConfirmationAsync_ReturnsTrueFalseAndNullAppropriately()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var fakeTime = new FakeTimeProvider();
        using var service = new NotificationService(haMock.Object, timeProvider: fakeTime);
        var target = service.Target("mobile_app_tomas_iphone");

        // Confirm -> true
        var confirmTask = service.AskConfirmationAsync(target, "Arm alarm?", "Security");
        var (tag1, yesId) = ExtractTagAndAction(calls[0], actionIndex: 0);
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = yesId, tag = tag1 }));
        (await confirmTask).Should().BeTrue();

        // Cancel -> false
        var cancelTask = service.AskConfirmationAsync(target, "Arm alarm?", "Security");
        var (tag2, noId) = ExtractTagAndAction(calls[1], actionIndex: 1);
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = noId, tag = tag2 }));
        (await cancelTask).Should().BeFalse();

        // Timeout -> null
        var timeoutTask = service.AskConfirmationAsync(target, "Arm alarm?", timeout: TimeSpan.FromSeconds(30));
        fakeTime.Advance(TimeSpan.FromSeconds(30));
        (await timeoutTask).Should().BeNull();
    }

    [Fact]
    public void SendActionable_SupportsMultipleResponsesUpdateAndClear()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        using var handle = service.SendActionable(
            target,
            message: "Washing machine finished",
            actions:
            [
                NotificationAction.Button(GarageAction.Snooze, "Snooze"),
                NotificationAction.Button(GarageAction.Close, "Done")
            ],
            options: new NotificationOptions { Tag = "washer", Sticky = true });

        var received = new List<NotificationResponse<GarageAction>>();
        var completed = false;
        handle.Responses.Subscribe(r => received.Add(r), () => completed = true);

        var (tag, snoozeId) = ExtractTagAndAction(calls[0], actionIndex: 0);
        var (_, doneId) = ExtractTagAndAction(calls[0], actionIndex: 1);

        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = snoozeId, tag }));
        handle.Update("Still waiting to unload", "Washing machine");
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = doneId, tag }));
        handle.Clear();

        received.Should().HaveCount(2);
        received[0].Action.Should().Be(GarageAction.Snooze);
        received[1].Action.Should().Be(GarageAction.Close);
        completed.Should().BeTrue();

        calls[1].Data!["message"].Should().Be("Still waiting to unload");
        calls[2].Data!["message"].Should().Be("clear_notification");
    }

    [Fact]
    public async Task NotifyEntityExtensionMethods_WorkWithMockIHaContextWithoutExtraInjection()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var notifyEntity = new TestNotifyEntity(haMock.Object, "notify.tomas_phone");

        // Simple Send omits `data`
        notifyEntity.Send("Someone is at the door", "Doorbell");
        calls.Should().ContainSingle();
        calls[0].Service.Should().Be("send_message");
        calls[0].Target!.EntityIds.Should().ContainSingle().Which.Should().Be("notify.tomas_phone");
        calls[0].Data.Should().NotContainKey("data");

        // Actionable AskAsync works via ConditionalWeakTable fallback on Mock<IHaContext>
        var askTask = notifyEntity.AskAsync(
            message: "Unlock front door?",
            actions: [NotificationAction.Button(GarageAction.Close, "Unlock")]);

        var (tag, actionId) = ExtractTagAndAction(calls[1]);
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = actionId, tag }));

        var response = await askTask;
        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(GarageAction.Close);
    }

    [Fact]
    public async Task Dispose_CancelsPendingWaiters_AndHonorsClearOnAppStop()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var defaultTask = service.AskAsync(
            target,
            message: "Keep on stop",
            actions: [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "keep_me" });

        var clearOnStopTask = service.AskAsync(
            target,
            message: "Clear on stop",
            actions: [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "clear_me", ClearOnAppStop = true });

        await service.DisposeAsync();

        (await defaultTask).Outcome.Should().Be(NotificationOutcome.Cancelled);
        (await clearOnStopTask).Outcome.Should().Be(NotificationOutcome.Cancelled);

        // Only the notification with ClearOnAppStop = true should be cleared
        var clearCalls = calls.Where(c => Equals(c.Data?["message"], "clear_notification")).ToList();
        clearCalls.Should().ContainSingle();
        var clearData = clearCalls[0].Data!["data"].Should().BeOfType<Dictionary<string, object?>>().Subject;
        clearData["tag"].Should().Be("clear_me");
    }

    [Fact]
    public async Task AppScopedHaContextProvider_LazilyProvidesAndDisposesNotificationService()
    {
        var haEvents = new Subject<HassEvent>();
        var runnerMock = new Mock<IHomeAssistantRunner>();
        var connectionMock = new Mock<IHomeAssistantConnection>();
        runnerMock.SetupGet(r => r.CurrentConnection).Returns(connectionMock.Object);
        runnerMock.SetupGet(r => r.OnConnect).Returns(new Subject<IHomeAssistantConnection>());
        runnerMock.SetupGet(r => r.OnDisconnect).Returns(new Subject<DisconnectReason>());

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(runnerMock.Object);
        services.AddSingleton(Mock.Of<IHomeAssistantApiManager>());
        services.AddScopedHaContext();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var haContext = scope.ServiceProvider.GetRequiredService<IHaContext>();
        var notificationService = scope.ServiceProvider.GetRequiredService<INotificationService>();

        notificationService.Should().BeSameAs(NotificationServiceResolver.Resolve(haContext));
        haEvents.HasObservers.Should().BeFalse();
    }

    [Fact]
    public async Task AskAsync_DelayedReplyFromSupersededNotificationWithSameTag_IsIgnoredByNewNotification()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var firstAsk = service.AskAsync(
            target,
            message: "First PIN prompt",
            actions: [NotificationAction.TextInput(AlarmAction.Disarm, "Disarm")],
            options: new NotificationOptions { Tag = "shared_pin_tag", AutoClearOnComplete = false });

        var secondAsk = service.AskAsync(
            target,
            message: "Second PIN prompt",
            actions: [NotificationAction.TextInput(AlarmAction.Disarm, "Disarm")],
            options: new NotificationOptions { Tag = "shared_pin_tag", AutoClearOnComplete = false });

        (await firstAsk).Outcome.Should().Be(NotificationOutcome.Cancelled);

        var (_, _, firstCorrelationId) = ExtractNotificationMetadata(calls[0]);
        var (_, _, secondCorrelationId) = ExtractNotificationMetadata(calls[1]);
        firstCorrelationId.Should().NotBe(secondCorrelationId);

        // Delayed REPLY from the first notification arrives after replacement -> must be ignored
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = "REPLY",
            tag = "shared_pin_tag",
            nd_correlation_id = firstCorrelationId,
            reply_text = "stale-pin"
        }));

        secondAsk.IsCompleted.Should().BeFalse();

        // Actual REPLY from the second notification arrives -> completes secondAsk
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = "REPLY",
            tag = "shared_pin_tag",
            nd_correlation_id = secondCorrelationId,
            reply_text = "fresh-pin"
        }));

        var secondResponse = await secondAsk;
        secondResponse.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        secondResponse.Action.Should().Be(AlarmAction.Disarm);
        secondResponse.ReplyText.Should().Be("fresh-pin");
    }

    [Fact]
    public async Task AskAsync_DelayedClearedEventFromSupersededNotificationWithSameTag_IsIgnoredByNewNotification()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var firstAsk = service.AskAsync(
            target,
            message: "First prompt",
            actions: [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "shared_clear_tag", AutoClearOnComplete = false });

        var secondAsk = service.AskAsync(
            target,
            message: "Second prompt",
            actions: [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "shared_clear_tag", AutoClearOnComplete = false });

        (await firstAsk).Outcome.Should().Be(NotificationOutcome.Cancelled);

        var (_, _, firstCorrelationId) = ExtractNotificationMetadata(calls[0]);
        var (_, secondActionId, secondCorrelationId) = ExtractNotificationMetadata(calls[1]);

        // Delayed cleared event from the first notification must not clear the second prompt
        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new
        {
            tag = "shared_clear_tag",
            nd_correlation_id = firstCorrelationId
        }));

        secondAsk.IsCompleted.Should().BeFalse();

        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = secondActionId,
            tag = "shared_clear_tag",
            nd_correlation_id = secondCorrelationId
        }));

        var secondResponse = await secondAsk;
        secondResponse.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        secondResponse.Action.Should().Be(GarageAction.Close);
    }

    [Fact]
    public async Task TwoAppsWithSameExplicitTag_DoNotCrossDeliverButtonsReplyOrClearedEvents()
    {
        // Two separate app-scoped NotificationService instances listening to the same global HA event stream
        var (haMock, events, calls) = CreateFakeHaContext();
        using var appAService = new NotificationService(haMock.Object);
        using var appBService = new NotificationService(haMock.Object);

        var appATarget = appAService.Target("mobile_app_tomas_iphone");
        var appBTarget = appBService.Target("mobile_app_tomas_iphone");

        var appAAsk = appAService.AskAsync(
            appATarget,
            message: "App A prompt",
            actions:
            [
                NotificationAction.TextInput(AlarmAction.Disarm, "Reply A"),
                NotificationAction.Button(AlarmAction.KeepArmed, "Keep A")
            ],
            options: new NotificationOptions { Tag = "colliding_tag", AutoClearOnComplete = false });

        var appBAsk = appBService.AskAsync(
            appBTarget,
            message: "App B prompt",
            actions:
            [
                NotificationAction.TextInput(AlarmAction.Disarm, "Reply B"),
                NotificationAction.Button(AlarmAction.KeepArmed, "Keep B")
            ],
            options: new NotificationOptions { Tag = "colliding_tag", AutoClearOnComplete = false });

        var (_, appAButtonId, appACorrelationId) = ExtractNotificationMetadata(calls[0], actionIndex: 1);
        var (_, _, appBCorrelationId) = ExtractNotificationMetadata(calls[1], actionIndex: 1);
        appACorrelationId.Should().NotBe(appBCorrelationId);

        // App B receives a REPLY -> App A must ignore it
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = "REPLY",
            tag = "colliding_tag",
            nd_correlation_id = appBCorrelationId,
            reply_text = "for-app-b"
        }));

        var appBResponse = await appBAsk;
        appBResponse.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        appBResponse.ReplyText.Should().Be("for-app-b");
        appAAsk.IsCompleted.Should().BeFalse();

        // A cleared event for App B must also be ignored by App A
        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new
        {
            tag = "colliding_tag",
            nd_correlation_id = appBCorrelationId
        }));

        appAAsk.IsCompleted.Should().BeFalse();

        // App A receives its own button tap -> completes cleanly
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = appAButtonId,
            tag = "colliding_tag",
            nd_correlation_id = appACorrelationId
        }));

        var appAResponse = await appAAsk;
        appAResponse.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        appAResponse.Action.Should().Be(AlarmAction.KeepArmed);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SendUnobservedActionable(NotificationService service, INotificationTarget target) =>
        new(service.SendActionable(target, "Washing machine finished", [NotificationAction.Button(GarageAction.Close, "Done")]));

    [Fact]
    public void UnobservedHandles_AreNotRetainedByTheService_AndCanBeGarbageCollected()
    {
        var (haMock, events, _) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var handle = SendUnobservedActionable(service, target);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        handle.IsAlive.Should().BeFalse();
        events.HasObservers.Should().BeFalse();
    }

    [Fact]
    public void HaEvents_AreOnlySubscribedWhileAHandleIsObserved()
    {
        var (haMock, events, _) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");
        NotificationActionItem<GarageAction>[] actions = [NotificationAction.Button(GarageAction.Close, "Done")];

        using var first = service.SendActionable(target, "First", actions);
        using var second = service.SendActionable(target, "Second", actions);
        events.HasObservers.Should().BeFalse();

        var subscription1 = first.Responses.Subscribe(_ => { });
        var subscription2 = second.Responses.Subscribe(_ => { });
        events.HasObservers.Should().BeTrue();

        subscription1.Dispose();
        events.HasObservers.Should().BeTrue();

        subscription2.Dispose();
        events.HasObservers.Should().BeFalse();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (string Tag, string ActionId, string CorrelationId) SendAndObserveWithoutKeepingHandle(
        NotificationService service, INotificationTarget target, List<DispatchedCall> calls, List<NotificationResponse<GarageAction>> received)
    {
        service.SendActionable(target, "Laundry done", [NotificationAction.Button(GarageAction.Close, "Done")])
            .Responses.Subscribe(received.Add);
        return ExtractNotificationMetadata(calls[^1]);
    }

    [Fact]
    public void ObservedHandle_KeepsWorkingAfterCallerDropsTheHandle()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");
        var received = new List<NotificationResponse<GarageAction>>();

        var (tag, actionId, correlationId) = SendAndObserveWithoutKeepingHandle(service, target, calls, received);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = actionId, tag, nd_correlation_id = correlationId }));

        received.Should().ContainSingle().Which.Action.Should().Be(GarageAction.Close);
    }

    [Fact]
    public async Task ClosedHandle_ResponsesCompleteImmediately_AndWaitReturnsCancelled()
    {
        var (haMock, events, _) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var handle = service.SendActionable(target, "Washing machine finished", [NotificationAction.Button(GarageAction.Close, "Done")]);
        handle.Clear();

        var completed = false;
        handle.Responses.Subscribe(_ => { }, () => completed = true);
        completed.Should().BeTrue();

        (await handle.WaitForResponseAsync()).Outcome.Should().Be(NotificationOutcome.Cancelled);
        events.HasObservers.Should().BeFalse();
    }

    [Fact]
    public async Task AskAsync_ResponseEmittedWhileDispatching_IsNotMissed()
    {
        var events = new Subject<Event>();
        var haMock = new Mock<IHaContext>();
        haMock.SetupGet(h => h.Events).Returns(events);

        // Simulate a response that arrives before CallService returns
        haMock.Setup(h => h.CallService("notify", It.IsAny<string>(), It.IsAny<ServiceTarget?>(), It.IsAny<object?>()))
            .Callback<string, string, ServiceTarget?, object?>((_, _, _, data) =>
            {
                var payload = (Dictionary<string, object?>)data!;
                if (Equals(payload["message"], "clear_notification")) return;

                var call = new DispatchedCall("notify", "mobile_app_tomas_iphone", null, payload);
                var (tag, actionId, correlationId) = ExtractNotificationMetadata(call);
                events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = actionId, tag, nd_correlation_id = correlationId }));
            });

        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var response = await service.AskAsync(
            target,
            "Close the garage?",
            [NotificationAction.Button(GarageAction.Close, "Close")],
            timeout: TimeSpan.FromSeconds(5));

        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(GarageAction.Close);
    }

    private static (string Tag, string CorrelationId, Dictionary<string, object?> Data) ExtractTrackedMetadata(DispatchedCall call)
    {
        var nestedData = call.Data!["data"].Should().BeOfType<Dictionary<string, object?>>().Subject;
        var tag = nestedData["tag"].Should().BeOfType<string>().Subject;
        var correlationId = nestedData[NotificationPayloadBuilder.CorrelationIdField].Should().BeOfType<string>().Subject;
        return (tag, correlationId, nestedData);
    }

    [Fact]
    public void SendTracked_WithoutTag_GeneratesTagAndCorrelationId_AndClearDismissesAndCompletes()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var handle = service.SendTracked(target, "Garage door is open", "Garage");

        calls.Should().ContainSingle();
        calls[0].Service.Should().Be("mobile_app_tomas_iphone");
        calls[0].Data!["message"].Should().Be("Garage door is open");
        calls[0].Data!["title"].Should().Be("Garage");

        var (tag, correlationId, data) = ExtractTrackedMetadata(calls[0]);
        tag.Should().StartWith("nd-").And.Be(handle.Tag);
        correlationId.Should().NotBeNullOrEmpty();
        data.Should().NotContainKey("actions");
        handle.Targets.Should().ContainSingle().Which.Should().Be(target);

        var clearedCompleted = false;
        handle.Cleared.Subscribe(_ => { }, () => clearedCompleted = true);

        handle.Clear();

        calls.Should().HaveCount(2);
        calls[1].Data!["message"].Should().Be("clear_notification");
        var clearData = calls[1].Data!["data"].Should().BeOfType<Dictionary<string, object?>>().Subject;
        clearData["tag"].Should().Be(tag);
        clearedCompleted.Should().BeTrue();
    }

    [Fact]
    public void SendTracked_WithTag_UsesItAndUpdateReplacesInPlaceWithSameCorrelation()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        using var handle = service.SendTracked(
            target,
            "Garage door is open",
            options: new NotificationOptions { Tag = "garage_door_open", Channel = "garage" });

        handle.Tag.Should().Be("garage_door_open");
        var (tag, correlationId, data) = ExtractTrackedMetadata(calls[0]);
        tag.Should().Be("garage_door_open");
        data["channel"].Should().Be("garage");

        // Update keeps the handle's tag even when the new options specify another one
        handle.Update("Garage door closed", options: new NotificationOptions { Tag = "something_else", Channel = "garage" });

        calls.Should().HaveCount(2);
        calls[1].Data!["message"].Should().Be("Garage door closed");
        var (updatedTag, updatedCorrelationId, updatedData) = ExtractTrackedMetadata(calls[1]);
        updatedTag.Should().Be("garage_door_open");
        updatedCorrelationId.Should().Be(correlationId);
        updatedData["channel"].Should().Be("garage");
        updatedData.Should().NotContainKey("actions");
    }

    [Fact]
    public void SendTracked_ClearedEvent_EmitsOnCleared_AndIgnoresOtherCorrelationIds()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        using var handle = service.SendTracked(target, "Laundry done", options: new NotificationOptions { Tag = "laundry" });
        var (_, correlationId, _) = ExtractTrackedMetadata(calls[0]);

        var cleared = new List<NotificationCleared>();
        handle.Cleared.Subscribe(cleared.Add);

        // A dismissal of another notification that used the same tag must be ignored
        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new
        {
            tag = "laundry",
            nd_correlation_id = "other123"
        }));
        cleared.Should().BeEmpty();

        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new
        {
            tag = "laundry",
            nd_correlation_id = correlationId,
            device_id = "device-1"
        }));

        cleared.Should().ContainSingle();
        cleared[0].Tag.Should().Be("laundry");
        cleared[0].DeviceId.Should().Be("device-1");
        cleared[0].RespondedTarget.Should().Be(target);
        cleared[0].RawEventData.Should().NotBeNull();

        // Action events are not relevant for a tracked notification and must not throw
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = "SOMETHING", tag = "laundry" }));
        cleared.Should().ContainSingle();
    }

    [Fact]
    public void SendTracked_SameTagSupersedesPreviousHandle()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");
        var options = new NotificationOptions { Tag = "garage" };

        var first = service.SendTracked(target, "Garage door is open", options: options);
        var firstCompleted = false;
        var firstCleared = new List<NotificationCleared>();
        first.Cleared.Subscribe(firstCleared.Add, () => firstCompleted = true);

        using var second = service.SendTracked(target, "Garage door closed", options: options);
        var secondCleared = new List<NotificationCleared>();
        second.Cleared.Subscribe(secondCleared.Add);

        firstCompleted.Should().BeTrue();

        var (_, secondCorrelationId, _) = ExtractTrackedMetadata(calls[1]);
        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new
        {
            tag = "garage",
            nd_correlation_id = secondCorrelationId
        }));

        firstCleared.Should().BeEmpty();
        secondCleared.Should().ContainSingle();
    }

    [Fact]
    public async Task SendTracked_SupersedesPendingActionableNotificationWithSameTag()
    {
        var (haMock, _, _) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var askTask = service.AskAsync(
            target,
            "Close the garage?",
            [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "garage" });

        // The phone replaces the actionable notification, so its buttons can no longer be tapped
        using var handle = service.SendTracked(target, "Garage door closed", options: new NotificationOptions { Tag = "garage" });

        (await askTask).Outcome.Should().Be(NotificationOutcome.Cancelled);
    }

    [Fact]
    public void SendActionable_ClearedEvent_EmitsOnBothResponsesAndCleared()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        using var handle = service.SendActionable(
            target,
            "Washing machine finished",
            [NotificationAction.Button(GarageAction.Close, "Done")],
            options: new NotificationOptions { Tag = "washer" });

        INotificationHandle baseHandle = handle;
        var responses = new List<NotificationResponse<GarageAction>>();
        var cleared = new List<NotificationCleared>();
        handle.Responses.Subscribe(responses.Add);
        baseHandle.Cleared.Subscribe(cleared.Add);

        var (_, _, correlationId) = ExtractNotificationMetadata(calls[0]);
        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new
        {
            tag = "washer",
            nd_correlation_id = correlationId
        }));

        responses.Should().ContainSingle().Which.Outcome.Should().Be(NotificationOutcome.Cleared);
        cleared.Should().ContainSingle().Which.Tag.Should().Be("washer");
    }

    [Fact]
    public void SendTracked_ExtensionOnTargetList_DispatchesToAllTargetsWithOneTag()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        var phoneA = new NotificationTarget(haMock.Object, "mobile_app_phone_a");
        var phoneB = new NotificationTarget(haMock.Object, "mobile_app_phone_b");

        using var handle = new[] { phoneA, phoneB }.SendTracked("Garage door is open");

        calls.Select(c => c.Service).Should().Equal("mobile_app_phone_a", "mobile_app_phone_b");
        ExtractTrackedMetadata(calls[0]).Tag.Should().Be(handle.Tag);
        ExtractTrackedMetadata(calls[1]).Tag.Should().Be(handle.Tag);

        handle.Clear();

        calls.Skip(2).Select(c => c.Service).Should().Equal("mobile_app_phone_a", "mobile_app_phone_b");
        calls.Skip(2).Should().OnlyContain(c => Equals(c.Data!["message"], "clear_notification"));
    }

    [Fact]
    public void SendTracked_EmptyTargetList_Throws()
    {
        var act = () => Array.Empty<INotificationTarget>().SendTracked("Garage door is open");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Dispose_CompletesTrackedHandles_AndHonorsClearOnAppStop()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var keep = service.SendTracked(target, "Keep on stop", options: new NotificationOptions { Tag = "keep_me" });
        var clear = service.SendTracked(target, "Clear on stop", options: new NotificationOptions { Tag = "clear_me", ClearOnAppStop = true });

        var keepCompleted = false;
        var clearCompleted = false;
        keep.Cleared.Subscribe(_ => { }, () => keepCompleted = true);
        clear.Cleared.Subscribe(_ => { }, () => clearCompleted = true);

        await service.DisposeAsync();

        keepCompleted.Should().BeTrue();
        clearCompleted.Should().BeTrue();

        var clearCalls = calls.Where(c => Equals(c.Data?["message"], "clear_notification")).ToList();
        clearCalls.Should().ContainSingle();
        clearCalls[0].Data!["data"].Should().BeOfType<Dictionary<string, object?>>().Which["tag"].Should().Be("clear_me");
    }


    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SendUnobservedTracked(NotificationService service, INotificationTarget target) =>
        new(service.SendTracked(target, "Garage door is open"));

    [Fact]
    public void UnobservedTrackedHandle_IsNotRetainedByTheService()
    {
        var (haMock, events, _) = CreateFakeHaContext();
        using var service = new NotificationService(haMock.Object);
        var target = service.Target("mobile_app_tomas_iphone");

        var handle = SendUnobservedTracked(service, target);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        handle.IsAlive.Should().BeFalse();
        events.HasObservers.Should().BeFalse();
    }
}
