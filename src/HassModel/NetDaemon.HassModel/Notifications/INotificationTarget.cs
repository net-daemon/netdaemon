namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Any Home Assistant notification target that can show a plain message: a <c>notify.*</c> entity
/// (invoked via <c>notify.send_message</c>) or a legacy <c>notify.*</c> service.
/// </summary>
/// <remarks>
/// Every target supports <c>message</c> and <c>title</c>, which is all <c>notify.send_message</c> accepts.
/// Tags, actions, updates and clearing need the Home Assistant Companion App and are only available on
/// <see cref="MobileAppTarget"/>, so using them on a target that would reject them does not compile.
/// </remarks>
public interface INotificationTarget
{
    /// <summary>
    /// The Home Assistant context associated with this notification target.
    /// </summary>
    IHaContext HaContext { get; }

    /// <summary>
    /// Stable identifier of this target (e.g. <c>notify.mobile_app_tomas_iphone</c> or <c>notify.tomas_phone</c>).
    /// </summary>
    string TargetId { get; }

    /// <summary>
    /// Optional human-friendly display name for this target.
    /// </summary>
    string? DisplayName => null;

    /// <summary>
    /// Sends a plain notification to this target in Home Assistant.
    /// </summary>
    /// <param name="message">The notification body text.</param>
    /// <param name="title">Optional notification title.</param>
    void DispatchNotification(string message, string? title);
}
