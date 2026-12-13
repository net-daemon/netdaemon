namespace NetDaemon.HassModel.Notifications.Internal;

/// <summary>
/// Adapts a <c>notify.*</c> entity to <see cref="INotificationTarget"/> so it can be mixed with other targets.
/// </summary>
internal sealed record NotifyEntityTarget(INotifyEntityCore Entity) : INotificationTarget
{
    public void DispatchNotification(string message, string? title)
    {
        // notify.send_message only accepts message and title
        var payload = NotificationPayloadBuilder.BuildServicePayload(message, title, data: null);
        Entity.HaContext.CallService("notify", "send_message", ServiceTarget.FromEntity(Entity.EntityId), payload);
    }
}
