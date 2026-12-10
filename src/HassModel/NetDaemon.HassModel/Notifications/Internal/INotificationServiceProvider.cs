namespace NetDaemon.HassModel.Notifications.Internal;

/// <summary>
/// Internal bridge allowing <see cref="AppScopedHaContextProvider"/> (or test fakes) to expose
/// an app-scoped <see cref="INotificationService"/> without modifying the public <see cref="IHaContext"/> interface.
/// </summary>
internal interface INotificationServiceProvider
{
    INotificationService NotificationService { get; }
}
