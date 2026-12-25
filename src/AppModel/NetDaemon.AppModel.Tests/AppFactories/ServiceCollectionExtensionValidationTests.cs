using NetDaemon.AppModel.Tests.Helpers;

namespace NetDaemon.AppModel.Tests.AppFactories;

public class ServiceCollectionExtensionValidationTests
{
    [Theory]
    [InlineData("NoParameter", "Apps.ServiceCollectionRegister.RegisterWithoutParameter")]
    [InlineData("WrongParameter", "Apps.ServiceCollectionRegister.RegisterWithWrongParameter")]
    public void AddAppsFromSourceRejectsServiceCollectionExtensionWithInvalidParameters(string fixture, string methodName)
    {
        // ARRANGE
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddFakeOptions($"DynamicWithInvalidServiceCollectionExtension/{fixture}");

        // ACT
        var act = () => serviceCollection.AddAppsFromSource();

        // ASSERT
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*exactly one parameter of type IServiceCollection*")
            .WithMessage($"*{methodName}*");
    }
}
