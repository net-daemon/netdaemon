namespace NetDaemon.HassModel.Notifications;

/// <summary>
/// An action on an actionable Companion App notification: one entry in the <c>actions</c> list of the notification
/// <c>data</c>. Create actions with the <see cref="NotificationAction"/> factory methods.
/// </summary>
/// <typeparam name="TAction">The strongly-typed key type returned when a user selects an action.</typeparam>
public abstract record NotificationAction<TAction>
{
    /// <summary>
    /// The button label displayed to the user.
    /// </summary>
    public required string Title { get; init; }

    /// <summary>
    /// Optional icon identifier (e.g. <c>sfsymbols:lock.open</c> on iOS).
    /// </summary>
    public string? Icon { get; init; }

    /// <summary>
    /// Implicitly converts a non-generic <see cref="NotificationUriAction"/> to a <see cref="NotificationAction{TAction}"/>.
    /// </summary>
    /// <param name="uriAction">The URI action to convert.</param>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Use NotificationAction.OpenUri<TAction>() as the explicit named alternate.")]
    public static implicit operator NotificationAction<TAction>(NotificationUriAction uriAction)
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
/// A button action. Selecting it returns <see cref="Key"/> in <see cref="NotificationResponse{TAction}.Action"/>.
/// </summary>
/// <typeparam name="TAction">The strongly-typed key type returned when this action is selected.</typeparam>
public sealed record NotificationButtonAction<TAction> : NotificationAction<TAction>
{
    /// <summary>
    /// The strongly-typed key returned in <see cref="NotificationResponse{TAction}.Action"/> when selected.
    /// </summary>
    public required TAction Key { get; init; }

    /// <summary>
    /// Highlights the action as destructive (iOS red text).
    /// </summary>
    public bool Destructive { get; init; }

    /// <summary>
    /// Requires the device to be unlocked before executing the action (iOS).
    /// </summary>
    public bool AuthenticationRequired { get; init; }
}

/// <summary>
/// An action that prompts the user for inline text input (<c>behavior: textInput</c>, or the <c>REPLY</c> action on
/// Android). Selecting it returns <see cref="Key"/> in <see cref="NotificationResponse{TAction}.Action"/> and the entered
/// text in <see cref="NotificationResponse{TAction}.ReplyText"/>.
/// </summary>
/// <typeparam name="TAction">The strongly-typed key type returned when this action is selected.</typeparam>
public sealed record NotificationTextInputAction<TAction> : NotificationAction<TAction>
{
    /// <summary>
    /// The strongly-typed key returned in <see cref="NotificationResponse{TAction}.Action"/> when selected.
    /// </summary>
    public required TAction Key { get; init; }

    /// <summary>
    /// Optional placeholder text shown in the inline text input field (<c>textInputPlaceholder</c>, iOS).
    /// </summary>
    public string? TextInputPlaceholder { get; init; }

    /// <summary>
    /// Optional submit button label for the inline text input field (<c>textInputButtonTitle</c>, iOS).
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
}

/// <summary>
/// A URI action (<c>action: URI</c>) that opens a dashboard view, URL, or app. It sends no response.
/// </summary>
/// <typeparam name="TAction">The action key type of the enclosing notification.</typeparam>
public sealed record NotificationUriAction<TAction> : NotificationAction<TAction>
{
    /// <summary>
    /// The destination URI, URL, or relative Home Assistant path (e.g. <c>/lovelace/cameras</c>).
    /// </summary>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Home Assistant Companion App accepts relative dashboard paths and custom app URI schemes.")]
    public required string Uri { get; init; }
}

/// <summary>
/// A URI action that is not yet typed for a notification. It converts implicitly to any
/// <see cref="NotificationAction{TAction}"/>, so <see cref="NotificationAction.OpenUri(string, string, string?)"/>
/// can be used in an action list without naming the action key type.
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
/// Factory methods for creating strongly-typed notification actions.
/// </summary>
public static class NotificationAction
{
    /// <summary>
    /// Creates a button action.
    /// </summary>
    /// <typeparam name="TAction">The strongly-typed key type.</typeparam>
    /// <param name="key">The key returned when this button is tapped.</param>
    /// <param name="title">The button label shown to the user.</param>
    /// <param name="destructive">Highlights the button as destructive (iOS).</param>
    /// <param name="authenticationRequired">Requires device unlock before firing the action (iOS).</param>
    /// <param name="icon">Optional icon identifier.</param>
    public static NotificationButtonAction<TAction> Button<TAction>(
        TAction key,
        string title,
        bool destructive = false,
        bool authenticationRequired = false,
        string? icon = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        return new NotificationButtonAction<TAction>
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
    public static NotificationTextInputAction<TAction> TextInput<TAction>(
        TAction key,
        string title,
        string? placeholder = null,
        string? submitButtonTitle = null,
        bool authenticationRequired = false,
        string? icon = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        return new NotificationTextInputAction<TAction>
        {
            Key = key,
            Title = title,
            TextInputPlaceholder = placeholder,
            TextInputButtonTitle = submitButtonTitle,
            AuthenticationRequired = authenticationRequired,
            Icon = icon
        };
    }

    /// <summary>
    /// Creates a URI action that opens a dashboard view, URL, or app.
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
    /// Creates a URI action typed for a <see cref="NotificationAction{TAction}"/> list.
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
