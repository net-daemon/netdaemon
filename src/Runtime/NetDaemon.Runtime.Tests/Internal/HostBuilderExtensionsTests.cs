using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetDaemon.AppModel;

namespace NetDaemon.Runtime.Tests.Internal;

public class HostBuilderExtensionsTests
{
    private const string AppFolder = "./folder-that-does-not-exist";

    [Fact]
    public void UseNetDaemonAppSettingsOnHostApplicationBuilderBindsNetDaemonSection()
    {
        // ARRANGE
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["NetDaemon:ApplicationConfigurationFolder"] = AppFolder
        });

        // ACT
        builder.UseNetDaemonAppSettings();

        // ASSERT
        // AddAppsFromSource() builds a provider from the service collection while it registers its services,
        // so the section must be bound before the host is built
        using var serviceProvider = builder.Services.BuildServiceProvider();
        serviceProvider.GetRequiredService<IOptions<AppConfigurationLocationSetting>>().Value
            .ApplicationConfigurationFolder.Should().Be(AppFolder);
    }

    [Fact]
    public void UseNetDaemonAppSettingsOnHostBuilderBindsNetDaemonSection()
    {
        // ARRANGE
        // App configuration overrides the appsettings.json that UseNetDaemonAppSettings adds to the host configuration
        var hostBuilder = new HostBuilder()
            .UseNetDaemonAppSettings()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["NetDaemon:ApplicationConfigurationFolder"] = AppFolder
            }));

        // ACT
        using var host = hostBuilder.Build();

        // ASSERT
        host.Services.GetRequiredService<IOptions<AppConfigurationLocationSetting>>().Value
            .ApplicationConfigurationFolder.Should().Be(AppFolder);
    }
}
