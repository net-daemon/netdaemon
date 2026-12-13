using NetDaemon.HassModel.Notifications.Internal;

namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// A Home Assistant Companion App notification service (<c>notify.mobile_app_*</c>). Besides plain messages it supports
/// <see cref="NotificationOptions"/>, tags, actions, in-place updates and clearing.
/// </summary>
/// <remarks>
/// A notify group that only forwards to Companion App services also accepts these payloads and can be used as a
/// <see cref="MobileAppTarget"/>; in that case the responding device cannot be resolved to a target.
/// </remarks>
/// <param name="HaContext">The Home Assistant context used to invoke the notify service.</param>
/// <param name="ServiceName">The service name within the <c>notify</c> domain (e.g. <c>mobile_app_tomas_iphone</c>).</param>
/// <param name="DisplayName">Optional human-friendly display name for this target.</param>
public sealed record MobileAppTarget(
    IHaContext HaContext,
    string ServiceName,
    string? DisplayName = null) : INotificationTarget
{
    /// <inheritdoc />
    public string TargetId => $"notify.{ServiceName}";

    /// <inheritdoc />
    public bool Equals(MobileAppTarget? other) =>
        other is not null &&
        string.Equals(ServiceName, other.ServiceName, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override int GetHashCode() =>
        StringComparer.OrdinalIgnoreCase.GetHashCode(ServiceName);

    /// <inheritdoc />
    public void DispatchNotification(string message, string? title) => DispatchNotification(message, title, data: null);

    /// <summary>
    /// Sends a notification with a Companion App <c>data</c> payload.
    /// </summary>
    internal void DispatchNotification(string message, string? title, IReadOnlyDictionary<string, object?>? data)
    {
        ArgumentNullException.ThrowIfNull(HaContext);
        ArgumentException.ThrowIfNullOrEmpty(ServiceName);

        HaContext.CallService("notify", ServiceName, data: NotificationPayloadBuilder.BuildServicePayload(message, title, data));
    }
}
