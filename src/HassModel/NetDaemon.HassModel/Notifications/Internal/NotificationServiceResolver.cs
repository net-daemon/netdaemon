using System.Runtime.CompilerServices;

namespace NetDaemon.HassModel.Notifications.Internal;

internal static class NotificationServiceResolver
{
    private static readonly ConditionalWeakTable<IHaContext, NotificationService> FallbackServices = new();

    public static INotificationService Resolve(IHaContext haContext)
    {
        ArgumentNullException.ThrowIfNull(haContext);

        if (haContext is INotificationServiceProvider provider)
        {
            return provider.NotificationService;
        }

        return FallbackServices.GetValue(
            haContext,
            static ctx => new NotificationService(ctx, haRegistry: null, timeProvider: null, logger: null));
    }
}
