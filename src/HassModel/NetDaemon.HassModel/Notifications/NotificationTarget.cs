using NetDaemon.HassModel.Notifications.Internal;

namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// A legacy Home Assistant <c>notify.*</c> service that is not a Companion App device, such as a notify group,
/// Telegram or SMTP. Supports plain messages only; use <see cref="MobileAppTarget"/> for <c>notify.mobile_app_*</c>.
/// </summary>
/// <param name="HaContext">The Home Assistant context used to invoke the notify service.</param>
/// <param name="ServiceName">The service name within the <c>notify</c> domain (without the <c>notify.</c> prefix).</param>
/// <param name="DisplayName">Optional human-friendly display name for this target.</param>
public sealed record NotificationTarget(
    IHaContext HaContext,
    string ServiceName,
    string? DisplayName = null) : INotificationTarget
{
    /// <inheritdoc />
    public string TargetId => $"notify.{ServiceName}";

    /// <inheritdoc />
    public bool Equals(NotificationTarget? other) =>
        other is not null &&
        string.Equals(ServiceName, other.ServiceName, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override int GetHashCode() =>
        StringComparer.OrdinalIgnoreCase.GetHashCode(ServiceName);

    /// <inheritdoc />
    public void DispatchNotification(string message, string? title)
    {
        ArgumentNullException.ThrowIfNull(HaContext);
        ArgumentException.ThrowIfNullOrEmpty(ServiceName);

        HaContext.CallService("notify", ServiceName, data: NotificationPayloadBuilder.BuildServicePayload(message, title, data: null));
    }
}
