using NetDaemon.AppModel;
namespace Apps;

public static class ServiceCollectionRegister
{
    [ServiceCollectionExtension]
    public static void RegisterWithWrongParameter(string services)
    {
    }
}
