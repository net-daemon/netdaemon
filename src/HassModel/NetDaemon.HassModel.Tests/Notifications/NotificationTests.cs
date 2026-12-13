using System.Reactive.Subjects;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using NetDaemon.HassModel.Entities;
using NetDaemon.HassModel.Notifications;
using NetDaemon.HassModel.Notifications.Internal;

namespace NetDaemon.HassModel.Tests.Notifications;

public class NotificationTests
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

    private static MobileAppTarget Phone(Mock<IHaContext> haMock, string serviceName = "mobile_app_tomas_iphone") =>
        new(haMock.Object, serviceName);

    private static Event CreateHaEvent(string eventType, object data) =>
        new()
        {
            EventType = eventType,
            DataElement = JsonSerializer.SerializeToElement(data)
        };

    private static Dictionary<string, object?> NestedData(DispatchedCall call) =>
        call.Data!["data"].Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>().Subject
            .ToDictionary(kv => kv.Key, kv => kv.Value);

    private static (string Tag, string CorrelationId, Dictionary<string, object?> Data) ExtractTrackedMetadata(DispatchedCall call)
    {
        var data = NestedData(call);
        var tag = data["tag"].Should().BeOfType<string>().Subject;
        var correlationId = data[NotificationPayloadBuilder.CorrelationIdField].Should().BeOfType<string>().Subject;
        return (tag, correlationId, data);
    }

    private static (string Tag, string ActionId, string CorrelationId) ExtractNotificationMetadata(DispatchedCall call, int actionIndex = 0)
    {
        var (tag, correlationId, data) = ExtractTrackedMetadata(call);
        var actions = data["actions"].Should().BeOfType<List<Dictionary<string, object?>>>().Subject;
        var actionId = actions[actionIndex]["action"].Should().BeOfType<string>().Subject;
        return (tag, actionId, correlationId);
    }

    private static (string Tag, string ActionId) ExtractTagAndAction(DispatchedCall call, int actionIndex = 0)
    {
        var (tag, actionId, _) = ExtractNotificationMetadata(call, actionIndex);
        return (tag, actionId);
    }

    private static bool IsClear(DispatchedCall call) => Equals(call.Data!["message"], "clear_notification");

    // ---- Plain messages -------------------------------------------------------------------------------------

    [Fact]
    public void Send_OnNotifyEntityAndLegacyService_SendsMessageAndTitleWithoutData()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        var notifyEntity = new TestNotifyEntity(haMock.Object, "notify.tomas_phone");
        var telegram = new NotificationTarget(haMock.Object, "telegram");

        notifyEntity.Send("Someone is at the door", "Doorbell");
        telegram.Send("Someone is at the door");

        calls.Should().HaveCount(2);
        calls[0].Service.Should().Be("send_message");
        calls[0].Target!.EntityIds.Should().ContainSingle().Which.Should().Be("notify.tomas_phone");
        calls[0].Data.Should().BeEquivalentTo(new Dictionary<string, object?> { ["message"] = "Someone is at the door", ["title"] = "Doorbell" });

        calls[1].Service.Should().Be("telegram");
        calls[1].Data.Should().BeEquivalentTo(new Dictionary<string, object?> { ["message"] = "Someone is at the door" });
    }

    [Fact]
    public void Send_OnMixedTargetList_SendsPlainMessageToEach()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        INotificationTarget[] targets =
        [
            new TestNotifyEntity(haMock.Object, "notify.tomas_phone"),
            new NotificationTarget(haMock.Object, "telegram"),
            Phone(haMock)
        ];

        targets.Send("Garage door is open");

        calls.Select(c => c.Service).Should().Equal("send_message", "telegram", "mobile_app_tomas_iphone");
        calls.Should().OnlyContain(c => !c.Data!.ContainsKey("data"));
    }

    [Fact]
    public void Send_OnEmptyPlainTargetList_DoesNothing()
    {
        var (_, _, calls) = CreateFakeHaContext();

        Array.Empty<INotificationTarget>().Send("Garage door is open");

        calls.Should().BeEmpty();
    }

    // ---- Tagged notifications on mobile apps ----------------------------------------------------------------

    [Fact]
    public void Send_OnMobileApp_WithoutTag_GeneratesTagAndCorrelationId_AndClearDismissesAndCompletes()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        var target = Phone(haMock);

        // The MobileAppTarget overload is selected and returns a handle
        NotificationHandle handle = target.Send("Garage door is open", "Garage");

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
        IsClear(calls[1]).Should().BeTrue();
        NestedData(calls[1])["tag"].Should().Be(tag);
        clearedCompleted.Should().BeTrue();
    }

    [Fact]
    public void Update_KeepsTagCorrelationAndOptions_AndNewOptionsApplyToLaterUpdates()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        var handle = Phone(haMock).Send(
            "Garage door is open",
            options: new NotificationOptions { Tag = "garage_door", Channel = "garage", Sticky = true });

        handle.Tag.Should().Be("garage_door");
        var (_, correlationId, data) = ExtractTrackedMetadata(calls[0]);
        data["channel"].Should().Be("garage");

        // Without options the options of the previous send are kept
        handle.Update("Garage door is still open");
        var (tag1, correlation1, data1) = ExtractTrackedMetadata(calls[1]);
        tag1.Should().Be("garage_door");
        correlation1.Should().Be(correlationId);
        data1["channel"].Should().Be("garage");
        data1["sticky"].Should().Be(true);

        // New options replace them (the tag always stays the handle's tag) and are kept for later updates
        handle.Update("Garage door closed", options: new NotificationOptions { Tag = "something_else", Channel = "info" });
        handle.Update("Garage door closed 5 minutes ago");

        var (tag2, _, data2) = ExtractTrackedMetadata(calls[2]);
        tag2.Should().Be("garage_door");
        data2["channel"].Should().Be("info");
        data2.Should().NotContainKey("sticky");
        ExtractTrackedMetadata(calls[3]).Data["channel"].Should().Be("info");
        calls[3].Data!["message"].Should().Be("Garage door closed 5 minutes ago");
    }

    [Fact]
    public void Cleared_EmitsForOwnCorrelationId_AndIgnoresOtherNotificationsWithSameTag()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var target = Phone(haMock);

        var handle = target.Send("Laundry done", options: new NotificationOptions { Tag = "laundry" });
        var (_, correlationId, _) = ExtractTrackedMetadata(calls[0]);

        var cleared = new List<NotificationCleared>();
        handle.Cleared.Subscribe(cleared.Add);

        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new { tag = "laundry", nd_correlation_id = "other123" }));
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

        // Action events are not relevant for a notification without actions
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = "SOMETHING", tag = "laundry" }));
        cleared.Should().ContainSingle();
    }

    [Fact]
    public void Send_SameTagReused_HandlesOnlyReceiveTheirOwnClearedEvents()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var target = Phone(haMock);
        var options = new NotificationOptions { Tag = "garage" };

        var first = target.Send("Garage door is open", options: options);
        var firstCompleted = false;
        var firstCleared = new List<NotificationCleared>();
        first.Cleared.Subscribe(firstCleared.Add, () => firstCompleted = true);

        var second = target.Send("Garage door closed", options: options);
        var secondCleared = new List<NotificationCleared>();
        second.Cleared.Subscribe(secondCleared.Add);

        // Reusing a tag does not complete the first handle: there is no shared state between calls
        firstCompleted.Should().BeFalse();

        var (_, secondCorrelationId, _) = ExtractTrackedMetadata(calls[1]);
        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new { tag = "garage", nd_correlation_id = secondCorrelationId }));

        firstCleared.Should().BeEmpty();
        secondCleared.Should().ContainSingle();
    }

    [Fact]
    public void Send_OnMobileAppList_DispatchesToAllTargetsWithOneTag_AndClearsAll()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        MobileAppTarget[] phones = [Phone(haMock, "mobile_app_phone_a"), Phone(haMock, "mobile_app_phone_b")];

        var handle = phones.Send("Garage door is open");

        calls.Select(c => c.Service).Should().Equal("mobile_app_phone_a", "mobile_app_phone_b");
        ExtractTrackedMetadata(calls[0]).Tag.Should().Be(handle.Tag);
        ExtractTrackedMetadata(calls[1]).Tag.Should().Be(handle.Tag);

        handle.Clear();

        calls.Skip(2).Select(c => c.Service).Should().Equal("mobile_app_phone_a", "mobile_app_phone_b");
        calls.Skip(2).Should().OnlyContain(c => IsClear(c));
    }

    [Fact]
    public void Send_OnEmptyMobileAppList_Throws()
    {
        var act = () => Array.Empty<MobileAppTarget>().Send("Garage door is open");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Clear_ByTag_SendsClearNotificationToEachTarget()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        MobileAppTarget[] phones = [Phone(haMock, "mobile_app_phone_a"), Phone(haMock, "mobile_app_phone_b")];

        phones.Clear("garage");

        calls.Select(c => c.Service).Should().Equal("mobile_app_phone_a", "mobile_app_phone_b");
        calls.Should().OnlyContain(c => IsClear(c) && Equals(NestedData(c)["tag"], "garage"));
    }

    // ---- AskAsync -------------------------------------------------------------------------------------------

    [Fact]
    public async Task AskAsync_ReturnsSelectedAction_AndHandlesUriImplicitConversion()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var target = new MobileAppTarget(haMock.Object, "mobile_app_tomas_iphone", "Tomas iPhone");

        var askTask = target.AskAsync(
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
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = closeWireId, tag }));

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

        var askTask = Phone(haMock).AskAsync(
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

        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = "REPLY", tag = "alarm_prompt", reply_text = "1234" }));

        var response = await askTask;

        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(AlarmAction.Disarm);
        response.ReplyText.Should().Be("1234");
    }

    [Fact]
    public async Task AskAsync_ActionEventWithoutTag_FallsBackToUniqueWireActionId()
    {
        var (haMock, events, calls) = CreateFakeHaContext();

        var askTask = Phone(haMock).AskAsync("Close garage?", [NotificationAction.Button(GarageAction.Close, "Close")]);

        var (_, wireActionId) = ExtractTagAndAction(calls[0]);
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = wireActionId }));

        var response = await askTask;
        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(GarageAction.Close);
    }

    [Fact]
    public async Task AskAsync_ClearedEvent_ReturnsClearedOutcome()
    {
        var (haMock, events, _) = CreateFakeHaContext();

        var askTask = Phone(haMock).AskAsync(
            "Close garage?",
            [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "garage_clear_test" });

        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new { tag = "garage_clear_test" }));

        var response = await askTask;
        response.Outcome.Should().Be(NotificationOutcome.Cleared);
        response.Tag.Should().Be("garage_clear_test");
    }

    [Fact]
    public async Task AskAsync_TimeoutWithFakeTimeProvider_ReturnsTimedOutAndClearsTargets()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        var fakeTime = new FakeTimeProvider();

        var askTask = Phone(haMock).AskAsync(
            "Close garage?",
            [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "garage_timeout" },
            timeout: TimeSpan.FromMinutes(5),
            timeProvider: fakeTime);

        askTask.IsCompleted.Should().BeFalse();

        fakeTime.Advance(TimeSpan.FromMinutes(5));

        var response = await askTask;
        response.Outcome.Should().Be(NotificationOutcome.TimedOut);
        response.Tag.Should().Be("garage_timeout");

        calls.Should().HaveCount(2);
        calls[1].Service.Should().Be("mobile_app_tomas_iphone");
        IsClear(calls[1]).Should().BeTrue();
        NestedData(calls[1])["tag"].Should().Be("garage_timeout");
    }

    [Fact]
    public async Task AskAsync_AutoClearDisabled_DoesNotClearAfterTimeout()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        var fakeTime = new FakeTimeProvider();

        var askTask = Phone(haMock).AskAsync(
            "Close garage?",
            [NotificationAction.Button(GarageAction.Close, "Close")],
            timeout: TimeSpan.FromMinutes(5),
            autoClear: false,
            timeProvider: fakeTime);

        fakeTime.Advance(TimeSpan.FromMinutes(5));

        (await askTask).Outcome.Should().Be(NotificationOutcome.TimedOut);
        calls.Should().ContainSingle();
    }

    [Fact]
    public async Task AskAsync_InvalidTimeout_ThrowsWithoutSending()
    {
        var (haMock, _, calls) = CreateFakeHaContext();

        var act = () => Phone(haMock).AskAsync("Close garage?", [NotificationAction.Button(GarageAction.Close, "Close")], timeout: TimeSpan.Zero);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
        calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AskAsync_MultiTarget_ResolvesResponderByDeviceName_AndClearsOnlyTheOtherDevice()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var tomas = Phone(haMock, "mobile_app_tomas_iphone");
        var anna = Phone(haMock, "mobile_app_anna_pixel");

        // The Companion App device is only reachable through one of its entities
        var annaDevice = new Device(Mock.Of<IHaRegistryNavigator>()) { Id = "device_anna", Name = "Anna Pixel" };
        haMock.Setup(h => h.GetAllEntities()).Returns([new Entity(haMock.Object, "sensor.anna_pixel_battery")]);
        haMock.Setup(h => h.GetEntityRegistration("sensor.anna_pixel_battery"))
            .Returns(new EntityRegistration { Device = annaDevice });

        var askTask = new[] { tomas, anna }.AskAsync("Garage open", [NotificationAction.Button(GarageAction.Close, "Close")]);

        calls.Select(c => c.Service).Should().Equal("mobile_app_tomas_iphone", "mobile_app_anna_pixel");
        var (tag, closeWireId) = ExtractTagAndAction(calls[0]);
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = closeWireId, tag, device_id = "device_anna" }));

        var response = await askTask;

        response.RespondedTarget.Should().Be(anna);
        calls.Should().HaveCount(3);
        calls[2].Service.Should().Be("mobile_app_tomas_iphone");
        IsClear(calls[2]).Should().BeTrue();
    }

    [Fact]
    public async Task AskAsync_MultiTargetSticky_AlsoClearsTheRespondingDevice()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        MobileAppTarget[] phones = [Phone(haMock, "mobile_app_phone_a"), Phone(haMock, "mobile_app_phone_b")];

        var askTask = phones.AskAsync(
            "Garage open",
            [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Sticky = true });

        var (tag, closeWireId) = ExtractTagAndAction(calls[0]);
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = closeWireId, tag }));
        await askTask;

        calls.Skip(2).Select(c => c.Service).Should().Equal("mobile_app_phone_a", "mobile_app_phone_b");
        calls.Skip(2).Should().OnlyContain(c => IsClear(c));
    }

    [Fact]
    public async Task AskAsync_SameTagReused_EachAskOnlyReceivesItsOwnResponses()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var target = Phone(haMock);

        var firstAsk = target.AskAsync(
            "First prompt",
            [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "reused_tag" },
            autoClear: false);

        var secondAsk = target.AskAsync(
            "Updated prompt",
            [NotificationAction.Button(GarageAction.Snooze, "Snooze")],
            options: new NotificationOptions { Tag = "reused_tag" },
            autoClear: false);

        // Reusing a tag does not cancel the first ask: there is no shared state between calls
        firstAsk.IsCompleted.Should().BeFalse();

        var (tag, snoozeWireId) = ExtractTagAndAction(calls[1]);
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = snoozeWireId, tag }));

        var secondResponse = await secondAsk;
        secondResponse.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        secondResponse.Action.Should().Be(GarageAction.Snooze);
        firstAsk.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task AskAsync_DelayedReplyFromEarlierNotificationWithSameTag_IsIgnoredByNewNotification()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var target = Phone(haMock);
        var options = new NotificationOptions { Tag = "shared_pin_tag" };

        var firstAsk = target.AskAsync("First PIN prompt", [NotificationAction.TextInput(AlarmAction.Disarm, "Disarm")], options: options, autoClear: false);
        var secondAsk = target.AskAsync("Second PIN prompt", [NotificationAction.TextInput(AlarmAction.Disarm, "Disarm")], options: options, autoClear: false);

        var (_, _, firstCorrelationId) = ExtractNotificationMetadata(calls[0]);
        var (_, _, secondCorrelationId) = ExtractNotificationMetadata(calls[1]);
        firstCorrelationId.Should().NotBe(secondCorrelationId);

        // Delayed REPLY from the first notification arrives after replacement -> only the first ask receives it
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = "REPLY",
            tag = "shared_pin_tag",
            nd_correlation_id = firstCorrelationId,
            reply_text = "stale-pin"
        }));

        secondAsk.IsCompleted.Should().BeFalse();
        (await firstAsk).ReplyText.Should().Be("stale-pin");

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
    public async Task AskAsync_DelayedClearedEventFromEarlierNotificationWithSameTag_IsIgnoredByNewNotification()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var target = Phone(haMock);
        var options = new NotificationOptions { Tag = "shared_clear_tag" };

        var firstAsk = target.AskAsync("First prompt", [NotificationAction.Button(GarageAction.Close, "Close")], options: options, autoClear: false);
        var secondAsk = target.AskAsync("Second prompt", [NotificationAction.Button(GarageAction.Close, "Close")], options: options, autoClear: false);

        var (_, _, firstCorrelationId) = ExtractNotificationMetadata(calls[0]);
        var (_, secondActionId, secondCorrelationId) = ExtractNotificationMetadata(calls[1]);

        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new { tag = "shared_clear_tag", nd_correlation_id = firstCorrelationId }));

        secondAsk.IsCompleted.Should().BeFalse();
        (await firstAsk).Outcome.Should().Be(NotificationOutcome.Cleared);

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
    public async Task AskAsync_TwoAppsWithSameExplicitTag_DoNotCrossDeliverButtonsReplyOrClearedEvents()
    {
        // Two apps, each with its own IHaContext, listening to the same Home Assistant event stream
        var (haMockA, events, calls) = CreateFakeHaContext();
        var haMockB = new Mock<IHaContext>();
        haMockB.SetupGet(h => h.Events).Returns(events);
        haMockB.Setup(h => h.CallService(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<ServiceTarget?>(), It.IsAny<object?>()))
            .Callback<string, string, ServiceTarget?, object?>((domain, service, target, data) =>
                calls.Add(new DispatchedCall(domain, service, target, data as Dictionary<string, object?>)));

        var options = new NotificationOptions { Tag = "colliding_tag" };
        NotificationActionItem<AlarmAction>[] actionsA = [NotificationAction.TextInput(AlarmAction.Disarm, "Reply A"), NotificationAction.Button(AlarmAction.KeepArmed, "Keep A")];
        NotificationActionItem<AlarmAction>[] actionsB = [NotificationAction.TextInput(AlarmAction.Disarm, "Reply B"), NotificationAction.Button(AlarmAction.KeepArmed, "Keep B")];

        var appAAsk = Phone(haMockA).AskAsync("App A prompt", actionsA, options: options, autoClear: false);
        var appBAsk = Phone(haMockB).AskAsync("App B prompt", actionsB, options: options, autoClear: false);

        var (_, appAButtonId, appACorrelationId) = ExtractNotificationMetadata(calls[0], actionIndex: 1);
        var (_, _, appBCorrelationId) = ExtractNotificationMetadata(calls[1], actionIndex: 1);
        appACorrelationId.Should().NotBe(appBCorrelationId);

        events.OnNext(CreateHaEvent("mobile_app_notification_action", new
        {
            action = "REPLY",
            tag = "colliding_tag",
            nd_correlation_id = appBCorrelationId,
            reply_text = "for-app-b"
        }));

        (await appBAsk).ReplyText.Should().Be("for-app-b");
        appAAsk.IsCompleted.Should().BeFalse();

        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new { tag = "colliding_tag", nd_correlation_id = appBCorrelationId }));
        appAAsk.IsCompleted.Should().BeFalse();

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

    [Fact]
    public async Task AskAsync_ResponseEmittedWhileSending_IsNotMissed()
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

        var response = await Phone(haMock).AskAsync(
            "Close the garage?",
            [NotificationAction.Button(GarageAction.Close, "Close")],
            timeout: TimeSpan.FromSeconds(5));

        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(GarageAction.Close);
    }

    [Fact]
    public async Task AskAsync_CancellationToken_ThrowsWithoutClearing()
    {
        var (haMock, _, calls) = CreateFakeHaContext();
        using var cts = new CancellationTokenSource();

        var askTask = Phone(haMock).AskAsync("Close garage?", [NotificationAction.Button(GarageAction.Close, "Close")], cancellationToken: cts.Token);
        await cts.CancelAsync();

        await FluentActions.Awaiting(() => askTask).Should().ThrowAsync<OperationCanceledException>();
        calls.Should().ContainSingle();
    }

    [Fact]
    public async Task AskConfirmationAsync_ReturnsTrueFalseAndNullAppropriately()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var fakeTime = new FakeTimeProvider();
        var target = Phone(haMock);

        var confirmTask = target.AskConfirmationAsync("Arm alarm?", "Security");
        var (tag1, yesId) = ExtractTagAndAction(calls[0], actionIndex: 0);
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = yesId, tag = tag1 }));
        (await confirmTask).Should().BeTrue();

        var cancelTask = target.AskConfirmationAsync("Arm alarm?", "Security");
        var (tag2, noId) = ExtractTagAndAction(calls[1], actionIndex: 1);
        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = noId, tag = tag2 }));
        (await cancelTask).Should().BeFalse();

        var timeoutTask = target.AskConfirmationAsync("Arm alarm?", timeout: TimeSpan.FromSeconds(30), timeProvider: fakeTime);
        fakeTime.Advance(TimeSpan.FromSeconds(30));
        (await timeoutTask).Should().BeNull();
    }

    [Fact]
    public async Task AppStop_HaContextEventsComplete_CancelsPendingWaitersWithoutClearing()
    {
        var (haMock, events, calls) = CreateFakeHaContext();

        var askTask = Phone(haMock).AskAsync(
            "Close the garage?",
            [NotificationAction.Button(GarageAction.Close, "Close")],
            options: new NotificationOptions { Tag = "garage" });

        // The app-scoped IHaContext completes its Events stream when the app stops
        events.OnCompleted();

        (await askTask).Outcome.Should().Be(NotificationOutcome.Cancelled);
        calls.Should().NotContain(c => IsClear(c));
    }

    // ---- SendActionable and handle lifetime -----------------------------------------------------------------

    [Fact]
    public void SendActionable_SupportsMultipleResponsesUpdateAndClear()
    {
        var (haMock, events, calls) = CreateFakeHaContext();

        var handle = Phone(haMock).SendActionable(
            "Washing machine finished",
            [
                NotificationAction.Button(GarageAction.Snooze, "Snooze"),
                NotificationAction.Button(GarageAction.Close, "Done")
            ],
            options: new NotificationOptions { Tag = "washer", Sticky = true });

        var received = new List<NotificationResponse<GarageAction>>();
        var completed = false;
        handle.Responses.Subscribe(received.Add, () => completed = true);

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

        // The update keeps the actions and the original options
        calls[1].Data!["message"].Should().Be("Still waiting to unload");
        var updated = NestedData(calls[1]);
        updated["actions"].Should().BeOfType<List<Dictionary<string, object?>>>().Which.Should().HaveCount(2);
        updated["sticky"].Should().Be(true);
        IsClear(calls[2]).Should().BeTrue();
    }

    [Fact]
    public void SendActionable_ClearedEvent_EmitsOnBothResponsesAndCleared()
    {
        var (haMock, events, calls) = CreateFakeHaContext();

        var handle = Phone(haMock).SendActionable(
            "Washing machine finished",
            [NotificationAction.Button(GarageAction.Close, "Done")],
            options: new NotificationOptions { Tag = "washer" });

        NotificationHandle baseHandle = handle;
        var responses = new List<NotificationResponse<GarageAction>>();
        var cleared = new List<NotificationCleared>();
        handle.Responses.Subscribe(responses.Add);
        baseHandle.Cleared.Subscribe(cleared.Add);

        var (_, _, correlationId) = ExtractNotificationMetadata(calls[0]);
        events.OnNext(CreateHaEvent("mobile_app_notification_cleared", new { tag = "washer", nd_correlation_id = correlationId }));

        responses.Should().ContainSingle().Which.Outcome.Should().Be(NotificationOutcome.Cleared);
        cleared.Should().ContainSingle().Which.Tag.Should().Be("washer");
    }

    [Fact]
    public void SendActionable_WithoutActions_ThrowsWithoutSending()
    {
        var (haMock, _, calls) = CreateFakeHaContext();

        var act = () => Phone(haMock).SendActionable("Washing machine finished", Array.Empty<NotificationActionItem<GarageAction>>());

        act.Should().Throw<ArgumentException>();
        calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ClearedHandle_StreamsCompleteImmediately_AndWaitReturnsCancelled()
    {
        var (haMock, events, _) = CreateFakeHaContext();

        var handle = Phone(haMock).SendActionable("Washing machine finished", [NotificationAction.Button(GarageAction.Close, "Done")]);
        handle.Clear();

        var completed = false;
        handle.Responses.Subscribe(_ => { }, () => completed = true);
        completed.Should().BeTrue();

        (await handle.WaitForResponseAsync()).Outcome.Should().Be(NotificationOutcome.Cancelled);
        events.HasObservers.Should().BeFalse();
    }

    [Fact]
    public void AppStop_HaContextEventsComplete_CompletesHandleStreams()
    {
        var (haMock, events, calls) = CreateFakeHaContext();

        var handle = Phone(haMock).Send("Garage door is open", options: new NotificationOptions { Tag = "garage" });
        var completed = false;
        handle.Cleared.Subscribe(_ => { }, () => completed = true);

        events.OnCompleted();

        completed.Should().BeTrue();
        calls.Should().NotContain(c => IsClear(c));
    }

    [Fact]
    public void HaEvents_AreOnlySubscribedWhileAHandleIsObserved()
    {
        var (haMock, events, _) = CreateFakeHaContext();
        var target = Phone(haMock);
        NotificationActionItem<GarageAction>[] actions = [NotificationAction.Button(GarageAction.Close, "Done")];

        var first = target.SendActionable("First", actions);
        var second = target.SendActionable("Second", actions);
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
    private static (WeakReference Actionable, WeakReference Tracked) SendUnobserved(MobileAppTarget target) =>
        (new(target.SendActionable("Washing machine finished", [NotificationAction.Button(GarageAction.Close, "Done")])),
         new(target.Send("Garage door is open")));

    [Fact]
    public void UnobservedHandles_AreNotRetained_AndCanBeGarbageCollected()
    {
        var (haMock, events, _) = CreateFakeHaContext();

        var (actionable, tracked) = SendUnobserved(Phone(haMock));

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        actionable.IsAlive.Should().BeFalse();
        tracked.IsAlive.Should().BeFalse();
        events.HasObservers.Should().BeFalse();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (string Tag, string ActionId, string CorrelationId) SendAndObserveWithoutKeepingHandle(
        MobileAppTarget target, List<DispatchedCall> calls, List<NotificationResponse<GarageAction>> received)
    {
        target.SendActionable("Laundry done", [NotificationAction.Button(GarageAction.Close, "Done")])
            .Responses.Subscribe(received.Add);
        return ExtractNotificationMetadata(calls[^1]);
    }

    [Fact]
    public void ObservedHandle_KeepsWorkingAfterCallerDropsTheHandle()
    {
        var (haMock, events, calls) = CreateFakeHaContext();
        var received = new List<NotificationResponse<GarageAction>>();

        var (tag, actionId, correlationId) = SendAndObserveWithoutKeepingHandle(Phone(haMock), calls, received);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        events.OnNext(CreateHaEvent("mobile_app_notification_action", new { action = actionId, tag, nd_correlation_id = correlationId }));

        received.Should().ContainSingle().Which.Action.Should().Be(GarageAction.Close);
    }
}
