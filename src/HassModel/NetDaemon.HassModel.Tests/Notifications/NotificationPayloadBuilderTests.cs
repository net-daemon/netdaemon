using Microsoft.Extensions.Logging;
using NetDaemon.HassModel.Entities;
using NetDaemon.HassModel.Notifications;
using NetDaemon.HassModel.Notifications.Internal;

namespace NetDaemon.HassModel.Tests.Notifications;

public class NotificationPayloadBuilderTests
{
    private enum TestAction
    {
        Approve,
        Deny,
        Reply,
        SecondReply
    }

    [Fact]
    public void BuildLegacyServicePayload_OmitsNullTitleAndData()
    {
        var payload = NotificationPayloadBuilder.BuildLegacyServicePayload("Hello", title: null, data: null);

        payload.Should().ContainKey("message").WhoseValue.Should().Be("Hello");
        payload.Should().NotContainKey("title");
        payload.Should().NotContainKey("data");
    }

    [Fact]
    public void BuildEntityServicePayload_OmitsNullDataForGenericNotifyEntities()
    {
        var payload = NotificationPayloadBuilder.BuildEntityServicePayload("Hello", "Greeting", data: null);

        payload.Should().ContainKey("message").WhoseValue.Should().Be("Hello");
        payload.Should().ContainKey("title").WhoseValue.Should().Be("Greeting");
        payload.Should().NotContainKey("data");
    }

    [Fact]
    public void BuildActionableData_SerializesButtonsUriCameraCriticalAndAdditionalData()
    {
        var cameraMock = new Mock<ICameraEntityCore>();
        cameraMock.SetupGet(c => c.EntityId).Returns("camera.garage");

        var options = new NotificationOptions
        {
            Tag = "garage_open",
            Group = "security",
            Camera = cameraMock.Object,
            ClickActionUrl = "/lovelace/security",
            Critical = true,
            CriticalVolume = 0.8,
            Sticky = true,
            Persistent = true,
            AdditionalData = new Dictionary<string, object?>
            {
                ["ledColor"] = "red"
            }
        };

        NotificationActionItem<TestAction>[] actions =
        [
            NotificationAction.Button(TestAction.Approve, "Close", destructive: true, authenticationRequired: true, icon: "sfsymbols:lock"),
            NotificationAction.OpenUri("Open camera", "/lovelace/cameras", icon: "sfsymbols:video")
        ];

        var built = NotificationPayloadBuilder.BuildActionableData("garage_open", "abc12345", actions, options, logger: null);

        built.Tag.Should().Be("garage_open");
        built.Data[NotificationPayloadBuilder.CorrelationIdField].Should().Be("abc12345");
        built.ActionMap.Should().ContainKey("nd:abc12345:0").WhoseValue.Should().Be(TestAction.Approve);
        built.HasSingleTextInput.Should().BeFalse();

        built.Data["tag"].Should().Be("garage_open");
        built.Data["group"].Should().Be("security");
        built.Data["entity_id"].Should().Be("camera.garage");
        built.Data["image"].Should().Be("/api/camera_proxy/camera.garage");
        built.Data["clickAction"].Should().Be("/lovelace/security");
        built.Data["url"].Should().Be("/lovelace/security");
        built.Data["ttl"].Should().Be(0);
        built.Data["priority"].Should().Be("high");
        built.Data["channel"].Should().Be("alarm_stream");
        built.Data["sticky"].Should().Be(true);
        built.Data["persistent"].Should().Be(true);
        built.Data["ledColor"].Should().Be("red");

        var push = built.Data["push"].Should().BeOfType<Dictionary<string, object?>>().Subject;
        push["interruption-level"].Should().Be("critical");
        var sound = push["sound"].Should().BeOfType<Dictionary<string, object?>>().Subject;
        sound["critical"].Should().Be(1);
        sound["volume"].Should().Be(0.8);

        var wireActions = built.Data["actions"].Should().BeOfType<List<Dictionary<string, object?>>>().Subject;
        wireActions.Should().HaveCount(2);

        wireActions[0]["action"].Should().Be("nd:abc12345:0");
        wireActions[0]["title"].Should().Be("Close");
        wireActions[0]["destructive"].Should().Be(true);
        wireActions[0]["authenticationRequired"].Should().Be(true);
        wireActions[0]["icon"].Should().Be("sfsymbols:lock");

        wireActions[1]["action"].Should().Be("URI");
        wireActions[1]["title"].Should().Be("Open camera");
        wireActions[1]["uri"].Should().Be("/lovelace/cameras");
        wireActions[1]["icon"].Should().Be("sfsymbols:video");
    }

    [Fact]
    public void BuildActionableData_SingleTextInput_UsesReplyConventionForCrossPlatformCompatibility()
    {
        NotificationActionItem<TestAction>[] actions =
        [
            NotificationAction.TextInput(TestAction.Reply, "Disarm", placeholder: "Enter PIN", submitButtonTitle: "Send", authenticationRequired: true),
            NotificationAction.Button(TestAction.Deny, "Keep armed")
        ];

        var built = NotificationPayloadBuilder.BuildActionableData("alarm_tag", "corr0001", actions, options: null, logger: null);

        built.HasSingleTextInput.Should().BeTrue();
        built.SingleTextInputKey.Should().Be(TestAction.Reply);
        built.ActionMap["REPLY"].Should().Be(TestAction.Reply);
        built.ActionMap["nd:corr0001:1"].Should().Be(TestAction.Deny);

        var wireActions = built.Data["actions"].Should().BeOfType<List<Dictionary<string, object?>>>().Subject;
        wireActions[0]["action"].Should().Be("REPLY");
        wireActions[0]["behavior"].Should().Be("textInput");
        wireActions[0]["textInputPlaceholder"].Should().Be("Enter PIN");
        wireActions[0]["textInputButtonTitle"].Should().Be("Send");
        wireActions[0]["authenticationRequired"].Should().Be(true);
    }

    [Fact]
    public void BuildActionableData_MultipleTextInputs_UsesUniqueWireIdsAndLogsWarning()
    {
        var loggerMock = new Mock<ILogger>();

        NotificationActionItem<TestAction>[] actions =
        [
            NotificationAction.TextInput(TestAction.Reply, "Reply 1"),
            NotificationAction.TextInput(TestAction.SecondReply, "Reply 2")
        ];

        var built = NotificationPayloadBuilder.BuildActionableData("multi_reply", "corr0002", actions, options: null, loggerMock.Object);

        built.HasSingleTextInput.Should().BeFalse();
        built.ActionMap.Should().ContainKey("nd:corr0002:0").WhoseValue.Should().Be(TestAction.Reply);
        built.ActionMap.Should().ContainKey("nd:corr0002:1").WhoseValue.Should().Be(TestAction.SecondReply);

        loggerMock.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public void BuildActionableData_CustomImageUrlOverridesCameraProxyImage()
    {
        var cameraMock = new Mock<ICameraEntityCore>();
        cameraMock.SetupGet(c => c.EntityId).Returns("camera.front_door");

        var options = new NotificationOptions
        {
            Camera = cameraMock.Object,
            ImageUrl = "/local/custom.jpg"
        };

        NotificationActionItem<TestAction>[] actions = [NotificationAction.Button(TestAction.Approve, "OK")];

        var built = NotificationPayloadBuilder.BuildActionableData("cam_tag", "corr0003", actions, options, logger: null);

        built.Data["entity_id"].Should().Be("camera.front_door");
        built.Data["image"].Should().Be("/local/custom.jpg");
    }
}
