using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text.Json;
using FluentAssertions;
using FluentAssertions.Extensions;
using Microsoft.Extensions.DependencyInjection;
using NetDaemon.Client;
using NetDaemon.Client.HomeAssistant.Extensions;
using NetDaemon.HassModel;
using NetDaemon.HassModel.CodeGenerator;
using NetDaemon.HassModel.CodeGenerator.Model;
using NetDaemon.HassModel.Notifications;
using NetDaemon.Tests.Integration.Helpers;
using Xunit;

namespace NetDaemon.Tests.Integration;

public class NotificationIntegrationTests(HomeAssistantLifetime homeAssistantLifetime)
    : NetDaemonIntegrationBase(homeAssistantLifetime)
{
    private enum GarageIntegrationAction
    {
        Close,
        Ignore
    }

    private enum AlarmIntegrationAction
    {
        Disarm,
        KeepArmed
    }

    [Fact]
    public async Task ActionableNotification_AskAsync_RoundTripsThroughHomeAssistantAndAutoClears()
    {
        var haContext = Services.GetRequiredService<IHaContext>();
        var notificationService = Services.GetRequiredService<INotificationService>();

        var phone1 = notificationService.Target("mobile_app_test_phone_1", "Test Phone 1");
        var phone2 = notificationService.Target("mobile_app_test_phone_2", "Test Phone 2");
        var tag = $"nd_integration_ask_{Guid.NewGuid():N}";

        // Watch for the follow-up clear_notification call_service event on Home Assistant's event bus
        var clearEventTask = haContext.Events
            .Where(e => IsNotifyCallService(e, "mobile_app_test_phone_2", out var serviceData) &&
                        TryGetString(serviceData, "message") == "clear_notification" &&
                        TryGetNestedTag(serviceData) == tag)
            .FirstAsync()
            .ToTask();

        // Simulate a companion app device reacting to the dispatched notification on HA's event bus
        using var simulatedPhone = haContext.Events
            .Where(e => IsNotifyCallService(e, "mobile_app_test_phone_1", out var serviceData) &&
                        TryGetNestedTag(serviceData) == tag &&
                        TryGetString(serviceData, "message") != "clear_notification")
            .Take(1)
            .Subscribe(e =>
            {
                var serviceData = e.DataElement!.Value.GetProperty("service_data");
                var wireActionId = serviceData.GetProperty("data").GetProperty("actions")[0].GetProperty("action").GetString()!;

                haContext.SendEvent("mobile_app_notification_action", new
                {
                    action = wireActionId,
                    tag
                });
            });

        var askTask = new INotificationTarget[] { phone1, phone2 }.AskAsync(
            message: "Garage door is open",
            actions:
            [
                NotificationAction.Button(GarageIntegrationAction.Close, "Close now", destructive: true),
                NotificationAction.Button(GarageIntegrationAction.Ignore, "Leave open")
            ],
            title: "Integration test",
            options: new NotificationOptions
            {
                Tag = tag,
                AutoClearOnComplete = true
            },
            timeout: TimeSpan.FromSeconds(10));

        var response = (await FluentAssertions.FluentActions.Awaiting(() => askTask)
            .Should().CompleteWithinAsync(10.Seconds())).Subject;

        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(GarageIntegrationAction.Close);
        response.Tag.Should().Be(tag);

        // Verify Home Assistant received the automatic clear_notification for the second device
        await FluentAssertions.FluentActions.Awaiting(() => clearEventTask)
            .Should().CompleteWithinAsync(5.Seconds());
    }

    [Fact]
    public async Task ActionableNotification_TextInputReply_RoundTripsReplyTextThroughHomeAssistant()
    {
        var haContext = Services.GetRequiredService<IHaContext>();
        var notificationService = Services.GetRequiredService<INotificationService>();
        var phone1 = notificationService.Target("mobile_app_test_phone_1", "Test Phone 1");
        var tag = $"nd_integration_reply_{Guid.NewGuid():N}";

        using var simulatedPhone = haContext.Events
            .Where(e => IsNotifyCallService(e, "mobile_app_test_phone_1", out var serviceData) &&
                        TryGetNestedTag(serviceData) == tag &&
                        TryGetString(serviceData, "message") != "clear_notification")
            .Take(1)
            .Subscribe(e =>
            {
                var serviceData = e.DataElement!.Value.GetProperty("service_data");
                var wireActionId = serviceData.GetProperty("data").GetProperty("actions")[0].GetProperty("action").GetString()!;
                wireActionId.Should().Be("REPLY");

                haContext.SendEvent("mobile_app_notification_action", new
                {
                    action = wireActionId,
                    tag,
                    reply_text = "9876"
                });
            });

        var askTask = phone1.AskAsync(
            message: "Enter PIN",
            actions:
            [
                NotificationAction.TextInput(AlarmIntegrationAction.Disarm, "Disarm", placeholder: "PIN"),
                NotificationAction.Button(AlarmIntegrationAction.KeepArmed, "Keep armed")
            ],
            options: new NotificationOptions { Tag = tag },
            timeout: TimeSpan.FromSeconds(10));

        var response = (await FluentAssertions.FluentActions.Awaiting(() => askTask)
            .Should().CompleteWithinAsync(10.Seconds())).Subject;

        response.Outcome.Should().Be(NotificationOutcome.ActionSelected);
        response.Action.Should().Be(AlarmIntegrationAction.Disarm);
        response.ReplyText.Should().Be("9876");
    }

    [Fact]
    public async Task ActionableNotification_ClearedEvent_ReturnsClearedOutcome()
    {
        var haContext = Services.GetRequiredService<IHaContext>();
        var notificationService = Services.GetRequiredService<INotificationService>();
        var phone1 = notificationService.Target("mobile_app_test_phone_1", "Test Phone 1");
        var tag = $"nd_integration_cleared_{Guid.NewGuid():N}";

        using var simulatedPhone = haContext.Events
            .Where(e => IsNotifyCallService(e, "mobile_app_test_phone_1", out var serviceData) &&
                        TryGetNestedTag(serviceData) == tag)
            .Take(1)
            .Subscribe(_ =>
            {
                haContext.SendEvent("mobile_app_notification_cleared", new { tag });
            });

        var askTask = phone1.AskAsync(
            message: "Dismiss me",
            actions: [NotificationAction.Button(GarageIntegrationAction.Close, "Close")],
            options: new NotificationOptions { Tag = tag },
            timeout: TimeSpan.FromSeconds(10));

        var response = (await FluentAssertions.FluentActions.Awaiting(() => askTask)
            .Should().CompleteWithinAsync(10.Seconds())).Subject;

        response.Outcome.Should().Be(NotificationOutcome.Cleared);
        response.Tag.Should().Be(tag);
    }

    [Fact]
    public async Task Codegen_GeneratesNotificationTargetsFromLiveHomeAssistantServices()
    {
        var haConnection = Services.GetRequiredService<IHomeAssistantConnection>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var element = await haConnection.GetServicesAsync(cts.Token).ConfigureAwait(false)
                      ?? throw new InvalidOperationException("Failed to get services");

        var serviceDomains = ServiceMetaDataParser.Parse(element, out var errors);
        errors.Should().BeEmpty();

        var generatedTypes = Generator.GenerateTypes([], serviceDomains);
        var generatedCode = Generator.BuildCompilationUnit("IntegrationGenerated", generatedTypes).ToString();

        generatedCode.Should().Contain("public sealed partial class NotificationTargets");
        generatedCode.Should().Contain("public NotificationTarget TestPhone1 => new(_haContext, \"mobile_app_test_phone_1\", \"Test Phone 1\");");
        generatedCode.Should().Contain("public NotificationTarget TestPhone2 => new(_haContext, \"mobile_app_test_phone_2\", \"Test Phone 2\");");
        generatedCode.Should().Contain("public IReadOnlyList<NotificationTarget> MobileApps => [TestPhone1, TestPhone2];");
    }

    private static bool IsNotifyCallService(Event haEvent, string expectedService, out JsonElement serviceData)
    {
        serviceData = default;
        if (!string.Equals(haEvent.EventType, "call_service", StringComparison.Ordinal) ||
            haEvent.DataElement is not { ValueKind: JsonValueKind.Object } root)
        {
            return false;
        }

        if (TryGetString(root, "domain") != "notify" ||
            TryGetString(root, "service") != expectedService)
        {
            return false;
        }

        return root.TryGetProperty("service_data", out serviceData) &&
               serviceData.ValueKind == JsonValueKind.Object;
    }

    private static string? TryGetString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static string? TryGetNestedTag(JsonElement serviceData) =>
        serviceData.TryGetProperty("data", out var nested) && nested.ValueKind == JsonValueKind.Object
            ? TryGetString(nested, "tag")
            : null;
}
