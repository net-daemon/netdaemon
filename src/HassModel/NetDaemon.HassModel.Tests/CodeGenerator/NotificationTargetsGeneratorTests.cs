using System.Runtime.Loader;
using Microsoft.Extensions.DependencyInjection;
using NetDaemon.Client.HomeAssistant.Model;
using NetDaemon.HassModel.CodeGenerator;
using NetDaemon.HassModel.CodeGenerator.Model;
using NetDaemon.HassModel.Entities;
using NetDaemon.HassModel.Notifications;

namespace NetDaemon.HassModel.Tests.CodeGenerator;

public class NotificationTargetsGeneratorTests
{
    private readonly CodeGenerationSettings _settings = new() { Namespace = "HomeAssistantGenerated" };

    [Fact]
    public void GeneratesNotificationTargets_WithMobileAppStrippingCollisionHandlingAndNotifyEntities()
    {
        var states = new HassState[]
        {
            new() { EntityId = "notify.tomas_phone", Attributes = new Dictionary<string, object> { ["friendly_name"] = "Tomas Phone" } },
            new() { EntityId = "camera.garage" }
        };

        var services = new HassServiceDomain[]
        {
            new()
            {
                Domain = "notify",
                Services =
                [
                    new() { Service = "persistent_notification" },
                    new() { Service = "send_message" },
                    new() { Service = "mobile_app_tomas_iphone" },
                    new() { Service = "mobile_app_anna_pixel" },
                    new() { Service = "family_phones" },
                    // Collision: both notify.tablet and notify.mobile_app_tablet exist
                    new() { Service = "tablet" },
                    new() { Service = "mobile_app_tablet" }
                ]
            }
        };

        var generatedCode = CodeGenTestHelper.GenerateCompilationUnit(_settings, states, services).ToString();

        // No unnecessary INotificationTargets interface
        generatedCode.Should().NotContain("interface INotificationTargets");

        // Concrete partial NotificationTargets registered as Transient
        generatedCode.Should().Contain("public sealed partial class NotificationTargets");
        generatedCode.Should().Contain("serviceCollection.AddTransient<NotificationTargets>();");

        // Excluded services must not become targets inside NotificationTargets (while NotifyServices remains untouched)
        var notificationTargetsBlock = generatedCode[generatedCode.IndexOf("public sealed partial class NotificationTargets", StringComparison.Ordinal)..];
        notificationTargetsBlock.Should().NotContain("PersistentNotification");
        notificationTargetsBlock.Should().NotContain("SendMessage");

        // Mobile app targets with stripped prefix and collision resolution
        generatedCode.Should().Contain("public MobileAppTarget TomasIphone => new(_haContext, \"mobile_app_tomas_iphone\", \"Tomas Iphone\");");
        generatedCode.Should().Contain("public MobileAppTarget AnnaPixel => new(_haContext, \"mobile_app_anna_pixel\", \"Anna Pixel\");");
        generatedCode.Should().Contain("public NotificationTarget FamilyPhones => new(_haContext, \"family_phones\", \"Family Phones\");");
        generatedCode.Should().Contain("public NotificationTarget Tablet => new(_haContext, \"tablet\", \"Tablet\");");
        generatedCode.Should().Contain("public MobileAppTarget MobileAppTablet => new(_haContext, \"mobile_app_tablet\", \"Tablet\");");
        generatedCode.Should().Contain("public IReadOnlyList<MobileAppTarget> MobileApps => [AnnaPixel, MobileAppTablet, TomasIphone];");

        // NotifyEntity implements INotifyEntityCore and INotificationTarget
        generatedCode.Should().Contain("public partial record NotifyEntity : Entity<NotifyEntity, EntityState<NotifyAttributes>, NotifyAttributes>, INotifyEntityCore, INotificationTarget");
        generatedCode.Should().Contain("void INotificationTarget.DispatchNotification(string message, string? title) => NotificationTargetExtensions.AsNotificationTarget(this).DispatchNotification(message, title);");

        // Verify generated code compiles and works seamlessly with a realistic user app
        var appCode = """
            using System;
            using System.Threading.Tasks;
            using HomeAssistantGenerated;
            using NetDaemon.HassModel;
            using NetDaemon.HassModel.Notifications;
            using NetDaemon.HassModel.Tests.CodeGenerator;

            namespace TestApp;

            public enum GarageAction { Close, Ignore }

            [NetDaemonTestApp]
            public sealed class SampleNotificationApp
            {
                public SampleNotificationApp(Entities entities, NotificationTargets targets)
                {
                    entities.Notify.TomasPhone.Send("Doorbell", "Front door");
                    targets.FamilyPhones.Send("Plain message");
                    new INotificationTarget[] { entities.Notify.TomasPhone, targets.FamilyPhones, targets.TomasIphone }.Send("Mixed");
                    NotificationHandle handle = targets.TomasIphone.Send("Hello", "Test");
                    handle.Clear();
                    targets.MobileApps.Send("Broadcast", options: new NotificationOptions { Channel = "info" });
                    _ = targets.TomasIphone.AskAsync(
                        "Garage open",
                        [
                            NotificationAction.Button(GarageAction.Close, "Close"),
                            NotificationAction.OpenUri("Camera", "/lovelace/cameras")
                        ],
                        options: new NotificationOptions { Camera = entities.Camera.Garage });
                }
            }
            """;

        CodeGenTestHelper.AssertCodeCompiles(generatedCode, appCode);
    }

