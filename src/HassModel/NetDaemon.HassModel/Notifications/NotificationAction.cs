namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// Base type for interactive action items attached to an actionable notification.
/// </summary>
/// <typeparam name="TAction">The strongly-typed key type returned when a user selects an action.</typeparam>
public abstract record NotificationActionItem<TAction>
{
    /// <summary>
    /// Implicitly converts a non-generic <see cref="NotificationUriAction"/> to a <see cref="NotificationActionItem{TAction}"/>.
    /// </summary>
    /// <param name="uriAction">The URI action to convert.</param>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Use NotificationAction.OpenUri<TAction>() as the explicit named alternate.")]
    public static implicit operator NotificationActionItem<TAction>(NotificationUriAction uriAction)
    {
        ArgumentNullException.ThrowIfNull(uriAction);
        return new NotificationUriAction<TAction>
        {
            Title = uriAction.Title,
            Uri = uriAction.Uri,
            Icon = uriAction.Icon
        };
    }
}

/// <summary>
/// Represents a typed button or inline text-input action on an actionable notification.
/// </summary>
/// <typeparam name="TAction">The strongly-typed key type returned when this action is selected.</typeparam>
public sealed record NotificationAction<TAction> : NotificationActionItem<TAction>
{
    /// <summary>
    /// The strongly-typed key returned in <see cref="NotificationResponse{TAction}.Action"/> when selected.
    /// </summary>
    public required TAction Key { get; init; }

    /// <summary>
    /// The button label displayed to the user.
    /// </summary>
    public required string Title { get; init; }

    /// <summary>
    /// When <c>true</c>, prompts the user for inline text input (<c>REPLY</c> / <c>behavior: textInput</c>).
    /// </summary>
    public bool IsTextInput { get; init; }

    /// <summary>
    /// Optional placeholder text shown in the inline text input field (iOS).
    /// </summary>
    public string? TextInputPlaceholder { get; init; }

    /// <summary>
    /// Optional submit button label for the inline text input field (iOS).
    /// </summary>
    public string? TextInputButtonTitle { get; init; }

    /// <summary>
    /// Highlights the action as destructive (iOS red text).
    /// </summary>
    public bool Destructive { get; init; }

    /// <summary>
    /// Requires the device to be unlocked before executing the action (iOS).
    /// </summary>
    public bool AuthenticationRequired { get; init; }

    /// <summary>
    /// Optional icon identifier (e.g. <c>sfsymbols:lock.open</c> on iOS).
    /// </summary>
    public string? Icon { get; init; }
}

/// <summary>
/// Represents a URI action button that opens a dashboard view, URL, or app without emitting an action callback.
/// </summary>
public sealed record NotificationUriAction
{
    /// <summary>
    /// The button label displayed to the user.
    /// </summary>
    public required string Title { get; init; }

    /// <summary>
    /// The destination URI, URL, or relative Home Assistant path (e.g. <c>/lovelace/cameras</c>).
    /// </summary>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Home Assistant Companion App accepts relative dashboard paths and custom app URI schemes.")]
    public required string Uri { get; init; }

    /// <summary>
    /// Optional icon identifier (e.g. <c>sfsymbols:video</c> on iOS).
    /// </summary>
    public string? Icon { get; init; }
}

/// <summary>
/// Represents a URI action button typed for inclusion alongside <see cref="NotificationAction{TAction}"/> items.
/// </summary>
/// <typeparam name="TAction">The action key type of the enclosing notification.</typeparam>
public sealed record NotificationUriAction<TAction> : NotificationActionItem<TAction>
{
    /// <summary>
    /// The button label displayed to the user.
    /// </summary>
    public required string Title { get; init; }

    /// <summary>
    /// The destination URI, URL, or relative Home Assistant path (e.g. <c>/lovelace/cameras</c>).
    /// </summary>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Home Assistant Companion App accepts relative dashboard paths and custom app URI schemes.")]
    public required string Uri { get; init; }

    /// <summary>
    /// Optional icon identifier (e.g. <c>sfsymbols:video</c> on iOS).
    /// </summary>
    public string? Icon { get; init; }
}

/// <summary>
/// Factory methods for creating strongly-typed notification actions.
/// </summary>
public static class NotificationAction
{
    /// <summary>
    /// Creates a standard clickable button action.
    /// </summary>
    /// <typeparam name="TAction">The strongly-typed key type.</typeparam>
    /// <param name="key">The key returned when this button is tapped.</param>
    /// <param name="title">The button label shown to the user.</param>
    /// <param name="destructive">Highlights the button as destructive (iOS).</param>
    /// <param name="authenticationRequired">Requires device unlock before firing the action (iOS).</param>
    /// <param name="icon">Optional icon identifier.</param>
    public static NotificationAction<TAction> Button<TAction>(
        TAction key,
        string title,
        bool destructive = false,
        bool authenticationRequired = false,
        string? icon = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        return new NotificationAction<TAction>
        {
            Key = key,
            Title = title,
            Destructive = destructive,
            AuthenticationRequired = authenticationRequired,
            Icon = icon
        };
    }

    /// <summary>
    /// Creates an inline text-input action (<c>REPLY</c> / <c>behavior: textInput</c>).
    /// </summary>
    /// <remarks>
    /// Android supports only one text input per notification; use more than one only for iOS devices.
    /// </remarks>
    /// <typeparam name="TAction">The strongly-typed key type.</typeparam>
    /// <param name="key">The key returned together with <see cref="NotificationResponse{TAction}.ReplyText"/>.</param>
    /// <param name="title">The button label shown to the user.</param>
    /// <param name="placeholder">Optional placeholder text inside the reply input field (iOS).</param>
    /// <param name="submitButtonTitle">Optional submit button text (iOS).</param>
    /// <param name="authenticationRequired">Requires device unlock before submitting (iOS).</param>
    /// <param name="icon">Optional icon identifier.</param>
    public static NotificationAction<TAction> TextInput<TAction>(
        TAction key,
        string title,
        string? placeholder = null,
        string? submitButtonTitle = null,
        bool authenticationRequired = false,
        string? icon = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        return new NotificationAction<TAction>
        {
            Key = key,
            Title = title,
            IsTextInput = true,
            TextInputPlaceholder = placeholder,
            TextInputButtonTitle = submitButtonTitle,
            AuthenticationRequired = authenticationRequired,
            Icon = icon
        };
    }

    /// <summary>
    /// Creates a URI action button that opens a dashboard view, URL, or app.
    /// </summary>
    /// <param name="title">The button label shown to the user.</param>
    /// <param name="uri">The destination URI, URL, or relative Home Assistant path (e.g. <c>/lovelace/cameras</c>).</param>
    /// <param name="icon">Optional icon identifier.</param>
    public static NotificationUriAction OpenUri(
        string title,
        string uri,
        string? icon = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);

        return new NotificationUriAction
        {
            Title = title,
            Uri = uri,
            Icon = icon
        };
    }

    /// <summary>
    /// Creates a typed URI action button for inclusion in a <see cref="NotificationActionItem{TAction}"/> collection.
    /// </summary>
    /// <typeparam name="TAction">The action key type of the enclosing notification.</typeparam>
    /// <param name="title">The button label shown to the user.</param>
    /// <param name="uri">The destination URI, URL, or relative Home Assistant path (e.g. <c>/lovelace/cameras</c>).</param>
    /// <param name="icon">Optional icon identifier.</param>
    public static NotificationUriAction<TAction> OpenUri<TAction>(
        string title,
        string uri,
        string? icon = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);

        return new NotificationUriAction<TAction>
        {
            Title = title,
            Uri = uri,
            Icon = icon
        };
    }
}