    [Fact]
    public void GeneratesEmptyNotificationTargets_WhenNoLegacyNotifyServicesExist()
    {
        var states = new HassState[]
        {
            new() { EntityId = "light.kitchen" }
        };

        var generatedCode = CodeGenTestHelper.GenerateCompilationUnit(_settings, states, []).ToString();

        generatedCode.Should().Contain("public sealed partial class NotificationTargets");
        generatedCode.Should().Contain("public IReadOnlyList<MobileAppTarget> MobileApps => [];");
        generatedCode.Should().Contain("serviceCollection.AddTransient<NotificationTargets>();");

        CodeGenTestHelper.AssertCodeCompiles(generatedCode, string.Empty);
    }

    [Fact]
    public void RunApp_CanInjectGeneratedNotificationTargetsAndNotifyEntityViaDi()
    {
        var states = new HassState[]
        {
            new() { EntityId = "notify.tomas_phone" }
        };

        var services = new HassServiceDomain[]
        {
            new()
            {
                Domain = "notify",
                Services = [new() { Service = "mobile_app_tomas_iphone" }]
            }
        };

        var generatedCode = CodeGenTestHelper.GenerateCompilationUnit(_settings, states, services).ToString();

        var appCode = """
            using HomeAssistantGenerated;
            using NetDaemon.HassModel.Notifications;
            using NetDaemon.HassModel.Tests.CodeGenerator;

            namespace TestApp;

            [NetDaemonTestApp]
            public sealed class DiNotificationApp
            {
                public DiNotificationApp(Entities entities, NotificationTargets targets)
                {
                    entities.Notify.TomasPhone.Send("From entity", "Entity Title");
                    targets.TomasIphone.Send("From legacy target", "Legacy Title");
                }
            }
            """;

        var haMock = new Mock<IHaContext>();
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(haMock.Object);

        var alc = new AssemblyLoadContext("NotificationTargetsTest", isCollectible: true);
        try
        {
            CodeGenTestHelper.RunApp(generatedCode, appCode, serviceCollection, alc);
        }
        finally
        {
            alc.Unload();
        }

        haMock.Verify(
            h => h.CallService(
                "notify",
                "send_message",
                It.Is<ServiceTarget?>(t => t != null && t.EntityIds != null && t.EntityIds.Contains("notify.tomas_phone")),
                It.IsAny<object?>()),
            Times.Once);

        haMock.Verify(
            h => h.CallService(
                "notify",
                "mobile_app_tomas_iphone",
                null,
                It.IsAny<object?>()),
            Times.Once);
    }
}
